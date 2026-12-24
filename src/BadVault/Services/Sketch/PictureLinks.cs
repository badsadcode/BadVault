using System.IO;
using System.Text.RegularExpressions;

namespace BadVault.Services.Sketch;

/// <summary>
/// A picture in a note: where its target stands in the text (only the target, not the brackets around it), and how it's
/// written: ![[wiki]], ![alt](markdown) or ![alt](&lt;markdown with spaces&gt;).
/// </summary>
public readonly record struct PictureLink(int Offset, string Target, bool IsWiki, bool InAngles)
{
    /// <summary>The same place with another file name: the folder in front of it stays.</summary>
    public string WithName(string fileName)
    {
        string folder = Target[..(Target.LastIndexOfAny(['/', '\\']) + 1)];
        return folder + (IsWiki || InAngles ? fileName : Uri.EscapeDataString(fileName).Replace("(", "%28").Replace(")", "%29"));
    }
}

/// <summary>Finds the pictures in a note, in order, skipping code. No WPF in here, so it can be tested anywhere.</summary>
public static partial class PictureLinks
{
    [GeneratedRegex(@"!\[\[(?<wiki>[^\]\|#\^\n]+)[^\]\n]*\]\]|!\[[^\]\n]*\]\((<(?<angle>[^>\n]+)>|(?<plain>[^)\s<][^)\s]*))[^)\n]*\)")]
    private static partial Regex Picture();

    [GeneratedRegex("`[^`\n]*`")]
    private static partial Regex InlineCode();

    public static List<PictureLink> Find(string markdown)
    {
        var found = new List<PictureLink>();
        bool inFence = false;
        for (int start = 0; start <= markdown.Length;)
        {
            int end = markdown.IndexOf('\n', start);
            if (end < 0) end = markdown.Length;
            string line = markdown[start..end];
            string trimmed = line.TrimStart();
            bool fence = trimmed.StartsWith("```") || trimmed.StartsWith("~~~");
            if (fence) inFence = !inFence;
            else if (!inFence)
            {
                // Same length, so the places still fit.
                string text = InlineCode().Replace(line, m => new string(' ', m.Length));
                foreach (Match m in Picture().Matches(text))
                {
                    var target = m.Groups["wiki"].Success ? m.Groups["wiki"] : m.Groups["angle"].Success ? m.Groups["angle"] : m.Groups["plain"];
                    found.Add(new PictureLink(start + target.Index, target.Value, m.Groups["wiki"].Success, m.Groups["angle"].Success));
                }
            }
            start = end + 1;
        }
        return found;
    }

    /// <summary>"photo.jpg" → "photo (sketch).png", next to it; a number when that's taken.</summary>
    public static string CopyPath(string picture) =>
        ImageImport.UniquePath(Path.GetDirectoryName(picture)!, Path.GetFileNameWithoutExtension(picture) + " (sketch).png");
}
