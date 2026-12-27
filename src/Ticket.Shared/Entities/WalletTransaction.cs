using System.ComponentModel.DataAnnotations;

namespace Ticket.Shared.Entities;

public enum WalletTransactionType
{
    TopUp,
    Purchase,
    Refund
}

public class WalletTransaction
{
    public Guid Id { get; set; }

    public Guid UserId { get; set; }

    public Guid? BookingId { get; set; }

    [MaxLength(16)]
    public string? TopUpCode { get; set; }

    public WalletTransactionType Type { get; set; }

    public decimal Amount { get; set; }

    public decimal BalanceBefore { get; set; }

    public decimal BalanceAfter { get; set; }

    [MaxLength(300)]
    public string Description { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public User? User { get; set; }

    public Booking? Booking { get; set; }
}
