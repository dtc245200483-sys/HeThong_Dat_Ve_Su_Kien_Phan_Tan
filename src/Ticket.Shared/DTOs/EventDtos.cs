namespace Ticket.Shared.DTOs;

public record EventSummaryDto(
    Guid Id,
    string Title,
    string Venue,
    DateTimeOffset EventDate,
    string Category,
    int TotalTickets,
    int AvailableTickets,
    decimal Price,
    string? ImageUrl = null,
    bool IsOpen = true,
    int MaxTicketsPerUser = 4
);

public record EventDetailDto(
    Guid Id,
    string Title,
    string Venue,
    DateTimeOffset EventDate,
    string Category,
    string Description,
    int TotalTickets,
    int AvailableTickets,
    decimal Price,
    DateTimeOffset CreatedAt,
    string? ImageUrl = null,
    bool IsOpen = true,
    int MaxTicketsPerUser = 4
);

public record PagedEventsDto(
    List<EventSummaryDto> Items,
    int Page,
    int PageSize,
    int TotalCount,
    int TotalPages,
    List<string> Categories,
    List<string> Locations
);

public record UpsertEventRequest(
    string Title,
    string Venue,
    DateTimeOffset EventDate,
    string Category,
    string Description,
    int TotalTickets,
    decimal Price,
    string? ImageUrl,
    bool IsOpen = true,
    int MaxTicketsPerUser = 4
);

public record UpdatePurchaseLimitRequest(int MaxTicketsPerUser);

public record EventUserQuotaDto(
    Guid EventId,
    int UsedTickets,
    int MaxTicketsPerUser,
    int RemainingAllowance,
    bool IsOpen,
    bool CanPurchase
);

public record EventSalesStatDto(
    Guid EventId,
    string Title,
    string Category,
    int TotalTickets,
    int AvailableTickets,
    int AllocatedTickets,
    double FillRatePercent,
    int ConfirmedBookingsTickets,
    decimal EstimatedRevenue,
    bool IsOpen,
    int MaxTicketsPerUser = 4
);

public record AdminDashboardDto(
    decimal TotalEstimatedRevenue,
    int ConfirmedBookingsTickets,
    int TotalTicketsAllocated,
    int TotalTicketsCapacity,
    double FillRatePercent,
    int TotalEvents,
    int OpenEventsCount,
    int ClosedEventsCount,
    int TotalBookings,
    int PendingBookings,
    int ConfirmedBookings,
    int RejectedBookings,
    int CancelledBookings,
    List<EventSalesStatDto> TopEvents,
    int AwaitingPaymentBookings = 0,
    int ExpiredBookings = 0,
    int RefundRequiredBookings = 0
);
