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
        ApplyPanelLayout();

        vm.PropertyChanged += OnVmPropertyChanged;
        vm.Music.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MusicViewModel.IsPlaying)) UpdateEqualizer(); };
        vm.PaletteRequested += ShowPalette;
        vm.FocusSearchRequested += () => Dispatcher.BeginInvoke(() => { SearchBox.Focus(); SearchBox.SelectAll(); });

        ShortcutList.ItemsSource = new Shortcut[]
        {
            new Shortcut("Ctrl+P", "Quick open"), new Shortcut("Ctrl+Shift+P", "Command palette"),
            new Shortcut("Ctrl+N", "New note"), new Shortcut("Ctrl+Shift+D", "Daily note"),
            new Shortcut("Ctrl+E", "Edit / split / preview"), new Shortcut("Ctrl+Shift+F", "Search vault"),
            new Shortcut("[[", "Link a note"), new Shortcut("Ctrl+Click", "Follow link"),
            new Shortcut("Ctrl+D", "Duplicate line"), new Shortcut("Alt+↑ / ↓", "Move line"),
            new Shortcut("Ctrl+/", "Toggle comment"), new Shortcut("Ctrl+Space", "Autocomplete"),
            new Shortcut("Ctrl+B / I / K", "Bold / italic / link"), new Shortcut("Ctrl+T", "Toggle task"),
            new Shortcut("F11", "Zen mode"), new Shortcut("Ctrl+Alt+Space", "Play / pause music"),
        };

        StateChanged += (_, _) => UpdateMaximizedState();
        Services.ThemeService.Changed += ApplyThemeToChrome;
        Closed += (_, _) => Services.ThemeService.Changed -= ApplyThemeToChrome;
        SourceInitialized += (_, _) => EnableRoundedCorners();
        Closing += OnClosing;
        Drop += OnDrop;
        DragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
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
        foreach (var theme in Services.ThemeService.All)
        {
            var item = new MenuItem
            {
                Header = theme.Name,
                IsCheckable = true,
                IsChecked = theme.Name.Equals(Services.ThemeService.Current.Name, StringComparison.OrdinalIgnoreCase),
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
        _vm.Music.StopPlayback();
        s.Save();
    }

    // ================================================================== panel layout

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.IsSidebarVisible):
            case nameof(MainViewModel.IsRightPanelVisible):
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

    private void ApplyPanelLayout()
    {
        bool zen = _vm.IsZenMode;
        bool side = _vm.IsSidebarVisible && !zen;
        bool right = _vm.IsRightPanelVisible && !zen;

        ActivityColumn.Width = zen ? new GridLength(0) : new GridLength(48);
        ActivityBar.Visibility = zen ? Visibility.Collapsed : Visibility.Visible;
        SidebarColumn.Width = side ? new GridLength(_sidebarWidth) : new GridLength(0);
        Sidebar.Visibility = side ? Visibility.Visible : Visibility.Collapsed;
        SidebarSplitter.Visibility = side ? Visibility.Visible : Visibility.Collapsed;
        RightColumn.Width = right ? new GridLength(_rightWidth) : new GridLength(0);
        RightPanel.Visibility = right ? Visibility.Visible : Visibility.Collapsed;
        RightSplitter.Visibility = right ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateEqualizer()
    {
        if (_vm.Music.IsPlaying) _equalizer.Begin(this, true);
        else _equalizer.Pause(this);
    }

    // ================================================================== palette

    private void ShowPalette(string mode)
    {
        var palette = new CommandPaletteWindow(new CommandPaletteViewModel(_vm, mode), this);
        palette.Show();
    }

    // ================================================================== explorer tree

    private void OnTreeSelectionChanged(object sender, RoutedPropertyChangedEventArgs<object> e) =>
        _vm.SelectedNode = e.NewValue as FileNodeViewModel;

    private void OnTreeClick(object sender, MouseButtonEventArgs e)
    {
        // Ignore clicks on the expander arrow; open files on a single click (like Obsidian).
        if (e.OriginalSource is DependencyObject d && FindAncestor<System.Windows.Controls.Primitives.ToggleButton>(d) is not null) return;
        var item = FindAncestor<TreeViewItem>(e.OriginalSource as DependencyObject);
        if (item?.DataContext is FileNodeViewModel node) _vm.OpenNodeCommand.Execute(node);
    }

    private void OnTreeKeyDown(object sender, KeyEventArgs e)
    {
        if (_vm.SelectedNode is not { } node) return;
        switch (e.Key)
        {
            case Key.Enter: _vm.OpenNodeCommand.Execute(node); e.Handled = true; break;
            case Key.Delete: _vm.DeleteCommand.Execute(node); e.Handled = true; break;
        }
    }

    private void OnCollapseAll(object sender, RoutedEventArgs e)
    {
        foreach (var n in MainViewModel.AllNodes(_vm.RootNodes)) n.IsExpanded = false;
    }

    private static T? FindAncestor<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d is not null && d is not T)
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return d as T;
    }

    // ================================================================== tabs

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

    // ================================================================== lists in panels

    private void OnNoteLinkClick(object sender, MouseButtonEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is NoteLink link) _vm.OpenFile(link.Path);
    }

    private void OnOutgoingLinkClick(object sender, MouseButtonEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is NoteLink link)
            _vm.OpenNoteLink(Path.GetFileNameWithoutExtension(link.Path));
    }

    private void OnOutlineClick(object sender, MouseButtonEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is Editor.OutlineItem item) _vm.OpenOutlineItemCommand.Execute(item);
    }

    private void OnTrackDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is TrackViewModel t) _vm.Music.PlayTrack(t);
    }

    private void OnTrackKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && TrackList.SelectedItem is TrackViewModel t) { _vm.Music.PlayTrack(t); e.Handled = true; }
    }

    /// <summary>ListBoxes inside a ScrollViewer swallow the wheel; pass it to the outer ScrollViewer.</summary>
    private void BubbleWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled) return;
        e.Handled = true;
        var parent = (UIElement)((FrameworkElement)sender).Parent;
        parent.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent, Source = sender });
    }

    // ================================================================== drag & drop

    private async void OnDrop(object sender, DragEventArgs e)
    {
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
        foreach (var p in paths.Except(audio).Where(File.Exists)) _vm.OpenFile(p);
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
