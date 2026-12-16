using System.IO;
using System.Text.Json;

namespace BadVault.Services;

/// <summary>
/// A JSON file that can't be rebuilt from anything else (ratings, smart collections). A damaged one is renamed, never
/// overwritten; one that can't be opened right now (locked by a backup, say) is left alone for this session.
/// </summary>
public sealed class PreciousFile<T>(string path, JsonSerializerOptions options) where T : class
{
    private bool _locked;

    /// <summary>What went wrong, in words for the user.</summary>
    public string? Problem { get; private set; }

    /// <summary>The content, or null if there is no (usable) file.</summary>
    public T? Load(string what)
    {
        if (!File.Exists(path)) return null;
        try
        {
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path), options) ?? throw new JsonException("empty");
        }
        catch (Exception ex)
        {
            if (ex is JsonException)
                try
                {
                    string aside = $"{path}.damaged-{DateTime.Now:yyyyMMdd-HHmmss}";
                    File.Move(path, aside);
                    Problem = $"The file with your {what} was damaged. It was kept as {Path.GetFileName(aside)}";
                    return null;
                }
                catch (Exception moving) { ex = moving; }
            _locked = true;
            Problem = $"Couldn't read your {what}: {ex.Message}";
            return null;
        }
    }

    public void Save(T content)
    {
        if (_locked) return;
        try { AtomicFile.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(content, options)); }
        catch { /* still in memory: the next change tries again */ }
    }
}
