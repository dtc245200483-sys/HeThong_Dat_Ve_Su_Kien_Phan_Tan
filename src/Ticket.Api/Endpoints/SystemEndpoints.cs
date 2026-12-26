using Microsoft.EntityFrameworkCore;
using Ticket.Api.Messaging;
using Ticket.Shared.Data;
using Ticket.Shared.DTOs;
using Ticket.Shared.Entities;

namespace Ticket.Api.Endpoints;

public static class SystemEndpoints
{
    public static IEndpointRouteBuilder MapSystemEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/system")
            .WithTags("System")
            .RequireAuthorization("AdminOnly");

        group.MapGet("/overview", async (
            TicketingDbContext db,
            IRabbitMqHealthProbe rabbitProbe,
            IDlqAdminService dlqAdmin,
            CancellationToken ct) =>
        {
            var dbHealthy = false;
            var pendingOutbox = 0;
            var failedOutbox = 0;
            var totalAudit = 0;
            var totalBookings = 0;
            var pendingBookings = 0;
            var awaitingPaymentBookings = 0;
            var confirmedBookings = 0;
            var expiredBookings = 0;
            var refundRequiredBookings = 0;
            var rejectedBookings = 0;
            var cancelledBookings = 0;

            try
            {
                dbHealthy = await db.Database.CanConnectAsync(ct);
                if (dbHealthy)
                {
                    pendingOutbox = await db.OutboxMessages.CountAsync(m => m.PublishedAt == null && !m.IsFailed, ct);
                    failedOutbox = await db.OutboxMessages.CountAsync(m => m.IsFailed, ct);
                    totalAudit = await db.AuditLogs.CountAsync(ct);
                    totalBookings = await db.Bookings.CountAsync(ct);
                    pendingBookings = await db.Bookings.CountAsync(b => b.Status == BookingStatus.Pending, ct);
                    awaitingPaymentBookings = await db.Bookings.CountAsync(b => b.Status == BookingStatus.AwaitingPayment, ct);
                    confirmedBookings = await db.Bookings.CountAsync(b => b.Status == BookingStatus.Confirmed, ct);
                    expiredBookings = await db.Bookings.CountAsync(b => b.Status == BookingStatus.Expired, ct);
                    refundRequiredBookings = await db.Bookings.CountAsync(b => b.Status == BookingStatus.RefundRequired, ct);
                    rejectedBookings = await db.Bookings.CountAsync(b => b.Status == BookingStatus.Rejected, ct);
                    cancelledBookings = await db.Bookings.CountAsync(b => b.Status == BookingStatus.Cancelled, ct);
                }
            }
            catch
            {
                dbHealthy = false;
            }

            var rabbitHealth = await rabbitProbe.CheckAsync(ct);
            var (bookingDlqCount, auditDlqCount, dlqReachable, dlqError) = await dlqAdmin.GetDlqCountsAsync(ct);

            var rabbitHealthy = rabbitHealth.IsHealthy && dlqReachable;
            var rabbitError = rabbitHealth.Error ?? dlqError;

            return Results.Ok(new SystemOverviewDto(
                DatabaseHealthy: dbHealthy,
                RabbitMqHealthy: rabbitHealthy,
                RabbitMqError: rabbitError,
                PendingOutboxCount: pendingOutbox,
                FailedOutboxCount: failedOutbox,
                TotalAuditLogs: totalAudit,
                TotalBookings: totalBookings,
                PendingBookings: pendingBookings,
                ConfirmedBookings: confirmedBookings,
                RejectedBookings: rejectedBookings,
                CancelledBookings: cancelledBookings,
                BookingDlqCount: bookingDlqCount,
                AuditDlqCount: auditDlqCount,
                CheckedAt: DateTimeOffset.UtcNow,
                AwaitingPaymentBookings: awaitingPaymentBookings,
                ExpiredBookings: expiredBookings,
                RefundRequiredBookings: refundRequiredBookings));
        })
        .WithName("GetSystemOverview")
        .WithSummary("Tổng quan trạng thái phân tán: DB, RabbitMQ, Outbox, Audit Logs và DLQ")
        .Produces<SystemOverviewDto>(StatusCodes.Status200OK);

        group.MapGet("/dlq", async (
            string? queue,
            int? take,
            IDlqAdminService dlqAdmin,
            CancellationToken ct) =>
        {
            if (!string.IsNullOrWhiteSpace(queue) && !RabbitMqDlqAdminService.IsSupportedDlq(queue))
            {
                return Results.BadRequest(new { error = $"Queue DLQ '{queue}' không hợp lệ." });
            }

            var items = await dlqAdmin.PeekDlqAsync(queue, take ?? 20, ct);
            return Results.Ok(items);
        })
        .WithName("GetDlqMessages")
        .WithSummary("Xem danh sách message đang nằm trong Dead-Letter Queue mà không làm mất message")
        .Produces<List<DlqMessageDto>>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest);

        group.MapPost("/dlq/replay", async (
            DlqReplayRequest request,
            IDlqAdminService dlqAdmin,
            CancellationToken ct) =>
        {
            if (!RabbitMqDlqAdminService.IsSupportedDlq(request.QueueName))
            {
                return Results.BadRequest(new { error = $"Queue DLQ '{request.QueueName}' không hợp lệ." });
            }

            try
            {
                var result = await dlqAdmin.ReplayDlqAsync(request.QueueName, request.MaxMessages, ct);
                return Results.Ok(result);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                return Results.Json(
                    new { error = $"Không thể kết nối RabbitMQ để replay DLQ: {ex.Message}" },
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        })
        .WithName("ReplayDlqMessages")
        .WithSummary("Đẩy lại message từ DLQ về Exchange chính để xử lý lại")
        .Produces<DlqReplayResponse>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status503ServiceUnavailable);

        group.MapPost("/outbox/retry-failed", async (
            TicketingDbContext db,
            CancellationToken ct) =>
        {
            var resetCount = 0;
            if (db.Database.IsRelational())
            {
                resetCount = await db.OutboxMessages
                    .Where(m => m.IsFailed)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(m => m.IsFailed, false)
                        .SetProperty(m => m.RetryCount, 0)
                        .SetProperty(m => m.LastError, (string?)null), ct);
            }
            else
            {
                var failedMessages = await db.OutboxMessages
                    .Where(m => m.IsFailed)
                    .ToListAsync(ct);

                foreach (var msg in failedMessages)
                {
                    msg.IsFailed = false;
                    msg.RetryCount = 0;
                    msg.LastError = null;
                }

                resetCount = failedMessages.Count;
                await db.SaveChangesAsync(ct);
            }

            return Results.Ok(new OutboxRetryResponse(
                resetCount,
                resetCount == 0
                    ? "Không có Outbox message nào bị đánh dấu thất bại."
                    : $"Đã khôi phục {resetCount} Outbox message để tiếp tục gửi."));
        })
        .WithName("RetryFailedOutbox")
        .WithSummary("Khôi phục các Outbox message bị đánh dấu lỗi để đẩy lại sang RabbitMQ")
        .Produces<OutboxRetryResponse>(StatusCodes.Status200OK);

        group.MapGet("/audit-logs", async (
            string? action,
            int? take,
            TicketingDbContext db,
            CancellationToken ct) =>
        {
            var limit = Math.Clamp(take ?? 50, 1, 200);
            var query = db.AuditLogs.AsNoTracking();

            if (!string.IsNullOrWhiteSpace(action))
            {
                var trimmed = action.Trim();
                query = query.Where(a => a.Action == trimmed);
            }

            var logs = await query
                .OrderByDescending(a => a.OccurredAt)
                .Take(limit)
                .Select(a => new AuditLogDto(
                    a.Id,
                    a.Action,
                    a.BookingId,
                    a.EventId,
                    a.UserId,
                    a.Quantity,
                    a.Detail,
                    a.CorrelationId,
                    a.OccurredAt))
                .ToListAsync(ct);

            return Results.Ok(logs);
        })
        .WithName("GetSystemAuditLogs")
        .WithSummary("Tra cứu nhật ký sự kiện do Audit.Worker ghi qua Pub/Sub")
        .Produces<List<AuditLogDto>>(StatusCodes.Status200OK);

        return app;
    }
}
