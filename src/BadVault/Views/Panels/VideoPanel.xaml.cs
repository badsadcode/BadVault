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

    private void OnSubtitleButton(object sender, RoutedEventArgs e)
    {
        if (_video is { } video) ShowSubtitleMenu(video, SubtitleButton);
    }

    /// <summary>Subtitles (off, inside the video, next to it, a file), their size and timing, and the sound tracks.</summary>
    public static void ShowSubtitleMenu(VideoViewModel video, FrameworkElement under)
    {
        var menu = new ContextMenu { PlacementTarget = under, Placement = PlacementMode.Top };
        void Add(object header, bool check, Action run, bool enabled = true)
        {
            var item = new MenuItem { Header = header, IsChecked = check, IsEnabled = enabled };
            item.Click += (_, _) => run();
            menu.Items.Add(item);
        }
        void Heading(string text) => menu.Items.Add(new MenuItem { Header = text, IsEnabled = false, FontSize = 11, FontWeight = FontWeights.SemiBold });

        Add("No subtitles", video.Subtitle is null, () => video.PickSubtitleCommand.Execute(null));
        var files = video.SubtitleChoices.Where(c => !c.IsInside).ToList();
        var inside = video.SubtitleChoices.Where(c => c.IsInside).ToList();
        if (files.Count > 0) { Heading("Next to the video"); foreach (var c in files) Add(c.Name, c == video.Subtitle, () => video.PickSubtitleCommand.Execute(c)); }
        if (inside.Count > 0) { Heading("Inside the video"); foreach (var c in inside) Add(c.Name, c == video.Subtitle, () => video.PickSubtitleCommand.Execute(c)); }
        Add("Choose a file…", false, () => video.ChooseSubtitleFileCommand.Execute(null));

        menu.Items.Add(new Separator());
        var size = new MenuItem { Header = "Size" };
        foreach (var (name, value) in new[] { ("Small", 0.75), ("Normal", 1.0), ("Large", 1.25), ("Larger", 1.5), ("Huge", 2.0) })
        {
            var item = new MenuItem { Header = name, IsChecked = Math.Abs(video.SubtitleSize - value) < 0.01 };
            item.Click += (_, _) => video.SubtitleSize = value;
            size.Items.Add(item);
        }
        menu.Items.Add(size);
        Add("Earlier", false, () => video.ShiftSubtitles(-0.1), video.HasSubtitles);
        ((MenuItem)menu.Items[^1]).InputGestureText = "G";
        Add("Later", false, () => video.ShiftSubtitles(0.1), video.HasSubtitles);
        ((MenuItem)menu.Items[^1]).InputGestureText = "H";
        Add(video.SubtitleDelay == 0 ? "On time" : video.DelayText + " (back to on time)", false, () => video.ResetSubtitleDelayCommand.Execute(null), video.SubtitleDelay != 0);

        if (video.SoundTracks.Count > 1)
        {
            menu.Items.Add(new Separator());
            Heading("Sound");
            foreach (var t in video.SoundTracks) Add(t.Name, t.Index == video.SoundTrack, () => video.SoundTrack = t.Index);
        }
        menu.IsOpen = true;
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
        (e.Data.GetDataPresent(DataFormats.FileDrop) ? e.Data.GetData(DataFormats.FileDrop) as string[] : null)?
            .FirstOrDefault(f => VideoFormats.IsVideo(f) || Subtitles.IsSubtitleFile(f));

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
        if (Subtitles.IsSubtitleFile(path)) _video?.UseSubtitleFile(path); // subtitles dropped on the video they're for
        else _video?.Open(path);
    }
}
