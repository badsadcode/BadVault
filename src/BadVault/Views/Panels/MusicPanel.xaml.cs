using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BadVault.ViewModels;

namespace BadVault.Views.Panels;

public partial class MusicPanel : PanelBase
{
    private const string QueueDragFormat = "BadVault.UpNextIndex";
    private Point? _dragStart;
    private int _dragIndex = -1;

    public MusicPanel() => InitializeComponent();

    private MusicViewModel? Music => Vm?.Music;

    // ------------------------------------------------------------------ equalizer popup

    private long _soundClosedAt;

    private void OnSoundButton(object sender, RoutedEventArgs e)
    {
        // Clicking the button while the popup is open has just closed it: don't open it again.
        if (Music is not null && Environment.TickCount64 - _soundClosedAt > 250) Music.Sound.IsOpen = true;
    }

    private void OnSoundPopupClosed(object? sender, EventArgs e) => _soundClosedAt = Environment.TickCount64;

    private void OnSoundPopupKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || Music is null) return;
        Music.Sound.IsOpen = false;
        e.Handled = true;
    }

    // ------------------------------------------------------------------ songs

    private void OnSortButton(object sender, RoutedEventArgs e)
    {
        var menu = SortButton.ContextMenu;
        menu.PlacementTarget = SortButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void OnTrackDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemUnder(e.OriginalSource) is TrackViewModel t) Music?.PlayTrack(t);
    }

    private void OnTrackKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && TrackList.SelectedItem is TrackViewModel t) { Music?.PlayTrack(t); e.Handled = true; }
        else if (e.Key == Key.Q && Keyboard.Modifiers == ModifierKeys.None && TrackList.SelectedItems.Count > 0)
        {
            Music?.AddToQueue(TrackList.SelectedItems);
            e.Handled = true;
        }
        else if (Keyboard.Modifiers == ModifierKeys.None && Digit(e.Key) is >= 0 and <= 5 and var stars && TrackList.SelectedItems.Count > 0)
        {
            RateSelected(stars);
            e.Handled = true;
        }
    }

    private static int Digit(Key key) => key switch
    {
        >= Key.D0 and <= Key.D9 => key - Key.D0,
        >= Key.NumPad0 and <= Key.NumPad9 => key - Key.NumPad0,
        _ => -1,
    };

    private void RateSelected(int stars) => Music?.Rate(TrackList.SelectedItems.OfType<TrackViewModel>().ToList(), stars);

    private void OnRate(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { CommandParameter: string stars }) RateSelected(int.Parse(stars));
    }

    private void OnPlaySelected(object sender, RoutedEventArgs e)
    {
        if (TrackList.SelectedItem is TrackViewModel t) Music?.PlayTrack(t);
    }

    private void OnShowInFolder(object sender, RoutedEventArgs e)
    {
        if (TrackList.SelectedItem is not TrackViewModel t || !System.IO.File.Exists(t.Path)) return;
        try { Process.Start("explorer.exe", $"/select,\"{t.Path}\""); } catch { /* nothing useful to say */ }
    }

    // ------------------------------------------------------------------ up next

    private void OnQueueDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemUnder(e.OriginalSource) is TrackViewModel t) Music?.PlayFromQueue(t);
    }

    private void OnPlayQueued(object sender, RoutedEventArgs e)
    {
        if (QueueList.SelectedItem is TrackViewModel t) Music?.PlayFromQueue(t);
    }

    private void OnMoveQueuedToTop(object sender, RoutedEventArgs e)
    {
        if (Music is null) return;
        // Keep the selection's order: move them to the top from the last one up.
        var picked = QueueList.SelectedItems.OfType<TrackViewModel>().Select(t => Music.UpNext.IndexOf(t)).Where(i => i >= 0).OrderBy(i => i).ToList();
        for (int k = 0; k < picked.Count; k++) Music.MoveInQueue(picked[k], k);
        QueueList.ScrollIntoView(QueueList.Items.Count > 0 ? QueueList.Items[0] : null);
    }

    private void OnQueueKeyDown(object sender, KeyEventArgs e)
    {
        if (Music is null) return;
        if (e.Key == Key.Enter && QueueList.SelectedItem is TrackViewModel t) { Music.PlayFromQueue(t); e.Handled = true; }
        else if (e.Key == Key.Delete && QueueList.SelectedItems.Count > 0)
        {
            int i = QueueList.SelectedIndex;
            Music.RemoveFromQueue(QueueList.SelectedItems.OfType<TrackViewModel>().ToList());
            if (QueueList.Items.Count > 0) SelectQueued(Math.Min(i, QueueList.Items.Count - 1));
            e.Handled = true;
        }
        else if (Keyboard.Modifiers == ModifierKeys.Alt && e.SystemKey is Key.Up or Key.Down && QueueList.SelectedIndex >= 0)
        {
            int from = QueueList.SelectedIndex, to = from + (e.SystemKey == Key.Up ? -1 : 1);
            if (to >= 0 && to < Music.UpNext.Count) { Music.MoveInQueue(from, to); SelectQueued(to); }
            e.Handled = true;
        }
    }

    private void SelectQueued(int index)
    {
        QueueList.SelectedIndex = index;
        QueueList.ScrollIntoView(QueueList.SelectedItem);
        (QueueList.ItemContainerGenerator.ContainerFromIndex(index) as ListBoxItem)?.Focus();
    }

    // Drag to reorder: a few pixels of movement on an item starts the drag; the drop slot follows the mouse.

    private void OnQueueMouseDown(object sender, MouseButtonEventArgs e)
    {
        var item = ContainerUnder(e.OriginalSource);
        _dragStart = item is null ? null : e.GetPosition(QueueList);
        _dragIndex = item is null ? -1 : QueueList.ItemContainerGenerator.IndexFromContainer(item);
    }

    private void OnQueueMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragStart is not { } start || e.LeftButton != MouseButtonState.Pressed || _dragIndex < 0) return;
        var d = e.GetPosition(QueueList) - start;
        if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        int index = _dragIndex;
        _dragStart = null;
        DragDrop.DoDragDrop(QueueList, new DataObject(QueueDragFormat, index), DragDropEffects.Move);
    }

    private void OnQueueDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(QueueDragFormat) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnQueueDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (Music is null || e.Data.GetData(QueueDragFormat) is not int from) return;
        int to;
        if (ContainerUnder(e.OriginalSource) is { } target)
        {
            to = QueueList.ItemContainerGenerator.IndexFromContainer(target);
            // Lower half of an item: the slot after it.
            if (e.GetPosition(target).Y > target.ActualHeight / 2) to++;
            if (from < to) to--; // removing the dragged item first shifts the slot up
        }
        else to = Music.UpNext.Count - 1; // below the last item
        Music.MoveInQueue(from, to);
        SelectQueued(Math.Clamp(to, 0, Music.UpNext.Count - 1));
    }

    // ------------------------------------------------------------------ helpers

    private static object? ItemUnder(object source) => (source as FrameworkElement)?.DataContext;

    private static ListBoxItem? ContainerUnder(object source)
    {
        for (var d = source as DependencyObject; d is not null; d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is ListBoxItem item) return item;
        return null;
    }
}
