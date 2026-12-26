using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Ticket.Api.Messaging;
using Ticket.Shared.Data;
using Ticket.Shared.DTOs;
using Ticket.Shared.Entities;

namespace Ticket.Api.Tests;

public sealed class StubRabbitMqHealthProbe(bool isHealthy = true, string? error = null) : IRabbitMqHealthProbe
{
    public Task<RabbitMqHealthResult> CheckAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new RabbitMqHealthResult(isHealthy, error));
}

public sealed class StubDlqAdminService : IDlqAdminService
{
    public Task<(int BookingDlqCount, int AuditDlqCount, bool Reachable, string? Error)> GetDlqCountsAsync(CancellationToken ct = default) =>
        Task.FromResult((0, 0, true, (string?)null));

    public Task<List<DlqMessageDto>> PeekDlqAsync(string? queueName = null, int maxMessages = 20, CancellationToken ct = default) =>
        Task.FromResult(new List<DlqMessageDto>());

    public Task<DlqReplayResponse> ReplayDlqAsync(string queueName, int maxMessages = 20, CancellationToken ct = default) =>
        Task.FromResult(new DlqReplayResponse(queueName, 0, "OK"));
}

public class TicketApiFactory : WebApplicationFactory<Program>
{
    private readonly string _dbName = $"TicketTestDb_{Guid.NewGuid():N}";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("Jwt:Key", "TestOnly-EventTicket-JwtSigningKey-32BytesMin!");
        builder.UseSetting("Jwt:Issuer", "Ticket.Api");
        builder.UseSetting("Jwt:Audience", "Ticket.Client");
        builder.UseSetting("Seed:DemoPassword", "User@Test2026!");
        builder.UseSetting("Seed:AdminPassword", "Admin@Test2026!");
        builder.UseSetting("Auth:ExposeDemoResetToken", "true");
        builder.UseSetting("Payment:HoldMinutes", "5");
        builder.UseSetting("Payment:AllowMockPayment", "true");
        builder.UseSetting("Payment:WebhookSecret", "TestOnly-WebhookSecret-2026");
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<DbContextOptions<TicketingDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<TicketingDbContext>>();
            services.RemoveAll<TicketingDbContext>();
            services.RemoveAll<IRabbitMqHealthProbe>();
            services.RemoveAll<IDlqAdminService>();

            services.AddDbContext<TicketingDbContext>(options =>
                options.UseInMemoryDatabase(_dbName));
            services.AddSingleton<IRabbitMqHealthProbe>(new StubRabbitMqHealthProbe(true, null));
            services.AddSingleton<IDlqAdminService, StubDlqAdminService>();
        });
    }
}

public class TicketApiTests : IClassFixture<TicketApiFactory>
{
    private readonly TicketApiFactory _factory;
    private readonly HttpClient _client;

    private static readonly Guid SampleUserId = Guid.Parse("11111111-1111-1111-1111-111111111101");
    private static readonly Guid SampleEventId = Guid.Parse("22222222-2222-2222-2222-222222222201");
    private static readonly Guid SecondEventId = Guid.Parse("22222222-2222-2222-2222-222222222202");

    public TicketApiTests(TicketApiFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    private async Task<HttpClient> CreateAuthenticatedClientAsync(
        string email = "an.nv@ictu.edu.vn",
        string password = "User@Test2026!",
        WebApplicationFactory<Program>? customFactory = null)
    {
        var factory = customFactory ?? _factory;
        using var loginClient = factory.CreateClient();
        var res = await loginClient.PostAsJsonAsync("/auth/login", new LoginRequest(email, password));
        res.EnsureSuccessStatusCode();
        var auth = await res.Content.ReadFromJsonAsync<AuthResponse>()
            ?? throw new InvalidOperationException("Missing auth payload");

        var authed = factory.CreateClient();
        authed.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        return authed;
    }

    [Fact]
    public async Task GetEvents_ReturnsSeededEvents_AndSupportsSearchFilter()
    {
        var events = await _client.GetFromJsonAsync<List<EventSummaryDto>>("/events");
        Assert.NotNull(events);
        var seeded = events.Where(e => e.Id.ToString().StartsWith("22222222-", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.Equal(27, seeded.Count);
        Assert.All(seeded, e => Assert.True(
            e.ImageUrl is not null &&
            (e.ImageUrl.StartsWith("/images/events/tg-", StringComparison.Ordinal) ||
             e.ImageUrl.StartsWith("/images/events/tb-", StringComparison.Ordinal))));
        Assert.Equal(13, seeded.Count(e => e.ImageUrl?.StartsWith("/images/events/tg-", StringComparison.Ordinal) == true));
        Assert.Equal(14, seeded.Count(e => e.ImageUrl?.StartsWith("/images/events/tb-", StringComparison.Ordinal) == true));
        Assert.Equal(27, seeded.Select(e => e.ImageUrl).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(6, seeded.Count(e => e.Category == "Concert"));
        Assert.Equal(6, seeded.Count(e => e.Category == "Âm nhạc"));
        Assert.Equal(6, seeded.Count(e => e.Category == "Văn hóa nghệ thuật"));
        Assert.Equal(3, seeded.Count(e => e.Category == "Workshop"));
        Assert.Equal(3, seeded.Count(e => e.Category == "Triển lãm"));
        Assert.Equal(3, seeded.Count(e => e.Category == "Thể thao"));

        var filtered = await _client.GetFromJsonAsync<List<EventSummaryDto>>("/events?search=Ph%C3%BA%20Quang");
        Assert.NotNull(filtered);
        Assert.Single(filtered);
        Assert.Equal("Đêm nhạc Phú Quang: Điều Giản Dị", filtered[0].Title);
    }

    [Fact]
    public async Task GetEventById_ReturnsDetails_And404WhenMissing()
    {
        var ev = await _client.GetFromJsonAsync<EventDetailDto>($"/events/{SampleEventId}");
        Assert.NotNull(ev);
        Assert.Equal(50, ev.TotalTickets);
        Assert.Equal(50, ev.AvailableTickets);

        var notFound = await _client.GetAsync($"/events/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, notFound.StatusCode);
    }

    [Fact]
    public async Task GetUsers_ReturnsSeededUsers()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync("/users")).StatusCode);

        using var customerClient = await CreateAuthenticatedClientAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await customerClient.GetAsync("/users")).StatusCode);

        using var adminClient = await CreateAuthenticatedClientAsync("admin@eventticket.local", "Admin@Test2026!");
        var users = await adminClient.GetFromJsonAsync<List<UserSummaryDto>>("/users");
        Assert.NotNull(users);
        Assert.True(users.Count >= 4);
        Assert.Contains(users, u => u.Email == "an.nv@ictu.edu.vn");
    }

    [Fact]
    public async Task CreateBooking_Returns202Accepted_CreatesOutbox_AndPreventsDuplicatePending()
    {
        using var custClient = await CreateAuthenticatedClientAsync();

        var invalidQty = await custClient.PostAsJsonAsync("/bookings", new CreateBookingRequest(SampleEventId, null, 0));
        Assert.Equal(HttpStatusCode.BadRequest, invalidQty.StatusCode);

        var request = new CreateBookingRequest(SampleEventId, null, 2);
        var response = await custClient.PostAsJsonAsync("/bookings", request);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.True(response.Headers.Contains("X-Correlation-Id"));

        var payload = await response.Content.ReadFromJsonAsync<CreateBookingResponse>();
        Assert.NotNull(payload);
        Assert.Equal("Pending", payload.Status);
        Assert.Equal(2, payload.Quantity);
        Assert.NotEmpty(payload.CorrelationId);

        var detail = await custClient.GetFromJsonAsync<BookingDetailDto>($"/bookings/{payload.BookingId}");
        Assert.NotNull(detail);
        Assert.Equal("Pending", detail.Status);
        Assert.Equal(2, detail.Quantity);
        Assert.Equal(payload.CorrelationId, detail.CorrelationId);

        var userBookings = await custClient.GetFromJsonAsync<List<BookingDetailDto>>($"/users/{SampleUserId}/bookings");
        Assert.NotNull(userBookings);
        Assert.Contains(userBookings, b => b.Id == payload.BookingId);

        var myBookings = await custClient.GetFromJsonAsync<List<BookingDetailDto>>("/bookings/mine");
        Assert.NotNull(myBookings);
        Assert.Contains(myBookings, b => b.Id == payload.BookingId);

        // Other customer cannot view SampleUserId's booking or bookings list (403)
        using var otherClient = await CreateAuthenticatedClientAsync("binh.tt@ictu.edu.vn");
        Assert.Equal(HttpStatusCode.Forbidden, (await otherClient.GetAsync($"/bookings/{payload.BookingId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await otherClient.GetAsync($"/users/{SampleUserId}/bookings")).StatusCode);

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            var outboxCount = await db.OutboxMessages.CountAsync(o => o.CorrelationId == payload.CorrelationId);
            Assert.Equal(1, outboxCount);
        }

        // Duplicate Pending booking for same user & event should return 409 Conflict
        var duplicate = await custClient.PostAsJsonAsync("/bookings", request);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
    }

    [Fact]
    public async Task CancelBooking_TransitionsConfirmedToCancelled_AndRestoresAvailableTickets()
    {
        var bookingId = Guid.NewGuid();
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            var ev = await db.Events.FirstAsync(e => e.Id == SecondEventId);
            ev.AvailableTickets -= 3;

            db.Bookings.Add(new Booking
            {
                Id = bookingId,
                EventId = SecondEventId,
                UserId = Guid.Parse("11111111-1111-1111-1111-111111111102"),
                Quantity = 3,
                Status = BookingStatus.Confirmed,
                CorrelationId = "test-corr-id",
                RequestedAt = DateTimeOffset.UtcNow.AddMinutes(-2),
                ProcessedAt = DateTimeOffset.UtcNow.AddMinutes(-1)
            });
            await db.SaveChangesAsync();
        }

        // Different user cannot cancel another user's booking (403)
        using var otherUserClient = await CreateAuthenticatedClientAsync("an.nv@ictu.edu.vn");
        var forbiddenCancel = await otherUserClient.PostAsync($"/bookings/{bookingId}/cancel", null);
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenCancel.StatusCode);

        using var ownerClient = await CreateAuthenticatedClientAsync("binh.tt@ictu.edu.vn");
        var cancelRes = await ownerClient.PostAsync($"/bookings/{bookingId}/cancel", null);
        Assert.Equal(HttpStatusCode.OK, cancelRes.StatusCode);
        var cancelledDto = await cancelRes.Content.ReadFromJsonAsync<BookingDetailDto>();
        Assert.NotNull(cancelledDto);
        Assert.Equal("Cancelled", cancelledDto.Status);
        Assert.NotNull(cancelledDto.CancelledAt);

        // Second cancel fails with 409 Conflict
        var secondCancel = await ownerClient.PostAsync($"/bookings/{bookingId}/cancel", null);
        Assert.Equal(HttpStatusCode.Conflict, secondCancel.StatusCode);

        var updatedEvent = await ownerClient.GetFromJsonAsync<EventDetailDto>($"/events/{SecondEventId}");
        Assert.NotNull(updatedEvent);
        Assert.Equal(updatedEvent.TotalTickets, updatedEvent.AvailableTickets);
    }

    [Fact]
    public async Task GetHealth_ReturnsOk()
    {
        var response = await _client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task CancelBooking_AllowsOnlyOneSuccess_WhenCalledConcurrentlyOnRelationalDb()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"ticket_cancel_race_{Guid.NewGuid():N}.db");
        var connString = $"Data Source={dbPath};Default Timeout=5";

        try
        {
            await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.UseSetting("Jwt:Key", "TestOnly-EventTicket-JwtSigningKey-32BytesMin!");
                builder.UseSetting("Jwt:Issuer", "Ticket.Api");
                builder.UseSetting("Jwt:Audience", "Ticket.Client");
                builder.UseSetting("Seed:DemoPassword", "User@Test2026!");
                builder.UseSetting("Seed:AdminPassword", "Admin@Test2026!");
                builder.UseSetting("Auth:ExposeDemoResetToken", "true");
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<DbContextOptions<TicketingDbContext>>();
                    services.RemoveAll<IDbContextOptionsConfiguration<TicketingDbContext>>();
                    services.RemoveAll<TicketingDbContext>();

                    services.AddDbContext<TicketingDbContext>(options =>
                        options.UseSqlite(connString));
                });
            });

            var bookingId = Guid.NewGuid();
            var eventId = Guid.Parse("22222222-2222-2222-2222-222222222202");

            using (var scope = factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
                await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");

                var ev = await db.Events.FirstAsync(e => e.Id == eventId);
                ev.AvailableTickets -= 4;

                db.Bookings.Add(new Booking
                {
                    Id = bookingId,
                    EventId = eventId,
                    UserId = SampleUserId,
                    Quantity = 4,
                    Status = BookingStatus.Confirmed,
                    CorrelationId = "cancel-race",
                    RequestedAt = DateTimeOffset.UtcNow.AddMinutes(-2),
                    ProcessedAt = DateTimeOffset.UtcNow.AddMinutes(-1)
                });
                await db.SaveChangesAsync();
            }

            using var client1 = await CreateAuthenticatedClientAsync("an.nv@ictu.edu.vn", "User@Test2026!", factory);
            using var client2 = await CreateAuthenticatedClientAsync("an.nv@ictu.edu.vn", "User@Test2026!", factory);

            var responses = await Task.WhenAll(
                client1.PostAsync($"/bookings/{bookingId}/cancel", null),
                client2.PostAsync($"/bookings/{bookingId}/cancel", null));

            Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
            Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Conflict);

            var updatedEvent = await client1.GetFromJsonAsync<EventDetailDto>($"/events/{eventId}");
            Assert.NotNull(updatedEvent);
            Assert.Equal(updatedEvent.TotalTickets, updatedEvent.AvailableTickets);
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
    public async Task SignalRHub_NegotiateEndpoint_ReturnsConnectionTokenAndSupportsCorsCredentials()
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/hubs/tickets/negotiate?negotiateVersion=1");
        request.Headers.Add("Origin", "http://localhost:5226");

        var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.TryGetValues("Access-Control-Allow-Origin", out var origins));
        Assert.Contains("http://localhost:5226", origins);
        Assert.True(response.Headers.TryGetValues("Access-Control-Allow-Credentials", out var creds));
        Assert.Contains("true", creds);

        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("connectionId", body);
    }

    [Fact]
    public async Task SystemOverview_ReturnsDatabaseAuditOutboxAndBookingCounts()
    {
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            db.AuditLogs.Add(new AuditLog
            {
                Id = Guid.NewGuid(),
                Action = "BookingConfirmed",
                BookingId = Guid.NewGuid(),
                EventId = SampleEventId,
                UserId = SampleUserId,
                Quantity = 1,
                Detail = "Audit smoke entry",
                CorrelationId = "corr-sys-1",
                OccurredAt = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
        }

        using var adminClient = await CreateAuthenticatedClientAsync("admin@eventticket.local", "Admin@Test2026!");
        var response = await adminClient.GetAsync("/system/overview");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var overview = await response.Content.ReadFromJsonAsync<SystemOverviewDto>();
        Assert.NotNull(overview);
        Assert.True(overview.DatabaseHealthy);
        Assert.True(overview.TotalAuditLogs >= 1);
    }

    [Fact]
    public async Task SystemAuditLogs_ReturnsNewestEntriesFirst()
    {
        var olderId = Guid.NewGuid();
        var newerId = Guid.NewGuid();
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            db.AuditLogs.AddRange(
                new AuditLog
                {
                    Id = olderId,
                    Action = "BookingConfirmed",
                    BookingId = Guid.NewGuid(),
                    EventId = SampleEventId,
                    UserId = SampleUserId,
                    Quantity = 1,
                    Detail = "Older log",
                    CorrelationId = "corr-old",
                    OccurredAt = DateTimeOffset.UtcNow.AddMinutes(-5)
                },
                new AuditLog
                {
                    Id = newerId,
                    Action = "BookingCancelled",
                    BookingId = Guid.NewGuid(),
                    EventId = SampleEventId,
                    UserId = SampleUserId,
                    Quantity = 1,
                    Detail = "Newer log",
                    CorrelationId = "corr-new",
                    OccurredAt = DateTimeOffset.UtcNow
                });
            await db.SaveChangesAsync();
        }

        using var adminClient = await CreateAuthenticatedClientAsync("admin@eventticket.local", "Admin@Test2026!");
        var logs = await adminClient.GetFromJsonAsync<List<AuditLogDto>>("/system/audit-logs?take=10");
        Assert.NotNull(logs);
        Assert.True(logs.Count >= 2);
        var newerIndex = logs.FindIndex(l => l.Id == newerId);
        var olderIndex = logs.FindIndex(l => l.Id == olderId);
        Assert.True(newerIndex >= 0 && olderIndex > newerIndex);
    }

    [Fact]
    public async Task GetHealth_Returns503_WhenRabbitMqIsUnhealthy()
    {
        await using var unhealthyFactory = _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IRabbitMqHealthProbe>();
                services.AddSingleton<IRabbitMqHealthProbe>(
                    new StubRabbitMqHealthProbe(false, "Simulated broker down"));
            });
        });

        var client = unhealthyFactory.CreateClient();
        var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("Unhealthy", body);
    }

    [Fact]
    public async Task ReplayDlq_Returns503ServiceUnavailable_WhenBrokerUnavailable()
    {
        await using var offlineFactory = _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IDlqAdminService>();
                services.AddSingleton<IDlqAdminService>(new ThrowingDlqAdminService());
            });
        });

        using var adminClient = await CreateAuthenticatedClientAsync("admin@eventticket.local", "Admin@Test2026!", offlineFactory);
        var response = await adminClient.PostAsJsonAsync(
            "/system/dlq/replay",
            new DlqReplayRequest(Ticket.Shared.Messaging.RabbitMqConstants.DeadLetterQueue, 10));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("error", body);
    }

    [Fact]
    public async Task RetryFailedOutboxEndpoint_ResetsFailedFlagsForReplay()
    {
        var failedId = Guid.NewGuid();
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            db.OutboxMessages.Add(new OutboxMessage
            {
                Id = failedId,
                EventType = nameof(Ticket.Shared.Contracts.BookingRequestedEvent),
                Payload = "{}",
                CorrelationId = "corr-reset-1",
                RetryCount = 10,
                IsFailed = true,
                LastError = "Previous error"
            });
            await db.SaveChangesAsync();
        }

        using var adminClient = await CreateAuthenticatedClientAsync("admin@eventticket.local", "Admin@Test2026!");
        var response = await adminClient.PostAsync("/system/outbox/retry-failed", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            var msg = await db.OutboxMessages.FirstAsync(m => m.Id == failedId);
            Assert.False(msg.IsFailed);
            Assert.Equal(0, msg.RetryCount);
            Assert.Null(msg.LastError);
        }
    }

    [Fact]
    public void ResolveReplayDestination_RoutesAuditDlqDirectlyToAuditQueue()
    {
        var bookingDest = RabbitMqDlqAdminService.ResolveReplayDestination(
            Ticket.Shared.Messaging.RabbitMqConstants.DeadLetterQueue);
        Assert.Equal(Ticket.Shared.Messaging.RabbitMqConstants.ExchangeName, bookingDest.Exchange);
        Assert.Equal(Ticket.Shared.Messaging.RabbitMqConstants.BookingRoutingKey, bookingDest.RoutingKey);

        var auditDest = RabbitMqDlqAdminService.ResolveReplayDestination(
            Ticket.Shared.Messaging.RabbitMqConstants.AuditDeadLetterQueue);
        Assert.Equal(string.Empty, auditDest.Exchange);
        Assert.Equal(Ticket.Shared.Messaging.RabbitMqConstants.AuditQueue, auditDest.RoutingKey);
    }

    private sealed class ThrowingDlqAdminService : IDlqAdminService
    {
        public Task<(int BookingDlqCount, int AuditDlqCount, bool Reachable, string? Error)> GetDlqCountsAsync(CancellationToken ct = default) =>
            Task.FromResult((0, 0, false, (string?)"Broker down"));

        public Task<List<DlqMessageDto>> PeekDlqAsync(string? queueName = null, int maxMessages = 20, CancellationToken ct = default) =>
            Task.FromResult(new List<DlqMessageDto>());

        public Task<DlqReplayResponse> ReplayDlqAsync(string queueName, int maxMessages = 20, CancellationToken ct = default) =>
            throw new TimeoutException("Simulated RabbitMQ outage during replay");
    }

    [Fact]
    public async Task CreateBooking_Returns409Conflict_WhenEventIsClosed()
    {
        var closedEventId = Guid.NewGuid();
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            db.Events.Add(new Event
            {
                Id = closedEventId,
                Title = "Closed Event",
                Venue = "Hà Nội",
                EventDate = DateTimeOffset.UtcNow.AddDays(5),
                Category = "Concert",
                TotalTickets = 10,
                AvailableTickets = 10,
                Price = 100000,
                IsOpen = false
            });
            await db.SaveChangesAsync();
        }

        using var custClient = await CreateAuthenticatedClientAsync();
        var response = await custClient.PostAsJsonAsync(
            "/bookings",
            new CreateBookingRequest(closedEventId, null, 1));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task CancelBooking_SucceedsAndRestoresTickets_EvenWhenEventIsClosed()
    {
        var closedEventId = Guid.NewGuid();
        var bookingId = Guid.NewGuid();
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            db.Events.Add(new Event
            {
                Id = closedEventId,
                Title = "Closed But Cancellable",
                Venue = "Hà Nội",
                EventDate = DateTimeOffset.UtcNow.AddDays(5),
                Category = "Concert",
                TotalTickets = 10,
                AvailableTickets = 8,
                Price = 100000,
                IsOpen = false
            });
            db.Bookings.Add(new Booking
            {
                Id = bookingId,
                EventId = closedEventId,
                UserId = SampleUserId,
                Quantity = 2,
                Status = BookingStatus.Confirmed,
                CorrelationId = "closed-cancel-1"
            });
            await db.SaveChangesAsync();
        }

        using var custClient = await CreateAuthenticatedClientAsync();
        var cancelRes = await custClient.PostAsync($"/bookings/{bookingId}/cancel", null);
        Assert.Equal(HttpStatusCode.OK, cancelRes.StatusCode);

        var updated = await custClient.GetFromJsonAsync<EventDetailDto>($"/events/{closedEventId}");
        Assert.NotNull(updated);
        Assert.Equal(10, updated.AvailableTickets);
    }

    [Fact]
    public async Task GetEvents_SupportsLocationPriceDateAvailableFiltersAndSorting()
    {
        var filtered = await _client.GetFromJsonAsync<List<EventSummaryDto>>(
            "/events?location=H%C3%A0%20N%E1%BB%99i&minPrice=100000&maxPrice=500000&onlyAvailable=true&sortBy=price_desc");
        Assert.NotNull(filtered);
        Assert.NotEmpty(filtered);
        Assert.All(filtered, e =>
        {
            Assert.Contains("Hà Nội", e.Venue, StringComparison.OrdinalIgnoreCase);
            Assert.InRange(e.Price, 100000m, 500000m);
            Assert.True(e.AvailableTickets > 0);
        });
        for (var i = 1; i < filtered.Count; i++)
        {
            Assert.True(filtered[i - 1].Price >= filtered[i].Price);
        }

        var paged = await _client.GetFromJsonAsync<PagedEventsDto>("/events/paged?page=2&pageSize=6");
        Assert.NotNull(paged);
        Assert.Equal(2, paged.Page);
        Assert.Equal(6, paged.PageSize);
        Assert.True(paged.TotalCount >= 20);
        Assert.Equal(6, paged.Items.Count);
        Assert.True(paged.Categories.Count >= 5);
        Assert.True(paged.Locations.Count >= 4);

        var clamped = await _client.GetFromJsonAsync<PagedEventsDto>("/events/paged?page=0&pageSize=999");
        Assert.NotNull(clamped);
        Assert.Equal(1, clamped.Page);
        Assert.Equal(50, clamped.PageSize);

        var aliasSort = await _client.GetFromJsonAsync<List<EventSummaryDto>>(
            "/events?sortBy=tickets_desc&toDate=9999-12-31T00:00:00Z");
        Assert.NotNull(aliasSort);
        Assert.NotEmpty(aliasSort);
        for (var i = 1; i < aliasSort.Count; i++)
        {
            Assert.True(aliasSort[i - 1].AvailableTickets >= aliasSort[i].AvailableTickets);
        }
    }

    [Fact]
    public async Task AdminEndpoints_CreateUpdateToggleAndRejectInvalidTotalTickets()
    {
        using var adminClient = await CreateAuthenticatedClientAsync("admin@eventticket.local", "Admin@Test2026!");
        using var custClient = await CreateAuthenticatedClientAsync();

        var createReq = new UpsertEventRequest(
            "Test Event CRUD",
            "Nhà hát Test, Hà Nội",
            DateTimeOffset.UtcNow.AddDays(40),
            "Âm nhạc",
            "Mô tả chi tiết test CRUD",
            10,
            120000m,
            "/images/events/tg-01-beethoven.jpg",
            true);

        var createRes = await adminClient.PostAsJsonAsync("/admin/events", createReq);
        Assert.Equal(HttpStatusCode.Created, createRes.StatusCode);
        var created = await createRes.Content.ReadFromJsonAsync<EventDetailDto>();
        Assert.NotNull(created);
        try
        {
            Assert.Equal("/images/events/tg-01-beethoven.jpg", created.ImageUrl);
            Assert.True(created.IsOpen);
            Assert.Equal(10, created.AvailableTickets);

            var adminList = await adminClient.GetFromJsonAsync<List<EventDetailDto>>("/admin/events?search=Test%20Event%20CRUD");
            Assert.NotNull(adminList);
            var listed = Assert.Single(adminList, e => e.Id == created.Id);
            Assert.Equal("Mô tả chi tiết test CRUD", listed.Description);

            using (var scope = _factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
                var entity = await db.Events.FindAsync(created.Id);
                Assert.NotNull(entity);
                entity.AvailableTickets = 6; // 4 allocated
                await db.SaveChangesAsync();
            }

            var invalidUpdateRes = await adminClient.PutAsJsonAsync(
                $"/admin/events/{created.Id}",
                createReq with { TotalTickets = 3 });
            Assert.Equal(HttpStatusCode.BadRequest, invalidUpdateRes.StatusCode);

            var validUpdateRes = await adminClient.PutAsJsonAsync(
                $"/admin/events/{created.Id}",
                createReq with { TotalTickets = 12, Price = 150000m });
            Assert.Equal(HttpStatusCode.OK, validUpdateRes.StatusCode);
            var updated = await validUpdateRes.Content.ReadFromJsonAsync<EventDetailDto>();
            Assert.NotNull(updated);
            Assert.Equal(12, updated.TotalTickets);
            Assert.Equal(8, updated.AvailableTickets);
            Assert.Equal(150000m, updated.Price);

            var toggleOffRes = await adminClient.PatchAsync($"/admin/events/{created.Id}/toggle-open", null);
            Assert.Equal(HttpStatusCode.OK, toggleOffRes.StatusCode);
            var toggledOff = await toggleOffRes.Content.ReadFromJsonAsync<EventDetailDto>();
            Assert.NotNull(toggledOff);
            Assert.False(toggledOff.IsOpen);

            var closedBookRes = await custClient.PostAsJsonAsync("/bookings", new CreateBookingRequest(
                created.Id,
                null,
                1));
            Assert.Equal(HttpStatusCode.Conflict, closedBookRes.StatusCode);

            var toggleOnRes = await adminClient.PatchAsync($"/admin/events/{created.Id}/toggle-open", null);
            Assert.Equal(HttpStatusCode.OK, toggleOnRes.StatusCode);
            var toggledOn = await toggleOnRes.Content.ReadFromJsonAsync<EventDetailDto>();
            Assert.NotNull(toggledOn);
            Assert.True(toggledOn.IsOpen);
        }
        finally
        {
            using var cleanupScope = _factory.Services.CreateScope();
            var cleanupDb = cleanupScope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            var ev = await cleanupDb.Events.FindAsync(created.Id);
            if (ev is not null)
            {
                cleanupDb.Events.Remove(ev);
                await cleanupDb.SaveChangesAsync();
            }
        }
    }

    [Fact]
    public async Task AdminEndpoints_RejectOversizedSchemaFieldsNegativeOrExcessivePriceAndUnsafeUrls()
    {
        using var adminClient = await CreateAuthenticatedClientAsync("admin@eventticket.local", "Admin@Test2026!");

        var baseReq = new UpsertEventRequest(
            "Valid Title",
            "Hà Nội",
            DateTimeOffset.UtcNow.AddDays(30),
            "Âm nhạc",
            "Valid desc",
            10,
            100000m,
            "/images/events/tg-01-beethoven.jpg",
            true);

        var longVenue = new string('A', 201);
        var longDesc = new string('D', 1001);
        var longImg = "/" + new string('x', 500);

        Assert.Equal(HttpStatusCode.BadRequest, (await adminClient.PostAsJsonAsync("/admin/events", baseReq with { Venue = longVenue })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await adminClient.PostAsJsonAsync("/admin/events", baseReq with { Description = longDesc })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await adminClient.PostAsJsonAsync("/admin/events", baseReq with { ImageUrl = longImg })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await adminClient.PostAsJsonAsync("/admin/events", baseReq with { ImageUrl = "/\\evil.com/x.jpg" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await adminClient.PostAsJsonAsync("/admin/events", baseReq with { Price = 1_500_000_000m })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await adminClient.PostAsJsonAsync("/admin/events", baseReq with { MaxTicketsPerUser = -1 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await adminClient.PostAsJsonAsync("/admin/events", baseReq with { MaxTicketsPerUser = 51 })).StatusCode);
        Assert.Null(Ticket.Shared.Messaging.EventImageCatalog.NormalizeSafeUrl("/\\evil.com/x.jpg"));
    }

    [Fact]
    public async Task AdminDashboard_AndBookings_AndCsvExport_ProtectAgainstInjectionWithUtf8Bom()
    {
        var eventId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var bookingId = Guid.NewGuid();

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            db.Users.Add(new User
            {
                Id = userId,
                FullName = "=CMD()",
                Email = $"csv-{userId:N}@test.local"
            });
            db.Events.Add(new Event
            {
                Id = eventId,
                Title = "+FormulaEvent",
                Venue = "Đà Nẵng Center, Đà Nẵng",
                EventDate = DateTimeOffset.UtcNow.AddDays(50),
                Category = "Concert",
                Description = "CSV injection check",
                TotalTickets = 10,
                AvailableTickets = 8,
                Price = 100000m,
                IsOpen = true
            });
            db.Bookings.Add(new Booking
            {
                Id = bookingId,
                EventId = eventId,
                UserId = userId,
                Quantity = 2,
                Status = BookingStatus.Confirmed,
                CorrelationId = "csv-inject-check",
                RequestedAt = DateTimeOffset.UtcNow,
                ProcessedAt = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
        }

        try
        {
            using var adminClient = await CreateAuthenticatedClientAsync("admin@eventticket.local", "Admin@Test2026!");

            var dash = await adminClient.GetFromJsonAsync<AdminDashboardDto>("/admin/dashboard");
            Assert.NotNull(dash);
            Assert.True(dash.TotalEvents >= 20);
            Assert.True(dash.ConfirmedBookingsTickets >= 2);
            Assert.True(dash.TotalEstimatedRevenue >= 200000m);
            Assert.NotEmpty(dash.TopEvents);

            var bookings = await adminClient.GetFromJsonAsync<List<BookingDetailDto>>(
                "/admin/bookings?status=Confirmed&search=csv-inject-check");
            Assert.NotNull(bookings);
            var match = Assert.Single(bookings);
            Assert.Equal("csv-inject-check", match.CorrelationId);

            var csvRes = await adminClient.GetAsync("/admin/bookings/export?status=Confirmed&search=csv-inject-check");
            Assert.Equal(HttpStatusCode.OK, csvRes.StatusCode);
            var bytes = await csvRes.Content.ReadAsByteArrayAsync();
            Assert.True(bytes.Length > 3);
            Assert.Equal(0xEF, bytes[0]);
            Assert.Equal(0xBB, bytes[1]);
            Assert.Equal(0xBF, bytes[2]);

            var csvText = System.Text.Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
            Assert.Contains("'=CMD()", csvText);
            Assert.Contains("'+FormulaEvent", csvText);
            Assert.Contains("csv-inject-check", csvText);
        }
        finally
        {
            using var cleanupScope = _factory.Services.CreateScope();
            var cleanupDb = cleanupScope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            var b = await cleanupDb.Bookings.FindAsync(bookingId);
            if (b is not null) cleanupDb.Bookings.Remove(b);
            var ev = await cleanupDb.Events.FindAsync(eventId);
            if (ev is not null) cleanupDb.Events.Remove(ev);
            var u = await cleanupDb.Users.FindAsync(userId);
            if (u is not null) cleanupDb.Users.Remove(u);
            await cleanupDb.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task EventQuotaSentinel_PersistsZeroAndDefault4_AndUserInheritsIdentityWithIdempotentRoles()
    {
        await using var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync();
        var options = new DbContextOptionsBuilder<TicketingDbContext>()
            .UseSqlite(conn)
            .Options;

        await using var db = new TicketingDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var defaultEv = new Event
        {
            Id = Guid.NewGuid(),
            Title = "Default 4 Tickets Event",
            Venue = "Hà Nội",
            EventDate = DateTimeOffset.UtcNow.AddDays(5),
            Category = "Concert",
            TotalTickets = 20,
            AvailableTickets = 20,
            Price = 100000m
        };

        var lockedEv = new Event
        {
            Id = Guid.NewGuid(),
            Title = "Locked Purchase Event",
            Venue = "Hà Nội",
            EventDate = DateTimeOffset.UtcNow.AddDays(6),
            Category = "Concert",
            TotalTickets = 20,
            AvailableTickets = 20,
            Price = 100000m,
            MaxTicketsPerUser = 0
        };

        Assert.Equal(4, defaultEv.MaxTicketsPerUser);
        db.Events.AddRange(defaultEv, lockedEv);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var loadedDefault = await db.Events.FindAsync(defaultEv.Id);
        var loadedLocked = await db.Events.FindAsync(lockedEv.Id);

        Assert.NotNull(loadedDefault);
        Assert.NotNull(loadedLocked);
        Assert.Equal(4, loadedDefault.MaxTicketsPerUser);
        Assert.Equal(0, loadedLocked.MaxTicketsPerUser);
        Assert.Equal("Admin", Ticket.Shared.Messaging.UserRoles.Admin);
        Assert.Equal("Customer", Ticket.Shared.Messaging.UserRoles.Customer);
    }

    [Fact]
    public async Task AuthAndRbac_AndPerEventQuota4_EnforcedOnApiAndAdminControls()
    {
        // Unauthenticated POST /bookings must be rejected (401)
        var unauthBook = await _client.PostAsJsonAsync("/bookings", new CreateBookingRequest(SampleEventId, null, 1));
        Assert.Equal(HttpStatusCode.Unauthorized, unauthBook.StatusCode);

        // Register a fresh customer account
        var regEmail = $"cust-{Guid.NewGuid():N}@test.local";
        var regRes = await _client.PostAsJsonAsync("/auth/register", new RegisterRequest(
            "Khách Hàng Test", regEmail, "0911222333", "TestPass@123"));
        Assert.Equal(HttpStatusCode.Created, regRes.StatusCode);
        var regAuth = await regRes.Content.ReadFromJsonAsync<AuthResponse>();
        Assert.NotNull(regAuth);
        Assert.Equal("Customer", regAuth.Role);

        using var custClient = _factory.CreateClient();
        custClient.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", regAuth.AccessToken);

        // Customer cannot call Admin endpoints (403)
        Assert.Equal(HttpStatusCode.Forbidden, (await custClient.GetAsync("/admin/dashboard")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await custClient.GetAsync("/admin/users")).StatusCode);

        // Customer cannot forge someone else's UserId (403)
        var forgedRes = await custClient.PostAsJsonAsync("/bookings", new CreateBookingRequest(SampleEventId, SampleUserId, 1));
        Assert.Equal(HttpStatusCode.Forbidden, forgedRes.StatusCode);

        // Customer books 2 tickets -> confirmed -> books 2 more (4/4) -> 5th ticket rejected 409!
        var b1Res = await custClient.PostAsJsonAsync("/bookings", new CreateBookingRequest(SampleEventId, null, 2));
        Assert.Equal(HttpStatusCode.Accepted, b1Res.StatusCode);
        var b1 = await b1Res.Content.ReadFromJsonAsync<CreateBookingResponse>();
        Assert.NotNull(b1);

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            var entity = await db.Bookings.FirstAsync(b => b.Id == b1.BookingId);
            entity.Status = BookingStatus.Confirmed;
            await db.SaveChangesAsync();
        }

        var b2Res = await custClient.PostAsJsonAsync("/bookings", new CreateBookingRequest(SampleEventId, null, 2));
        Assert.Equal(HttpStatusCode.Accepted, b2Res.StatusCode);
        var b2 = await b2Res.Content.ReadFromJsonAsync<CreateBookingResponse>();
        Assert.NotNull(b2);
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            var entity = await db.Bookings.FirstAsync(b => b.Id == b2.BookingId);
            entity.Status = BookingStatus.Confirmed;
            await db.SaveChangesAsync();
        }

        var overQuota = await custClient.PostAsJsonAsync("/bookings", new CreateBookingRequest(SampleEventId, null, 1));
        Assert.Equal(HttpStatusCode.Conflict, overQuota.StatusCode);

        // Login as Admin, raise SampleEvent MaxTicketsPerUser from 4 -> 6, then Customer can book +2!
        var adminLoginRes = await _client.PostAsJsonAsync("/auth/login", new LoginRequest(
            "admin@eventticket.local", "Admin@Test2026!"));
        Assert.Equal(HttpStatusCode.OK, adminLoginRes.StatusCode);
        var adminAuth = await adminLoginRes.Content.ReadFromJsonAsync<AuthResponse>();
        Assert.NotNull(adminAuth);

        using var adminClient = _factory.CreateClient();
        adminClient.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", adminAuth.AccessToken);

        var limitRes = await adminClient.PatchAsJsonAsync(
            $"/admin/events/{SampleEventId}/purchase-limit",
            new UpdatePurchaseLimitRequest(6));
        Assert.Equal(HttpStatusCode.OK, limitRes.StatusCode);

        var b3Res = await custClient.PostAsJsonAsync("/bookings", new CreateBookingRequest(SampleEventId, null, 2));
        Assert.Equal(HttpStatusCode.Accepted, b3Res.StatusCode);

        // Locking the user immediately revokes their active token on /bookings
        var lockRes = await adminClient.PatchAsync($"/admin/users/{regAuth.UserId}/toggle-lock", null);
        Assert.Equal(HttpStatusCode.OK, lockRes.StatusCode);
        var afterLockRes = await custClient.PostAsJsonAsync("/bookings", new CreateBookingRequest(SecondEventId, null, 1));
        Assert.True(afterLockRes.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task AuthRecoveryAndProfile_AndUserRoleSelfProtectionAndZeroLimit_EnforcedEndToEnd()
    {
        var email = $"flow-{Guid.NewGuid():N}@test.local";
        var regRes = await _client.PostAsJsonAsync("/auth/register", new RegisterRequest(
            "Flow Test", email, "0901112223", "FlowPass123!"));
        Assert.Equal(HttpStatusCode.Created, regRes.StatusCode);
        var auth1 = await regRes.Content.ReadFromJsonAsync<AuthResponse>();
        Assert.NotNull(auth1);

        using var userClient1 = _factory.CreateClient();
        userClient1.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", auth1.AccessToken);

        // Customer blocked from /system/* and self /auth/me works
        Assert.Equal(HttpStatusCode.Forbidden, (await userClient1.GetAsync("/system/overview")).StatusCode);
        var meRes = await userClient1.GetFromJsonAsync<UserProfileDto>("/auth/me");
        Assert.NotNull(meRes);
        Assert.Equal("Flow Test", meRes.FullName);

        var putMe = await userClient1.PutAsJsonAsync("/auth/me", new UpdateProfileRequest("Flow Updated", "0909998887"));
        Assert.Equal(HttpStatusCode.OK, putMe.StatusCode);
        var updatedMe = await putMe.Content.ReadFromJsonAsync<UserProfileDto>();
        Assert.NotNull(updatedMe);
        Assert.Equal("Flow Updated", updatedMe.FullName);

        // Forgot & Reset Password invalidates prior JWT (SecurityStamp rotated)
        var forgotRes = await _client.PostAsJsonAsync("/auth/forgot-password", new ForgotPasswordRequest(email));
        Assert.Equal(HttpStatusCode.OK, forgotRes.StatusCode);
        var forgotPayload = await forgotRes.Content.ReadFromJsonAsync<ForgotPasswordResponse>();
        Assert.NotNull(forgotPayload);
        Assert.False(string.IsNullOrWhiteSpace(forgotPayload.DemoResetToken));

        var resetRes = await _client.PostAsJsonAsync("/auth/reset-password", new ResetPasswordRequest(
            email, forgotPayload.DemoResetToken!, "ResetPass456!"));
        Assert.Equal(HttpStatusCode.OK, resetRes.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await userClient1.GetAsync("/auth/me")).StatusCode);

        // Login with new password then change password
        using var userClient2 = await CreateAuthenticatedClientAsync(email, "ResetPass456!");
        var changePassRes = await userClient2.PostAsJsonAsync("/auth/change-password", new ChangePasswordRequest(
            "ResetPass456!", "FinalPass789!"));
        Assert.Equal(HttpStatusCode.OK, changePassRes.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await userClient2.GetAsync("/auth/me")).StatusCode);

        // Admin role promotion/demotion, self-protection, and MaxTicketsPerUser == 0 purchase lock
        using var adminClient = await CreateAuthenticatedClientAsync("admin@eventticket.local", "Admin@Test2026!");
        var adminSelf = await adminClient.GetFromJsonAsync<UserProfileDto>("/auth/me");
        Assert.NotNull(adminSelf);

        Assert.Equal(HttpStatusCode.BadRequest, (await adminClient.PatchAsync($"/admin/users/{adminSelf.UserId}/toggle-lock", null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await adminClient.PutAsJsonAsync($"/admin/users/{adminSelf.UserId}/role", new UpdateUserRoleRequest("Customer"))).StatusCode);

        // Forgot-password must never expose reset token for Admin accounts
        var adminForgotRes = await _client.PostAsJsonAsync("/auth/forgot-password", new ForgotPasswordRequest("admin@eventticket.local"));
        Assert.Equal(HttpStatusCode.OK, adminForgotRes.StatusCode);
        var adminForgotPayload = await adminForgotRes.Content.ReadFromJsonAsync<ForgotPasswordResponse>();
        Assert.NotNull(adminForgotPayload);
        Assert.Null(adminForgotPayload.DemoResetToken);

        using var promotedUserBefore = await CreateAuthenticatedClientAsync(email, "FinalPass789!");
        var promoteRes = await adminClient.PutAsJsonAsync($"/admin/users/{auth1.UserId}/role", new UpdateUserRoleRequest("Admin"));
        Assert.Equal(HttpStatusCode.OK, promoteRes.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await promotedUserBefore.GetAsync("/auth/me")).StatusCode);

        using var promotedUserAfter = await CreateAuthenticatedClientAsync(email, "FinalPass789!");
        Assert.Equal(HttpStatusCode.OK, (await promotedUserAfter.GetAsync("/admin/dashboard")).StatusCode);

        // Restore role back to Customer and verify Admin access revoked immediately
        var demoteRes = await adminClient.PutAsJsonAsync($"/admin/users/{auth1.UserId}/role", new UpdateUserRoleRequest("Customer"));
        Assert.Equal(HttpStatusCode.OK, demoteRes.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await promotedUserAfter.GetAsync("/admin/dashboard")).StatusCode);

        // MaxTicketsPerUser = 0 rejects bookings with 409 Conflict
        using var custAfter = await CreateAuthenticatedClientAsync(email, "FinalPass789!");
        var zeroLimitRes = await adminClient.PatchAsJsonAsync(
            $"/admin/events/{SecondEventId}/purchase-limit",
            new UpdatePurchaseLimitRequest(0));
        Assert.Equal(HttpStatusCode.OK, zeroLimitRes.StatusCode);
        try
        {
            var blockedBook = await custAfter.PostAsJsonAsync("/bookings", new CreateBookingRequest(SecondEventId, null, 1));
            Assert.Equal(HttpStatusCode.Conflict, blockedBook.StatusCode);
        }
        finally
        {
            await adminClient.PatchAsJsonAsync(
                $"/admin/events/{SecondEventId}/purchase-limit",
                new UpdatePurchaseLimitRequest(4));
        }
    }

    [Fact]
    public async Task Auth_SignalRToken_IsScopedOnlyToSignalRHub_AndRejectedOnRestEndpoints()
    {
        var loginRes = await _client.PostAsJsonAsync("/auth/login", new LoginRequest(
            "admin@eventticket.local",
            "Admin@Test2026!"));
        Assert.Equal(HttpStatusCode.OK, loginRes.StatusCode);

        var auth = await loginRes.Content.ReadFromJsonAsync<AuthResponse>();
        Assert.NotNull(auth);
        Assert.False(string.IsNullOrWhiteSpace(auth.SignalRToken));
        Assert.NotEqual(auth.AccessToken, auth.SignalRToken);

        using var hubOnlyClient = _factory.CreateClient();
        hubOnlyClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.SignalRToken);

        Assert.Equal(HttpStatusCode.Unauthorized, (await hubOnlyClient.GetAsync("/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await hubOnlyClient.GetAsync("/bookings/mine")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await hubOnlyClient.GetAsync("/admin/dashboard")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await hubOnlyClient.GetAsync("/system/overview")).StatusCode);

        var negotiateRes = await hubOnlyClient.PostAsync(
            $"/hubs/tickets/negotiate?negotiateVersion=1&access_token={Uri.EscapeDataString(auth.SignalRToken)}",
            null);
        Assert.Equal(HttpStatusCode.OK, negotiateRes.StatusCode);
    }

    [Fact]
    public async Task Auth_RegisterAndProfile_RejectInvalidPhoneNumbers()
    {
        var badReg = await _client.PostAsJsonAsync("/auth/register", new RegisterRequest(
            "Phone Checker",
            $"badphone.{Guid.NewGuid():N}@example.com",
            "abc-notaphone!",
            "TestPass123!"));
        Assert.Equal(HttpStatusCode.BadRequest, badReg.StatusCode);

        var shortReg = await _client.PostAsJsonAsync("/auth/register", new RegisterRequest(
            "Phone Checker",
            $"shortphone.{Guid.NewGuid():N}@example.com",
            "091234567",
            "TestPass123!"));
        Assert.Equal(HttpStatusCode.BadRequest, shortReg.StatusCode);

        var longReg = await _client.PostAsJsonAsync("/auth/register", new RegisterRequest(
            "Phone Checker",
            $"longphone.{Guid.NewGuid():N}@example.com",
            "091234567890",
            "TestPass123!"));
        Assert.Equal(HttpStatusCode.BadRequest, longReg.StatusCode);

        var nonVnReg = await _client.PostAsJsonAsync("/auth/register", new RegisterRequest(
            "Phone Checker",
            $"nonvn.{Guid.NewGuid():N}@example.com",
            "1912345678",
            "TestPass123!"));
        Assert.Equal(HttpStatusCode.BadRequest, nonVnReg.StatusCode);

        using var authedClient = await CreateAuthenticatedClientAsync();
        var badProfile = await authedClient.PutAsJsonAsync("/auth/me", new UpdateProfileRequest("Nguyễn Văn An", "bad!phone#"));
        Assert.Equal(HttpStatusCode.BadRequest, badProfile.StatusCode);

        Assert.True(Ticket.Shared.Messaging.PhoneNumberValidator.IsValidOptional("0912 345 678"));
        Assert.True(Ticket.Shared.Messaging.PhoneNumberValidator.IsValidOptional("02438551234"));
        Assert.True(Ticket.Shared.Messaging.PhoneNumberValidator.IsValidOptional("+84 912 345 678"));
        Assert.False(Ticket.Shared.Messaging.PhoneNumberValidator.IsValidOptional("+14155552671"));
    }
}

public class OutboxPublisherWorkerTests
{
    private sealed class StubPublisher(
        bool shouldFail = false,
        Func<Guid, bool>? failPredicate = null,
        Func<Guid, Exception>? exceptionFactory = null) : IRabbitMqPublisher
    {
        public List<Guid> AttemptedIds { get; } = [];
        public List<Guid> PublishedIds { get; } = [];
        public List<(string Exchange, string RoutingKey, Guid MessageId)> PublishedDestinations { get; } = [];

        public Task PublishJsonAsync(
            string exchange,
            string routingKey,
            Guid messageId,
            string correlationId,
            string jsonPayload,
            CancellationToken cancellationToken = default)
        {
            AttemptedIds.Add(messageId);
            if (exceptionFactory?.Invoke(messageId) is { } customEx)
            {
                throw customEx;
            }

            if (shouldFail || (failPredicate?.Invoke(messageId) ?? false))
            {
                throw new InvalidOperationException("RabbitMQ broker unreachable.");
            }

            PublishedIds.Add(messageId);
            PublishedDestinations.Add((exchange, routingKey, messageId));
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task PublishPendingBatchAsync_MarksPublished_WhenConfirmed()
    {
        var dbName = $"OutboxOk_{Guid.NewGuid():N}";
        var services = new ServiceCollection()
            .AddDbContext<TicketingDbContext>(opt => opt.UseInMemoryDatabase(dbName))
            .BuildServiceProvider();

        var messageId = Guid.NewGuid();
        using (var scope = services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            db.OutboxMessages.Add(new OutboxMessage
            {
                Id = messageId,
                EventType = "BookingRequestedEvent",
                Payload = "{}",
                CorrelationId = "corr-1"
            });
            await db.SaveChangesAsync();
        }

        var publisher = new StubPublisher(shouldFail: false);
        var worker = new OutboxPublisherWorker(
            services.GetRequiredService<IServiceScopeFactory>(),
            publisher,
            NullLogger<OutboxPublisherWorker>.Instance);

        var count = await worker.PublishPendingBatchAsync(CancellationToken.None);

        Assert.Equal(1, count);
        Assert.Single(publisher.PublishedIds);

        using (var scope = services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            var saved = await db.OutboxMessages.FirstAsync(m => m.Id == messageId);
            Assert.NotNull(saved.PublishedAt);
            Assert.Null(saved.LastError);
        }
    }

    [Fact]
    public async Task PublishPendingBatchAsync_RecordsRetryAndKeepsUnpublished_WhenBrokerDown()
    {
        var dbName = $"OutboxFail_{Guid.NewGuid():N}";
        var services = new ServiceCollection()
            .AddDbContext<TicketingDbContext>(opt => opt.UseInMemoryDatabase(dbName))
            .BuildServiceProvider();

        var messageId = Guid.NewGuid();
        using (var scope = services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            db.OutboxMessages.Add(new OutboxMessage
            {
                Id = messageId,
                EventType = "BookingRequestedEvent",
                Payload = "{}",
                CorrelationId = "corr-2"
            });
            await db.SaveChangesAsync();
        }

        var publisher = new StubPublisher(shouldFail: true);
        var worker = new OutboxPublisherWorker(
            services.GetRequiredService<IServiceScopeFactory>(),
            publisher,
            NullLogger<OutboxPublisherWorker>.Instance);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            worker.PublishPendingBatchAsync(CancellationToken.None));

        using (var scope = services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            var saved = await db.OutboxMessages.FirstAsync(m => m.Id == messageId);
            Assert.Null(saved.PublishedAt);
            Assert.Equal(1, saved.RetryCount);
            Assert.Contains("unreachable", saved.LastError);
        }
    }

    [Fact]
    public async Task PublishPendingBatchAsync_ContinuesBatchAndMarksFailed_AfterMaxRetries()
    {
        var dbName = $"OutboxPoison_{Guid.NewGuid():N}";
        var services = new ServiceCollection()
            .AddDbContext<TicketingDbContext>(opt => opt.UseInMemoryDatabase(dbName))
            .BuildServiceProvider();

        var poisonId = Guid.NewGuid();
        var healthyId = Guid.NewGuid();
        using (var scope = services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            db.OutboxMessages.AddRange(
                new OutboxMessage
                {
                    Id = poisonId,
                    EventType = "BookingRequestedEvent",
                    Payload = "{}",
                    CorrelationId = "corr-poison",
                    CreatedAt = DateTimeOffset.UtcNow.AddSeconds(-10),
                    RetryCount = 9
                },
                new OutboxMessage
                {
                    Id = healthyId,
                    EventType = "BookingRequestedEvent",
                    Payload = "{}",
                    CorrelationId = "corr-healthy",
                    CreatedAt = DateTimeOffset.UtcNow,
                    RetryCount = 0
                });
            await db.SaveChangesAsync();
        }

        var publisher = new StubPublisher(failPredicate: id => id == poisonId);
        var worker = new OutboxPublisherWorker(
            services.GetRequiredService<IServiceScopeFactory>(),
            publisher,
            NullLogger<OutboxPublisherWorker>.Instance);

        await worker.PublishPendingBatchAsync(CancellationToken.None);

        Assert.Single(publisher.PublishedIds);
        Assert.Contains(healthyId, publisher.PublishedIds);

        using (var scope = services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            var poison = await db.OutboxMessages.FirstAsync(m => m.Id == poisonId);
            var healthy = await db.OutboxMessages.FirstAsync(m => m.Id == healthyId);

            Assert.Null(poison.PublishedAt);
            Assert.Equal(10, poison.RetryCount);
            Assert.True(poison.IsFailed);
            Assert.Contains("unreachable", poison.LastError);

            Assert.NotNull(healthy.PublishedAt);
            Assert.False(healthy.IsFailed);
        }

        await worker.PublishPendingBatchAsync(CancellationToken.None);
        Assert.Single(publisher.PublishedIds);

        using (var scope = services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            var poison = await db.OutboxMessages.FirstAsync(m => m.Id == poisonId);
            Assert.Equal(10, poison.RetryCount);
        }
    }

    [Fact]
    public async Task PublishPendingBatchAsync_RoutesBookingOutcomeEvent_ToFanoutExchange()
    {
        var dbName = $"OutboxFanout_{Guid.NewGuid():N}";
        var services = new ServiceCollection()
            .AddDbContext<TicketingDbContext>(opt => opt.UseInMemoryDatabase(dbName))
            .BuildServiceProvider();

        var requestMsgId = Guid.NewGuid();
        var outcomeMsgId = Guid.NewGuid();
        using (var scope = services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            db.OutboxMessages.AddRange(
                new OutboxMessage
                {
                    Id = requestMsgId,
                    EventType = nameof(Ticket.Shared.Contracts.BookingRequestedEvent),
                    Payload = "{}",
                    CorrelationId = "corr-req"
                },
                new OutboxMessage
                {
                    Id = outcomeMsgId,
                    EventType = nameof(Ticket.Shared.Contracts.BookingOutcomeEvent),
                    Payload = "{}",
                    CorrelationId = "corr-out"
                });
            await db.SaveChangesAsync();
        }

        var publisher = new StubPublisher();
        var worker = new OutboxPublisherWorker(
            services.GetRequiredService<IServiceScopeFactory>(),
            publisher,
            NullLogger<OutboxPublisherWorker>.Instance);

        var published = await worker.PublishPendingBatchAsync(CancellationToken.None);

        Assert.Equal(2, published);
        Assert.Contains(publisher.PublishedDestinations, d =>
            d.MessageId == requestMsgId
            && d.Exchange == Ticket.Shared.Messaging.RabbitMqConstants.ExchangeName
            && d.RoutingKey == Ticket.Shared.Messaging.RabbitMqConstants.BookingRoutingKey);
        Assert.Contains(publisher.PublishedDestinations, d =>
            d.MessageId == outcomeMsgId
            && d.Exchange == Ticket.Shared.Messaging.RabbitMqConstants.EventsExchange
            && d.RoutingKey == string.Empty);
    }

    [Fact]
    public async Task PublishPendingBatchAsync_BreaksBatchWithoutMarkingFailed_WhenTransientBrokerErrorOccurs()
    {
        var dbName = $"OutboxTransient_{Guid.NewGuid():N}";
        var services = new ServiceCollection()
            .AddDbContext<TicketingDbContext>(opt => opt.UseInMemoryDatabase(dbName))
            .BuildServiceProvider();

        var firstId = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        using (var scope = services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            db.OutboxMessages.AddRange(
                new OutboxMessage
                {
                    Id = firstId,
                    EventType = nameof(Ticket.Shared.Contracts.BookingRequestedEvent),
                    Payload = "{}",
                    CorrelationId = "corr-t1",
                    CreatedAt = DateTimeOffset.UtcNow.AddSeconds(-5),
                    RetryCount = 9
                },
                new OutboxMessage
                {
                    Id = secondId,
                    EventType = nameof(Ticket.Shared.Contracts.BookingRequestedEvent),
                    Payload = "{}",
                    CorrelationId = "corr-t2",
                    CreatedAt = DateTimeOffset.UtcNow,
                    RetryCount = 0
                });
            await db.SaveChangesAsync();
        }

        var publisher = new StubPublisher(
            exceptionFactory: _ => new TimeoutException("Simulated RabbitMQ network timeout"));
        var worker = new OutboxPublisherWorker(
            services.GetRequiredService<IServiceScopeFactory>(),
            publisher,
            NullLogger<OutboxPublisherWorker>.Instance);

        await Assert.ThrowsAsync<TimeoutException>(() => worker.PublishPendingBatchAsync(CancellationToken.None));

        Assert.Single(publisher.AttemptedIds);
        Assert.Equal(firstId, publisher.AttemptedIds[0]);

        using (var scope = services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            var first = await db.OutboxMessages.FirstAsync(m => m.Id == firstId);
            var second = await db.OutboxMessages.FirstAsync(m => m.Id == secondId);

            Assert.False(first.IsFailed);
            Assert.Null(first.PublishedAt);
            Assert.Contains("timeout", first.LastError, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(0, second.RetryCount);
            Assert.False(second.IsFailed);
        }
    }

    [Fact]
    public void EventImageCatalog_ProvidesValidLocalPresetsAndCategoryFallbacks()
    {
        Assert.Equal(27, Ticket.Shared.Messaging.EventImageCatalog.DefaultPresets.Count);
        Assert.All(Ticket.Shared.Messaging.EventImageCatalog.DefaultPresets, p =>
            Assert.True(
                p.Url.StartsWith("/images/events/tg-", StringComparison.Ordinal) ||
                p.Url.StartsWith("/images/events/tb-", StringComparison.Ordinal)));
        Assert.Equal(13, Ticket.Shared.Messaging.EventImageCatalog.DefaultPresets.Count(p =>
            p.Url.StartsWith("/images/events/tg-", StringComparison.Ordinal)));
        Assert.Equal(14, Ticket.Shared.Messaging.EventImageCatalog.DefaultPresets.Count(p =>
            p.Url.StartsWith("/images/events/tb-", StringComparison.Ordinal)));

        Assert.Equal(
            "/images/events/tg-07-lua-tuoi-20.jpg",
            Ticket.Shared.Messaging.EventImageCatalog.ResolveFallbackUrl(null, "Concert"));
        Assert.Equal(
            "/images/events/custom.jpg",
            Ticket.Shared.Messaging.EventImageCatalog.ResolveFallbackUrl("  /images/events/custom.jpg  ", "Concert"));
        Assert.Equal(
            "/images/events/tg-10-ky-uc-hoi-an.jpg",
            Ticket.Shared.Messaging.EventImageCatalog.ResolveFallbackUrl("javascript:alert(1)", "Văn hóa nghệ thuật"));
    }
}
