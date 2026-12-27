using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Ticket.Shared.Data;
using Ticket.Shared.Entities;

namespace Ticket.Api.Tests;

public class WalletSchemaConstraintTests
{
    private static TicketingDbContext CreateSqliteDb(out SqliteConnection connection)
    {
        connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        var options = new DbContextOptionsBuilder<TicketingDbContext>()
            .UseSqlite(connection)
            .Options;
        var db = new TicketingDbContext(options);
        db.Database.EnsureCreated();
        return db;
    }

    [Fact]
    public async Task WalletBalance_DefaultsToZero_AndRejectsNegativeValuesAtDatabaseLevel()
    {
        await using var db = CreateSqliteDb(out var conn);
        await using var _ = conn;

        var user = new User
        {
            Id = Guid.NewGuid(),
            FullName = "Tester",
            Email = "wallet-check@ictu.edu.vn",
            UserName = "wallet-check@ictu.edu.vn",
            NormalizedEmail = "WALLET-CHECK@ICTU.EDU.VN",
            NormalizedUserName = "WALLET-CHECK@ICTU.EDU.VN",
            SecurityStamp = Guid.NewGuid().ToString()
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();

        Assert.Equal(0m, user.WalletBalance);

        user.WalletBalance = -1m;
        var negativeEx = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Contains("CK_Users_WalletBalance_NonNegative", negativeEx.InnerException?.Message ?? negativeEx.Message);
    }

    [Fact]
    public async Task WalletTopUpCode_And_WalletTransactionConstraints_EnforceSingleCreditAndSingleRefund()
    {
        await using var db = CreateSqliteDb(out var conn);
        await using var _ = conn;

        var userId = Guid.NewGuid();
        var eventId = Guid.NewGuid();
        var bookingId = Guid.NewGuid();

        db.Users.Add(new User
        {
            Id = userId,
            FullName = "Constraint User",
            Email = "constraint@ictu.edu.vn",
            UserName = "constraint@ictu.edu.vn",
            NormalizedEmail = "CONSTRAINT@ICTU.EDU.VN",
            NormalizedUserName = "CONSTRAINT@ICTU.EDU.VN",
            SecurityStamp = Guid.NewGuid().ToString(),
            WalletBalance = 500_000m
        });
        db.Events.Add(new Event
        {
            Id = eventId,
            Title = "Test Event",
            Venue = "Venue",
            Category = "Workshop",
            EventDate = DateTimeOffset.UtcNow.AddDays(5),
            TotalTickets = 10,
            AvailableTickets = 9,
            Price = 100_000m
        });
        db.Bookings.Add(new Booking
        {
            Id = bookingId,
            EventId = eventId,
            UserId = userId,
            Quantity = 1,
            TotalAmount = 100_000m,
            Status = BookingStatus.Confirmed,
            CorrelationId = "corr-constraint"
        });
        await db.SaveChangesAsync();

        // 1. Unique TopUpCode in WalletTransactions prevents double-crediting the same top-up code
        db.WalletTransactions.Add(new WalletTransaction
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            TopUpCode = "NAPTEST01",
            Type = WalletTransactionType.TopUp,
            Amount = 500_000m,
            BalanceBefore = 0m,
            BalanceAfter = 500_000m,
            Description = "Top-up once"
        });
        await db.SaveChangesAsync();

        db.WalletTransactions.Add(new WalletTransaction
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            TopUpCode = "NAPTEST01",
            Type = WalletTransactionType.TopUp,
            Amount = 500_000m,
            BalanceBefore = 500_000m,
            BalanceAfter = 1_000_000m,
            Description = "Duplicate top-up must fail"
        });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();

        // 2. Unique (BookingId, Type) prevents double Purchase or double Refund per booking
        db.WalletTransactions.Add(new WalletTransaction
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            BookingId = bookingId,
            Type = WalletTransactionType.Refund,
            Amount = 100_000m,
            BalanceBefore = 400_000m,
            BalanceAfter = 500_000m,
            Description = "Refund once"
        });
        await db.SaveChangesAsync();

        db.WalletTransactions.Add(new WalletTransaction
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            BookingId = bookingId,
            Type = WalletTransactionType.Refund,
            Amount = 100_000m,
            BalanceBefore = 500_000m,
            BalanceAfter = 600_000m,
            Description = "Duplicate refund must fail"
        });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();

        // 3. Positive Amount constraint rejects zero or negative Amount
        db.WalletTopUps.Add(new WalletTopUp
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            TopUpCode = "NAPZERO01",
            Amount = 0m,
            Status = WalletTopUpStatus.Pending
        });
        var amountEx = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Contains("CK_WalletTopUps_Amount_Positive", amountEx.InnerException?.Message ?? amountEx.Message);
    }
}
