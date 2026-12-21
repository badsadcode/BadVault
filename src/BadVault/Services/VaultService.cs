using System.Collections.Concurrent;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Threading;

namespace BadVault.Services;

/// <summary>What we know about one markdown note without opening it in an editor.</summary>
public sealed class NoteInfo
{
    public required string Path { get; init; }
    public required string Name { get; set; }            // file name without extension
    public string Content { get; set; } = "";
    public HashSet<string> Tags { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Links { get; set; } = new(StringComparer.OrdinalIgnoreCase); // raw [[targets]]
    public DateTime Modified { get; set; }
}

public sealed record SearchMatch(string Path, int Line, int Column, int Length, string LineText);

/// <summary>
/// The vault: a folder on disk. Keeps an in-memory index of every markdown note (tags, links, text)
/// and watches the folder for changes made outside BadVault.
/// </summary>
public sealed partial class VaultService : IDisposable
{
    /// <summary>Folders we never show or index.</summary>
    public static readonly HashSet<string> IgnoredFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".vs", ".vscode", ".idea", "bin", "obj", "node_modules", ".badvault", ".obsidian", "__pycache__",
    };

    private readonly ConcurrentDictionary<string, NoteInfo> _notes = new(StringComparer.OrdinalIgnoreCase);
    private FileSystemWatcher? _watcher;
    private readonly DispatcherTimer _debounce;
    private readonly HashSet<string> _pendingChanges = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _pendingLock = new();

    public string? RootPath { get; private set; }
    public string Name => RootPath is null ? "" : new DirectoryInfo(RootPath).Name;
    public bool IsOpen => RootPath is not null;
    public IEnumerable<NoteInfo> Notes => _notes.Values;

    /// <summary>Raised (on the UI thread, debounced) when files change on disk. Arg = changed paths.</summary>
    public event Action<IReadOnlyCollection<string>>? FilesChanged;

    public VaultService()
    {
        _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _debounce.Tick += (_, _) => FlushChanges();
    }

    // ------------------------------------------------------------------ open / index

    public async Task OpenAsync(string root)
    {
        Close();
        RootPath = Path.GetFullPath(root);
        await Task.Run(() =>
        {
            foreach (var file in EnumerateFiles(RootPath).Where(LanguageService.IsMarkdown))
                IndexFile(file);
        });

        _watcher = new FileSystemWatcher(RootPath)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite,
            EnableRaisingEvents = true,
        };
        _watcher.Changed += OnFsEvent;
        _watcher.Created += OnFsEvent;
        _watcher.Deleted += OnFsEvent;
        _watcher.Renamed += (s, e) => { QueueChange(e.OldFullPath); QueueChange(e.FullPath); };
    }

    public void Close()
    {
        _watcher?.Dispose();
        _watcher = null;
        _notes.Clear();
        RootPath = null;
    }

    public void Dispose() => Close();

    public static IEnumerable<string> EnumerateFiles(string root)
    {
        var stack = new Stack<string>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            string dir = stack.Pop();
            string[] files, dirs;
            try
            {
                files = Directory.GetFiles(dir);
                dirs = Directory.GetDirectories(dir);
            }
            catch { continue; } // access denied etc.

            foreach (var f in files) yield return f;
            foreach (var d in dirs)
                if (!IgnoredFolders.Contains(Path.GetFileName(d)))
                    stack.Push(d);
        }
    }

    public static bool IsIgnoredPath(string path) =>
        AtomicFile.IsTempFile(path) || path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(IgnoredFolders.Contains);

    /// <summary>(Re)reads one file into the index. Safe to call from any thread.</summary>
    public void IndexFile(string path)
    {
        if (!LanguageService.IsMarkdown(path)) return;
        try
        {
            if (!File.Exists(path)) { _notes.TryRemove(path, out _); return; }
            UpdateNote(path, File.ReadAllText(path));
        }
        catch (IOException) { /* file locked mid-write; the watcher will fire again */ }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>Update the index from text we already have (e.g. after saving from the editor).</summary>
    public void UpdateNote(string path, string content)
    {
        var note = _notes.GetOrAdd(path, p => new NoteInfo { Path = p, Name = Path.GetFileNameWithoutExtension(p) });
        note.Name = Path.GetFileNameWithoutExtension(path);
        note.Content = content;
        note.Modified = DateTime.Now;
        note.Tags = ExtractTags(content);
        note.Links = new HashSet<string>(
            WikiLinkRegex().Matches(content).Select(m => m.Groups["target"].Value.Trim()),
            StringComparer.OrdinalIgnoreCase);
    }

    public void RemoveNote(string path) => _notes.TryRemove(path, out _);

    // ------------------------------------------------------------------ parsing helpers

    [GeneratedRegex(@"!?\[\[(?<target>[^\]\|#\^]+)(?<heading>#[^\]\|]*)?(\|(?<alias>[^\]]*))?\]\]")]
    public static partial Regex WikiLinkRegex();

    /// <summary>[text](target), not ![pictures](x); the target may be in &lt;angle brackets&gt; and have a "title" after it.</summary>
    [GeneratedRegex(@"(?<!!)\[(?<text>[^\]\n]*)\]\((<(?<target>[^>\n]+)>|(?<target>[^)\s]+))[^)\n]*\)")]
    public static partial Regex MarkdownLinkRegex();

    [GeneratedRegex(@"(?<=^|\s)#(?<tag>[\p{L}_][\p{L}\p{N}_/\-]*)")]
    public static partial Regex TagRegex();

    /// <summary>Tags from the text body (skipping code) plus a YAML front-matter "tags:" line.</summary>
    public static HashSet<string> ExtractTags(string content)
    {
        var tags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool inFence = false;
        bool inFrontMatter = false;
        int lineNo = 0;
        foreach (var rawLine in content.Split('\n'))
        {
            string line = rawLine.TrimEnd('\r');
            lineNo++;
            if (lineNo == 1 && line.Trim() == "---") { inFrontMatter = true; continue; }
            if (inFrontMatter)
            {
                if (line.Trim() == "---") { inFrontMatter = false; continue; }
                var fm = Regex.Match(line, @"^tags\s*:\s*\[?(?<list>.*?)\]?\s*$", RegexOptions.IgnoreCase);
                if (fm.Success)
                    foreach (var t in fm.Groups["list"].Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        tags.Add(t.TrimStart('#').Trim('"', '\''));
                continue;
            }
            string trimmed = line.TrimStart();
            if (trimmed.StartsWith("```") || trimmed.StartsWith("~~~")) { inFence = !inFence; continue; }
            if (inFence) continue;
            foreach (Match m in TagRegex().Matches(StripInlineCode(line)))
                tags.Add(m.Groups["tag"].Value);
        }
        return tags;
    }

    public static string StripInlineCode(string line) => Regex.Replace(line, "`[^`]*`", m => new string(' ', m.Length));

    // ------------------------------------------------------------------ queries

    /// <summary>Resolves a [[wiki link]] target to a file path. Matches by file name or vault-relative path.</summary>
    public string? ResolveLink(string target)
    {
        if (RootPath is null || string.IsNullOrWhiteSpace(target)) return null;
        target = target.Trim().Replace('\\', '/');

        // Exact relative path (with or without .md)
        foreach (var candidate in new[] { target, target + ".md" })
        {
            var full = Path.GetFullPath(Path.Combine(RootPath, candidate));
            if (File.Exists(full)) return full;
        }

        // By file name (shortest path wins, like Obsidian)
        string name = Path.GetFileName(target);
        string nameNoExt = Path.GetFileNameWithoutExtension(target);
        var note = _notes.Values
            .Where(n => string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase)
                     || string.Equals(n.Name, nameNoExt, StringComparison.OrdinalIgnoreCase) && name.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            .OrderBy(n => n.Path.Length)
            .FirstOrDefault();
        if (note is not null) return note.Path;

        // Non-markdown file anywhere in the vault (images for ![[embeds]])
        if (Path.HasExtension(name))
            return EnumerateFiles(RootPath).FirstOrDefault(f => string.Equals(Path.GetFileName(f), name, StringComparison.OrdinalIgnoreCase));

        return null;
    }

    public IEnumerable<NoteInfo> GetBacklinks(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        string rel = RelativePath(path).Replace('\\', '/');
        string relNoExt = rel.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? rel[..^3] : rel;
        return _notes.Values
            .Where(n => !string.Equals(n.Path, path, StringComparison.OrdinalIgnoreCase))
            .Where(n => n.Links.Any(l =>
                string.Equals(l, name, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(l.Replace('\\', '/'), relNoExt, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(l.Replace('\\', '/'), rel, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(n => n.Name);
    }

    public IEnumerable<(string Tag, int Count)> GetTags() =>
        _notes.Values.SelectMany(n => n.Tags)
            .GroupBy(t => t, StringComparer.OrdinalIgnoreCase)
            .Select(g => (g.First(), g.Count()))
            .OrderByDescending(t => t.Item2).ThenBy(t => t.Item1);

    public IEnumerable<NoteInfo> NotesWithTag(string tag) =>
        _notes.Values.Where(n => n.Tags.Contains(tag) || n.Tags.Any(t => t.StartsWith(tag + "/", StringComparison.OrdinalIgnoreCase)))
            .OrderBy(n => n.Name);

    public string RelativePath(string path) => RootPath is null ? path : Path.GetRelativePath(RootPath, path);

    /// <summary>Full-text search over every text file in the vault. Runs on a background thread.</summary>
    public Task<List<SearchMatch>> SearchAsync(string query, bool matchCase, bool regex, CancellationToken ct, int maxResults = 2000)
    {
        string? root = RootPath;
        return Task.Run(() =>
        {
            var results = new List<SearchMatch>();
            if (root is null || string.IsNullOrWhiteSpace(query)) return results;

            Regex pattern;
            try
            {
                pattern = new Regex(regex ? query : Regex.Escape(query),
                    (matchCase ? RegexOptions.None : RegexOptions.IgnoreCase) | RegexOptions.CultureInvariant,
                    TimeSpan.FromMilliseconds(200));
            }
            catch (ArgumentException) { return results; } // half-typed regex

            foreach (var file in EnumerateFiles(root).Where(LanguageService.IsTextFile))
            {
                ct.ThrowIfCancellationRequested();
                string text;
                if (_notes.TryGetValue(file, out var note)) text = note.Content;
                else
                {
                    try
                    {
                        if (new FileInfo(file).Length > 2_000_000) continue; // skip huge files
                        text = File.ReadAllText(file);
                    }
                    catch { continue; }
                }

                var lines = text.Split('\n');
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i].TrimEnd('\r');
                    try
                    {
                        foreach (Match m in pattern.Matches(line))
                        {
                            if (m.Length == 0) break;
                            results.Add(new SearchMatch(file, i + 1, m.Index, m.Length, line));
                            if (results.Count >= maxResults) return results;
                        }
                    }
                    catch (RegexMatchTimeoutException) { break; }
                }
            }
            return results;
        }, ct);
    }

    // ------------------------------------------------------------------ file watcher

    private void OnFsEvent(object sender, FileSystemEventArgs e) => QueueChange(e.FullPath);

    private void QueueChange(string path)
    {
        if (IsIgnoredPath(path)) return;
        lock (_pendingLock) _pendingChanges.Add(path);
        // FileSystemWatcher fires on a thread-pool thread; hop to the UI thread to (re)start the debounce timer.
        _debounce.Dispatcher.BeginInvoke(() => { _debounce.Stop(); _debounce.Start(); });
    }

    private void FlushChanges()
    {
        _debounce.Stop();
        string[] changed;
        lock (_pendingLock)
        {
            changed = _pendingChanges.ToArray();
            _pendingChanges.Clear();
        }
        if (changed.Length == 0) return;

        foreach (var path in changed)
        {
            if (Directory.Exists(path))
            {
                foreach (var f in EnumerateFiles(path).Where(LanguageService.IsMarkdown)) IndexFile(f);
            }
            else if (File.Exists(path))
            {
                IndexFile(path);
            }
            else
            {
                // Deleted: drop the file, or everything under a deleted folder.
                foreach (var key in _notes.Keys.Where(k => k.Equals(path, StringComparison.OrdinalIgnoreCase)
                             || k.StartsWith(path + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)).ToList())
                    _notes.TryRemove(key, out _);
            }
        }
        FilesChanged?.Invoke(changed);
    }
}
