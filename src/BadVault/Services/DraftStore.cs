using System.IO;
using System.Text.Json;

namespace BadVault.Services;

/// <summary>Unsaved text of one document, kept so a crash doesn't lose it.</summary>
/// <param name="Path">The file the text belongs to.</param>
/// <param name="SavedUtc">When the draft was written.</param>
/// <param name="DiskWriteUtc">The file's last-write time when the draft was written, to detect changes made since.</param>
/// <param name="Text">The unsaved text.</param>
public sealed record Draft(string Path, DateTime SavedUtc, DateTime? DiskWriteUtc, string Text);

/// <summary>
/// Crash recovery: while a document has unsaved changes its text is mirrored to
/// %AppData%\BadVault\drafts. Saving or deliberately discarding deletes the draft, so any
/// draft still there at startup means BadVault didn't get to close properly.
/// </summary>
public sealed class DraftStore
{
    public string Root { get; }
    public long MaxBytes { get; set; } = 5 * 1024 * 1024;

    public DraftStore(string root) => Root = root;

    public void Write(Draft draft)
    {
        if (draft.Text.Length > MaxBytes) return;
        try
        {
            Directory.CreateDirectory(Root);
            AtomicFile.WriteAllText(FileFor(draft.Path), JsonSerializer.Serialize(draft));
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public void Delete(string path)
    {
        try { File.Delete(FileFor(path)); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public bool Exists(string path) => File.Exists(FileFor(path));

    public IReadOnlyList<Draft> All()
    {
        if (!Directory.Exists(Root)) return [];
        var list = new List<Draft>();
        foreach (var f in Directory.EnumerateFiles(Root, "*.json"))
        {
            try
            {
                if (JsonSerializer.Deserialize<Draft>(File.ReadAllText(f)) is { Path.Length: > 0 } d) list.Add(d);
            }
            catch (Exception ex) when (ex is IOException or JsonException) { /* unreadable draft: leave it for a human */ }
        }
        return list;
    }

    private string FileFor(string path) => System.IO.Path.Combine(Root, SnapshotStore.Key(System.IO.Path.GetFullPath(path)) + ".json");
}
