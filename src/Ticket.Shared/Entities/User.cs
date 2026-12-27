using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Identity;

namespace Ticket.Shared.Entities;

public class User : IdentityUser<Guid>
{
    [MaxLength(150)]
    public string FullName { get; set; } = string.Empty;

    public decimal WalletBalance { get; set; } = 0m;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public ICollection<Booking> Bookings { get; set; } = [];

    public ICollection<WalletTopUp> WalletTopUps { get; set; } = [];

    public ICollection<WalletTransaction> WalletTransactions { get; set; } = [];
}
