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

public class BookingProcessorTests
{
    private static ServiceProvider BuildSqliteInMemoryServices(out SqliteConnection keepAliveConnection)
    {
        keepAliveConnection = new SqliteConnection("Data Source=:memory:");
        keepAliveConnection.Open();

        var connection = keepAliveConnection;
        var services = new ServiceCollection()
            .AddDbContext<TicketingDbContext>(opt => opt.UseSqlite(connection))
            .BuildServiceProvider();

        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
        db.Database.EnsureCreated();
        return services;
    }

    [Fact]
    public async Task ProcessAsync_ConfirmsBookingAndDeductsTickets_WhenStockSufficient()
    {
        await using var services = BuildSqliteInMemoryServices(out var connection);
        await using var _ = connection;

        var eventId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var bookingId = Guid.NewGuid();
        var messageId = Guid.NewGuid();

        using (var scope = services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            db.Users.Add(new User { Id = userId, FullName = "User A", Email = "a@test.com", PhoneNumber = "0900000001" });
            db.Events.Add(new Event
            {
                Id = eventId,
                Title = "Concert",
                Venue = "Hall A",
                EventDate = DateTimeOffset.UtcNow.AddDays(5),
                Category = "Music",
                TotalTickets = 10,
                AvailableTickets = 5,
                Price = 100000
            });
            db.Bookings.Add(new BookingEntity
            {
                Id = bookingId,
                EventId = eventId,
                UserId = userId,
                Quantity = 3,
                Status = BookingStatus.Pending,
                CorrelationId = "corr-ok"
            });
            await db.SaveChangesAsync();
        }

        var processor = new BookingProcessor(
            services.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<BookingProcessor>.Instance);

        var outcome = await processor.ProcessAsync(new BookingRequestedEvent(
            messageId, bookingId, eventId, userId, 3, "corr-ok", DateTimeOffset.UtcNow));

        Assert.Equal(BookingProcessOutcome.Confirmed, outcome);

        using (var scope = services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            var ev = await db.Events.FirstAsync(e => e.Id == eventId);
            var booking = await db.Bookings.FirstAsync(b => b.Id == bookingId);
            var processed = await db.ProcessedMessages.FirstOrDefaultAsync(p => p.MessageId == messageId);

            Assert.Equal(2, ev.AvailableTickets);
            Assert.Equal(BookingStatus.Confirmed, booking.Status);
            Assert.NotNull(booking.ProcessedAt);
            Assert.NotNull(processed);
        }
    }

    [Fact]
    public async Task ProcessAsync_RejectsBookingWithoutChangingStock_WhenTicketsInsufficient()
    {
        await using var services = BuildSqliteInMemoryServices(out var connection);
        await using var _ = connection;

        var eventId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var bookingId = Guid.NewGuid();
        var messageId = Guid.NewGuid();

        using (var scope = services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            db.Users.Add(new User { Id = userId, FullName = "User B", Email = "b@test.com", PhoneNumber = "0900000002" });
            db.Events.Add(new Event
            {
                Id = eventId,
                Title = "Sold Out Show",
                Venue = "Hall B",
                EventDate = DateTimeOffset.UtcNow.AddDays(5),
                Category = "Show",
                TotalTickets = 5,
                AvailableTickets = 1,
                Price = 100000
            });
            db.Bookings.Add(new BookingEntity
            {
                Id = bookingId,
                EventId = eventId,
                UserId = userId,
                Quantity = 2,
                Status = BookingStatus.Pending,
                CorrelationId = "corr-reject"
            });
            await db.SaveChangesAsync();
        }

        var processor = new BookingProcessor(
            services.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<BookingProcessor>.Instance);

        var outcome = await processor.ProcessAsync(new BookingRequestedEvent(
            messageId, bookingId, eventId, userId, 2, "corr-reject", DateTimeOffset.UtcNow));

        Assert.Equal(BookingProcessOutcome.Rejected, outcome);

        using (var scope = services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            var ev = await db.Events.FirstAsync(e => e.Id == eventId);
            var booking = await db.Bookings.FirstAsync(b => b.Id == bookingId);

            Assert.Equal(1, ev.AvailableTickets);
            Assert.Equal(BookingStatus.Rejected, booking.Status);
            Assert.False(string.IsNullOrWhiteSpace(booking.RejectionReason));
        }
    }

    [Fact]
    public async Task ProcessAsync_IsIdempotent_WhenSameMessageDeliveredTwice()
    {
        await using var services = BuildSqliteInMemoryServices(out var connection);
        await using var _ = connection;

        var eventId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var bookingId = Guid.NewGuid();
        var messageId = Guid.NewGuid();

        using (var scope = services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            db.Users.Add(new User { Id = userId, FullName = "User C", Email = "c@test.com", PhoneNumber = "0900000003" });
            db.Events.Add(new Event
            {
                Id = eventId,
                Title = "Summit",
                Venue = "Hall C",
                EventDate = DateTimeOffset.UtcNow.AddDays(5),
                Category = "Tech",
                TotalTickets = 10,
                AvailableTickets = 4,
                Price = 50000
            });
            db.Bookings.Add(new BookingEntity
            {
                Id = bookingId,
                EventId = eventId,
                UserId = userId,
                Quantity = 2,
                Status = BookingStatus.Pending,
                CorrelationId = "corr-dup"
            });
            await db.SaveChangesAsync();
        }

        var processor = new BookingProcessor(
            services.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<BookingProcessor>.Instance);

        var evt = new BookingRequestedEvent(
            messageId, bookingId, eventId, userId, 2, "corr-dup", DateTimeOffset.UtcNow);

        var first = await processor.ProcessAsync(evt);
        var second = await processor.ProcessAsync(evt);

        Assert.Equal(BookingProcessOutcome.Confirmed, first);
        Assert.Equal(BookingProcessOutcome.DuplicateSkipped, second);

        using (var scope = services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            var ev = await db.Events.FirstAsync(e => e.Id == eventId);
            Assert.Equal(2, ev.AvailableTickets);
        }
    }

    [Fact]
    public async Task ProcessAsync_RejectsWithoutDecrementingTickets_WhenEventIsClosed()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"closed_evt_{Guid.NewGuid():N}.db");
        try
        {
            await using var services = new ServiceCollection()
                .AddDbContext<TicketingDbContext>(opt => opt.UseSqlite($"Data Source={dbPath}"))
                .BuildServiceProvider();

            var eventId = Guid.NewGuid();
            var userId = Guid.NewGuid();
            var bookingId = Guid.NewGuid();

            using (var scope = services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
                await db.Database.EnsureCreatedAsync();

                db.Users.Add(new User
                {
                    Id = userId,
                    FullName = "Closed Tester",
                    Email = "closed@ictu.edu.vn"
                });

                db.Events.Add(new Event
                {
                    Id = eventId,
                    Title = "Closed Worker Event",
                    Venue = "Hà Nội",
                    EventDate = DateTimeOffset.UtcNow.AddDays(5),
                    Category = "Concert",
                    TotalTickets = 10,
                    AvailableTickets = 10,
                    Price = 200000,
                    IsOpen = false
                });

                db.Bookings.Add(new BookingEntity
                {
                    Id = bookingId,
                    EventId = eventId,
                    UserId = userId,
                    Quantity = 2,
                    Status = BookingStatus.Pending,
                    CorrelationId = "closed-worker-1"
                });

                await db.SaveChangesAsync();
            }

            var processor = new BookingProcessor(
                services.GetRequiredService<IServiceScopeFactory>(),
                NullLogger<BookingProcessor>.Instance);

            var outcome = await processor.ProcessAsync(new BookingRequestedEvent(
                Guid.NewGuid(), bookingId, eventId, userId, 2, "closed-worker-1", DateTimeOffset.UtcNow));

            Assert.Equal(BookingProcessOutcome.Rejected, outcome);

            using (var scope = services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
                var ev = await db.Events.FirstAsync(e => e.Id == eventId);
                var booking = await db.Bookings.FirstAsync(b => b.Id == bookingId);

                Assert.Equal(10, ev.AvailableTickets);
                Assert.Equal(BookingStatus.Rejected, booking.Status);
                Assert.Contains("đóng bán", booking.RejectionReason, StringComparison.OrdinalIgnoreCase);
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

    [Fact]
    public async Task ProcessAsync_AllowsOnlyOneWinner_WhenTwoBookingsCompeteForLastTicket()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"ticketing_race_{Guid.NewGuid():N}.db");
        var connString = $"Data Source={dbPath};Default Timeout=5";

        try
        {
            await using var services = new ServiceCollection()
                .AddDbContext<TicketingDbContext>(opt => opt.UseSqlite(connString))
                .BuildServiceProvider();

            var eventId = Guid.NewGuid();
            var user1Id = Guid.NewGuid();
            var user2Id = Guid.NewGuid();
            var booking1Id = Guid.NewGuid();
            var booking2Id = Guid.NewGuid();

            using (var scope = services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
                await db.Database.EnsureCreatedAsync();
                await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");

                db.Users.AddRange(
                    new User { Id = user1Id, FullName = "User 1", Email = "u1@test.com", PhoneNumber = "0900000011" },
                    new User { Id = user2Id, FullName = "User 2", Email = "u2@test.com", PhoneNumber = "0900000012" });

                db.Events.Add(new Event
                {
                    Id = eventId,
                    Title = "Last Ticket Concert",
                    Venue = "Stadium",
                    EventDate = DateTimeOffset.UtcNow.AddDays(5),
                    Category = "Concert",
                    TotalTickets = 10,
                    AvailableTickets = 1,
                    Price = 500000
                });

                db.Bookings.AddRange(
                    new BookingEntity
                    {
                        Id = booking1Id,
                        EventId = eventId,
                        UserId = user1Id,
                        Quantity = 1,
                        Status = BookingStatus.Pending,
                        CorrelationId = "race-1"
                    },
                    new BookingEntity
                    {
                        Id = booking2Id,
                        EventId = eventId,
                        UserId = user2Id,
                        Quantity = 1,
                        Status = BookingStatus.Pending,
                        CorrelationId = "race-2"
                    });

                await db.SaveChangesAsync();
            }

            var processor = new BookingProcessor(
                services.GetRequiredService<IServiceScopeFactory>(),
                NullLogger<BookingProcessor>.Instance);

            var task1 = processor.ProcessAsync(new BookingRequestedEvent(
                Guid.NewGuid(), booking1Id, eventId, user1Id, 1, "race-1", DateTimeOffset.UtcNow));
            var task2 = processor.ProcessAsync(new BookingRequestedEvent(
                Guid.NewGuid(), booking2Id, eventId, user2Id, 1, "race-2", DateTimeOffset.UtcNow));

            var outcomes = await Task.WhenAll(task1, task2);

            Assert.Single(outcomes, o => o == BookingProcessOutcome.Confirmed);
            Assert.Single(outcomes, o => o == BookingProcessOutcome.Rejected);

            using (var scope = services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
                var ev = await db.Events.FirstAsync(e => e.Id == eventId);
                Assert.Equal(0, ev.AvailableTickets);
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

    [Fact]
    public async Task ProcessAsync_EnqueuesBookingOutcomeOutboxMessage_OnConfirmedAndRejected()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"OutcomeOutbox_{Guid.NewGuid():N}.db");
        try
        {
            await using var services = new ServiceCollection()
                .AddDbContext<TicketingDbContext>(opt => opt.UseSqlite($"Data Source={dbPath}"))
                .BuildServiceProvider();

            var eventId = Guid.NewGuid();
            var userId = Guid.NewGuid();
            var user2Id = Guid.NewGuid();
            var bookingOkId = Guid.NewGuid();
            var bookingFailId = Guid.NewGuid();

            using (var scope = services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
                await db.Database.EnsureCreatedAsync();

                db.Users.AddRange(
                    new User
                    {
                        Id = userId,
                        FullName = "Outcome Tester 1",
                        Email = "outcome1@ictu.edu.vn"
                    },
                    new User
                    {
                        Id = user2Id,
                        FullName = "Outcome Tester 2",
                        Email = "outcome2@ictu.edu.vn"
                    });

                db.Events.Add(new Event
                {
                    Id = eventId,
                    Title = "Outcome Event",
                    Venue = "Hall B",
                    EventDate = DateTimeOffset.UtcNow.AddDays(5),
                    Category = "Workshop",
                    TotalTickets = 5,
                    AvailableTickets = 2,
                    Price = 100000
                });

                db.Bookings.AddRange(
                    new BookingEntity
                    {
                        Id = bookingOkId,
                        EventId = eventId,
                        UserId = userId,
                        Quantity = 2,
                        Status = BookingStatus.Pending,
                        CorrelationId = "outbox-ok"
                    },
                    new BookingEntity
                    {
                        Id = bookingFailId,
                        EventId = eventId,
                        UserId = user2Id,
                        Quantity = 1,
                        Status = BookingStatus.Pending,
                        CorrelationId = "outbox-fail"
                    });

                await db.SaveChangesAsync();
            }

            var processor = new BookingProcessor(
                services.GetRequiredService<IServiceScopeFactory>(),
                NullLogger<BookingProcessor>.Instance);

            await processor.ProcessAsync(new BookingRequestedEvent(
                Guid.NewGuid(), bookingOkId, eventId, userId, 2, "outbox-ok", DateTimeOffset.UtcNow));

            await processor.ProcessAsync(new BookingRequestedEvent(
                Guid.NewGuid(), bookingFailId, eventId, user2Id, 1, "outbox-fail", DateTimeOffset.UtcNow));

            using (var scope = services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
                var outcomes = await db.OutboxMessages
                    .Where(m => m.EventType == nameof(BookingOutcomeEvent))
                    .ToListAsync();

                Assert.Equal(2, outcomes.Count);
                var confirmedMsg = Assert.Single(outcomes, m => m.CorrelationId == "outbox-ok");
                var rejectedMsg = Assert.Single(outcomes, m => m.CorrelationId == "outbox-fail");
                Assert.Contains("\"Status\":\"Confirmed\"", confirmedMsg.Payload);
                Assert.Contains("\"AvailableTickets\":0", confirmedMsg.Payload);
                Assert.Contains("\"Status\":\"Rejected\"", rejectedMsg.Payload);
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

    [Fact]
    public async Task ProcessAsync_RejectsAndPreservesStock_WhenUserExceedsEventMaxTicketsPerUser()
    {
        await using var services = BuildSqliteInMemoryServices(out var connection);
        await using var _ = connection;

        var eventId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var existingBookingId = Guid.NewGuid();
        var overQuotaBookingId = Guid.NewGuid();

        using (var scope = services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            db.Users.Add(new User { Id = userId, FullName = "Quota User", Email = "quota@test.com", PhoneNumber = "0900000088" });
            db.Events.Add(new Event
            {
                Id = eventId,
                Title = "Quota Concert",
                Venue = "Hall Q",
                EventDate = DateTimeOffset.UtcNow.AddDays(5),
                Category = "Concert",
                TotalTickets = 20,
                AvailableTickets = 17,
                Price = 100000,
                MaxTicketsPerUser = 4
            });
            db.Bookings.AddRange(
                new BookingEntity
                {
                    Id = existingBookingId,
                    EventId = eventId,
                    UserId = userId,
                    Quantity = 3,
                    Status = BookingStatus.Confirmed,
                    CorrelationId = "quota-prev"
                },
                new BookingEntity
                {
                    Id = overQuotaBookingId,
                    EventId = eventId,
                    UserId = userId,
                    Quantity = 2,
                    Status = BookingStatus.Pending,
                    CorrelationId = "quota-over"
                });
            await db.SaveChangesAsync();
        }

        var processor = new BookingProcessor(
            services.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<BookingProcessor>.Instance);

        var outcome = await processor.ProcessAsync(new BookingRequestedEvent(
            Guid.NewGuid(), overQuotaBookingId, eventId, userId, 2, "quota-over", DateTimeOffset.UtcNow));

        Assert.Equal(BookingProcessOutcome.Rejected, outcome);

        using (var scope = services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            var ev = await db.Events.FirstAsync(e => e.Id == eventId);
            var booking = await db.Bookings.FirstAsync(b => b.Id == overQuotaBookingId);
            Assert.Equal(17, ev.AvailableTickets);
            Assert.Equal(BookingStatus.Rejected, booking.Status);
            Assert.Contains("tối đa", booking.RejectionReason ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task ProcessAsync_RejectsWithoutDeductingStock_WhenEventMaxTicketsPerUserIsZero()
    {
        await using var services = BuildSqliteInMemoryServices(out var connection);
        await using var _ = connection;

        var eventId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var bookingId = Guid.NewGuid();

        using (var scope = services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            db.Users.Add(new User { Id = userId, FullName = "Blocked Customer", Email = "blocked@test.com", PhoneNumber = "0900000089" });
            db.Events.Add(new Event
            {
                Id = eventId,
                Title = "Admin Blocked Sales Event",
                Venue = "Hall Lock",
                EventDate = DateTimeOffset.UtcNow.AddDays(5),
                Category = "Concert",
                TotalTickets = 20,
                AvailableTickets = 20,
                Price = 100000,
                MaxTicketsPerUser = 0
            });
            db.Bookings.Add(new BookingEntity
            {
                Id = bookingId,
                EventId = eventId,
                UserId = userId,
                Quantity = 1,
                Status = BookingStatus.Pending,
                CorrelationId = "quota-zero"
            });
            await db.SaveChangesAsync();
        }

        var processor = new BookingProcessor(
            services.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<BookingProcessor>.Instance);

        var outcome = await processor.ProcessAsync(new BookingRequestedEvent(
            Guid.NewGuid(), bookingId, eventId, userId, 1, "quota-zero", DateTimeOffset.UtcNow));

        Assert.Equal(BookingProcessOutcome.Rejected, outcome);

        using (var scope = services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            var ev = await db.Events.FirstAsync(e => e.Id == eventId);
            Assert.Equal(20, ev.AvailableTickets);
        }
    }
}
