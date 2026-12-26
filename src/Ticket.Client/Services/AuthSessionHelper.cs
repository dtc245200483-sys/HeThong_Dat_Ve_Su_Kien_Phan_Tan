using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Ticket.Shared.DTOs;

namespace Ticket.Client.Services;

public static class AuthSessionHelper
{
    public static async Task<IActionResult?> HandleAuthFailureAsync(
        PageModel page,
        HttpStatusCode? statusCode,
        string? returnUrl = null,
        bool handleForbidden = false)
    {
        if (statusCode == HttpStatusCode.Unauthorized)
        {
            await page.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            page.TempData["ErrorMessage"] = "Phiên đăng nhập đã hết hạn hoặc tài khoản vừa thay đổi quyền/bị khóa. Vui lòng đăng nhập lại.";
            return string.IsNullOrWhiteSpace(returnUrl)
                ? page.RedirectToPage("/Account/Login")
                : page.RedirectToPage("/Account/Login", new { returnUrl });
        }

        if (handleForbidden && statusCode == HttpStatusCode.Forbidden)
        {
            return page.RedirectToPage("/Account/AccessDenied");
        }

        return null;
    }
    public static async Task SignInAsync(HttpContext httpContext, AuthResponse auth)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, auth.UserId.ToString()),
            new(ClaimTypes.Email, auth.Email),
            new(ClaimTypes.Name, auth.FullName),
            new(ClaimTypes.Role, auth.Role),
            new("phone_number", auth.PhoneNumber ?? string.Empty)
        };

        var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        var principal = new ClaimsPrincipal(identity);

        var props = new AuthenticationProperties
        {
            IsPersistent = true,
            ExpiresUtc = auth.ExpiresAt,
            AllowRefresh = false
        };

        var tokens = new List<AuthenticationToken>
        {
            new() { Name = "access_token", Value = auth.AccessToken },
            new() { Name = "expires_at", Value = auth.ExpiresAt.ToString("O") }
        };

        if (!string.IsNullOrWhiteSpace(auth.SignalRToken))
        {
            tokens.Add(new AuthenticationToken { Name = "signalr_token", Value = auth.SignalRToken });
        }

        props.StoreTokens(tokens);

        await httpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal, props);
    }

    public static async Task RefreshProfileClaimsAsync(HttpContext httpContext, UserProfileDto profile)
    {
        var authResult = await httpContext.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        var accessToken = authResult.Properties?.GetTokenValue("access_token");
        var signalRToken = authResult.Properties?.GetTokenValue("signalr_token");
        var expiresAtRaw = authResult.Properties?.GetTokenValue("expires_at");

        if (string.IsNullOrWhiteSpace(accessToken))
        {
            return;
        }

        var expiresAt = DateTimeOffset.TryParse(expiresAtRaw, out var parsed)
            ? parsed
            : DateTimeOffset.UtcNow.AddHours(12);

        await SignInAsync(httpContext, new AuthResponse(
            profile.UserId,
            profile.Email,
            profile.FullName,
            profile.PhoneNumber,
            profile.Role,
            accessToken,
            expiresAt,
            signalRToken));
    }

    public static Guid? GetCurrentUserId(this ClaimsPrincipal? principal)
    {
        var raw = principal?.FindFirstValue(ClaimTypes.NameIdentifier);
        return Guid.TryParse(raw, out var id) ? id : null;
    }
}
