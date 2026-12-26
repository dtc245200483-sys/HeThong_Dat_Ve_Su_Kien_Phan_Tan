using System.ComponentModel.DataAnnotations;

namespace Ticket.Shared.Entities;

public class Booking
{
    public Guid Id { get; set; }

    public Guid EventId { get; set; }

    public Guid UserId { get; set; }

    public int Quantity { get; set; } = 1;

    public BookingStatus Status { get; set; } = BookingStatus.Pending;

    [MaxLength(300)]
    public string? RejectionReason { get; set; }

    [MaxLength(64)]
    public string CorrelationId { get; set; } = string.Empty;

    public decimal TotalAmount { get; set; }

    [MaxLength(16)]
    public string? PaymentCode { get; set; }

    public DateTimeOffset? PaymentExpiresAt { get; set; }

    public DateTimeOffset? PaidAt { get; set; }

    public DateTimeOffset RequestedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? ProcessedAt { get; set; }

    public DateTimeOffset? CancelledAt { get; set; }

    public DateTimeOffset? HiddenByUserAt { get; set; }

    public Event? Event { get; set; }

    public User? User { get; set; }

    public ICollection<PaymentTransaction> PaymentTransactions { get; set; } = [];

    public ICollection<TicketPass> TicketPasses { get; set; } = [];
}
