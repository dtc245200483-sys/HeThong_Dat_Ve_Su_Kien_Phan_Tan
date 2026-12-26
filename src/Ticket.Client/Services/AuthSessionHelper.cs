using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Ticket.Shared.DTOs;

namespace Ticket.Client.Services;

public static class AuthSessionHelper
{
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

        props.StoreTokens([
            new AuthenticationToken { Name = "access_token", Value = auth.AccessToken },
            new AuthenticationToken { Name = "expires_at", Value = auth.ExpiresAt.ToString("O") }
        ]);

        await httpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal, props);
    }

    public static async Task RefreshProfileClaimsAsync(HttpContext httpContext, UserProfileDto profile)
    {
        var authResult = await httpContext.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        var accessToken = authResult.Properties?.GetTokenValue("access_token");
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
            expiresAt));
    }

    public static Guid? GetCurrentUserId(this ClaimsPrincipal? principal)
    {
        var raw = principal?.FindFirstValue(ClaimTypes.NameIdentifier);
        return Guid.TryParse(raw, out var id) ? id : null;
    }
}
