using System.Security.Claims;
using Ticket.Api.Auth;
using Ticket.Api.Mapping;
using Ticket.Shared.Data;
using Ticket.Shared.DTOs;
using Ticket.Shared.Entities;
using Microsoft.EntityFrameworkCore;

namespace Ticket.Api.Endpoints;

public static class EventEndpoints
{
    public static IEndpointRouteBuilder MapEventEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/events").WithTags("Events");

        group.MapGet("/", async (
            TicketingDbContext db,
            string? search,
            string? category,
            string? location,
            decimal? minPrice,
            decimal? maxPrice,
            DateTimeOffset? fromDate,
            DateTimeOffset? toDate,
            bool? onlyAvailable,
            bool? onlyOpen,
            string? sortBy,
            CancellationToken ct) =>
        {
            var query = ApplyFiltersAndSort(
                db.Events.AsNoTracking(),
                search,
                category,
                location,
                minPrice,
                maxPrice,
                fromDate,
                toDate,
                onlyAvailable,
                onlyOpen,
                sortBy);

            var events = await query.ToListAsync(ct);
            return Results.Ok(events.Select(e => e.ToSummaryDto()).ToList());
        })
        .WithName("GetEvents")
        .WithSummary("Tra cứu danh sách sự kiện và số vé còn lại (hỗ trợ lọc nâng cao và sắp xếp)")
        .Produces<List<EventSummaryDto>>(StatusCodes.Status200OK);

        group.MapGet("/paged", async (
            TicketingDbContext db,
            string? search,
            string? category,
            string? location,
            decimal? minPrice,
            decimal? maxPrice,
            DateTimeOffset? fromDate,
            DateTimeOffset? toDate,
            bool? onlyAvailable,
            bool? onlyOpen,
            string? sortBy,
            int? page,
            int? pageSize,
            CancellationToken ct) =>
        {
            var safePageSize = Math.Clamp(pageSize ?? 6, 1, 50);
            var requestedPage = Math.Max(1, page ?? 1);

            var filteredQuery = ApplyFiltersAndSort(
                db.Events.AsNoTracking(),
                search,
                category,
                location,
                minPrice,
                maxPrice,
                fromDate,
                toDate,
                onlyAvailable,
                onlyOpen,
                sortBy);

            var totalCount = await filteredQuery.CountAsync(ct);
            var totalPages = totalCount == 0 ? 1 : (int)Math.Ceiling(totalCount / (double)safePageSize);
            var safePage = Math.Min(requestedPage, totalPages);

            var items = await filteredQuery
                .Skip((safePage - 1) * safePageSize)
                .Take(safePageSize)
                .ToListAsync(ct);

            var facetRows = await db.Events
                .AsNoTracking()
                .Select(e => new { e.Category, e.Venue })
                .ToListAsync(ct);

            var categories = facetRows
                .Select(x => x.Category)
                .Where(c => !string.IsNullOrWhiteSpace(c))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var locations = ExtractLocations(facetRows.Select(x => x.Venue));

            return Results.Ok(new PagedEventsDto(
                items.Select(e => e.ToSummaryDto()).ToList(),
                safePage,
                safePageSize,
                totalCount,
                totalPages,
                categories,
                locations));
        })
        .WithName("GetPagedEvents")
        .WithSummary("Tra cứu danh sách sự kiện có phân trang, bộ lọc đa tiêu chí và metadata bộ lọc")
        .Produces<PagedEventsDto>(StatusCodes.Status200OK);

        group.MapGet("/my-quotas", async (
            HttpContext httpContext,
            TicketingDbContext db,
            CancellationToken ct) =>
        {
            var currentUserId = httpContext.User.GetUserId();
            if (!currentUserId.HasValue)
            {
                return Results.Unauthorized();
            }

            var usedMap = await db.Bookings
                .AsNoTracking()
                .Where(b => b.UserId == currentUserId.Value &&
                            (b.Status == BookingStatus.Pending || b.Status == BookingStatus.Confirmed))
                .GroupBy(b => b.EventId)
                .Select(g => new { EventId = g.Key, Used = g.Sum(x => x.Quantity) })
                .ToDictionaryAsync(x => x.EventId, x => x.Used, ct);

            return Results.Ok(usedMap);
        })
        .RequireAuthorization()
        .WithName("GetMyEventQuotas")
        .WithSummary("Lấy số vé đang giữ/đã mua theo từng sự kiện của tài khoản đang đăng nhập")
        .Produces<Dictionary<Guid, int>>(StatusCodes.Status200OK);

        group.MapGet("/{id:guid}/my-quota", async (
            Guid id,
            HttpContext httpContext,
            TicketingDbContext db,
            CancellationToken ct) =>
        {
            var currentUserId = httpContext.User.GetUserId();
            if (!currentUserId.HasValue)
            {
                return Results.Unauthorized();
            }

            var ev = await db.Events
                .AsNoTracking()
                .Where(e => e.Id == id)
                .Select(e => new { e.Id, e.IsOpen, e.MaxTicketsPerUser, e.AvailableTickets })
                .FirstOrDefaultAsync(ct);

            if (ev is null)
            {
                return Results.NotFound(new { error = $"Không tìm thấy sự kiện với ID '{id}'." });
            }

            var usedTickets = await db.Bookings
                .AsNoTracking()
                .Where(b => b.UserId == currentUserId.Value &&
                            b.EventId == id &&
                            (b.Status == BookingStatus.Pending || b.Status == BookingStatus.Confirmed))
                .SumAsync(b => (int?)b.Quantity, ct) ?? 0;

            var remainingAllowance = Math.Max(0, ev.MaxTicketsPerUser - usedTickets);
            var canPurchase = ev.IsOpen && ev.AvailableTickets > 0 && ev.MaxTicketsPerUser > 0 && remainingAllowance > 0;

            return Results.Ok(new EventUserQuotaDto(
                ev.Id,
                usedTickets,
                ev.MaxTicketsPerUser,
                remainingAllowance,
                ev.IsOpen,
                canPurchase));
        })
        .RequireAuthorization()
        .WithName("GetMyEventQuota")
        .WithSummary("Kiểm tra số vé đã đặt và hạn mức còn lại của tài khoản cho một sự kiện")
        .Produces<EventUserQuotaDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status404NotFound);

        group.MapGet("/{id:guid}", async (
            Guid id,
            TicketingDbContext db,
            CancellationToken ct) =>
        {
            var ev = await db.Events
                .AsNoTracking()
                .FirstOrDefaultAsync(e => e.Id == id, ct);

            return ev is null
                ? Results.NotFound(new { error = $"Không tìm thấy sự kiện với ID '{id}'." })
                : Results.Ok(ev.ToDetailDto());
        })
        .WithName("GetEventById")
        .WithSummary("Tra cứu chi tiết sự kiện và số vé còn lại theo ID")
        .Produces<EventDetailDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status404NotFound);

        return app;
    }

    private static IQueryable<Ticket.Shared.Entities.Event> ApplyFiltersAndSort(
        IQueryable<Ticket.Shared.Entities.Event> query,
        string? search,
        string? category,
        string? location,
        decimal? minPrice,
        decimal? maxPrice,
        DateTimeOffset? fromDate,
        DateTimeOffset? toDate,
        bool? onlyAvailable,
        bool? onlyOpen,
        string? sortBy)
    {
        if (!string.IsNullOrWhiteSpace(search))
        {
            var keyword = search.Trim().ToLower();
            query = query.Where(e =>
                e.Title.ToLower().Contains(keyword) ||
                e.Venue.ToLower().Contains(keyword) ||
                e.Category.ToLower().Contains(keyword));
        }

        if (!string.IsNullOrWhiteSpace(category))
        {
            var cat = category.Trim().ToLower();
            query = query.Where(e => e.Category.ToLower() == cat);
        }

        if (!string.IsNullOrWhiteSpace(location))
        {
            var loc = location.Trim().ToLower();
            query = query.Where(e => e.Venue.ToLower().Contains(loc));
        }

        if (minPrice.HasValue)
        {
            query = query.Where(e => e.Price >= minPrice.Value);
        }

        if (maxPrice.HasValue)
        {
            query = query.Where(e => e.Price <= maxPrice.Value);
        }

        if (fromDate.HasValue)
        {
            query = query.Where(e => e.EventDate >= fromDate.Value);
        }

        if (toDate.HasValue)
        {
            var effectiveTo = toDate.Value.TimeOfDay == TimeSpan.Zero && toDate.Value <= DateTimeOffset.MaxValue.AddDays(-1)
                ? toDate.Value.AddDays(1).AddTicks(-1)
                : toDate.Value;
            query = query.Where(e => e.EventDate <= effectiveTo);
        }

        if (onlyAvailable == true)
        {
            query = query.Where(e => e.AvailableTickets > 0);
        }

        if (onlyOpen == true)
        {
            query = query.Where(e => e.IsOpen);
        }

        return sortBy?.Trim().ToLowerInvariant() switch
        {
            "date_desc" => query.OrderByDescending(e => e.EventDate),
            "price_asc" => query.OrderBy(e => e.Price).ThenBy(e => e.EventDate),
            "price_desc" => query.OrderByDescending(e => e.Price).ThenBy(e => e.EventDate),
            "available_desc" or "tickets_desc" => query.OrderByDescending(e => e.AvailableTickets).ThenBy(e => e.EventDate),
            _ => query.OrderBy(e => e.EventDate)
        };
    }

    private static List<string> ExtractLocations(IEnumerable<string> venues)
    {
        var allVenues = venues
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Select(v => v.Trim())
            .ToList();

        var commaCities = allVenues
            .Where(v => v.Contains(','))
            .Select(v => v.Split(',')[^1].Trim())
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var extras = allVenues
            .Where(v => !v.Contains(','))
            .Where(v => !commaCities.Any(c => v.Contains(c, StringComparison.OrdinalIgnoreCase)))
            .Distinct(StringComparer.OrdinalIgnoreCase);

        return commaCities
            .Concat(extras)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
