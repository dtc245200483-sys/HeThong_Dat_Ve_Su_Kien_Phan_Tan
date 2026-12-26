using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Ticket.Client.Services;
using Ticket.Shared.DTOs;

namespace Ticket.Client.Pages;

public class IndexModel(TicketApiClient apiClient) : PageModel
{
    public const int DefaultPageSize = 6;

    public List<EventSummaryDto> Events { get; private set; } = [];
    public EventSummaryDto? FeaturedEvent { get; private set; }
    public List<UserSummaryDto> Users { get; private set; } = [];
    public List<string> Categories { get; private set; } = [];
    public List<string> Locations { get; private set; } = [];
    public int TotalCount { get; private set; }
    public int TotalPages { get; private set; } = 1;
    public int TotalCatalogEvents { get; private set; }
    public int TotalOpenEvents { get; private set; }
    public int TotalCatalogAvailableTickets { get; private set; }
    public string? ConnectionWarning { get; private set; }

    [BindProperty(SupportsGet = true)]
    public string? Search { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? Category { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? Location { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? PriceRange { get; set; }

    [BindProperty(SupportsGet = true)]
    public DateTime? FromDate { get; set; }

    [BindProperty(SupportsGet = true)]
    public DateTime? ToDate { get; set; }

    [BindProperty(SupportsGet = true)]
    public bool OnlyAvailable { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? SortBy { get; set; } = "date_asc";

    [BindProperty(Name = "p", SupportsGet = true)]
    public int CurrentPage { get; set; } = 1;

    [BindProperty(SupportsGet = true)]
    public Guid? UserId { get; set; }

    public bool HasActiveFilters =>
        !string.IsNullOrWhiteSpace(Search) ||
        !string.IsNullOrWhiteSpace(Category) ||
        !string.IsNullOrWhiteSpace(Location) ||
        !string.IsNullOrWhiteSpace(PriceRange) ||
        FromDate.HasValue ||
        ToDate.HasValue ||
        OnlyAvailable ||
        (!string.IsNullOrWhiteSpace(SortBy) && !string.Equals(SortBy, "date_asc", StringComparison.OrdinalIgnoreCase));

    public async Task OnGetAsync(CancellationToken ct)
    {
        await LoadPageDataAsync(ct);
    }

    public async Task<IActionResult> OnPostBookAsync(
        Guid eventId,
        Guid userId,
        int quantity,
        CancellationToken ct)
    {
        var result = await apiClient.CreateBookingAsync(
            new CreateBookingRequest(eventId, userId, quantity), ct);

        if (!result.IsSuccess || result.Data is null)
        {
            TempData["ErrorMessage"] = result.ErrorMessage ?? "Không thể gửi yêu cầu đặt vé.";
            return RedirectToPage(BuildRouteValues());
        }

        TempData["SuccessMessage"] = $"Đã tiếp nhận yêu cầu đặt {result.Data.Quantity} vé (mã theo dõi: {result.Data.BookingId}).";
        return RedirectToPage("/Bookings/Status", new { id = result.Data.BookingId });
    }

    public Dictionary<string, string?> BuildRouteValues(
        string? categoryOverride = null,
        bool clearCategory = false,
        int? pageOverride = null)
    {
        var route = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(Search))
            route["search"] = Search.Trim();

        var effectiveCategory = clearCategory ? null : (categoryOverride ?? Category);
        if (!string.IsNullOrWhiteSpace(effectiveCategory))
            route["category"] = effectiveCategory.Trim();

        if (!string.IsNullOrWhiteSpace(Location))
            route["location"] = Location.Trim();
        if (!string.IsNullOrWhiteSpace(PriceRange))
            route["priceRange"] = PriceRange.Trim();
        if (FromDate.HasValue)
            route["fromDate"] = FromDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (ToDate.HasValue)
            route["toDate"] = ToDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (OnlyAvailable)
            route["onlyAvailable"] = "true";
        if (!string.IsNullOrWhiteSpace(SortBy) && !string.Equals(SortBy, "date_asc", StringComparison.OrdinalIgnoreCase))
            route["sortBy"] = SortBy.Trim();
        if (UserId.HasValue && UserId != Guid.Empty)
            route["userId"] = UserId.Value.ToString();

        var targetPage = pageOverride ?? CurrentPage;
        if (targetPage > 1)
            route["p"] = targetPage.ToString(CultureInfo.InvariantCulture);

        return route;
    }

    private async Task LoadPageDataAsync(CancellationToken ct)
    {
        var (minPrice, maxPrice) = ResolvePriceBounds(PriceRange);
        var vnOffset = TimeSpan.FromHours(7);
        DateTimeOffset? fromOffset = FromDate is { Year: >= 1900 and <= 2100 } fd
            ? new DateTimeOffset(DateTime.SpecifyKind(fd.Date, DateTimeKind.Unspecified), vnOffset)
            : null;
        DateTimeOffset? toOffset = ToDate is { Year: >= 1900 and <= 2100 } td
            ? new DateTimeOffset(DateTime.SpecifyKind(td.Date, DateTimeKind.Unspecified), vnOffset)
            : null;

        var pagedTask = apiClient.GetPagedEventsAsync(
            search: Search,
            category: Category,
            location: Location,
            minPrice: minPrice,
            maxPrice: maxPrice,
            fromDate: fromOffset,
            toDate: toOffset,
            onlyAvailable: OnlyAvailable ? true : null,
            onlyOpen: OnlyAvailable ? true : null,
            sortBy: SortBy,
            page: CurrentPage,
            pageSize: DefaultPageSize,
            ct: ct);

        var catalogTask = apiClient.GetEventsAsync(ct: ct);
        var usersTask = apiClient.GetUsersAsync(ct);

        await Task.WhenAll(pagedTask, catalogTask, usersTask);

        var pagedResult = pagedTask.Result;
        var catalogResult = catalogTask.Result;
        var usersResult = usersTask.Result;

        if (!pagedResult.IsSuccess || pagedResult.Data is null)
        {
            ConnectionWarning = pagedResult.ErrorMessage;
        }
        else
        {
            var data = pagedResult.Data;
            Events = data.Items;
            CurrentPage = data.Page;
            TotalCount = data.TotalCount;
            TotalPages = data.TotalPages;
            Categories = data.Categories;
            Locations = data.Locations;
        }

        if (catalogResult.IsSuccess && catalogResult.Data is not null)
        {
            var allEvents = catalogResult.Data;
            TotalCatalogEvents = allEvents.Count;
            TotalOpenEvents = allEvents.Count(e => e.IsOpen && e.AvailableTickets > 0);
            TotalCatalogAvailableTickets = allEvents.Where(e => e.IsOpen).Sum(e => Math.Max(0, e.AvailableTickets));
            FeaturedEvent = allEvents.FirstOrDefault(e => e.IsOpen && e.AvailableTickets > 0)
                ?? allEvents.FirstOrDefault();
        }
        else if (Events.Count > 0)
        {
            TotalCatalogEvents = TotalCount;
            TotalOpenEvents = Events.Count(e => e.IsOpen && e.AvailableTickets > 0);
            TotalCatalogAvailableTickets = Events.Where(e => e.IsOpen).Sum(e => Math.Max(0, e.AvailableTickets));
            FeaturedEvent = Events.FirstOrDefault(e => e.IsOpen && e.AvailableTickets > 0) ?? Events[0];
        }

        if (usersResult.IsSuccess && usersResult.Data is not null)
        {
            Users = usersResult.Data;
            if ((!UserId.HasValue || UserId == Guid.Empty) && Users.Count > 0)
            {
                UserId = Users[0].Id;
            }
        }
        else if (ConnectionWarning is null && !usersResult.IsSuccess)
        {
            ConnectionWarning = usersResult.ErrorMessage;
        }
    }

    private static (decimal? MinPrice, decimal? MaxPrice) ResolvePriceBounds(string? priceRange) =>
        priceRange?.Trim().ToLowerInvariant() switch
        {
            "free" => (0m, 0m),
            "under200" => (0m, 199_999m),
            "200to500" => (200_000m, 500_000m),
            "over500" => (500_001m, null),
            _ => (null, null)
        };
}
