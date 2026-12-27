using Booking.Worker.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Ticket.Shared.Contracts;
using Ticket.Shared.Data;
using Ticket.Shared.Entities;
using BookingEntity = Ticket.Shared.Entities.Booking;

namespace Booking.Worker.Tests;

public class StressConcurrencyTests
{
    [Fact]
    public async Task ProcessAsync_100ConcurrentBookings_NeverOversellsAndMaintainsNonNegativeStock()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"stress_100_{Guid.NewGuid():N}.db");
        var connString = $"Data Source={dbPath};Default Timeout=30;Pooling=False";

        try
        {
            await using var services = new ServiceCollection()
                .AddDbContext<TicketingDbContext>(opt => opt.UseSqlite(connString))
                .BuildServiceProvider();

            const int totalRequests = 100;
            const int availableTickets = 5;
            var eventId = Guid.NewGuid();
            var requests = new List<BookingRequestedEvent>(totalRequests);

            using (var scope = services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
                await db.Database.EnsureCreatedAsync();
                await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");
                await db.Database.ExecuteSqlRawAsync("PRAGMA busy_timeout=30000;");

                db.Events.Add(new Event
                {
                    Id = eventId,
                    Title = "Stress Concert 100",
                    Venue = "Mega Arena",
                    EventDate = DateTimeOffset.UtcNow.AddDays(14),
                    Category = "Concert",
                    TotalTickets = 50,
                    AvailableTickets = availableTickets,
                    Price = 500000
                });

                for (var i = 0; i < totalRequests; i++)
                {
                    var userId = Guid.NewGuid();
                    var bookingId = Guid.NewGuid();
                    var correlationId = $"stress-{i:D3}";

                    db.Users.Add(new User
                    {
                        Id = userId,
                        FullName = $"Stress User {i}",
                        Email = $"stress-{i}@test.local",
                        WalletBalance = 1_000_000m
                    });

                    db.Bookings.Add(new BookingEntity
                    {
                        Id = bookingId,
                        EventId = eventId,
                        UserId = userId,
                        Quantity = 1,
                        Status = BookingStatus.Pending,
                        CorrelationId = correlationId
                    });

                    requests.Add(new BookingRequestedEvent(
                        MessageId: Guid.NewGuid(),
                        BookingId: bookingId,
                        EventId: eventId,
                        UserId: userId,
                        Quantity: 1,
                        CorrelationId: correlationId,
                        RequestedAt: DateTimeOffset.UtcNow));
                }

                await db.SaveChangesAsync();
            }

            var processor = new BookingProcessor(
                services.GetRequiredService<IServiceScopeFactory>(),
                NullLogger<BookingProcessor>.Instance);

            var tasks = requests
                .Select(req => Task.Run(() => processor.ProcessAsync(req)))
                .ToArray();

            var outcomes = await Task.WhenAll(tasks);

            Assert.Equal(availableTickets, outcomes.Count(o => o == BookingProcessOutcome.Confirmed));
            Assert.Equal(totalRequests - availableTickets, outcomes.Count(o => o == BookingProcessOutcome.Rejected));

            using (var scope = services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
                var ev = await db.Events.FirstAsync(e => e.Id == eventId);
                Assert.Equal(0, ev.AvailableTickets);

                var confirmedDb = await db.Bookings.CountAsync(b => b.EventId == eventId && b.Status == BookingStatus.Confirmed);
                var rejectedDb = await db.Bookings.CountAsync(b => b.EventId == eventId && b.Status == BookingStatus.Rejected);
                var outcomeEvents = await db.OutboxMessages.CountAsync(m => m.EventType == nameof(BookingOutcomeEvent));
                var purchases = await db.WalletTransactions.CountAsync(t => t.Type == WalletTransactionType.Purchase);
                var negativeWallets = await db.Users.CountAsync(u => u.WalletBalance < 0m);

                Assert.Equal(availableTickets, confirmedDb);
                Assert.Equal(totalRequests - availableTickets, rejectedDb);
                Assert.Equal(totalRequests, outcomeEvents);
                Assert.Equal(availableTickets, purchases);
                Assert.Equal(0, negativeWallets);
            }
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
