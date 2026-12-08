using System.IO;

namespace BadVault.Services;

/// <summary>
/// Write mode's "Insert image" button: bring a picture into the vault (copied into the
/// attachments folder unless it's already inside the vault) and work out the Markdown link
/// for it, relative to the note so it works in Write, Preview and any other Markdown app.
/// </summary>
public static class ImageImport
{
    public static readonly string[] Extensions = [".png", ".jpg", ".jpeg", ".gif", ".webp", ".svg", ".bmp"];

    /// <param name="vaultRoot">The vault folder.</param>
    /// <param name="attachmentsFolder">Vault-relative folder for copies (Settings → AttachmentsFolder).</param>
    /// <param name="notePath">The note the image goes into; null means "at the vault root".</param>
    /// <param name="source">The picked file.</param>
    /// <returns>The src to put in <c>![alt](src)</c>, the file now in the vault, and whether we copied it.</returns>
    public static (string Src, string VaultFile, bool Copied) Import(string vaultRoot, string attachmentsFolder, string? notePath, string source)
    {
        string file = source;
        bool copied = false;
        if (!IsInside(source, vaultRoot))
        {
            string folder = Path.Combine(vaultRoot, attachmentsFolder);
            Directory.CreateDirectory(folder);
            file = UniquePath(folder, Path.GetFileName(source));
            File.Copy(source, file);
            copied = true;
        }
        string noteDir = notePath is null ? vaultRoot : Path.GetDirectoryName(notePath) ?? vaultRoot;
        return (RelativeSrc(noteDir, file), file, copied);
    }

    /// <summary>A URL path from the note's folder to the file: "Attachments/My%20pic.png", "../pics/a.png".</summary>
    public static string RelativeSrc(string fromDir, string file)
    {
        string rel = Path.GetRelativePath(fromDir, file);
        return string.Join('/', rel.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Select(part => part == ".." ? part : Uri.EscapeDataString(part)
                // Markdown would end the link at an unmatched ")" (EscapeDataString leaves brackets alone).
                .Replace("(", "%28").Replace(")", "%29")));
    }

    /// <summary>"pic.png", or "pic 2.png", "pic 3.png"… if that's taken.</summary>
    public static string UniquePath(string folder, string fileName)
    {
        string path = Path.Combine(folder, fileName);
        string stem = Path.GetFileNameWithoutExtension(fileName), ext = Path.GetExtension(fileName);
        for (int i = 2; File.Exists(path); i++) path = Path.Combine(folder, $"{stem} {i}{ext}");
        return path;
    }

    public static bool IsInside(string path, string folder)
    {
        string full = Path.GetFullPath(path);
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
        return full.StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }
}
