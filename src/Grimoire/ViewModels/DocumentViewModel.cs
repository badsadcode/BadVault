using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Grimoire.Editor;
using Grimoire.Services;
using ICSharpCode.AvalonEdit.Document;

namespace Grimoire.ViewModels;

public enum ViewMode { Edit, Split, Preview }

/// <summary>What a document view model can ask its view to do. Implemented by DocumentView.</summary>
public interface IDocumentHost
{
    void GoTo(int line, int column = 1, int selectLength = 0);
    void InsertText(string text);
    void FocusEditor();
    void ApplySettings();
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
            if (e.PropertyName == nameof(UndoStack.IsOriginalFile)) IsDirty = !Document.UndoStack.IsOriginalFile;
        };
        _viewMode = IsMarkdown ? ViewMode.Split : ViewMode.Edit;

        _autoSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Max(1, owner.Settings.AutoSaveDelaySeconds)) };
        _autoSaveTimer.Tick += (_, _) =>
        {
            _autoSaveTimer.Stop();
            if (IsDirty && Owner.Settings.AutoSave) Save();
        };

        _analysisTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _analysisTimer.Tick += (_, _) => { _analysisTimer.Stop(); Analyze(); };

        Document.TextChanged += (_, _) =>
        {
            _analysisTimer.Stop(); _analysisTimer.Start();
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
    public bool ShowsEditor => ViewMode != ViewMode.Preview || !IsMarkdown;
    public bool ShowsPreview => IsMarkdown && ViewMode != ViewMode.Edit;

    partial void OnViewModeChanged(ViewMode value)
    {
        OnPropertyChanged(nameof(ShowsEditor));
        OnPropertyChanged(nameof(ShowsPreview));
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
        var bytes = File.ReadAllBytes(path);
        _lastKnownWriteUtc = File.GetLastWriteTimeUtc(path);
        _hasBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    public bool Save()
    {
        try
        {
            string text = Document.Text;
            File.WriteAllText(FilePath, text, new UTF8Encoding(_hasBom));
            _lastKnownWriteUtc = File.GetLastWriteTimeUtc(FilePath);
            Document.UndoStack.MarkAsOriginalFile();
            IsDirty = false;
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
            Owner.ShowToast($"⚠ {FileName} changed on disk, but you have unsaved edits. Keeping yours.");
            return false;
        }

        string text = Load(FilePath);
        if (text == Document.Text) return false;
        Document.Text = text;
        Document.UndoStack.MarkAsOriginalFile();
        IsDirty = false;
        return true;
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
    }

    [RelayCommand]
    private void CycleViewMode()
    {
        if (!IsMarkdown) return;
        ViewMode = ViewMode switch { ViewMode.Edit => ViewMode.Split, ViewMode.Split => ViewMode.Preview, _ => ViewMode.Edit };
    }
}
