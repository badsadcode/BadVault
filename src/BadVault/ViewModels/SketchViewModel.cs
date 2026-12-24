using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BadVault.Services;
using BadVault.Services.Sketch;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BadVault.ViewModels;

public enum SketchTool { Pen, Highlighter, Eraser, Rub, Lasso, Line, Arrow, Box, Circle, Text }

/// <summary>One of the paper sizes: free (as big as the window, saved cropped to the drawing) or fixed.</summary>
public sealed record SketchPaper(string Name, double Width, double Height)
{
    public bool IsFree => Width <= 0;
    public const string PictureName = "Picture";
    /// <summary>The paper is a picture (<see cref="SketchViewModel.Picture"/>), at its own size.</summary>
    public bool IsPicture => Name == PictureName;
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
    private static readonly double[] TextSizes = [18, 28, 44]; // the same three buttons
    private const double Margin = 24; // around a free sketch's drawing

    private readonly AppSettings _settings;
    private readonly string _draftFile, _draftPicture, _draftAbout;
    private readonly List<StrokeCollection> _history = new();
    private int _at; // which of _history is on the paper
    private bool _replacing;
    private int _cleanAt; // where in _history nothing is unsaved; -1 when that's gone
    private bool _starting = true;

    /// <summary>What's on the paper. Replaced (not changed) by undo and redo.</summary>
    [ObservableProperty] private StrokeCollection _strokes = new();
    [ObservableProperty] private SketchTool _tool = SketchTool.Pen;
    [ObservableProperty] private string _color;
    [ObservableProperty] private int _widthIndex;
    [ObservableProperty] private SketchPaper _paper;
    [ObservableProperty] private bool _transparent;
    /// <summary>Dots on the paper that shapes and texts snap to. Only on screen, never in the picture.</summary>
    [ObservableProperty] private bool _grid;
    /// <summary>On a dark theme: show the paper dark. Only on screen.</summary>
    [ObservableProperty] private bool _darkPaper;
    /// <summary>A line under the paper: what just happened, or a tip.</summary>
    [ObservableProperty] private string _hint = "";

    /// <summary>Drawn since it was last saved.</summary>
    public bool IsUnsaved => _at != _cleanAt || _changedPaper;
    private bool _changedPaper;

    // ---- the file it came from

    /// <summary>The sketch or picture that was opened; null for a new sketch.</summary>
    public SketchSource? Source { get; private set; }

    /// <summary>The picture that is the paper, and its file as it was. Null on plain paper.</summary>
    public BitmapSource? Picture { get; private set; }
    private byte[]? _pictureBytes;
    private SketchPaper? _picturePaper;

    public IReadOnlyList<SketchPaper> Papers => _picturePaper is { } p ? [p, .. SketchPaper.All] : SketchPaper.All;

    /// <summary>The big button: put a new sketch in the note, save an opened sketch, or save a copy of a drawn-on picture.</summary>
    public IRelayCommand PrimaryCommand => Source is null ? PutInNoteCommand : SaveHereCommand;
    public string PrimaryText => Source is null ? PutInNoteText : Source.IsSketch ? "Save" : "Save a copy";
    public bool CanPrimary => Source is not null || CanPutInNote;
    public string PrimaryTip => Source is null ? PutInNoteTip
        : Source.IsSketch ? $"Into {Path.GetFileName(Source.File)} (Ctrl+Enter)"
        : $"Next to {Path.GetFileName(Source.File)}, which stays as it is"
          + (Source.ReplaceLink is null ? " (Ctrl+Enter)" : "; the note shows the copy instead (Ctrl+Enter)");
    public bool HasDrawing => Strokes.Count > 0;
    public bool CanUndo => _at > 0;
    public bool CanRedo => _at < _history.Count - 1;

    /// <summary>The note the sketch goes into, at its cursor: the one in front. Null when there's none.</summary>
    public DocumentViewModel? Note { get; private set; }

    /// <summary>Another note is in front now, or another vault is open.</summary>
    public void SetNote(DocumentViewModel? inFront, string? vaultRoot)
    {
        Note = inFront is { IsMarkdown: true } ? inFront : null;
        _vaultRoot = vaultRoot;
        OnPropertyChanged(nameof(CanPutInNote));
        OnPropertyChanged(nameof(PutInNoteText));
        OnPropertyChanged(nameof(PutInNoteTip));
        OnPropertyChanged(nameof(CanPrimary));
        OnPropertyChanged(nameof(PrimaryText));
        OnPropertyChanged(nameof(PrimaryTip));
    }
    public string PutInNoteText => Note is null ? "Put in a note" : $"Put in “{Note.Title}”";
    public bool CanPutInNote => Note is not null && _vaultRoot is not null;
    public string PutInNoteTip => Note is null ? "Open a note first: the sketch goes where its cursor is"
        : _vaultRoot is null ? "Open a vault first: sketches are kept with its attachments"
        : $"Saved with the attachments, and put in “{Note.Title}” at the cursor (Ctrl+Enter)";

    private string? _vaultRoot;
    private readonly string _attachments;

    /// <summary>It was saved somewhere: the window can close.</summary>
    public event Action<string>? Saved;

    public SketchViewModel(AppSettings settings, DocumentViewModel? note, string? vaultRoot, SketchSource? source = null)
    {
        _settings = settings;
        Note = note is { IsMarkdown: true } ? note : null;
        _vaultRoot = vaultRoot;
        _attachments = settings.AttachmentsFolder;
        _draftFile = DraftPath("isf");
        _draftPicture = DraftPath("picture");
        _draftAbout = DraftPath("json");
        _color = Colors.Contains(settings.SketchColor, StringComparer.OrdinalIgnoreCase) || IsHex(settings.SketchColor) ? settings.SketchColor : Colors[0];
        _widthIndex = Math.Clamp(settings.SketchWidth, 0, Widths.Length - 1);
        _paper = SketchPaper.All.FirstOrDefault(p => p.Name == settings.SketchPaper) ?? SketchPaper.All[0];
        _transparent = settings.SketchTransparent;
        _grid = settings.SketchGrid;
        _darkPaper = settings.SketchDarkPaper;
        _history.Add(new StrokeCollection());
        Watch(Strokes);
        if (source is null) LoadDraft();
        else
        {
            Begin(source);
            if (DraftOf() is { } draft && IsSame(draft.File, source.File)) LoadDraft();
            else DeleteDraft(); // the window asked first
        }
        _starting = false;
    }

    /// <summary>Put an opened file on the paper: a sketch's lines and paper, or a picture as the paper.</summary>
    private void Begin(SketchSource source)
    {
        Source = source;
        if (source.Picture is { } picture) SetPicture(picture, source.PictureBytes!);
        if (source.Info is not { } info) return;
        if (!Paper.IsPicture) Paper = SketchPaper.All.FirstOrDefault(p => p.Name == info.Size) ?? SketchPaper.All[0];
        Transparent = info.Paper == "Transparent";
        var strokes = source.Strokes!.Clone();
        var drawn = strokes.GetBounds();
        if (Paper.IsFree && strokes.Count > 0 && (drawn.X < 0 || drawn.Y < 0)) // pushed over the edge with the lasso
            strokes.Transform(new Matrix(1, 0, 0, 1, Math.Max(0, Margin - drawn.X), Math.Max(0, Margin - drawn.Y)), false);
        Replace(strokes);
        _history[0] = strokes.Clone();
        Changed();
    }

    private void SetPicture(BitmapSource picture, byte[] bytes)
    {
        Picture = picture;
        _pictureBytes = bytes;
        _draftHasPicture = false;
        _picturePaper = new SketchPaper(SketchPaper.PictureName, picture.PixelWidth, picture.PixelHeight);
        OnPropertyChanged(nameof(Picture));
        OnPropertyChanged(nameof(Papers));
        Paper = _picturePaper;
    }

    /// <summary>A pasted, dropped or picked picture becomes the paper; what's drawn already stays, on top. False when it can't be read.</summary>
    public bool UsePicture(byte[] file)
    {
        try
        {
            byte[] plain = SketchFile.Plain(file);
            var picture = SketchSource.LoadPicture(plain);
            if (Source is { IsSketch: false }) Source = null; // not a drawing on that picture any more
            SetPicture(picture, plain);
            Hint = "Draw on it. Choose Free below to take the picture away again.";
            SaveDraft();
            Changed();
            OnPropertyChanged(nameof(PrimaryCommand));
            OnPropertyChanged(nameof(PrimaryText));
            OnPropertyChanged(nameof(PrimaryTip));
            OnPropertyChanged(nameof(CanPrimary));
            return true;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException)
        {
            Hint = ex.Message + ".";
            return false;
        }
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

    partial void OnToolChanged(SketchTool value)
    {
        OnPropertyChanged(nameof(DrawingAttributes));
        Hint = value switch
        {
            SketchTool.Line or SketchTool.Arrow => "Drag from one end to the other. Shift keeps it level, upright or at 45°.",
            SketchTool.Box => "Drag from corner to corner. Shift makes it square.",
            SketchTool.Circle => "Drag from corner to corner. Shift makes it round.",
            SketchTool.Text => "Click where the text goes, or on a text to change it.",
            SketchTool.Pen => "Hold still at the end of a line, box or circle to straighten it.",
            _ => "",
        };
    }

    partial void OnGridChanged(bool value) => _settings.SketchGrid = value;
    partial void OnDarkPaperChanged(bool value) => _settings.SketchDarkPaper = value;

    partial void OnPaperChanged(SketchPaper value)
    {
        // An opened sketch brings its own paper: that's not a choice for the next new one.
        if (Source is null && !value.IsPicture) _settings.SketchPaper = value.Name;
        PaperChanged();
        OnPropertyChanged(nameof(DrawingAttributes));
    }

    partial void OnTransparentChanged(bool value)
    {
        if (Source is null) _settings.SketchTransparent = value;
        PaperChanged();
    }

    private void PaperChanged()
    {
        if (_starting) return;
        if (Source is not null) _changedPaper = true;
        SaveDraft();
    }

    /// <summary>
    /// Fixed paper and pictures are shown scaled to the window, so a pen has to be thicker on a big one to look the same:
    /// two pixels on a 4000 pixel photo would hardly show.
    /// </summary>
    public double PenScale => Paper.IsFree ? 1 : Math.Max(0.3, Math.Max(Paper.Width, Paper.Height) / 1000);

    /// <summary>How the pen (or the highlighter) draws now.</summary>
    public DrawingAttributes DrawingAttributes
    {
        get
        {
            bool highlighter = Tool == SketchTool.Highlighter;
            double size = (highlighter ? Widths[WidthIndex] * 3 + 6 : Widths[WidthIndex]) * PenScale;
            return new DrawingAttributes
            {
                Color = (Color)ColorConverter.ConvertFromString(Color),
                Width = size,
                Height = size,
                FitToCurve = Tool == SketchTool.Pen, // shapes keep their corners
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

    // ------------------------------------------------------------------ shapes and words

    /// <summary>The shape the tool draws, or null for the others.</summary>
    public ShapeKind? Shape => Tool switch
    {
        SketchTool.Line => ShapeKind.Line, SketchTool.Arrow => ShapeKind.Arrow, SketchTool.Box => ShapeKind.Box, SketchTool.Circle => ShapeKind.Circle,
        _ => null,
    };

    public double GridSize => 20 * PenScale;
    public Pt Snap(Pt p) => Shapes.Snap(p, Grid ? GridSize : 0);

    /// <summary>A shape as a line in the pen's colour and width (not on the paper yet).</summary>
    public Stroke ShapeStroke(ShapeKind kind, Pt from, Pt to) => ShapeStroke(kind, from, to, DrawingAttributes);

    private static Stroke ShapeStroke(ShapeKind kind, Pt from, Pt to, DrawingAttributes look)
    {
        look = look.Clone();
        look.FitToCurve = false;
        return new Stroke(new StylusPointCollection(Shapes.Make(kind, from, to, look.Width).Select(p => new StylusPoint(p.X, p.Y))), look);
    }

    public void AddShape(ShapeKind kind, Pt from, Pt to)
    {
        Strokes.Add(ShapeStroke(kind, from, to));
        Commit();
    }

    /// <summary>A line that was drawn by hand becomes what it was meant to be. A step of its own: undo gives the hand's line back.</summary>
    public void Straighten(Stroke drawn, ShapeKind kind, Pt from, Pt to)
    {
        if (!Strokes.Contains(drawn)) return;
        Strokes[Strokes.IndexOf(drawn)] = ShapeStroke(kind, from, to, drawn.DrawingAttributes);
        Commit(force: true);
    }

    public Color InkColor => (Color)ColorConverter.ConvertFromString(Color);
    public double TextSize => TextSizes[WidthIndex] * PenScale;

    public SketchText? TextAt(Point at) => Strokes.OfType<SketchText>().LastOrDefault(t => t.Box.Contains(at));

    /// <summary>The eraser over the words themselves: Windows only notices the edge of their box.</summary>
    public void EraseTextAt(Point at)
    {
        if (TextAt(at) is { } text) Strokes.Remove(text); // the step ends when the button goes up, like any erasing
    }

    /// <summary>Someone is writing: the text that's being changed is off the paper meanwhile, and that isn't a step for undo.</summary>
    public bool IsWriting { get; private set; }

    public void BeginText(SketchText? old)
    {
        Commit();
        IsWriting = true;
        if (old is null) return;
        Quietly(() => Strokes.Remove(old));
    }

    /// <summary>Done writing. Null leaves everything as it was; no words at all takes the old text away.</summary>
    public void EndText(string? text, Point at, double size, Color color, SketchText? old)
    {
        IsWriting = false;
        text = text?.Replace("\r\n", "\n").TrimEnd();
        if (text is null || old is not null && text == old.Text && color == old.DrawingAttributes.Color && Math.Abs(size - old.FontSize) < 0.01)
        {
            if (old is not null) Quietly(() => Strokes.Add(old));
            return;
        }
        if (text.Trim().Length > 0) Strokes.Add(SketchText.Create(text, at, size, color));
        else if (old is null) return;
        Commit(force: true);
    }

    private void Quietly(Action change)
    {
        _replacing = true;
        try { change(); }
        finally { _replacing = false; }
    }

    // ------------------------------------------------------------------ undo

    private void Watch(StrokeCollection strokes) => strokes.StrokesChanged += (_, _) => { if (!_replacing) _changed = true; };
    private bool _changed;

    /// <summary>The paper changed in some way (a line drawn, erased, moved): one step for undo. Called when a gesture ends.</summary>
    public void Commit(bool force = false)
    {
        if (IsWriting || !_changed && !force) return;
        _changed = false;
        if (_cleanAt > _at) _cleanAt = -1;
        _history.RemoveRange(_at + 1, _history.Count - _at - 1);
        _history.Add(Strokes.Clone());
        if (_history.Count > 300)
        {
            _history.RemoveAt(0);
            _cleanAt = Math.Max(-1, _cleanAt - 1);
        }
        _at = _history.Count - 1;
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
        SaveHereCommand.NotifyCanExecuteChanged();
        SaveAsCommand.NotifyCanExecuteChanged();
        CopyCommand.NotifyCanExecuteChanged();
    }

    // ------------------------------------------------------------------ the draft

    /// <summary>What a draft was: the opened file, if any, and its paper.</summary>
    public sealed record DraftInfo(string? File, string Paper, bool Transparent);

    private static string DraftPath(string extension) => Path.Combine(AppSettings.AppDataDir, "sketch-draft." + extension);
    private bool _draftHasPicture; // the picture is written once, not with every line

    /// <summary>The unsaved sketch that's waiting (after a crash, say), or null.</summary>
    public static DraftInfo? DraftOf()
    {
        try
        {
            if (!File.Exists(DraftPath("isf"))) return null;
            return File.Exists(DraftPath("json")) && JsonSerializer.Deserialize<DraftInfo>(File.ReadAllText(DraftPath("json"))) is { } info
                ? info : new DraftInfo(null, SketchPaper.All[0].Name, false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new DraftInfo(null, SketchPaper.All[0].Name, false);
        }
    }

    public static bool IsSame(string? a, string? b) =>
        a is not null && b is not null && Path.GetFullPath(a).Equals(Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    private void SaveDraft()
    {
        if (_starting) return;
        try
        {
            if (!HasDrawing || !IsUnsaved) { DeleteDraft(); return; }
            if (Paper.IsPicture && !_draftHasPicture)
            {
                AtomicFile.WriteAllBytes(_draftPicture, _pictureBytes!);
                _draftHasPicture = true;
            }
            AtomicFile.WriteAllText(_draftAbout, JsonSerializer.Serialize(new DraftInfo(Source?.File, Paper.Name, Transparent)));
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
            StrokeCollection strokes;
            using (var file = File.OpenRead(_draftFile)) strokes = SketchText.Load(file);
            if (strokes.Count == 0) return;
            var about = DraftOf()!;
            if (Source is null && about.File is { } from && File.Exists(from))
            {
                // Its lines come from the draft; the file only says where it goes.
                try { Begin(SketchSource.Open(from)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { App.Note("Sketch: the draft's file", ex); }
            }
            if (about.Paper == SketchPaper.PictureName)
            {
                try
                {
                    byte[] picture = File.ReadAllBytes(_draftPicture);
                    SetPicture(SketchSource.LoadPicture(picture), picture);
                    _draftHasPicture = true;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
                {
                    App.Note("Sketch: the draft's picture is gone; its lines aren't", ex);
                }
            }
            else Paper = SketchPaper.All.FirstOrDefault(p => p.Name == about.Paper) ?? Paper;
            Transparent = about.Transparent;
            Replace(strokes);
            _history[0] = strokes.Clone();
            _cleanAt = -1;
            Hint = Source is null ? "Your last sketch wasn't saved, so here it is. Clear starts over."
                : $"What you drew on {Path.GetFileName(Source.File)} last time wasn't saved, so here it is.";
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
        DeleteDraft();
        _cleanAt = _at;
        _changedPaper = false;
    }

    private void DeleteDraft()
    {
        _draftHasPicture = false;
        foreach (string file in new[] { _draftFile, _draftPicture, _draftAbout })
            try { File.Delete(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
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
            if (Paper.IsPicture) dc.DrawImage(Picture, area); // by its pixels, whatever size it claims to have on paper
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
        return SketchFile.WithStrokes(png.ToArray(), info, ink.ToArray(), Paper.IsPicture ? _pictureBytes : null);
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

    /// <summary>An opened sketch into its own file; a drawn-on picture into a copy next to it, with the note's link pointed there.</summary>
    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveHere()
    {
        if (Source is not { } source) return;
        try
        {
            if (source.IsSketch)
            {
                AtomicFile.WriteAllBytes(source.File, ToPng());
                Done("Saved " + Path.GetFileName(source.File));
                return;
            }
            string copy = PictureLinks.CopyPath(source.File), name = Path.GetFileName(copy);
            AtomicFile.WriteAllBytes(copy, ToPng());
            Done(source.ReplaceLink is null ? $"Saved {name} next to the picture"
                : await source.ReplaceLink(name) ? $"Saved {name}; the note shows it now"
                : $"Saved {name}. The picture's link in the note had changed, so it's left alone");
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
