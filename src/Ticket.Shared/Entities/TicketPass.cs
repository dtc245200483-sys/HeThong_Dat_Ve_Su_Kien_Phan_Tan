using System.ComponentModel.DataAnnotations;

namespace Ticket.Shared.Entities;

public class TicketPass
{
    public Guid Id { get; set; }

    public Guid BookingId { get; set; }

    public Guid EventId { get; set; }

    public Guid UserId { get; set; }

    public int TicketIndex { get; set; }

    [MaxLength(32)]
    public string TicketCode { get; set; } = string.Empty;

    public DateTimeOffset IssuedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? CheckedInAt { get; set; }

    public Guid? CheckedInByUserId { get; set; }

    public bool IsVoided { get; set; }

    public Booking? Booking { get; set; }

    public Event? Event { get; set; }
}
