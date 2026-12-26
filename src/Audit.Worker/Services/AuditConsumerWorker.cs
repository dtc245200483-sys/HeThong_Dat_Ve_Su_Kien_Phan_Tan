using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using Ticket.Shared.Contracts;
using Ticket.Shared.Messaging;

namespace Audit.Worker.Services;

public class AuditConsumerWorker(
    IOptions<RabbitMqOptions> rabbitOptions,
    IOptions<AuditWorkerOptions> workerOptions,
    AuditProcessor processor,
    AuditHealthState healthState,
    ILogger<AuditConsumerWorker> logger) : BackgroundService
{
    private readonly RabbitMqOptions _rabbitOptions = rabbitOptions.Value;
    private readonly AuditWorkerOptions _workerOptions = workerOptions.Value;
    private static readonly TimeSpan ReconnectDelay = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("AuditConsumerWorker starting (MaxRetries: {MaxRetries})...", _workerOptions.MaxRetries);

        while (!stoppingToken.IsCancellationRequested)
        {
            IConnection? connection = null;
            IChannel? channel = null;
            IChannel? retryChannel = null;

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
                retryChannel = await connection.CreateChannelAsync(
                    new CreateChannelOptions(
                        publisherConfirmationsEnabled: true,
                        publisherConfirmationTrackingEnabled: true),
                    stoppingToken);

                await RabbitMqTopology.DeclareAsync(channel, stoppingToken);
                await channel.BasicQosAsync(prefetchSize: 0, prefetchCount: 1, global: false, stoppingToken);

                var connectionClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                connection.ConnectionShutdownAsync += (_, args) =>
                {
                    healthState.MarkDisconnected(args.ReplyText);
                    logger.LogWarning("Audit RabbitMQ connection shut down: {ReplyText}", args.ReplyText);
                    connectionClosed.TrySetResult();
                    return Task.CompletedTask;
                };

                var consumer = new AsyncEventingBasicConsumer(channel);
                consumer.ReceivedAsync += async (_, ea) =>
                {
                    await HandleDeliveryAsync(channel, retryChannel, ea, stoppingToken);
                };

                await channel.BasicConsumeAsync(
                    queue: RabbitMqConstants.AuditQueue,
                    autoAck: false,
                    consumer: consumer,
                    cancellationToken: stoppingToken);

                healthState.MarkConnected();
                logger.LogInformation(
                    "AuditConsumerWorker listening on queue '{Queue}' at {Host}:{Port}.",
                    RabbitMqConstants.AuditQueue, _rabbitOptions.Host, _rabbitOptions.Port);

                using var reg = stoppingToken.Register(() => connectionClosed.TrySetResult());
                await connectionClosed.Task;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                healthState.MarkDisconnected(ex.Message);
                logger.LogWarning(
                    ex,
                    "Audit RabbitMQ connection error. Retrying in {DelaySeconds}s...",
                    ReconnectDelay.TotalSeconds);
            }
            finally
            {
                healthState.MarkDisconnected("disposing channel");

                if (retryChannel is not null)
                {
                    await retryChannel.DisposeAsync();
                }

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

        logger.LogInformation("AuditConsumerWorker stopped.");
    }

    private async Task HandleDeliveryAsync(
        IChannel channel,
        IChannel retryChannel,
        BasicDeliverEventArgs ea,
        CancellationToken stoppingToken)
    {
        var retryCount = AuditRetryHelper.GetRetryCount(ea.BasicProperties?.Headers);
        BookingOutcomeEvent? payload;

        try
        {
            var json = Encoding.UTF8.GetString(ea.Body.Span);
            payload = JsonSerializer.Deserialize<BookingOutcomeEvent>(json);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Invalid JSON payload on Audit DeliveryTag {DeliveryTag}; sending to DLQ.", ea.DeliveryTag);
            await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false, stoppingToken);
            return;
        }

        if (payload is null)
        {
            logger.LogError("Empty payload on Audit DeliveryTag {DeliveryTag}; sending to DLQ.", ea.DeliveryTag);
            await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false, stoppingToken);
            return;
        }

        using var scope = logger.BeginScope(new Dictionary<string, object>
        {
            ["CorrelationId"] = payload.CorrelationId,
            ["BookingId"] = payload.BookingId,
            ["MessageId"] = payload.MessageId
        });

        try
        {
            await processor.ProcessAsync(payload, stoppingToken);
            await channel.BasicAckAsync(ea.DeliveryTag, multiple: false, stoppingToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
        {
            if (retryCount >= _workerOptions.MaxRetries)
            {
                logger.LogError(
                    ex,
                    "Audit processing failed after {MaxRetries} retries for Booking {BookingId}; sending to '{Dlq}'.",
                    _workerOptions.MaxRetries, payload.BookingId, RabbitMqConstants.AuditDeadLetterQueue);

                await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false, stoppingToken);
                return;
            }

            logger.LogWarning(
                ex,
                "Audit processing error for Booking {BookingId} (Retry {NextRetry}/{MaxRetries}). Scheduling delayed retry via '{RetryQueue}'.",
                payload.BookingId, retryCount + 1, _workerOptions.MaxRetries, RabbitMqConstants.AuditRetryQueue);

            var props = AuditRetryHelper.BuildRetryProperties(ea.BasicProperties, retryCount + 1, ex.Message, retryDelayMs: 1000);

            await retryChannel.BasicPublishAsync(
                exchange: string.Empty,
                routingKey: RabbitMqConstants.AuditRetryQueue,
                mandatory: false,
                basicProperties: props,
                body: ea.Body,
                cancellationToken: stoppingToken);

            await channel.BasicAckAsync(ea.DeliveryTag, multiple: false, stoppingToken);
        }
    }
}
