namespace Ticket.Shared.DTOs;

public record RegisterRequest(
    string FullName,
    string Email,
    string PhoneNumber,
    string Password
);

public record LoginRequest(
    string Email,
    string Password
);

public record AuthResponse(
    Guid UserId,
    string Email,
    string FullName,
    string PhoneNumber,
    string Role,
    string AccessToken,
    DateTimeOffset ExpiresAt,
    string? SignalRToken = null
);

public record ForgotPasswordRequest(string Email);

public record ForgotPasswordResponse(
    string Message,
    string? DemoResetToken = null
);

public record ResetPasswordRequest(
    string Email,
    string Token,
    string NewPassword
);

public record UserProfileDto(
    Guid UserId,
    string FullName,
    string Email,
    string PhoneNumber,
    string Role
);

public record UpdateProfileRequest(
    string FullName,
    string PhoneNumber
);

public record ChangePasswordRequest(
    string CurrentPassword,
    string NewPassword
);
