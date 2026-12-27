using System.Globalization;

namespace Ticket.Client.Services;

public static class UiFormatters
{
    private static readonly CultureInfo ViCulture = CultureInfo.GetCultureInfo("vi-VN");
    public static string GetStatusBadgeClass(string status) => status switch
    {
        "Pending" => "et-status-pill et-status-pending",
        "Confirmed" => "et-status-pill et-status-confirmed",
        "Rejected" => "et-status-pill et-status-rejected",
        "Cancelled" => "et-status-pill et-status-cancelled",
        _ => "et-status-pill et-status-cancelled"
    };

    public static string GetStatusShortLabel(string status) => status switch
    {
        "Pending" => "Đang chờ xử lý",
        "Confirmed" => "Đã xác nhận",
        "Rejected" => "Bị từ chối",
        "Cancelled" => "Đã hủy",
        _ => status
    };

    public static string GetStatusLabel(string status) => status switch
    {
        "Pending" => "Đang chờ xử lý",
        "Confirmed" => "Đã xác nhận & Cấp vé",
        "Rejected" => "Bị từ chối",
        "Cancelled" => "Đã hủy",
        _ => status
    };

    public static string GetCategoryThemeClass(string? category)
    {
        if (string.IsNullOrWhiteSpace(category))
        {
            return "et-cat-default";
        }

        var normalized = category.Trim().ToLowerInvariant();
        if (normalized.Contains("công nghệ") || normalized.Contains("tech"))
            return "et-cat-tech";
        if (normalized.Contains("âm nhạc") || normalized.Contains("music"))
            return "et-cat-music";
        if (normalized.Contains("workshop"))
            return "et-cat-workshop";
        if (normalized.Contains("concert"))
            return "et-cat-concert";
        if (normalized.Contains("triển lãm") || normalized.Contains("expo"))
            return "et-cat-expo";

        return "et-cat-default";
    }

    public static string FormatPrice(decimal price) =>
        price <= 0 ? "Miễn phí" : $"{price.ToString("N0", ViCulture)} đ";

    public static string FormatVnd(decimal amount) =>
        $"{amount.ToString("N0", ViCulture)} đ";

    public static string GetWalletTxTypeLabel(string type) => type switch
    {
        "TopUp" => "Nạp tiền ví",
        "Purchase" => "Thanh toán vé",
        "Refund" => "Hoàn tiền hủy vé",
        _ => type
    };

    public static string GetWalletTxBadgeClass(string type) => type switch
    {
        "TopUp" => "et-status-pill et-status-confirmed",
        "Purchase" => "et-status-pill et-status-rejected",
        "Refund" => "et-status-pill et-status-awaiting",
        _ => "et-status-pill et-status-cancelled"
    };

    public static string GetTopUpStatusLabel(string status) => status switch
    {
        "Pending" => "Chờ xác nhận",
        "Completed" => "Đã cộng tiền",
        "Cancelled" => "Đã hủy",
        _ => status
    };

    public static string GetTopUpStatusBadgeClass(string status) => status switch
    {
        "Completed" => "et-status-pill et-status-confirmed",
        "Pending" => "et-status-pill et-status-pending",
        _ => "et-status-pill et-status-cancelled"
    };

    public static string ShortId(string? value, int length = 12)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "—";
        var trimmed = value.Trim();
        return trimmed.Length <= length ? trimmed : $"{trimmed[..length]}…";
    }

    public static string GetAuditActionBadgeClass(string action) => action switch
    {
        "BookingConfirmed" => "et-status-pill et-status-confirmed",
        "BookingRejected" => "et-status-pill et-status-rejected",
        "BookingCancelled" => "et-status-pill et-status-cancelled",
        _ => "et-status-pill et-status-pending"
    };

    public static string GetAuditActionLabel(string action) => action switch
    {
        "BookingConfirmed" => "Xác nhận vé",
        "BookingRejected" => "Từ chối vé",
        "BookingCancelled" => "Hủy & hoàn vé",
        _ => action
    };

    public static bool IsDismissibleBooking(Ticket.Shared.DTOs.BookingDetailDto booking)
    {
        if (booking.Status is "Rejected" or "Cancelled")
        {
            return true;
        }

        if (booking.Status == "Confirmed")
        {
            var eventEnded = booking.EventDate != default && booking.EventDate < DateTimeOffset.UtcNow;
            var allPassesUsed = booking.Tickets is { Count: > 0 } &&
                                booking.Tickets.All(p => p.CheckedInAt.HasValue || p.IsVoided);
            return eventEnded || allPassesUsed;
        }

        return false;
    }

    public static string ResolveEventImageUrl(string? imageUrl, string? category) =>
        Ticket.Shared.Messaging.EventImageCatalog.ResolveFallbackUrl(imageUrl, category);

    public static DateTimeOffset ToVietnamTime(DateTimeOffset value) =>
        value.ToOffset(TimeSpan.FromHours(7));

    public sealed record EventStatusPresentation(
        bool IsClosed,
        bool IsSoldOut,
        int RatioPercent,
        string BadgeClass,
        string BadgeText,
        string BarColor);

    public static EventStatusPresentation GetEventStatusPresentation(
        bool isOpen,
        int availableTickets,
        int totalTickets,
        bool isDetailsPage = false)
    {
        var isClosed = !isOpen;
        var isSoldOut = availableTickets <= 0;
        var isLowStock = isOpen && availableTickets > 0 && availableTickets <= 3;
        var ratio = totalTickets > 0 ? (int)Math.Round(availableTickets * 100.0 / totalTickets) : 0;

        var badgeClass = isClosed
            ? "et-status-cancelled"
            : isSoldOut
                ? "et-status-rejected"
                : isLowStock
                    ? "et-status-pending"
                    : "et-status-confirmed";

        var badgeText = isClosed
            ? "Tạm đóng bán"
            : isSoldOut
                ? "Đã hết vé"
                : isLowStock
                    ? (isDetailsPage ? $"Chỉ còn {availableTickets} vé cuối" : $"Chỉ còn {availableTickets} vé")
                    : (isDetailsPage ? $"Còn {availableTickets} / {totalTickets} vé" : $"Còn {availableTickets}/{totalTickets} vé");

        var barColor = isClosed ? "#64748b" : isSoldOut ? "#dc2626" : isLowStock ? "#d97706" : "#16a34a";
        return new EventStatusPresentation(isClosed, isSoldOut, ratio, badgeClass, badgeText, barColor);
    }
}
