using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using BadVault.Services;

namespace BadVault.ViewModels;

/// <summary>
/// Ctrl+P / Ctrl+Shift+P. One text box, many modes, picked by the first character:
///   (nothing) files      >  commands      #  tags      @  outline of current file
///   :  go to line        !  music         template mode is internal (Insert Template)
/// </summary>
public sealed partial class CommandPaletteViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly string _fixedMode;
    private List<string>? _fileCache;

    public ObservableCollection<PaletteItem> Items { get; } = new();

    [ObservableProperty] private string _query;
    [ObservableProperty] private PaletteItem? _selectedItem;
    [ObservableProperty] private string _hint = "";

    /// <summary>Set when an item has run and the palette should close.</summary>
    public event Action? Done;

    public CommandPaletteViewModel(MainViewModel main, string initial)
    {
        _main = main;
        _fixedMode = initial == "template" ? "template" : "";
        _query = initial == "template" ? "" : initial;
        Refresh();
    }

    partial void OnQueryChanged(string value) => Refresh();

    public void Run(PaletteItem? item)
    {
        item ??= SelectedItem;
        if (item is null) return;
        _ran = true;
        Done?.Invoke();
        item.Execute();
    }

    // Theme rows preview the theme while highlighted; closing without running one puts the saved theme back.
    private bool _previewing, _ran;

    partial void OnSelectedItemChanged(PaletteItem? value)
    {
        if (value?.PreviewTheme is { } theme) { _main.PreviewTheme(theme); _previewing = true; }
        else if (_previewing) { _main.EndThemePreview(); _previewing = false; }
    }

    /// <summary>The palette window is closing.</summary>
    public void Closed()
    {
        if (_previewing && !_ran) _main.EndThemePreview();
    }

    public void Move(int delta)
    {
        if (Items.Count == 0) return;
        int i = SelectedItem is null ? -1 : Items.IndexOf(SelectedItem);
        SelectedItem = Items[Math.Clamp(i + delta, 0, Items.Count - 1)];
    }

    private void Refresh()
    {
        IEnumerable<PaletteItem> results;
        string q = Query;

        if (_fixedMode == "template") { results = Templates(q); Hint = "Insert template into the current note"; }
        else if (q.StartsWith('>')) { results = Commands(q[1..].Trim()); Hint = "Run a command"; }
        else if (q.StartsWith('#')) { results = TagItems(q[1..].Trim()); Hint = "Jump to a tag"; }
        else if (q.StartsWith('@')) { results = OutlineItems(q[1..].Trim()); Hint = "Go to a heading / symbol in this file"; }
        else if (q.StartsWith(':')) { results = LineItem(q[1..].Trim()); Hint = "Go to line"; }
        else if (q.StartsWith('!')) { results = MusicItems(q[1..].Trim()); Hint = "Play a track"; }
        else { results = Files(q.Trim()); Hint = "Files  ·  > commands  ·  # tags  ·  @ symbols  ·  : line  ·  ! music"; }

        Items.Clear();
        foreach (var item in results.Take(80)) Items.Add(item);
        SelectedItem = Items.FirstOrDefault();
    }

    // ------------------------------------------------------------------ providers

    private IEnumerable<PaletteItem> Commands(string q) =>
        Ranked(_main.AllCommands, c => c.Title, q)
            .Select(x => new PaletteItem
            {
                Title = x.item.Title, Shortcut = x.item.Shortcut, Glyph = x.item.Glyph, Execute = x.item.Execute, Score = x.score,
                PreviewTheme = x.item.PreviewTheme,
            });

    private IEnumerable<PaletteItem> Files(string q)
    {
        if (!_main.Vault.IsOpen) return new[] { new PaletteItem { Title = "Open a vault…", Glyph = Icons.Vault, Execute = () => _main.OpenVaultCommand.Execute(null) } };
        _fileCache ??= VaultService.EnumerateFiles(_main.Vault.RootPath!)
            .Select(_main.Vault.RelativePath)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();

        IEnumerable<string> paths;
        if (q.Length == 0)
        {
            // Recent files first, then everything else.
            var recent = _main.Settings.RecentFiles.Where(File.Exists).Select(_main.Vault.RelativePath)
                .Where(p => !p.StartsWith("..")).ToList();
            paths = recent.Concat(_fileCache.Except(recent, StringComparer.OrdinalIgnoreCase));
        }
        else
        {
            paths = Ranked(_fileCache, p => p, q).Select(x => x.item);
        }

        var items = paths.Select(rel =>
        {
            string full = Path.Combine(_main.Vault.RootPath!, rel);
            return new PaletteItem
            {
                Title = LanguageService.IsMarkdown(rel) ? Path.GetFileNameWithoutExtension(rel) : Path.GetFileName(rel),
                Detail = Path.GetDirectoryName(rel),
                Glyph = LanguageService.FromPath(rel).Glyph,
                Execute = () => _main.OpenFile(full),
            };
        }).ToList();

        if (q.Length > 0 && !q.Contains('.') && _main.Vault.ResolveLink(q) is null)
            items.Add(new PaletteItem
            {
                Title = $"Create note \"{q}\"",
                Detail = "new note",
                Glyph = Icons.Add,
                Execute = () => _main.OpenNoteLink(q),
            });
        return items;
    }

    private IEnumerable<PaletteItem> TagItems(string q) =>
        Ranked(_main.Vault.GetTags().ToList(), t => t.Tag, q)
            .Select(x => new PaletteItem
            {
                Title = "#" + x.item.Tag,
                Detail = $"{x.item.Count} note{(x.item.Count == 1 ? "" : "s")}",
                Glyph = Icons.Tag,
                Execute = () => _main.OpenTag(x.item.Tag),
            });

    private IEnumerable<PaletteItem> OutlineItems(string q)
    {
        var doc = _main.ActiveDocument;
        if (doc is null) return Enumerable.Empty<PaletteItem>();
        return Ranked(doc.Outline.ToList(), o => o.Title, q, keepOrderWhenEmpty: true)
            .Select(x => new PaletteItem
            {
                Title = new string(' ', x.item.Level * 2) + x.item.Title,
                Detail = $"line {x.item.Line}",
                Glyph = x.item.Glyph,
                Execute = () => doc.Host?.GoTo(x.item.Line),
            });
    }

    private IEnumerable<PaletteItem> LineItem(string q)
    {
        var doc = _main.ActiveDocument;
        if (doc is null) yield break;
        if (int.TryParse(q, out int line))
            yield return new PaletteItem { Title = $"Go to line {line}", Detail = $"of {doc.LineCount}", Glyph = Icons.GoToLine, Execute = () => doc.Host?.GoTo(line) };
        else
            yield return new PaletteItem { Title = $"Type a line number (1 – {doc.LineCount})", Glyph = Icons.GoToLine, Execute = () => { } };
    }

    private IEnumerable<PaletteItem> MusicItems(string q) =>
        Ranked(_main.Music.Tracks.ToList(), t => $"{t.Title} {t.Artist}", q, keepOrderWhenEmpty: true)
            .Select(x => new PaletteItem
            {
                Title = x.item.Title,
                Detail = x.item.Subtitle,
                Glyph = x.item.IsCurrent ? Icons.Play : Icons.Music,
                Execute = () => _main.Music.PlayTrack(x.item),
            });

    private IEnumerable<PaletteItem> Templates(string q)
    {
        var doc = _main.ActiveDocument;
        var files = _main.TemplateFiles().ToList();
        if (files.Count == 0)
            return new[] { new PaletteItem { Title = $"No templates yet. Put .md files in \"{_main.Settings.TemplatesFolder}\"", Glyph = Icons.Info, Execute = () => { } } };
        return Ranked(files, f => Path.GetFileNameWithoutExtension(f), q, keepOrderWhenEmpty: true)
            .Select(x => new PaletteItem
            {
                Title = Path.GetFileNameWithoutExtension(x.item),
                Detail = "template",
                Glyph = Icons.Template,
                Execute = () =>
                {
                    if (doc is null) return;
                    string text = MainViewModel.ApplyTemplate(File.ReadAllText(x.item), doc.Title);
                    doc.Host?.InsertText(text);
                },
            });
    }

    // ------------------------------------------------------------------ fuzzy matching

    private static IEnumerable<(T item, int score)> Ranked<T>(IEnumerable<T> source, Func<T, string> text, string query, bool keepOrderWhenEmpty = false)
    {
        if (query.Length == 0) return source.Select(s => (s, 0));
        var scored = source.Select(s => (item: s, score: FuzzyScore(query, text(s)))).Where(x => x.score > 0);
        return keepOrderWhenEmpty && query.Length == 0 ? scored : scored.OrderByDescending(x => x.score);
    }

    /// <summary>
    /// Subsequence match: every query char must appear in order. Rewards consecutive runs,
    /// matches at word starts, and matches in the file name part. Returns 0 for no match.
    /// </summary>
    public static int FuzzyScore(string query, string candidate)
    {
        int score = 1, qi = 0, run = 0;
        int nameStart = Math.Max(candidate.LastIndexOf('\\'), candidate.LastIndexOf('/')) + 1;
        for (int ci = 0; ci < candidate.Length && qi < query.Length; ci++)
        {
            if (char.ToLowerInvariant(candidate[ci]) != char.ToLowerInvariant(query[qi]))
            {
                run = 0;
                continue;
            }
            int bonus = 1 + run * 3;
            bool wordStart = ci == 0 || " \\/_-.".Contains(candidate[ci - 1]) || (char.IsUpper(candidate[ci]) && char.IsLower(candidate[ci - 1]));
            if (wordStart) bonus += 6;
            if (ci >= nameStart) bonus += 2;
            score += bonus;
            run++;
            qi++;
        }
        if (qi < query.Length) return 0;
        if (candidate.Contains(query, StringComparison.OrdinalIgnoreCase)) score += 20;
        return Math.Max(1, score - candidate.Length / 10); // shorter wins ties
    }
}
