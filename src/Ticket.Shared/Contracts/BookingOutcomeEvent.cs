namespace Ticket.Shared.Contracts;

/// <summary>
/// Integration event published to fanout exchange when a booking reaches Confirmed, Rejected, or Cancelled.
/// </summary>
public record BookingOutcomeEvent(
    Guid MessageId,
    Guid BookingId,
    Guid EventId,
    Guid UserId,
    int Quantity,
    string Status,
    string? RejectionReason,
    int AvailableTickets,
    int TotalTickets,
    string CorrelationId,
    DateTimeOffset OccurredAt,
    decimal? WalletBalance = null);
