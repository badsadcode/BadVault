using System.IO;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BadVault.Services;
using BadVault.Services.Sketch;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BadVault.ViewModels;

public enum SketchTool { Pen, Highlighter, Eraser, Rub, Lasso }

/// <summary>One of the paper sizes: free (as big as the window, saved cropped to the drawing) or fixed.</summary>
public sealed record SketchPaper(string Name, double Width, double Height)
{
    public bool IsFree => Width <= 0;
    public static readonly SketchPaper[] All =
    [
        new("Free", 0, 0), new("Wide (16:9)", 1600, 900), new("Square", 1200, 1200), new("Page", 1200, 1700),
    ];
}

/// <summary>
/// The Sketchpad: the strokes, undo, the tool and colour, and turning it all into a PNG (with the strokes inside, see
/// <see cref="SketchFile"/>). The window only shows it. Every change is also kept as a draft, so a crash loses nothing.
/// </summary>
public sealed partial class SketchViewModel : ObservableObject
{
    /// <summary>Colours that read well on white paper; the highlighter makes them see-through by itself.</summary>
    public static readonly string[] Colors = ["#1F2328", "#6B7280", "#DC2626", "#EA580C", "#CA8A04", "#16A34A", "#2563EB", "#9333EA"];
    public static readonly double[] Widths = [2, 4, 9];
    private const double Margin = 24; // around a free sketch's drawing

    private readonly AppSettings _settings;
    private readonly string _draftFile;
    private readonly List<StrokeCollection> _history = new();
    private int _at; // which of _history is on the paper
    private bool _replacing;

    /// <summary>What's on the paper. Replaced (not changed) by undo and redo.</summary>
    [ObservableProperty] private StrokeCollection _strokes = new();
    [ObservableProperty] private SketchTool _tool = SketchTool.Pen;
    [ObservableProperty] private string _color;
    [ObservableProperty] private int _widthIndex;
    [ObservableProperty] private SketchPaper _paper;
    [ObservableProperty] private bool _transparent;
    /// <summary>A line under the paper: what just happened, or a tip.</summary>
    [ObservableProperty] private string _hint = "";

    /// <summary>Drawn since it was last saved.</summary>
    public bool IsUnsaved { get; private set; }
    public bool HasDrawing => Strokes.Count > 0;
    public bool CanUndo => _at > 0;
    public bool CanRedo => _at < _history.Count - 1;

    /// <summary>The note the sketch goes into, at its cursor; null when none was open.</summary>
    public DocumentViewModel? Note { get; }
    public string PutInNoteText => Note is null ? "Put in a note" : $"Put in “{Note.Title}”";
    public bool CanPutInNote => Note is not null && _vaultRoot is not null;
    public string PutInNoteTip => Note is null ? "Open a note first: the sketch goes where its cursor is"
        : _vaultRoot is null ? "Open a vault first: sketches are kept with its attachments"
        : $"Saved with the attachments, and put in “{Note.Title}” at the cursor (Ctrl+Enter)";

    private readonly string? _vaultRoot;
    private readonly string _attachments;

    /// <summary>It was saved somewhere: the window can close.</summary>
    public event Action<string>? Saved;

    public SketchViewModel(AppSettings settings, DocumentViewModel? note, string? vaultRoot)
    {
        _settings = settings;
        Note = note is { IsMarkdown: true } ? note : null;
        _vaultRoot = vaultRoot;
        _attachments = settings.AttachmentsFolder;
        _draftFile = Path.Combine(AppSettings.AppDataDir, "sketch-draft.isf");
        _color = Colors.Contains(settings.SketchColor, StringComparer.OrdinalIgnoreCase) || IsHex(settings.SketchColor) ? settings.SketchColor : Colors[0];
        _widthIndex = Math.Clamp(settings.SketchWidth, 0, Widths.Length - 1);
        _paper = SketchPaper.All.FirstOrDefault(p => p.Name == settings.SketchPaper) ?? SketchPaper.All[0];
        _transparent = settings.SketchTransparent;
        _history.Add(new StrokeCollection());
        Watch(Strokes);
        LoadDraft();
    }

    // ------------------------------------------------------------------ settings that stay

    partial void OnColorChanged(string value)
    {
        _settings.SketchColor = value;
        Recolor(value);
        OnPropertyChanged(nameof(DrawingAttributes));
    }

    partial void OnWidthIndexChanged(int value)
    {
        _settings.SketchWidth = value;
        OnPropertyChanged(nameof(DrawingAttributes));
    }

    partial void OnToolChanged(SketchTool value) => OnPropertyChanged(nameof(DrawingAttributes));
    partial void OnPaperChanged(SketchPaper value) => _settings.SketchPaper = value.Name;
    partial void OnTransparentChanged(bool value) => _settings.SketchTransparent = value;

    /// <summary>How the pen (or the highlighter) draws now.</summary>
    public DrawingAttributes DrawingAttributes
    {
        get
        {
            bool highlighter = Tool == SketchTool.Highlighter;
            double size = highlighter ? Widths[WidthIndex] * 3 + 6 : Widths[WidthIndex];
            return new DrawingAttributes
            {
                Color = (Color)ColorConverter.ConvertFromString(Color),
                Width = size,
                Height = size,
                FitToCurve = !highlighter,
                IsHighlighter = highlighter,
                StylusTip = highlighter ? StylusTip.Rectangle : StylusTip.Ellipse,
                IgnorePressure = highlighter,
            };
        }
    }

    public static bool IsHex(string? s) => s is { Length: 7 } && s[0] == '#' && s[1..].All(Uri.IsHexDigit);

    /// <summary>Lines picked with the lasso get a new colour too (not their highlighter-ness).</summary>
    public StrokeCollection? Selection { get; set; }

    private void Recolor(string color)
    {
        if (Selection is not { Count: > 0 } picked) return;
        var c = (Color)ColorConverter.ConvertFromString(color);
        foreach (var s in picked) s.DrawingAttributes.Color = c;
        Commit(force: true); // a new colour doesn't count as a change of the lines themselves
    }

    // ------------------------------------------------------------------ undo

    private void Watch(StrokeCollection strokes) => strokes.StrokesChanged += (_, _) => { if (!_replacing) _changed = true; };
    private bool _changed;

    /// <summary>The paper changed in some way (a line drawn, erased, moved): one step for undo. Called when a gesture ends.</summary>
    public void Commit(bool force = false)
    {
        if (!_changed && !force) return;
        _changed = false;
        _history.RemoveRange(_at + 1, _history.Count - _at - 1);
        _history.Add(Strokes.Clone());
        if (_history.Count > 300) _history.RemoveAt(0);
        _at = _history.Count - 1;
        IsUnsaved = true;
        SaveDraft();
        Changed();
    }

    [RelayCommand(CanExecute = nameof(CanUndo))]
    public void Undo() => Go(_at - 1);

    [RelayCommand(CanExecute = nameof(CanRedo))]
    public void Redo() => Go(_at + 1);

    private void Go(int to)
    {
        if (to < 0 || to >= _history.Count) return;
        _at = to;
        Replace(_history[to].Clone());
        IsUnsaved = true;
        SaveDraft();
        Changed();
    }

    [RelayCommand]
    public void Clear()
    {
        if (!HasDrawing) return;
        Replace(new StrokeCollection());
        _changed = true;
        Commit();
        Hint = "Cleared. Ctrl+Z brings it back.";
    }

    private void Replace(StrokeCollection strokes)
    {
        _replacing = true;
        try
        {
            Watch(strokes);
            Strokes = strokes;
            Selection = null;
        }
        finally { _replacing = false; }
    }

    private void Changed()
    {
        OnPropertyChanged(nameof(HasDrawing));
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
        PutInNoteCommand.NotifyCanExecuteChanged();
        SaveAsCommand.NotifyCanExecuteChanged();
        CopyCommand.NotifyCanExecuteChanged();
    }

    // ------------------------------------------------------------------ the draft

    private void SaveDraft()
    {
        try
        {
            if (!HasDrawing) { File.Delete(_draftFile); return; }
            using var ink = new MemoryStream();
            Strokes.Save(ink, compress: true);
            AtomicFile.WriteAllBytes(_draftFile, ink.ToArray());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private void LoadDraft()
    {
        try
        {
            if (!File.Exists(_draftFile)) return;
            using var file = File.OpenRead(_draftFile);
            var strokes = new StrokeCollection(file);
            if (strokes.Count == 0) return;
            Replace(strokes);
            _history[0] = strokes.Clone();
            IsUnsaved = true;
            Hint = "Your last sketch wasn't saved, so here it is. Clear starts over.";
            Changed();
        }
        catch (Exception ex)
        {
            App.Note("Sketch: the draft couldn't be read", ex); // a damaged draft just isn't there
        }
    }

    /// <summary>Closing without saving: the drawing is gone, draft included.</summary>
    public void Discard()
    {
        try { File.Delete(_draftFile); } catch (IOException) { }
        IsUnsaved = false;
    }

    // ------------------------------------------------------------------ the picture

    /// <summary>Where the picture is cut from the paper: the drawing and a margin (free paper), or the whole paper.</summary>
    public Rect Area(Size freePaper)
    {
        if (!Paper.IsFree) return new Rect(0, 0, Paper.Width, Paper.Height);
        var drawn = Strokes.GetBounds();
        drawn.Inflate(Margin, Margin);
        // Never past the paper's top left: the margin there would only be empty.
        drawn.Intersect(new Rect(-Margin, -Margin, Math.Max(freePaper.Width, drawn.Right) + Margin, Math.Max(freePaper.Height, drawn.Bottom) + Margin));
        return new Rect(Math.Floor(drawn.X), Math.Floor(drawn.Y), Math.Ceiling(drawn.Width), Math.Ceiling(drawn.Height));
    }

    /// <summary>The free paper's size on screen, so a picture of it isn't cut where the paper ends. The window keeps it up to date.</summary>
    public Size FreePaper { get; set; } = new(1200, 800);

    /// <summary>The sketch as a picture (frozen).</summary>
    public BitmapSource Render()
    {
        var area = Area(FreePaper);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            if (!Transparent) dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, area.Width, area.Height));
            dc.PushTransform(new TranslateTransform(-area.X, -area.Y));
            Strokes.Draw(dc);
        }
        var picture = new RenderTargetBitmap(Math.Max(1, (int)area.Width), Math.Max(1, (int)area.Height), 96, 96, PixelFormats.Pbgra32);
        picture.Render(visual);
        picture.Freeze();
        return picture;
    }

    /// <summary>The PNG file: the picture, with the strokes inside.</summary>
    public byte[] ToPng()
    {
        var area = Area(FreePaper);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(Render()));
        using var png = new MemoryStream();
        encoder.Save(png);
        using var ink = new MemoryStream();
        Strokes.Save(ink, compress: true);
        var info = new SketchInfo(Transparent ? "Transparent" : "White", area.X, area.Y, area.Width, area.Height, Paper.Name);
        return SketchFile.WithStrokes(png.ToArray(), info, ink.ToArray());
    }

    private void Done(string where)
    {
        Discard();
        Saved?.Invoke(where);
    }

    /// <summary>Into the attachments folder, and its ![[link]] into the note at the cursor.</summary>
    [RelayCommand(CanExecute = nameof(CanSave))]
    private void PutInNote()
    {
        if (!CanPutInNote || Note is not { Host: { } host } note) { Hint = PutInNoteTip; return; }
        try
        {
            string folder = Path.Combine(_vaultRoot!, _attachments);
            Directory.CreateDirectory(folder);
            string file = ImageImport.UniquePath(folder, SketchFile.NewName(DateTime.Now));
            AtomicFile.WriteAllBytes(file, ToPng());
            host.InsertPicture($"![[{Path.GetFileName(file)}]]");
            Done($"Put in {note.Title}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Hint = "Couldn't save it: " + ex.Message;
        }
    }

    private bool CanSave() => HasDrawing;

    /// <summary>A file somewhere, picked by the window (a dialog); null means cancelled.</summary>
    public Func<string?>? AskWhere { get; set; }

    [RelayCommand(CanExecute = nameof(CanSave))]
    private void SaveAs()
    {
        if (AskWhere?.Invoke() is not { } file) return;
        try
        {
            AtomicFile.WriteAllBytes(file, ToPng());
            Done("Saved " + Path.GetFileName(file));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Hint = "Couldn't save it: " + ex.Message;
        }
    }

    /// <summary>As a picture for other programs (without the strokes: the clipboard has no room for them).</summary>
    [RelayCommand(CanExecute = nameof(CanSave))]
    private void Copy()
    {
        try
        {
            Clipboard.SetImage(Render());
            Hint = "Copied as a picture.";
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            Hint = "The clipboard is busy; try again.";
        }
    }
}
