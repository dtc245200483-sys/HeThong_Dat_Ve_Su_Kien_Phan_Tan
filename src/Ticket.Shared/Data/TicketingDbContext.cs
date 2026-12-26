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

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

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

            if (Database.IsSqlServer())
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
            entity.HasIndex(b => b.UserId);
            entity.HasIndex(b => b.Status);
            entity.HasIndex(b => b.CorrelationId);
            entity.HasIndex(b => new { b.UserId, b.EventId })
                .IsUnique()
                .HasFilter("[Status] = 'Pending'");

            entity.HasOne(b => b.Event)
                .WithMany(e => e.Bookings)
                .HasForeignKey(b => b.EventId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(b => b.User)
                .WithMany(u => u.Bookings)
                .HasForeignKey(b => b.UserId)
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
