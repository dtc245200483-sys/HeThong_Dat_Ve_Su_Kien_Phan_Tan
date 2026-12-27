using Ticket.Shared.DTOs;
using Ticket.Shared.Entities;
using Ticket.Shared.Messaging;

namespace Ticket.Api.Mapping;

public static class DtoMappings
{
    public static EventSummaryDto ToSummaryDto(this Event ev) =>
        new(
            ev.Id,
            ev.Title,
            ev.Venue,
            ev.EventDate,
            ev.Category,
            ev.TotalTickets,
            ev.AvailableTickets,
            ev.Price,
            EventImageCatalog.ResolveFallbackUrl(ev.ImageUrl, ev.Category),
            ev.IsOpen,
            ev.MaxTicketsPerUser
        );

    public static EventDetailDto ToDetailDto(this Event ev) =>
        new(
            ev.Id,
            ev.Title,
            ev.Venue,
            ev.EventDate,
            ev.Category,
            ev.Description,
            ev.TotalTickets,
            ev.AvailableTickets,
            ev.Price,
            ev.CreatedAt,
            EventImageCatalog.ResolveFallbackUrl(ev.ImageUrl, ev.Category),
            ev.IsOpen,
            ev.MaxTicketsPerUser
        );

    public static UserSummaryDto ToSummaryDto(this User user) =>
        new(
            user.Id,
            user.FullName,
            user.Email ?? string.Empty,
            user.PhoneNumber ?? string.Empty,
            user.WalletBalance
        );

    public static AdminUserDto ToAdminUserDto(this User user, string role, int bookingsCount) =>
        new(
            user.Id,
            user.FullName,
            user.Email ?? string.Empty,
            user.PhoneNumber ?? string.Empty,
            role,
            user.LockoutEnd.HasValue && user.LockoutEnd.Value > DateTimeOffset.UtcNow,
            user.LockoutEnd,
            bookingsCount,
            user.CreatedAt,
            user.WalletBalance
        );

    public static TicketPassDto ToDto(this TicketPass pass, bool includeQrSvg = true) =>
        new(
            pass.Id,
            pass.TicketIndex,
            pass.TicketCode,
            pass.IssuedAt,
            pass.CheckedInAt,
            pass.IsVoided,
            includeQrSvg ? QrCodeHelper.BuildQrSvgDataUri(pass.TicketCode, pixelsPerModule: 5) : string.Empty
        );

    public static BookingDetailDto ToDetailDto(
        this Booking booking,
        bool includeQrDetails = true)
    {
        var effectiveTotal = booking.TotalAmount > 0m
            ? booking.TotalAmount
            : Math.Max(0m, (booking.Event?.Price ?? 0m) * booking.Quantity);

        var tickets = booking.TicketPasses?
            .OrderBy(p => p.TicketIndex)
            .Select(p => p.ToDto(includeQrDetails))
            .ToList();

        return new BookingDetailDto(
            booking.Id,
            booking.EventId,
            booking.Event?.Title ?? string.Empty,
            booking.Event?.Venue ?? string.Empty,
            booking.Event?.EventDate ?? DateTimeOffset.MinValue,
            booking.UserId,
            booking.User?.FullName ?? string.Empty,
            booking.User?.Email ?? string.Empty,
            booking.Quantity,
            booking.Status.ToString(),
            booking.RejectionReason,
            booking.CorrelationId,
            booking.RequestedAt,
            booking.ProcessedAt,
            booking.CancelledAt,
            effectiveTotal,
            booking.PaidAt,
            tickets,
            EventImageCatalog.ResolveFallbackUrl(booking.Event?.ImageUrl, booking.Event?.Category),
            booking.Event?.Category,
            booking.HiddenByUserAt
        );
    }
}
