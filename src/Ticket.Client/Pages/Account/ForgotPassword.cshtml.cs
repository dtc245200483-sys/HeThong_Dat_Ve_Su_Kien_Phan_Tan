using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Ticket.Client.Services;
using Ticket.Shared.DTOs;

namespace Ticket.Client.Pages.Account;

public class ForgotPasswordModel(TicketApiClient apiClient) : PageModel
{
    [BindProperty]
    [Required(ErrorMessage = "Vui lòng nhập email.")]
    [EmailAddress(ErrorMessage = "Email không hợp lệ.")]
    public string Email { get; set; } = string.Empty;

    public string? InfoMessage { get; private set; }
    public string? ErrorMessage { get; private set; }
    public string? DemoResetToken { get; private set; }

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        if (!ModelState.IsValid)
        {
            ErrorMessage = "Vui lòng nhập đúng định dạng email.";
            return Page();
        }

        var result = await apiClient.ForgotPasswordAsync(new ForgotPasswordRequest(Email.Trim()), ct);
        if (!result.IsSuccess || result.Data is null)
        {
            ErrorMessage = result.ErrorMessage ?? "Không thể gửi yêu cầu đặt lại mật khẩu.";
            return Page();
        }

        InfoMessage = result.Data.Message;
        DemoResetToken = result.Data.DemoResetToken;
        return Page();
    }
}
