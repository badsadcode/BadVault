using System.IO;

namespace BadVault.Services;

/// <summary>
/// Folders the user wants left alone: a game or a project inside a music folder, whose sounds aren't music. The library
/// doesn't look in them, and the organizer moves nothing in or out.
/// </summary>
public static class LeftAlone
{
    /// <summary>A folder as a start of paths: complete, with a separator at the end.</summary>
    public static string Root(string folder)
    {
        try { folder = Path.GetFullPath(folder); } catch { /* as typed */ }
        return folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
    }

    /// <summary>Is this file or folder in one of them (or is it one)?</summary>
    public static bool Covers(IEnumerable<string> folders, string path)
    {
        path = path.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return folders.Any(f => path.StartsWith(Root(f), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The list with one more. Ones inside it needn't be listed any more.</summary>
    public static List<string> With(IReadOnlyList<string> folders, string folder)
        => Covers(folders, folder) ? folders.ToList() : folders.Where(f => !Covers([folder], f)).Append(folder).ToList();

    /// <summary>The folders a song is in, outermost first, below its music folder.</summary>
    public static List<string> Above(string song, IEnumerable<string> musicFolders)
    {
        var found = new List<string>();
        if (musicFolders.Select(Root).Where(r => song.StartsWith(r, StringComparison.OrdinalIgnoreCase)).MaxBy(r => r.Length) is not { } root) return found;
        for (var f = Path.GetDirectoryName(song); f is not null && f.Length >= root.Length; f = Path.GetDirectoryName(f)) found.Insert(0, f);
        return found;
    }
}
