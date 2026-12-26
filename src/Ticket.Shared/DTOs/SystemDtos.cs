namespace Ticket.Shared.DTOs;

public record SystemOverviewDto(
    bool DatabaseHealthy,
    bool RabbitMqHealthy,
    string? RabbitMqError,
    int PendingOutboxCount,
    int FailedOutboxCount,
    int TotalAuditLogs,
    int TotalBookings,
    int PendingBookings,
    int ConfirmedBookings,
    int RejectedBookings,
    int CancelledBookings,
    int BookingDlqCount,
    int AuditDlqCount,
    DateTimeOffset CheckedAt,
    int AwaitingPaymentBookings = 0,
    int ExpiredBookings = 0,
    int RefundRequiredBookings = 0);

public record DlqMessageDto(
    string QueueName,
    string? MessageId,
    string? CorrelationId,
    int RetryCount,
    string? LastError,
    string PayloadPreview,
    string RawPayload);

public record DlqReplayRequest(string QueueName, int MaxMessages = 20);

public record DlqReplayResponse(string QueueName, int ReplayedCount, string Message);

public record OutboxRetryResponse(int ResetCount, string Message);

public record AuditLogDto(
    Guid Id,
    string Action,
    Guid BookingId,
    Guid EventId,
    Guid UserId,
    int Quantity,
    string Detail,
    string CorrelationId,
    DateTimeOffset OccurredAt);
