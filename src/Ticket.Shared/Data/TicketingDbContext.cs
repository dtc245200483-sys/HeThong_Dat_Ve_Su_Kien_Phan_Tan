using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Ticket.Shared.Entities;

namespace Ticket.Shared.Data;

public class TicketingDbContext(DbContextOptions<TicketingDbContext> options)
    : IdentityDbContext<User, IdentityRole<Guid>, Guid>(options)
{
    public DbSet<Event> Events => Set<Event>();
    public new DbSet<User> Users => Set<User>();
    public DbSet<Booking> Bookings => Set<Booking>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<ProcessedMessage> ProcessedMessages => Set<ProcessedMessage>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<WalletTopUp> WalletTopUps => Set<WalletTopUp>();
    public DbSet<WalletTransaction> WalletTransactions => Set<WalletTransaction>();
    public DbSet<TicketPass> TicketPasses => Set<TicketPass>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        var isSqlServer = Database.IsSqlServer();
        var nonNullTopUpCodeFilter = isSqlServer ? "[TopUpCode] IS NOT NULL" : "TopUpCode IS NOT NULL";
        var nonNullBookingIdFilter = isSqlServer ? "[BookingId] IS NOT NULL" : "BookingId IS NOT NULL";
        var pendingStatusFilter = isSqlServer ? "[Status] = 'Pending'" : "Status = 'Pending'";
        var walletBalanceCheckSql = isSqlServer ? "[WalletBalance] >= 0" : "CAST([WalletBalance] AS REAL) >= 0";
        var topUpAmountCheckSql = isSqlServer ? "[Amount] > 0" : "CAST([Amount] AS REAL) > 0";
        var txBalancesCheckSql = isSqlServer
            ? "[BalanceBefore] >= 0 AND [BalanceAfter] >= 0"
            : "CAST([BalanceBefore] AS REAL) >= 0 AND CAST([BalanceAfter] AS REAL) >= 0";

        modelBuilder.Entity<Event>(entity =>
        {
            entity.ToTable("Events");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Title).IsRequired();
            entity.Property(e => e.Venue).IsRequired();
            entity.Property(e => e.Price).HasPrecision(18, 2);
            entity.Property(e => e.ImageUrl).HasMaxLength(500);
            entity.Property(e => e.IsOpen).HasDefaultValue(true);
            entity.Property(e => e.MaxTicketsPerUser).HasDefaultValue(4).HasSentinel(-1);
            entity.HasIndex(e => e.EventDate);
            entity.HasIndex(e => e.Category);
            entity.HasIndex(e => e.IsOpen);

            if (isSqlServer)
            {
                entity.Property(e => e.RowVersion).IsRowVersion();
            }
            else
            {
                entity.Ignore(e => e.RowVersion);
            }
        });

        modelBuilder.Entity<User>(entity =>
        {
            entity.ToTable("Users", t =>
                t.HasCheckConstraint("CK_Users_WalletBalance_NonNegative", walletBalanceCheckSql));
            entity.Property(u => u.FullName).IsRequired().HasMaxLength(150);
            entity.Property(u => u.Email).IsRequired().HasMaxLength(256);
            entity.Property(u => u.PhoneNumber).HasMaxLength(20);
            entity.Property(u => u.WalletBalance).HasPrecision(18, 2).HasDefaultValue(0m);
            entity.HasIndex(u => u.Email).IsUnique();
        });

        modelBuilder.Entity<Booking>(entity =>
        {
            entity.ToTable("Bookings");
            entity.HasKey(b => b.Id);
            entity.Property(b => b.Status)
                .HasConversion<string>()
                .HasMaxLength(20);
            entity.Property(b => b.TotalAmount).HasPrecision(18, 2);
            entity.HasIndex(b => b.UserId);
            entity.HasIndex(b => new { b.UserId, b.HiddenByUserAt });
            entity.HasIndex(b => b.Status);
            entity.HasIndex(b => b.CorrelationId);
            entity.HasIndex(b => new { b.UserId, b.EventId })
                .IsUnique()
                .HasFilter(pendingStatusFilter);

            entity.HasOne(b => b.Event)
                .WithMany(e => e.Bookings)
                .HasForeignKey(b => b.EventId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(b => b.User)
                .WithMany(u => u.Bookings)
                .HasForeignKey(b => b.UserId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<WalletTopUp>(entity =>
        {
            entity.ToTable("WalletTopUps", t =>
                t.HasCheckConstraint("CK_WalletTopUps_Amount_Positive", topUpAmountCheckSql));
            entity.HasKey(w => w.Id);
            entity.Property(w => w.TopUpCode).IsRequired().HasMaxLength(16);
            entity.Property(w => w.Amount).HasPrecision(18, 2);
            entity.Property(w => w.Status)
                .HasConversion<string>()
                .HasMaxLength(20);
            entity.HasIndex(w => w.TopUpCode).IsUnique();
            entity.HasIndex(w => new { w.UserId, w.CreatedAt });

            entity.HasOne(w => w.User)
                .WithMany(u => u.WalletTopUps)
                .HasForeignKey(w => w.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<WalletTransaction>(entity =>
        {
            entity.ToTable("WalletTransactions", t =>
            {
                t.HasCheckConstraint("CK_WalletTransactions_Amount_Positive", topUpAmountCheckSql);
                t.HasCheckConstraint("CK_WalletTransactions_Balances_NonNegative", txBalancesCheckSql);
            });
            entity.HasKey(t => t.Id);
            entity.Property(t => t.TopUpCode).HasMaxLength(16);
            entity.Property(t => t.Type)
                .HasConversion<string>()
                .HasMaxLength(20);
            entity.Property(t => t.Amount).HasPrecision(18, 2);
            entity.Property(t => t.BalanceBefore).HasPrecision(18, 2);
            entity.Property(t => t.BalanceAfter).HasPrecision(18, 2);
            entity.Property(t => t.Description).IsRequired().HasMaxLength(300);
            entity.HasIndex(t => new { t.UserId, t.CreatedAt });
            entity.HasIndex(t => t.BookingId);
            entity.HasIndex(t => t.TopUpCode)
                .IsUnique()
                .HasFilter(nonNullTopUpCodeFilter);
            entity.HasIndex(t => new { t.BookingId, t.Type })
                .IsUnique()
                .HasFilter(nonNullBookingIdFilter);

            entity.HasOne(t => t.User)
                .WithMany(u => u.WalletTransactions)
                .HasForeignKey(t => t.UserId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(t => t.Booking)
                .WithMany(b => b.WalletTransactions)
                .HasForeignKey(t => t.BookingId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<TicketPass>(entity =>
        {
            entity.ToTable("TicketPasses");
            entity.HasKey(p => p.Id);
            entity.Property(p => p.TicketCode).IsRequired().HasMaxLength(32);
            entity.HasIndex(p => p.TicketCode).IsUnique();
            entity.HasIndex(p => p.BookingId);
            entity.HasIndex(p => p.EventId);

            entity.HasOne(p => p.Booking)
                .WithMany(b => b.TicketPasses)
                .HasForeignKey(p => p.BookingId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(p => p.Event)
                .WithMany()
                .HasForeignKey(p => p.EventId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<OutboxMessage>(entity =>
        {
            entity.ToTable("OutboxMessages");
            entity.HasKey(o => o.Id);
            entity.HasIndex(o => o.PublishedAt);
            entity.HasIndex(o => new { o.PublishedAt, o.IsFailed, o.CreatedAt });
        });

        modelBuilder.Entity<ProcessedMessage>(entity =>
        {
            entity.ToTable("ProcessedMessages");
            entity.HasKey(p => p.MessageId);
        });

        modelBuilder.Entity<AuditLog>(entity =>
        {
            entity.ToTable("AuditLogs");
            entity.HasKey(a => a.Id);
            entity.HasIndex(a => a.OccurredAt);
            entity.HasIndex(a => a.BookingId);
            entity.HasIndex(a => a.Action);
        });
    }
}
