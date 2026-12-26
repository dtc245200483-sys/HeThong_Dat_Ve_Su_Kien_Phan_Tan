using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Ticket.Shared.Data;

/// <summary>
/// Design-time factory for generating EF Core SQL Server migrations without booting the API host.
/// </summary>
public sealed class TicketingDbContextFactory : IDesignTimeDbContextFactory<TicketingDbContext>
{
    public TicketingDbContext CreateDbContext(string[] args)
    {
        var optionsBuilder = new DbContextOptionsBuilder<TicketingDbContext>();
        optionsBuilder.UseSqlServer("Server=localhost,1433;Database=TicketingDb;Trusted_Connection=True;TrustServerCertificate=True;");
        return new TicketingDbContext(optionsBuilder.Options);
    }
}
