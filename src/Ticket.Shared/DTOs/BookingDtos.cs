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

public record TicketPassDto(
    Guid Id,
    int TicketIndex,
    string TicketCode,
    DateTimeOffset IssuedAt,
    DateTimeOffset? CheckedInAt,
    bool IsVoided,
    string QrSvgDataUri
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
    DateTimeOffset? PaidAt = null,
    List<TicketPassDto>? Tickets = null,
    string? EventImageUrl = null,
    string? EventCategory = null,
    DateTimeOffset? HiddenByUserAt = null
);

public record DismissBookingsResponse(
    int DismissedCount,
    string Message
);
