using System.ComponentModel.DataAnnotations;
using System.Net;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Ticket.Client.Services;
using Ticket.Shared.DTOs;
using Ticket.Shared.Messaging;

namespace Ticket.Client.Pages.Account;

[Authorize]
public class ProfileModel(TicketApiClient apiClient) : PageModel
{
    public UserProfileDto? Profile { get; private set; }
    public string? ErrorMessage { get; private set; }

    [BindProperty]
    public ProfileInput ProfileForm { get; set; } = new();

    [BindProperty]
    public PasswordInput PasswordForm { get; set; } = new();

    public async Task<IActionResult> OnGetAsync(CancellationToken ct)
    {
        var loaded = await LoadProfileAsync(ct);
        if (loaded is not null)
        {
            return loaded;
        }

        return Page();
    }

    public async Task<IActionResult> OnPostUpdateProfileAsync(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(ProfileForm.FullName) || ProfileForm.FullName.Trim().Length > 150)
        {
            ErrorMessage = "Họ tên không được để trống và tối đa 150 ký tự.";
            await LoadProfileAsync(ct);
            return Page();
        }

        if (!PhoneNumberValidator.IsValidOptional(ProfileForm.PhoneNumber))
        {
            ErrorMessage = PhoneNumberValidator.ErrorMessage;
            await LoadProfileAsync(ct);
            return Page();
        }

        var result = await apiClient.UpdateProfileAsync(
            new UpdateProfileRequest(ProfileForm.FullName.Trim(), (ProfileForm.PhoneNumber ?? string.Empty).Trim()),
            ct);

        if (result.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            TempData["ErrorMessage"] = "Phiên đăng nhập không còn hiệu lực hoặc tài khoản đã bị khóa.";
            return RedirectToPage("/Account/Login");
        }

        if (!result.IsSuccess || result.Data is null)
        {
            ErrorMessage = result.ErrorMessage ?? "Không thể cập nhật thông tin cá nhân.";
            await LoadProfileAsync(ct);
            return Page();
        }

        await AuthSessionHelper.RefreshProfileClaimsAsync(HttpContext, result.Data);
        TempData["SuccessMessage"] = "Đã cập nhật hồ sơ cá nhân thành công.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostChangePasswordAsync(CancellationToken ct)
    {
        if (string.IsNullOrEmpty(PasswordForm.CurrentPassword) ||
            string.IsNullOrWhiteSpace(PasswordForm.NewPassword) ||
            PasswordForm.NewPassword.Length < 6)
        {
            ErrorMessage = "Vui lòng nhập mật khẩu hiện tại và mật khẩu mới (ít nhất 6 ký tự).";
            await LoadProfileAsync(ct);
            return Page();
        }

        if (!string.Equals(PasswordForm.NewPassword, PasswordForm.ConfirmNewPassword, StringComparison.Ordinal))
        {
            ErrorMessage = "Mật khẩu xác nhận không khớp.";
            await LoadProfileAsync(ct);
            return Page();
        }

        var result = await apiClient.ChangePasswordAsync(
            new ChangePasswordRequest(PasswordForm.CurrentPassword, PasswordForm.NewPassword),
            ct);

        if (result.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            TempData["ErrorMessage"] = "Phiên đăng nhập không còn hiệu lực. Vui lòng đăng nhập lại.";
            return RedirectToPage("/Account/Login");
        }

        if (!result.IsSuccess)
        {
            ErrorMessage = result.ErrorMessage ?? "Không thể đổi mật khẩu.";
            await LoadProfileAsync(ct);
            return Page();
        }

        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        TempData["SuccessMessage"] = "Đã đổi mật khẩu thành công. Vui lòng đăng nhập lại bằng mật khẩu mới.";
        return RedirectToPage("/Account/Login");
    }

    private async Task<IActionResult?> LoadProfileAsync(CancellationToken ct)
    {
        var res = await apiClient.GetProfileAsync(ct);
        if (res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            TempData["ErrorMessage"] = "Phiên đăng nhập đã hết hạn hoặc tài khoản vừa bị khóa.";
            return RedirectToPage("/Account/Login");
        }

        if (!res.IsSuccess || res.Data is null)
        {
            ErrorMessage ??= res.ErrorMessage;
            return null;
        }

        Profile = res.Data;
        if (string.IsNullOrWhiteSpace(ProfileForm.FullName))
        {
            ProfileForm.FullName = Profile.FullName;
            ProfileForm.PhoneNumber = Profile.PhoneNumber;
        }

        return null;
    }

    public class ProfileInput
    {
        [MaxLength(150)]
        public string FullName { get; set; } = string.Empty;

        [MaxLength(20)]
        public string? PhoneNumber { get; set; }
    }

    public class PasswordInput
    {
        [DataType(DataType.Password)]
        public string CurrentPassword { get; set; } = string.Empty;

        [DataType(DataType.Password)]
        public string NewPassword { get; set; } = string.Empty;

        [DataType(DataType.Password)]
        public string ConfirmNewPassword { get; set; } = string.Empty;
    }
}
