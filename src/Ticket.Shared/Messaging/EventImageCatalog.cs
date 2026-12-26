namespace Ticket.Shared.Messaging;

public sealed record EventImagePreset(string Url, string Label, string Category);

/// <summary>
/// Registry of locally bundled TicketGo event posters (2:1, 610x305) and safe URL fallback helpers.
/// </summary>
public static class EventImageCatalog
{
    public const string DefaultFallback = "/images/events/tg-01-beethoven.jpg";

    public static IReadOnlyList<EventImagePreset> DefaultPresets { get; } =
    [
        new("/images/events/tg-01-beethoven.jpg", "Hòa nhạc Your Beethoven - Piano Cổ điển", "Âm nhạc"),
        new("/images/events/tg-02-phu-quang.jpg", "Đêm nhạc Phú Quang - Điều Giản Dị", "Âm nhạc"),
        new("/images/events/tg-03-solpa-live.jpg", "Liveshow Ra Mắt Nhóm Nhạc SOLPA", "Concert"),
        new("/images/events/tg-04-van-mai-huong.jpg", "Lululola Show Đà Lạt - Văn Mai Hương", "Concert"),
        new("/images/events/tg-05-van-gogh-hanoi.jpg", "Triển lãm Van Gogh Timeless Hà Nội", "Triển lãm"),
        new("/images/events/tg-06-anh-tu-lyly.jpg", "Lululola Show Đà Lạt - Anh Tú & LyLy", "Âm nhạc"),
        new("/images/events/tg-07-lua-tuoi-20.jpg", "Live Concert Lửa Tuổi 20 - Hà Nội", "Concert"),
        new("/images/events/tg-08-dat-g-tam-dao.jpg", "Chillpark Tam Đảo - Đạt G", "Âm nhạc"),
        new("/images/events/tg-09-heritage-danang.jpg", "The Heritage Show Đà Nẵng", "Văn hóa nghệ thuật"),
        new("/images/events/tg-10-ky-uc-hoi-an.jpg", "Show Thực Cảnh Ký Ức Hội An", "Văn hóa nghệ thuật"),
        new("/images/events/tg-11-workshop-terrarium.jpg", "Workshop Terrarium 9X Garden", "Workshop"),
        new("/images/events/tg-12-tinh-hoa-bac-bo.jpg", "Show Thực Cảnh Tinh Hoa Bắc Bộ", "Văn hóa nghệ thuật"),
        new("/images/events/tg-13-a-o-show.jpg", "À Ố Show Nhà hát Thành phố", "Văn hóa nghệ thuật"),
        new("/images/events/tg-14-workshop-nenthom.jpg", "Workshop Nến Thơm & Sáp Thơm", "Workshop"),
        new("/images/events/tg-15-metashow-hcm.jpg", "Triển lãm Ánh sáng Metashow TP.HCM", "Triển lãm"),
        new("/images/events/tg-16-tet-van-loc.jpg", "Liveshow Tết Vạn Lộc 2027", "Concert"),
        new("/images/events/tg-17-ban-cung-hanoi.jpg", "Trải nghiệm Bắn cung Thể thao AFC", "Thể thao"),
        new("/images/events/tg-18-chao-show.jpg", "CHÀO Show Sài Gòn - Giang Sơn Cẩm Tú", "Văn hóa nghệ thuật"),
        new("/images/events/tg-19-tang-phuc-tamdao.jpg", "Chillpark Tam Đảo - Tăng Phúc", "Âm nhạc"),
        new("/images/events/tg-20-van-mieu-night.jpg", "Tour Đêm Văn Miếu - Tinh Hoa Đạo Học", "Triển lãm")
    ];

    public static string? NormalizeSafeUrl(string? imageUrl)
    {
        if (string.IsNullOrWhiteSpace(imageUrl))
        {
            return null;
        }

        var trimmed = imageUrl.Trim();
        if (trimmed.StartsWith('/') && !trimmed.StartsWith("//") && !trimmed.StartsWith("/\\"))
        {
            return trimmed;
        }

        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) &&
            (uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) ||
             uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase)))
        {
            return trimmed;
        }

        return null;
    }

    public static string ResolveFallbackUrl(string? imageUrl, string? category)
    {
        var safeUrl = NormalizeSafeUrl(imageUrl);
        if (safeUrl is not null)
        {
            return safeUrl;
        }

        if (string.IsNullOrWhiteSpace(category))
        {
            return DefaultFallback;
        }

        var normalized = category.Trim().ToLowerInvariant();
        if (normalized.Contains("concert"))
            return "/images/events/tg-07-lua-tuoi-20.jpg";
        if (normalized.Contains("âm nhạc") || normalized.Contains("music") || normalized.Contains("jazz"))
            return "/images/events/tg-01-beethoven.jpg";
        if (normalized.Contains("văn hóa") || normalized.Contains("nghệ thuật") || normalized.Contains("show"))
            return "/images/events/tg-10-ky-uc-hoi-an.jpg";
        if (normalized.Contains("workshop"))
            return "/images/events/tg-11-workshop-terrarium.jpg";
        if (normalized.Contains("triển lãm") || normalized.Contains("expo") || normalized.Contains("bảo tàng"))
            return "/images/events/tg-05-van-gogh-hanoi.jpg";
        if (normalized.Contains("thể thao") || normalized.Contains("bắn cung") || normalized.Contains("sport"))
            return "/images/events/tg-17-ban-cung-hanoi.jpg";

        return DefaultFallback;
    }
}
