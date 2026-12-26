using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Ticket.Shared.Contracts;
using Ticket.Shared.Data;
using Ticket.Shared.DTOs;
using Ticket.Shared.Entities;
using Ticket.Shared.Messaging;

namespace Ticket.Api.Services;

public sealed record PaymentAttemptResult(
    int StatusCode,
    PaymentProcessResponse? Response,
    string? ErrorMessage);

public class PaymentService(
    TicketingDbContext db,
    IOptions<PaymentOptions> paymentOptions,
    ILogger<PaymentService> logger)
{
    private readonly PaymentOptions _paymentOptions = paymentOptions.Value;

    public async Task<PaymentAttemptResult> ProcessPaymentAsync(
        Guid? bookingId,
        string? paymentCode,
        decimal paidAmount,
        string provider,
        string? externalTransactionId,
        string? note,
        CancellationToken ct = default)
    {
        var normalizedTxId = string.IsNullOrWhiteSpace(externalTransactionId)
            ? null
            : externalTransactionId.Trim();
        var normalizedCode = string.IsNullOrWhiteSpace(paymentCode)
            ? null
            : paymentCode.Trim().ToUpperInvariant();

        if (paidAmount <= 0m)
        {
            return new PaymentAttemptResult(
                StatusCodes.Status400BadRequest,
                null,
                "Số tiền thanh toán phải lớn hơn 0.");
        }

        // Idempotency guard #1: if externalTransactionId already recorded, return safe 200 OK without side effects.
        if (normalizedTxId is not null)
        {
            var existingTx = await db.PaymentTransactions
                .AsNoTracking()
                .Include(t => t.Booking)
                .FirstOrDefaultAsync(t => t.ExternalTransactionId == normalizedTxId, ct);

            if (existingTx is not null)
            {
                logger.LogInformation(
                    "Duplicate payment webhook ExternalTransactionId {TxId} ignored idempotently for Booking {BookingId}.",
                    normalizedTxId, existingTx.BookingId);

                return new PaymentAttemptResult(
                    StatusCodes.Status200OK,
                    new PaymentProcessResponse(
                        existingTx.BookingId,
                        existingTx.PaymentCode,
                        existingTx.Booking?.Status.ToString() ?? string.Empty,
                        existingTx.Outcome,
                        AlreadyProcessed: true,
                        Message: "Giao dịch thanh toán này đã được ghi nhận trước đó (idempotent)."),
                    null);
            }
        }

        var bookingMeta = await db.Bookings
            .AsNoTracking()
            .Where(b => bookingId.HasValue
                ? b.Id == bookingId.Value
                : normalizedCode != null && b.PaymentCode == normalizedCode)
            .Select(b => new { b.Id, b.EventId, b.UserId, b.Quantity, b.TotalAmount, b.PaymentCode, b.CorrelationId })
            .FirstOrDefaultAsync(ct);

        if (bookingMeta is null)
        {
            return new PaymentAttemptResult(
                StatusCodes.Status404NotFound,
                null,
                normalizedCode is not null
                    ? $"Không tìm thấy đơn đặt vé với mã thanh toán '{normalizedCode}'."
                    : $"Không tìm thấy đơn đặt vé với ID '{bookingId}'.");
        }

        var effectiveCode = bookingMeta.PaymentCode ?? normalizedCode ?? "-";
        var strategy = db.Database.CreateExecutionStrategy();

        try
        {
            return await strategy.ExecuteAsync(async () =>
            {
                db.ChangeTracker.Clear();

                await using var transaction = db.Database.IsRelational()
                    ? await db.Database.BeginTransactionAsync(ct)
                    : null;

                if (db.Database.IsRelational() && db.Database.IsSqlServer())
                {
                    // Lock Events first (Events -> Bookings order) to prevent deadlocks with BookingProcessor & PaymentExpiryProcessor.
                    await db.Database.ExecuteSqlInterpolatedAsync(
                        $"SELECT 1 FROM Events WITH (UPDLOCK) WHERE Id = {bookingMeta.EventId}",
                        ct);
                }

                var now = DateTimeOffset.UtcNow;

                // Re-check ExternalTransactionId inside the transaction against concurrent webhook races.
                if (normalizedTxId is not null)
                {
                    var txExists = await db.PaymentTransactions
                        .AsNoTracking()
                        .Include(t => t.Booking)
                        .FirstOrDefaultAsync(t => t.ExternalTransactionId == normalizedTxId, ct);

                    if (txExists is not null)
                    {
                        if (transaction is not null)
                        {
                            await transaction.RollbackAsync(ct);
                        }

                        return new PaymentAttemptResult(
                            StatusCodes.Status200OK,
                            new PaymentProcessResponse(
                                txExists.BookingId,
                                txExists.PaymentCode,
                                txExists.Booking?.Status.ToString() ?? string.Empty,
                                txExists.Outcome,
                                AlreadyProcessed: true,
                                Message: "Giao dịch thanh toán này đã được ghi nhận trước đó (idempotent)."),
                            null);
                    }
                }

                var current = await db.Bookings
                    .AsNoTracking()
                    .Where(b => b.Id == bookingMeta.Id)
                    .Select(b => new { b.Status, b.PaymentExpiresAt, b.TotalAmount, b.PaidAt })
                    .FirstAsync(ct);

                if (current.Status == BookingStatus.Pending)
                {
                    if (transaction is not null)
                    {
                        await transaction.RollbackAsync(ct);
                    }

                    return new PaymentAttemptResult(
                        StatusCodes.Status409Conflict,
                        null,
                        "Đơn đặt vé đang chờ Worker xác nhận giữ vé từ hàng đợi, vui lòng thử lại sau giây lát.");
                }

                if (current.Status == BookingStatus.Rejected)
                {
                    if (transaction is not null)
                    {
                        await transaction.RollbackAsync(ct);
                    }

                    return new PaymentAttemptResult(
                        StatusCodes.Status409Conflict,
                        null,
                        "Đơn đặt vé đã bị từ chối nên không thể thanh toán.");
                }

                // Exact-amount happy path: must win atomic claim while still AwaitingPayment and within expiry deadline.
                if (paidAmount == current.TotalAmount)
                {
                    if (db.Database.IsSqlServer())
                    {
                        var claimed = await db.Bookings
                            .Where(b =>
                                b.Id == bookingMeta.Id &&
                                b.Status == BookingStatus.AwaitingPayment &&
                                (b.PaymentExpiresAt == null || b.PaymentExpiresAt > now))
                            .ExecuteUpdateAsync(s => s
                                .SetProperty(b => b.Status, BookingStatus.Confirmed)
                                .SetProperty(b => b.PaidAt, now)
                                .SetProperty(b => b.RejectionReason, (string?)null), ct);

                        if (claimed == 1)
                        {
                            return await CompleteConfirmedPaymentAsync(
                                bookingMeta.Id, bookingMeta.EventId, bookingMeta.UserId, bookingMeta.Quantity,
                                bookingMeta.CorrelationId, effectiveCode, current.TotalAmount, paidAmount,
                                provider, normalizedTxId, note, now, transaction, ct);
                        }
                    }
                    else if (db.Database.IsRelational())
                    {
                        if (!current.PaymentExpiresAt.HasValue || current.PaymentExpiresAt.Value > now)
                        {
                            var claimed = await db.Bookings
                                .Where(b =>
                                    b.Id == bookingMeta.Id &&
                                    b.Status == BookingStatus.AwaitingPayment)
                                .ExecuteUpdateAsync(s => s
                                    .SetProperty(b => b.Status, BookingStatus.Confirmed)
                                    .SetProperty(b => b.PaidAt, now)
                                    .SetProperty(b => b.RejectionReason, (string?)null), ct);

                            if (claimed == 1)
                            {
                                return await CompleteConfirmedPaymentAsync(
                                    bookingMeta.Id, bookingMeta.EventId, bookingMeta.UserId, bookingMeta.Quantity,
                                    bookingMeta.CorrelationId, effectiveCode, current.TotalAmount, paidAmount,
                                    provider, normalizedTxId, note, now, transaction, ct);
                            }
                        }
                    }
                    else
                    {
                        if (current.Status == BookingStatus.AwaitingPayment &&
                            (!current.PaymentExpiresAt.HasValue || current.PaymentExpiresAt.Value > now))
                        {
                            var entity = await db.Bookings.FirstAsync(b => b.Id == bookingMeta.Id, ct);
                            entity.Status = BookingStatus.Confirmed;
                            entity.PaidAt = now;
                            entity.RejectionReason = null;

                            return await CompleteConfirmedPaymentAsync(
                                bookingMeta.Id, bookingMeta.EventId, bookingMeta.UserId, bookingMeta.Quantity,
                                bookingMeta.CorrelationId, effectiveCode, current.TotalAmount, paidAmount,
                                provider, normalizedTxId, note, now, transaction, ct);
                        }
                    }
                }

                // Re-read status inside transaction after claim check (or when amount mismatches).
                var latest = await db.Bookings
                    .AsNoTracking()
                    .Where(b => b.Id == bookingMeta.Id)
                    .Select(b => new { b.Status, b.PaymentExpiresAt, b.TotalAmount })
                    .FirstAsync(ct);

                // If booking is already Confirmed and a NEW distinct transaction arrives, log duplicate payment issue without voiding the confirmed ticket.
                if (latest.Status == BookingStatus.Confirmed)
                {
                    var dupReason = $"Nhận thêm giao dịch trùng {paidAmount:N0} đ cho đơn đã thanh toán trước đó — cần Admin hoàn lại.";
                    await db.PaymentTransactions.AddAsync(new PaymentTransaction
                    {
                        Id = Guid.NewGuid(),
                        BookingId = bookingMeta.Id,
                        Provider = provider,
                        ExternalTransactionId = normalizedTxId,
                        PaymentCode = effectiveCode,
                        ExpectedAmount = latest.TotalAmount,
                        PaidAmount = paidAmount,
                        Outcome = "DuplicatePaymentAfterConfirm",
                        Note = AppendNote(dupReason, note),
                        ReceivedAt = now
                    }, ct);

                    await db.SaveChangesAsync(ct);
                    if (transaction is not null)
                    {
                        await transaction.CommitAsync(ct);
                    }

                    return new PaymentAttemptResult(
                        StatusCodes.Status200OK,
                        new PaymentProcessResponse(
                            bookingMeta.Id,
                            effectiveCode,
                            nameof(BookingStatus.Confirmed),
                            "DuplicatePaymentAfterConfirm",
                            AlreadyProcessed: false,
                            Message: dupReason),
                        null);
                }

                // Otherwise (Underpaid / Overpaid / LateAfterExpiry / NotPayableState): transition to RefundRequired & record transaction.
                var txOutcome = paidAmount < latest.TotalAmount
                    ? "Underpaid"
                    : paidAmount > latest.TotalAmount
                        ? "Overpaid"
                        : latest.Status == BookingStatus.Expired ||
                          (latest.Status == BookingStatus.AwaitingPayment && latest.PaymentExpiresAt <= now)
                            ? "LateAfterExpiry"
                            : "NotPayableState";

                var issueReason = txOutcome switch
                {
                    "Underpaid" => $"Chuyển thiếu tiền: nhận {paidAmount:N0} đ / cần {latest.TotalAmount:N0} đ. Chờ Admin đối soát/hoàn tiền.",
                    "Overpaid" => $"Chuyển dư tiền: nhận {paidAmount:N0} đ / cần {latest.TotalAmount:N0} đ. Chờ Admin đối soát/hoàn tiền.",
                    "LateAfterExpiry" => "Tiền chuyển khoản đến sau khi hết thời gian giữ vé 5 phút. Đơn chuyển sang chờ hoàn tiền.",
                    _ => $"Nhận tiền {paidAmount:N0} đ khi đơn đang ở trạng thái {latest.Status}. Chờ Admin kiểm tra hoàn tiền."
                };

                var restoreTickets = false;
                if (db.Database.IsRelational())
                {
                    // Atomically release reserved tickets ONLY if we are the one transitioning from AwaitingPayment -> RefundRequired.
                    var releasedFromHold = await db.Bookings
                        .Where(b => b.Id == bookingMeta.Id && b.Status == BookingStatus.AwaitingPayment)
                        .ExecuteUpdateAsync(s => s
                            .SetProperty(b => b.Status, BookingStatus.RefundRequired)
                            .SetProperty(b => b.RejectionReason, issueReason), ct);

                    if (releasedFromHold == 1)
                    {
                        restoreTickets = true;
                    }
                    else
                    {
                        await db.Bookings
                            .Where(b => b.Id == bookingMeta.Id &&
                                        (b.Status == BookingStatus.Expired ||
                                         b.Status == BookingStatus.Cancelled ||
                                         b.Status == BookingStatus.RefundRequired))
                            .ExecuteUpdateAsync(s => s
                                .SetProperty(b => b.Status, BookingStatus.RefundRequired)
                                .SetProperty(b => b.RejectionReason, issueReason), ct);
                    }

                    if (restoreTickets)
                    {
                        await db.Events
                            .Where(e => e.Id == bookingMeta.EventId)
                            .ExecuteUpdateAsync(s => s.SetProperty(
                                e => e.AvailableTickets,
                                e => e.AvailableTickets + bookingMeta.Quantity > e.TotalTickets
                                    ? e.TotalTickets
                                    : e.AvailableTickets + bookingMeta.Quantity), ct);
                    }
                }
                else
                {
                    var entity = await db.Bookings.Include(b => b.Event).FirstAsync(b => b.Id == bookingMeta.Id, ct);
                    if (entity.Status == BookingStatus.AwaitingPayment)
                    {
                        restoreTickets = true;
                        if (entity.Event is not null)
                        {
                            entity.Event.AvailableTickets = Math.Min(
                                entity.Event.TotalTickets,
                                entity.Event.AvailableTickets + entity.Quantity);
                        }
                    }

                    entity.Status = BookingStatus.RefundRequired;
                    entity.RejectionReason = issueReason;
                }

                await db.PaymentTransactions.AddAsync(new PaymentTransaction
                {
                    Id = Guid.NewGuid(),
                    BookingId = bookingMeta.Id,
                    Provider = provider,
                    ExternalTransactionId = normalizedTxId,
                    PaymentCode = effectiveCode,
                    ExpectedAmount = latest.TotalAmount,
                    PaidAmount = paidAmount,
                    Outcome = txOutcome,
                    Note = AppendNote(issueReason, note),
                    ReceivedAt = now
                }, ct);

                var evSnapshot = await db.Events
                    .AsNoTracking()
                    .Where(e => e.Id == bookingMeta.EventId)
                    .Select(e => new { e.AvailableTickets, e.TotalTickets })
                    .FirstOrDefaultAsync(ct);

                await AddOutcomeOutboxAsync(
                    bookingMeta.Id,
                    bookingMeta.EventId,
                    bookingMeta.UserId,
                    bookingMeta.Quantity,
                    nameof(BookingStatus.RefundRequired),
                    issueReason,
                    evSnapshot?.AvailableTickets ?? 0,
                    evSnapshot?.TotalTickets ?? 0,
                    bookingMeta.CorrelationId,
                    now,
                    ct);

                await db.SaveChangesAsync(ct);
                if (transaction is not null)
                {
                    await transaction.CommitAsync(ct);
                }

                logger.LogWarning(
                    "Payment issue {Outcome} on Booking {BookingId} (PaymentCode: {Code}, Paid: {Paid}, Expected: {Expected}). Marked RefundRequired.",
                    txOutcome, bookingMeta.Id, effectiveCode, paidAmount, latest.TotalAmount);

                return new PaymentAttemptResult(
                    StatusCodes.Status200OK,
                    new PaymentProcessResponse(
                        bookingMeta.Id,
                        effectiveCode,
                        nameof(BookingStatus.RefundRequired),
                        txOutcome,
                        AlreadyProcessed: false,
                        Message: issueReason),
                    null);
            });
        }
        catch (DbUpdateException ex) when (IsUniqueConstraintViolation(ex) && normalizedTxId is not null)
        {
            var existingTx = await db.PaymentTransactions
                .AsNoTracking()
                .Include(t => t.Booking)
                .FirstOrDefaultAsync(t => t.ExternalTransactionId == normalizedTxId, ct);

            if (existingTx is not null)
            {
                return new PaymentAttemptResult(
                    StatusCodes.Status200OK,
                    new PaymentProcessResponse(
                        existingTx.BookingId,
                        existingTx.PaymentCode,
                        existingTx.Booking?.Status.ToString() ?? string.Empty,
                        existingTx.Outcome,
                        AlreadyProcessed: true,
                        Message: "Giao dịch thanh toán này đã được xử lý đồng thời trước đó (idempotent)."),
                    null);
            }

            throw;
        }
    }

    private async Task<PaymentAttemptResult> CompleteConfirmedPaymentAsync(
        Guid bookingId,
        Guid eventId,
        Guid userId,
        int quantity,
        string correlationId,
        string paymentCode,
        decimal expectedAmount,
        decimal paidAmount,
        string provider,
        string? externalTransactionId,
        string? note,
        DateTimeOffset now,
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? transaction,
        CancellationToken ct)
    {
        var existingPasses = await db.TicketPasses
            .AsNoTracking()
            .AnyAsync(p => p.BookingId == bookingId, ct);

        if (!existingPasses)
        {
            var passes = TicketPassFactory.CreateForBooking(bookingId, eventId, userId, quantity, now);
            await db.TicketPasses.AddRangeAsync(passes, ct);
        }

        await db.PaymentTransactions.AddAsync(new PaymentTransaction
        {
            Id = Guid.NewGuid(),
            BookingId = bookingId,
            Provider = provider,
            ExternalTransactionId = externalTransactionId,
            PaymentCode = paymentCode,
            ExpectedAmount = expectedAmount,
            PaidAmount = paidAmount,
            Outcome = "Matched",
            Note = AppendNote("Thanh toán khớp số tiền; đã xác nhận đơn và cấp vé QR.", note),
            ReceivedAt = now
        }, ct);

        var evSnapshot = await db.Events
            .AsNoTracking()
            .Where(e => e.Id == eventId)
            .Select(e => new { e.AvailableTickets, e.TotalTickets })
            .FirstOrDefaultAsync(ct);

        await AddOutcomeOutboxAsync(
            bookingId,
            eventId,
            userId,
            quantity,
            nameof(BookingStatus.Confirmed),
            null,
            evSnapshot?.AvailableTickets ?? 0,
            evSnapshot?.TotalTickets ?? 0,
            correlationId,
            now,
            ct);

        await db.SaveChangesAsync(ct);
        if (transaction is not null)
        {
            await transaction.CommitAsync(ct);
        }

        logger.LogInformation(
            "Payment confirmed for Booking {BookingId} (PaymentCode: {PaymentCode}, Amount: {PaidAmount}); issued {Quantity} QR ticket pass(es).",
            bookingId, paymentCode, paidAmount, quantity);

        return new PaymentAttemptResult(
            StatusCodes.Status200OK,
            new PaymentProcessResponse(
                bookingId,
                paymentCode,
                nameof(BookingStatus.Confirmed),
                "Matched",
                AlreadyProcessed: false,
                Message: $"Thanh toán {paidAmount:N0} đ thành công! Đã cấp {quantity} mã vé điện tử QR."),
            null);
    }

    private async Task AddOutcomeOutboxAsync(
        Guid bookingId,
        Guid eventId,
        Guid userId,
        int quantity,
        string status,
        string? rejectionReason,
        int availableTickets,
        int totalTickets,
        string correlationId,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var outcomeEvent = new BookingOutcomeEvent(
            MessageId: Guid.NewGuid(),
            BookingId: bookingId,
            EventId: eventId,
            UserId: userId,
            Quantity: quantity,
            Status: status,
            RejectionReason: rejectionReason,
            AvailableTickets: availableTickets,
            TotalTickets: totalTickets,
            CorrelationId: correlationId,
            OccurredAt: now);

        await db.OutboxMessages.AddAsync(new OutboxMessage
        {
            Id = outcomeEvent.MessageId,
            EventType = nameof(BookingOutcomeEvent),
            Payload = JsonSerializer.Serialize(outcomeEvent),
            CorrelationId = correlationId,
            CreatedAt = now
        }, ct);
    }

    private static string AppendNote(string primary, string? extra)
    {
        if (string.IsNullOrWhiteSpace(extra))
        {
            return primary.Length > 300 ? primary[..300] : primary;
        }

        var combined = $"{primary} ({extra.Trim()})";
        return combined.Length > 300 ? combined[..300] : combined;
    }

    private static bool IsUniqueConstraintViolation(DbUpdateException ex)
    {
        for (var current = ex.InnerException; current is not null; current = current.InnerException)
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
