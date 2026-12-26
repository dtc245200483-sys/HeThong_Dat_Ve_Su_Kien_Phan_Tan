using System.Globalization;
using System.Text;
using RabbitMQ.Client;

namespace Audit.Worker.Services;

public static class AuditRetryHelper
{
    public const string RetryCountHeader = "x-retry-count";
    public const string LastErrorHeader = "x-last-error";

    public static int GetRetryCount(IDictionary<string, object?>? headers)
    {
        if (headers is null || !headers.TryGetValue(RetryCountHeader, out var raw) || raw is null)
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

    public static BasicProperties BuildRetryProperties(
        IReadOnlyBasicProperties? source,
        int nextRetryCount,
        string errorMessage,
        int retryDelayMs = 1000)
    {
        var headers = source?.Headers is not null
            ? new Dictionary<string, object?>(source.Headers)
            : new Dictionary<string, object?>();

        headers[RetryCountHeader] = nextRetryCount;
        headers[LastErrorHeader] = errorMessage.Length > 300 ? errorMessage[..300] : errorMessage;

        var delayMs = Math.Max(0, retryDelayMs * nextRetryCount);

        return new BasicProperties
        {
            Persistent = true,
            DeliveryMode = DeliveryModes.Persistent,
            ContentType = source?.ContentType ?? "application/json",
            MessageId = source?.MessageId,
            CorrelationId = source?.CorrelationId,
            Timestamp = new AmqpTimestamp(DateTimeOffset.UtcNow.ToUnixTimeSeconds()),
            Expiration = delayMs.ToString(CultureInfo.InvariantCulture),
            Headers = headers
        };
    }
}
