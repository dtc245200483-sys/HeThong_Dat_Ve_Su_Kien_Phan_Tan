namespace Ticket.Shared.DTOs;

public record UserSummaryDto(
    Guid Id,
    string FullName,
    string Email,
    string PhoneNumber
);

public record AdminUserDto(
    Guid Id,
    string FullName,
    string Email,
    string PhoneNumber,
    string Role,
    bool IsLocked,
    DateTimeOffset? LockoutEnd,
    int BookingsCount,
    DateTimeOffset CreatedAt
);

public record UpdateUserRoleRequest(string Role);
