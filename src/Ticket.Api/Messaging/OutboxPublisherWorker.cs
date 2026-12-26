using System.Runtime.ExceptionServices;
using Ticket.Shared.Contracts;
using Ticket.Shared.Data;
using Ticket.Shared.Entities;
using Ticket.Shared.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Ticket.Api.Messaging;

public class OutboxPublisherWorker(
    IServiceScopeFactory scopeFactory,
    IRabbitMqPublisher publisher,
    ILogger<OutboxPublisherWorker> logger) : BackgroundService
{
    private const int BatchSize = 20;
    public const int MaxOutboxRetries = 10;
    private static readonly TimeSpan IdleDelay = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan ErrorRetryDelay = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("OutboxPublisherWorker started.");

        while (!stoppingToken.IsCancellationRequested)
        {
            var delay = IdleDelay;

            try
            {
                var processed = await PublishPendingBatchAsync(stoppingToken);
                if (processed == BatchSize)
                {
                    continue;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Outbox publish cycle failed. Will retry in {DelaySeconds}s.", ErrorRetryDelay.TotalSeconds);
                delay = ErrorRetryDelay;
            }

            await Task.Delay(delay, stoppingToken);
        }

        logger.LogInformation("OutboxPublisherWorker stopped.");
    }

    public async Task<int> PublishPendingBatchAsync(CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();

        if (db.Database.IsSqlServer())
        {
            var strategy = db.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync(async () =>
            {
                db.ChangeTracker.Clear();
                await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);

                var pendingMessages = await db.OutboxMessages
                    .FromSqlRaw(
                        "SELECT TOP (20) * FROM OutboxMessages WITH (UPDLOCK, READPAST) " +
                        "WHERE PublishedAt IS NULL AND IsFailed = 0 ORDER BY CreatedAt")
                    .ToListAsync(cancellationToken);

                var (publishedCount, firstError) = await ProcessMessagesAsync(db, pendingMessages, cancellationToken);
                await db.SaveChangesAsync(cancellationToken);
                await tx.CommitAsync(cancellationToken);

                if (publishedCount == 0 && firstError is not null)
                {
                    ExceptionDispatchInfo.Capture(firstError).Throw();
                }

                return publishedCount;
            });
        }

        var nonSqlPending = await db.OutboxMessages
            .Where(m => m.PublishedAt == null && !m.IsFailed)
            .OrderBy(m => m.CreatedAt)
            .Take(BatchSize)
            .ToListAsync(cancellationToken);

        var (nonSqlPublished, nonSqlFirstError) = await ProcessMessagesAsync(db, nonSqlPending, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);

        if (nonSqlPublished == 0 && nonSqlFirstError is not null)
        {
            ExceptionDispatchInfo.Capture(nonSqlFirstError).Throw();
        }

        return nonSqlPublished;
    }

    private async Task<(int PublishedCount, Exception? FirstError)> ProcessMessagesAsync(
        TicketingDbContext db,
        IReadOnlyList<OutboxMessage> pendingMessages,
        CancellationToken cancellationToken)
    {
        var publishedCount = 0;
        Exception? firstError = null;

        foreach (var message in pendingMessages)
        {
            try
            {
                var (exchange, routingKey) = ResolveDestination(message);

                await publisher.PublishJsonAsync(
                    exchange,
                    routingKey,
                    message.Id,
                    message.CorrelationId,
                    message.Payload,
                    cancellationToken);

                message.PublishedAt = DateTimeOffset.UtcNow;
                message.LastError = null;
                publishedCount++;

                logger.LogInformation(
                    "Published OutboxMessage {MessageId} ({EventType}) to {Exchange} with publisher confirm (CorrelationId: {CorrelationId}).",
                    message.Id, message.EventType, exchange, message.CorrelationId);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                message.RetryCount += 1;
                message.LastError = ex.Message.Length > 500 ? ex.Message[..500] : ex.Message;
                if (message.RetryCount >= MaxOutboxRetries)
                {
                    message.IsFailed = true;
                }

                firstError ??= ex;

                logger.LogWarning(
                    ex,
                    "Failed to publish OutboxMessage {MessageId} (RetryCount: {RetryCount}, IsFailed: {IsFailed}, CorrelationId: {CorrelationId}).",
                    message.Id, message.RetryCount, message.IsFailed, message.CorrelationId);
            }
        }

        return (publishedCount, firstError);
    }

    private static (string Exchange, string RoutingKey) ResolveDestination(OutboxMessage message) =>
        message.EventType == nameof(BookingOutcomeEvent)
            ? (RabbitMqConstants.EventsExchange, string.Empty)
            : (RabbitMqConstants.ExchangeName, RabbitMqConstants.BookingRoutingKey);
}
