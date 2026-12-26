using System.ComponentModel.DataAnnotations;

namespace Ticket.Shared.Entities;

public class PaymentTransaction
{
    public Guid Id { get; set; }

    public Guid BookingId { get; set; }

    [MaxLength(40)]
    public string Provider { get; set; } = string.Empty;

    [MaxLength(100)]
    public string? ExternalTransactionId { get; set; }

    [MaxLength(16)]
    public string PaymentCode { get; set; } = string.Empty;

    public decimal ExpectedAmount { get; set; }

    public decimal PaidAmount { get; set; }

    [MaxLength(40)]
    public string Outcome { get; set; } = string.Empty;

    [MaxLength(300)]
    public string? Note { get; set; }

    public DateTimeOffset ReceivedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? ResolvedAt { get; set; }

    [MaxLength(300)]
    public string? ResolvedNote { get; set; }

    public Booking? Booking { get; set; }
}
