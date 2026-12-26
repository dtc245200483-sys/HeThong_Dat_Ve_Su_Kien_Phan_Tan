using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Ticket.Client.Services;
using Ticket.Shared.DTOs;

namespace Ticket.Client.Pages;

public class IndexModel(TicketApiClient apiClient) : PageModel
{
    public List<EventSummaryDto> Events { get; private set; } = [];
    public List<UserSummaryDto> Users { get; private set; } = [];
    public List<string> Categories { get; private set; } = [];
    public string? ConnectionWarning { get; private set; }

    [BindProperty(SupportsGet = true)]
    public string? Search { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? Category { get; set; }

    [BindProperty(SupportsGet = true)]
    public Guid? UserId { get; set; }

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
            return RedirectToPage(new { search = Search, category = Category, userId });
        }

        TempData["SuccessMessage"] = $"Đã tiếp nhận yêu cầu đặt {result.Data.Quantity} vé (mã theo dõi: {result.Data.BookingId}).";
        return RedirectToPage("/Bookings/Status", new { id = result.Data.BookingId });
    }

    private async Task LoadPageDataAsync(CancellationToken ct)
    {
        var eventsTask = apiClient.GetEventsAsync(Search, Category, ct);
        var allEventsTask = string.IsNullOrWhiteSpace(Category)
            ? eventsTask
            : apiClient.GetEventsAsync(null, null, ct);
        var usersTask = apiClient.GetUsersAsync(ct);

        await Task.WhenAll(eventsTask, allEventsTask, usersTask);

        var eventsResult = eventsTask.Result;
        var allEventsResult = allEventsTask.Result;
        var usersResult = usersTask.Result;

        if (!eventsResult.IsSuccess)
        {
            ConnectionWarning = eventsResult.ErrorMessage;
        }
        else
        {
            Events = eventsResult.Data ?? [];
        }

        if (allEventsResult.IsSuccess && allEventsResult.Data is not null)
        {
            Categories = allEventsResult.Data
                .Select(e => e.Category)
                .Where(c => !string.IsNullOrWhiteSpace(c))
                .Distinct()
                .OrderBy(c => c)
                .ToList();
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
}
