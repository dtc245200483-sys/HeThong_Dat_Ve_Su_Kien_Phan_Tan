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
public class StatusModel(TicketApiClient apiClient) : PageModel
{
    public BookingDetailDto? Booking { get; private set; }
    public string? ErrorNotice { get; private set; }

    [BindProperty(SupportsGet = true)]
    public Guid? Id { get; set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken ct)
    {
        if (!Id.HasValue || Id == Guid.Empty)
        {
            return Page();
        }

        var result = await apiClient.GetBookingByIdAsync(Id.Value, ct);
        if (result.StatusCode == HttpStatusCode.Unauthorized)
        {
            await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            TempData["ErrorMessage"] = "Phiên đăng nhập đã hết hạn hoặc bị thu hồi. Vui lòng đăng nhập lại.";
            return RedirectToPage("/Account/Login", new { returnUrl = Url.Page("/Bookings/Status", new { id = Id }) });
        }

        if (!result.IsSuccess)
        {
            ErrorNotice = result.ErrorMessage;
        }
        else
        {
            Booking = result.Data;
        }

        return Page();
    }

    public async Task<IActionResult> OnGetJsonAsync(Guid id, CancellationToken ct)
    {
        var result = await apiClient.GetBookingByIdAsync(id, ct);
        if (result.StatusCode == HttpStatusCode.Unauthorized)
        {
            return new JsonResult(new { error = "Phiên đăng nhập đã hết hạn." })
            {
                StatusCode = StatusCodes.Status401Unauthorized
            };
        }

        if (!result.IsSuccess || result.Data is null)
        {
            return NotFound(new { error = result.ErrorMessage ?? "Not found" });
        }

        return new JsonResult(result.Data);
    }

    public async Task<IActionResult> OnPostCancelAsync(Guid id, CancellationToken ct)
    {
        var result = await apiClient.CancelBookingAsync(id, ct);
        var authRedirect = await AuthSessionHelper.HandleAuthFailureAsync(
            this,
            result.StatusCode,
            Url.Page("/Bookings/Status", new { id }));
        if (authRedirect is not null)
        {
            return authRedirect;
        }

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
