using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Ticket.Shared.Contracts;
using Ticket.Shared.Data;
using Ticket.Shared.Entities;
using Ticket.Shared.Messaging;

namespace Booking.Worker.Services;

public enum BookingProcessOutcome
{
    Confirmed,
    AwaitingPayment,
    Rejected,
    DuplicateSkipped,
    AlreadyProcessed,
    BookingNotFound
}

public class BookingProcessor(
    IServiceScopeFactory scopeFactory,
    ILogger<BookingProcessor> logger,
    IOptions<PaymentOptions>? paymentOptions = null)
{
    private const string ConsumerName = "Booking.Worker";
    private readonly PaymentOptions _paymentOptions = paymentOptions?.Value ?? new PaymentOptions();

    public async Task<BookingProcessOutcome> ProcessAsync(
        BookingRequestedEvent message,
        CancellationToken cancellationToken = default)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();

        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();

            await using var transaction = db.Database.IsRelational()
                ? await db.Database.BeginTransactionAsync(cancellationToken)
                : null;

            try
            {
                var alreadyProcessed = await db.ProcessedMessages
                    .AsNoTracking()
                    .AnyAsync(p => p.MessageId == message.MessageId, cancellationToken);

                if (alreadyProcessed)
                {
                    if (transaction is not null)
                    {
                        await transaction.RollbackAsync(cancellationToken);
                    }

                    logger.LogInformation(
                        "Skipping duplicate MessageId {MessageId} for Booking {BookingId} (CorrelationId: {CorrelationId}).",
                        message.MessageId, message.BookingId, message.CorrelationId);

                    return BookingProcessOutcome.DuplicateSkipped;
                }

                var booking = await db.Bookings
                    .FirstOrDefaultAsync(b => b.Id == message.BookingId, cancellationToken);

                if (booking is null)
                {
                    if (transaction is not null)
                    {
                        await transaction.RollbackAsync(cancellationToken);
                    }

                    logger.LogWarning(
                        "Booking {BookingId} not found for MessageId {MessageId} (CorrelationId: {CorrelationId}).",
                        message.BookingId, message.MessageId, message.CorrelationId);

                    return BookingProcessOutcome.BookingNotFound;
                }

                var now = DateTimeOffset.UtcNow;

                if (booking.Status != BookingStatus.Pending)
                {
                    await db.ProcessedMessages.AddAsync(new ProcessedMessage
                    {
                        MessageId = message.MessageId,
                        ConsumerName = ConsumerName,
                        ProcessedAt = now
                    }, cancellationToken);

                    await db.SaveChangesAsync(cancellationToken);
                    if (transaction is not null)
                    {
                        await transaction.CommitAsync(cancellationToken);
                    }

                    logger.LogInformation(
                        "Booking {BookingId} is already in status {Status}; marked MessageId {MessageId} processed (CorrelationId: {CorrelationId}).",
                        booking.Id, booking.Status, message.MessageId, message.CorrelationId);

                    return BookingProcessOutcome.AlreadyProcessed;
                }

                BookingProcessOutcome outcome;

                if (message.Quantity <= 0)
                {
                    booking.Status = BookingStatus.Rejected;
                    booking.RejectionReason = "Số lượng vé yêu cầu không hợp lệ.";
                    booking.ProcessedAt = now;
                    outcome = BookingProcessOutcome.Rejected;
                }
                else
                {
                    // Atomically lock & deduct Events inventory first so concurrent workers serialize quota checks on the same event.
                    var affectedRows = await db.Events
                        .Where(e =>
                            e.Id == message.EventId &&
                            e.IsOpen &&
                            e.MaxTicketsPerUser > 0 &&
                            e.AvailableTickets >= message.Quantity)
                        .ExecuteUpdateAsync(setters => setters.SetProperty(
                            e => e.AvailableTickets,
                            e => e.AvailableTickets - message.Quantity), cancellationToken);

                    if (affectedRows > 0)
                    {
                        var evMeta = await db.Events
                            .AsNoTracking()
                            .Where(e => e.Id == message.EventId)
                            .Select(e => new { e.MaxTicketsPerUser, e.Price })
                            .FirstOrDefaultAsync(cancellationToken);

                        var maxPerUser = evMeta?.MaxTicketsPerUser ?? 0;
                        var unitPrice = evMeta?.Price ?? 0m;

                        // Safeguard #2: quota must count Pending, AwaitingPayment, and Confirmed tickets together.
                        var activeQty = await db.Bookings
                            .AsNoTracking()
                            .Where(b =>
                                b.EventId == message.EventId &&
                                b.UserId == booking.UserId &&
                                BookingStatusRules.QuotaBlocking.Contains(b.Status) &&
                                b.Id != booking.Id)
                            .SumAsync(b => (int?)b.Quantity, cancellationToken) ?? 0;

                        if (maxPerUser <= 0 || activeQty + message.Quantity > maxPerUser)
                        {
                            await db.Events
                                .Where(e => e.Id == message.EventId)
                                .ExecuteUpdateAsync(setters => setters.SetProperty(
                                    e => e.AvailableTickets,
                                    e => e.AvailableTickets + message.Quantity > e.TotalTickets
                                        ? e.TotalTickets
                                        : e.AvailableTickets + message.Quantity), cancellationToken);

                            booking.Status = BookingStatus.Rejected;
                            booking.RejectionReason = maxPerUser <= 0
                                ? "Sự kiện hiện tạm khóa quyền đặt mới cho tài khoản khách."
                                : $"Vượt giới hạn tối đa {maxPerUser} vé mỗi tài khoản cho sự kiện này (đã đặt/giữ {activeQty} vé).";
                            booking.ProcessedAt = now;
                            outcome = BookingProcessOutcome.Rejected;
                        }
                        else
                        {
                            booking.TotalAmount = Math.Max(0m, unitPrice * message.Quantity);
                            booking.RejectionReason = null;
                            booking.ProcessedAt = now;

                            if (booking.TotalAmount <= 0m)
                            {
                                // Free event: skip QR payment and issue electronic tickets immediately.
                                booking.Status = BookingStatus.Confirmed;
                                booking.PaidAt = now;

                                var passes = TicketPassFactory.CreateForBooking(
                                    booking.Id, booking.EventId, booking.UserId, booking.Quantity, now);
                                await db.TicketPasses.AddRangeAsync(passes, cancellationToken);

                                outcome = BookingProcessOutcome.Confirmed;
                            }
                            else
                            {
                                var holdMinutes = Math.Clamp(_paymentOptions.HoldMinutes, 1, 1440);
                                booking.Status = BookingStatus.AwaitingPayment;
                                booking.PaymentCode = await GenerateUniquePaymentCodeAsync(db, cancellationToken);
                                booking.PaymentExpiresAt = now.AddMinutes(holdMinutes);

                                outcome = BookingProcessOutcome.AwaitingPayment;
                            }
                        }
                    }
                    else
                    {
                        var evState = await db.Events
                            .AsNoTracking()
                            .Where(e => e.Id == message.EventId)
                            .Select(e => new { e.IsOpen, e.MaxTicketsPerUser })
                            .FirstOrDefaultAsync(cancellationToken);

                        booking.Status = BookingStatus.Rejected;
                        booking.RejectionReason = evState is { IsOpen: false }
                            ? "Sự kiện đã tạm đóng bán vé."
                            : evState is { MaxTicketsPerUser: <= 0 }
                                ? "Sự kiện hiện tạm khóa quyền đặt mới cho tài khoản khách."
                                : $"Không đủ vé khả dụng cho sự kiện (yêu cầu {message.Quantity} vé).";
                        booking.ProcessedAt = now;
                        outcome = BookingProcessOutcome.Rejected;
                    }
                }

                await db.ProcessedMessages.AddAsync(new ProcessedMessage
                {
                    MessageId = message.MessageId,
                    ConsumerName = ConsumerName,
                    ProcessedAt = now
                }, cancellationToken);

                var eventSnapshot = await db.Events
                    .AsNoTracking()
                    .Where(e => e.Id == message.EventId)
                    .Select(e => new { e.AvailableTickets, e.TotalTickets })
                    .FirstOrDefaultAsync(cancellationToken);

                var outcomeEvent = new BookingOutcomeEvent(
                    MessageId: Guid.NewGuid(),
                    BookingId: booking.Id,
                    EventId: booking.EventId,
                    UserId: booking.UserId,
                    Quantity: booking.Quantity,
                    Status: booking.Status.ToString(),
                    RejectionReason: booking.RejectionReason,
                    AvailableTickets: eventSnapshot?.AvailableTickets ?? 0,
                    TotalTickets: eventSnapshot?.TotalTickets ?? 0,
                    CorrelationId: message.CorrelationId,
                    OccurredAt: now);

                await db.OutboxMessages.AddAsync(new OutboxMessage
                {
                    Id = outcomeEvent.MessageId,
                    EventType = nameof(BookingOutcomeEvent),
                    Payload = JsonSerializer.Serialize(outcomeEvent),
                    CorrelationId = message.CorrelationId,
                    CreatedAt = now
                }, cancellationToken);

                await db.SaveChangesAsync(cancellationToken);
                if (transaction is not null)
                {
                    await transaction.CommitAsync(cancellationToken);
                }

                logger.LogInformation(
                    "Processed Booking {BookingId} ({Quantity} ticket(s)) -> {Outcome} (PaymentCode: {PaymentCode}, CorrelationId: {CorrelationId}).",
                    booking.Id, message.Quantity, outcome, booking.PaymentCode ?? "-", message.CorrelationId);

                return outcome;
            }
            catch (DbUpdateException ex) when (IsPrimaryKeyViolation(ex))
            {
                if (transaction is not null)
                {
                    await transaction.RollbackAsync(cancellationToken);
                }

                logger.LogInformation(
                    "Concurrent duplicate MessageId {MessageId} rolled back safely (CorrelationId: {CorrelationId}).",
                    message.MessageId, message.CorrelationId);

                return BookingProcessOutcome.DuplicateSkipped;
            }
        });
    }

    private static async Task<string> GenerateUniquePaymentCodeAsync(TicketingDbContext db, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 8; attempt++)
        {
            var code = QrCodeHelper.GeneratePaymentCode();
            var exists = await db.Bookings.AsNoTracking().AnyAsync(b => b.PaymentCode == code, ct);
            if (!exists)
            {
                return code;
            }
        }

        // Fallback guarantees uniqueness even under extreme theoretical collision
        return $"TN{Guid.NewGuid():N}"[..10].ToUpperInvariant();
    }

    private static bool IsPrimaryKeyViolation(DbUpdateException ex)
    {
        var message = ex.InnerException?.Message ?? ex.Message;
        return message.Contains("PRIMARY KEY", StringComparison.OrdinalIgnoreCase)
            || message.Contains("UNIQUE constraint failed", StringComparison.OrdinalIgnoreCase)
            || message.Contains("Cannot insert duplicate key", StringComparison.OrdinalIgnoreCase);
    }
}
