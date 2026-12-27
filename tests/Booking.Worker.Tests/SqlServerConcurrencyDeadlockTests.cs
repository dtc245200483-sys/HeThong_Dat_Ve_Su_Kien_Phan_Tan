using Booking.Worker.Services;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Ticket.Shared.Contracts;
using Ticket.Shared.Data;
using Ticket.Shared.Entities;
using BookingEntity = Ticket.Shared.Entities.Booking;

namespace Booking.Worker.Tests;

public class SqlServerConcurrencyDeadlockTests
{
    private static string ResolveSqlServerConnectionString(string databaseName)
    {
        var explicitTemplate = Environment.GetEnvironmentVariable("TICKETING_SQLSERVER_TEST_CONNECTION");
        if (!string.IsNullOrWhiteSpace(explicitTemplate))
        {
            var builder = new SqlConnectionStringBuilder(explicitTemplate)
            {
                InitialCatalog = databaseName
            };
            return builder.ConnectionString;
        }

        string? saPassword = null;
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var envFile = Path.Combine(dir.FullName, ".env");
            if (File.Exists(envFile))
            {
                foreach (var line in File.ReadAllLines(envFile))
                {
                    if (line.StartsWith("MSSQL_SA_PASSWORD=", StringComparison.OrdinalIgnoreCase))
                    {
                        saPassword = line["MSSQL_SA_PASSWORD=".Length..].Trim().Trim('"').Trim('\'');
                        break;
                    }
                }
                if (!string.IsNullOrWhiteSpace(saPassword))
                {
                    break;
                }
            }
            dir = dir.Parent;
        }

        if (string.IsNullOrWhiteSpace(saPassword))
        {
            throw new InvalidOperationException(
                "Could not locate MSSQL_SA_PASSWORD in .env or TICKETING_SQLSERVER_TEST_CONNECTION for real SQL Server deadlock verification.");
        }

        return $"Server=localhost,1433;Database={databaseName};User Id=sa;Password={saPassword};TrustServerCertificate=True;Encrypt=False;Connect Timeout=10;";
    }

    [Fact]
    public async Task RealSqlServer_ConcurrentPurchasesAndCancels_PreserveStrictLockOrderWithoutDeadlocks()
    {
        var tempDbName = $"TicketingDeadlockTest_{Guid.NewGuid():N}";
        var connStr = ResolveSqlServerConnectionString(tempDbName);

        await using var services = new ServiceCollection()
            .AddDbContext<TicketingDbContext>(opt => opt.UseSqlServer(connStr))
            .BuildServiceProvider();

        try
        {
            using (var setupScope = services.CreateScope())
            {
                var db = setupScope.ServiceProvider.GetRequiredService<TicketingDbContext>();
                await db.Database.EnsureCreatedAsync();
            }

            var event1Id = Guid.NewGuid();
            var event2Id = Guid.NewGuid();
            // Users 0..5 each get Pending on Event 1, Pending on Event 2, and 2 Confirmed on Event 1 (all concurrent!).
            // User 6 gets the contested Pending booking on Event 1 raced by both Worker Purchase and API Cancel.
            var sharedUserIds = Enumerable.Range(0, 7).Select(_ => Guid.NewGuid()).ToArray();

            var pendingPurchases = new List<BookingRequestedEvent>();
            var cancelTargets = new List<(Guid BookingId, Guid EventId, Guid UserId, decimal PurchaseAmount)>();

            var contestedPendingBookingId = Guid.NewGuid();
            var contestedUserId = sharedUserIds[6];

            using (var seedScope = services.CreateScope())
            {
                var db = seedScope.ServiceProvider.GetRequiredService<TicketingDbContext>();

                db.Events.AddRange(
                    new Event
                    {
                        Id = event1Id,
                        Title = "SQL Server Stress Event 1",
                        Venue = "Arena 1",
                        EventDate = DateTimeOffset.UtcNow.AddDays(10),
                        Category = "Concert",
                        TotalTickets = 100,
                        AvailableTickets = 88, // 12 pre-confirmed tickets below
                        Price = 100_000m,
                        MaxTicketsPerUser = 100
                    },
                    new Event
                    {
                        Id = event2Id,
                        Title = "SQL Server Stress Event 2",
                        Venue = "Arena 2",
                        EventDate = DateTimeOffset.UtcNow.AddDays(12),
                        Category = "Workshop",
                        TotalTickets = 100,
                        AvailableTickets = 100,
                        Price = 150_000m,
                        MaxTicketsPerUser = 100
                    });

                foreach (var (uid, idx) in sharedUserIds.Select((id, idx) => (id, idx)))
                {
                    db.Users.Add(new User
                    {
                        Id = uid,
                        FullName = $"SQL Stress User {idx}",
                        Email = $"sqlstress-{idx}@ictu.edu.vn",
                        UserName = $"sqlstress-{idx}@ictu.edu.vn",
                        NormalizedEmail = $"SQLSTRESS-{idx}@ICTU.EDU.VN",
                        NormalizedUserName = $"SQLSTRESS-{idx}@ICTU.EDU.VN",
                        SecurityStamp = Guid.NewGuid().ToString(),
                        WalletBalance = 1_000_000m
                    });
                }

                // 12 pre-confirmed bookings on Event 1 shared across Users 0..5 to cancel concurrently
                for (var i = 0; i < 12; i++)
                {
                    var uid = sharedUserIds[i % 6];
                    var bId = Guid.NewGuid();
                    const decimal purchaseAmt = 100_000m;

                    db.Bookings.Add(new BookingEntity
                    {
                        Id = bId,
                        EventId = event1Id,
                        UserId = uid,
                        Quantity = 1,
                        TotalAmount = purchaseAmt,
                        Status = BookingStatus.Confirmed,
                        PaidAt = DateTimeOffset.UtcNow.AddMinutes(-5),
                        ProcessedAt = DateTimeOffset.UtcNow.AddMinutes(-5),
                        CorrelationId = $"pre-confirm-{i}"
                    });
                    db.WalletTransactions.Add(new WalletTransaction
                    {
                        Id = Guid.NewGuid(),
                        UserId = uid,
                        BookingId = bId,
                        Type = WalletTransactionType.Purchase,
                        Amount = purchaseAmt,
                        BalanceBefore = 1_000_000m,
                        BalanceAfter = 900_000m,
                        Description = "Pre-seeded purchase"
                    });
                    db.TicketPasses.Add(new TicketPass
                    {
                        Id = Guid.NewGuid(),
                        BookingId = bId,
                        EventId = event1Id,
                        UserId = uid,
                        TicketIndex = 1,
                        TicketCode = $"TK-PRE{i:D4}",
                        IsVoided = false
                    });
                    cancelTargets.Add((bId, event1Id, uid, purchaseAmt));
                }

                // Contested Pending booking that BOTH worker and cancel try to win at the same time (User 6)
                db.Bookings.Add(new BookingEntity
                {
                    Id = contestedPendingBookingId,
                    EventId = event1Id,
                    UserId = contestedUserId,
                    Quantity = 1,
                    Status = BookingStatus.Pending,
                    CorrelationId = "contested-pending"
                });
                pendingPurchases.Add(new BookingRequestedEvent(
                    Guid.NewGuid(), contestedPendingBookingId, event1Id, contestedUserId, 1, "contested-pending", DateTimeOffset.UtcNow));

                // 12 concurrent new Pending purchases across Event 1 & Event 2 sharing Users 0..5 (1 per (User, Event))
                for (var i = 0; i < 6; i++)
                {
                    var uid = sharedUserIds[i];
                    foreach (var (evId, label) in new[] { (event1Id, "e1"), (event2Id, "e2") })
                    {
                        var bId = Guid.NewGuid();
                        var corr = $"sql-purchase-{i}-{label}";

                        db.Bookings.Add(new BookingEntity
                        {
                            Id = bId,
                            EventId = evId,
                            UserId = uid,
                            Quantity = 1,
                            Status = BookingStatus.Pending,
                            CorrelationId = corr
                        });
                        pendingPurchases.Add(new BookingRequestedEvent(
                            Guid.NewGuid(), bId, evId, uid, 1, corr, DateTimeOffset.UtcNow));
                    }
                }

                await db.SaveChangesAsync();
            }

            var processor = new BookingProcessor(
                services.GetRequiredService<IServiceScopeFactory>(),
                NullLogger<BookingProcessor>.Instance);

            var deadlocks = 0;
            var startGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            var purchaseTasks = pendingPurchases.Select(req => Task.Run(async () =>
            {
                await startGate.Task;
                try
                {
                    await processor.ProcessAsync(req);
                }
                catch (SqlException ex) when (ex.Number == 1205)
                {
                    Interlocked.Increment(ref deadlocks);
                    throw;
                }
            })).ToList();

            var cancelTasks = cancelTargets
                .Append((BookingId: contestedPendingBookingId, EventId: event1Id, UserId: contestedUserId, PurchaseAmount: 0m))
                .Select(target => Task.Run(async () =>
                {
                    await startGate.Task;
                    try
                    {
                        await ExecuteLockedCancelAsync(
                            services.GetRequiredService<IServiceScopeFactory>(),
                            target.BookingId,
                            target.EventId,
                            target.UserId);
                    }
                    catch (SqlException ex) when (ex.Number == 1205)
                    {
                        Interlocked.Increment(ref deadlocks);
                        throw;
                    }
                })).ToList();

            startGate.SetResult();
            await Task.WhenAll(purchaseTasks.Concat(cancelTasks));

            Assert.Equal(0, deadlocks);

            using (var verifyScope = services.CreateScope())
            {
                var db = verifyScope.ServiceProvider.GetRequiredService<TicketingDbContext>();

                var ev1 = await db.Events.FirstAsync(e => e.Id == event1Id);
                var ev2 = await db.Events.FirstAsync(e => e.Id == event2Id);
                Assert.InRange(ev1.AvailableTickets, 0, ev1.TotalTickets);
                Assert.InRange(ev2.AvailableTickets, 0, ev2.TotalTickets);

                // Every confirmed booking must match inventory deduction on Event 1 and Event 2
                var confirmedQtyEv1 = await db.Bookings
                    .Where(b => b.EventId == event1Id && b.Status == BookingStatus.Confirmed)
                    .SumAsync(b => b.Quantity);
                var confirmedQtyEv2 = await db.Bookings
                    .Where(b => b.EventId == event2Id && b.Status == BookingStatus.Confirmed)
                    .SumAsync(b => b.Quantity);
                Assert.Equal(ev1.TotalTickets - confirmedQtyEv1, ev1.AvailableTickets);
                Assert.Equal(ev2.TotalTickets - confirmedQtyEv2, ev2.AvailableTickets);

                // Verify wallet invariant for each shared user:
                // finalBalance == 1_000_000m (initial) + refunds - purchases (from new purchases; pre-seeded didn't change initial 1_000_000m balance)
                foreach (var uid in sharedUserIds)
                {
                    var user = await db.Users.FirstAsync(u => u.Id == uid);
                    Assert.True(user.WalletBalance >= 0m);

                    var purchaseSum = await db.WalletTransactions
                        .Where(t => t.UserId == uid && t.Type == WalletTransactionType.Purchase && t.Description != "Pre-seeded purchase")
                        .SumAsync(t => (decimal?)t.Amount) ?? 0m;
                    var refundSum = await db.WalletTransactions
                        .Where(t => t.UserId == uid && t.Type == WalletTransactionType.Refund)
                        .SumAsync(t => (decimal?)t.Amount) ?? 0m;

                    Assert.Equal(1_000_000m - purchaseSum + refundSum, user.WalletBalance);
                }

                // Contested pending booking is never in invalid state: either Confirmed (if worker won before cancel) or Cancelled, never negative
                var contested = await db.Bookings.FirstAsync(b => b.Id == contestedPendingBookingId);
                Assert.True(contested.Status is BookingStatus.Confirmed or BookingStatus.Cancelled);
                var contestedRefunds = await db.WalletTransactions
                    .CountAsync(t => t.BookingId == contestedPendingBookingId && t.Type == WalletTransactionType.Refund);
                var contestedPurchases = await db.WalletTransactions
                    .CountAsync(t => t.BookingId == contestedPendingBookingId && t.Type == WalletTransactionType.Purchase);
                if (contested.Status == BookingStatus.Cancelled)
                {
                    Assert.Equal(contestedPurchases, contestedRefunds);
                }
            }
        }
        finally
        {
            SqlConnection.ClearAllPools();
            using var cleanupScope = services.CreateScope();
            var db = cleanupScope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            await db.Database.EnsureDeletedAsync();
        }
    }

    private static async Task ExecuteLockedCancelAsync(
        IServiceScopeFactory scopeFactory,
        Guid bookingId,
        Guid eventId,
        Guid userId)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();

        await using var tx = await db.Database.BeginTransactionAsync();

        // Exact global lock order: Events -> Users -> Bookings -> TicketPasses
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT [Id] FROM [Events] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {eventId}");

        var balanceBefore = await db.Database
            .SqlQuery<decimal?>($"SELECT CAST([WalletBalance] AS decimal(18,2)) AS [Value] FROM [Users] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {userId}")
            .FirstOrDefaultAsync() ?? 0m;

        var booking = await db.Bookings
            .FromSql($"SELECT * FROM [Bookings] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {bookingId}")
            .FirstOrDefaultAsync();

        if (booking is null || booking.Status is BookingStatus.Cancelled or BookingStatus.Rejected)
        {
            await tx.RollbackAsync();
            return;
        }

        var passes = await db.TicketPasses
            .Where(p => p.BookingId == bookingId)
            .ToListAsync();

        var wasConfirmed = booking.Status == BookingStatus.Confirmed;
        var now = DateTimeOffset.UtcNow;

        if (wasConfirmed)
        {
            await db.Events
                .Where(e => e.Id == eventId)
                .ExecuteUpdateAsync(s => s.SetProperty(
                    e => e.AvailableTickets,
                    e => e.AvailableTickets + booking.Quantity > e.TotalTickets
                        ? e.TotalTickets
                        : e.AvailableTickets + booking.Quantity));

            var purchaseTx = await db.WalletTransactions
                .AsNoTracking()
                .FirstOrDefaultAsync(t => t.BookingId == bookingId && t.Type == WalletTransactionType.Purchase);

            if (purchaseTx is not null)
            {
                await db.Users
                    .Where(u => u.Id == userId)
                    .ExecuteUpdateAsync(s => s.SetProperty(
                        u => u.WalletBalance,
                        u => u.WalletBalance + purchaseTx.Amount));

                db.WalletTransactions.Add(new WalletTransaction
                {
                    Id = Guid.NewGuid(),
                    UserId = userId,
                    BookingId = bookingId,
                    Type = WalletTransactionType.Refund,
                    Amount = purchaseTx.Amount,
                    BalanceBefore = balanceBefore,
                    BalanceAfter = balanceBefore + purchaseTx.Amount,
                    Description = "Concurrent SQL deadlock test refund",
                    CreatedAt = now
                });
            }

            foreach (var pass in passes)
            {
                pass.IsVoided = true;
            }
        }

        booking.Status = BookingStatus.Cancelled;
        booking.CancelledAt = now;

        await db.SaveChangesAsync();
        await tx.CommitAsync();
    }
}
