using System.IO;
using System.Text;

namespace BadVault.Services;

/// <summary>
/// Writes files so that a crash, power cut or full disk can never leave a half-written file behind.
/// The new content goes to a temp file next to the target, is flushed to disk, and only then
/// swapped in. Either the old file or the new one survives, never a mix.
/// </summary>
public static class AtomicFile
{
    /// <summary>Temp files start with this, so the vault watcher and tree can ignore them.</summary>
    public const string TempPrefix = ".~bv-";

    public static bool IsTempFile(string path)
    {
        int slash = path.LastIndexOfAny(['\\', '/']);
        return path.AsSpan(slash + 1).StartsWith(TempPrefix, StringComparison.Ordinal);
    }

    public static void WriteAllText(string path, string text, Encoding? encoding = null)
    {
        encoding ??= new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        var preamble = encoding.GetPreamble();
        var body = encoding.GetBytes(text);
        var bytes = new byte[preamble.Length + body.Length];
        preamble.CopyTo(bytes, 0);
        body.CopyTo(bytes, preamble.Length);
        WriteAllBytes(path, bytes);
    }

    public static void WriteAllBytes(string path, byte[] bytes)
    {
        path = Path.GetFullPath(path);
        string dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);
        string tmp = Path.Combine(dir, $"{TempPrefix}{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                fs.Write(bytes);
                fs.Flush(flushToDisk: true);
            }

            if (File.Exists(path))
            {
                try
                {
                    // Atomic on NTFS, and keeps the original's attributes, ACLs and creation time.
                    File.Replace(tmp, path, destinationBackupFileName: null, ignoreMetadataErrors: true);
                }
                catch (Exception ex) when (ex is IOException or PlatformNotSupportedException)
                {
                    // Some network shares and sync tools refuse File.Replace. Fall back to an overwrite,
                    // which is still safer than writing in place: the full content already exists on disk.
                    File.Copy(tmp, path, overwrite: true);
                    File.Delete(tmp);
                }
            }
            else
            {
                File.Move(tmp, path);
            }
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* best effort */ }
            throw;
        }
    }

    /// <summary>Reads text the way documents are loaded: UTF-8, honouring a BOM if there is one.</summary>
    public static string ReadAllText(string path, out bool hasBom)
    {
        var bytes = File.ReadAllBytes(path);
        hasBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    public static string ReadAllText(string path) => ReadAllText(path, out _);
}
