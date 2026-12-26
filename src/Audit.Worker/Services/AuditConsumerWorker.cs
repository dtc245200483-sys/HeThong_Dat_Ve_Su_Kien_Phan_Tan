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
    private const string RetryHeader = "x-retry-count";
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
                    await HandleDeliveryAsync(channel, ea, stoppingToken);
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
        BasicDeliverEventArgs ea,
        CancellationToken stoppingToken)
    {
        var retryCount = GetRetryCount(ea.BasicProperties?.Headers);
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
                "Audit processing error for Booking {BookingId} (Retry {NextRetry}/{MaxRetries}). Re-publishing via EventsExchange.",
                payload.BookingId, retryCount + 1, _workerOptions.MaxRetries);

            await Task.Delay(1000 * (retryCount + 1), stoppingToken);
            var headers = ea.BasicProperties?.Headers is not null
                ? new Dictionary<string, object?>(ea.BasicProperties.Headers)
                : new Dictionary<string, object?>();
            headers[RetryHeader] = retryCount + 1;
            headers["x-last-error"] = ex.Message.Length > 300 ? ex.Message[..300] : ex.Message;

            var props = new BasicProperties
            {
                Persistent = true,
                DeliveryMode = DeliveryModes.Persistent,
                ContentType = "application/json",
                MessageId = ea.BasicProperties?.MessageId ?? payload.MessageId.ToString(),
                CorrelationId = ea.BasicProperties?.CorrelationId ?? payload.CorrelationId,
                Headers = headers
            };

            // Publish directly back to AuditQueue (default exchange) to avoid re-fanning out to SignalR.
            await channel.BasicPublishAsync(
                exchange: string.Empty,
                routingKey: RabbitMqConstants.AuditQueue,
                mandatory: false,
                basicProperties: props,
                body: ea.Body,
                cancellationToken: stoppingToken);

            await channel.BasicAckAsync(ea.DeliveryTag, multiple: false, stoppingToken);
        }
    }

    private static int GetRetryCount(IDictionary<string, object?>? headers)
    {
        if (headers is null || !headers.TryGetValue(RetryHeader, out var raw) || raw is null)
        {
            return 0;
        }

        return raw switch
        {
            int i => i,
            long l => (int)l,
            short s => s,
            byte b => b,
            byte[] bytes when int.TryParse(Encoding.UTF8.GetString(bytes), out var parsed) => parsed,
            string str when int.TryParse(str, out var parsed) => parsed,
            _ => 0
        };
    }
}
