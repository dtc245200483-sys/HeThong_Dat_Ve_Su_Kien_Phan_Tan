using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using Ticket.Api.Hubs;
using Ticket.Shared.Contracts;
using Ticket.Shared.Messaging;

namespace Ticket.Api.Messaging;

public class RealtimeNotificationWorker(
    IOptions<RabbitMqOptions> rabbitOptions,
    IHubContext<TicketHub> hubContext,
    ILogger<RealtimeNotificationWorker> logger) : BackgroundService
{
    private readonly RabbitMqOptions _rabbitOptions = rabbitOptions.Value;
    private static readonly TimeSpan ReconnectDelay = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("RealtimeNotificationWorker started (listening for fanout events -> SignalR).");

        while (!stoppingToken.IsCancellationRequested)
        {
            IConnection? connection = null;
            IChannel? channel = null;

            try
            {
                var factory = new ConnectionFactory
                {
                    HostName = _rabbitOptions.Host,
                    Port = _rabbitOptions.Port,
                    UserName = _rabbitOptions.UserName,
                    Password = _rabbitOptions.Password,
                    VirtualHost = _rabbitOptions.VirtualHost,
                    AutomaticRecoveryEnabled = true
                };

                connection = await factory.CreateConnectionAsync(stoppingToken);
                channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);

                await RabbitMqTopology.DeclareAsync(channel, stoppingToken);
                await channel.BasicQosAsync(prefetchSize: 0, prefetchCount: 20, global: false, stoppingToken);

                var connectionClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                connection.ConnectionShutdownAsync += (_, args) =>
                {
                    logger.LogWarning("Realtime RabbitMQ connection shut down: {ReplyText}", args.ReplyText);
                    connectionClosed.TrySetResult();
                    return Task.CompletedTask;
                };

                var consumer = new AsyncEventingBasicConsumer(channel);
                consumer.ReceivedAsync += async (_, ea) =>
                {
                    await HandleMessageAsync(channel, ea, stoppingToken);
                };

                await channel.BasicConsumeAsync(
                    queue: RabbitMqConstants.RealtimeQueue,
                    autoAck: false,
                    consumer: consumer,
                    cancellationToken: stoppingToken);

                logger.LogInformation(
                    "RealtimeNotificationWorker consuming '{Queue}' for SignalR Hub '/hubs/tickets'.",
                    RabbitMqConstants.RealtimeQueue);

                using var reg = stoppingToken.Register(() => connectionClosed.TrySetResult());
                await connectionClosed.Task;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(
                    ex,
                    "Realtime RabbitMQ connection error. Retrying in {DelaySeconds}s...",
                    ReconnectDelay.TotalSeconds);
            }
            finally
            {
                if (channel is not null)
                {
                    await channel.DisposeAsync();
                }

                if (connection is not null)
                {
                    await connection.DisposeAsync();
                }
            }

            if (!stoppingToken.IsCancellationRequested)
            {
                await Task.Delay(ReconnectDelay, stoppingToken);
            }
        }

        logger.LogInformation("RealtimeNotificationWorker stopped.");
    }

    private async Task HandleMessageAsync(
        IChannel channel,
        BasicDeliverEventArgs ea,
        CancellationToken stoppingToken)
    {
        BookingOutcomeEvent? evt;
        try
        {
            var json = Encoding.UTF8.GetString(ea.Body.Span);
            evt = JsonSerializer.Deserialize<BookingOutcomeEvent>(json);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Invalid JSON in realtime queue (DeliveryTag: {DeliveryTag}); discarding.", ea.DeliveryTag);
            await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false, stoppingToken);
            return;
        }

        if (evt is null)
        {
            await channel.BasicAckAsync(ea.DeliveryTag, multiple: false, stoppingToken);
            return;
        }

        try
        {
            await hubContext.Clients.All.SendAsync(
                "InventoryUpdated",
                evt.EventId,
                evt.AvailableTickets,
                evt.TotalTickets,
                stoppingToken);

            await hubContext.Clients.User(evt.UserId.ToString()).SendAsync(
                "BookingStatusUpdated",
                evt.BookingId,
                evt.EventId,
                evt.UserId,
                evt.Status,
                evt.RejectionReason,
                evt.OccurredAt,
                stoppingToken);

            if (evt.WalletBalance.HasValue)
            {
                await hubContext.Clients.User(evt.UserId.ToString()).SendAsync(
                    "WalletBalanceUpdated",
                    evt.UserId,
                    evt.WalletBalance.Value,
                    stoppingToken);
            }

            await hubContext.Clients.Group(TicketHub.AdminsGroup).SendAsync(
                "BookingStatusUpdated",
                evt.BookingId,
                evt.EventId,
                evt.UserId,
                evt.Status,
                evt.RejectionReason,
                evt.OccurredAt,
                stoppingToken);

            await channel.BasicAckAsync(ea.DeliveryTag, multiple: false, stoppingToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
        {
            logger.LogWarning(
                ex,
                "Failed broadcasting SignalR event for Booking {BookingId} (CorrelationId: {CorrelationId}).",
                evt.BookingId, evt.CorrelationId);
            await channel.BasicAckAsync(ea.DeliveryTag, multiple: false, stoppingToken);
        }
    }
}
