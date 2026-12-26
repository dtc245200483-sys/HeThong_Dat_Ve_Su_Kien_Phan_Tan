using System.Net;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Ticket.Client.Services;
using Ticket.Shared.DTOs;

namespace Ticket.Client.Pages.Bookings;

[Authorize]
public class MyBookingsModel(TicketApiClient apiClient) : PageModel
{
    public List<BookingDetailDto> Bookings { get; private set; } = [];
    public string? ConnectionWarning { get; private set; }

    [BindProperty(SupportsGet = true)]
    public string? Status { get; set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken ct)
    {
        var bookingsResult = await apiClient.GetMyBookingsAsync(Status, ct);
        if (bookingsResult.StatusCode == HttpStatusCode.Unauthorized)
        {
            await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            TempData["ErrorMessage"] = "Phiên đăng nhập đã hết hạn hoặc bị thu hồi. Vui lòng đăng nhập lại.";
            return RedirectToPage("/Account/Login", new { returnUrl = Url.Page("/Bookings/MyBookings", new { Status }) });
        }

        if (!bookingsResult.IsSuccess)
        {
            ConnectionWarning = bookingsResult.ErrorMessage;
        }
        else
        {
            Bookings = bookingsResult.Data ?? [];
        }

        return Page();
    }

    public async Task<IActionResult> OnPostCancelAsync(Guid id, string? status, CancellationToken ct)
    {
        var result = await apiClient.CancelBookingAsync(id, ct);
        if (result.StatusCode == HttpStatusCode.Unauthorized)
        {
            await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            TempData["ErrorMessage"] = "Phiên đăng nhập đã hết hạn. Vui lòng đăng nhập lại.";
            return RedirectToPage("/Account/Login");
        }

        if (!result.IsSuccess || result.Data is null)
        {
            TempData["ErrorMessage"] = result.ErrorMessage ?? "Không thể hủy vé.";
        }
        else if (result.Data.Status == "RefundRequired")
        {
            TempData["SuccessMessage"] = "Đã hủy đơn, trả vé về sự kiện và chuyển sang 'Cần hoàn tiền (RefundRequired)' để Admin đối soát.";
        }
        else
        {
            TempData["SuccessMessage"] = "Đã hủy đơn và hoàn trả số lượng vé về sự kiện.";
        }

        return RedirectToPage(new { status });
    }
}
