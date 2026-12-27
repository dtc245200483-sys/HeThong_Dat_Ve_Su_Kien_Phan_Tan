using System.Net;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Ticket.Client.Services;
using Ticket.Shared.DTOs;

namespace Ticket.Client.Pages.Events;

public class DetailsModel(TicketApiClient apiClient) : PageModel
{
    public EventDetailDto? Event { get; private set; }
    public EventUserQuotaDto? MyQuota { get; private set; }
    public decimal? WalletBalance { get; private set; }
    public string? ErrorNotice { get; private set; }

    [BindProperty]
    public int Quantity { get; set; } = 1;

    public bool IsAuthenticated => User.Identity?.IsAuthenticated == true;

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken ct)
    {
        var quotaStatus = await LoadDataAsync(id, ct);
        if (User.Identity?.IsAuthenticated == true && quotaStatus == HttpStatusCode.Unauthorized)
        {
            return (await AuthSessionHelper.HandleAuthFailureAsync(
                this,
                HttpStatusCode.Unauthorized,
                Url.Page("/Events/Details", new { id })))!;
        }

        return Page();
    }

    public async Task<IActionResult> OnPostBookAsync(Guid id, CancellationToken ct)
    {
        if (User.Identity?.IsAuthenticated != true)
        {
            return RedirectToPage("/Account/Login", new { returnUrl = Url.Page("/Events/Details", new { id }) });
        }

        if (!ModelState.IsValid || Quantity < 1)
        {
            TempData["ErrorMessage"] = "Số lượng vé phải là số nguyên dương từ 1 trở lên.";
            return RedirectToPage(new { id });
        }

        var result = await apiClient.CreateBookingAsync(
            new CreateBookingRequest(id, null, Quantity), ct);

        if (result.StatusCode == HttpStatusCode.Unauthorized)
        {
            await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            TempData["ErrorMessage"] = "Phiên đăng nhập đã hết hạn hoặc bị thu hồi. Vui lòng đăng nhập lại.";
            return RedirectToPage("/Account/Login", new { returnUrl = Url.Page("/Events/Details", new { id }) });
        }

        if (!result.IsSuccess || result.Data is null)
        {
            TempData["ErrorMessage"] = result.ErrorMessage ?? "Không thể gửi yêu cầu đặt vé.";
            return RedirectToPage(new { id });
        }

        TempData["SuccessMessage"] = $"Yêu cầu đặt {result.Data.Quantity} vé đã được gửi vào hàng đợi xử lý.";
        return RedirectToPage("/Bookings/Status", new { id = result.Data.BookingId });
    }

    private async Task<HttpStatusCode?> LoadDataAsync(Guid id, CancellationToken ct)
    {
        var eventTask = apiClient.GetEventByIdAsync(id, ct);
        var isAuthenticated = User.Identity?.IsAuthenticated == true;
        var quotaTask = isAuthenticated
            ? apiClient.GetMyEventQuotaAsync(id, ct)
            : Task.FromResult(ApiResult<EventUserQuotaDto>.Fail("Anonymous"));
        var walletTask = isAuthenticated
            ? apiClient.GetMyWalletAsync(ct)
            : Task.FromResult(ApiResult<WalletOverviewDto>.Fail("Anonymous"));

        await Task.WhenAll(eventTask, quotaTask, walletTask);

        if (!eventTask.Result.IsSuccess)
        {
            ErrorNotice = eventTask.Result.ErrorMessage;
        }
        else
        {
            Event = eventTask.Result.Data;
        }

        if (quotaTask.Result.IsSuccess)
        {
            MyQuota = quotaTask.Result.Data;
        }

        if (walletTask.Result.IsSuccess && walletTask.Result.Data is not null)
        {
            WalletBalance = walletTask.Result.Data.Balance;
        }

        return quotaTask.Result.StatusCode;
    }
}
