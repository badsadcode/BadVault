using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace BadVault.Services;

/// <summary>What the organizer needs to know about a song.</summary>
public sealed record SongToMove(string Path, SongTags Tags, DateTime Date);

/// <summary>
/// A pattern for folders and file names, like <c>{albumartist}/[{year} - ]{album}/[{track:00} ]{title}</c>.
/// "/" starts a folder, {…} is filled in from the song, and a part in [ ] is left out when a song lacks what's in it.
/// Whatever the tags say, the result is a name Windows accepts, below the folder it starts in.
/// </summary>
public sealed partial class NamePattern
{
    /// <summary>The fields and what they are, in the order the window offers them.</summary>
    public static readonly IReadOnlyList<(string Field, string Hint)> Fields =
    [
        ("title", "The song's title"), ("artist", "The artist"), ("album", "The album"), ("albumartist", "The album artist, or else the artist"),
        ("genre", "The genre"), ("year", "The year in its tags"), ("track:00", "The track number: 07. Without :00 it's 7"), ("disc", "The disc number"),
        ("date:yyyy-MM", "When the song was made: 2026-05. yyyy is the year, MM the month, dd the day"), ("name", "The file name it has now"),
        ("folder", "The folder it is in now"),
    ];

    private const int LongestFolder = 120, LongestName = 180; // enough for any title, and it leaves room for the folders

    private abstract record Part;
    private sealed record Literal(string Text) : Part;
    private sealed record Field(string Name, string Format) : Part;
    private sealed record Optional(List<Part> Parts) : Part;

    private readonly List<Part> _parts;
    private NamePattern(List<Part> parts) => _parts = parts;

    // ------------------------------------------------------------------ reading a pattern

    /// <summary>Null, and why, if the pattern makes no sense.</summary>
    public static NamePattern? Parse(string text, out string error)
    {
        error = "";
        text = text.Trim();
        var all = new List<Part>();
        List<Part>? optional = null;
        for (int i = 0; i < text.Length; i++)
        {
            var to = optional ?? all;
            char c = text[i];
            switch (c)
            {
                case '{':
                    int end = text.IndexOf('}', i);
                    if (end < 0) { error = "A { has no } after it"; return null; }
                    string inside = text[(i + 1)..end];
                    int colon = inside.IndexOf(':');
                    var field = new Field((colon < 0 ? inside : inside[..colon]).Trim().ToLowerInvariant(), colon < 0 ? "" : inside[(colon + 1)..].Trim());
                    if ((error = Problem(field)) != "") return null;
                    to.Add(field);
                    i = end;
                    break;
                case '}': error = "A } has no { before it"; return null;
                case '[' when optional is null: optional = new(); break;
                case '[': error = "A [ ] part can't be inside another one"; return null;
                case ']' when optional is null: error = "A ] has no [ before it"; return null;
                case ']':
                    if (!optional.OfType<Field>().Any()) { error = "A [ ] part needs a {field} in it"; return null; }
                    all.Add(new Optional(optional));
                    optional = null;
                    break;
                case '\\': to.Add(new Literal("/")); break;
                case '<' or '>' or ':' or '"' or '|' or '?' or '*': error = $"A file name can't have {c} in it"; return null;
                default:
                    if (char.IsControl(c)) { error = "There's an invisible character in it"; return null; }
                    to.Add(new Literal(c.ToString()));
                    break;
            }
        }
        if (optional is not null) { error = "A [ has no ] after it"; return null; }
        if (!all.Any(p => p is not Literal)) { error = "Put a {field} in it, like {title}"; return null; }
        if (text[^1] is '/' or '\\') { error = "It ends with a folder: add a file name, like {title}"; return null; }
        return new NamePattern(all);
    }

    private static string Problem(Field f)
    {
        if (f.Name.Length == 0) return "There's an empty { }";
        if (!Fields.Any(k => k.Field.Split(':')[0] == f.Name)) return $"There's no field called {{{f.Name}}}";
        if (f.Format.Length == 0) return "";
        if (f.Name is "track" or "disc" or "year") return f.Format.Length < 6 && f.Format.All(c => c == '0') ? "" : $"{{{f.Name}}} takes only zeros after the colon, like {{{f.Name}:00}}";
        if (f.Name != "date") return $"{{{f.Name}}} can't have a : in it";
        try
        {
            _ = DateTime.Now.ToString(f.Format, CultureInfo.InvariantCulture);
            if (f.Format.Length > 1) return "";
        }
        catch (FormatException) { }
        return "Write the date like {date:yyyy-MM}";
    }

    // ------------------------------------------------------------------ filling it in

    /// <summary>The folders and, last, the file name without its extension.</summary>
    /// <param name="folder">The song's folder now, below its music folder ("" if directly in it).</param>
    /// <param name="missing">The field this song doesn't have; null is returned then.</param>
    public IReadOnlyList<string>? Fill(SongToMove song, string folder, out string missing)
    {
        var text = new StringBuilder();
        if (!Fill(_parts, song, folder, text, out missing)) return null;
        var pieces = text.ToString().Split('/');
        var result = pieces[..^1].Select(p => Tidy(p, isFolder: true)).Where(p => p.Length > 0).ToList();
        string name = Tidy(pieces[^1], isFolder: false);
        if (name.Length == 0) { missing = "file name"; return null; }
        result.Add(name);
        return result;
    }

    private static bool Fill(List<Part> parts, SongToMove song, string folder, StringBuilder to, out string missing)
    {
        missing = "";
        foreach (var part in parts)
            switch (part)
            {
                case Literal l: to.Append(l.Text); break;
                case Optional o:
                    var inner = new StringBuilder();
                    if (Fill(o.Parts, song, folder, inner, out _)) to.Append(inner);
                    break;
                case Field { Name: "folder" }: to.Append(folder.Replace('\\', '/')); break; // none is fine: it's in the music folder itself
                case Field f:
                    string value = Value(f, song);
                    if (value.Length == 0) { missing = f.Name == "albumartist" ? "artist" : f.Name; return false; }
                    to.Append(value);
                    break;
            }
        return true;
    }

    private static string Value(Field f, SongToMove song)
    {
        var t = song.Tags;
        string Number(uint n) => n == 0 ? "" : n.ToString(f.Format.Length == 0 ? "0" : f.Format, CultureInfo.InvariantCulture);
        return f.Name switch
        {
            "title" => Clean(t.Title),
            "artist" => Clean(t.Artist),
            "album" => Clean(t.Album),
            "albumartist" => Clean(t.AlbumArtist) is { Length: > 0 } a ? a : Clean(t.Artist),
            "genre" => Clean(t.Genre),
            "track" => Number(t.Track),
            "disc" => Number(t.Disc),
            "year" => Number(t.Year),
            "date" => Clean(song.Date.ToLocalTime().ToString(f.Format.Length == 0 ? "yyyy-MM-dd" : f.Format, CultureInfo.InvariantCulture)),
            "name" => Path.GetFileNameWithoutExtension(song.Path), // a file name already: leave it exactly as it is
            _ => "",
        };
    }

    /// <summary>A tag as part of a file name: AC/DC → AC-DC, "Who?" → Who.</summary>
    private static string Clean(string value)
    {
        var s = new StringBuilder(value.Length);
        foreach (char c in value.Replace(": ", " - "))
            switch (c)
            {
                case '/' or '\\' or '|' or ':': s.Append('-'); break;
                case '"': s.Append('\''); break;
                case '<': s.Append('('); break;
                case '>': s.Append(')'); break;
                case '?' or '*': break;
                default: s.Append(char.IsControl(c) ? ' ' : c); break;
            }
        string clean = Spaces().Replace(s.ToString(), " ").Trim();
        return clean.Trim('.', ' ').Length == 0 ? "" : clean; // "..." isn't a name, and ".." would be another folder
    }

    /// <summary>One folder or file name that Windows accepts and keeps as it is (it drops dots and spaces at a folder's end).</summary>
    private static string Tidy(string name, bool isFolder)
    {
        int longest = isFolder ? LongestFolder : LongestName;
        if (name.Length > longest) name = name[..(char.IsHighSurrogate(name[longest - 1]) ? longest - 1 : longest)];
        name = isFolder ? name.Trim().TrimEnd('.', ' ') : name.Trim();
        return Reserved().IsMatch(name) ? "_" + name : name;
    }

    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    /// <summary>Names of devices since MS-DOS, with or without an extension.</summary>
    [GeneratedRegex(@"^(CON|PRN|AUX|NUL|COM\d|LPT\d)\s*(\.|$)", RegexOptions.IgnoreCase)] private static partial Regex Reserved();
}
