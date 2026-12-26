using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Ticket.Client.Services;
using Ticket.Shared.DTOs;

namespace Ticket.Client.Pages.Events;

public class DetailsModel(TicketApiClient apiClient) : PageModel
{
    public EventDetailDto? Event { get; private set; }
    public List<UserSummaryDto> Users { get; private set; } = [];
    public string? ErrorNotice { get; private set; }

    [BindProperty(SupportsGet = true)]
    public Guid? UserId { get; set; }

    [BindProperty]
    public int Quantity { get; set; } = 1;

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken ct)
    {
        await LoadDataAsync(id, ct);
        return Page();
    }

    public async Task<IActionResult> OnPostBookAsync(Guid id, CancellationToken ct)
    {
        if (!UserId.HasValue || UserId == Guid.Empty)
        {
            TempData["ErrorMessage"] = "Vui lòng chọn người dùng trước khi đặt vé.";
            return RedirectToPage(new { id });
        }

        var result = await apiClient.CreateBookingAsync(
            new CreateBookingRequest(id, UserId.Value, Quantity), ct);

        if (!result.IsSuccess || result.Data is null)
        {
            TempData["ErrorMessage"] = result.ErrorMessage ?? "Không thể gửi yêu cầu đặt vé.";
            return RedirectToPage(new { id, userId = UserId });
        }

        TempData["SuccessMessage"] = $"Yêu cầu đặt {result.Data.Quantity} vé đã được gửi vào hàng đợi xử lý.";
        return RedirectToPage("/Bookings/Status", new { id = result.Data.BookingId });
    }

    private async Task LoadDataAsync(Guid id, CancellationToken ct)
    {
        var eventTask = apiClient.GetEventByIdAsync(id, ct);
        var usersTask = apiClient.GetUsersAsync(ct);

        await Task.WhenAll(eventTask, usersTask);

        if (!eventTask.Result.IsSuccess)
        {
            ErrorNotice = eventTask.Result.ErrorMessage;
        }
        else
        {
            Event = eventTask.Result.Data;
        }

        if (usersTask.Result.IsSuccess && usersTask.Result.Data is not null)
        {
            Users = usersTask.Result.Data;
            if ((!UserId.HasValue || UserId == Guid.Empty) && Users.Count > 0)
            {
                UserId = Users[0].Id;
            }
        }
    }
}
