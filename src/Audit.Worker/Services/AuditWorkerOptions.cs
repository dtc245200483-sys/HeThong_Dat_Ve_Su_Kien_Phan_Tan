namespace Audit.Worker.Services;

public class AuditWorkerOptions
{
    public const string SectionName = "AuditWorker";

    public int MaxRetries { get; set; } = 3;
    public string? HealthFilePath { get; set; }

    public string ResolveHealthFilePath() =>
        string.IsNullOrWhiteSpace(HealthFilePath)
            ? Path.Combine(Path.GetTempPath(), "audit-worker-health")
            : HealthFilePath;
}
