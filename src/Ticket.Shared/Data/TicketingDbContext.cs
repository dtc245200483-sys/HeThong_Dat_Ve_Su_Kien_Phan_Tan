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
    public DbSet<PaymentTransaction> PaymentTransactions => Set<PaymentTransaction>();
    public DbSet<TicketPass> TicketPasses => Set<TicketPass>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        var isSqlServer = Database.IsSqlServer();
        var nonNullPaymentCodeFilter = isSqlServer ? "[PaymentCode] IS NOT NULL" : "PaymentCode IS NOT NULL";
        var nonNullExternalTxFilter = isSqlServer ? "[ExternalTransactionId] IS NOT NULL" : "ExternalTransactionId IS NOT NULL";
        var pendingStatusFilter = isSqlServer ? "[Status] = 'Pending'" : "Status = 'Pending'";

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
            entity.ToTable("Users");
            entity.Property(u => u.FullName).IsRequired().HasMaxLength(150);
            entity.Property(u => u.Email).IsRequired().HasMaxLength(256);
            entity.Property(u => u.PhoneNumber).HasMaxLength(20);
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
            entity.Property(b => b.PaymentCode).HasMaxLength(16);
            entity.HasIndex(b => b.UserId);
            entity.HasIndex(b => new { b.UserId, b.HiddenByUserAt });
            entity.HasIndex(b => b.Status);
            entity.HasIndex(b => b.CorrelationId);
            entity.HasIndex(b => new { b.Status, b.PaymentExpiresAt });
            entity.HasIndex(b => b.PaymentCode)
                .IsUnique()
                .HasFilter(nonNullPaymentCodeFilter);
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

        modelBuilder.Entity<PaymentTransaction>(entity =>
        {
            entity.ToTable("PaymentTransactions");
            entity.HasKey(t => t.Id);
            entity.Property(t => t.ExpectedAmount).HasPrecision(18, 2);
            entity.Property(t => t.PaidAmount).HasPrecision(18, 2);
            entity.HasIndex(t => t.BookingId);
            entity.HasIndex(t => t.PaymentCode);
            entity.HasIndex(t => t.ReceivedAt);
            entity.HasIndex(t => t.ExternalTransactionId)
                .IsUnique()
                .HasFilter(nonNullExternalTxFilter);

            entity.HasOne(t => t.Booking)
                .WithMany(b => b.PaymentTransactions)
                .HasForeignKey(t => t.BookingId)
                .OnDelete(DeleteBehavior.Cascade);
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
