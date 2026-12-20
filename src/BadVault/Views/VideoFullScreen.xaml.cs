using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using BadVault.ViewModels;

namespace BadVault.Views;

/// <summary>
/// The video on the whole of one screen: the one the Video panel is on. The controls fade away after a moment without
/// the mouse moving (and the pointer hides), and come back when it moves. Esc, F or a double-click leave.
/// </summary>
public partial class VideoFullScreen : Window
{
    private static VideoFullScreen? _open;
    private readonly VideoViewModel _video;
    private readonly DispatcherTimer _idle = new() { Interval = TimeSpan.FromSeconds(2.5) };
    private Point _lastMouse = new(double.NaN, double.NaN);
    private bool _controlsShown = true;

    /// <summary>The open one, if any (for tests).</summary>
    internal static VideoFullScreen? Current => _open;
    internal bool AreControlsShown => _controlsShown;

    /// <summary>Into full screen on the screen <paramref name="from"/> is on, or out of it.</summary>
    public static void Toggle(VideoViewModel video, FrameworkElement from)
    {
        if (_open is { } open) { open.Close(); return; }
        _open = new VideoFullScreen(video, from);
        _open.Show();
        _open.Activate();
    }

    private VideoFullScreen(VideoViewModel video, FrameworkElement from)
    {
        InitializeComponent();
        _video = video;
        DataContext = video;
        Owner = GetWindow(from) is { IsLoaded: true } owner ? owner : null;
        WindowStartupLocation = WindowStartupLocation.Manual;
        var area = ScreenOf(from);
        Left = area.Left; Top = area.Top; Width = area.Width; Height = area.Height;

        Screen.PixelsChanged += (w, h) => _video.SetScreenSize(this, w, h);
        _idle.Tick += (_, _) => { _idle.Stop(); if (_video.IsPlaying && !IsMouseOverControls()) ShowControls(false); };
        _video.PropertyChanged += OnVideoChanged;
        Loaded += (_, _) => { _video.IsFullScreen = true; Focus(); ShowControls(true); };
        Closed += (_, _) =>
        {
            _open = null;
            _idle.Stop();
            _video.PropertyChanged -= OnVideoChanged;
            _video.ForgetScreen(this);
            _video.IsFullScreen = false;
            Owner?.Activate();
        };
        Deactivated += (_, _) => { if (IsLoaded && !_closing) ShowControls(true); };
    }
    private bool _closing;

    protected override void OnClosing(CancelEventArgs e)
    {
        _closing = true;
        base.OnClosing(e);
    }

    private void OnVideoChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(VideoViewModel.IsPlaying)) ShowControls(true); // paused: they stay; playing: they go again soon
        if (e.PropertyName == nameof(VideoViewModel.HasVideo) && !_video.HasVideo) Close();
    }

    // ------------------------------------------------------------------ controls that fade

    private void ShowControls(bool show)
    {
        _idle.Stop();
        if (show && _video.IsPlaying) _idle.Start();
        Cursor = show ? null : Cursors.None;
        // The controls cover the bottom of the screen: the subtitles go up while they're there.
        Screen.SubtitleLift = show ? Math.Max(0, BottomBar.ActualHeight - 24) : 0;
        if (show == _controlsShown) return;
        _controlsShown = show;
        var fade = new DoubleAnimation(show ? 1 : 0, TimeSpan.FromMilliseconds(show ? 120 : 400));
        TopBar.BeginAnimation(OpacityProperty, fade);
        BottomBar.BeginAnimation(OpacityProperty, fade);
        TopBar.IsHitTestVisible = BottomBar.IsHitTestVisible = show;
    }

    protected override void OnPreviewMouseMove(MouseEventArgs e)
    {
        base.OnPreviewMouseMove(e);
        // WPF also says "the mouse moved" when what's under it changes (the controls fading away), so only real moves count.
        var now = e.GetPosition(this);
        if (Math.Abs(now.X - _lastMouse.X) < 3 && Math.Abs(now.Y - _lastMouse.Y) < 3) return;
        _lastMouse = now;
        ShowControls(true);
    }

    private bool IsMouseOverControls() => TopBar.IsMouseOver || BottomBar.IsMouseOver;

    // ------------------------------------------------------------------ mouse and keys

    private void OnScreenClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (e.ClickCount == 2) { _video.TogglePlay(); Close(); return; } // the first click of the two already paused it
        _video.TogglePlay();
    }

    private void OnLeave(object sender, RoutedEventArgs e) => Close();

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.F4 && Keyboard.Modifiers == ModifierKeys.Alt) { Close(); e.Handled = true; return; }
        if (_video.HandleKey(key, Keyboard.Modifiers)) { e.Handled = true; ShowControls(true); }
        else if (key == Key.Escape) { Close(); e.Handled = true; }
    }

    private void OnSpeedButton(object sender, RoutedEventArgs e) => Panels.VideoPanel.ShowSpeedMenu(_video, SpeedButton);
    private void OnSubtitleButton(object sender, RoutedEventArgs e) => Panels.VideoPanel.ShowSubtitleMenu(_video, SubtitleButton);

    // ------------------------------------------------------------------ which screen

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public NativeRect Monitor, Work; public uint Flags; }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    /// <summary>The whole screen (taskbar too) that <paramref name="from"/>'s window is mostly on, in WPF units.</summary>
    private static Rect ScreenOf(FrameworkElement from)
    {
        var fallback = new Rect(0, 0, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);
        if (PresentationSource.FromVisual(from) is not HwndSource source) return fallback;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromWindow(source.Handle, 2 /* nearest */), ref info)) return fallback;
        var toDips = source.CompositionTarget.TransformFromDevice;
        return new Rect(toDips.Transform(new Point(info.Monitor.Left, info.Monitor.Top)),
                        toDips.Transform(new Point(info.Monitor.Right, info.Monitor.Bottom)));
    }
}
