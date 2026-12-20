using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace BadVault.Services.Video;

/// <summary>One line (or a few) of subtitles, in seconds.</summary>
public sealed record SubtitleCue(double Start, double End, string Text, bool Italic = false);

/// <summary>
/// Reads subtitle files (SubRip .srt, WebVTT .vtt, SubStation .ass/.ssa) and finds the line for a moment.
/// Old .srt files are often not UTF-8 but the Windows code page of the language (Windows-1250 for Polish); that is read too.
/// No WPF in here, so it can be tested anywhere.
/// </summary>
public static partial class Subtitles
{
    public static readonly string[] Extensions = { ".srt", ".vtt", ".ass", ".ssa" };

    public static bool IsSubtitleFile(string path) => Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    // ------------------------------------------------------------------ reading

    /// <summary>The cues of a file, sorted by start. Throws when it can't be read; an empty list when nothing in it made sense.</summary>
    public static List<SubtitleCue> Load(string path) => Parse(Decode(File.ReadAllBytes(path)));

    /// <summary>UTF-8 (or UTF-16 with a BOM) when it is that, else this PC's Windows code page.</summary>
    public static string Decode(byte[] bytes)
    {
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        try { return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes).TrimStart('\uFEFF'); }
        catch (DecoderFallbackException) { }
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        int page = CultureInfo.CurrentCulture.TextInfo.ANSICodePage;
        try { return Encoding.GetEncoding(page is 0 or 65001 ? 1252 : page).GetString(bytes); }
        catch (ArgumentException) { return Encoding.Latin1.GetString(bytes); }
    }

    public static List<SubtitleCue> Parse(string text)
    {
        text = text.Replace("\r\n", "\n").Replace('\r', '\n');
        var cues = text.Contains("[Events]", StringComparison.OrdinalIgnoreCase) || text.Contains("\nDialogue:", StringComparison.Ordinal)
            ? ParseAss(text) : ParseBlocks(text);
        cues.Sort((a, b) => a.Start.CompareTo(b.Start));
        return cues;
    }

    /// <summary>SubRip and WebVTT: a block of lines with "start --> end" and the text under it.</summary>
    private static List<SubtitleCue> ParseBlocks(string text)
    {
        var cues = new List<SubtitleCue>();
        var lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            var m = TimeLine().Match(lines[i]);
            if (!m.Success || Time(m.Groups[1].Value) is not { } start || Time(m.Groups[2].Value) is not { } end) continue;
            var body = new List<string>();
            while (++i < lines.Length && lines[i].Trim().Length > 0) body.Add(lines[i]);
            AddCue(cues, start, end, string.Join('\n', body));
        }
        return cues;
    }

    /// <summary>SubStation Alpha: "Dialogue:" lines, with the field order from the "Format:" line of [Events].</summary>
    private static List<SubtitleCue> ParseAss(string text)
    {
        var cues = new List<SubtitleCue>();
        string[] format = { "layer", "start", "end", "style", "name", "marginl", "marginr", "marginv", "effect", "text" };
        bool events = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith('[')) { events = line.Equals("[Events]", StringComparison.OrdinalIgnoreCase); continue; }
            if (!events) continue;
            if (line.StartsWith("Format:", StringComparison.OrdinalIgnoreCase))
                format = line[7..].Split(',').Select(f => f.Trim().ToLowerInvariant()).ToArray();
            else if (line.StartsWith("Dialogue:", StringComparison.OrdinalIgnoreCase))
            {
                var fields = line[9..].Split(',', format.Length);
                if (fields.Length < format.Length) continue;
                string Field(string name) => Array.IndexOf(format, name) is >= 0 and var k ? fields[k].Trim() : "";
                if (Time(Field("start")) is not { } start || Time(Field("end")) is not { } end) continue;
                string body = fields[^1].Replace("\\N", "\n").Replace("\\n", " ").Replace("\\h", " ");
                bool italic = body.Contains("{\\i1}", StringComparison.Ordinal);
                AddCue(cues, start, end, body, italic);
            }
        }
        return cues;
    }

    private static void AddCue(List<SubtitleCue> cues, double start, double end, string body, bool italic = false)
    {
        italic |= Regex.IsMatch(body.Trim(), @"^<i>.*</i>$", RegexOptions.Singleline | RegexOptions.IgnoreCase);
        string clean = Tags().Replace(body, "");
        clean = System.Net.WebUtility.HtmlDecode(clean);
        clean = string.Join('\n', clean.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0));
        if (clean.Length > 0 && end > start) cues.Add(new SubtitleCue(start, end, clean, italic));
    }

    /// <summary>"01:02:03,456", "02:03.456" or SubStation's "1:02:03.45", in seconds.</summary>
    public static double? Time(string s)
    {
        var parts = s.Trim().Replace(',', '.').Split(':');
        if (parts.Length is < 2 or > 3) return null;
        double total = 0;
        foreach (var p in parts[..^1])
        {
            if (!int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out int n)) return null;
            total = total * 60 + n;
        }
        if (!double.TryParse(parts[^1], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double sec)) return null;
        return total * 60 + sec;
    }

    [GeneratedRegex(@"^\s*([\d:.,]+)\s*-->\s*([\d:.,]+)")]
    private static partial Regex TimeLine();

    [GeneratedRegex(@"<[^>]*>|\{[^}]*\}")]
    private static partial Regex Tags();

    // ------------------------------------------------------------------ showing

    /// <summary>What to show at <paramref name="seconds"/>: the text of every cue running then, or null.</summary>
    public static SubtitleCue? At(IReadOnlyList<SubtitleCue> cues, double seconds)
    {
        int lo = 0, hi = cues.Count - 1, last = -1; // the last cue that has started
        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            if (cues[mid].Start <= seconds) { last = mid; lo = mid + 1; } else hi = mid - 1;
        }
        SubtitleCue? found = null;
        for (int i = last; i >= 0 && i > last - 20; i--)
        {
            var c = cues[i];
            if (c.End <= seconds) continue;
            found = found is null ? c : c with { Text = c.Text + "\n" + found.Text, Italic = c.Italic && found.Italic };
        }
        return found;
    }

    // ------------------------------------------------------------------ next to the video

    /// <summary>
    /// Subtitle files that belong to a video: "talk.srt", "talk.pl.srt", "talk.English.vtt". The one in this PC's language
    /// comes first, then the one with exactly the video's name.
    /// </summary>
    public static List<string> NextTo(string video, IEnumerable<string> folderFiles, string language)
    {
        string name = Path.GetFileNameWithoutExtension(video);
        return folderFiles
            .Where(f => IsSubtitleFile(f) && Path.GetFileNameWithoutExtension(f) is var n
                        && (n.Equals(name, StringComparison.OrdinalIgnoreCase) || n.StartsWith(name + ".", StringComparison.OrdinalIgnoreCase)))
            .OrderBy(f => Tag(f, name).Equals(language, StringComparison.OrdinalIgnoreCase) ? 0 : Tag(f, name).Length == 0 ? 1 : 2)
            .ThenBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();

        static string Tag(string file, string name) => Path.GetFileNameWithoutExtension(file)[name.Length..].TrimStart('.');
    }
}
