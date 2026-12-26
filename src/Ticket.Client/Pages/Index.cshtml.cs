using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Ticket.Client.Services;
using Ticket.Shared.DTOs;

namespace Ticket.Client.Pages;

public class IndexModel(TicketApiClient apiClient) : PageModel
{
    public const int DefaultPageSize = 6;

    public List<EventSummaryDto> Events { get; private set; } = [];
    public List<EventSummaryDto> FeaturedEvents { get; private set; } = [];
    public EventSummaryDto? CategorySpotlight { get; private set; }
    public string? CategorySpotlightDescription { get; private set; }
    public EventSummaryDto? FeaturedEvent => FeaturedEvents.FirstOrDefault();
    public Dictionary<Guid, int> MyQuotas { get; private set; } = [];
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
    public string? FromDate { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? ToDate { get; set; }

    public DateTime? ParsedFromDate => TryParseFilterDate(FromDate);
    public DateTime? ParsedToDate => TryParseFilterDate(ToDate);
    public string? FormattedFromDate => ParsedFromDate?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) ?? FromDate;
    public string? FormattedToDate => ParsedToDate?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) ?? ToDate;

    [BindProperty(SupportsGet = true)]
    public bool OnlyAvailable { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? SortBy { get; set; } = "date_asc";

    [BindProperty(Name = "p", SupportsGet = true)]
    public int CurrentPage { get; set; } = 1;

    public bool IsAuthenticated => User.Identity?.IsAuthenticated == true;

    public int GetUsedTickets(Guid eventId) => MyQuotas.GetValueOrDefault(eventId, 0);

    public bool HasActiveFilters =>
        !string.IsNullOrWhiteSpace(Search) ||
        !string.IsNullOrWhiteSpace(Category) ||
        !string.IsNullOrWhiteSpace(Location) ||
        !string.IsNullOrWhiteSpace(PriceRange) ||
        ParsedFromDate.HasValue ||
        ParsedToDate.HasValue ||
        OnlyAvailable ||
        (!string.IsNullOrWhiteSpace(SortBy) && !string.Equals(SortBy, "date_asc", StringComparison.OrdinalIgnoreCase));

    public async Task<IActionResult> OnGetAsync(CancellationToken ct)
    {
        var authStatus = await LoadPageDataAsync(ct);
        if (authStatus == HttpStatusCode.Unauthorized)
        {
            await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            TempData["ErrorMessage"] = "Phiên đăng nhập đã hết hạn hoặc bị thu hồi. Vui lòng đăng nhập lại.";
            return RedirectToPage("/Account/Login", new { returnUrl = Url.Page("/Index", BuildRouteValues()) });
        }

        return Page();
    }

    public async Task<IActionResult> OnPostBookAsync(
        Guid eventId,
        int quantity,
        CancellationToken ct)
    {
        if (User.Identity?.IsAuthenticated != true)
        {
            return RedirectToPage("/Account/Login", new { returnUrl = Url.Page("/Index", BuildRouteValues()) });
        }

        if (eventId == Guid.Empty ||
            ModelState.GetFieldValidationState(nameof(eventId)) == ModelValidationState.Invalid)
        {
            TempData["ErrorMessage"] = "Sự kiện không hợp lệ.";
            return RedirectToPage(BuildRouteValues());
        }

        if (ModelState.GetFieldValidationState(nameof(quantity)) == ModelValidationState.Invalid || quantity < 1)
        {
            TempData["ErrorMessage"] = "Số lượng vé phải là số nguyên dương từ 1 trở lên.";
            return RedirectToPage(BuildRouteValues());
        }

        var result = await apiClient.CreateBookingAsync(
            new CreateBookingRequest(eventId, null, quantity), ct);

        if (result.StatusCode == HttpStatusCode.Unauthorized)
        {
            await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            TempData["ErrorMessage"] = "Phiên đăng nhập đã hết hạn hoặc bị thu hồi. Vui lòng đăng nhập lại.";
            return RedirectToPage("/Account/Login", new { returnUrl = Url.Page("/Index", BuildRouteValues()) });
        }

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
        if (ParsedFromDate.HasValue)
            route["fromDate"] = ParsedFromDate.Value.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        if (ParsedToDate.HasValue)
            route["toDate"] = ParsedToDate.Value.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        if (OnlyAvailable)
            route["onlyAvailable"] = "true";
        if (!string.IsNullOrWhiteSpace(SortBy) && !string.Equals(SortBy, "date_asc", StringComparison.OrdinalIgnoreCase))
            route["sortBy"] = SortBy.Trim();

        var targetPage = pageOverride ?? CurrentPage;
        if (targetPage > 1)
            route["p"] = targetPage.ToString(CultureInfo.InvariantCulture);

        return route;
    }

    private async Task<HttpStatusCode?> LoadPageDataAsync(CancellationToken ct)
    {
        var (minPrice, maxPrice) = ResolvePriceBounds(PriceRange);
        var vnOffset = TimeSpan.FromHours(7);
        DateTimeOffset? fromOffset = ParsedFromDate is { Year: >= 1900 and <= 2100 } fd
            ? new DateTimeOffset(DateTime.SpecifyKind(fd.Date, DateTimeKind.Unspecified), vnOffset)
            : null;
        DateTimeOffset? toOffset = ParsedToDate is { Year: >= 1900 and <= 2100 } td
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
        var quotasTask = User.Identity?.IsAuthenticated == true
            ? apiClient.GetMyEventQuotasAsync(ct)
            : Task.FromResult(ApiResult<Dictionary<Guid, int>>.Success([]));

        await Task.WhenAll(pagedTask, catalogTask, quotasTask);

        var pagedResult = pagedTask.Result;
        var catalogResult = catalogTask.Result;
        var quotasResult = quotasTask.Result;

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
            var hasCategory = !string.IsNullOrWhiteSpace(Category);
            var scopeEvents = hasCategory
                ? allEvents.Where(e => string.Equals(e.Category, Category!.Trim(), StringComparison.OrdinalIgnoreCase)).ToList()
                : allEvents;

            TotalCatalogEvents = scopeEvents.Count;
            TotalOpenEvents = scopeEvents.Count(e => e.IsOpen && e.AvailableTickets > 0);
            TotalCatalogAvailableTickets = scopeEvents.Where(e => e.IsOpen).Sum(e => Math.Max(0, e.AvailableTickets));
            FeaturedEvents = PickFeaturedEvents(allEvents);

            if (hasCategory)
            {
                CategorySpotlight = Events.FirstOrDefault(e => e.IsOpen && e.AvailableTickets > 0)
                    ?? scopeEvents.FirstOrDefault(e => e.IsOpen && e.AvailableTickets > 0)
                    ?? Events.FirstOrDefault()
                    ?? scopeEvents.FirstOrDefault();
            }
        }
        else if (Events.Count > 0)
        {
            TotalCatalogEvents = TotalCount;
            TotalOpenEvents = Events.Count(e => e.IsOpen && e.AvailableTickets > 0);
            TotalCatalogAvailableTickets = Events.Where(e => e.IsOpen).Sum(e => Math.Max(0, e.AvailableTickets));
            FeaturedEvents = PickFeaturedEvents(Events);
            if (!string.IsNullOrWhiteSpace(Category))
            {
                CategorySpotlight = Events.FirstOrDefault(e => e.IsOpen && e.AvailableTickets > 0) ?? Events[0];
            }
        }

        if (quotasResult.IsSuccess && quotasResult.Data is not null)
        {
            MyQuotas = quotasResult.Data;
        }

        if (CategorySpotlight is not null)
        {
            var spotDetail = await apiClient.GetEventByIdAsync(CategorySpotlight.Id, ct);
            if (spotDetail.IsSuccess && spotDetail.Data is not null)
            {
                CategorySpotlightDescription = spotDetail.Data.Description;
            }
        }

        return quotasResult.StatusCode;
    }

    private static List<EventSummaryDto> PickFeaturedEvents(List<EventSummaryDto> source)
    {
        var openPlenty = source.Where(e => e.IsOpen && e.AvailableTickets >= 5).ToList();
        if (openPlenty.Count >= 5)
        {
            return openPlenty.Take(5).ToList();
        }

        var openAny = source.Where(e => e.IsOpen && e.AvailableTickets > 0).ToList();
        if (openAny.Count >= 5)
        {
            return openAny.Take(5).ToList();
        }

        return source.Take(5).ToList();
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

    private static DateTime? TryParseFilterDate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        string[] formats = ["dd/MM/yyyy", "d/M/yyyy", "yyyy-MM-dd"];
        return DateTime.TryParseExact(
            raw.Trim(),
            formats,
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out var parsed)
            ? parsed
            : null;
    }
}
