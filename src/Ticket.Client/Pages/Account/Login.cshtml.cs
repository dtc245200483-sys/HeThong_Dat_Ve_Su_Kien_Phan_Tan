using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Ticket.Client.Services;
using Ticket.Shared.DTOs;

namespace Ticket.Client.Pages.Account;

public class LoginModel(
    TicketApiClient apiClient,
    IHostEnvironment environment,
    IConfiguration configuration) : PageModel
{
    [BindProperty]
    public LoginInput Input { get; set; } = new();

    [BindProperty(SupportsGet = true)]
    public string? ReturnUrl { get; set; }

    public string? ErrorMessage { get; private set; }

    public bool ShowDemoPanel =>
        (environment.IsDevelopment() || configuration.GetValue<bool>("Auth:ShowDemoCredentials")) &&
        (!string.IsNullOrWhiteSpace(DemoCustomerPassword) || !string.IsNullOrWhiteSpace(DemoAdminPassword));

    public string DemoCustomerEmail => "an.nv@ictu.edu.vn";
    public string DemoCustomerPassword => configuration["Seed:DemoPassword"] ?? string.Empty;
    public string DemoAdminEmail => "admin@eventticket.local";
    public string DemoAdminPassword => configuration["Seed:AdminPassword"] ?? string.Empty;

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
            ErrorMessage = "Vui lòng nhập đầy đủ email và mật khẩu.";
            return Page();
        }

        var result = await apiClient.LoginAsync(
            new LoginRequest(Input.Email.Trim(), Input.Password),
            ct);

        if (!result.IsSuccess || result.Data is null)
        {
            ErrorMessage = result.ErrorMessage ?? "Đăng nhập không thành công.";
            return Page();
        }

        await AuthSessionHelper.SignInAsync(HttpContext, result.Data);
        TempData["SuccessMessage"] = $"Xin chào {result.Data.FullName}!";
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

    public class LoginInput
    {
        [Required(ErrorMessage = "Email không được để trống.")]
        [EmailAddress(ErrorMessage = "Email không hợp lệ.")]
        public string Email { get; set; } = string.Empty;

        [Required(ErrorMessage = "Mật khẩu không được để trống.")]
        [DataType(DataType.Password)]
        public string Password { get; set; } = string.Empty;
    }
}
