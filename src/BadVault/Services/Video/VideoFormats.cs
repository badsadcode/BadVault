using System.IO;

namespace BadVault.Services.Video;

/// <summary>What BadVault counts as a video, and how to talk about it. No WPF or Windows calls, so it can be tested anywhere.</summary>
public static class VideoFormats
{
    /// <summary>Opened in the Video panel. Not .ts and .mts: those are TypeScript far more often than television.</summary>
    public static readonly string[] Extensions =
        { ".mp4", ".m4v", ".mov", ".mkv", ".webm", ".avi", ".wmv", ".asf", ".mpg", ".mpeg", ".m2ts", ".3gp", ".3g2" };

    public static readonly double[] Speeds = { 0.5, 0.75, 1, 1.25, 1.5, 1.75, 2 };

    public static bool IsVideo(string path) => Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>Windows' name for a format ("HEVC", "{31435641-...}") in words people may know.</summary>
    public static string FriendlyName(string? subtype) => (subtype ?? "").Trim().ToUpperInvariant() switch
    {
        "" => "an unknown format",
        "HEVC" or "HEVCES" or "HVC1" or "HEV1" or "H265" => "HEVC (H.265)",
        "H264" or "H264ES" or "AVC1" => "H.264",
        "AV01" or "AV1" => "AV1",
        "VP80" => "VP8",
        "VP90" or "VP9" => "VP9",
        "MPEG2" => "MPEG-2",
        "AC3" => "Dolby Digital",
        "EAC3" => "Dolby Digital Plus",
        "TRUEHD" => "Dolby TrueHD",
        ['{', ..] => "a format Windows doesn't know",
        var other => other,
    };

    /// <summary>Why there is no picture, and what would help.</summary>
    public static string CantShow(string? subtype)
    {
        string name = FriendlyName(subtype);
        string help = name switch
        {
            "HEVC (H.265)" => " Microsoft's “HEVC Video Extensions” from the Store would add it.",
            "AV1" => " Microsoft's free “AV1 Video Extension” from the Store adds it.",
            "VP9" or "VP8" => " Microsoft's free “VP9 Video Extensions” from the Store add it.",
            _ => "",
        };
        return $"The picture is in {name}, which Windows can't show on this PC.{help}";
    }

    /// <summary>The size to draw a frame at: as big as it is on screen, but never bigger than the video itself. Always even, never 0.</summary>
    public static (int Width, int Height) DrawSize(int videoWidth, int videoHeight, double screenWidth, double screenHeight)
    {
        videoWidth = Math.Max(2, videoWidth);
        videoHeight = Math.Max(2, videoHeight);
        double scale = screenWidth < 1 || screenHeight < 1 ? 1 : Math.Min(1, Math.Min(screenWidth / videoWidth, screenHeight / videoHeight));
        return (Even(videoWidth * scale), Even(videoHeight * scale));

        static int Even(double v) => Math.Max(2, (int)Math.Round(v / 2) * 2);
    }
}
