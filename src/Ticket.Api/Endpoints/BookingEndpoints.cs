using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Ticket.Api.Auth;
using Ticket.Api.Mapping;
using Ticket.Api.Middleware;
using Ticket.Api.Services;
using Ticket.Shared.Contracts;
using Ticket.Shared.Data;
using Ticket.Shared.DTOs;
using Ticket.Shared.Entities;
using Ticket.Shared.Messaging;

namespace Ticket.Api.Endpoints;

public static class BookingEndpoints
{
    private const int MaxTicketsPerBooking = 50;

    public static IEndpointRouteBuilder MapBookingEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/bookings")
            .WithTags("Bookings")
            .RequireAuthorization();

        group.MapGet("/mine", async (
            string? status,
            bool? includeHidden,
            HttpContext httpContext,
            TicketingDbContext db,
            IOptions<PaymentOptions> paymentOptions,
            CancellationToken ct) =>
        {
            var currentUserId = httpContext.User.GetUserId();
            if (!currentUserId.HasValue)
            {
                return Results.Unauthorized();
            }

            var query = db.Bookings
                .AsNoTracking()
                .Include(b => b.Event)
                .Include(b => b.User)
                .Include(b => b.TicketPasses)
                .Where(b => b.UserId == currentUserId.Value);

            if (includeHidden != true)
            {
                query = query.Where(b => b.HiddenByUserAt == null);
            }

            if (!string.IsNullOrWhiteSpace(status))
            {
                if (!Enum.TryParse<BookingStatus>(status.Trim(), ignoreCase: true, out var parsedStatus))
                {
                    return Results.BadRequest(new
                    {
                        error = $"Trạng thái '{status}' không hợp lệ. Các giá trị hợp lệ: Pending, AwaitingPayment, Confirmed, Expired, RefundRequired, Rejected, Cancelled."
                    });
                }

                query = query.Where(b => b.Status == parsedStatus);
            }

            var bookings = await query
                .OrderByDescending(b => b.RequestedAt)
                .ToListAsync(ct);

            var allowMock = paymentOptions.Value.AllowMockPayment;
            return Results.Ok(bookings
                .Select(b => b.ToDetailDto(paymentOptions.Value, allowMock, includeQrDetails: false))
                .ToList());
        })
        .WithName("GetMyBookings")
        .WithSummary("Lấy danh sách vé đặt của tài khoản đang đăng nhập")
        .Produces<List<BookingDetailDto>>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest);

        group.MapPost("/", async (
            CreateBookingRequest request,
            HttpContext httpContext,
            TicketingDbContext db,
            ILoggerFactory loggerFactory,
            CancellationToken ct) =>
        {
            var logger = loggerFactory.CreateLogger("Ticket.Api.Bookings");

            var currentUserId = httpContext.User.GetUserId();
            if (!currentUserId.HasValue)
            {
                return Results.Unauthorized();
            }

            if (request.UserId.HasValue && request.UserId.Value != Guid.Empty && request.UserId.Value != currentUserId.Value)
            {
                return Results.Json(
                    new { error = "Bạn không được phép đặt vé thay cho tài khoản khác." },
                    statusCode: StatusCodes.Status403Forbidden);
            }

            if (request.EventId == Guid.Empty)
            {
                return Results.BadRequest(new { error = "EventId không được để trống." });
            }

            if (request.Quantity is < 1 or > MaxTicketsPerBooking)
            {
                return Results.BadRequest(new
                {
                    error = $"Số lượng vé đặt mỗi lần phải từ 1 đến {MaxTicketsPerBooking}."
                });
            }

            var userAccount = await db.Users
                .AsNoTracking()
                .Where(u => u.Id == currentUserId.Value)
                .Select(u => new { u.Id, u.LockoutEnd })
                .FirstOrDefaultAsync(ct);

            if (userAccount is null)
            {
                return Results.Unauthorized();
            }

            if (userAccount.LockoutEnd.HasValue && userAccount.LockoutEnd.Value > DateTimeOffset.UtcNow)
            {
                return Results.Json(
                    new { error = "Tài khoản đang bị khóa quyền đặt vé." },
                    statusCode: StatusCodes.Status403Forbidden);
            }

            var targetEvent = await db.Events
                .AsNoTracking()
                .Where(e => e.Id == request.EventId)
                .Select(e => new { e.Id, e.IsOpen, e.MaxTicketsPerUser, e.Price })
                .FirstOrDefaultAsync(ct);

            if (targetEvent is null)
            {
                return Results.NotFound(new { error = $"Không tìm thấy sự kiện với ID '{request.EventId}'." });
            }

            if (!targetEvent.IsOpen)
            {
                return Results.Conflict(new { error = "Sự kiện hiện đang tạm đóng bán vé." });
            }

            if (targetEvent.MaxTicketsPerUser <= 0)
            {
                return Results.Conflict(new { error = "Sự kiện này hiện đang khóa quyền mua vé đối với khách hàng." });
            }

            var effectiveUserId = currentUserId.Value;
            var hasPendingBooking = await db.Bookings.AsNoTracking().AnyAsync(b =>
                b.UserId == effectiveUserId &&
                b.EventId == request.EventId &&
                b.Status == BookingStatus.Pending, ct);

            if (hasPendingBooking)
            {
                return Results.Conflict(new
                {
                    error = "Bạn đang có yêu cầu đặt vé ở trạng thái Pending cho sự kiện này."
                });
            }

            // Safeguard #2: count Pending, AwaitingPayment, and Confirmed tickets together.
            var usedTickets = await db.Bookings
                .AsNoTracking()
                .Where(b => b.UserId == effectiveUserId &&
                            b.EventId == request.EventId &&
                            BookingStatusRules.QuotaBlocking.Contains(b.Status))
                .SumAsync(b => (int?)b.Quantity, ct) ?? 0;

            if (usedTickets + request.Quantity > targetEvent.MaxTicketsPerUser)
            {
                var remainingAllowance = Math.Max(0, targetEvent.MaxTicketsPerUser - usedTickets);
                return Results.Conflict(new
                {
                    error = remainingAllowance == 0
                        ? $"Bạn đã đạt giới hạn tối đa {targetEvent.MaxTicketsPerUser} vé cho sự kiện này (đã đặt/giữ {usedTickets}/{targetEvent.MaxTicketsPerUser} vé)."
                        : $"Mỗi tài khoản chỉ được đặt tối đa {targetEvent.MaxTicketsPerUser} vé cho sự kiện này. Bạn đã có/đang giữ {usedTickets} vé và chỉ có thể đặt thêm tối đa {remainingAllowance} vé."
                });
            }

            var correlationId = httpContext.Items[CorrelationIdMiddleware.ItemKey]?.ToString()
                ?? Guid.NewGuid().ToString("N")[..16];
            var now = DateTimeOffset.UtcNow;

            var booking = new Booking
            {
                Id = Guid.NewGuid(),
                EventId = request.EventId,
                UserId = effectiveUserId,
                Quantity = request.Quantity,
                Status = BookingStatus.Pending,
                TotalAmount = Math.Max(0m, targetEvent.Price * request.Quantity),
                CorrelationId = correlationId,
                RequestedAt = now
            };

            var integrationEvent = new BookingRequestedEvent(
                MessageId: Guid.NewGuid(),
                BookingId: booking.Id,
                EventId: booking.EventId,
                UserId: booking.UserId,
                Quantity: booking.Quantity,
                CorrelationId: correlationId,
                RequestedAt: now
            );

            // Persist the outbox event in the same transaction so requests are never lost if RabbitMQ is temporarily down.
            var outboxMessage = new OutboxMessage
            {
                Id = integrationEvent.MessageId,
                EventType = nameof(BookingRequestedEvent),
                Payload = JsonSerializer.Serialize(integrationEvent),
                CorrelationId = correlationId,
                CreatedAt = now
            };

            await db.Bookings.AddAsync(booking, ct);
            await db.OutboxMessages.AddAsync(outboxMessage, ct);

            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (IsUniqueConstraintViolation(ex))
            {
                logger.LogWarning(
                    "Concurrent duplicate pending booking rejected by unique index for Event {EventId} and User {UserId} (CorrelationId: {CorrelationId})",
                    request.EventId, effectiveUserId, correlationId);

                return Results.Conflict(new
                {
                    error = "Bạn đang có yêu cầu đặt vé ở trạng thái Pending cho sự kiện này."
                });
            }

            logger.LogInformation(
                "Created booking {BookingId} ({Quantity} ticket(s)) for Event {EventId} and User {UserId} with status Pending (CorrelationId: {CorrelationId})",
                booking.Id, booking.Quantity, booking.EventId, booking.UserId, correlationId);

            var response = new CreateBookingResponse(
                booking.Id,
                booking.EventId,
                booking.UserId,
                booking.Quantity,
                booking.Status.ToString(),
                correlationId,
                booking.RequestedAt,
                "Yêu cầu đặt vé đã được tiếp nhận và đang chờ giữ vé."
            );

            return Results.Accepted($"/bookings/{booking.Id}", response);
        })
        .WithName("CreateBooking")
        .WithSummary("Gửi yêu cầu đặt vé sự kiện (trả về 202 Pending)")
        .Produces<CreateBookingResponse>(StatusCodes.Status202Accepted)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status409Conflict);

        group.MapGet("/{id:guid}", async (
            Guid id,
            HttpContext httpContext,
            TicketingDbContext db,
            IOptions<PaymentOptions> paymentOptions,
            CancellationToken ct) =>
        {
            var currentUserId = httpContext.User.GetUserId();
            if (!currentUserId.HasValue)
            {
                return Results.Unauthorized();
            }

            var booking = await db.Bookings
                .AsNoTracking()
                .Include(b => b.Event)
                .Include(b => b.User)
                .Include(b => b.TicketPasses)
                .Include(b => b.PaymentTransactions)
                .FirstOrDefaultAsync(b => b.Id == id, ct);

            if (booking is null)
            {
                return Results.NotFound(new { error = $"Không tìm thấy yêu cầu đặt vé với ID '{id}'." });
            }

            if (booking.UserId != currentUserId.Value && !httpContext.User.IsAdmin())
            {
                return Results.Json(
                    new { error = "Bạn không có quyền xem thông tin đơn đặt vé của tài khoản khác." },
                    statusCode: StatusCodes.Status403Forbidden);
            }

            return Results.Ok(booking.ToDetailDto(
                paymentOptions.Value,
                canMockPay: paymentOptions.Value.AllowMockPayment,
                includeQrDetails: true));
        })
        .WithName("GetBookingById")
        .WithSummary("Tra cứu trạng thái đơn, thông tin QR thanh toán và vé điện tử")
        .Produces<BookingDetailDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status403Forbidden)
        .Produces(StatusCodes.Status404NotFound);

        group.MapPost("/{id:guid}/mock-pay", async (
            Guid id,
            MockPaymentRequest? request,
            HttpContext httpContext,
            TicketingDbContext db,
            PaymentService paymentService,
            IOptions<PaymentOptions> paymentOptions,
            CancellationToken ct) =>
        {
            var currentUserId = httpContext.User.GetUserId();
            if (!currentUserId.HasValue)
            {
                return Results.Unauthorized();
            }

            if (!paymentOptions.Value.AllowMockPayment)
            {
                return Results.Json(
                    new { error = "Chức năng giả lập thanh toán đang tắt ở môi trường hiện tại." },
                    statusCode: StatusCodes.Status403Forbidden);
            }

            var meta = await db.Bookings
                .AsNoTracking()
                .Where(b => b.Id == id)
                .Select(b => new { b.UserId, b.TotalAmount, b.PaymentCode, b.Event!.Price, b.Quantity })
                .FirstOrDefaultAsync(ct);

            if (meta is null)
            {
                return Results.NotFound(new { error = $"Không tìm thấy yêu cầu đặt vé với ID '{id}'." });
            }

            if (meta.UserId != currentUserId.Value && !httpContext.User.IsAdmin())
            {
                return Results.Json(
                    new { error = "Bạn chỉ có quyền xác nhận thanh toán cho đơn đặt vé của chính mình." },
                    statusCode: StatusCodes.Status403Forbidden);
            }

            if (request?.Amount < 0m)
            {
                return Results.BadRequest(new { error = "Số tiền giả lập thanh toán không được âm." });
            }

            var expectedAmount = meta.TotalAmount > 0m ? meta.TotalAmount : Math.Max(0m, meta.Price * meta.Quantity);
            var paidAmount = request?.Amount is null or 0m ? expectedAmount : request.Amount.Value;

            var result = await paymentService.ProcessPaymentAsync(
                bookingId: id,
                paymentCode: meta.PaymentCode,
                paidAmount: paidAmount,
                provider: "MockDev",
                externalTransactionId: $"MOCK-{Guid.NewGuid():N}"[..24],
                note: request?.Note ?? "Giả lập thanh toán thành công trên giao diện",
                ct: ct);

            if (result.StatusCode != StatusCodes.Status200OK || result.Response is null)
            {
                return Results.Json(new { error = result.ErrorMessage }, statusCode: result.StatusCode);
            }

            return Results.Ok(result.Response);
        })
        .WithName("MockPayBooking")
        .WithSummary("Giả lập thanh toán thành công cho đơn AwaitingPayment (để amount = 0 hoặc null để khớp đúng tổng tiền đơn)")
        .Produces<PaymentProcessResponse>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status403Forbidden)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status409Conflict);

        group.MapPost("/{id:guid}/cancel", async (
            Guid id,
            HttpContext httpContext,
            TicketingDbContext db,
            IOptions<PaymentOptions> paymentOptions,
            ILoggerFactory loggerFactory,
            CancellationToken ct) =>
        {
            var currentUserId = httpContext.User.GetUserId();
            if (!currentUserId.HasValue)
            {
                return Results.Unauthorized();
            }

            var existingMeta = await db.Bookings
                .AsNoTracking()
                .Where(b => b.Id == id)
                .Select(b => new { b.UserId, b.EventId })
                .FirstOrDefaultAsync(ct);

            if (existingMeta is null)
            {
                return Results.NotFound(new { error = $"Không tìm thấy yêu cầu đặt vé với ID '{id}'." });
            }

            if (existingMeta.UserId != currentUserId.Value && !httpContext.User.IsAdmin())
            {
                return Results.Json(
                    new { error = "Bạn chỉ có quyền hủy đơn đặt vé thuộc tài khoản của mình." },
                    statusCode: StatusCodes.Status403Forbidden);
            }

            var logger = loggerFactory.CreateLogger("Ticket.Api.Bookings");
            var strategy = db.Database.CreateExecutionStrategy();

            var outcome = await strategy.ExecuteAsync(async () =>
            {
                db.ChangeTracker.Clear();

                await using var transaction = db.Database.IsRelational()
                    ? await db.Database.BeginTransactionAsync(ct)
                    : null;

                if (db.Database.IsRelational())
                {
                    if (db.Database.IsSqlServer())
                    {
                        // Match BookingProcessor & PaymentService lock order (Events -> Bookings) to prevent deadlocks.
                        await db.Database.ExecuteSqlInterpolatedAsync(
                            $"SELECT 1 FROM Events WITH (UPDLOCK) WHERE Id = {existingMeta.EventId}",
                            ct);
                    }

                    var currentState = await db.Bookings
                        .AsNoTracking()
                        .Where(b => b.Id == id)
                        .Select(b => new
                        {
                            b.Status,
                            b.PaidAt,
                            b.TotalAmount,
                            b.EventId,
                            b.UserId,
                            b.Quantity,
                            b.CorrelationId
                        })
                        .FirstOrDefaultAsync(ct);

                    if (currentState is null)
                    {
                        if (transaction is not null) await transaction.RollbackAsync(ct);
                        return CancelResult.NotFound();
                    }

                    var now = DateTimeOffset.UtcNow;
                    int updatedRows;
                    BookingStatus targetStatus;
                    string? cancelReason = null;

                    if (currentState.Status == BookingStatus.AwaitingPayment)
                    {
                        // Safeguard #3: cancelling before payment releases tickets immediately with no refund needed.
                        targetStatus = BookingStatus.Cancelled;
                        cancelReason = "Khách hàng hủy giữ chỗ trước khi thanh toán.";
                        updatedRows = await db.Bookings
                            .Where(b => b.Id == id && b.Status == BookingStatus.AwaitingPayment)
                            .ExecuteUpdateAsync(setters => setters
                                .SetProperty(b => b.Status, BookingStatus.Cancelled)
                                .SetProperty(b => b.CancelledAt, now)
                                .SetProperty(b => b.RejectionReason, cancelReason), ct);
                    }
                    else if (currentState.Status == BookingStatus.Confirmed)
                    {
                        // Safeguard #3: paid order cancellation returns tickets and flags RefundRequired for admin reconciliation.
                        var isPaidOrder = currentState.PaidAt.HasValue && currentState.TotalAmount > 0m;
                        targetStatus = isPaidOrder ? BookingStatus.RefundRequired : BookingStatus.Cancelled;
                        cancelReason = isPaidOrder
                            ? "Khách hàng hủy đơn sau khi đã thanh toán — chờ Admin đối soát hoàn tiền."
                            : null;

                        updatedRows = await db.Bookings
                            .Where(b => b.Id == id && b.Status == BookingStatus.Confirmed)
                            .ExecuteUpdateAsync(setters => setters
                                .SetProperty(b => b.Status, targetStatus)
                                .SetProperty(b => b.CancelledAt, now)
                                .SetProperty(b => b.RejectionReason, cancelReason), ct);
                    }
                    else
                    {
                        if (transaction is not null) await transaction.RollbackAsync(ct);
                        return CancelResult.Conflict(currentState.Status);
                    }

                    if (updatedRows == 0)
                    {
                        var latestStatus = await db.Bookings
                            .AsNoTracking()
                            .Where(b => b.Id == id)
                            .Select(b => (BookingStatus?)b.Status)
                            .FirstOrDefaultAsync(ct);

                        if (transaction is not null) await transaction.RollbackAsync(ct);

                        return latestStatus is null
                            ? CancelResult.NotFound()
                            : CancelResult.Conflict(latestStatus.Value);
                    }

                    await db.TicketPasses
                        .Where(p => p.BookingId == id && !p.IsVoided)
                        .ExecuteUpdateAsync(setters => setters.SetProperty(p => p.IsVoided, true), ct);

                    await db.Events
                        .Where(e => e.Id == currentState.EventId)
                        .ExecuteUpdateAsync(setters => setters.SetProperty(
                            e => e.AvailableTickets,
                            e => e.AvailableTickets + currentState.Quantity > e.TotalTickets
                                ? e.TotalTickets
                                : e.AvailableTickets + currentState.Quantity), ct);

                    var evSnapshot = await db.Events
                        .AsNoTracking()
                        .Where(e => e.Id == currentState.EventId)
                        .Select(e => new { e.AvailableTickets, e.TotalTickets })
                        .FirstOrDefaultAsync(ct);

                    var outcomeEvent = new BookingOutcomeEvent(
                        MessageId: Guid.NewGuid(),
                        BookingId: id,
                        EventId: currentState.EventId,
                        UserId: currentState.UserId,
                        Quantity: currentState.Quantity,
                        Status: targetStatus.ToString(),
                        RejectionReason: cancelReason,
                        AvailableTickets: evSnapshot?.AvailableTickets ?? 0,
                        TotalTickets: evSnapshot?.TotalTickets ?? 0,
                        CorrelationId: currentState.CorrelationId,
                        OccurredAt: now);

                    await db.OutboxMessages.AddAsync(new OutboxMessage
                    {
                        Id = outcomeEvent.MessageId,
                        EventType = nameof(BookingOutcomeEvent),
                        Payload = JsonSerializer.Serialize(outcomeEvent),
                        CorrelationId = currentState.CorrelationId,
                        CreatedAt = now
                    }, ct);

                    await db.SaveChangesAsync(ct);

                    if (transaction is not null)
                    {
                        await transaction.CommitAsync(ct);
                    }

                    var refreshed = await db.Bookings
                        .AsNoTracking()
                        .Include(b => b.Event)
                        .Include(b => b.User)
                        .Include(b => b.TicketPasses)
                        .Include(b => b.PaymentTransactions)
                        .FirstAsync(b => b.Id == id, ct);

                    return CancelResult.Success(refreshed);
                }

                var booking = await db.Bookings
                    .Include(b => b.Event)
                    .Include(b => b.User)
                    .Include(b => b.TicketPasses)
                    .Include(b => b.PaymentTransactions)
                    .FirstOrDefaultAsync(b => b.Id == id, ct);

                if (booking is null)
                {
                    return CancelResult.NotFound();
                }

                if (booking.Status != BookingStatus.AwaitingPayment && booking.Status != BookingStatus.Confirmed)
                {
                    return CancelResult.Conflict(booking.Status);
                }

                var inMemoryNow = DateTimeOffset.UtcNow;
                var inMemoryIsPaidCancel = booking.Status == BookingStatus.Confirmed &&
                                           booking.PaidAt.HasValue &&
                                           booking.TotalAmount > 0m;

                booking.CancelledAt = inMemoryNow;
                if (booking.Status == BookingStatus.AwaitingPayment)
                {
                    booking.Status = BookingStatus.Cancelled;
                    booking.RejectionReason = "Khách hàng hủy giữ chỗ trước khi thanh toán.";
                }
                else if (inMemoryIsPaidCancel)
                {
                    booking.Status = BookingStatus.RefundRequired;
                    booking.RejectionReason = "Khách hàng hủy đơn sau khi đã thanh toán — chờ Admin đối soát hoàn tiền.";
                }
                else
                {
                    booking.Status = BookingStatus.Cancelled;
                }

                foreach (var pass in booking.TicketPasses)
                {
                    pass.IsVoided = true;
                }

                if (booking.Event is not null)
                {
                    booking.Event.AvailableTickets = Math.Min(
                        booking.Event.TotalTickets,
                        booking.Event.AvailableTickets + booking.Quantity);
                }

                var inMemoryOutcome = new BookingOutcomeEvent(
                    MessageId: Guid.NewGuid(),
                    BookingId: booking.Id,
                    EventId: booking.EventId,
                    UserId: booking.UserId,
                    Quantity: booking.Quantity,
                    Status: booking.Status.ToString(),
                    RejectionReason: booking.RejectionReason,
                    AvailableTickets: booking.Event?.AvailableTickets ?? 0,
                    TotalTickets: booking.Event?.TotalTickets ?? 0,
                    CorrelationId: booking.CorrelationId,
                    OccurredAt: inMemoryNow);

                await db.OutboxMessages.AddAsync(new OutboxMessage
                {
                    Id = inMemoryOutcome.MessageId,
                    EventType = nameof(BookingOutcomeEvent),
                    Payload = JsonSerializer.Serialize(inMemoryOutcome),
                    CorrelationId = booking.CorrelationId,
                    CreatedAt = inMemoryNow
                }, ct);

                await db.SaveChangesAsync(ct);
                return CancelResult.Success(booking);
            });

            if (outcome.IsNotFound)
            {
                return Results.NotFound(new { error = $"Không tìm thấy yêu cầu đặt vé với ID '{id}'." });
            }

            if (outcome.ConflictStatus is { } status)
            {
                return Results.Conflict(new
                {
                    error = $"Chỉ có thể hủy đơn khi đang AwaitingPayment hoặc Confirmed (hiện tại: {status})."
                });
            }

            var cancelledBooking = outcome.Booking!;
            logger.LogInformation(
                "Booking {BookingId} cancelled -> {Status}; restored {Quantity} ticket(s) for Event {EventId} (CorrelationId: {CorrelationId})",
                cancelledBooking.Id, cancelledBooking.Status, cancelledBooking.Quantity, cancelledBooking.EventId, cancelledBooking.CorrelationId);

            return Results.Ok(cancelledBooking.ToDetailDto(
                paymentOptions.Value,
                canMockPay: paymentOptions.Value.AllowMockPayment,
                includeQrDetails: true));
        })
        .WithName("CancelBooking")
        .WithSummary("Hủy đơn giữ vé chưa thanh toán (AwaitingPayment -> Cancelled) hoặc đơn đã xác nhận (Confirmed -> Cancelled/RefundRequired)")
        .Produces<BookingDetailDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status409Conflict);

        group.MapPost("/{id:guid}/refund-info", async (
            Guid id,
            SubmitRefundInfoRequest req,
            HttpContext httpContext,
            TicketingDbContext db,
            CancellationToken ct) =>
        {
            var currentUserId = httpContext.User.GetUserId();
            if (!currentUserId.HasValue)
            {
                return Results.Unauthorized();
            }

            var bankName = (req.BankName ?? string.Empty).Trim();
            var accountNumber = (req.AccountNumber ?? string.Empty).Trim();
            var accountHolder = (req.AccountHolder ?? string.Empty).Trim();
            var extraNote = string.IsNullOrWhiteSpace(req.Note) ? null : req.Note.Trim();

            if (string.IsNullOrWhiteSpace(bankName) || bankName.Length > 80)
            {
                return Results.BadRequest(new { error = "Vui lòng nhập tên ngân hàng nhận hoàn tiền (tối đa 80 ký tự)." });
            }

            if (string.IsNullOrWhiteSpace(accountNumber) || accountNumber.Length is < 4 or > 30)
            {
                return Results.BadRequest(new { error = "Số tài khoản nhận hoàn tiền phải từ 4 đến 30 ký tự." });
            }

            if (string.IsNullOrWhiteSpace(accountHolder) || accountHolder.Length > 100)
            {
                return Results.BadRequest(new { error = "Vui lòng nhập tên chủ tài khoản (tối đa 100 ký tự)." });
            }

            if (extraNote is not null && extraNote.Length > 120)
            {
                extraNote = extraNote[..120];
            }

            var booking = await db.Bookings
                .Include(b => b.Event)
                .Include(b => b.User)
                .Include(b => b.TicketPasses)
                .Include(b => b.PaymentTransactions)
                .FirstOrDefaultAsync(b => b.Id == id, ct);

            if (booking is null)
            {
                return Results.NotFound(new { error = $"Không tìm thấy đơn đặt vé với ID '{id}'." });
            }

            if (booking.UserId != currentUserId.Value && !httpContext.User.IsAdmin())
            {
                return Results.Json(
                    new { error = "Bạn chỉ có quyền cập nhật thông tin hoàn tiền cho đơn đặt vé của chính mình." },
                    statusCode: StatusCodes.Status403Forbidden);
            }

            if (booking.Status != BookingStatus.RefundRequired)
            {
                return Results.Conflict(new
                {
                    error = $"Chỉ có thể gửi tài khoản nhận hoàn tiền khi đơn đang ở trạng thái RefundRequired (hiện tại: {booking.Status})."
                });
            }

            var now = DateTimeOffset.UtcNow;
            var formattedNote = extraNote is null
                ? $"STK hoàn: {bankName} | {accountNumber} | {accountHolder}"
                : $"STK hoàn: {bankName} | {accountNumber} | {accountHolder} ({extraNote})";
            if (formattedNote.Length > 300)
            {
                formattedNote = formattedNote[..300];
            }

            var existingInfoTx = booking.PaymentTransactions
                .FirstOrDefault(t => t.Outcome == "RefundAccountInfo" && t.ResolvedAt == null);

            if (existingInfoTx is not null)
            {
                existingInfoTx.Note = formattedNote;
                existingInfoTx.ReceivedAt = now;
            }
            else
            {
                var infoTx = new PaymentTransaction
                {
                    Id = Guid.NewGuid(),
                    BookingId = booking.Id,
                    Provider = "Customer",
                    ExternalTransactionId = null,
                    PaymentCode = booking.PaymentCode ?? "-",
                    ExpectedAmount = booking.TotalAmount,
                    PaidAmount = 0m,
                    Outcome = "RefundAccountInfo",
                    Note = formattedNote,
                    ReceivedAt = now
                };
                booking.PaymentTransactions.Add(infoTx);
                await db.PaymentTransactions.AddAsync(infoTx, ct);
            }

            await db.SaveChangesAsync(ct);

            return Results.Ok(booking.ToDetailDto(includeQrDetails: false));
        })
        .WithName("SubmitBookingRefundInfo")
        .WithSummary("Khách hàng gửi hoặc cập nhật thông tin tài khoản nhận hoàn tiền cho đơn RefundRequired")
        .Produces<BookingDetailDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status403Forbidden)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status409Conflict);

        group.MapPost("/{id:guid}/dismiss", async (
            Guid id,
            HttpContext httpContext,
            TicketingDbContext db,
            CancellationToken ct) =>
        {
            var currentUserId = httpContext.User.GetUserId();
            if (!currentUserId.HasValue)
            {
                return Results.Unauthorized();
            }

            var booking = await db.Bookings
                .Include(b => b.Event)
                .Include(b => b.TicketPasses)
                .FirstOrDefaultAsync(b => b.Id == id, ct);

            if (booking is null)
            {
                return Results.NotFound(new { error = $"Không tìm thấy đơn đặt vé với ID '{id}'." });
            }

            if (booking.UserId != currentUserId.Value)
            {
                return Results.Json(
                    new { error = "Bạn chỉ có quyền xóa thông báo đơn thuộc tài khoản của mình." },
                    statusCode: StatusCodes.Status403Forbidden);
            }

            var now = DateTimeOffset.UtcNow;
            if (!IsDismissibleForUser(booking, now))
            {
                return Results.Conflict(new
                {
                    error = "Chỉ có thể xóa thông báo đối với đơn đã hủy, hết hạn giữ vé, bị từ chối hoặc sự kiện đã qua/vé đã soát hết."
                });
            }

            if (!booking.HiddenByUserAt.HasValue)
            {
                booking.HiddenByUserAt = now;
                await db.SaveChangesAsync(ct);
            }

            return Results.Ok(new DismissBookingsResponse(1, "Đã xóa thông báo đơn khỏi danh sách Vé của tôi."));
        })
        .WithName("DismissMyBooking")
        .WithSummary("Ẩn một thông báo đơn cũ / đã kết thúc khỏi danh sách Vé của tôi (vẫn giữ lịch sử đối soát)")
        .Produces<DismissBookingsResponse>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status403Forbidden)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status409Conflict);

        group.MapPost("/dismiss-completed", async (
            HttpContext httpContext,
            TicketingDbContext db,
            CancellationToken ct) =>
        {
            var currentUserId = httpContext.User.GetUserId();
            if (!currentUserId.HasValue)
            {
                return Results.Unauthorized();
            }

            var now = DateTimeOffset.UtcNow;
            var candidates = await db.Bookings
                .Include(b => b.Event)
                .Include(b => b.TicketPasses)
                .Where(b => b.UserId == currentUserId.Value && b.HiddenByUserAt == null)
                .ToListAsync(ct);

            var eligible = candidates.Where(b => IsDismissibleForUser(b, now)).ToList();
            if (eligible.Count == 0)
            {
                return Results.Ok(new DismissBookingsResponse(0, "Không có thông báo cũ nào cần xóa."));
            }

            foreach (var item in eligible)
            {
                item.HiddenByUserAt = now;
            }

            await db.SaveChangesAsync(ct);

            return Results.Ok(new DismissBookingsResponse(
                eligible.Count,
                $"Đã xóa {eligible.Count} thông báo đơn cũ khỏi danh sách Vé của tôi."));
        })
        .WithName("DismissCompletedBookings")
        .WithSummary("Xóa tất cả thông báo đơn cũ (đã hủy, hết hạn, bị từ chối, sự kiện đã qua) khỏi danh sách Vé của tôi")
        .Produces<DismissBookingsResponse>(StatusCodes.Status200OK);

        return app;
    }

    private static bool IsDismissibleForUser(Booking booking, DateTimeOffset now)
    {
        if (booking.Status is BookingStatus.Expired or BookingStatus.Rejected or BookingStatus.Cancelled)
        {
            return true;
        }

        if (booking.Status == BookingStatus.Confirmed)
        {
            var eventEnded = booking.Event is not null && booking.Event.EventDate < now;
            var allPassesUsed = booking.TicketPasses.Count > 0 &&
                                booking.TicketPasses.All(p => p.CheckedInAt.HasValue || p.IsVoided);
            return eventEnded || allPassesUsed;
        }

        return false;
    }

    private sealed record CancelResult(bool IsNotFound, BookingStatus? ConflictStatus, Booking? Booking)
    {
        public static CancelResult NotFound() => new(true, null, null);
        public static CancelResult Conflict(BookingStatus status) => new(false, status, null);
        public static CancelResult Success(Booking booking) => new(false, null, booking);
    }

    private static bool IsUniqueConstraintViolation(DbUpdateException ex)
    {
        for (Exception? current = ex.InnerException; current is not null; current = current.InnerException)
        {
            if (current is SqlException sqlEx && (sqlEx.Number == 2601 || sqlEx.Number == 2627))
            {
                return true;
            }

            if (string.Equals(current.GetType().Name, "SqliteException", StringComparison.Ordinal) &&
                current.GetType().GetProperty("SqliteErrorCode")?.GetValue(current) is int code &&
                code == 19)
            {
                return true;
            }
        }

        return false;
    }
}
