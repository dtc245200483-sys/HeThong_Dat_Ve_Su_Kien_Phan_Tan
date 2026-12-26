using Ticket.Api.Auth;
using Ticket.Api.Mapping;
using Ticket.Shared.Data;
using Ticket.Shared.DTOs;
using Ticket.Shared.Entities;
using Microsoft.EntityFrameworkCore;

namespace Ticket.Api.Endpoints;

public static class UserEndpoints
{
    public static IEndpointRouteBuilder MapUserEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/users").WithTags("Users").RequireAuthorization();

        group.MapGet("/", async (TicketingDbContext db, CancellationToken ct) =>
        {
            var users = await db.Users
                .AsNoTracking()
                .OrderBy(u => u.FullName)
                .ToListAsync(ct);

            return Results.Ok(users.Select(u => u.ToSummaryDto()).ToList());
        })
        .RequireAuthorization("AdminOnly")
        .WithName("GetUsers")
        .WithSummary("Lấy danh sách người dùng (Admin)")
        .Produces<List<UserSummaryDto>>(StatusCodes.Status200OK);

        group.MapGet("/{userId:guid}/bookings", async (
            Guid userId,
            string? status,
            HttpContext httpContext,
            TicketingDbContext db,
            CancellationToken ct) =>
        {
            var currentUserId = httpContext.User.GetUserId();
            if (!currentUserId.HasValue)
            {
                return Results.Unauthorized();
            }

            if (userId != currentUserId.Value && !httpContext.User.IsAdmin())
            {
                return Results.Json(
                    new { error = "Bạn chỉ có quyền xem danh sách vé đặt của chính mình." },
                    statusCode: StatusCodes.Status403Forbidden);
            }

            var userExists = await db.Users.AsNoTracking().AnyAsync(u => u.Id == userId, ct);
            if (!userExists)
            {
                return Results.NotFound(new { error = $"Không tìm thấy người dùng với ID '{userId}'." });
            }

            var query = db.Bookings
                .AsNoTracking()
                .Include(b => b.Event)
                .Include(b => b.User)
                .Include(b => b.TicketPasses)
                .Where(b => b.UserId == userId);

            if (!string.IsNullOrWhiteSpace(status))
            {
                if (!Enum.TryParse<BookingStatus>(status.Trim(), ignoreCase: true, out var parsedStatus))
                {
                    return Results.BadRequest(new
                    {
                        error = $"Trạng thái '{status}' không hợp lệ. Các giá trị hợp lệ: Pending, AwaitingPayment, Confirmed, Expired, RefundRequired, Rejected, Cancelled."
                    });
                }

                query = query.Where(b => b.Status == parsedStatus);
            }

            var bookings = await query
                .OrderByDescending(b => b.RequestedAt)
                .ToListAsync(ct);

            return Results.Ok(bookings.Select(b => b.ToDetailDto(includeQrDetails: false)).ToList());
        })
        .WithName("GetUserBookings")
        .WithSummary("Tra cứu danh sách vé đặt của một người dùng")
        .Produces<List<BookingDetailDto>>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status404NotFound);

        return app;
    }
}
