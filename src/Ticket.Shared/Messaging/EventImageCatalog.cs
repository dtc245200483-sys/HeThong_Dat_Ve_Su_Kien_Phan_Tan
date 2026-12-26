namespace Ticket.Shared.Messaging;

public sealed record EventImagePreset(string Url, string Label, string Category);

/// <summary>
/// Registry of locally bundled TicketGo and Ticketbox event posters and safe URL fallback helpers.
/// </summary>
public static class EventImageCatalog
{
    public const string DefaultFallback = "/images/events/tg-01-beethoven.jpg";

    public static IReadOnlyList<EventImagePreset> DefaultPresets { get; } =
    [
        new("/images/events/tb-01-golden-disc.jpg", "[Ticketbox] The 41st Golden Disc Awards in Hanoi", "Concert"),
        new("/images/events/tb-02-say-hi-2027.jpg", "[Ticketbox] Anh Trai Say Hi Concert 2027", "Concert"),
        new("/images/events/tb-03-idecaf-tam-cam.jpg", "[Ticketbox] Nhà Hát Kịch IDECAF: Tấm Cám Đại Chiến", "Văn hóa nghệ thuật"),
        new("/images/events/tb-04-sao-nhap-ngu.jpg", "[Ticketbox] SAO NHẬP NGŨ Festival & Concert", "Concert"),
        new("/images/events/tb-05-quan-ap.jpg", "[Ticketbox] Hẹn Mây Show: Quân A.P", "Âm nhạc"),
        new("/images/events/tb-06-thien-hung-ca.jpg", "[Ticketbox] VinPalace: Đất Nước Thiên Hùng Ca", "Văn hóa nghệ thuật"),
        new("/images/events/tb-07-workshop-acrylic.jpg", "[Ticketbox] Workshop Vẽ Tranh Acrylic The Forest Whisper", "Workshop"),
        new("/images/events/tb-08-le-hoi-hoa.jpg", "[Ticketbox] Lễ Hội Hoa Tết Vạn Phúc 2027", "Triển lãm"),
        new("/images/events/tb-09-basketball.jpg", "[Ticketbox] Vietnam Pro-Am Basketball Championship", "Thể thao"),
        new("/images/events/tb-10-duluon-sapa.jpg", "[Ticketbox] Trải Nghiệm Bay Dù Lượn Sa Pa", "Thể thao"),
        new("/images/events/tb-11-dan-truong.jpg", "[Ticketbox] Hẹn Mây Show: Đan Trường, Phương Thanh & Lam Trường", "Âm nhạc"),
        new("/images/events/tb-12-dinh-manh-ninh.jpg", "[Ticketbox] Đêm Nhạc Đinh Mạnh Ninh & K.O: Xa Mùa Yêu Dấu", "Âm nhạc"),
        new("/images/events/tb-13-idecaf-vua.jpg", "[Ticketbox] Nhà Hát Kịch IDECAF: Một Ngày Làm Vua", "Văn hóa nghệ thuật"),
        new("/images/events/tb-14-art-matcha.jpg", "[Ticketbox] Art Workshop: Bánh Kem Matcha Dâu Tây", "Workshop"),
        new("/images/events/tg-01-beethoven.jpg", "[TicketGo] Hòa nhạc Your Beethoven - Piano Cổ điển", "Âm nhạc"),
        new("/images/events/tg-02-phu-quang.jpg", "[TicketGo] Đêm nhạc Phú Quang - Điều Giản Dị", "Âm nhạc"),
        new("/images/events/tg-03-solpa-live.jpg", "[TicketGo] Liveshow Ra Mắt Nhóm Nhạc SOLPA", "Concert"),
        new("/images/events/tg-04-van-mai-huong.jpg", "[TicketGo] Lululola Show Đà Lạt - Văn Mai Hương", "Concert"),
        new("/images/events/tg-05-van-gogh-hanoi.jpg", "[TicketGo] Triển lãm Van Gogh Timeless Hà Nội", "Triển lãm"),
        new("/images/events/tg-07-lua-tuoi-20.jpg", "[TicketGo] Live Concert Lửa Tuổi 20 - Hà Nội", "Concert"),
        new("/images/events/tg-09-heritage-danang.jpg", "[TicketGo] The Heritage Show Đà Nẵng", "Văn hóa nghệ thuật"),
        new("/images/events/tg-10-ky-uc-hoi-an.jpg", "[TicketGo] Show Thực Cảnh Ký Ức Hội An", "Văn hóa nghệ thuật"),
        new("/images/events/tg-12-tinh-hoa-bac-bo.jpg", "[TicketGo] Show Thực Cảnh Tinh Hoa Bắc Bộ", "Văn hóa nghệ thuật"),
        new("/images/events/tg-14-workshop-nenthom.jpg", "[TicketGo] Workshop Nến Thơm & Sáp Thơm", "Workshop"),
        new("/images/events/tg-17-ban-cung-hanoi.jpg", "[TicketGo] Trải Nghiệm Bắn Cung Thể Thao AFC", "Thể thao"),
        new("/images/events/tg-19-tang-phuc-tamdao.jpg", "[TicketGo] Chillpark Tam Đảo - Tăng Phúc", "Âm nhạc"),
        new("/images/events/tg-20-van-mieu-night.jpg", "[TicketGo] Tour Đêm Văn Miếu - Tinh Hoa Đạo Học", "Triển lãm")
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
