using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Ticket.Api.Auth;
using Ticket.Shared.DTOs;
using Ticket.Shared.Entities;
using Ticket.Shared.Messaging;

namespace Ticket.Api.Endpoints;

public static class AuthEndpoints
{
    private static readonly EmailAddressAttribute EmailValidator = new();

    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/auth").WithTags("Auth");

        group.MapPost("/register", async (
            RegisterRequest req,
            UserManager<User> userManager,
            RoleManager<IdentityRole<Guid>> roleManager,
            JwtTokenService tokenService) =>
        {
            var fullName = (req.FullName ?? string.Empty).Trim();
            var email = (req.Email ?? string.Empty).Trim().ToLowerInvariant();
            var phone = (req.PhoneNumber ?? string.Empty).Trim();

            if (string.IsNullOrWhiteSpace(fullName) || fullName.Length > 150)
            {
                return Results.BadRequest(new { error = "Họ tên không được để trống và tối đa 150 ký tự." });
            }

            if (string.IsNullOrWhiteSpace(email) || email.Length > 256 || !EmailValidator.IsValid(email))
            {
                return Results.BadRequest(new { error = "Địa chỉ email không hợp lệ." });
            }

            if (!PhoneNumberValidator.IsValidOptional(phone))
            {
                return Results.BadRequest(new { error = PhoneNumberValidator.ErrorMessage });
            }

            if (string.IsNullOrWhiteSpace(req.Password) || req.Password.Length < 6)
            {
                return Results.BadRequest(new { error = "Mật khẩu phải có ít nhất 6 ký tự." });
            }

            var existing = await userManager.FindByEmailAsync(email);
            if (existing is not null)
            {
                return Results.Conflict(new { error = "Email này đã được đăng ký tài khoản." });
            }

            if (!await roleManager.RoleExistsAsync(UserRoles.Customer))
            {
                await roleManager.CreateAsync(new IdentityRole<Guid>(UserRoles.Customer));
            }

            var user = new User
            {
                Id = Guid.NewGuid(),
                FullName = fullName,
                Email = email,
                UserName = email,
                PhoneNumber = phone,
                EmailConfirmed = true,
                LockoutEnabled = true,
                CreatedAt = DateTimeOffset.UtcNow
            };

            IdentityResult createResult;
            try
            {
                createResult = await userManager.CreateAsync(user, req.Password);
            }
            catch (DbUpdateException)
            {
                return Results.Conflict(new { error = "Email này đã được đăng ký tài khoản." });
            }

            if (!createResult.Succeeded)
            {
                var detail = string.Join("; ", createResult.Errors.Select(e => e.Description));
                return Results.BadRequest(new { error = detail });
            }

            await userManager.AddToRoleAsync(user, UserRoles.Customer);
            var auth = tokenService.CreateAuthResponse(user, UserRoles.Customer);
            return Results.Created($"/auth/me", auth);
        })
        .AllowAnonymous()
        .WithName("Register")
        .WithSummary("Đăng ký tài khoản khách hàng mới")
        .Produces<AuthResponse>(StatusCodes.Status201Created)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status409Conflict);

        group.MapPost("/login", async (
            LoginRequest req,
            UserManager<User> userManager,
            JwtTokenService tokenService) =>
        {
            var email = (req.Email ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(email) || string.IsNullOrEmpty(req.Password))
            {
                return Results.BadRequest(new { error = "Vui lòng nhập đầy đủ email và mật khẩu." });
            }

            var user = await userManager.FindByEmailAsync(email);
            if (user is null)
            {
                return Results.Json(new { error = "Email hoặc mật khẩu không chính xác." }, statusCode: StatusCodes.Status401Unauthorized);
            }

            if (await userManager.IsLockedOutAsync(user))
            {
                return Results.Json(
                    new { error = "Tài khoản đang bị khóa. Vui lòng liên hệ quản trị viên." },
                    statusCode: StatusCodes.Status403Forbidden);
            }

            var validPassword = await userManager.CheckPasswordAsync(user, req.Password);
            if (!validPassword)
            {
                await userManager.AccessFailedAsync(user);
                if (await userManager.IsLockedOutAsync(user))
                {
                    return Results.Json(
                        new { error = "Tài khoản đã bị tạm khóa do nhập sai mật khẩu quá nhiều lần." },
                        statusCode: StatusCodes.Status403Forbidden);
                }

                return Results.Json(new { error = "Email hoặc mật khẩu không chính xác." }, statusCode: StatusCodes.Status401Unauthorized);
            }

            await userManager.ResetAccessFailedCountAsync(user);
            var roles = await userManager.GetRolesAsync(user);
            var role = roles.Contains(UserRoles.Admin, StringComparer.OrdinalIgnoreCase)
                ? UserRoles.Admin
                : UserRoles.Customer;

            return Results.Ok(tokenService.CreateAuthResponse(user, role));
        })
        .AllowAnonymous()
        .WithName("Login")
        .WithSummary("Đăng nhập bằng email và mật khẩu để nhận JWT")
        .Produces<AuthResponse>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status403Forbidden);

        group.MapPost("/forgot-password", async (
            ForgotPasswordRequest req,
            UserManager<User> userManager,
            IHostEnvironment env,
            IOptions<AuthSecurityOptions> authOptions) =>
        {
            const string genericMsg = "Nếu email tồn tại trong hệ thống, mã đặt lại mật khẩu đã được tạo.";
            var email = (req.Email ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(email))
            {
                return Results.BadRequest(new { error = "Vui lòng nhập email." });
            }

            string? exposedToken = null;
            var user = await userManager.FindByEmailAsync(email);
            if (user is not null && !await userManager.IsLockedOutAsync(user))
            {
                var token = await userManager.GeneratePasswordResetTokenAsync(user);
                var isAdmin = await userManager.IsInRoleAsync(user, UserRoles.Admin);
                if (!isAdmin && (env.IsDevelopment() || env.IsEnvironment("Testing")))
                {
                    exposedToken = token;
                }
            }

            return Results.Ok(new ForgotPasswordResponse(genericMsg, exposedToken));
        })
        .AllowAnonymous()
        .WithName("ForgotPassword")
        .WithSummary("Tạo yêu cầu đặt lại mật khẩu")
        .Produces<ForgotPasswordResponse>(StatusCodes.Status200OK);

        group.MapPost("/reset-password", async (
            ResetPasswordRequest req,
            UserManager<User> userManager) =>
        {
            var email = (req.Email ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(req.Token) || string.IsNullOrWhiteSpace(req.NewPassword))
            {
                return Results.BadRequest(new { error = "Vui lòng nhập đầy đủ email, mã xác thực và mật khẩu mới." });
            }

            if (req.NewPassword.Length < 6)
            {
                return Results.BadRequest(new { error = "Mật khẩu mới phải có ít nhất 6 ký tự." });
            }

            var user = await userManager.FindByEmailAsync(email);
            if (user is null)
            {
                return Results.BadRequest(new { error = "Mã đặt lại mật khẩu không hợp lệ hoặc đã hết hạn." });
            }

            var result = await userManager.ResetPasswordAsync(user, req.Token.Trim(), req.NewPassword);
            if (!result.Succeeded)
            {
                return Results.BadRequest(new { error = "Mã đặt lại mật khẩu không hợp lệ hoặc mật khẩu mới không đạt chuẩn." });
            }

            return Results.Ok(new { message = "Đã đặt lại mật khẩu thành công. Bạn có thể đăng nhập bằng mật khẩu mới." });
        })
        .AllowAnonymous()
        .WithName("ResetPassword")
        .WithSummary("Đặt lại mật khẩu mới bằng token")
        .Produces(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest);

        group.MapGet("/me", async (
            HttpContext http,
            UserManager<User> userManager) =>
        {
            var userId = http.User.GetUserId();
            if (!userId.HasValue)
            {
                return Results.Unauthorized();
            }

            var user = await userManager.FindByIdAsync(userId.Value.ToString());
            if (user is null)
            {
                return Results.Unauthorized();
            }

            var roles = await userManager.GetRolesAsync(user);
            var role = roles.Contains(UserRoles.Admin, StringComparer.OrdinalIgnoreCase)
                ? UserRoles.Admin
                : UserRoles.Customer;

            return Results.Ok(new UserProfileDto(
                user.Id,
                user.FullName,
                user.Email ?? string.Empty,
                user.PhoneNumber ?? string.Empty,
                role));
        })
        .RequireAuthorization()
        .WithName("GetCurrentProfile")
        .WithSummary("Lấy thông tin tài khoản đang đăng nhập")
        .Produces<UserProfileDto>(StatusCodes.Status200OK);

        group.MapPut("/me", async (
            UpdateProfileRequest req,
            HttpContext http,
            UserManager<User> userManager) =>
        {
            var userId = http.User.GetUserId();
            if (!userId.HasValue)
            {
                return Results.Unauthorized();
            }

            var fullName = (req.FullName ?? string.Empty).Trim();
            var phone = (req.PhoneNumber ?? string.Empty).Trim();

            if (string.IsNullOrWhiteSpace(fullName) || fullName.Length > 150)
            {
                return Results.BadRequest(new { error = "Họ tên không được để trống và tối đa 150 ký tự." });
            }

            if (!PhoneNumberValidator.IsValidOptional(phone))
            {
                return Results.BadRequest(new { error = PhoneNumberValidator.ErrorMessage });
            }

            var user = await userManager.FindByIdAsync(userId.Value.ToString());
            if (user is null)
            {
                return Results.Unauthorized();
            }

            user.FullName = fullName;
            user.PhoneNumber = phone;
            var res = await userManager.UpdateAsync(user);
            if (!res.Succeeded)
            {
                return Results.BadRequest(new { error = string.Join("; ", res.Errors.Select(e => e.Description)) });
            }

            var roles = await userManager.GetRolesAsync(user);
            var role = roles.Contains(UserRoles.Admin, StringComparer.OrdinalIgnoreCase)
                ? UserRoles.Admin
                : UserRoles.Customer;

            return Results.Ok(new UserProfileDto(
                user.Id,
                user.FullName,
                user.Email ?? string.Empty,
                user.PhoneNumber ?? string.Empty,
                role));
        })
        .RequireAuthorization()
        .WithName("UpdateCurrentProfile")
        .WithSummary("Cập nhật thông tin cá nhân")
        .Produces<UserProfileDto>(StatusCodes.Status200OK);

        group.MapPost("/change-password", async (
            ChangePasswordRequest req,
            HttpContext http,
            UserManager<User> userManager) =>
        {
            var userId = http.User.GetUserId();
            if (!userId.HasValue)
            {
                return Results.Unauthorized();
            }

            if (string.IsNullOrEmpty(req.CurrentPassword) || string.IsNullOrWhiteSpace(req.NewPassword) || req.NewPassword.Length < 6)
            {
                return Results.BadRequest(new { error = "Mật khẩu mới phải có ít nhất 6 ký tự." });
            }

            var user = await userManager.FindByIdAsync(userId.Value.ToString());
            if (user is null)
            {
                return Results.Unauthorized();
            }

            var res = await userManager.ChangePasswordAsync(user, req.CurrentPassword, req.NewPassword);
            if (!res.Succeeded)
            {
                return Results.BadRequest(new { error = "Mật khẩu hiện tại không đúng hoặc mật khẩu mới không hợp lệ." });
            }

            return Results.Ok(new { message = "Đã đổi mật khẩu thành công." });
        })
        .RequireAuthorization()
        .WithName("ChangePassword")
        .WithSummary("Đổi mật khẩu tài khoản")
        .Produces(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest);

        return app;
    }
}
