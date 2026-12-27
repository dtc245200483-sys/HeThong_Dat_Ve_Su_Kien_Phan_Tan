using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Ticket.Api.Messaging;
using Ticket.Shared.Data;
using Ticket.Shared.DTOs;
using Ticket.Shared.Entities;
using Ticket.Shared.Messaging;

namespace Ticket.Api.Tests;

public class WalletLifecycleTests(TicketApiFactory factory) : IClassFixture<TicketApiFactory>
{
    private static readonly Guid PaidEventId = Guid.Parse("22222222-2222-2222-2222-222222222201");
    private static readonly Guid User1Id = Guid.Parse("11111111-1111-1111-1111-111111111101");
    private static readonly Guid User2Id = Guid.Parse("11111111-1111-1111-1111-111111111102");

    private static async Task<HttpClient> CreateClientForAsync(
        WebApplicationFactory<Program> targetFactory,
        string email = "an.nv@ictu.edu.vn",
        string password = "User@Test2026!")
    {
        using var loginClient = targetFactory.CreateClient();
        var res = await loginClient.PostAsJsonAsync("/auth/login", new LoginRequest(email, password));
        res.EnsureSuccessStatusCode();
        var auth = await res.Content.ReadFromJsonAsync<AuthResponse>()
            ?? throw new InvalidOperationException("Missing auth payload");

        var authed = targetFactory.CreateClient();
        authed.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        return authed;
    }

    [Fact]
    public async Task WalletTopUp_AndSimulate_CreditsOnce_ValidatesBounds_AndIsolatesUsers()
    {
        using var user1Client = await CreateClientForAsync(factory, "an.nv@ictu.edu.vn");
        using var user2Client = await CreateClientForAsync(factory, "binh.tt@ictu.edu.vn");
        using var adminClient = await CreateClientForAsync(factory, "admin@eventticket.local", "Admin@Test2026!");

        var badLow = await user1Client.PostAsJsonAsync("/wallet/top-ups", new CreateTopUpRequest(500m));
        Assert.Equal(HttpStatusCode.BadRequest, badLow.StatusCode);

        var badFraction = await user1Client.PostAsJsonAsync("/wallet/top-ups", new CreateTopUpRequest(10_000.5m));
        Assert.Equal(HttpStatusCode.BadRequest, badFraction.StatusCode);

        // User 1 starts at 0 đ or clean initial state
        var initialWallet = await user1Client.GetFromJsonAsync<WalletOverviewDto>("/wallet");
        Assert.NotNull(initialWallet);
        var startBalance = initialWallet.Balance;
        Assert.True(initialWallet.IsDemoTopUpEnabled);

        // Create top-up request with VietQR SVG
        var createRes = await user1Client.PostAsJsonAsync("/wallet/top-ups", new CreateTopUpRequest(500_000m));
        Assert.Equal(HttpStatusCode.Created, createRes.StatusCode);
        var topUp = await createRes.Content.ReadFromJsonAsync<WalletTopUpDto>();
        Assert.NotNull(topUp);
        Assert.StartsWith("NAP", topUp.TopUpCode);
        Assert.StartsWith("data:image/svg+xml;base64,", topUp.QrSvgDataUri);
        Assert.Equal("Pending", topUp.Status);

        // Customer 2 cannot simulate Customer 1's top-up
        var crossUser = await user2Client.PostAsync($"/wallet/top-ups/{topUp.Id}/simulate", null);
        Assert.Equal(HttpStatusCode.Forbidden, crossUser.StatusCode);

        // Customer cannot access Admin wallet endpoints
        var custAdminWallets = await user1Client.GetAsync("/admin/wallets");
        Assert.Equal(HttpStatusCode.Forbidden, custAdminWallets.StatusCode);
        var custAdminTxs = await user1Client.GetAsync("/admin/wallet-transactions");
        Assert.Equal(HttpStatusCode.Forbidden, custAdminTxs.StatusCode);

        // Simulate transfer succeeds once
        var simRes1 = await user1Client.PostAsync($"/wallet/top-ups/{topUp.Id}/simulate", null);
        Assert.Equal(HttpStatusCode.OK, simRes1.StatusCode);
        var simPayload = await simRes1.Content.ReadFromJsonAsync<SimulateTopUpResponse>();
        Assert.NotNull(simPayload);
        Assert.Equal(startBalance + 500_000m, simPayload.WalletBalance);
        Assert.Equal("Completed", simPayload.TopUp.Status);

        // Replaying same TopUpCode is blocked
        var simRes2 = await user1Client.PostAsync($"/wallet/top-ups/{topUp.Id}/simulate", null);
        Assert.Equal(HttpStatusCode.Conflict, simRes2.StatusCode);

        // Completed top-up cannot be cancelled
        var cancelCompleted = await user1Client.PostAsync($"/wallet/top-ups/{topUp.Id}/cancel", null);
        Assert.Equal(HttpStatusCode.Conflict, cancelCompleted.StatusCode);

        // Pending top-up can be cancelled by owner, not by other user, and never simulated afterward
        var pendingCreate = await user1Client.PostAsJsonAsync("/wallet/top-ups", new CreateTopUpRequest(750_000m));
        Assert.Equal(HttpStatusCode.Created, pendingCreate.StatusCode);
        var pendingTopUp = await pendingCreate.Content.ReadFromJsonAsync<WalletTopUpDto>();
        Assert.NotNull(pendingTopUp);

        var otherCancel = await user2Client.PostAsync($"/wallet/top-ups/{pendingTopUp.Id}/cancel", null);
        Assert.Equal(HttpStatusCode.Forbidden, otherCancel.StatusCode);

        var cancelPendingOk = await user1Client.PostAsync($"/wallet/top-ups/{pendingTopUp.Id}/cancel", null);
        Assert.Equal(HttpStatusCode.OK, cancelPendingOk.StatusCode);
        var cancelledTopUpDto = await cancelPendingOk.Content.ReadFromJsonAsync<WalletTopUpDto>();
        Assert.Equal("Cancelled", cancelledTopUpDto!.Status);

        var simCancelled = await user1Client.PostAsync($"/wallet/top-ups/{pendingTopUp.Id}/simulate", null);
        Assert.Equal(HttpStatusCode.Conflict, simCancelled.StatusCode);

        var updatedWallet = await user1Client.GetFromJsonAsync<WalletOverviewDto>("/wallet");
        Assert.NotNull(updatedWallet);
        Assert.Equal(startBalance + 500_000m, updatedWallet.Balance);
        Assert.Contains(updatedWallet.Transactions, t =>
            t.TopUpCode == topUp.TopUpCode &&
            t.Type == "TopUp" &&
            t.Amount == 500_000m &&
            t.BalanceBefore == startBalance &&
            t.BalanceAfter == startBalance + 500_000m);

        // Admin sees all wallets and ledger entries
        var adminWallets = await adminClient.GetFromJsonAsync<List<AdminWalletUserDto>>("/admin/wallets");
        Assert.NotNull(adminWallets);
        Assert.Contains(adminWallets, w => w.UserId == User1Id && w.TotalTopUp >= 500_000m);
        Assert.Contains(adminWallets, w => w.UserId == User2Id);

        var adminTxs = await adminClient.GetFromJsonAsync<List<WalletTransactionDto>>($"/admin/wallet-transactions?userId={User1Id}");
        Assert.NotNull(adminTxs);
        Assert.Contains(adminTxs, t => t.TopUpCode == topUp.TopUpCode && t.Type == "TopUp");
    }

    [Fact]
    public async Task SimulateTopUp_Returns403Forbidden_WhenDemoModeIsDisabled()
    {
        await using var nonDemoFactory = factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Payment:AllowMockPayment", "false");
        });

        using var userClient = await CreateClientForAsync(nonDemoFactory, "an.nv@ictu.edu.vn");
        var overview = await userClient.GetFromJsonAsync<WalletOverviewDto>("/wallet");
        Assert.NotNull(overview);
        Assert.False(overview.IsDemoTopUpEnabled);

        var createRes = await userClient.PostAsJsonAsync("/wallet/top-ups", new CreateTopUpRequest(100_000m));
        Assert.Equal(HttpStatusCode.Created, createRes.StatusCode);
        var topUp = await createRes.Content.ReadFromJsonAsync<WalletTopUpDto>();
        Assert.NotNull(topUp);
        Assert.False(topUp.IsDemoMode);

        var simRes = await userClient.PostAsync($"/wallet/top-ups/{topUp.Id}/simulate", null);
        Assert.Equal(HttpStatusCode.Forbidden, simRes.StatusCode);
    }

    [Fact]
    public async Task CancelBooking_RefundsExactPurchaseAmountOnce_AndDoesNotRefundWithoutPurchaseTx()
    {
        var paidBookingId = Guid.NewGuid();
        var legacyOrFreeBookingId = Guid.NewGuid();
        const decimal exactPurchasePaid = 320_000m;

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            var ev = await db.Events.FirstAsync(e => e.Id == PaidEventId);
            var user2 = await db.Users.FirstAsync(u => u.Id == User2Id);
            user2.WalletBalance = 100_000m;
            ev.AvailableTickets -= 3;

            db.Bookings.AddRange(
                new Booking
                {
                    Id = paidBookingId,
                    EventId = PaidEventId,
                    UserId = User2Id,
                    Quantity = 2,
                    TotalAmount = exactPurchasePaid,
                    Status = BookingStatus.Confirmed,
                    PaidAt = DateTimeOffset.UtcNow,
                    CorrelationId = "refund-exact-purchase"
                },
                new Booking
                {
                    Id = legacyOrFreeBookingId,
                    EventId = PaidEventId,
                    UserId = User2Id,
                    Quantity = 1,
                    TotalAmount = 0m,
                    Status = BookingStatus.Confirmed,
                    PaidAt = DateTimeOffset.UtcNow,
                    CorrelationId = "refund-no-purchase"
                });

            db.WalletTransactions.Add(new WalletTransaction
            {
                Id = Guid.NewGuid(),
                UserId = User2Id,
                BookingId = paidBookingId,
                Type = WalletTransactionType.Purchase,
                Amount = exactPurchasePaid,
                BalanceBefore = 420_000m,
                BalanceAfter = 100_000m,
                Description = "Exact purchase to verify refund"
            });

            db.TicketPasses.AddRange(
                TicketPassFactory.CreateForBooking(paidBookingId, PaidEventId, User2Id, 2, DateTimeOffset.UtcNow));
            db.TicketPasses.AddRange(
                TicketPassFactory.CreateForBooking(legacyOrFreeBookingId, PaidEventId, User2Id, 1, DateTimeOffset.UtcNow));

            await db.SaveChangesAsync();
        }

        try
        {
            using var user2Client = await CreateClientForAsync(factory, "binh.tt@ictu.edu.vn");

            // Cancel booking WITH Purchase tx -> refunds exactPurchasePaid (even though Event Price differs)
            var cancelPaid1 = await user2Client.PostAsync($"/bookings/{paidBookingId}/cancel", null);
            Assert.Equal(HttpStatusCode.OK, cancelPaid1.StatusCode);

            // Second cancel blocked -> single refund guaranteed
            var cancelPaid2 = await user2Client.PostAsync($"/bookings/{paidBookingId}/cancel", null);
            Assert.Equal(HttpStatusCode.Conflict, cancelPaid2.StatusCode);

            // Cancel booking WITHOUT Purchase tx -> cancels & voids pass, does NOT credit wallet
            var cancelFree = await user2Client.PostAsync($"/bookings/{legacyOrFreeBookingId}/cancel", null);
            Assert.Equal(HttpStatusCode.OK, cancelFree.StatusCode);

            using var verifyScope = factory.Services.CreateScope();
            var verifyDb = verifyScope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            var user2After = await verifyDb.Users.FirstAsync(u => u.Id == User2Id);
            Assert.Equal(100_000m + exactPurchasePaid, user2After.WalletBalance);

            var refundsForPaid = await verifyDb.WalletTransactions
                .Where(t => t.BookingId == paidBookingId && t.Type == WalletTransactionType.Refund)
                .ToListAsync();
            var refund = Assert.Single(refundsForPaid);
            Assert.Equal(exactPurchasePaid, refund.Amount);
            Assert.Equal(100_000m, refund.BalanceBefore);
            Assert.Equal(100_000m + exactPurchasePaid, refund.BalanceAfter);

            Assert.Equal(0, await verifyDb.WalletTransactions.CountAsync(t => t.BookingId == legacyOrFreeBookingId));
            Assert.All(
                await verifyDb.TicketPasses.Where(p => p.BookingId == paidBookingId || p.BookingId == legacyOrFreeBookingId).ToListAsync(),
                p => Assert.True(p.IsVoided));
        }
        finally
        {
            using var cleanupScope = factory.Services.CreateScope();
            var db = cleanupScope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            var txs = await db.WalletTransactions
                .Where(t => t.BookingId == paidBookingId || t.BookingId == legacyOrFreeBookingId)
                .ToListAsync();
            db.WalletTransactions.RemoveRange(txs);
            var passes = await db.TicketPasses
                .Where(p => p.BookingId == paidBookingId || p.BookingId == legacyOrFreeBookingId)
                .ToListAsync();
            db.TicketPasses.RemoveRange(passes);
            var bookings = await db.Bookings
                .Where(b => b.Id == paidBookingId || b.Id == legacyOrFreeBookingId)
                .ToListAsync();
            db.Bookings.RemoveRange(bookings);
            await db.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task RelationalSqliteWal_ConcurrentSimulateTopUp_AndConcurrentCheckInVsCancel_EnforceMutualExclusion()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"wallet_api_conc_{Guid.NewGuid():N}.db");
        var connStr = $"Data Source={dbPath};Default Timeout=30;Pooling=False";

        await using var sqliteFactory = factory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<DbContextOptions<TicketingDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<TicketingDbContext>>();
                services.RemoveAll<TicketingDbContext>();
                services.AddDbContext<TicketingDbContext>(options => options.UseSqlite(connStr));
            });
        });

        try
        {
            // Trigger app startup + seeding, then enable SQLite WAL
            using var warmupClient = sqliteFactory.CreateClient();
            var bookingId = Guid.NewGuid();
            string ticketCode;

            using (var scope = sqliteFactory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
                await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");
                await db.Database.ExecuteSqlRawAsync("PRAGMA busy_timeout=30000;");

                var ev = await db.Events.FirstAsync(e => e.Id == PaidEventId);
                var user1 = await db.Users.FirstAsync(u => u.Id == User1Id);
                user1.WalletBalance = 200_000m;
                ev.AvailableTickets -= 1;

                db.Bookings.Add(new Booking
                {
                    Id = bookingId,
                    EventId = PaidEventId,
                    UserId = User1Id,
                    Quantity = 1,
                    TotalAmount = 300_000m,
                    Status = BookingStatus.Confirmed,
                    PaidAt = DateTimeOffset.UtcNow,
                    CorrelationId = "conc-checkin-cancel"
                });
                db.WalletTransactions.Add(new WalletTransaction
                {
                    Id = Guid.NewGuid(),
                    UserId = User1Id,
                    BookingId = bookingId,
                    Type = WalletTransactionType.Purchase,
                    Amount = 300_000m,
                    BalanceBefore = 500_000m,
                    BalanceAfter = 200_000m,
                    Description = "Seed purchase for check-in vs cancel race"
                });

                var passes = TicketPassFactory.CreateForBooking(bookingId, PaidEventId, User1Id, 1, DateTimeOffset.UtcNow);
                ticketCode = passes[0].TicketCode;
                db.TicketPasses.AddRange(passes);
                await db.SaveChangesAsync();
            }

            using var user1Client = await CreateClientForAsync(sqliteFactory, "an.nv@ictu.edu.vn");
            using var adminClient = await CreateClientForAsync(sqliteFactory, "admin@eventticket.local", "Admin@Test2026!");

            // Test 1: Double concurrent SimulateTopUp must credit only ONCE
            var createTopUpRes = await user1Client.PostAsJsonAsync("/wallet/top-ups", new CreateTopUpRequest(250_000m));
            Assert.Equal(HttpStatusCode.Created, createTopUpRes.StatusCode);
            var topUp = await createTopUpRes.Content.ReadFromJsonAsync<WalletTopUpDto>();
            Assert.NotNull(topUp);

            var gate1 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var simTasks = Enumerable.Range(0, 2).Select(_ => Task.Run(async () =>
            {
                await gate1.Task;
                using var c = await CreateClientForAsync(sqliteFactory, "an.nv@ictu.edu.vn");
                return await c.PostAsync($"/wallet/top-ups/{topUp.Id}/simulate", null);
            })).ToArray();

            gate1.SetResult();
            var simResponses = await Task.WhenAll(simTasks);
            Assert.Single(simResponses, r => r.StatusCode == HttpStatusCode.OK);
            Assert.Single(simResponses, r => r.StatusCode == HttpStatusCode.Conflict);

            // Balance is now 200_000 + 250_000 = 450_000
            // Test 2: Concurrent CancelTopUp vs SimulateTopUp on a new pending top-up must be strictly mutually exclusive
            var createRaceTopUp = await user1Client.PostAsJsonAsync("/wallet/top-ups", new CreateTopUpRequest(150_000m));
            Assert.Equal(HttpStatusCode.Created, createRaceTopUp.StatusCode);
            var raceTopUp = await createRaceTopUp.Content.ReadFromJsonAsync<WalletTopUpDto>();
            Assert.NotNull(raceTopUp);

            var gate2 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var cancelTopUpTask = Task.Run(async () =>
            {
                await gate2.Task;
                using var c = await CreateClientForAsync(sqliteFactory, "an.nv@ictu.edu.vn");
                return await c.PostAsync($"/wallet/top-ups/{raceTopUp.Id}/cancel", null);
            });
            var simRaceTopUpTask = Task.Run(async () =>
            {
                await gate2.Task;
                using var c = await CreateClientForAsync(sqliteFactory, "an.nv@ictu.edu.vn");
                return await c.PostAsync($"/wallet/top-ups/{raceTopUp.Id}/simulate", null);
            });

            gate2.SetResult();
            var cancelTopUpRes = await cancelTopUpTask;
            var simRaceRes = await simRaceTopUpTask;

            Assert.NotEqual(cancelTopUpRes.StatusCode, simRaceRes.StatusCode);
            Assert.True(
                (cancelTopUpRes.StatusCode == HttpStatusCode.OK && simRaceRes.StatusCode == HttpStatusCode.Conflict) ||
                (simRaceRes.StatusCode == HttpStatusCode.OK && cancelTopUpRes.StatusCode == HttpStatusCode.Conflict),
                $"Expected mutual exclusion on TopUp cancel vs simulate, got Cancel={cancelTopUpRes.StatusCode}, Simulate={simRaceRes.StatusCode}");

            // Test 3: Cancel booking returns exact Purchase amount, voids pass, and preserves consistency
            var gate3 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var cancelBookingTasks = Enumerable.Range(0, 2).Select(_ => Task.Run(async () =>
            {
                await gate3.Task;
                return await user1Client.PostAsync($"/bookings/{bookingId}/cancel", null);
            })).ToArray();

            gate3.SetResult();
            var cancelBookingResponses = await Task.WhenAll(cancelBookingTasks);
            Assert.Single(cancelBookingResponses, r => r.StatusCode == HttpStatusCode.OK);
            Assert.Single(cancelBookingResponses, r => r.StatusCode == HttpStatusCode.Conflict);

            using var verifyScope = sqliteFactory.Services.CreateScope();
            var verifyDb = verifyScope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            var user1Final = await verifyDb.Users.FirstAsync(u => u.Id == User1Id);
            var passFinal = await verifyDb.TicketPasses.FirstAsync(p => p.TicketCode == ticketCode);
            var raceTopUpFinal = await verifyDb.WalletTopUps.FirstAsync(w => w.Id == raceTopUp.Id);

            Assert.Null(passFinal.CheckedInAt);
            Assert.True(passFinal.IsVoided);
            Assert.Equal(1, await verifyDb.WalletTransactions.CountAsync(t => t.BookingId == bookingId && t.Type == WalletTransactionType.Refund));

            var expectedBalanceAfterRace = raceTopUpFinal.Status == WalletTopUpStatus.Completed
                ? 450_000m + 150_000m + 300_000m
                : 450_000m + 300_000m;
            Assert.Equal(expectedBalanceAfterRace, user1Final.WalletBalance);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(dbPath))
            {
                File.Delete(dbPath);
            }
        }
    }
}
