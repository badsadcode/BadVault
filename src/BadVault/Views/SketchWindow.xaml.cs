using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using BadVault.Services;
using BadVault.ViewModels;

namespace BadVault.Views;

/// <summary>The Sketchpad in a window of its own, with room to draw. See <see cref="Sketchpad"/> for when it's here and when in the panel.</summary>
public partial class SketchWindow : Window
{
    internal static SketchWindow? Current => Sketchpad.Window;

    private readonly SketchPadView _pad;
    private readonly AppSettings _settings;
    private bool _quietly;

    internal SketchViewModel ViewModel => _pad.ViewModel;
    internal InkCanvas InkSurface => _pad.InkSurface;
    internal TextBox? TextEditor => _pad.TextEditor;

    internal SketchWindow(SketchPadView pad, AppSettings settings)
    {
        InitializeComponent();
        _pad = pad;
        _settings = settings;
        Content = pad;
        PlaceWindow();
        NameIt();
        pad.Used += NameIt;
        pad.Left += Close;
        SourceInitialized += (_, _) => ApplyThemeToChrome();
        ThemeService.Changed += ApplyThemeToChrome;
        Loaded += (_, _) => pad.FocusPaper();
        Closed += (_, _) =>
        {
            pad.Used -= NameIt;
            pad.Left -= Close;
            ThemeService.Changed -= ApplyThemeToChrome;
            Content = null; // the pad may go on in the panel
            Sketchpad.WindowClosed();
            Owner?.Activate();
        };
    }

    private void NameIt() => Title = ViewModel.Source is { } opened ? $"{System.IO.Path.GetFileName(opened.File)} — Sketchpad" : "Sketchpad — BadVault";

    /// <summary>Without questions: it's saved, moving to the panel, or BadVault is closing (then the draft is there next time).</summary>
    internal void CloseKeepingDraft()
    {
        _quietly = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        _pad.FinishText();
        if (!_quietly && ViewModel.HasDrawing && ViewModel.IsUnsaved)
        {
            if (!Dialogs.Confirm(ViewModel.Source is null ? "Throw away this sketch?" : "Throw away what you changed?",
                    ViewModel.Source is null ? "It isn't saved anywhere yet." : $"{System.IO.Path.GetFileName(ViewModel.Source.File)} stays as it was.",
                    "Throw away", "Keep drawing")) { e.Cancel = true; return; }
            ViewModel.Discard();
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
