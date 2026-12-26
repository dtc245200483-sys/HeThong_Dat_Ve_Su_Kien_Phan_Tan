using RabbitMQ.Client;

namespace Ticket.Shared.Messaging;

public static class RabbitMqTopology
{
    public static async Task DeclareAsync(IChannel channel, CancellationToken cancellationToken = default)
    {
        await channel.ExchangeDeclareAsync(
            exchange: RabbitMqConstants.DeadLetterExchange,
            type: ExchangeType.Direct,
            durable: true,
            autoDelete: false,
            cancellationToken: cancellationToken);

        await channel.QueueDeclareAsync(
            queue: RabbitMqConstants.DeadLetterQueue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            cancellationToken: cancellationToken);

        await channel.QueueBindAsync(
            queue: RabbitMqConstants.DeadLetterQueue,
            exchange: RabbitMqConstants.DeadLetterExchange,
            routingKey: RabbitMqConstants.DeadLetterRoutingKey,
            cancellationToken: cancellationToken);

        await channel.ExchangeDeclareAsync(
            exchange: RabbitMqConstants.ExchangeName,
            type: ExchangeType.Direct,
            durable: true,
            autoDelete: false,
            cancellationToken: cancellationToken);

        var queueArgs = new Dictionary<string, object?>
        {
            ["x-dead-letter-exchange"] = RabbitMqConstants.DeadLetterExchange,
            ["x-dead-letter-routing-key"] = RabbitMqConstants.DeadLetterRoutingKey
        };

        await channel.QueueDeclareAsync(
            queue: RabbitMqConstants.BookingQueue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: queueArgs,
            cancellationToken: cancellationToken);

        await channel.QueueBindAsync(
            queue: RabbitMqConstants.BookingQueue,
            exchange: RabbitMqConstants.ExchangeName,
            routingKey: RabbitMqConstants.BookingRoutingKey,
            cancellationToken: cancellationToken);

        await channel.ExchangeDeclareAsync(
            exchange: RabbitMqConstants.BookingRetryExchange,
            type: ExchangeType.Direct,
            durable: true,
            autoDelete: false,
            cancellationToken: cancellationToken);

        var retryQueueArgs = new Dictionary<string, object?>
        {
            ["x-dead-letter-exchange"] = RabbitMqConstants.ExchangeName,
            ["x-dead-letter-routing-key"] = RabbitMqConstants.BookingRoutingKey
        };

        await channel.QueueDeclareAsync(
            queue: RabbitMqConstants.BookingRetryQueue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: retryQueueArgs,
            cancellationToken: cancellationToken);

        await channel.QueueBindAsync(
            queue: RabbitMqConstants.BookingRetryQueue,
            exchange: RabbitMqConstants.BookingRetryExchange,
            routingKey: RabbitMqConstants.BookingRetryRoutingKey,
            cancellationToken: cancellationToken);

        await channel.ExchangeDeclareAsync(
            exchange: RabbitMqConstants.EventsExchange,
            type: ExchangeType.Fanout,
            durable: true,
            autoDelete: false,
            cancellationToken: cancellationToken);

        await channel.QueueDeclareAsync(
            queue: RabbitMqConstants.AuditDeadLetterQueue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            cancellationToken: cancellationToken);

        await channel.QueueBindAsync(
            queue: RabbitMqConstants.AuditDeadLetterQueue,
            exchange: RabbitMqConstants.DeadLetterExchange,
            routingKey: RabbitMqConstants.AuditDeadLetterRoutingKey,
            cancellationToken: cancellationToken);

        var auditQueueArgs = new Dictionary<string, object?>
        {
            ["x-dead-letter-exchange"] = RabbitMqConstants.DeadLetterExchange,
            ["x-dead-letter-routing-key"] = RabbitMqConstants.AuditDeadLetterRoutingKey
        };

        await channel.QueueDeclareAsync(
            queue: RabbitMqConstants.AuditQueue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: auditQueueArgs,
            cancellationToken: cancellationToken);

        await channel.QueueBindAsync(
            queue: RabbitMqConstants.AuditQueue,
            exchange: RabbitMqConstants.EventsExchange,
            routingKey: string.Empty,
            cancellationToken: cancellationToken);

        var auditRetryArgs = new Dictionary<string, object?>
        {
            ["x-dead-letter-exchange"] = string.Empty,
            ["x-dead-letter-routing-key"] = RabbitMqConstants.AuditQueue
        };

        await channel.QueueDeclareAsync(
            queue: RabbitMqConstants.AuditRetryQueue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: auditRetryArgs,
            cancellationToken: cancellationToken);

        var realtimeQueueArgs = new Dictionary<string, object?>
        {
            ["x-message-ttl"] = 60000
        };

        await channel.QueueDeclareAsync(
            queue: RabbitMqConstants.RealtimeQueue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: realtimeQueueArgs,
            cancellationToken: cancellationToken);

        await channel.QueueBindAsync(
            queue: RabbitMqConstants.RealtimeQueue,
            exchange: RabbitMqConstants.EventsExchange,
            routingKey: string.Empty,
            cancellationToken: cancellationToken);
    }
}
