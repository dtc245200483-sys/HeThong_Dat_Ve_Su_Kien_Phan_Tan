using System.ComponentModel.DataAnnotations;

namespace Ticket.Shared.Entities;

public enum WalletTopUpStatus
{
    Pending,
    Completed,
    Cancelled
}

public class WalletTopUp
{
    public Guid Id { get; set; }

    public Guid UserId { get; set; }

    [MaxLength(16)]
    public string TopUpCode { get; set; } = string.Empty;

    public decimal Amount { get; set; }

    public WalletTopUpStatus Status { get; set; } = WalletTopUpStatus.Pending;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? CompletedAt { get; set; }

    public User? User { get; set; }
}
