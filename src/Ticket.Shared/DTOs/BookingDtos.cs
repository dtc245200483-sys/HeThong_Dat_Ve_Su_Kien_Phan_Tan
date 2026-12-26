namespace Ticket.Shared.DTOs;

public record CreateBookingRequest(
    Guid EventId,
    Guid? UserId = null,
    int Quantity = 1
);

public record CreateBookingResponse(
    Guid BookingId,
    Guid EventId,
    Guid UserId,
    int Quantity,
    string Status,
    string CorrelationId,
    DateTimeOffset RequestedAt,
    string Message
);

public record BankTransferInfoDto(
    string BankShortName,
    string AccountNumber,
    string AccountName,
    string TransferContent,
    decimal Amount
);

public record TicketPassDto(
    Guid Id,
    int TicketIndex,
    string TicketCode,
    DateTimeOffset IssuedAt,
    DateTimeOffset? CheckedInAt,
    bool IsVoided,
    string QrSvgDataUri
);

public record PaymentTransactionDto(
    Guid Id,
    Guid BookingId,
    string Provider,
    string? ExternalTransactionId,
    string PaymentCode,
    decimal ExpectedAmount,
    decimal PaidAmount,
    string Outcome,
    string? Note,
    DateTimeOffset ReceivedAt,
    DateTimeOffset? ResolvedAt,
    string? ResolvedNote
);

public record BookingDetailDto(
    Guid Id,
    Guid EventId,
    string EventTitle,
    string Venue,
    DateTimeOffset EventDate,
    Guid UserId,
    string UserFullName,
    string UserEmail,
    int Quantity,
    string Status,
    string? RejectionReason,
    string CorrelationId,
    DateTimeOffset RequestedAt,
    DateTimeOffset? ProcessedAt,
    DateTimeOffset? CancelledAt,
    decimal TotalAmount = 0m,
    string? PaymentCode = null,
    DateTimeOffset? PaymentExpiresAt = null,
    DateTimeOffset? PaidAt = null,
    string? VietQrPayload = null,
    string? VietQrSvgDataUri = null,
    BankTransferInfoDto? BankInfo = null,
    bool CanMockPay = false,
    List<TicketPassDto>? Tickets = null,
    List<PaymentTransactionDto>? Transactions = null,
    string? EventImageUrl = null,
    string? EventCategory = null,
    DateTimeOffset? HiddenByUserAt = null
);

public record SubmitRefundInfoRequest(
    string BankName,
    string AccountNumber,
    string AccountHolder,
    string? Note = null
);

public record DismissBookingsResponse(
    int DismissedCount,
    string Message
);

public record PaymentWebhookRequest(
    string PaymentCode,
    decimal Amount,
    string? TransactionId = null,
    string? Provider = null,
    string? Note = null
);

public record MockPaymentRequest(
    decimal? Amount = null,
    string? Note = null
);

public record PaymentProcessResponse(
    Guid BookingId,
    string PaymentCode,
    string BookingStatus,
    string Outcome,
    bool AlreadyProcessed,
    string Message
);

public record CheckInTicketRequest(string TicketCode);

public record CheckInTicketResponse(
    Guid TicketPassId,
    string TicketCode,
    Guid BookingId,
    Guid EventId,
    string EventTitle,
    string AttendeeName,
    string AttendeeEmail,
    int TicketIndex,
    int TotalQuantityInBooking,
    DateTimeOffset CheckedInAt,
    string Message
);

public record ResolveRefundRequest(string? Note = null);
