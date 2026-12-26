using Microsoft.EntityFrameworkCore;
using Ticket.Shared.Contracts;
using Ticket.Shared.Data;
using Ticket.Shared.Entities;

namespace Audit.Worker.Services;

public enum AuditProcessOutcome
{
    Recorded,
    DuplicateSkipped
}

public class AuditProcessor(
    IServiceScopeFactory scopeFactory,
    ILogger<AuditProcessor> logger)
{
    private const string ConsumerName = "Audit.Worker";

    public async Task<AuditProcessOutcome> ProcessAsync(
        BookingOutcomeEvent evt,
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
                    .AnyAsync(p => p.MessageId == evt.MessageId, cancellationToken);

                if (alreadyProcessed)
                {
                    if (transaction is not null)
                    {
                        await transaction.RollbackAsync(cancellationToken);
                    }

                    logger.LogInformation(
                        "Skipping duplicate Audit MessageId {MessageId} for Booking {BookingId} (CorrelationId: {CorrelationId}).",
                        evt.MessageId, evt.BookingId, evt.CorrelationId);

                    return AuditProcessOutcome.DuplicateSkipped;
                }

                var action = $"Booking{evt.Status}";
                var cleanReason = string.IsNullOrWhiteSpace(evt.RejectionReason)
                    ? null
                    : evt.RejectionReason.Trim().TrimEnd('.');
                var detail = string.IsNullOrWhiteSpace(cleanReason)
                    ? $"Trạng thái: {evt.Status}. Số vé giao dịch: {evt.Quantity}. Tồn kho sau xử lý: {evt.AvailableTickets}/{evt.TotalTickets}."
                    : $"Trạng thái: {evt.Status}. Lý do: {cleanReason}. Tồn kho: {evt.AvailableTickets}/{evt.TotalTickets}.";

                if (detail.Length > 500)
                {
                    detail = detail[..500];
                }

                var now = DateTimeOffset.UtcNow;

                await db.AuditLogs.AddAsync(new AuditLog
                {
                    Id = Guid.NewGuid(),
                    Action = action,
                    BookingId = evt.BookingId,
                    EventId = evt.EventId,
                    UserId = evt.UserId,
                    Quantity = evt.Quantity,
                    Detail = detail,
                    CorrelationId = evt.CorrelationId,
                    OccurredAt = evt.OccurredAt == default ? now : evt.OccurredAt
                }, cancellationToken);

                await db.ProcessedMessages.AddAsync(new ProcessedMessage
                {
                    MessageId = evt.MessageId,
                    ConsumerName = ConsumerName,
                    ProcessedAt = now
                }, cancellationToken);

                await db.SaveChangesAsync(cancellationToken);
                if (transaction is not null)
                {
                    await transaction.CommitAsync(cancellationToken);
                }

                logger.LogInformation(
                    "Audit recorded: {Action} for Booking {BookingId} (CorrelationId: {CorrelationId}).",
                    action, evt.BookingId, evt.CorrelationId);

                return AuditProcessOutcome.Recorded;
            }
            catch (DbUpdateException ex) when (IsPrimaryKeyViolation(ex))
            {
                if (transaction is not null)
                {
                    await transaction.RollbackAsync(cancellationToken);
                }

                logger.LogInformation(
                    "Concurrent duplicate Audit MessageId {MessageId} rolled back safely (CorrelationId: {CorrelationId}).",
                    evt.MessageId, evt.CorrelationId);

                return AuditProcessOutcome.DuplicateSkipped;
            }
        });
    }

    private static bool IsPrimaryKeyViolation(DbUpdateException ex)
    {
        var message = ex.InnerException?.Message ?? ex.Message;
        return message.Contains("PRIMARY KEY", StringComparison.OrdinalIgnoreCase)
            || message.Contains("UNIQUE constraint failed", StringComparison.OrdinalIgnoreCase)
            || message.Contains("duplicate key", StringComparison.OrdinalIgnoreCase);
    }
}
