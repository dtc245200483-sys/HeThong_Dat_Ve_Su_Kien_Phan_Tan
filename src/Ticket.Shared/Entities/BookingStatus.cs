namespace Ticket.Shared.Entities;

public enum BookingStatus
{
    Pending = 0,
    Confirmed = 1,
    Rejected = 2,
    Cancelled = 3,
    AwaitingPayment = 4,
    Expired = 5,
    RefundRequired = 6
}

public static class BookingStatusRules
{
    /// <summary>
    /// All active statuses that count toward per-user event purchase quota (including held awaiting-payment bookings).
    /// </summary>
    public static readonly BookingStatus[] QuotaBlocking =
    [
        BookingStatus.Pending,
        BookingStatus.AwaitingPayment,
        BookingStatus.Confirmed
    ];
}
