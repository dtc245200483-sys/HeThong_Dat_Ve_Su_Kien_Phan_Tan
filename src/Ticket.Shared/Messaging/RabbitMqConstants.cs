namespace Ticket.Shared.Messaging;

public static class RabbitMqConstants
{
    public const string ExchangeName = "ticketing.exchange";
    public const string BookingQueue = "booking.requests";
    public const string BookingRoutingKey = "booking.requested";

    public const string DeadLetterExchange = "ticketing.dlx";
    public const string DeadLetterQueue = "booking.requests.dlq";
    public const string DeadLetterRoutingKey = "booking.requested.dlq";

    public const string BookingRetryExchange = "ticketing.retry";
    public const string BookingRetryQueue = "booking.requests.retry";
    public const string BookingRetryRoutingKey = "booking.requested.retry";

    public const string EventsExchange = "ticketing.events";
    public const string AuditQueue = "audit.booking.events";
    public const string AuditRetryQueue = "audit.booking.events.retry";
    public const string AuditDeadLetterQueue = "audit.booking.events.dlq";
    public const string AuditDeadLetterRoutingKey = "audit.booking.dlq";
    public const string RealtimeQueue = "realtime.booking.events";
}
