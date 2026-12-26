using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Ticket.Shared.DTOs;
using Ticket.Shared.Entities;
using Ticket.Shared.Messaging;

namespace Ticket.Api.Auth;

public sealed class JwtOptions
{
    public const string SectionName = "Jwt";

    public string Key { get; set; } = string.Empty;
    public string Issuer { get; set; } = "Ticket.Api";
    public string Audience { get; set; } = "Ticket.Client";
    public int ExpiryMinutes { get; set; } = 720;
}

public sealed class AuthSecurityOptions
{
    public const string SectionName = "Auth";

    public bool ExposeDemoResetToken { get; set; }
}

public sealed class JwtTokenService(IOptions<JwtOptions> options)
{
    public AuthResponse CreateAuthResponse(User user, string role)
    {
        var opts = options.Value;
        var keyBytes = Encoding.UTF8.GetBytes(opts.Key);
        if (keyBytes.Length < 32)
        {
            throw new InvalidOperationException("Jwt:Key must be at least 32 bytes long.");
        }

        var now = DateTimeOffset.UtcNow;
        var expiresAt = now.AddMinutes(Math.Clamp(opts.ExpiryMinutes, 5, 1440));
        var normalizedRole = string.Equals(role, UserRoles.Admin, StringComparison.OrdinalIgnoreCase)
            ? UserRoles.Admin
            : UserRoles.Customer;

        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(JwtRegisteredClaimNames.Email, user.Email ?? string.Empty),
            new(ClaimTypes.Email, user.Email ?? string.Empty),
            new(ClaimTypes.Name, user.FullName),
            new(ClaimTypes.Role, normalizedRole),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
            new("security_stamp", user.SecurityStamp ?? string.Empty)
        };

        var credentials = new SigningCredentials(
            new SymmetricSecurityKey(keyBytes),
            SecurityAlgorithms.HmacSha256);

        var apiClaims = new List<Claim>(claims)
        {
            new("token_use", "api")
        };

        var token = new JwtSecurityToken(
            issuer: opts.Issuer,
            audience: opts.Audience,
            claims: apiClaims,
            notBefore: now.UtcDateTime,
            expires: expiresAt.UtcDateTime,
            signingCredentials: credentials);

        var signalRClaims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(ClaimTypes.Role, normalizedRole),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
            new("security_stamp", user.SecurityStamp ?? string.Empty),
            new("token_use", "signalr")
        };

        var signalRExpires = now.AddMinutes(Math.Min(60, Math.Clamp(opts.ExpiryMinutes, 5, 1440)));
        var signalRJwt = new JwtSecurityToken(
            issuer: opts.Issuer,
            audience: opts.Audience,
            claims: signalRClaims,
            notBefore: now.UtcDateTime,
            expires: signalRExpires.UtcDateTime,
            signingCredentials: credentials);

        var jwt = new JwtSecurityTokenHandler().WriteToken(token);
        var signalRToken = new JwtSecurityTokenHandler().WriteToken(signalRJwt);

        return new AuthResponse(
            UserId: user.Id,
            Email: user.Email ?? string.Empty,
            FullName: user.FullName,
            PhoneNumber: user.PhoneNumber ?? string.Empty,
            Role: normalizedRole,
            AccessToken: jwt,
            ExpiresAt: expiresAt,
            SignalRToken: signalRToken);
    }
}

public static class AuthClaimsExtensions
{
    public static Guid? GetUserId(this ClaimsPrincipal user)
    {
        var raw = user.FindFirstValue(ClaimTypes.NameIdentifier)
                  ?? user.FindFirstValue(JwtRegisteredClaimNames.Sub);
        return Guid.TryParse(raw, out var id) ? id : null;
    }

    public static bool IsAdmin(this ClaimsPrincipal user) =>
        user.IsInRole(UserRoles.Admin);
}
