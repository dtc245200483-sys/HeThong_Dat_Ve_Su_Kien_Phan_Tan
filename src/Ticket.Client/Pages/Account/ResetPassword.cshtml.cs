using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Ticket.Client.Services;
using Ticket.Shared.DTOs;

namespace Ticket.Client.Pages.Account;

public class ResetPasswordModel(TicketApiClient apiClient) : PageModel
{
    [BindProperty(SupportsGet = true)]
    [Required(ErrorMessage = "Email không được để trống.")]
    [EmailAddress(ErrorMessage = "Email không hợp lệ.")]
    public string Email { get; set; } = string.Empty;

    [BindProperty(SupportsGet = true)]
    [Required(ErrorMessage = "Mã xác thực không được để trống.")]
    public string Token { get; set; } = string.Empty;

    [BindProperty]
    [Required(ErrorMessage = "Mật khẩu mới không được để trống.")]
    [MinLength(6, ErrorMessage = "Mật khẩu mới phải có ít nhất 6 ký tự.")]
    [DataType(DataType.Password)]
    public string NewPassword { get; set; } = string.Empty;

    [BindProperty]
    [Required(ErrorMessage = "Vui lòng xác nhận mật khẩu mới.")]
    [DataType(DataType.Password)]
    public string ConfirmPassword { get; set; } = string.Empty;

    public string? ErrorMessage { get; private set; }

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        if (!ModelState.IsValid)
        {
            ErrorMessage = "Vui lòng nhập đầy đủ email, mã xác thực và mật khẩu mới.";
            return Page();
        }

        if (!string.Equals(NewPassword, ConfirmPassword, StringComparison.Ordinal))
        {
            ErrorMessage = "Mật khẩu xác nhận không khớp.";
            return Page();
        }

        var result = await apiClient.ResetPasswordAsync(
            new ResetPasswordRequest(Email.Trim(), Token.Trim(), NewPassword),
            ct);

        if (!result.IsSuccess)
        {
            ErrorMessage = result.ErrorMessage ?? "Không thể đặt lại mật khẩu.";
            return Page();
        }

        TempData["SuccessMessage"] = "Đã đặt lại mật khẩu thành công. Bạn có thể đăng nhập bằng mật khẩu mới.";
        return RedirectToPage("/Account/Login");
    }
}
