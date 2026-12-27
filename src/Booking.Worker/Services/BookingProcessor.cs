using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Ticket.Shared.Contracts;
using Ticket.Shared.Data;
using Ticket.Shared.Entities;
using Ticket.Shared.Messaging;
using BookingEntity = Ticket.Shared.Entities.Booking;

namespace Booking.Worker.Services;

public enum BookingProcessOutcome
{
    Confirmed,
    Rejected,
    DuplicateSkipped,
    AlreadyProcessed,
    BookingNotFound
}

public class BookingProcessor(
    IServiceScopeFactory scopeFactory,
    ILogger<BookingProcessor> logger)
{
    private const string ConsumerName = "Booking.Worker";
    private static readonly CultureInfo ViCulture = CultureInfo.GetCultureInfo("vi-VN");

    public async Task<BookingProcessOutcome> ProcessAsync(
        BookingRequestedEvent message,
        CancellationToken cancellationToken = default)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();

        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();

            await using var transaction = db.Database.IsRelational()
                ? await db.Database.BeginTransactionAsync(cancellationToken)
                : null;

            try
            {
                var alreadyProcessed = await db.ProcessedMessages
                    .AsNoTracking()
                    .AnyAsync(p => p.MessageId == message.MessageId, cancellationToken);

                if (alreadyProcessed)
                {
                    if (transaction is not null)
                    {
                        await transaction.RollbackAsync(cancellationToken);
                    }

                    logger.LogInformation(
                        "Skipping duplicate MessageId {MessageId} for Booking {BookingId} (CorrelationId: {CorrelationId}).",
                        message.MessageId, message.BookingId, message.CorrelationId);

                    return BookingProcessOutcome.DuplicateSkipped;
                }

                // Read untracked metadata before acquiring locks so Events -> Users -> Bookings lock order is strictly preserved.
                var bookingMeta = await db.Bookings
                    .AsNoTracking()
                    .Where(b => b.Id == message.BookingId)
                    .Select(b => new { b.Id, b.EventId, b.UserId, b.Status })
                    .FirstOrDefaultAsync(cancellationToken);

                if (bookingMeta is null)
                {
                    if (transaction is not null)
                    {
                        await transaction.RollbackAsync(cancellationToken);
                    }

                    logger.LogWarning(
                        "Booking {BookingId} not found for MessageId {MessageId} (CorrelationId: {CorrelationId}).",
                        message.BookingId, message.MessageId, message.CorrelationId);

                    return BookingProcessOutcome.BookingNotFound;
                }

                var now = DateTimeOffset.UtcNow;

                if (bookingMeta.Status != BookingStatus.Pending)
                {
                    await db.ProcessedMessages.AddAsync(new ProcessedMessage
                    {
                        MessageId = message.MessageId,
                        ConsumerName = ConsumerName,
                        ProcessedAt = now
                    }, cancellationToken);

                    await db.SaveChangesAsync(cancellationToken);
                    if (transaction is not null)
                    {
                        await transaction.CommitAsync(cancellationToken);
                    }

                    logger.LogInformation(
                        "Booking {BookingId} is already in status {Status}; marked MessageId {MessageId} processed (CorrelationId: {CorrelationId}).",
                        bookingMeta.Id, bookingMeta.Status, message.MessageId, message.CorrelationId);

                    return BookingProcessOutcome.AlreadyProcessed;
                }

                BookingProcessOutcome outcome;
                BookingEntity? booking;
                decimal? updatedWalletBalance = null;

                if (message.Quantity <= 0)
                {
                    booking = await LoadLockedBookingAsync(db, message.BookingId, cancellationToken);
                    if (booking is null)
                    {
                        if (transaction is not null)
                        {
                            await transaction.RollbackAsync(cancellationToken);
                        }
                        return BookingProcessOutcome.BookingNotFound;
                    }

                    if (booking.Status != BookingStatus.Pending)
                    {
                        return await CompleteAlreadyProcessedAsync(db, transaction, message, booking.Status, now, cancellationToken);
                    }

                    booking.Status = BookingStatus.Rejected;
                    booking.RejectionReason = "Số lượng vé yêu cầu không hợp lệ.";
                    booking.ProcessedAt = now;
                    outcome = BookingProcessOutcome.Rejected;
                }
                else
                {
                    // Lock Order Step 1: Events (atomic stock deduction & X lock on Events row)
                    var affectedRows = await db.Events
                        .Where(e =>
                            e.Id == message.EventId &&
                            e.IsOpen &&
                            e.MaxTicketsPerUser > 0 &&
                            e.AvailableTickets >= message.Quantity)
                        .ExecuteUpdateAsync(setters => setters.SetProperty(
                            e => e.AvailableTickets,
                            e => e.AvailableTickets - message.Quantity), cancellationToken);

                    if (affectedRows > 0)
                    {
                        var evMeta = await db.Events
                            .AsNoTracking()
                            .Where(e => e.Id == message.EventId)
                            .Select(e => new { e.MaxTicketsPerUser, e.Price, e.Title })
                            .FirstAsync(cancellationToken);

                        var totalAmount = Math.Max(0m, evMeta.Price * message.Quantity);

                        // Safe under Events X lock: quota count on Pending + Confirmed for this event
                        var activeQty = await db.Bookings
                            .AsNoTracking()
                            .Where(b =>
                                b.EventId == message.EventId &&
                                b.UserId == bookingMeta.UserId &&
                                BookingStatusRules.QuotaBlocking.Contains(b.Status) &&
                                b.Id != bookingMeta.Id)
                            .SumAsync(b => (int?)b.Quantity, cancellationToken) ?? 0;

                        if (evMeta.MaxTicketsPerUser <= 0 || activeQty + message.Quantity > evMeta.MaxTicketsPerUser)
                        {
                            await RestoreEventStockAsync(db, message.EventId, message.Quantity, cancellationToken);

                            // Lock Order Step 3: Bookings
                            booking = await LoadLockedBookingAsync(db, message.BookingId, cancellationToken);
                            if (booking is null)
                            {
                                if (transaction is not null)
                                {
                                    await transaction.RollbackAsync(cancellationToken);
                                }
                                return BookingProcessOutcome.BookingNotFound;
                            }

                            if (booking.Status != BookingStatus.Pending)
                            {
                                return await CompleteAlreadyProcessedAsync(db, transaction, message, booking.Status, now, cancellationToken);
                            }

                            booking.TotalAmount = totalAmount;
                            booking.Status = BookingStatus.Rejected;
                            booking.RejectionReason = evMeta.MaxTicketsPerUser <= 0
                                ? "Sự kiện hiện tạm khóa quyền đặt mới cho tài khoản khách."
                                : $"Vượt giới hạn tối đa {evMeta.MaxTicketsPerUser} vé mỗi tài khoản cho sự kiện này (đã đặt/giữ {activeQty} vé).";
                            booking.ProcessedAt = now;
                            outcome = BookingProcessOutcome.Rejected;
                        }
                        else if (totalAmount > 0m)
                        {
                            // Lock Order Step 2: Users (UPDLOCK before locking Bookings)
                            var balanceBefore = await LockAndGetUserBalanceAsync(db, bookingMeta.UserId, cancellationToken);

                            // Lock Order Step 3: Bookings (verify booking wasn't cancelled while waiting for Events/Users locks)
                            booking = await LoadLockedBookingAsync(db, message.BookingId, cancellationToken);
                            if (booking is null)
                            {
                                await RestoreEventStockAsync(db, message.EventId, message.Quantity, cancellationToken);
                                if (transaction is not null)
                                {
                                    await transaction.RollbackAsync(cancellationToken);
                                }
                                return BookingProcessOutcome.BookingNotFound;
                            }

                            if (booking.Status != BookingStatus.Pending)
                            {
                                await RestoreEventStockAsync(db, message.EventId, message.Quantity, cancellationToken);
                                return await CompleteAlreadyProcessedAsync(db, transaction, message, booking.Status, now, cancellationToken);
                            }

                            if (!balanceBefore.HasValue || balanceBefore.Value < totalAmount)
                            {
                                await RestoreEventStockAsync(db, message.EventId, message.Quantity, cancellationToken);

                                var currentBalance = balanceBefore ?? 0m;
                                booking.TotalAmount = totalAmount;
                                booking.Status = BookingStatus.Rejected;
                                booking.RejectionReason = !balanceBefore.HasValue
                                    ? "Không tìm thấy thông tin số dư tài khoản."
                                    : $"Số dư ví không đủ để thanh toán {FormatVnd(totalAmount)} (hiện có {FormatVnd(currentBalance)}). Vui lòng nạp thêm tiền.";
                                booking.ProcessedAt = now;
                                outcome = BookingProcessOutcome.Rejected;
                            }
                            else
                            {
                                var debitedRows = await db.Users
                                    .Where(u => u.Id == booking.UserId && u.WalletBalance >= totalAmount)
                                    .ExecuteUpdateAsync(setters => setters.SetProperty(
                                        u => u.WalletBalance,
                                        u => u.WalletBalance - totalAmount), cancellationToken);

                                if (debitedRows == 0)
                                {
                                    await RestoreEventStockAsync(db, message.EventId, message.Quantity, cancellationToken);

                                    booking.TotalAmount = totalAmount;
                                    booking.Status = BookingStatus.Rejected;
                                    booking.RejectionReason = $"Số dư ví không đủ để thanh toán {FormatVnd(totalAmount)}. Vui lòng nạp thêm tiền.";
                                    booking.ProcessedAt = now;
                                    outcome = BookingProcessOutcome.Rejected;
                                }
                                else
                                {
                                    var balanceAfter = balanceBefore.Value - totalAmount;
                                    updatedWalletBalance = balanceAfter;

                                    await db.WalletTransactions.AddAsync(new WalletTransaction
                                    {
                                        Id = Guid.NewGuid(),
                                        UserId = booking.UserId,
                                        BookingId = booking.Id,
                                        TopUpCode = null,
                                        Type = WalletTransactionType.Purchase,
                                        Amount = totalAmount,
                                        BalanceBefore = balanceBefore.Value,
                                        BalanceAfter = balanceAfter,
                                        Description = BuildPurchaseDescription(booking.Quantity, evMeta.Title),
                                        CreatedAt = now
                                    }, cancellationToken);

                                    booking.TotalAmount = totalAmount;
                                    booking.Status = BookingStatus.Confirmed;
                                    booking.PaidAt = now;
                                    booking.RejectionReason = null;
                                    booking.ProcessedAt = now;

                                    // Lock Order Step 4: TicketPasses
                                    var passes = TicketPassFactory.CreateForBooking(
                                        booking.Id, booking.EventId, booking.UserId, booking.Quantity, now);
                                    await db.TicketPasses.AddRangeAsync(passes, cancellationToken);

                                    outcome = BookingProcessOutcome.Confirmed;
                                }
                            }
                        }
                        else
                        {
                            // Free event (Price <= 0): never debits wallet or creates WalletTransaction
                            booking = await LoadLockedBookingAsync(db, message.BookingId, cancellationToken);
                            if (booking is null)
                            {
                                await RestoreEventStockAsync(db, message.EventId, message.Quantity, cancellationToken);
                                if (transaction is not null)
                                {
                                    await transaction.RollbackAsync(cancellationToken);
                                }
                                return BookingProcessOutcome.BookingNotFound;
                            }

                            if (booking.Status != BookingStatus.Pending)
                            {
                                await RestoreEventStockAsync(db, message.EventId, message.Quantity, cancellationToken);
                                return await CompleteAlreadyProcessedAsync(db, transaction, message, booking.Status, now, cancellationToken);
                            }

                            booking.TotalAmount = 0m;
                            booking.Status = BookingStatus.Confirmed;
                            booking.PaidAt = now;
                            booking.RejectionReason = null;
                            booking.ProcessedAt = now;

                            var passes = TicketPassFactory.CreateForBooking(
                                booking.Id, booking.EventId, booking.UserId, booking.Quantity, now);
                            await db.TicketPasses.AddRangeAsync(passes, cancellationToken);

                            outcome = BookingProcessOutcome.Confirmed;
                        }
                    }
                    else
                    {
                        var evState = await db.Events
                            .AsNoTracking()
                            .Where(e => e.Id == message.EventId)
                            .Select(e => new { e.IsOpen, e.MaxTicketsPerUser })
                            .FirstOrDefaultAsync(cancellationToken);

                        booking = await LoadLockedBookingAsync(db, message.BookingId, cancellationToken);
                        if (booking is null)
                        {
                            if (transaction is not null)
                            {
                                await transaction.RollbackAsync(cancellationToken);
                            }
                            return BookingProcessOutcome.BookingNotFound;
                        }

                        if (booking.Status != BookingStatus.Pending)
                        {
                            return await CompleteAlreadyProcessedAsync(db, transaction, message, booking.Status, now, cancellationToken);
                        }

                        booking.Status = BookingStatus.Rejected;
                        booking.RejectionReason = evState is { IsOpen: false }
                            ? "Sự kiện đã tạm đóng bán vé."
                            : evState is { MaxTicketsPerUser: <= 0 }
                                ? "Sự kiện hiện tạm khóa quyền đặt mới cho tài khoản khách."
                                : $"Không đủ vé khả dụng cho sự kiện (yêu cầu {message.Quantity} vé).";
                        booking.ProcessedAt = now;
                        outcome = BookingProcessOutcome.Rejected;
                    }
                }

                await db.ProcessedMessages.AddAsync(new ProcessedMessage
                {
                    MessageId = message.MessageId,
                    ConsumerName = ConsumerName,
                    ProcessedAt = now
                }, cancellationToken);

                var eventSnapshot = await db.Events
                    .AsNoTracking()
                    .Where(e => e.Id == message.EventId)
                    .Select(e => new { e.AvailableTickets, e.TotalTickets })
                    .FirstOrDefaultAsync(cancellationToken);

                var outcomeEvent = new BookingOutcomeEvent(
                    MessageId: Guid.NewGuid(),
                    BookingId: booking.Id,
                    EventId: booking.EventId,
                    UserId: booking.UserId,
                    Quantity: booking.Quantity,
                    Status: booking.Status.ToString(),
                    RejectionReason: booking.RejectionReason,
                    AvailableTickets: eventSnapshot?.AvailableTickets ?? 0,
                    TotalTickets: eventSnapshot?.TotalTickets ?? 0,
                    CorrelationId: message.CorrelationId,
                    OccurredAt: now,
                    WalletBalance: updatedWalletBalance);

                await db.OutboxMessages.AddAsync(new OutboxMessage
                {
                    Id = outcomeEvent.MessageId,
                    EventType = nameof(BookingOutcomeEvent),
                    Payload = JsonSerializer.Serialize(outcomeEvent),
                    CorrelationId = message.CorrelationId,
                    CreatedAt = now
                }, cancellationToken);

                await db.SaveChangesAsync(cancellationToken);
                if (transaction is not null)
                {
                    await transaction.CommitAsync(cancellationToken);
                }

                logger.LogInformation(
                    "Processed Booking {BookingId} ({Quantity} ticket(s)) -> {Outcome} (CorrelationId: {CorrelationId}).",
                    booking.Id, message.Quantity, outcome, message.CorrelationId);

                return outcome;
            }
            catch (DbUpdateException ex) when (IsPrimaryKeyViolation(ex))
            {
                if (transaction is not null)
                {
                    await transaction.RollbackAsync(cancellationToken);
                }

                logger.LogInformation(
                    "Concurrent duplicate MessageId {MessageId} rolled back safely (CorrelationId: {CorrelationId}).",
                    message.MessageId, message.CorrelationId);

                return BookingProcessOutcome.DuplicateSkipped;
            }
        });
    }

    private async Task<BookingProcessOutcome> CompleteAlreadyProcessedAsync(
        TicketingDbContext db,
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? transaction,
        BookingRequestedEvent message,
        BookingStatus currentStatus,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await db.ProcessedMessages.AddAsync(new ProcessedMessage
        {
            MessageId = message.MessageId,
            ConsumerName = ConsumerName,
            ProcessedAt = now
        }, cancellationToken);

        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        logger.LogInformation(
            "Booking {BookingId} is already in status {Status}; marked MessageId {MessageId} processed (CorrelationId: {CorrelationId}).",
            message.BookingId, currentStatus, message.MessageId, message.CorrelationId);

        return BookingProcessOutcome.AlreadyProcessed;
    }

    private static async Task<BookingEntity?> LoadLockedBookingAsync(
        TicketingDbContext db,
        Guid bookingId,
        CancellationToken cancellationToken)
    {
        if (db.Database.IsSqlServer())
        {
            return await db.Bookings
                .FromSql($"SELECT * FROM [Bookings] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {bookingId}")
                .FirstOrDefaultAsync(cancellationToken);
        }

        return await db.Bookings
            .FirstOrDefaultAsync(b => b.Id == bookingId, cancellationToken);
    }

    private static async Task<decimal?> LockAndGetUserBalanceAsync(
        TicketingDbContext db,
        Guid userId,
        CancellationToken cancellationToken)
    {
        if (db.Database.IsSqlServer())
        {
            return await db.Database
                .SqlQuery<decimal?>($"SELECT CAST([WalletBalance] AS decimal(18,2)) AS [Value] FROM [Users] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {userId}")
                .FirstOrDefaultAsync(cancellationToken);
        }

        return await db.Users
            .AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => (decimal?)u.WalletBalance)
            .FirstOrDefaultAsync(cancellationToken);
    }

    private static async Task RestoreEventStockAsync(
        TicketingDbContext db,
        Guid eventId,
        int quantity,
        CancellationToken cancellationToken)
    {
        await db.Events
            .Where(e => e.Id == eventId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(
                e => e.AvailableTickets,
                e => e.AvailableTickets + quantity > e.TotalTickets
                    ? e.TotalTickets
                    : e.AvailableTickets + quantity), cancellationToken);
    }

    private static string BuildPurchaseDescription(int quantity, string eventTitle)
    {
        var desc = $"Thanh toán {quantity} vé sự kiện \"{eventTitle}\"";
        return desc.Length <= 300 ? desc : desc[..300];
    }

    private static string FormatVnd(decimal amount) => string.Format(ViCulture, "{0:N0} đ", amount);

    private static bool IsPrimaryKeyViolation(DbUpdateException ex)
    {
        var message = ex.InnerException?.Message ?? ex.Message;
        return message.Contains("PRIMARY KEY", StringComparison.OrdinalIgnoreCase)
            || message.Contains("UNIQUE constraint failed", StringComparison.OrdinalIgnoreCase)
            || message.Contains("Cannot insert duplicate key", StringComparison.OrdinalIgnoreCase);
    }
}
