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
        "Pending" => "Đang xử lý",
        "Confirmed" => "Đã xác nhận",
        "Rejected" => "Bị từ chối",
        "Cancelled" => "Đã hủy",
        _ => status
    };

    public static string GetStatusLabel(string status) => status switch
    {
        "Pending" => "Đang chờ xử lý",
        "Confirmed" => "Đã xác nhận",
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

    public static string ResolveEventImageUrl(string? imageUrl, string? category) =>
        Ticket.Shared.Messaging.EventImageCatalog.ResolveFallbackUrl(imageUrl, category);
}
