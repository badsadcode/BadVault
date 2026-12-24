using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using BadVault.Services;
using BadVault.Services.Sketch;
using BadVault.ViewModels;
using Microsoft.Win32;

namespace BadVault.Views;

/// <summary>
/// The Sketchpad: WPF's InkCanvas on a sheet of paper, the tools above, saving below. All the deciding is in
/// <see cref="SketchViewModel"/>; this moves the canvas between free and fixed paper and passes gestures on.
/// One at a time: asking again brings the open one forward.
/// </summary>
public partial class SketchWindow : Window
{
    private static SketchWindow? _open;
    internal static SketchWindow? Current => _open;

    private readonly SketchViewModel _vm;
    private readonly AppSettings _settings;
    private bool _saved, _keepDraft, _fillingPapers;

    internal SketchViewModel ViewModel => _vm;
    internal InkCanvas InkSurface => Ink;

    /// <summary>Open the Sketchpad for the note in front (or none).</summary>
    public static void Open(MainViewModel main)
    {
        if (_open is { } open) { open.Activate(); return; }
        Show(main, null);
    }

    /// <summary>
    /// Open a sketch to change it, or a picture to draw on. <paramref name="replaceLink"/> points the note it was opened from
    /// at the copy (see <see cref="SketchSource.ReplaceLink"/>).
    /// </summary>
    public static void OpenFile(MainViewModel main, string file, Func<string, Task<bool>>? replaceLink = null)
    {
        if (_open is { } open)
        {
            bool busy = open._vm.HasDrawing && open._vm.IsUnsaved;
            if (busy || SketchViewModel.IsSame(open._vm.Source?.File, file))
            {
                if (open.WindowState == WindowState.Minimized) open.WindowState = WindowState.Normal;
                open.Activate();
                if (busy) open._vm.Hint = "Save or close this one first, then open the other.";
                return;
            }
            open.Close();
        }
        SketchSource source;
        try { source = SketchSource.Open(file, replaceLink); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            main.ShowToast($"Can't draw on {System.IO.Path.GetFileName(file)}: {ex.Message}");
            return;
        }
        if (SketchViewModel.DraftOf() is { } draft && !SketchViewModel.IsSame(draft.File, file)
            && !Dialogs.Confirm("Another sketch is waiting", "It wasn't saved last time. Opening this one throws it away.", "Throw it away", "Show me that one"))
        {
            Show(main, null);
            return;
        }
        Show(main, source);
    }

    private static void Show(MainViewModel main, SketchSource? source)
    {
        var note = main.ActiveDocument is { IsMarkdown: true } d ? d : null;
        var vm = new SketchViewModel(main.Settings, note, main.Vault.RootPath, source);
        _open = new SketchWindow(vm, main.Settings) { Owner = Application.Current.MainWindow is { IsLoaded: true } w ? w : null };
        vm.Saved += where =>
        {
            main.ShowToast("✏ " + where);
            foreach (var d in main.Documents) d.Host?.RefreshPictures(); // the same file may look different now
            if (vm.Source is null) note?.Host?.FocusEditor();
        };
        _open.Show();
    }

    internal SketchWindow(SketchViewModel vm, AppSettings settings)
    {
        InitializeComponent();
        _vm = vm;
        _settings = settings;
        DataContext = vm;
        PlaceWindow();

        vm.PropertyChanged += OnVmChanged;
        vm.Saved += _ => { _saved = true; Close(); };
        vm.AskWhere = AskWhere;
        Ink.StrokeCollected += OnStrokeCollected;
        HookShapes();
        Ink.StrokeErased += (_, _) => vm.Commit();
        Ink.SelectionMoved += (_, _) => { vm.Commit(force: true); Over.Picked = vm.Selection; };
        Ink.SelectionResized += (_, _) => { vm.Commit(force: true); Over.Picked = vm.Selection; };
        Ink.SelectionChanged += (_, _) => Over.Picked = vm.Selection = Ink.GetSelectedStrokes();
        // Rubbing out changes the lines many times in one go: one undo step when the pen or mouse lets go.
        Ink.PreviewMouseUp += (_, _) => Dispatcher.BeginInvoke(() => vm.Commit());
        Ink.PreviewStylusUp += (_, _) => Dispatcher.BeginInvoke(() => vm.Commit());
        Ink.PreviewTouchUp += (_, _) => Dispatcher.BeginInvoke(() => vm.Commit());
        FreePaper.SizeChanged += (_, _) => FitFreePaper();
        PreviewDragOver += OnPictureDragOver;
        PreviewDrop += OnPictureDrop;

        BuildSwatches();
        BuildWidths();
        FillPapers();
        ApplyTool();
        ApplyPaper();
        if (vm.Source is { } opened) Title = $"{System.IO.Path.GetFileName(opened.File)} — Sketchpad";
        SourceInitialized += (_, _) => ApplyThemeToChrome();
        ThemeService.Changed += ApplyThemeToChrome;
        Loaded += (_, _) => Ink.Focus();
        Closed += (_, _) =>
        {
            _open = null;
            ThemeService.Changed -= ApplyThemeToChrome;
            Owner?.Activate();
        };
        if (vm.Hint.Length == 0)
            vm.Hint = vm.Source is { } source ? (source.IsSketch ? "Every line can still be changed: pick some with the lasso, or draw on."
                    : $"Draw on it. {System.IO.Path.GetFileName(source.File)} itself stays as it is: you save a copy.")
                : vm.Note is null ? "Draw with the mouse, a pen or a finger. Save it as a picture, or open a note first to put it there."
                : $"Draw with the mouse, a pen or a finger. Ctrl+Enter puts it in “{vm.Note.Title}”.";
    }

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(SketchViewModel.Strokes):
                Over.Picked = null;
                break;
            case nameof(SketchViewModel.Grid):
                ApplyGrid();
                break;
            case nameof(SketchViewModel.Tool):
                EndDrag(keep: false);
                FinishText();
                ApplyTool();
                break;
            case nameof(SketchViewModel.DrawingAttributes):
                ApplyTool();
                break;
            case nameof(SketchViewModel.Color):
                BuildSwatches();
                Over.Picked = _vm.Selection;
                if (_writing is { } colored) { colored.Color = _vm.InkColor; LookOfText(); }
                break;
            case nameof(SketchViewModel.WidthIndex):
                BuildWidths();
                if (_writing is { } sized) { sized.Size = _vm.TextSize; LookOfText(); }
                break;
            case nameof(SketchViewModel.Papers):
                FillPapers();
                break;
            case nameof(SketchViewModel.Paper):
            case nameof(SketchViewModel.Transparent):
                FillPapers();
                ApplyPaper();
                break;
        }
    }

    // ------------------------------------------------------------------ tools and paper

    private void ApplyTool()
    {
        Ink.DefaultDrawingAttributes = _vm.DrawingAttributes;
        double eraser = 18 * _vm.PenScale;
        if (Ink.EraserShape.Width != eraser)
        {
            Ink.EraserShape = new EllipseStylusShape(eraser, eraser);
            if (Ink.EditingMode == InkCanvasEditingMode.EraseByPoint) Ink.EditingMode = InkCanvasEditingMode.None; // it only looks at the shape when it starts
        }
        Ink.EditingMode = _vm.Tool switch
        {
            SketchTool.Eraser => InkCanvasEditingMode.EraseByStroke,
            SketchTool.Rub => InkCanvasEditingMode.EraseByPoint,
            SketchTool.Lasso => InkCanvasEditingMode.Select,
            SketchTool.Pen or SketchTool.Highlighter => InkCanvasEditingMode.Ink,
            _ => InkCanvasEditingMode.None, // shapes and texts: see SketchWindow.Shapes.cs
        };
        Ink.UseCustomCursor = Ink.EditingMode == InkCanvasEditingMode.None;
        Ink.Cursor = _vm.Tool == SketchTool.Text ? Cursors.IBeam : Ink.UseCustomCursor ? Cursors.Cross : null;
    }

    private void ApplyPaper()
    {
        FinishText();
        var paper = _vm.Paper;
        Brush sheet = _vm.Transparent ? (Brush)FindResource("Checks") : Brushes.White;
        PaperPicture.Fill = paper.IsPicture ? new ImageBrush(_vm.Picture) { Stretch = Stretch.Fill } : null;
        Sheet.LayoutTransform = Transform.Identity;
        ApplyGrid();
        if (paper.IsFree)
        {
            FixedSheet.Child = null;
            Sheet.Width = Sheet.Height = double.NaN;
            FreePaper.Child = Sheet;
            FreePaper.Background = sheet;
            FreePaper.Visibility = Visibility.Visible;
            FixedPaper.Visibility = Visibility.Collapsed;
            FitFreePaper();
        }
        else
        {
            FreePaper.Child = null;
            Sheet.Width = paper.Width;
            Sheet.Height = paper.Height;
            FixedSheet.Child = Sheet;
            FixedSheet.Background = sheet;
            FreePaper.Visibility = Visibility.Collapsed;
            FixedPaper.Visibility = Visibility.Visible;
        }
    }

    private void ApplyGrid()
    {
        double cell = _vm.GridSize, dot = cell / 14;
        GridDots.Fill = !_vm.Grid ? null : new DrawingBrush(new DrawingGroup
        {
            Children =
            {
                new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, cell, cell))),
                new GeometryDrawing(new SolidColorBrush(System.Windows.Media.Color.FromArgb(0xA0, 0x80, 0x88, 0x94)), null, new EllipseGeometry(new Point(cell / 2, cell / 2), dot, dot)),
            },
        }) { TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(-cell / 2, -cell / 2, cell, cell) };
    }

    /// <summary>A drawing bigger than the window (drawn in a bigger one) is shown smaller, so none of it is out of reach.</summary>
    private void FitFreePaper()
    {
        double width = FreePaper.ActualWidth - 2, height = FreePaper.ActualHeight - 2; // inside its edge
        if (!_vm.Paper.IsFree || width <= 0 || height <= 0) return;
        double scale = 1;
        if (_vm.HasDrawing)
        {
            var drawn = _vm.Strokes.GetBounds();
            scale = Math.Clamp(Math.Min(width / Math.Max(1, drawn.Right), height / Math.Max(1, drawn.Bottom)), 0.05, 1);
        }
        Sheet.LayoutTransform = scale < 1 ? new ScaleTransform(scale, scale) : Transform.Identity;
        _vm.FreePaper = new Size(width / scale, height / scale);
    }

    private void FillPapers()
    {
        _fillingPapers = true;
        PaperBox.ItemsSource = _vm.Papers;
        PaperBox.SelectedItem = _vm.Paper;
        _fillingPapers = false;
    }

    private void OnPaperPicked(object sender, SelectionChangedEventArgs e)
    {
        if (!_fillingPapers && PaperBox.SelectedItem is SketchPaper paper) _vm.Paper = paper;
    }

    // ------------------------------------------------------------------ a picture as the paper

    private void OnPickPicture(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Draw on a picture",
            Filter = "Pictures|" + string.Join(";", ImageImport.Extensions.Where(x => x != ".svg").Select(x => "*" + x)) + "|All files|*.*",
        };
        if (dialog.ShowDialog(this) == true) UsePictureFile(dialog.FileName);
    }

    private void UsePictureFile(string file)
    {
        try { _vm.UsePicture(File.ReadAllBytes(file)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _vm.Hint = "Couldn't open it: " + ex.Message; }
    }

    private static string? PictureIn(IDataObject data) =>
        data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] files ? files.FirstOrDefault(LanguageService.IsImage) : null;

    // On the way down: the InkCanvas has a drop of its own (for strokes) and would say no to files.
    private void OnPictureDragOver(object sender, DragEventArgs e)
    {
        e.Effects = PictureIn(e.Data) is null ? DragDropEffects.None : DragDropEffects.Copy;
        e.Handled = true;
    }

    private void OnPictureDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (PictureIn(e.Data) is { } file) UsePictureFile(file);
    }

    private void Paste()
    {
        try
        {
            if (Clipboard.GetDataObject() is not { } data) return;
            if (PictureIn(data) is { } file) { UsePictureFile(file); return; }
            if (data.GetDataPresent("PNG") && data.GetData("PNG") is MemoryStream png) { _vm.UsePicture(png.ToArray()); return; }
            if (!Clipboard.ContainsImage() || Clipboard.GetImage() is not { } image) { _vm.Hint = "There's no picture on the clipboard."; return; }
            var encoder = new PngBitmapEncoder();
            // Many programs leave the see-through part empty, which would make the whole picture invisible.
            encoder.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(image, PixelFormats.Bgr24, null, 0)));
            using var bytes = new MemoryStream();
            encoder.Save(bytes);
            _vm.UsePicture(bytes.ToArray());
        }
        catch (ExternalException) { _vm.Hint = "The clipboard is busy; try again."; }
    }

    private void BuildSwatches()
    {
        Swatches.Children.Clear();
        var colors = SketchViewModel.Colors.ToList();
        if (!colors.Contains(_vm.Color, StringComparer.OrdinalIgnoreCase)) colors.Add(_vm.Color); // one of your own
        foreach (string hex in colors)
        {
            bool on = hex.Equals(_vm.Color, StringComparison.OrdinalIgnoreCase);
            var swatch = new Button
            {
                Width = 24, Height = 24, Padding = new Thickness(0), Margin = new Thickness(1, 0, 1, 0), Cursor = Cursors.Hand,
                ToolTip = hex, Focusable = false,
                Template = SwatchTemplate((Color)ColorConverter.ConvertFromString(hex), on),
            };
            swatch.Click += (_, _) => _vm.Color = hex;
            Swatches.Children.Add(swatch);
        }
    }

    private ControlTemplate SwatchTemplate(Color color, bool on)
    {
        var template = new ControlTemplate(typeof(Button));
        var ring = new FrameworkElementFactory(typeof(Ellipse));
        ring.SetValue(Shape.FillProperty, new SolidColorBrush(color));
        ring.SetValue(WidthProperty, on ? 20.0 : 16.0);
        ring.SetValue(HeightProperty, on ? 20.0 : 16.0);
        ring.SetResourceReference(Shape.StrokeProperty, on ? "Accent" : "Bg4");
        ring.SetValue(Shape.StrokeThicknessProperty, on ? 2.5 : 1.0);
        template.VisualTree = ring;
        return template;
    }

    private void BuildWidths()
    {
        WidthButtons.Children.Clear();
        for (int i = 0; i < SketchViewModel.Widths.Length; i++)
        {
            int index = i;
            var dot = new Ellipse { Width = SketchViewModel.Widths[i] + 3, Height = SketchViewModel.Widths[i] + 3 };
            dot.SetResourceReference(Shape.FillProperty, "Text");
            var button = new RadioButton
            {
                Style = (Style)FindResource("SegmentButton"), Content = dot, Width = 30, Height = 26, Padding = new Thickness(0), GroupName = "Width",
                IsChecked = i == _vm.WidthIndex, ToolTip = new[] { "Thin (1)", "Medium (2)", "Thick (3)" }[i], Focusable = false,
            };
            button.Checked += (_, _) => _vm.WidthIndex = index;
            WidthButtons.Children.Add(button);
        }
    }

    /// <summary>"+": a colour of your own, as #RRGGBB.</summary>
    private void OnCustomColor(object sender, RoutedEventArgs e)
    {
        var box = new TextBox { Width = 110, Text = _vm.Color, Tag = "#RRGGBB" };
        var popup = new Popup { PlacementTarget = CustomButton, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true };
        var content = new ContentControl { Template = (ControlTemplate)FindResource("MenuPopupContent"), Content = new StackPanel
        {
            Margin = new Thickness(8),
            Children =
            {
                new TextBlock { Text = "A colour, like #FF8800", FontSize = 11.5, Margin = new Thickness(0, 0, 0, 6) },
                box,
            },
        } };
        popup.Child = content;
        box.KeyDown += (_, k) =>
        {
            if (k.Key == Key.Escape) { popup.IsOpen = false; k.Handled = true; }
            if (k.Key != Key.Enter) return;
            string hex = box.Text.Trim();
            if (!hex.StartsWith('#')) hex = "#" + hex;
            if (SketchViewModel.IsHex(hex)) { _vm.Color = hex.ToUpperInvariant(); popup.IsOpen = false; }
            k.Handled = true;
        };
        popup.Opened += (_, _) => { box.Focus(); box.SelectAll(); };
        popup.IsOpen = true;
    }

    // ------------------------------------------------------------------ keys

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        var mods = Keyboard.Modifiers;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (!e.Handled && _writing is { Box.IsKeyboardFocused: true })
        {
            if (key == Key.Escape || key == Key.Enter && mods == ModifierKeys.Control) { FinishText(keep: key == Key.Enter); e.Handled = true; }
            return;
        }
        if (e.Handled || Keyboard.FocusedElement is TextBox or ComboBox) return;
        e.Handled = (mods, key) switch
        {
            (ModifierKeys.Control, Key.Z) => Run(_vm.Undo),
            (ModifierKeys.Control, Key.Y) or (ModifierKeys.Control | ModifierKeys.Shift, Key.Z) => Run(_vm.Redo),
            (ModifierKeys.Control, Key.S) => Run(() => (_vm.Source is null ? _vm.SaveAsCommand : _vm.PrimaryCommand).Execute(null)),
            (ModifierKeys.Control, Key.Enter) => Run(() => _vm.PrimaryCommand.Execute(null)),
            (ModifierKeys.Control, Key.V) => Run(Paste),
            (ModifierKeys.Control, Key.C) => Run(() => _vm.CopyCommand.Execute(null)),
            (ModifierKeys.Control, Key.A) => Run(() => { _vm.Tool = SketchTool.Lasso; Ink.Select(Ink.Strokes); }),
            (ModifierKeys.None, Key.P) => Run(() => _vm.Tool = SketchTool.Pen),
            (ModifierKeys.None, Key.H) => Run(() => _vm.Tool = SketchTool.Highlighter),
            (ModifierKeys.None, Key.E) => Run(() => _vm.Tool = SketchTool.Eraser),
            (ModifierKeys.None, Key.R) => Run(() => _vm.Tool = SketchTool.Rub),
            (ModifierKeys.None, Key.L) => Run(() => _vm.Tool = SketchTool.Lasso),
            (ModifierKeys.None, Key.S) => Run(() => _vm.Tool = SketchTool.Line),
            (ModifierKeys.None, Key.A) => Run(() => _vm.Tool = SketchTool.Arrow),
            (ModifierKeys.None, Key.B) => Run(() => _vm.Tool = SketchTool.Box),
            (ModifierKeys.None, Key.C) => Run(() => _vm.Tool = SketchTool.Circle),
            (ModifierKeys.None, Key.T) => Run(() => _vm.Tool = SketchTool.Text),
            (ModifierKeys.None, Key.G) => Run(() => _vm.Grid = !_vm.Grid),
            (ModifierKeys.None, Key.D1 or Key.D2 or Key.D3) => Run(() => _vm.WidthIndex = key - Key.D1),
            (ModifierKeys.None, Key.Escape) => Run(() => { if (!EndDrag(keep: false)) Close(); }),
            _ => false,
        };
    }

    protected override void OnPreviewKeyUp(KeyEventArgs e)
    {
        base.OnPreviewKeyUp(e);
        if (e.Key is Key.Delete or Key.Back) _vm.Commit(); // the lasso's lines were deleted
    }

    private static bool Run(Action action) { action(); return true; }

    // ------------------------------------------------------------------ saving and closing

    private string? AskWhere()
    {
        var dialog = new SaveFileDialog
        {
            Title = "Save the sketch",
            Filter = "PNG picture|*.png",
            FileName = Services.Sketch.SketchFile.NewName(DateTime.Now),
        };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    /// <summary>BadVault itself is closing: no questions. What isn't saved is there again next time.</summary>
    internal void CloseKeepingDraft()
    {
        _keepDraft = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        FinishText();
        if (!_saved && !_keepDraft && _vm.HasDrawing && _vm.IsUnsaved)
        {
            if (!Dialogs.Confirm(_vm.Source is null ? "Throw away this sketch?" : "Throw away what you changed?",
                    _vm.Source is null ? "It isn't saved anywhere yet." : $"{System.IO.Path.GetFileName(_vm.Source.File)} stays as it was.", "Throw away", "Keep drawing")) { e.Cancel = true; return; }
            _vm.Discard();
        }
        if (WindowState == WindowState.Normal) _settings.SketchBounds = [Left, Top, ActualWidth, ActualHeight];
    }

    private void PlaceWindow()
    {
        if (_settings.SketchBounds is [var l, var t, var w, var h] && w > 300 && h > 200
            && l < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 80 && l + w > SystemParameters.VirtualScreenLeft + 80
            && t > SystemParameters.VirtualScreenTop - 20 && t < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 60)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            (Left, Top, Width, Height) = (l, t, w, h);
        }
        else WindowStartupLocation = WindowStartupLocation.CenterOwner;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private void ApplyThemeToChrome()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            int dark = ThemeService.Current?.IsDark == false ? 0 : 1;
            DwmSetWindowAttribute(hwnd, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref dark, sizeof(int));
        }
        catch { }
    }
}
