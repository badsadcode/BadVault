using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BadVault.Controls;
using BadVault.Services;
using BadVault.ViewModels;
using BadVault.Views.Panels;

namespace BadVault.Views;

/// <summary>
/// Puts the side panels where <see cref="PanelLayout"/> says: in the left host, the right host or a
/// <see cref="PanelWindow"/>. Each panel control is created once and moved, so it keeps its scroll position,
/// selection and so on. Also runs the ⋯ menu and dragging a panel by its header.
/// </summary>
public sealed class DockManager : IPanelDockHost
{
    private const string DragFormat = "BadVault.Panel";
    /// <summary>How close to the main window's edge a dragged pop-out window has to be to dock.</summary>
    private const double SnapDistance = 90;

    private readonly Window _main;
    private readonly MainViewModel _vm;
    private readonly ContentControl _leftHost;
    private readonly ContentControl _rightHost;
    private readonly FrameworkElement _area;
    private readonly FrameworkElement _leftZone;
    private readonly FrameworkElement _rightZone;
    private readonly Dictionary<string, FrameworkElement> _panels = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PanelWindow> _windows = new(StringComparer.OrdinalIgnoreCase);
    private bool _shuttingDown;
    private bool _dragCancelled;
    private bool _droppedOnMain;
    private string? _movingWindow;

    public DockManager(Window main, MainViewModel vm, ContentControl leftHost, ContentControl rightHost,
        FrameworkElement area, FrameworkElement leftZone, FrameworkElement rightZone)
    {
        _main = main;
        _vm = vm;
        _leftHost = leftHost;
        _rightHost = rightHost;
        _area = area;
        _leftZone = leftZone;
        _rightZone = rightZone;
        _vm.Layout.FocusFloatingRequested += id => { if (_windows.TryGetValue(id, out var w)) { w.Activate(); } };
        PanelHeader.Host = this;
    }

    /// <summary>The panel control for an id, made the first time it's needed.</summary>
    public FrameworkElement Panel(string id)
    {
        if (_panels.TryGetValue(id, out var panel)) return panel;
        panel = id switch
        {
            "Explorer" => new ExplorerPanel(),
            "Search" => new SearchPanel(),
            "Tags" => new TagsPanel(),
            "Music" => new MusicPanel(),
            "Video" => new VideoPanel(),
            "Sketch" => new SketchPanel(),
            "Outline" => new OutlinePanel(),
            "Links" => new LinksPanel(),
            _ => throw new ArgumentException($"No panel called {id}"),
        };
        // Set explicitly: a panel moves between windows and must not depend on where it sits.
        panel.DataContext = _vm;
        _panels[id] = panel;
        return panel;
    }

    public IEnumerable<PanelWindow> FloatingWindows => _windows.Values;

    /// <summary>Make the controls match the layout.</summary>
    public void Apply()
    {
        var layout = _vm.Layout;
        Place(_leftHost, layout.ActiveLeft);
        Place(_rightHost, layout.ActiveRight);
        foreach (var id in PanelLayout.AllPanels)
        {
            if (layout.SideOf(id) == DockSide.Floating) EnsureWindow(id);
            else CloseWindow(id);
        }
    }

    /// <summary>The main window is closing: its owned pop-outs close too, but they should stay popped out next time.</summary>
    public void Shutdown()
    {
        _shuttingDown = true;
        foreach (var w in _windows.Values.ToList()) RememberBounds(w);
    }

    private void Place(ContentControl host, string? id)
    {
        var panel = id is null ? null : Panel(id);
        if (ReferenceEquals(host.Content, panel)) return;
        Detach(panel);
        host.Content = panel;
    }

    private static void Detach(FrameworkElement? panel)
    {
        if (panel?.Parent is ContentControl owner) owner.Content = null;
    }

    // ------------------------------------------------------------------ pop-out windows

    private void EnsureWindow(string id)
    {
        // A window can only own others once it has been shown; the main window calls Apply again when it loads.
        if (_windows.ContainsKey(id) || !_main.IsLoaded) return;
        var panel = Panel(id);
        var w = new PanelWindow(id, _vm.PanelTabs[id].Title) { Owner = _main, DataContext = _vm };
        if (_vm.Layout.FloatingBounds(id) is { } b && IsOnScreen(b))
        {
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.Left = b[0]; w.Top = b[1]; w.Width = b[2]; w.Height = b[3];
        }
        else
        {
            // Beside the main window's right edge, or inside it if that's off-screen.
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            double left = _main.Left + _main.ActualWidth - w.Width - 40, top = _main.Top + 80;
            w.Left = double.IsFinite(left) ? left : 100;
            w.Top = double.IsFinite(top) ? top : 100;
        }
        Detach(panel);
        w.Panel = panel;
        w.LocationChanged += (_, _) => { RememberBounds(w); if (_movingWindow == id) ShowDockHint(SnapSide()); };
        w.SizeChanged += (_, _) => RememberBounds(w);
        w.Closed += (_, _) => OnWindowClosed(w);
        _windows[id] = w;
        w.Show();
    }

    private void CloseWindow(string id)
    {
        if (!_windows.Remove(id, out var w)) return;
        w.ClosingByCode = true;
        RememberBounds(w);
        w.Panel = null;
        w.Close();
    }

    private void OnWindowClosed(PanelWindow w)
    {
        if (w.ClosingByCode || _shuttingDown) return;
        _windows.Remove(w.PanelId);
        w.Panel = null;
        // Closed by the user (✕, Alt+F4): back where it came from.
        _vm.Layout.Move(w.PanelId, _vm.Layout.DockBackSide(w.PanelId));
    }

    private void RememberBounds(PanelWindow w)
    {
        if (w.WindowState == WindowState.Normal && w.IsLoaded)
            _vm.Layout.RememberFloatingBounds(w.PanelId, w.Left, w.Top, w.ActualWidth, w.ActualHeight);
    }

    private static bool IsOnScreen(double[] b) =>
        b[0] < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 60
        && b[1] < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 40
        && b[0] + b[2] > SystemParameters.VirtualScreenLeft + 60
        && b[1] > SystemParameters.VirtualScreenTop - 20;

    // ------------------------------------------------------------------ IPanelDockHost: ⋯ menu

    public void ShowPanelMenu(string panelId, FrameworkElement placementTarget)
    {
        var side = _vm.Layout.SideOf(panelId);
        var menu = new ContextMenu { PlacementTarget = placementTarget, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        menu.Items.Add(Item("Move to the left", Icons.MoveLeft, side != DockSide.Left, () => _vm.MovePanel(panelId, DockSide.Left)));
        menu.Items.Add(Item("Move to the right", Icons.MoveRight, side != DockSide.Right, () => _vm.MovePanel(panelId, DockSide.Right)));
        menu.Items.Add(Item("Pop out into a window", Icons.PopOut, side != DockSide.Floating, () => PopOut(panelId, null)));
        menu.Items.Add(new Separator());
        if (side == DockSide.Floating)
            menu.Items.Add(Item("Dock it back", Icons.DockBack, true, () => ClosePanel(panelId)));
        else
            menu.Items.Add(Item(side == DockSide.Left ? "Hide the left side" : "Hide the right side", Icons.Close, true,
                () => _vm.Layout.SetSideOpen(side, false)));
        menu.IsOpen = true;

        static MenuItem Item(string header, string glyph, bool enabled, Action run)
        {
            var item = new MenuItem { Header = header, Tag = glyph, IsEnabled = enabled };
            item.Click += (_, _) => run();
            return item;
        }
    }

    public void ClosePanel(string panelId)
    {
        if (_vm.Layout.SideOf(panelId) == DockSide.Floating)
            _vm.Layout.Move(panelId, _vm.Layout.DockBackSide(panelId));
        else
            _vm.Layout.SetSideOpen(_vm.Layout.SideOf(panelId), false);
    }

    /// <summary>Pop a panel out; at <paramref name="screenDip"/> if given (a drag that ended outside the main window).</summary>
    public void PopOut(string panelId, Point? screenDip)
    {
        if (screenDip is { } p)
        {
            var panel = Panel(panelId);
            double width = panel.ActualWidth > 150 ? panel.ActualWidth : 340;
            double height = panel.ActualHeight > 200 ? panel.ActualHeight : 620;
            _vm.Layout.RememberFloatingBounds(panelId, p.X - 60, p.Y - 16, width, height);
        }
        _vm.MovePanel(panelId, DockSide.Floating);
    }

    // ------------------------------------------------------------------ IPanelDockHost: dragging

    public void BeginPanelDrag(string panelId, PanelHeader header)
    {
        if (_vm.Layout.SideOf(panelId) == DockSide.Floating && _windows.TryGetValue(panelId, out var w))
        {
            DragFloatingWindow(panelId, w);
            return;
        }

        _dragCancelled = false;
        _droppedOnMain = false;
        QueryContinueDragEventHandler onQuery = (_, e) => { if (e.EscapePressed) _dragCancelled = true; };
        DragDrop.AddQueryContinueDragHandler(header, onQuery);
        try
        {
            DragDrop.DoDragDrop(header, new DataObject(DragFormat, panelId), DragDropEffects.Move);
        }
        finally
        {
            DragDrop.RemoveQueryContinueDragHandler(header, onQuery);
            ShowDockHint(null);
        }
        // Let go outside the main window: that's a pop-out, right where the mouse is.
        if (!_dragCancelled && !_droppedOnMain) PopOut(panelId, CursorDip());
    }

    /// <summary>Moving a pop-out window by its panel header; let go near the main window's left/right edge to dock.</summary>
    private void DragFloatingWindow(string panelId, PanelWindow w)
    {
        if (Mouse.LeftButton != MouseButtonState.Pressed) return;
        _movingWindow = panelId;
        try { w.DragMove(); }
        catch (InvalidOperationException) { }
        finally { _movingWindow = null; }
        var side = SnapSide();
        ShowDockHint(null);
        if (side is { } s) _vm.MovePanel(panelId, s);
    }

    /// <summary>Called by the main window while a panel is dragged over it.</summary>
    public bool HandleDragOver(DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DragFormat)) return false;
        e.Effects = DragDropEffects.Move;
        e.Handled = true;
        ShowDockHint(SideAt(e.GetPosition(_area)));
        return true;
    }

    public bool HandleDrop(DragEventArgs e)
    {
        if (e.Data.GetData(DragFormat) is not string id) return false;
        e.Handled = true;
        _droppedOnMain = true;
        ShowDockHint(null);
        _vm.MovePanel(id, SideAt(e.GetPosition(_area)));
        return true;
    }

    public void HandleDragLeave() => ShowDockHint(null);

    private DockSide SideAt(Point inArea) => inArea.X < _area.ActualWidth / 2 ? DockSide.Left : DockSide.Right;

    /// <summary>For a pop-out being moved: the side whose edge the mouse is near, if any.</summary>
    private DockSide? SnapSide()
    {
        if (!_main.IsVisible || _main.WindowState == WindowState.Minimized) return null;
        Point p;
        try { p = _area.PointFromScreen(CursorPixels()); }
        catch (InvalidOperationException) { return null; }
        if (p.Y < 0 || p.Y > _area.ActualHeight) return null;
        if (p.X >= -SnapDistance / 3 && p.X <= SnapDistance) return DockSide.Left;
        if (p.X <= _area.ActualWidth + SnapDistance / 3 && p.X >= _area.ActualWidth - SnapDistance) return DockSide.Right;
        return null;
    }

    /// <summary>The "Dock left / Dock right" highlights over the main window. Null hides both.</summary>
    private void ShowDockHint(DockSide? side)
    {
        bool show = side is not null;
        _leftZone.Visibility = _rightZone.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        _leftZone.Opacity = side == DockSide.Left ? 1 : 0.35;
        _rightZone.Opacity = side == DockSide.Right ? 1 : 0.35;
    }

    // ------------------------------------------------------------------ cursor

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X, Y; }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint p);

    /// <summary>The mouse in screen pixels (WPF's own mouse position isn't reliable during or right after a drag).</summary>
    private static Point CursorPixels() => GetCursorPos(out var p) ? new Point(p.X, p.Y) : new Point();

    /// <summary>The mouse in screen DIPs, the units Window.Left/Top use.</summary>
    private Point CursorDip()
    {
        var px = CursorPixels();
        var source = PresentationSource.FromVisual(_main);
        return source?.CompositionTarget?.TransformFromDevice.Transform(px) ?? px;
    }
}
