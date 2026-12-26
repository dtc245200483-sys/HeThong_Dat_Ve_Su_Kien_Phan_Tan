using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Ticket.Client.Services;
using Ticket.Shared.DTOs;
using Ticket.Shared.Messaging;

namespace Ticket.Client.Pages.Account;

public class RegisterModel(TicketApiClient apiClient) : PageModel
{
    [BindProperty]
    public RegisterInput Input { get; set; } = new();

    [BindProperty(SupportsGet = true)]
    public string? ReturnUrl { get; set; }

    public string? ErrorMessage { get; private set; }

    public IActionResult OnGet()
    {
        if (User.Identity?.IsAuthenticated == true)
        {
            return RedirectToSafeReturnUrl();
        }

        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        if (!ModelState.IsValid)
        {
            ErrorMessage = "Vui lòng kiểm tra lại các trường thông tin đăng ký.";
            return Page();
        }

        if (!PhoneNumberValidator.IsValidOptional(Input.PhoneNumber))
        {
            ErrorMessage = PhoneNumberValidator.ErrorMessage;
            return Page();
        }

        if (!string.Equals(Input.Password, Input.ConfirmPassword, StringComparison.Ordinal))
        {
            ErrorMessage = "Mật khẩu xác nhận không khớp.";
            return Page();
        }

        var result = await apiClient.RegisterAsync(new RegisterRequest(
            Input.FullName.Trim(),
            Input.Email.Trim(),
            (Input.PhoneNumber ?? string.Empty).Trim(),
            Input.Password), ct);

        if (!result.IsSuccess || result.Data is null)
        {
            ErrorMessage = result.ErrorMessage ?? "Không thể đăng ký tài khoản.";
            return Page();
        }

        await AuthSessionHelper.SignInAsync(HttpContext, result.Data);
        TempData["SuccessMessage"] = $"Chào mừng {result.Data.FullName}, tài khoản của bạn đã được tạo thành công!";
        return RedirectToSafeReturnUrl();
    }

    private IActionResult RedirectToSafeReturnUrl()
    {
        if (!string.IsNullOrWhiteSpace(ReturnUrl) && Url.IsLocalUrl(ReturnUrl))
        {
            return LocalRedirect(ReturnUrl);
        }

        return RedirectToPage("/Index");
    }

    public class RegisterInput
    {
        [Required(ErrorMessage = "Họ tên không được để trống.")]
        [MaxLength(150)]
        public string FullName { get; set; } = string.Empty;

        [Required(ErrorMessage = "Email không được để trống.")]
        [EmailAddress(ErrorMessage = "Email không hợp lệ.")]
        [MaxLength(256)]
        public string Email { get; set; } = string.Empty;

        [MaxLength(20)]
        public string? PhoneNumber { get; set; }

        [Required(ErrorMessage = "Mật khẩu không được để trống.")]
        [MinLength(6, ErrorMessage = "Mật khẩu phải có ít nhất 6 ký tự.")]
        [DataType(DataType.Password)]
        public string Password { get; set; } = string.Empty;

        [Required(ErrorMessage = "Vui lòng xác nhận mật khẩu.")]
        [DataType(DataType.Password)]
        public string ConfirmPassword { get; set; } = string.Empty;
    }
}
