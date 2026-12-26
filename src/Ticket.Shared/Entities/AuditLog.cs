using System.ComponentModel.DataAnnotations;

namespace Ticket.Shared.Entities;

/// <summary>
/// Immutable audit trail entry recorded asynchronously by Audit.Worker via Pub/Sub.
/// </summary>
public class AuditLog
{
    public Guid Id { get; set; }

    [MaxLength(64)]
    public string Action { get; set; } = string.Empty;

    public Guid BookingId { get; set; }

    public Guid EventId { get; set; }

    public Guid UserId { get; set; }

    public int Quantity { get; set; }

    [MaxLength(500)]
    public string Detail { get; set; } = string.Empty;

    [MaxLength(64)]
    public string CorrelationId { get; set; } = string.Empty;

    public DateTimeOffset OccurredAt { get; set; } = DateTimeOffset.UtcNow;
}
