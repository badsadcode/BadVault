using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using BadVault.Services.Video;
using BadVault.ViewModels;

namespace BadVault.Views.Panels;

/// <summary>
/// The video and its controls. What you can't see doesn't play: hiding the panel pauses it.
/// Click the picture and the keys are the video's (see <see cref="VideoViewModel.HandleKey"/>).
/// </summary>
public partial class VideoPanel : PanelBase
{
    private VideoViewModel? _video;

    public VideoPanel()
    {
        InitializeComponent();
        Screen.PixelsChanged += (w, h) => _video?.SetScreenSize(this, w, h);
        DataContextChanged += (_, _) => Watch(Vm?.Video);
        Loaded += (_, _) => ApplyStayOnTop(); // it moved into another window
        IsVisibleChanged += (_, _) =>
        {
            if (_video is not { } video) return;
            if (IsVisible) { video.Engine.IsVisible = true; return; }
            // Moving to the other side or into a window hides it for a moment too, so look again when things have settled.
            Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                if (IsVisible || video.IsFullScreen) return;
                video.Engine.IsVisible = false;
                video.Pause();
            });
        };
    }

    private void Watch(VideoViewModel? video)
    {
        if (ReferenceEquals(video, _video)) return;
        if (_video is not null)
        {
            _video.FullScreenToggleRequested -= ToggleFullScreen;
            _video.PropertyChanged -= OnVideoChanged;
        }
        _video = video;
        if (video is null) return;
        video.FullScreenToggleRequested += ToggleFullScreen;
        video.PropertyChanged += OnVideoChanged;
    }

    private void OnVideoChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(VideoViewModel.StayOnTop)) ApplyStayOnTop();
    }

    private void ToggleFullScreen()
    {
        if (_video is { } video) VideoFullScreen.Toggle(video, this);
    }

    /// <summary>In its own window the panel can stay above other programs.</summary>
    private void ApplyStayOnTop()
    {
        if (_video is { } video && Window.GetWindow(this) is PanelWindow window) window.SetStayOnTop(video.StayOnTop);
    }

    /// <summary>A click beside the end card's buttons does nothing (rather than playing it again).</summary>
    private void OnEndCardClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        Focus();
    }

    private void OnScreenClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        Focus(); // the keys are the video's now
        if (_video is not { } video) return;
        video.TogglePlay();
        if (e.ClickCount == 2) { video.TogglePlay(); video.ToggleFullScreen(); } // the first click of the two already paused it
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Handled || _video is null || Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase) return;
        if (_video.HandleKey(e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers)) e.Handled = true;
    }

    private void OnSpeedButton(object sender, RoutedEventArgs e)
    {
        if (_video is { } video) ShowSpeedMenu(video, SpeedButton);
    }

    public static void ShowSpeedMenu(VideoViewModel video, FrameworkElement under)
    {
        var menu = new ContextMenu { PlacementTarget = under, Placement = PlacementMode.Bottom };
        foreach (double speed in VideoFormats.Speeds)
        {
            var item = new MenuItem { Header = speed == 1 ? "Normal" : VideoViewModel.SpeedName(speed), IsChecked = video.Speed == speed };
            item.Click += (_, _) => video.Speed = speed;
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    // A video dropped on the panel, also in its own window. Everything else (a panel being docked, say) is the main window's.

    private static string? DroppedVideo(DragEventArgs e) =>
        (e.Data.GetDataPresent(DataFormats.FileDrop) ? e.Data.GetData(DataFormats.FileDrop) as string[] : null)?.FirstOrDefault(VideoFormats.IsVideo);

    protected override void OnDragOver(DragEventArgs e)
    {
        base.OnDragOver(e);
        if (DroppedVideo(e) is null) return;
        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
    }

    protected override void OnDrop(DragEventArgs e)
    {
        base.OnDrop(e);
        if (DroppedVideo(e) is not { } path) return;
        e.Handled = true;
        _video?.Open(path);
    }
}
