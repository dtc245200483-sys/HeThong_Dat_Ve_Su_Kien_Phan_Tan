using System.ComponentModel.DataAnnotations;
using System.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Ticket.Client.Services;
using Ticket.Shared.DTOs;

namespace Ticket.Client.Pages.Wallet;

[Authorize]
public class IndexModel(TicketApiClient apiClient) : PageModel
{
    public WalletOverviewDto? Wallet { get; private set; }
    public WalletTopUpDto? ActiveTopUp { get; private set; }
    public string? ConnectionWarning { get; private set; }

    [BindProperty]
    [Range(1_000, 50_000_000, ErrorMessage = "Số tiền nạp phải từ 1.000 đ đến 50.000.000 đ.")]
    public decimal Amount { get; set; } = 200_000m;

    public async Task<IActionResult> OnGetAsync(Guid? topUpId = null, CancellationToken ct = default)
    {
        var result = await apiClient.GetMyWalletAsync(ct);
        var authRedirect = await AuthSessionHelper.HandleAuthFailureAsync(
            this,
            result.StatusCode,
            Url.Page("/Wallet/Index", new { topUpId }));
        if (authRedirect is not null)
        {
            return authRedirect;
        }

        if (!result.IsSuccess || result.Data is null)
        {
            ConnectionWarning = result.ErrorMessage ?? "Không tải được thông tin số dư và nạp tiền.";
            return Page();
        }

        Wallet = result.Data;
        ActiveTopUp = topUpId.HasValue
            ? Wallet.TopUps.FirstOrDefault(t => t.Id == topUpId.Value) ?? Wallet.TopUps.FirstOrDefault(t => t.Status == "Pending")
            : Wallet.TopUps.FirstOrDefault(t => t.Status == "Pending");

        return Page();
    }

    public async Task<IActionResult> OnPostCreateTopUpAsync(CancellationToken ct)
    {
        if (!ModelState.IsValid || Amount < 1_000m || Amount > 50_000_000m || decimal.Truncate(Amount) != Amount)
        {
            TempData["ErrorMessage"] = "Số tiền nạp phải là số nguyên VNĐ từ 1.000 đ đến 50.000.000 đ.";
            return RedirectToPage();
        }

        var result = await apiClient.CreateWalletTopUpAsync(Amount, ct);
        var authRedirect = await AuthSessionHelper.HandleAuthFailureAsync(
            this,
            result.StatusCode,
            Url.Page("/Wallet/Index"));
        if (authRedirect is not null)
        {
            return authRedirect;
        }

        if (!result.IsSuccess || result.Data is null)
        {
            TempData["ErrorMessage"] = result.ErrorMessage ?? "Không thể tạo yêu cầu nạp tiền.";
            return RedirectToPage();
        }

        TempData["SuccessMessage"] = $"Đã tạo mã nạp {result.Data.TopUpCode} ({UiFormatters.FormatVnd(result.Data.Amount)}).";
        return RedirectToPage(new { topUpId = result.Data.Id });
    }

    public async Task<IActionResult> OnPostSimulateTopUpAsync(Guid topUpId, CancellationToken ct)
    {
        var result = await apiClient.SimulateWalletTopUpAsync(topUpId, ct);
        if (result.StatusCode == HttpStatusCode.Unauthorized)
        {
            var authRedirect = await AuthSessionHelper.HandleAuthFailureAsync(
                this,
                result.StatusCode,
                Url.Page("/Wallet/Index", new { topUpId }));
            if (authRedirect is not null)
            {
                return authRedirect;
            }
        }

        if (!result.IsSuccess || result.Data is null)
        {
            TempData["ErrorMessage"] = result.ErrorMessage ?? "Không thể xác nhận nạp tiền giả lập.";
            return RedirectToPage(new { topUpId });
        }

        TempData["SuccessMessage"] = $"{result.Data.Message} Số dư hiện tại: {UiFormatters.FormatVnd(result.Data.WalletBalance)}.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostCancelTopUpAsync(Guid topUpId, CancellationToken ct)
    {
        var result = await apiClient.CancelWalletTopUpAsync(topUpId, ct);
        if (result.StatusCode == HttpStatusCode.Unauthorized)
        {
            var authRedirect = await AuthSessionHelper.HandleAuthFailureAsync(
                this,
                result.StatusCode,
                Url.Page("/Wallet/Index", new { topUpId }));
            if (authRedirect is not null)
            {
                return authRedirect;
            }
        }

        if (!result.IsSuccess || result.Data is null)
        {
            TempData["ErrorMessage"] = result.ErrorMessage ?? "Không thể hủy yêu cầu nạp tiền.";
            return RedirectToPage(new { topUpId });
        }

        TempData["SuccessMessage"] = $"Đã hủy yêu cầu nạp tiền {result.Data.TopUpCode} ({UiFormatters.FormatVnd(result.Data.Amount)}).";
        return RedirectToPage();
    }
}
