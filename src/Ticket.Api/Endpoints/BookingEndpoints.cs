using System.Text.Json;
using Ticket.Api.Mapping;
using Ticket.Api.Middleware;
using Ticket.Shared.Contracts;
using Ticket.Shared.Data;
using Ticket.Shared.DTOs;
using Ticket.Shared.Entities;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Ticket.Api.Endpoints;

public static class BookingEndpoints
{
    private const int MaxTicketsPerBooking = 10;

    public static IEndpointRouteBuilder MapBookingEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/bookings").WithTags("Bookings");

        group.MapPost("/", async (
            CreateBookingRequest request,
            HttpContext httpContext,
            TicketingDbContext db,
            ILoggerFactory loggerFactory,
            CancellationToken ct) =>
        {
            var logger = loggerFactory.CreateLogger("Ticket.Api.Bookings");

            if (!request.UserId.HasValue || request.EventId == Guid.Empty || request.UserId == Guid.Empty)
            {
                return Results.BadRequest(new { error = "EventId và UserId không được để trống." });
            }

            if (request.Quantity is < 1 or > MaxTicketsPerBooking)
            {
                return Results.BadRequest(new
                {
                    error = $"Số lượng vé đặt mỗi lần phải từ 1 đến {MaxTicketsPerBooking}."
                });
            }

            var targetEvent = await db.Events
                .AsNoTracking()
                .Where(e => e.Id == request.EventId)
                .Select(e => new { e.Id, e.IsOpen })
                .FirstOrDefaultAsync(ct);

            if (targetEvent is null)
            {
                return Results.NotFound(new { error = $"Không tìm thấy sự kiện với ID '{request.EventId}'." });
            }

            if (!targetEvent.IsOpen)
            {
                return Results.Conflict(new { error = "Sự kiện hiện đang tạm đóng bán vé." });
            }

            var userExists = await db.Users.AsNoTracking().AnyAsync(u => u.Id == request.UserId!.Value, ct);
            if (!userExists)
            {
                return Results.NotFound(new { error = $"Không tìm thấy người dùng với ID '{request.UserId}'." });
            }

            var effectiveUserId = request.UserId!.Value;
            var hasPendingBooking = await db.Bookings.AsNoTracking().AnyAsync(b =>
                b.UserId == effectiveUserId &&
                b.EventId == request.EventId &&
                b.Status == BookingStatus.Pending, ct);

            if (hasPendingBooking)
            {
                return Results.Conflict(new
                {
                    error = "Người dùng đang có yêu cầu đặt vé ở trạng thái Pending cho sự kiện này."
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
                    request.EventId, request.UserId, correlationId);

                return Results.Conflict(new
                {
                    error = "Người dùng đang có yêu cầu đặt vé ở trạng thái Pending cho sự kiện này."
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
                "Yêu cầu đặt vé đã được tiếp nhận và đang chờ xác nhận."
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
            TicketingDbContext db,
            CancellationToken ct) =>
        {
            var booking = await db.Bookings
                .AsNoTracking()
                .Include(b => b.Event)
                .Include(b => b.User)
                .FirstOrDefaultAsync(b => b.Id == id, ct);

            return booking is null
                ? Results.NotFound(new { error = $"Không tìm thấy yêu cầu đặt vé với ID '{id}'." })
                : Results.Ok(booking.ToDetailDto());
        })
        .WithName("GetBookingById")
        .WithSummary("Tra cứu trạng thái yêu cầu đặt vé")
        .Produces<BookingDetailDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status404NotFound);

        group.MapPost("/{id:guid}/cancel", async (
            Guid id,
            TicketingDbContext db,
            ILoggerFactory loggerFactory,
            CancellationToken ct) =>
        {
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
                    var now = DateTimeOffset.UtcNow;
                    var updatedRows = await db.Bookings
                        .Where(b => b.Id == id && b.Status == BookingStatus.Confirmed)
                        .ExecuteUpdateAsync(setters => setters
                            .SetProperty(b => b.Status, BookingStatus.Cancelled)
                            .SetProperty(b => b.CancelledAt, now), ct);

                    if (updatedRows == 0)
                    {
                        var existingStatus = await db.Bookings
                            .AsNoTracking()
                            .Where(b => b.Id == id)
                            .Select(b => (BookingStatus?)b.Status)
                            .FirstOrDefaultAsync(ct);

                        if (transaction is not null)
                        {
                            await transaction.RollbackAsync(ct);
                        }

                        return existingStatus is null
                            ? CancelResult.NotFound()
                            : CancelResult.Conflict(existingStatus.Value);
                    }

                    var cancelledInfo = await db.Bookings
                        .AsNoTracking()
                        .Where(b => b.Id == id)
                        .Select(b => new { b.EventId, b.UserId, b.Quantity, b.CorrelationId })
                        .FirstAsync(ct);

                    await db.Events
                        .Where(e => e.Id == cancelledInfo.EventId)
                        .ExecuteUpdateAsync(setters => setters.SetProperty(
                            e => e.AvailableTickets,
                            e => e.AvailableTickets + cancelledInfo.Quantity > e.TotalTickets
                                ? e.TotalTickets
                                : e.AvailableTickets + cancelledInfo.Quantity), ct);

                    var evSnapshot = await db.Events
                        .AsNoTracking()
                        .Where(e => e.Id == cancelledInfo.EventId)
                        .Select(e => new { e.AvailableTickets, e.TotalTickets })
                        .FirstOrDefaultAsync(ct);

                    var outcomeEvent = new BookingOutcomeEvent(
                        MessageId: Guid.NewGuid(),
                        BookingId: id,
                        EventId: cancelledInfo.EventId,
                        UserId: cancelledInfo.UserId,
                        Quantity: cancelledInfo.Quantity,
                        Status: nameof(BookingStatus.Cancelled),
                        RejectionReason: null,
                        AvailableTickets: evSnapshot?.AvailableTickets ?? 0,
                        TotalTickets: evSnapshot?.TotalTickets ?? 0,
                        CorrelationId: cancelledInfo.CorrelationId,
                        OccurredAt: now);

                    await db.OutboxMessages.AddAsync(new OutboxMessage
                    {
                        Id = outcomeEvent.MessageId,
                        EventType = nameof(BookingOutcomeEvent),
                        Payload = JsonSerializer.Serialize(outcomeEvent),
                        CorrelationId = cancelledInfo.CorrelationId,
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
                        .FirstAsync(b => b.Id == id, ct);

                    return CancelResult.Success(refreshed);
                }

                var booking = await db.Bookings
                    .Include(b => b.Event)
                    .Include(b => b.User)
                    .FirstOrDefaultAsync(b => b.Id == id, ct);

                if (booking is null)
                {
                    return CancelResult.NotFound();
                }

                if (booking.Status != BookingStatus.Confirmed)
                {
                    return CancelResult.Conflict(booking.Status);
                }

                var inMemoryNow = DateTimeOffset.UtcNow;
                booking.Status = BookingStatus.Cancelled;
                booking.CancelledAt = inMemoryNow;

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
                    Status: nameof(BookingStatus.Cancelled),
                    RejectionReason: null,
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
                    error = $"Chỉ có thể hủy vé khi trạng thái là Confirmed (hiện tại: {status})."
                });
            }

            var cancelledBooking = outcome.Booking!;
            logger.LogInformation(
                "Booking {BookingId} cancelled; restored {Quantity} ticket(s) for Event {EventId} (CorrelationId: {CorrelationId})",
                cancelledBooking.Id, cancelledBooking.Quantity, cancelledBooking.EventId, cancelledBooking.CorrelationId);

            return Results.Ok(cancelledBooking.ToDetailDto());
        })
        .WithName("CancelBooking")
        .WithSummary("Hủy vé đã xác nhận và hoàn trả số vé còn lại (Confirmed -> Cancelled)")
        .Produces<BookingDetailDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status409Conflict);

        return app;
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
        }

        return false;
    }
}
