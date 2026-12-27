namespace Ticket.Shared.DTOs;

public record CreateTopUpRequest(decimal Amount);

public record WalletTopUpDto(
    Guid Id,
    Guid UserId,
    string TopUpCode,
    decimal Amount,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt,
    bool IsDemoMode,
    string BankShortName,
    string AccountNumber,
    string AccountName,
    string QrSvgDataUri,
    string TransferNote
);

public record SimulateTopUpResponse(
    WalletTopUpDto TopUp,
    decimal WalletBalance,
    bool AlreadyProcessed,
    string Message
);

public record WalletTransactionDto(
    Guid Id,
    Guid UserId,
    string UserFullName,
    string UserEmail,
    Guid? BookingId,
    string? TopUpCode,
    string Type,
    decimal Amount,
    decimal BalanceBefore,
    decimal BalanceAfter,
    string Description,
    DateTimeOffset CreatedAt
);

public record WalletOverviewDto(
    Guid UserId,
    string FullName,
    string Email,
    decimal Balance,
    bool IsDemoTopUpEnabled,
    List<WalletTopUpDto> TopUps,
    List<WalletTransactionDto> Transactions
);

public record AdminWalletUserDto(
    Guid UserId,
    string FullName,
    string Email,
    string PhoneNumber,
    string Role,
    decimal WalletBalance,
    decimal TotalTopUp,
    decimal TotalSpent,
    decimal TotalRefunded,
    DateTimeOffset CreatedAt
);
