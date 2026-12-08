using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace BadVault.Services;

/// <summary>One saved earlier version of a file.</summary>
public sealed record Snapshot(string StoragePath, string OriginalPath, DateTime TakenUtc, string Reason, long Size)
{
    public string ReasonText => Reason switch
    {
        "save" => "Before save",
        "external" => "Changed outside BadVault",
        "before-external" => "Before an outside change",
        "before-restore" => "Before restoring a version",
        "before-recovery" => "Before crash recovery",
        "before-link-update" => "Before link update",
        "before-rename" => "Before rename",
        _ => Reason,
    };
}

/// <summary>
/// Local history: earlier versions of files, kept in %AppData%\BadVault\history.
/// Each file gets its own folder (named by a hash of its path) holding one plain-text copy per version,
/// so even without BadVault the history is just files you can open.
///
/// Versions are taken *before* content is overwritten. Routine saves are throttled to one per
/// <see cref="MinInterval"/> (autosave runs every couple of seconds); forced snapshots
/// (external changes, restores, recovery, bulk edits) are always taken.
/// </summary>
public sealed class SnapshotStore
{
    private const string MetaFile = "path.txt";
    private const string Ext = ".snap";
    private const string TimeFormat = "yyyyMMdd-HHmmss-fff";

    public string Root { get; }
    public TimeSpan MinInterval { get; set; } = TimeSpan.FromMinutes(10);
    public int MaxPerFile { get; set; } = 100;
    public TimeSpan MaxAge { get; set; } = TimeSpan.FromDays(90);
    public long MaxFileBytes { get; set; } = 5 * 1024 * 1024;

    /// <summary>Clock, replaceable in tests.</summary>
    public Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;

    public SnapshotStore(string root) => Root = root;

    /// <summary>Stores <paramref name="text"/> as a version of <paramref name="path"/>. Returns false if skipped.</summary>
    public bool Take(string path, string text, string reason, bool force = false)
    {
        try
        {
            if (Encoding.UTF8.GetByteCount(text) > MaxFileBytes) return false;
            path = Path.GetFullPath(path);
            var now = UtcNow();
            var latest = List(path).FirstOrDefault();
            if (latest is not null)
            {
                if (!force && now - latest.TakenUtc < MinInterval) return false;
                if (Read(latest) == text) return false;   // nothing new to keep
            }

            string dir = DirFor(path);
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, MetaFile), path);
            string name = $"{now.ToString(TimeFormat, CultureInfo.InvariantCulture)}_{Slug(reason)}{Ext}";
            AtomicFile.WriteAllText(Path.Combine(dir, name), text);
            Prune(dir);
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    /// <summary>Versions of a file, newest first.</summary>
    public IReadOnlyList<Snapshot> List(string path)
    {
        path = Path.GetFullPath(path);
        string dir = DirFor(path);
        if (!Directory.Exists(dir)) return [];
        var list = new List<Snapshot>();
        foreach (var file in Directory.EnumerateFiles(dir, "*" + Ext))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            int us = name.IndexOf('_');
            string stamp = us < 0 ? name : name[..us];
            string reason = us < 0 ? "" : name[(us + 1)..];
            if (!DateTime.TryParseExact(stamp, TimeFormat, CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var taken)) continue;
            list.Add(new Snapshot(file, path, taken, reason, new FileInfo(file).Length));
        }
        return list.OrderByDescending(s => s.TakenUtc).ToList();
    }

    public string Read(Snapshot s) => AtomicFile.ReadAllText(s.StoragePath);

    /// <summary>Keeps history attached to a file when it is renamed or moved inside BadVault.</summary>
    public void Move(string oldPath, string newPath)
    {
        try
        {
            string from = DirFor(Path.GetFullPath(oldPath)), to = DirFor(Path.GetFullPath(newPath));
            if (!Directory.Exists(from) || Directory.Exists(to)) return;
            Directory.Move(from, to);
            File.WriteAllText(Path.Combine(to, MetaFile), Path.GetFullPath(newPath));
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private void Prune(string dir)
    {
        var files = Directory.EnumerateFiles(dir, "*" + Ext).OrderByDescending(f => Path.GetFileName(f), StringComparer.Ordinal).ToList();
        var cutoff = UtcNow() - MaxAge;
        for (int i = 0; i < files.Count; i++)
        {
            bool tooMany = i >= MaxPerFile;
            bool tooOld = i > 0 && DateTime.TryParseExact(Path.GetFileName(files[i])[..TimeFormat.Length], TimeFormat,
                CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t) && t < cutoff;
            if (tooMany || tooOld) { try { File.Delete(files[i]); } catch (IOException) { } }
        }
    }

    private string DirFor(string fullPath) => Path.Combine(Root, Key(fullPath));

    /// <summary>Stable folder name for a path. Windows paths are case-insensitive, so the key is too.</summary>
    public static string Key(string fullPath) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fullPath.ToUpperInvariant())))[..20].ToLowerInvariant();

    private static string Slug(string s) => new(s.Where(c => char.IsAsciiLetterOrDigit(c) || c == '-').ToArray());
}
