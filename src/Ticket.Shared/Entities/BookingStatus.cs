namespace Ticket.Shared.Entities;

public enum BookingStatus
{
    Pending = 0,
    Confirmed = 1,
    Rejected = 2,
    Cancelled = 3
}

public static class BookingStatusRules
{
    /// <summary>
    /// All active statuses that count toward per-user event purchase quota.
    /// </summary>
    public static readonly BookingStatus[] QuotaBlocking =
    [
        BookingStatus.Pending,
        BookingStatus.Confirmed
    ];
}
