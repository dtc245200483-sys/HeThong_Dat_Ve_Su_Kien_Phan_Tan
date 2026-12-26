using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Ticket.Shared.Data;

namespace Audit.Worker.Services;

public class AuditHealthState
{
    private volatile bool _rabbitConnected;
    private volatile string? _lastError;

    public bool IsRabbitConnected => _rabbitConnected;
    public string? LastError => _lastError;

    public void MarkConnected()
    {
        _rabbitConnected = true;
        _lastError = null;
    }

    public void MarkDisconnected(string? reason)
    {
        _rabbitConnected = false;
        _lastError = reason;
    }
}

public class AuditWorkerHealthCheck(
    IServiceScopeFactory scopeFactory,
    AuditHealthState healthState) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            var canConnectDb = await db.Database.CanConnectAsync(cancellationToken);

            if (!canConnectDb)
            {
                return HealthCheckResult.Unhealthy("Cannot connect to SQL Server.");
            }

            if (!healthState.IsRabbitConnected)
            {
                return HealthCheckResult.Unhealthy(
                    $"RabbitMQ audit consumer disconnected ({healthState.LastError ?? "initializing"}).");
            }

            return HealthCheckResult.Healthy("SQL Server and RabbitMQ audit consumer healthy.");
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy("Audit health check threw an exception.", ex);
        }
    }
}

public class AuditHeartbeatHealthCheckPublisher(
    IOptions<AuditWorkerOptions> workerOptions,
    ILogger<AuditHeartbeatHealthCheckPublisher> logger) : IHealthCheckPublisher
{
    private readonly string _healthFilePath = workerOptions.Value.ResolveHealthFilePath();

    public Task PublishAsync(HealthReport report, CancellationToken cancellationToken)
    {
        try
        {
            if (report.Status == HealthStatus.Healthy)
            {
                var directory = Path.GetDirectoryName(_healthFilePath);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                File.WriteAllText(_healthFilePath, DateTimeOffset.UtcNow.ToString("O"));
            }
            else if (File.Exists(_healthFilePath))
            {
                File.Delete(_healthFilePath);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed updating audit worker health heartbeat file at {Path}.", _healthFilePath);
        }

        return Task.CompletedTask;
    }
}
