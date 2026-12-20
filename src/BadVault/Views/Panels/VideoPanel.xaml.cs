using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using BadVault.Services.Video;
using BadVault.ViewModels;

namespace BadVault.Views.Panels;

/// <summary>The video and its controls. What you can't see doesn't play: hiding the panel pauses it.</summary>
public partial class VideoPanel : PanelBase
{
    private VideoViewModel? Video => Vm?.Video;

    public VideoPanel()
    {
        InitializeComponent();
        Screen.PixelsChanged += (w, h) => Video?.Engine.SetScreenSize(w, h);
        IsVisibleChanged += (_, _) =>
        {
            if (Video is not { } video) return;
            if (IsVisible) { video.Engine.IsVisible = true; return; }
            // Moving to the other side or into a window hides it for a moment too, so look again when things have settled.
            Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                if (IsVisible) return;
                video.Engine.IsVisible = false;
                video.Pause();
            });
        };
    }

    private void OnScreenClick(object sender, MouseButtonEventArgs e)
    {
        Video?.TogglePlay();
        e.Handled = true;
    }

    private void OnSpeedButton(object sender, RoutedEventArgs e)
    {
        if (Video is not { } video) return;
        var menu = new ContextMenu { PlacementTarget = SpeedButton, Placement = PlacementMode.Bottom };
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
        Video?.Open(path);
    }
}
