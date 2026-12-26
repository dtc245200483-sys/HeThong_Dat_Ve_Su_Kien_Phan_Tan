using Audit.Worker.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Ticket.Shared.Contracts;
using Ticket.Shared.Data;

namespace Audit.Worker.Tests;

public class AuditProcessorTests
{
    [Theory]
    [InlineData("Confirmed", "BookingConfirmed", null)]
    [InlineData("Rejected", "BookingRejected", "Hết vé")]
    [InlineData("Cancelled", "BookingCancelled", null)]
    public async Task ProcessAsync_RecordsAuditLogAndProcessedMessage_ForEachOutcomeStatus(
        string status,
        string expectedAction,
        string? rejectionReason)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        await using var services = new ServiceCollection()
            .AddDbContext<TicketingDbContext>(opt => opt.UseSqlite(connection))
            .BuildServiceProvider();

        using (var scope = services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            await db.Database.EnsureCreatedAsync();
        }

        var processor = new AuditProcessor(
            services.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<AuditProcessor>.Instance);

        var evt = new BookingOutcomeEvent(
            MessageId: Guid.NewGuid(),
            BookingId: Guid.NewGuid(),
            EventId: Guid.NewGuid(),
            UserId: Guid.NewGuid(),
            Quantity: 2,
            Status: status,
            RejectionReason: rejectionReason,
            AvailableTickets: 18,
            TotalTickets: 20,
            CorrelationId: "corr-audit-1",
            OccurredAt: DateTimeOffset.UtcNow);

        var outcome = await processor.ProcessAsync(evt);

        Assert.Equal(AuditProcessOutcome.Recorded, outcome);

        using (var scope = services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            var log = await db.AuditLogs.SingleAsync();
            Assert.Equal(expectedAction, log.Action);
            Assert.Equal(evt.BookingId, log.BookingId);
            Assert.Equal(evt.EventId, log.EventId);
            Assert.Equal(evt.UserId, log.UserId);
            Assert.Equal(2, log.Quantity);
            Assert.Equal("corr-audit-1", log.CorrelationId);
            if (!string.IsNullOrEmpty(rejectionReason))
            {
                Assert.Contains(rejectionReason, log.Detail);
            }

            var processed = await db.ProcessedMessages.SingleAsync();
            Assert.Equal(evt.MessageId, processed.MessageId);
            Assert.Equal("Audit.Worker", processed.ConsumerName);
        }
    }

    [Fact]
    public async Task ProcessAsync_SkipsDuplicateMessageId_WhenRedelivered()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        await using var services = new ServiceCollection()
            .AddDbContext<TicketingDbContext>(opt => opt.UseSqlite(connection))
            .BuildServiceProvider();

        using (var scope = services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            await db.Database.EnsureCreatedAsync();
        }

        var processor = new AuditProcessor(
            services.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<AuditProcessor>.Instance);

        var evt = new BookingOutcomeEvent(
            MessageId: Guid.NewGuid(),
            BookingId: Guid.NewGuid(),
            EventId: Guid.NewGuid(),
            UserId: Guid.NewGuid(),
            Quantity: 1,
            Status: "Confirmed",
            RejectionReason: null,
            AvailableTickets: 9,
            TotalTickets: 10,
            CorrelationId: "corr-dup-1",
            OccurredAt: DateTimeOffset.UtcNow);

        var first = await processor.ProcessAsync(evt);
        var second = await processor.ProcessAsync(evt);

        Assert.Equal(AuditProcessOutcome.Recorded, first);
        Assert.Equal(AuditProcessOutcome.DuplicateSkipped, second);

        using (var scope = services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            Assert.Equal(1, await db.AuditLogs.CountAsync());
            Assert.Equal(1, await db.ProcessedMessages.CountAsync());
        }
    }
}
