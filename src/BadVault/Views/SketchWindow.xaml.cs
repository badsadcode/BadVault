using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using BadVault.Services;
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
    private bool _saved;

    internal SketchViewModel ViewModel => _vm;
    internal InkCanvas Canvas => Ink;

    /// <summary>Open the Sketchpad for the note in front (or none).</summary>
    public static void Open(MainViewModel main)
    {
        if (_open is { } open) { open.Activate(); return; }
        var note = main.ActiveDocument is { IsMarkdown: true } d ? d : null;
        var vm = new SketchViewModel(main.Settings, note, main.Vault.RootPath);
        _open = new SketchWindow(vm, main.Settings) { Owner = Application.Current.MainWindow is { IsLoaded: true } w ? w : null };
        vm.Saved += where =>
        {
            main.ShowToast("✏ " + where);
            note?.Host?.FocusEditor();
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
        Ink.StrokeCollected += (_, _) => vm.Commit();
        Ink.StrokeErased += (_, _) => vm.Commit();
        Ink.SelectionMoved += (_, _) => vm.Commit(force: true);
        Ink.SelectionResized += (_, _) => vm.Commit(force: true);
        Ink.SelectionChanged += (_, _) => vm.Selection = Ink.GetSelectedStrokes();
        // Rubbing out changes the lines many times in one go: one undo step when the pen or mouse lets go.
        Ink.PreviewMouseUp += (_, _) => Dispatcher.BeginInvoke(() => vm.Commit());
        Ink.PreviewStylusUp += (_, _) => Dispatcher.BeginInvoke(() => vm.Commit());
        Ink.PreviewTouchUp += (_, _) => Dispatcher.BeginInvoke(() => vm.Commit());
        FreePaper.SizeChanged += (_, e) => vm.FreePaper = e.NewSize;

        BuildSwatches();
        BuildWidths();
        ApplyTool();
        ApplyPaper();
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
            vm.Hint = vm.Note is null ? "Draw with the mouse, a pen or a finger. Save it as a picture, or open a note first to put it there."
                : $"Draw with the mouse, a pen or a finger. Ctrl+Enter puts it in “{vm.Note.Title}”.";
    }

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(SketchViewModel.Tool):
            case nameof(SketchViewModel.DrawingAttributes):
                ApplyTool();
                break;
            case nameof(SketchViewModel.Color):
                BuildSwatches();
                break;
            case nameof(SketchViewModel.WidthIndex):
                BuildWidths();
                break;
            case nameof(SketchViewModel.Paper):
            case nameof(SketchViewModel.Transparent):
                ApplyPaper();
                break;
        }
    }

    // ------------------------------------------------------------------ tools and paper

    private void ApplyTool()
    {
        Ink.DefaultDrawingAttributes = _vm.DrawingAttributes;
        Ink.EraserShape = new EllipseStylusShape(18, 18);
        Ink.EditingMode = _vm.Tool switch
        {
            SketchTool.Eraser => InkCanvasEditingMode.EraseByStroke,
            SketchTool.Rub => InkCanvasEditingMode.EraseByPoint,
            SketchTool.Lasso => InkCanvasEditingMode.Select,
            _ => InkCanvasEditingMode.Ink,
        };
    }

    private void ApplyPaper()
    {
        var paper = _vm.Paper;
        Brush sheet = _vm.Transparent ? (Brush)FindResource("Checks") : Brushes.White;
        if (paper.IsFree)
        {
            FixedSheet.Child = null;
            Ink.Width = Ink.Height = double.NaN;
            FreePaper.Child = Ink;
            FreePaper.Background = sheet;
            FreePaper.Visibility = Visibility.Visible;
            FixedPaper.Visibility = Visibility.Collapsed;
        }
        else
        {
            FreePaper.Child = null;
            Ink.Width = paper.Width;
            Ink.Height = paper.Height;
            FixedSheet.Child = Ink;
            FixedSheet.Background = sheet;
            FreePaper.Visibility = Visibility.Collapsed;
            FixedPaper.Visibility = Visibility.Visible;
        }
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
        if (e.Handled || Keyboard.FocusedElement is TextBox or ComboBox) return;
        var mods = Keyboard.Modifiers;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        e.Handled = (mods, key) switch
        {
            (ModifierKeys.Control, Key.Z) => Run(_vm.Undo),
            (ModifierKeys.Control, Key.Y) or (ModifierKeys.Control | ModifierKeys.Shift, Key.Z) => Run(_vm.Redo),
            (ModifierKeys.Control, Key.S) => Run(() => _vm.SaveAsCommand.Execute(null)),
            (ModifierKeys.Control, Key.Enter) => Run(() => _vm.PutInNoteCommand.Execute(null)),
            (ModifierKeys.Control, Key.C) => Run(() => _vm.CopyCommand.Execute(null)),
            (ModifierKeys.Control, Key.A) => Run(() => { _vm.Tool = SketchTool.Lasso; Ink.Select(Ink.Strokes); }),
            (ModifierKeys.None, Key.P) => Run(() => _vm.Tool = SketchTool.Pen),
            (ModifierKeys.None, Key.H) => Run(() => _vm.Tool = SketchTool.Highlighter),
            (ModifierKeys.None, Key.E) => Run(() => _vm.Tool = SketchTool.Eraser),
            (ModifierKeys.None, Key.R) => Run(() => _vm.Tool = SketchTool.Rub),
            (ModifierKeys.None, Key.L) => Run(() => _vm.Tool = SketchTool.Lasso),
            (ModifierKeys.None, Key.D1 or Key.D2 or Key.D3) => Run(() => _vm.WidthIndex = key - Key.D1),
            (ModifierKeys.None, Key.Escape) => Run(Close),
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

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!_saved && _vm.HasDrawing && _vm.IsUnsaved)
        {
            if (!Dialogs.Confirm("Throw away this sketch?", "It isn't saved anywhere yet.", "Throw away", "Keep drawing")) { e.Cancel = true; return; }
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
