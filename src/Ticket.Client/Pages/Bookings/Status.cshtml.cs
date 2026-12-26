using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Ticket.Client.Services;
using Ticket.Shared.DTOs;

namespace Ticket.Client.Pages.Bookings;

public class StatusModel(TicketApiClient apiClient) : PageModel
{
    public BookingDetailDto? Booking { get; private set; }
    public string? ErrorNotice { get; private set; }

    [BindProperty(SupportsGet = true)]
    public Guid? Id { get; set; }

    public async Task OnGetAsync(CancellationToken ct)
    {
        if (!Id.HasValue || Id == Guid.Empty)
        {
            return;
        }

        var result = await apiClient.GetBookingByIdAsync(Id.Value, ct);
        if (!result.IsSuccess)
        {
            ErrorNotice = result.ErrorMessage;
        }
        else
        {
            Booking = result.Data;
        }
    }

    public async Task<IActionResult> OnGetJsonAsync(Guid id, CancellationToken ct)
    {
        var result = await apiClient.GetBookingByIdAsync(id, ct);
        if (!result.IsSuccess || result.Data is null)
        {
            return NotFound(new { error = result.ErrorMessage ?? "Not found" });
        }

        return new JsonResult(result.Data);
    }

    public async Task<IActionResult> OnPostCancelAsync(Guid id, CancellationToken ct)
    {
        var result = await apiClient.CancelBookingAsync(id, ct);
        if (!result.IsSuccess)
        {
            TempData["ErrorMessage"] = result.ErrorMessage ?? "Không thể hủy vé.";
        }
        else
        {
            TempData["SuccessMessage"] = "Đã hủy vé và hoàn trả số lượng vé về sự kiện.";
        }

        return RedirectToPage(new { id });
    }
}
