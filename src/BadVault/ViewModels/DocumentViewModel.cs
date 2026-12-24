using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using BadVault.Editor;
using BadVault.Services;
using ICSharpCode.AvalonEdit.Document;

namespace BadVault.ViewModels;

/// <summary>Edit = source, Split = source + preview, Preview = reading, Write = WYSIWYG (Milkdown) on the same Markdown.</summary>
public enum ViewMode { Edit, Split, Preview, Write }

/// <summary>What a document view model can ask its view to do. Implemented by DocumentView.</summary>
public interface IDocumentHost
{
    void GoTo(int line, int column = 1, int selectLength = 0);
    void InsertText(string text);
    /// <summary>A link to a moment in a video, at the caret. Leaves the keyboard where it is, and replaces nothing.</summary>
    void InsertTimeLink(string text, string href);
    /// <summary>A picture (its Markdown), on a line of its own. Leaves the keyboard where it is too.</summary>
    void InsertPicture(string markdown);
    void FocusEditor();
    /// <summary>A picture's file changed: show it as it is now.</summary>
    void RefreshPictures();
    void ApplySettings();
    void ShowFind();
    void ShowFindReplace();
    void ScrollPreviewToHeading(string heading);
}

/// <summary>
/// One open file (a tab). Owns the AvalonEdit TextDocument, so undo history and text
/// live here while the view only displays them.
/// </summary>
public sealed partial class DocumentViewModel : ObservableObject
{
    private readonly DispatcherTimer _autoSaveTimer;
    private readonly DispatcherTimer _analysisTimer;
    private readonly DispatcherTimer _draftTimer;
    private DateTime _lastKnownWriteUtc;
    private bool _hasBom;

    public MainViewModel Owner { get; }
    public TextDocument Document { get; }
    public LanguageInfo Language { get; private set; }
    public IDocumentHost? Host { get; set; }
    public ObservableCollection<OutlineItem> Outline { get; } = new();

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(FileName), nameof(Title), nameof(FolderHint))] private string _filePath;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Title))] private bool _isDirty;
    [ObservableProperty] private bool _isActive;
    [ObservableProperty] private ViewMode _viewMode;
    [ObservableProperty] private int _caretLine = 1;
    [ObservableProperty] private int _caretColumn = 1;
    [ObservableProperty] private int _selectionLength;
    [ObservableProperty] private int _wordCount;
    [ObservableProperty] private int _lineCount;
    [ObservableProperty] private int _readingMinutes;

    /// <summary>Raised after text settles (debounced). The view uses it to refresh preview + folding.</summary>
    public event Action? TextSettled;

    public DocumentViewModel(MainViewModel owner, string path)
    {
        Owner = owner;
        _filePath = path;
        Language = LanguageService.FromPath(path);
        Document = new TextDocument(Load(path)) { FileName = path };
        Document.UndoStack.MarkAsOriginalFile();
        Document.UndoStack.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(UndoStack.IsOriginalFile)) return;
            IsDirty = !Document.UndoStack.IsOriginalFile;
            if (!IsDirty) Owner.Drafts.Delete(FilePath);   // undone back to the saved text: nothing to recover
        };
        _viewMode = IsMarkdown && Enum.TryParse<ViewMode>(owner.Settings.DefaultNoteView, out var start) ? start
                  : IsMarkdown ? ViewMode.Split : ViewMode.Edit;

        _autoSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Max(1, owner.Settings.AutoSaveDelaySeconds)) };
        _autoSaveTimer.Tick += (_, _) =>
        {
            _autoSaveTimer.Stop();
            if (IsDirty && Owner.Settings.AutoSave) Save();
        };

        _analysisTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _analysisTimer.Tick += (_, _) => { _analysisTimer.Stop(); Analyze(); };

        // Crash insurance: mirror unsaved text to a draft shortly after typing pauses.
        _draftTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        _draftTimer.Tick += (_, _) => { _draftTimer.Stop(); WriteDraft(); };

        Document.TextChanged += (_, _) =>
        {
            _analysisTimer.Stop(); _analysisTimer.Start();
            _draftTimer.Stop(); _draftTimer.Start();
            if (Owner.Settings.AutoSave) { _autoSaveTimer.Stop(); _autoSaveTimer.Start(); }
        };

        Analyze();
    }

    public string FileName => Path.GetFileName(FilePath);
    public string Title => (IsMarkdown ? Path.GetFileNameWithoutExtension(FilePath) : FileName);
    public string FolderHint => Owner.Vault.IsOpen ? Path.GetDirectoryName(Owner.Vault.RelativePath(FilePath)) ?? "" : Path.GetDirectoryName(FilePath) ?? "";
    public bool IsMarkdown => Language.Id == "markdown";
    public string Glyph => Language.Glyph;
    public System.Windows.Media.Brush GlyphBrush => BrushCache.Get(Language.Color);
    /// <summary>Theme switched: the tab's glyph colour may change.</summary>
    public void RefreshGlyph() => OnPropertyChanged(nameof(GlyphBrush));

    public bool ShowsEditor => !IsMarkdown || ViewMode is ViewMode.Edit or ViewMode.Split;
    public bool ShowsPreview => IsMarkdown && ViewMode is ViewMode.Split or ViewMode.Preview;
    public bool ShowsWrite => IsMarkdown && ViewMode == ViewMode.Write;

    partial void OnViewModeChanged(ViewMode value)
    {
        OnPropertyChanged(nameof(ShowsEditor));
        OnPropertyChanged(nameof(ShowsPreview));
        OnPropertyChanged(nameof(ShowsWrite));
    }

    partial void OnFilePathChanged(string? oldValue, string newValue)
    {
        // Renamed: the draft belongs to the new path now.
        if (oldValue is not null) Owner.Drafts.Delete(oldValue);
        if (IsDirty) WriteDraft();
    }

    partial void OnFilePathChanged(string value)
    {
        Document.FileName = value;
        var lang = LanguageService.FromPath(value);
        if (lang != Language)
        {
            Language = lang;
            OnPropertyChanged(nameof(Language));
            OnPropertyChanged(nameof(IsMarkdown));
            OnPropertyChanged(nameof(Glyph));
            OnPropertyChanged(nameof(GlyphBrush));
            Host?.ApplySettings();
        }
    }

    // ------------------------------------------------------------------ load / save

    private string Load(string path)
    {
        _lastKnownWriteUtc = File.GetLastWriteTimeUtc(path);
        return AtomicFile.ReadAllText(path, out _hasBom);
    }

    /// <summary>
    /// Saves atomically. The version being overwritten goes to local history first: routine saves are
    /// throttled (autosave runs every few seconds), <paramref name="forceSnapshot"/> always keeps one.
    /// </summary>
    public bool Save(string snapshotReason = "save", bool forceSnapshot = false)
    {
        try
        {
            string text = Document.Text;
            if (File.Exists(FilePath))
            {
                bool external = File.GetLastWriteTimeUtc(FilePath) != _lastKnownWriteUtc;
                string onDisk = AtomicFile.ReadAllText(FilePath);
                if (onDisk != text)
                    Owner.Snapshots.Take(FilePath, onDisk, external ? "external" : snapshotReason, force: external || forceSnapshot);
            }
            AtomicFile.WriteAllText(FilePath, text, new UTF8Encoding(_hasBom));
            _lastKnownWriteUtc = File.GetLastWriteTimeUtc(FilePath);
            Document.UndoStack.MarkAsOriginalFile();
            IsDirty = false;
            _draftTimer.Stop();
            Owner.Drafts.Delete(FilePath);
            if (IsMarkdown) Owner.OnNoteSaved(FilePath, text);
            return true;
        }
        catch (Exception ex)
        {
            Owner.ShowToast($"⚠ Couldn't save {FileName}: {ex.Message}");
            return false;
        }
    }

    /// <summary>Called when the file watcher reports a change. Returns true if we reloaded.</summary>
    public bool ReloadIfChangedOnDisk()
    {
        if (!File.Exists(FilePath)) return false;
        var stamp = File.GetLastWriteTimeUtc(FilePath);
        if (stamp == _lastKnownWriteUtc) return false; // our own save

        if (IsDirty)
        {
            _lastKnownWriteUtc = stamp; // ask only once per external change
            // Our next save will overwrite their version, so keep it in history first.
            try { Owner.Snapshots.Take(FilePath, AtomicFile.ReadAllText(FilePath), "external", force: true); } catch (IOException) { }
            Owner.ShowToast($"⚠ {FileName} changed on disk, but you have unsaved edits. Keeping yours; the other version is in History.");
            return false;
        }

        string text = Load(FilePath);
        if (text == Document.Text) return false;
        // Keep what we had (it was on disk until a moment ago) and make the reload undoable.
        Owner.Snapshots.Take(FilePath, Document.Text, "before-external", force: true);
        ReplaceAll(text);
        Document.UndoStack.MarkAsOriginalFile();
        IsDirty = false;
        return true;
    }

    /// <summary>Puts recovered draft text into the editor as one undoable edit (Ctrl+Z shows the saved version).</summary>
    public void ApplyRecoveredText(string text) => ReplaceAll(text);

    /// <summary>Restores an older version from history, as an unsaved, undoable edit.</summary>
    public void RestoreVersion(string text)
    {
        Owner.Snapshots.Take(FilePath, Document.Text, "before-restore", force: true);
        ReplaceAll(text);
    }

    /// <summary>Replaces the whole text as a single undo step instead of wiping the undo history.</summary>
    public void ReplaceAll(string text)
    {
        if (text == Document.Text) return;
        Document.Replace(0, Document.TextLength, text);
    }

    private void WriteDraft()
    {
        if (!IsDirty) return;
        Owner.Drafts.Write(new Draft(FilePath, DateTime.UtcNow, File.Exists(FilePath) ? _lastKnownWriteUtc : null, Document.Text));
    }

    // ------------------------------------------------------------------ analysis (outline, counts)

    private void Analyze()
    {
        string text = Document.Text;
        LineCount = Document.LineCount;
        if (IsMarkdown)
        {
            WordCount = Regex.Matches(text, @"[\p{L}\p{N}'’-]+").Count;
            ReadingMinutes = Math.Max(1, (int)Math.Round(WordCount / 220.0));
        }

        var items = OutlineProvider.Build(Language.Id, text);
        if (!items.SequenceEqual(Outline))
        {
            Outline.Clear();
            foreach (var i in items) Outline.Add(i);
        }
        TextSettled?.Invoke();
    }

    public void StopTimers()
    {
        _autoSaveTimer.Stop();
        _analysisTimer.Stop();
        _draftTimer.Stop();
    }

    [RelayCommand]
    private void CycleViewMode()
    {
        if (!IsMarkdown) return;
        ViewMode = ViewMode switch { ViewMode.Edit => ViewMode.Split, ViewMode.Split => ViewMode.Preview, ViewMode.Preview => ViewMode.Write, _ => ViewMode.Edit };
    }
}
