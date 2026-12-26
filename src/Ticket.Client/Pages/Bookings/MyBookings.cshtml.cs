using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Ticket.Client.Services;
using Ticket.Shared.DTOs;

namespace Ticket.Client.Pages.Bookings;

public class MyBookingsModel(TicketApiClient apiClient) : PageModel
{
    public List<UserSummaryDto> Users { get; private set; } = [];
    public List<BookingDetailDto> Bookings { get; private set; } = [];
    public string? ConnectionWarning { get; private set; }

    [BindProperty(SupportsGet = true)]
    public Guid? UserId { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? Status { get; set; }

    public async Task OnGetAsync(CancellationToken ct)
    {
        var usersResult = await apiClient.GetUsersAsync(ct);
        if (!usersResult.IsSuccess)
        {
            ConnectionWarning = usersResult.ErrorMessage;
            return;
        }

        Users = usersResult.Data ?? [];
        if ((!UserId.HasValue || UserId == Guid.Empty) && Users.Count > 0)
        {
            UserId = Users[0].Id;
        }

        if (UserId.HasValue && UserId != Guid.Empty)
        {
            var bookingsResult = await apiClient.GetUserBookingsAsync(UserId.Value, Status, ct);
            if (!bookingsResult.IsSuccess)
            {
                ConnectionWarning = bookingsResult.ErrorMessage;
            }
            else
            {
                Bookings = bookingsResult.Data ?? [];
            }
        }
    }

    public async Task<IActionResult> OnPostCancelAsync(Guid id, Guid userId, string? status, CancellationToken ct)
    {
        var result = await apiClient.CancelBookingAsync(id, ct);
        if (!result.IsSuccess)
        {
            TempData["ErrorMessage"] = result.ErrorMessage ?? "Không thể hủy vé.";
        }
        else
        {
            TempData["SuccessMessage"] = "Đã hủy vé và hoàn lại số lượng vé về sự kiện.";
        }

        return RedirectToPage(new { userId, status });
    }
}
