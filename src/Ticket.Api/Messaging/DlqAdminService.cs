using System.Text;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using Ticket.Shared.DTOs;
using Ticket.Shared.Messaging;

namespace Ticket.Api.Messaging;

public interface IDlqAdminService
{
    Task<(int BookingDlqCount, int AuditDlqCount, bool Reachable, string? Error)> GetDlqCountsAsync(CancellationToken ct = default);
    Task<List<DlqMessageDto>> PeekDlqAsync(string? queueName = null, int maxMessages = 20, CancellationToken ct = default);
    Task<DlqReplayResponse> ReplayDlqAsync(string queueName, int maxMessages = 20, CancellationToken ct = default);
}

public sealed class RabbitMqDlqAdminService(
    IOptions<RabbitMqOptions> options,
    ILogger<RabbitMqDlqAdminService> logger) : IDlqAdminService
{
    private readonly RabbitMqOptions _options = options.Value;

    public static bool IsSupportedDlq(string? queueName) =>
        string.Equals(queueName, RabbitMqConstants.DeadLetterQueue, StringComparison.Ordinal) ||
        string.Equals(queueName, RabbitMqConstants.AuditDeadLetterQueue, StringComparison.Ordinal);

    public async Task<(int BookingDlqCount, int AuditDlqCount, bool Reachable, string? Error)> GetDlqCountsAsync(CancellationToken ct = default)
    {
        try
        {
            await using var connection = await OpenConnectionAsync(ct);
            await using var channel = await connection.CreateChannelAsync(cancellationToken: ct);
            await RabbitMqTopology.DeclareAsync(channel, ct);

            var bookingDlq = await channel.QueueDeclarePassiveAsync(RabbitMqConstants.DeadLetterQueue, ct);
            var auditDlq = await channel.QueueDeclarePassiveAsync(RabbitMqConstants.AuditDeadLetterQueue, ct);

            return ((int)bookingDlq.MessageCount, (int)auditDlq.MessageCount, true, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return (0, 0, false, ex.Message);
        }
    }

    public async Task<List<DlqMessageDto>> PeekDlqAsync(string? queueName = null, int maxMessages = 20, CancellationToken ct = default)
    {
        var take = Math.Clamp(maxMessages, 1, 50);
        var queues = string.IsNullOrWhiteSpace(queueName)
            ? new[] { RabbitMqConstants.DeadLetterQueue, RabbitMqConstants.AuditDeadLetterQueue }
            : new[] { queueName };

        var results = new List<DlqMessageDto>();

        try
        {
            await using var connection = await OpenConnectionAsync(ct);
            await using var channel = await connection.CreateChannelAsync(cancellationToken: ct);
            await RabbitMqTopology.DeclareAsync(channel, ct);

            foreach (var queue in queues)
            {
                if (!IsSupportedDlq(queue))
                {
                    continue;
                }

                // Pull without acking; channel disposal returns every message back to the DLQ intact.
                for (var i = 0; i < take; i++)
                {
                    var delivery = await channel.BasicGetAsync(queue, autoAck: false, cancellationToken: ct);
                    if (delivery is null)
                    {
                        break;
                    }

                    var rawPayload = Encoding.UTF8.GetString(delivery.Body.Span);
                    var preview = rawPayload.Length > 200 ? rawPayload[..200] + "..." : rawPayload;
                    var headers = delivery.BasicProperties?.Headers;

                    results.Add(new DlqMessageDto(
                        QueueName: queue,
                        MessageId: delivery.BasicProperties?.MessageId,
                        CorrelationId: delivery.BasicProperties?.CorrelationId,
                        RetryCount: ExtractIntHeader(headers, "x-retry-count"),
                        LastError: ExtractStringHeader(headers, "x-last-error"),
                        PayloadPreview: preview,
                        RawPayload: rawPayload));
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Could not peek DLQ queues from RabbitMQ.");
        }

        return results;
    }

    public static (string Exchange, string RoutingKey) ResolveReplayDestination(string queueName) =>
        queueName == RabbitMqConstants.AuditDeadLetterQueue
            ? (string.Empty, RabbitMqConstants.AuditQueue)
            : (RabbitMqConstants.ExchangeName, RabbitMqConstants.BookingRoutingKey);

    public async Task<DlqReplayResponse> ReplayDlqAsync(string queueName, int maxMessages = 20, CancellationToken ct = default)
    {
        if (!IsSupportedDlq(queueName))
        {
            throw new ArgumentException($"Queue '{queueName}' không nằm trong danh sách DLQ được hỗ trợ.", nameof(queueName));
        }

        var take = Math.Clamp(maxMessages, 1, 100);
        var (exchange, routingKey) = ResolveReplayDestination(queueName);

        await using var connection = await OpenConnectionAsync(ct);
        await using var channel = await connection.CreateChannelAsync(
            new CreateChannelOptions(
                publisherConfirmationsEnabled: true,
                publisherConfirmationTrackingEnabled: true),
            ct);
        await RabbitMqTopology.DeclareAsync(channel, ct);

        var replayed = 0;

        for (var i = 0; i < take; i++)
        {
            var delivery = await channel.BasicGetAsync(queueName, autoAck: false, cancellationToken: ct);
            if (delivery is null)
            {
                break;
            }

            var headers = delivery.BasicProperties?.Headers is not null
                ? new Dictionary<string, object?>(delivery.BasicProperties.Headers)
                : new Dictionary<string, object?>();

            headers["x-retry-count"] = 0;
            headers.Remove("x-last-error");
            headers.Remove("x-death");

            var props = new BasicProperties
            {
                Persistent = true,
                DeliveryMode = DeliveryModes.Persistent,
                ContentType = delivery.BasicProperties?.ContentType ?? "application/json",
                MessageId = delivery.BasicProperties?.MessageId,
                CorrelationId = delivery.BasicProperties?.CorrelationId,
                Timestamp = new AmqpTimestamp(DateTimeOffset.UtcNow.ToUnixTimeSeconds()),
                Headers = headers
            };

            await channel.BasicPublishAsync(
                exchange: exchange,
                routingKey: routingKey,
                mandatory: false,
                basicProperties: props,
                body: delivery.Body,
                cancellationToken: ct);

            await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false, cancellationToken: ct);
            replayed++;
        }

        var targetLabel = string.IsNullOrEmpty(exchange) ? $"hàng đợi '{routingKey}'" : $"'{exchange}'";
        logger.LogInformation("Replayed {Count} message(s) from DLQ '{Queue}' back to {Target}.", replayed, queueName, targetLabel);

        var summary = replayed == 0
            ? $"Hàng đợi '{queueName}' không còn message nào để replay."
            : $"Đã đẩy lại {replayed} message từ '{queueName}' vào {targetLabel} để xử lý lại.";

        return new DlqReplayResponse(queueName, replayed, summary);
    }

    private Task<IConnection> OpenConnectionAsync(CancellationToken ct)
    {
        var factory = new ConnectionFactory
        {
            HostName = _options.Host,
            Port = _options.Port,
            UserName = _options.UserName,
            Password = _options.Password,
            VirtualHost = _options.VirtualHost,
            RequestedConnectionTimeout = TimeSpan.FromSeconds(4)
        };
        return factory.CreateConnectionAsync(ct);
    }

    private static int ExtractIntHeader(IDictionary<string, object?>? headers, string key)
    {
        if (headers is null || !headers.TryGetValue(key, out var raw) || raw is null)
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

    private static string? ExtractStringHeader(IDictionary<string, object?>? headers, string key)
    {
        if (headers is null || !headers.TryGetValue(key, out var raw) || raw is null)
        {
            return null;
        }

        return raw switch
        {
            byte[] bytes => Encoding.UTF8.GetString(bytes),
            string s => s,
            _ => raw.ToString()
        };
    }
}
