using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Ticket.Shared.Contracts;
using Ticket.Shared.Data;
using Ticket.Shared.Entities;
using Ticket.Shared.Messaging;

namespace Booking.Worker.Services;

/// <summary>
/// Tự động thu hồi các đơn AwaitingPayment quá hạn giữ vé và hoàn trả vé về kho nguyên tử.
/// </summary>
public class PaymentExpiryProcessor(
    IServiceScopeFactory scopeFactory,
    ILogger<PaymentExpiryProcessor> logger,
    IOptions<PaymentOptions>? paymentOptions = null)
{
    private readonly PaymentOptions _paymentOptions = paymentOptions?.Value ?? new PaymentOptions();

    public async Task<int> ExpireOverdueBatchAsync(CancellationToken ct = default)
    {
        var now = DateTimeOffset.UtcNow;
        var holdMinutes = Math.Clamp(_paymentOptions.HoldMinutes, 1, 1440);

        List<ExpiredCandidate> candidates;
        using (var queryScope = scopeFactory.CreateScope())
        {
            var queryDb = queryScope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            if (queryDb.Database.IsSqlServer())
            {
                candidates = await queryDb.Bookings
                    .AsNoTracking()
                    .Where(b =>
                        b.Status == BookingStatus.AwaitingPayment &&
                        b.PaymentExpiresAt != null &&
                        b.PaymentExpiresAt <= now)
                    .OrderBy(b => b.PaymentExpiresAt)
                    .Select(b => new ExpiredCandidate(
                        b.Id,
                        b.EventId,
                        b.UserId,
                        b.Quantity,
                        b.CorrelationId,
                        b.PaymentCode))
                    .Take(25)
                    .ToListAsync(ct);
            }
            else
            {
                var awaitingRows = await queryDb.Bookings
                    .AsNoTracking()
                    .Where(b => b.Status == BookingStatus.AwaitingPayment && b.PaymentExpiresAt != null)
                    .Select(b => new
                    {
                        b.Id,
                        b.EventId,
                        b.UserId,
                        b.Quantity,
                        b.CorrelationId,
                        b.PaymentCode,
                        b.PaymentExpiresAt
                    })
                    .ToListAsync(ct);

                candidates = awaitingRows
                    .Where(b => b.PaymentExpiresAt <= now)
                    .OrderBy(b => b.PaymentExpiresAt)
                    .Take(25)
                    .Select(b => new ExpiredCandidate(
                        b.Id,
                        b.EventId,
                        b.UserId,
                        b.Quantity,
                        b.CorrelationId,
                        b.PaymentCode))
                    .ToList();
            }
        }

        var expiredCount = 0;
        foreach (var candidate in candidates)
        {
            if (ct.IsCancellationRequested)
            {
                break;
            }

            if (await TryExpireSingleAsync(candidate, now, holdMinutes, ct))
            {
                expiredCount++;
            }
        }

        return expiredCount;
    }

    private async Task<bool> TryExpireSingleAsync(
        ExpiredCandidate candidate,
        DateTimeOffset now,
        int holdMinutes,
        CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
        var strategy = db.Database.CreateExecutionStrategy();

        return await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();

            await using var transaction = db.Database.IsRelational()
                ? await db.Database.BeginTransactionAsync(ct)
                : null;

            if (db.Database.IsSqlServer())
            {
                // Maintain exact lock order (Events -> Bookings) to prevent deadlocks with BookingProcessor & PaymentService.
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT 1 FROM Events WITH (UPDLOCK) WHERE Id = {candidate.EventId}",
                    ct);
            }

            var expiryReason = $"Hết thời gian giữ vé {holdMinutes} phút mà chưa nhận được thanh toán.";
            int claimed;

            if (db.Database.IsRelational())
            {
                if (db.Database.IsSqlServer())
                {
                    claimed = await db.Bookings
                        .Where(b =>
                            b.Id == candidate.Id &&
                            b.Status == BookingStatus.AwaitingPayment &&
                            b.PaymentExpiresAt != null &&
                            b.PaymentExpiresAt <= now)
                        .ExecuteUpdateAsync(setters => setters
                            .SetProperty(b => b.Status, BookingStatus.Expired)
                            .SetProperty(b => b.RejectionReason, expiryReason), ct);
                }
                else
                {
                    var currentExpiry = await db.Bookings
                        .AsNoTracking()
                        .Where(b => b.Id == candidate.Id && b.Status == BookingStatus.AwaitingPayment)
                        .Select(b => b.PaymentExpiresAt)
                        .FirstOrDefaultAsync(ct);

                    claimed = currentExpiry.HasValue && currentExpiry.Value <= now
                        ? await db.Bookings
                            .Where(b => b.Id == candidate.Id && b.Status == BookingStatus.AwaitingPayment)
                            .ExecuteUpdateAsync(setters => setters
                                .SetProperty(b => b.Status, BookingStatus.Expired)
                                .SetProperty(b => b.RejectionReason, expiryReason), ct)
                        : 0;
                }

                if (claimed == 0)
                {
                    if (transaction is not null)
                    {
                        await transaction.RollbackAsync(ct);
                    }
                    return false;
                }

                await db.Events
                    .Where(e => e.Id == candidate.EventId)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(
                        e => e.AvailableTickets,
                        e => e.AvailableTickets + candidate.Quantity > e.TotalTickets
                            ? e.TotalTickets
                            : e.AvailableTickets + candidate.Quantity), ct);
            }
            else
            {
                var booking = await db.Bookings.FirstOrDefaultAsync(b => b.Id == candidate.Id, ct);
                if (booking is null ||
                    booking.Status != BookingStatus.AwaitingPayment ||
                    !booking.PaymentExpiresAt.HasValue ||
                    booking.PaymentExpiresAt.Value > now)
                {
                    return false;
                }

                booking.Status = BookingStatus.Expired;
                booking.RejectionReason = expiryReason;

                var ev = await db.Events.FirstOrDefaultAsync(e => e.Id == candidate.EventId, ct);
                if (ev is not null)
                {
                    ev.AvailableTickets = Math.Min(ev.TotalTickets, ev.AvailableTickets + candidate.Quantity);
                }
            }

            var evSnapshot = await db.Events
                .AsNoTracking()
                .Where(e => e.Id == candidate.EventId)
                .Select(e => new { e.AvailableTickets, e.TotalTickets })
                .FirstOrDefaultAsync(ct);

            var outcomeEvent = new BookingOutcomeEvent(
                MessageId: Guid.NewGuid(),
                BookingId: candidate.Id,
                EventId: candidate.EventId,
                UserId: candidate.UserId,
                Quantity: candidate.Quantity,
                Status: nameof(BookingStatus.Expired),
                RejectionReason: expiryReason,
                AvailableTickets: evSnapshot?.AvailableTickets ?? 0,
                TotalTickets: evSnapshot?.TotalTickets ?? 0,
                CorrelationId: candidate.CorrelationId,
                OccurredAt: now);

            await db.OutboxMessages.AddAsync(new OutboxMessage
            {
                Id = outcomeEvent.MessageId,
                EventType = nameof(BookingOutcomeEvent),
                Payload = JsonSerializer.Serialize(outcomeEvent),
                CorrelationId = candidate.CorrelationId,
                CreatedAt = now
            }, ct);

            await db.SaveChangesAsync(ct);
            if (transaction is not null)
            {
                await transaction.CommitAsync(ct);
            }

            logger.LogInformation(
                "Expired AwaitingPayment Booking {BookingId} (PaymentCode: {PaymentCode}); returned {Quantity} ticket(s) to Event {EventId} (CorrelationId: {CorrelationId}).",
                candidate.Id, candidate.PaymentCode ?? "-", candidate.Quantity, candidate.EventId, candidate.CorrelationId);

            return true;
        });
    }

    private sealed record ExpiredCandidate(
        Guid Id,
        Guid EventId,
        Guid UserId,
        int Quantity,
        string CorrelationId,
        string? PaymentCode);
}
