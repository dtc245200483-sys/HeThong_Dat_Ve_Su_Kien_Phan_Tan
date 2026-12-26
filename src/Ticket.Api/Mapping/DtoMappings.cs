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
            user.PhoneNumber ?? string.Empty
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
            user.CreatedAt
        );

    public static BookingDetailDto ToDetailDto(this Booking booking) =>
        new(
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
            booking.CancelledAt
        );
}
