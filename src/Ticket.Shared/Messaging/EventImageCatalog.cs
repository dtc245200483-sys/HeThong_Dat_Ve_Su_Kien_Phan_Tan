namespace Ticket.Shared.Messaging;

public sealed record EventImagePreset(string Url, string Label, string Category);

/// <summary>
/// Registry of locally bundled real 16:9 event cover photographs and safe URL fallback helpers.
/// </summary>
public static class EventImageCatalog
{
    public const string DefaultFallback = "/images/events/tech-summit.jpg";

    public static IReadOnlyList<EventImagePreset> DefaultPresets { get; } =
    [
        new("/images/events/concert-stage.jpg", "Sân khấu Live Concert đêm", "Concert"),
        new("/images/events/acoustic-night.jpg", "Đêm nhạc Acoustic sân khấu ấm", "Âm nhạc"),
        new("/images/events/tech-summit.jpg", "Hội nghị công nghệ khán phòng", "Hội thảo công nghệ"),
        new("/images/events/workshop-dev.jpg", "Workshop lập trình & thực hành nhóm", "Workshop"),
        new("/images/events/ai-robotics.jpg", "Triển lãm AI & Robotics", "Triển lãm"),
        new("/images/events/jazz-lounge.jpg", "Đêm nhạc Jazz & Saxophone", "Âm nhạc"),
        new("/images/events/startup-pitch.jpg", "Hội thảo Startup & Demo Day", "Hội thảo công nghệ"),
        new("/images/events/indie-fest.jpg", "Lễ hội âm nhạc ngoài trời", "Concert"),
        new("/images/events/gamedev-expo.jpg", "Triển lãm Game & Công nghệ tương tác", "Triển lãm"),
        new("/images/events/city-marathon.jpg", "Giải chạy & Sự kiện thể thao cộng đồng", "Thể thao")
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
            return "/images/events/concert-stage.jpg";
        if (normalized.Contains("âm nhạc") || normalized.Contains("music") || normalized.Contains("jazz"))
            return "/images/events/acoustic-night.jpg";
        if (normalized.Contains("workshop"))
            return "/images/events/workshop-dev.jpg";
        if (normalized.Contains("triển lãm") || normalized.Contains("expo") || normalized.Contains("game"))
            return "/images/events/ai-robotics.jpg";
        if (normalized.Contains("thể thao") || normalized.Contains("marathon") || normalized.Contains("sport"))
            return "/images/events/city-marathon.jpg";
        if (normalized.Contains("hội thảo") || normalized.Contains("công nghệ") || normalized.Contains("tech") || normalized.Contains("startup"))
            return "/images/events/tech-summit.jpg";

        return DefaultFallback;
    }
}
