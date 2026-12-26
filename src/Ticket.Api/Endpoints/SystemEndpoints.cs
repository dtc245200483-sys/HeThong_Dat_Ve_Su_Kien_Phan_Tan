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
        var group = app.MapGroup("/system").WithTags("System");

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
            var confirmedBookings = 0;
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
                    confirmedBookings = await db.Bookings.CountAsync(b => b.Status == BookingStatus.Confirmed, ct);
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
                CheckedAt: DateTimeOffset.UtcNow));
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

            var result = await dlqAdmin.ReplayDlqAsync(request.QueueName, request.MaxMessages, ct);
            return Results.Ok(result);
        })
        .WithName("ReplayDlqMessages")
        .WithSummary("Đẩy lại message từ DLQ về Exchange chính để xử lý lại")
        .Produces<DlqReplayResponse>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest);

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
