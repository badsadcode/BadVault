using System.IO;
using System.Windows;
using System.Windows.Threading;
using BadVault.Services;
using BadVault.Services.Sketch;
using BadVault.ViewModels;
using BadVault.Views.Panels;

namespace BadVault.Views;

/// <summary>
/// Where the Sketchpad is: there's one pad (<see cref="SketchPadView"/>), in its own window or in the Sketchpad panel. Never
/// two, or they'd overwrite each other's crash draft. What's asked for opens where the pad already is or can be seen; else in the window.
/// </summary>
public static class Sketchpad
{
    private static MainViewModel? _main;
    private static SketchPadView? _pad;
    private static SketchWindow? _window;
    private static SketchPanel? _panel;
    private static bool _moving;

    internal static SketchPadView? Pad => _pad;
    internal static SketchWindow? Window => _window;

    /// <summary>Something's drawn that isn't saved.</summary>
    private static bool IsBusy => _pad is { } pad && (pad.ViewModel is { HasDrawing: true, IsUnsaved: true } || pad.ViewModel.IsWriting);

    /// <summary>For a new sketch, for the note in front.</summary>
    public static void Open(MainViewModel main)
    {
        Attach(main);
        if (_pad is { } pad && !IsBusy && pad.ViewModel.Source is not null) pad.Use(New(main));
        BringForward(main);
    }

    /// <summary>
    /// Open a sketch to change it, or a picture to draw on. <paramref name="replaceLink"/> points the note it was opened from
    /// at the copy (see <see cref="SketchSource.ReplaceLink"/>).
    /// </summary>
    public static void OpenFile(MainViewModel main, string file, Func<string, Task<bool>>? replaceLink = null)
    {
        Attach(main);
        bool same = SketchViewModel.IsSame(_pad?.ViewModel.Source?.File, file);
        if (IsBusy || same)
        {
            BringForward(main);
            if (!same) _pad!.ViewModel.Hint = "Save this one first, or clear it. Then open the other.";
            return;
        }
        SketchSource source;
        try { source = SketchSource.Open(file, replaceLink); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            main.ShowToast($"Can't draw on {Path.GetFileName(file)}: {ex.Message}");
            return;
        }
        bool other = _pad is null && SketchViewModel.DraftOf() is { } draft && !SketchViewModel.IsSame(draft.File, file)
            && !Dialogs.Confirm("Another sketch is waiting", "It wasn't saved last time. Opening this one throws it away.", "Throw it away", "Show me that one");
        var vm = New(main, other ? null : source);
        if (_pad is null) _pad = new SketchPadView(vm, main.Settings);
        else _pad.Use(vm);
        BringForward(main);
    }

    /// <summary>BadVault is closing: no questions. What isn't saved is there again next time.</summary>
    public static void Shutdown()
    {
        _pad?.FinishText();
        _window?.CloseKeepingDraft();
    }

    // ------------------------------------------------------------------ the pad's place

    private static void BringForward(MainViewModel main)
    {
        if (_window is { } window)
        {
            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
            window.Activate();
        }
        else if (_panel is { IsVisible: true } || _pad is not null && ReferenceEquals(_panel?.Pad, _pad) && IsBusy) ShowPanel(main);
        else ToWindow(main);
    }

    private static void ShowPanel(MainViewModel main)
    {
        if (main.Layout.SideOf("Sketch") != DockSide.Floating) main.IsZenMode = main.IsFocusMode = false; // they hide the panels
        main.Layout.Show("Sketch");
        Application.Current.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => _pad?.FocusPaper());
    }

    /// <summary>The panel can be seen now: the pad is there, unless it's in its window.</summary>
    internal static void PanelShown(MainViewModel main, SketchPanel panel)
    {
        Attach(main);
        _panel = panel;
        if (_window is not null) { panel.Take(null); return; }
        _pad ??= new SketchPadView(New(main), main.Settings);
        panel.Take(_pad);
        _pad.IsInPanel = true;
    }

    /// <summary>With everything that's drawn on it: from the panel into a big window, or from the window into the panel.</summary>
    internal static void Move()
    {
        if (_main is not { } main || _pad is not { } pad) return;
        pad.FinishText();
        if (_window is not { } window) { ToWindow(main); return; }
        _moving = true;
        try { window.CloseKeepingDraft(); }
        finally { _moving = false; }
        if (_panel is { IsVisible: true } panel) PanelShown(main, panel);
        ShowPanel(main);
    }

    private static void ToWindow(MainViewModel main)
    {
        _pad ??= new SketchPadView(New(main), main.Settings);
        _panel?.Take(null);
        _pad.IsInPanel = false;
        _window = new SketchWindow(_pad, main.Settings) { Owner = Application.Current.MainWindow is { IsLoaded: true } w ? w : null };
        _window.Show();
    }

    internal static void WindowClosed()
    {
        _window = null;
        if (_moving || _pad is not { } pad) return;
        if (_panel is { IsVisible: true } panel && _main is { } main)
        {
            pad.Use(New(main));
            PanelShown(main, panel);
            return;
        }
        pad.Release();
        _pad = null;
    }

    // ------------------------------------------------------------------ what's on it

    private static void Attach(MainViewModel main)
    {
        if (ReferenceEquals(_main, main)) return;
        _main = main;
        main.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MainViewModel.ActiveDocument) or nameof(MainViewModel.HasVault)) _pad?.ViewModel.SetNote(main.ActiveDocument, main.Vault.RootPath);
        };
    }

    private static SketchViewModel New(MainViewModel main, SketchSource? source = null)
    {
        var vm = new SketchViewModel(main.Settings, main.ActiveDocument, main.Vault.RootPath, source);
        vm.Saved += where =>
        {
            main.ShowToast("✏ " + where);
            foreach (var d in main.Documents) d.Host?.RefreshPictures(); // the same file may look different now
            if (_window is { } window)
            {
                window.CloseKeepingDraft(); // there's none any more
                if (vm.Source is null) vm.Note?.Host?.FocusEditor();
            }
            else if (_pad is { } pad)
            {
                // In the panel there's a new sheet, with the same tool in hand.
                var next = New(main);
                next.Tool = vm.Tool;
                next.Hint = where + ". Here's a new sheet.";
                pad.Use(next);
            }
        };
        return vm;
    }
}
