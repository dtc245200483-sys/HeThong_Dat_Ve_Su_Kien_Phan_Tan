using Ticket.Shared.Entities;

namespace Ticket.Shared.Messaging;

public static class TicketPassFactory
{
    public static List<TicketPass> CreateForBooking(
        Guid bookingId,
        Guid eventId,
        Guid userId,
        int quantity,
        DateTimeOffset issuedAt)
    {
        var count = Math.Max(0, quantity);
        var passes = new List<TicketPass>(count);
        for (var i = 1; i <= count; i++)
        {
            passes.Add(new TicketPass
            {
                Id = Guid.NewGuid(),
                BookingId = bookingId,
                EventId = eventId,
                UserId = userId,
                TicketIndex = i,
                TicketCode = QrCodeHelper.GenerateTicketCode(),
                IssuedAt = issuedAt
            });
        }

        return passes;
    }
}
