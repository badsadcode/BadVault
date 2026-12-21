using System.Globalization;
using System.IO;

namespace BadVault.Services.Video;

/// <summary>
/// Links to a moment in a video: <c>[12:34](talk.mp4#t=754)</c>. "#t=" in seconds is the web's own way to write it (Media
/// Fragments), so browsers and Obsidian understand it too. No WPF in here, so it can be tested anywhere.
/// </summary>
public static class TimeLink
{
    /// <summary>
    /// The address: relative to the note for a video inside the vault, so the vault can move; a file:// address for one elsewhere.
    /// </summary>
    public static string Href(string video, string note, string? vaultRoot, double seconds)
    {
        string file = vaultRoot is not null && ImageImport.IsInside(video, vaultRoot)
            ? ImageImport.RelativeSrc(Path.GetDirectoryName(note) ?? vaultRoot, video)
            : new Uri(video).AbsoluteUri.Replace("(", "%28").Replace(")", "%29");
        return $"{file}#t={(long)Math.Max(0, Math.Floor(seconds))}";
    }

    /// <summary>
    /// The moment in the part after "#": "t=754", "t=754.5", "t=12:34" or a stretch, "t=754,800" (its start).
    /// Null when it isn't a time.
    /// </summary>
    public static double? Seconds(string? fragment)
    {
        if (fragment is null) return null;
        foreach (string part in fragment.TrimStart('#').Split('&'))
        {
            if (!part.StartsWith("t=", StringComparison.OrdinalIgnoreCase)) continue;
            string time = part[2..].Split(',')[0].Trim();
            if (time.StartsWith("npt:", StringComparison.OrdinalIgnoreCase)) time = time[4..];
            if (time.Contains(':')) return Subtitles.Time(time);
            return double.TryParse(time, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double s) ? s : null;
        }
        return null;
    }

    /// <summary>"talk 12.34": a file name for a picture of that moment, that also works inside ![[...]].</summary>
    public static string PictureName(string video, string time)
    {
        string title = Path.GetFileNameWithoutExtension(video);
        foreach (char c in "[]#|^") title = title.Replace(c, ' '); // these mean something in [[links]]
        title = string.Join(' ', title.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (title.Length > 80) title = title[..80].TrimEnd();
        return $"{(title.Length > 0 ? title : "Video")} {time.Replace(':', '.')}.png";
    }
}
