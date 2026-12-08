using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BadVault.Editor;
using BadVault.Services;
using BadVault.ViewModels;

namespace BadVault.Views;

/// <summary>One row in the History list: the current text, or a saved version.</summary>
public sealed record HistoryEntry(string Title, string Subtitle, Snapshot? Snapshot);

/// <summary>
/// File → History: browse earlier versions of a document, see what changed since each one,
/// and restore one into the editor (as an unsaved, undoable edit).
/// </summary>
public partial class HistoryWindow : Window
{
    private readonly DocumentViewModel _doc;
    private readonly DiffBackgroundRenderer _diffRenderer = new();
    private readonly DiffDimmer _dimmer = new();
    private string? _selectedText;

    /// <summary>Set when the user restored a version, so the caller can report it.</summary>
    public Snapshot? Restored { get; private set; }

    public HistoryWindow(DocumentViewModel doc)
    {
        InitializeComponent();
        _doc = doc;
        FileText.Text = doc.Owner.Vault.IsOpen ? doc.Owner.Vault.RelativePath(doc.FilePath) : doc.FilePath;
        Viewer.TextArea.TextView.BackgroundRenderers.Add(_diffRenderer);
        Viewer.TextArea.TextView.LineTransformers.Add(_dimmer);
        Viewer.TextArea.SelectionBrush = (Brush)FindResource("SelectionBrush");
        EmptyText.Text =
            $"BadVault keeps a version before a save overwrites this file (at most every {doc.Owner.Settings.HistoryIntervalMinutes} minutes), " +
            "whenever it changes outside the app, and before restores and link updates.";
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Load();
    }

    private void Load()
    {
        var entries = new List<HistoryEntry> { new("Current text", "What's in the editor now", null) };
        var now = DateTime.Now;
        foreach (var s in _doc.Owner.Snapshots.List(_doc.FilePath))
        {
            var local = s.TakenUtc.ToLocalTime();
            entries.Add(new HistoryEntry(FormatWhen(local, now), $"{Ago(now - local)} · {s.ReasonText}", s));
        }
        VersionList.ItemsSource = entries;
        bool any = entries.Count > 1;
        EmptyState.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        Viewer.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        VersionList.SelectedIndex = any ? 1 : 0;
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e) => Render();
    private void OnModeChanged(object sender, RoutedEventArgs e) { if (IsLoaded) Render(); }

    private void Render()
    {
        if (VersionList.SelectedItem is not HistoryEntry entry) return;
        bool isCurrent = entry.Snapshot is null;
        _selectedText = isCurrent ? _doc.Document.Text : SafeRead(entry.Snapshot!);
        RestoreButton.IsEnabled = !isCurrent && _selectedText is not null;
        CopyButton.IsEnabled = _selectedText is not null;

        if (_selectedText is null)
        {
            ShowPlain("This version couldn't be read. It may have been deleted.", highlight: false);
            StatsText.Text = "";
            return;
        }

        var diff = LineDiff.Compute(_selectedText, _doc.Document.Text);
        var (added, removed) = LineDiff.Stats(diff);
        StatsText.Inlines.Clear();
        if (isCurrent) StatsText.Inlines.Add(new System.Windows.Documents.Run("Current text") { Foreground = (Brush)FindResource("TextDim") });
        else if (added == 0 && removed == 0) StatsText.Inlines.Add(new System.Windows.Documents.Run("Same as now") { Foreground = (Brush)FindResource("TextDim") });
        else
        {
            StatsText.Inlines.Add(new System.Windows.Documents.Run($"+{added}") { Foreground = (Brush)FindResource("Success") });
            StatsText.Inlines.Add(new System.Windows.Documents.Run("  "));
            StatsText.Inlines.Add(new System.Windows.Documents.Run($"−{removed}") { Foreground = (Brush)FindResource("Danger") });
            StatsText.Inlines.Add(new System.Windows.Documents.Run("  lines since this version") { Foreground = (Brush)FindResource("TextDim") });
        }

        if (ChangesMode.IsChecked == true && !isCurrent)
        {
            var (text, rows) = DiffText.Build(diff);
            Viewer.SyntaxHighlighting = null;
            Viewer.Text = rows.Length == 0 ? "" : text;
            _diffRenderer.Rows = rows;
            _dimmer.Rows = rows;
        }
        else ShowPlain(_selectedText, highlight: true);
        Viewer.ScrollToHome();
        Viewer.TextArea.TextView.InvalidateLayer(_diffRenderer.Layer);
    }

    private void ShowPlain(string text, bool highlight)
    {
        _diffRenderer.Rows = [];
        _dimmer.Rows = [];
        Viewer.SyntaxHighlighting = highlight ? LanguageService.GetHighlighting(_doc.Language) : null;
        Viewer.Text = text;
    }

    private static string? SafeRead(Snapshot s)
    {
        try { return AtomicFile.ReadAllText(s.StoragePath); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { return null; }
    }

    private void OnRestore(object sender, RoutedEventArgs e)
    {
        if (VersionList.SelectedItem is not HistoryEntry { Snapshot: { } snap } entry || _selectedText is null) return;
        _doc.RestoreVersion(_selectedText);
        Restored = snap;
        _doc.Owner.ShowToast($"↩ Restored the version from {entry.Title}. Ctrl+Z undoes it.");
        Close();
    }

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        if (_selectedText is null) return;
        try { Clipboard.SetText(_selectedText); _doc.Owner.ShowToast("📋 Copied"); }
        catch (System.Runtime.InteropServices.ExternalException) { /* clipboard busy */ }
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    private void OnDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    // ------------------------------------------------------------------ time formatting

    internal static string FormatWhen(DateTime local, DateTime now)
    {
        if (local.Date == now.Date) return $"Today {local:HH:mm}";
        if (local.Date == now.Date.AddDays(-1)) return $"Yesterday {local:HH:mm}";
        if (local.Year == now.Year) return local.ToString("ddd d MMM HH:mm");
        return local.ToString("d MMM yyyy HH:mm");
    }

    internal static string Ago(TimeSpan t) => t.TotalSeconds switch
    {
        < 60 => "just now",
        < 3600 => $"{(int)t.TotalMinutes} min ago",
        < 86400 => $"{(int)t.TotalHours} h ago",
        < 2 * 86400 => "yesterday",
        _ => $"{(int)t.TotalDays} days ago",
    };
}
