namespace Ticket.Shared.Messaging;

public static class UserRoles
{
    public const string Admin = "Admin";
    public const string Customer = "Customer";
}

public sealed class SeedOptions
{
    public const string SectionName = "Seed";

    public string DemoPassword { get; set; } = string.Empty;
    public string AdminPassword { get; set; } = string.Empty;
}
