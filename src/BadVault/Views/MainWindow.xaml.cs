using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using BadVault.ViewModels;

namespace BadVault.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly Storyboard _equalizer;
    private readonly DockManager _dock;
    private double _sidebarWidth;
    private double _rightWidth;

    public MainWindow(MainViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        DataContext = vm;
        _equalizer = (Storyboard)FindResource("EqualizerAnim");

        RestoreWindowBounds();
        _sidebarWidth = Math.Max(180, vm.Settings.SidebarWidth);
        _rightWidth = Math.Max(160, vm.Settings.RightPanelWidth);
        _dock = new DockManager(this, vm, LeftHost, RightHost, MainArea, LeftDropZone, RightDropZone);
        ApplyPanelLayout();

        vm.PropertyChanged += OnVmPropertyChanged;
        vm.Layout.Changed += OnLayoutChanged;
        MainArea.SizeChanged += (_, e) => { if (e.WidthChanged) ApplyPanelLayout(); };
        vm.Music.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MusicViewModel.IsPlaying)) UpdateEqualizer(); };
        vm.PaletteRequested += ShowPalette;
        vm.FocusSearchRequested += () => Dispatcher.BeginInvoke(() => (_dock.Panel("Search") as Panels.SearchPanel)?.FocusSearchBox(),
            System.Windows.Threading.DispatcherPriority.Loaded);
        Loaded += (_, _) => _dock.Apply(); // pop-out windows need a shown owner

        ShortcutList.ItemsSource = new Shortcut[]
        {
            new Shortcut("Ctrl+P", "Quick open"), new Shortcut("Ctrl+Shift+P", "Command palette"),
            new Shortcut("Ctrl+N", "New note"), new Shortcut("Ctrl+Shift+D", "Daily note"),
            new Shortcut("Ctrl+E", "Edit / split / preview"), new Shortcut("Ctrl+Shift+F", "Search vault"),
            new Shortcut("[[", "Link a note"), new Shortcut("Ctrl+Click", "Follow link"),
            new Shortcut("Ctrl+D", "Duplicate line"), new Shortcut("Alt+↑ / ↓", "Move line"),
            new Shortcut("Ctrl+/", "Toggle comment"), new Shortcut("Ctrl+Space", "Autocomplete"),
            new Shortcut("Ctrl+B / I / K", "Bold / italic / link"), new Shortcut("Ctrl+T", "Toggle task"),
            new Shortcut("F11", "Zen mode"), new Shortcut("Ctrl+Shift+F11", "Focus mode"), new Shortcut("Ctrl+Alt+Space", "Play / pause music or video"),
            new Shortcut("Ctrl+Alt+T", "Link this moment of the video"), new Shortcut("Ctrl+Alt+P", "Picture from the video"),
        };

        StateChanged += (_, _) => UpdateMaximizedState();
        PreviewMouseMove += OnFocusMouseMove;
        KeyDown += (_, e) =>
        {
            // Esc leaves Focus mode, unless something inside (search box, completion) already used it.
            // In Write mode the page gets the first say (find bar, / menu, link box are its own).
            if (e.Key == Key.Escape && _vm.IsFocusMode && !e.Handled)
            {
                e.Handled = true;
                if (_vm.ActiveDocument is { ShowsWrite: true, Host: DocumentView view }) _ = view.WriteEscapeInFocusAsync();
                else _vm.IsFocusMode = false;
            }
        };
        vm.FocusGoalReached += () => ShowFocusBar(TimeSpan.FromSeconds(5));
        _focusBarTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
        _focusBarTimer.Tick += (_, _) => { _focusBarTimer.Stop(); if (!KeepFocusBar()) SetFocusBar(false); };
        Services.ThemeService.Changed += ApplyThemeToChrome;
        Closed += (_, _) => Services.ThemeService.Changed -= ApplyThemeToChrome;
        SourceInitialized += (_, _) => { EnableRoundedCorners(); HookMediaControls(); };
        Closed += (_, _) => _mediaControls?.Dispose();
        Closing += OnClosing;
        Drop += OnDrop;
        DragOver += (_, e) =>
        {
            if (_dock.HandleDragOver(e)) return;
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        };
        DragLeave += (_, _) => _dock.HandleDragLeave();
    }

    // ================================================================== system media controls

    private Services.MediaControls? _mediaControls;

    /// <summary>
    /// Media keys and the Windows volume overlay. Once Windows delivers the media keys through these, the
    /// window's own MediaPlayPause/Next/Previous bindings go, or a key press while focused would count twice.
    /// </summary>
    private void HookMediaControls()
    {
        _mediaControls = Services.MediaControls.TryCreate(new WindowInteropHelper(this).Handle, _vm);
        if (_mediaControls is null) return;
        foreach (var b in InputBindings.OfType<KeyBinding>().Where(b => b.Key is Key.MediaPlayPause or Key.MediaNextTrack or Key.MediaPreviousTrack).ToList())
        {
            System.Windows.Data.BindingOperations.ClearAllBindings(b); // or the orphaned binding complains
            InputBindings.Remove(b);
        }
    }

    // ================================================================== window chrome

    private void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnMaximize(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void OnClose(object sender, RoutedEventArgs e) => Close();
    private void OnExit(object sender, RoutedEventArgs e) => Close();

    /// <summary>View → Theme: rebuilt each time it opens, so new custom theme files show up.</summary>
    private void OnThemeMenuOpened(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource != ThemeMenu) return;
        Services.ThemeService.LoadCatalog();
        ThemeMenu.Items.Clear();
        var browse = new MenuItem { Header = "Browse themes…", FontWeight = FontWeights.SemiBold };
        browse.Click += (_, _) => _vm.BrowseThemes();
        ThemeMenu.Items.Add(browse);
        ThemeMenu.Items.Add(new Separator());

        // Short list: favourites, the built-ins and the current theme. Everything else is in the browser.
        var favourites = _vm.Settings.FavoriteThemes;
        string current = Services.ThemeService.Current.Name;
        var shown = Services.ThemeFilter.Apply(
                Services.ThemeService.All.Select(t => new Services.ThemeEntry(t.Name, t.IsDark ?? true, Services.ThemeService.IsBuiltIn(t.Name), t.Description)),
                null, Services.ThemeKind.All, favourites)
            .Where(t => t.IsBuiltIn || favourites.Contains(t.Name, StringComparer.OrdinalIgnoreCase) || t.Name.Equals(current, StringComparison.OrdinalIgnoreCase));
        foreach (var theme in shown)
        {
            bool fav = favourites.Contains(theme.Name, StringComparer.OrdinalIgnoreCase);
            var item = new MenuItem
            {
                Header = fav ? "★ " + theme.Name : theme.Name,
                IsCheckable = true,
                IsChecked = theme.Name.Equals(current, StringComparison.OrdinalIgnoreCase),
                ToolTip = theme.Description,
            };
            string name = theme.Name;
            item.Click += (_, _) => _vm.SetTheme(name);
            ThemeMenu.Items.Add(item);
        }
        ThemeMenu.Items.Add(new Separator());
        var more = new MenuItem { Header = "Accent colour and more…" };
        more.Click += (_, _) => _vm.OpenSettingsCommand.Execute(null);
        ThemeMenu.Items.Add(more);
        var folder = new MenuItem { Header = "Open custom themes folder" };
        folder.Click += (_, _) =>
        {
            Directory.CreateDirectory(Services.ThemeService.CustomFolder);
            MainViewModel.ShellOpen(Services.ThemeService.CustomFolder);
        };
        ThemeMenu.Items.Add(folder);
    }

    private void UpdateMaximizedState()
    {
        if (_focusRestore is not null) return; // Focus mode owns the frame
        bool max = WindowState == WindowState.Maximized;
        // A maximized WindowChrome window hangs off the screen by the resize border; pad it back in.
        RootBorder.BorderThickness = max ? new Thickness(7) : new Thickness(1);
        RootBorder.BorderBrush = max ? (Brush)FindResource("Bg0") : (Brush)FindResource("BorderBrush");
        MaxButton.Content = max ? "\uE923" : "\uE922";
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    /// <summary>Windows 11 rounded corners for our custom-chrome window (silently ignored on Windows 10).</summary>
    private void EnableRoundedCorners()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int round = 2; // DWMWCP_ROUND
            DwmSetWindowAttribute(hwnd, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, ref round, sizeof(int));
        }
        catch { }
        ApplyThemeToChrome();
    }

    /// <summary>Things the theme can't reach through DynamicResource: the DWM frame and the window border.</summary>
    private void ApplyThemeToChrome()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                int dark = Services.ThemeService.Current?.IsDark == false ? 0 : 1;
                DwmSetWindowAttribute(hwnd, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref dark, sizeof(int));
            }
        }
        catch { }
        UpdateMaximizedState();
    }

    private void RestoreWindowBounds()
    {
        var s = _vm.Settings;
        Width = Math.Max(MinWidth, s.WindowWidth);
        Height = Math.Max(MinHeight, s.WindowHeight);
        bool onScreen = !double.IsNaN(s.WindowLeft) && !double.IsNaN(s.WindowTop)
            && s.WindowLeft < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 100
            && s.WindowTop < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 100
            && s.WindowLeft > SystemParameters.VirtualScreenLeft - 100 && s.WindowTop > SystemParameters.VirtualScreenTop - 50;
        if (onScreen)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = s.WindowLeft;
            Top = s.WindowTop;
        }
        else WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (s.WindowMaximized) WindowState = WindowState.Maximized;
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!_vm.ConfirmUnsaved()) { e.Cancel = true; return; }
        SketchWindow.Current?.CloseKeepingDraft();
        _vm.IsFocusMode = false; // so the normal window size is what gets saved
        var s = _vm.Settings;
        _vm.CaptureSession();
        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        s.WindowLeft = bounds.Left;
        s.WindowTop = bounds.Top;
        s.WindowWidth = bounds.Width;
        s.WindowHeight = bounds.Height;
        s.WindowMaximized = WindowState == WindowState.Maximized;
        RememberPanelWidths();
        s.SidebarWidth = _sidebarWidth;
        s.RightPanelWidth = _rightWidth;
        _dock.Shutdown();
        s.Panels = _vm.Layout.ToState();
        _vm.Music.FinishWriting();
        _vm.Music.StopPlayback();
        _vm.Video.Shutdown();
        s.Save();
    }

    // ================================================================== panel layout

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.IsFocusMode):
                RememberPanelWidths();
                ApplyFocusChrome(_vm.IsFocusMode);
                ApplyPanelLayout();
                break;
            case nameof(MainViewModel.IsZenMode):
                RememberPanelWidths();
                ApplyPanelLayout();
                break;
            case nameof(MainViewModel.ActiveDocument):
                Dispatcher.BeginInvoke(() => Tabs.ScrollIntoView(_vm.ActiveDocument), System.Windows.Threading.DispatcherPriority.Loaded);
                break;
        }
    }

    private void RememberPanelWidths()
    {
        if (SidebarColumn.ActualWidth > 50) _sidebarWidth = SidebarColumn.ActualWidth;
        if (RightColumn.ActualWidth > 50) _rightWidth = RightColumn.ActualWidth;
    }

    private Services.DockSide _preferredSide = Services.DockSide.Left;
    private (bool, string?, bool, string?) _lastSides;

    private void OnLayoutChanged()
    {
        // Whichever side was just opened or switched is the one to keep when the window is too narrow for both.
        var l = _vm.Layout;
        var now = (l.IsOpen(Services.DockSide.Left), l.ActiveLeft, l.IsOpen(Services.DockSide.Right), l.ActiveRight);
        if (now.Item3 && (now.Item3 != _lastSides.Item3 || now.Item4 != _lastSides.Item4)) _preferredSide = Services.DockSide.Right;
        else if (now.Item1 && (now.Item1 != _lastSides.Item1 || now.Item2 != _lastSides.Item2)) _preferredSide = Services.DockSide.Left;
        _lastSides = now;
        RememberPanelWidths();
        ApplyPanelLayout();
    }

    /// <summary>Column widths and visibility from the layout (and Zen), then the panels into their hosts.
    /// A window too narrow for both sides folds one away for now (the saved layout doesn't change).</summary>
    private void ApplyPanelLayout()
    {
        bool zen = _vm.IsZenMode || _vm.IsFocusMode;
        bool side = _vm.Layout.IsOpen(Services.DockSide.Left) && !zen;
        bool right = _vm.Layout.IsOpen(Services.DockSide.Right) && !zen;
        bool rightBar = _vm.HasRightPanels && !zen;

        double avail = MainArea.ActualWidth;
        if (avail > 0)
        {
            const double editorRoom = 380;
            double Need(bool l, bool r) => (zen ? 0 : 48) + (rightBar ? 48 : 0) + editorRoom
                + (l ? _sidebarWidth + 3 : 0) + (r ? _rightWidth + 3 : 0);
            if (side && right && Need(true, true) > avail)
            {
                if (_preferredSide == Services.DockSide.Right) side = false;
                else right = false;
            }
        }

        ActivityColumn.Width = zen ? new GridLength(0) : new GridLength(48);
        ActivityBar.Visibility = zen ? Visibility.Collapsed : Visibility.Visible;
        RightActivityColumn.Width = rightBar ? new GridLength(48) : new GridLength(0);
        RightActivityBar.Visibility = rightBar ? Visibility.Visible : Visibility.Collapsed;
        SidebarColumn.Width = side ? new GridLength(_sidebarWidth) : new GridLength(0);
        Sidebar.Visibility = side ? Visibility.Visible : Visibility.Collapsed;
        SidebarSplitter.Visibility = side ? Visibility.Visible : Visibility.Collapsed;
        RightColumn.Width = right ? new GridLength(_rightWidth) : new GridLength(0);
        RightPanel.Visibility = right ? Visibility.Visible : Visibility.Collapsed;
        RightSplitter.Visibility = right ? Visibility.Visible : Visibility.Collapsed;
        _dock.Apply();
    }

    /// <summary>Right-click an activity bar icon: the same menu as the panel's ⋯.</summary>
    private void OnActivityRightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: PanelTab tab } target)
        {
            _dock.ShowPanelMenu(tab.Id, target);
            e.Handled = true;
        }
    }

    /// <summary>For the smoke test: the panel control and the pop-out windows.</summary>
    internal DockManager Dock => _dock;

    private void UpdateEqualizer()
    {
        if (_vm.Music.IsPlaying) _equalizer.Begin(this, true);
        else _equalizer.Pause(this);
    }

    // ================================================================== focus mode

    private record FocusRestore(WindowState State, Rect Bounds);
    private FocusRestore? _focusRestore;
    private readonly System.Windows.Threading.DispatcherTimer _focusBarTimer;
    private ContextMenu? _goalMenu;

    /// <summary>Full screen on the current monitor, no title/status bar, no resize border; and back.</summary>
    private void ApplyFocusChrome(bool on)
    {
        var chrome = (System.Windows.Shell.WindowChrome)System.Windows.Shell.WindowChrome.GetWindowChrome(this).Clone();
        if (on && _focusRestore is null)
        {
            var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
            _focusRestore = new FocusRestore(WindowState, bounds);
            chrome.CaptionHeight = 0;               // else the top 38px would drag the window instead of placing the caret
            chrome.ResizeBorderThickness = new Thickness(0);
            TitleRow.Height = new GridLength(0);
            TitleBar.Visibility = Visibility.Collapsed;
            StatusRow.Height = new GridLength(0);
            StatusBar.Visibility = Visibility.Collapsed;
            RootBorder.BorderThickness = new Thickness(0);
            System.Windows.Shell.WindowChrome.SetWindowChrome(this, chrome);
            WindowState = WindowState.Normal;
            var screen = MonitorBounds();
            Left = screen.Left; Top = screen.Top; Width = screen.Width; Height = screen.Height;
            FocusOverlay.Visibility = Visibility.Visible;
            ShowFocusBar(TimeSpan.FromSeconds(3)); // a moment to see where the controls are and that Esc leaves
            Dispatcher.BeginInvoke(() => _vm.ActiveDocument?.Host?.FocusEditor(), System.Windows.Threading.DispatcherPriority.Input);
        }
        else if (!on && _focusRestore is { } r)
        {
            _focusRestore = null;
            FocusOverlay.Visibility = Visibility.Collapsed;
            SetFocusBar(false);
            chrome.CaptionHeight = 38;
            chrome.ResizeBorderThickness = new Thickness(6);
            TitleRow.Height = new GridLength(38);
            TitleBar.Visibility = Visibility.Visible;
            StatusRow.Height = new GridLength(26);
            StatusBar.Visibility = Visibility.Visible;
            System.Windows.Shell.WindowChrome.SetWindowChrome(this, chrome);
            Left = r.Bounds.Left; Top = r.Bounds.Top; Width = r.Bounds.Width; Height = r.Bounds.Height;
            WindowState = r.State;
            UpdateMaximizedState();
        }
    }

    /// <summary>The bar appears when the mouse goes near the top edge (or over the bar), and fades a moment after.</summary>
    private void OnFocusMouseMove(object sender, MouseEventArgs e)
    {
        if (_focusRestore is null) return;
        if (e.GetPosition(this).Y < 70 || FocusBar.IsMouseOver) ShowFocusBar(null);
        else if (FocusBar.Opacity > 0 && !_focusBarTimer.IsEnabled) _focusBarTimer.Start();
    }

    private void ShowFocusBar(TimeSpan? forAtLeast)
    {
        if (_focusRestore is null) return;
        SetFocusBar(true);
        _focusBarTimer.Stop();
        _focusBarTimer.Interval = forAtLeast ?? TimeSpan.FromSeconds(1.2);
        _focusBarTimer.Start();
    }

    private bool KeepFocusBar() => FocusBar.IsMouseOver || _goalMenu?.IsOpen == true;

    private void SetFocusBar(bool visible)
    {
        if (visible == FocusBar.IsHitTestVisible && (visible ? FocusBar.Opacity > 0.99 : FocusBar.Opacity < 0.01)) return;
        FocusBar.IsHitTestVisible = visible;
        FocusBar.BeginAnimation(OpacityProperty,
            new DoubleAnimation(visible ? 1 : 0, TimeSpan.FromMilliseconds(visible ? 140 : 380)) { EasingFunction = new QuadraticEase() });
    }

    /// <summary>The goal button: no goal, some word counts, some lengths of time.</summary>
    private void OnFocusGoalClick(object sender, RoutedEventArgs e)
    {
        var s = _vm.Settings;
        _goalMenu = new ContextMenu { PlacementTarget = FocusGoalButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        Add("No goal, just count", "None");
        _goalMenu.Items.Add(new Separator());
        foreach (int n in new[] { 250, 500, 1000, 2000 }) Add($"{n} words", $"Words:{n}");
        _goalMenu.Items.Add(new Separator());
        foreach (int n in new[] { 15, 25, 45, 60 }) Add($"{n} minutes", $"Minutes:{n}");
        _goalMenu.Closed += (_, _) => ShowFocusBar(null);
        _goalMenu.IsOpen = true;

        void Add(string header, string spec)
        {
            string current = s.FocusGoal == "None" ? "None" : $"{s.FocusGoal}:{s.FocusGoalTarget}";
            var item = new MenuItem { Header = header, IsCheckable = true, IsChecked = current.Equals(spec, StringComparison.OrdinalIgnoreCase) };
            item.Click += (_, _) => _vm.SetFocusGoalCommand.Execute(spec);
            _goalMenu!.Items.Add(item);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public NativeRect Monitor; public NativeRect Work; public uint Flags; }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    /// <summary>The whole monitor this window is on (taskbar included), in DIPs.</summary>
    private Rect MonitorBounds()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(MonitorFromWindow(hwnd, 2 /* MONITOR_DEFAULTTONEAREST */), ref info)
                && PresentationSource.FromVisual(this)?.CompositionTarget is { } target)
            {
                var m = target.TransformFromDevice;
                var tl = m.Transform(new Point(info.Monitor.Left, info.Monitor.Top));
                var br = m.Transform(new Point(info.Monitor.Right, info.Monitor.Bottom));
                return new Rect(tl, br);
            }
        }
        catch { }
        return new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);
    }

    // ================================================================== palette

    private void ShowPalette(string mode)
    {
        var palette = new CommandPaletteWindow(new CommandPaletteViewModel(_vm, mode), this);
        palette.Show();
    }

    // ================================================================== tabs

    private static T? FindAncestor<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d is not null && d is not T)
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return d as T;
    }

    private void OnTabMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle) return;
        var item = FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
        if (item?.DataContext is DocumentViewModel doc)
        {
            _vm.CloseDocumentCommand.Execute(doc);
            e.Handled = true;
        }
    }

    private void OnTabWheel(object sender, MouseWheelEventArgs e)
    {
        TabScroller.ScrollToHorizontalOffset(TabScroller.HorizontalOffset - e.Delta);
        e.Handled = true;
    }

    // ================================================================== drag & drop

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (_dock.HandleDrop(e)) return;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
        // A single folder becomes the vault; files get opened (audio goes to the music player).
        if (paths.Length == 1 && Directory.Exists(paths[0]))
        {
            await _vm.OpenVaultAsync(paths[0]);
            return;
        }
        var audio = paths.Where(p => MusicViewModel.AudioExtensions.Contains(Path.GetExtension(p), StringComparer.OrdinalIgnoreCase)).ToList();
        if (audio.Count > 0)
        {
            int added = _vm.Music.AddTracks(audio);
            _vm.ShowToast($"🎵 Added {added} track(s)");
        }
        var playlists = paths.Where(p => Services.M3u.Extensions.Contains(Path.GetExtension(p), StringComparer.OrdinalIgnoreCase)).ToList();
        _vm.Music.Playlists.Import(playlists);
        // One video at a time: of several, the first.
        var videos = paths.Where(Services.Video.VideoFormats.IsVideo).Skip(1);
        foreach (var p in paths.Except(audio).Except(playlists).Except(videos).Where(File.Exists)) _vm.OpenFile(p);
    }
}

/// <summary>double → left margin. Used for outline indentation.</summary>
public sealed class IndentConverter : IValueConverter
{
    public static readonly IndentConverter Instance = new();
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        new Thickness(value is double d ? d : 0, 0, 0, 0);
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>One row of the welcome screen's shortcut list. A record, because WPF binds to properties, not tuple fields.</summary>
public sealed record Shortcut(string Keys, string Action);
