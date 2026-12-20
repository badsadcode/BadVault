using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BadVault.ViewModels;

namespace BadVault.Views.Panels;

public partial class MusicPanel : PanelBase
{
    private const string ReorderFormat = "BadVault.SongIndex";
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
        // Double-clicking a playlist: the first click opened it, the second lands on whatever song is there now.
        if (Environment.TickCount64 - _listOpenedAt < 600) return;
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
        else if (e.Key == Key.F2 && TrackList.SelectedItems.Count > 0) { _ = Music?.EditTags(InListOrder()); e.Handled = true; }
        else if (e.Key == Key.Delete && Music is { IsOpenListShown: true, OpenList.IsPlaylist: true } && TrackList.SelectedItems.Count > 0)
        {
            int at = TrackList.SelectedIndex;
            RemoveSelectedFromPlaylist();
            if (TrackList.Items.Count > 0) Select(TrackList, Math.Min(at, TrackList.Items.Count - 1));
            e.Handled = true;
        }
        else if (ReorderKey(e) is not 0 and var step && Music is { CanReorder: true }) { Step(TrackList, step); e.Handled = true; }
        else if (Keyboard.Modifiers == ModifierKeys.None && Digit(e.Key) is >= 0 and <= 5 and var stars && TrackList.SelectedItems.Count > 0)
        {
            RateSelected(stars);
            e.Handled = true;
        }
    }

    private void OnEditTags(object sender, RoutedEventArgs e) => _ = Music?.EditTags(InListOrder());
    private void OnOrganize(object sender, RoutedEventArgs e) => _ = Music?.Organize(InListOrder());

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

    // ------------------------------------------------------------------ playlists

    private List<TrackViewModel> SelectedTracks => TrackList.SelectedItems.OfType<TrackViewModel>().ToList();

    private void RemoveSelectedFromPlaylist() => Music?.RemoveFromOpenList(SelectedTracks);
    private void OnRemoveFromPlaylist(object sender, RoutedEventArgs e) => RemoveSelectedFromPlaylist();

    /// <summary>The song menu depends on where you are and which playlists there are.</summary>
    private void OnTrackMenuOpened(object sender, RoutedEventArgs e)
    {
        if (Music is not { } music) return;
        RemoveFromPlaylistMenu.Visibility = music is { IsOpenListShown: true, OpenList.IsPlaylist: true } ? Visibility.Visible : Visibility.Collapsed;
        AddToPlaylistMenu.Items.Clear();
        var create = new MenuItem { Header = "New playlist…", Tag = Icons.Add };
        create.Click += (_, _) => music.Playlists.CreateWith(InListOrder());
        AddToPlaylistMenu.Items.Add(create);
        var lists = music.Playlists.Items.Where(i => i.IsPlaylist && i != (music.IsOpenListShown ? music.OpenList : null)).ToList();
        if (lists.Count > 0) AddToPlaylistMenu.Items.Add(new Separator());
        foreach (var list in lists)
        {
            var item = new MenuItem { Header = new TextBlock { Text = list.Name } }; // a TextBlock: "_" in a name isn't a shortcut
            item.Click += (_, _) => music.Playlists.Add(list, InListOrder());
            AddToPlaylistMenu.Items.Add(item);
        }

        LeaveAloneMenu.Items.Clear();
        var folders = TrackList.SelectedItem is TrackViewModel t ? music.FoldersOf(t) : [];
        LeaveAloneMenu.Visibility = folders.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var (folder, name, songs) in folders)
        {
            var item = new MenuItem { Header = new TextBlock { Text = name }, InputGestureText = songs == 1 ? "1 song" : $"{songs:N0} songs" };
            item.Click += (_, _) => music.LeaveAlone(folder);
            LeaveAloneMenu.Items.Add(item);
        }
    }

    /// <summary>The selected songs from top to bottom, not in the order they were clicked.</summary>
    private List<TrackViewModel> InListOrder()
    {
        var selected = SelectedTracks;
        if (selected.Count < 2 || Music is null) return selected;
        var picked = selected.ToHashSet();
        return Music.Rows.OfType<TrackViewModel>().Where(picked.Contains).ToList();
    }

    private long _listOpenedAt;

    private void OnListClick(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not SongListItem item) return;
        Music?.Open(item);
        _listOpenedAt = Environment.TickCount64;
    }

    private void OnListsKeyDown(object sender, KeyEventArgs e)
    {
        if (Music is null || ListOfLists.SelectedItem is not SongListItem item) return;
        if (e.Key == Key.Enter) Music.Open(item);
        else if (e.Key == Key.F2) Music.Playlists.RenameCommand.Execute(item);
        else if (e.Key == Key.Delete) Music.Playlists.DeleteCommand.Execute(item);
        else return;
        e.Handled = true;
    }

    private void OnListContextMenu(object sender, ContextMenuEventArgs e)
    {
        if (sender is not ListBoxItem { DataContext: SongListItem item } row) return;
        e.Handled = true;
        ShowListMenu(item, row, System.Windows.Controls.Primitives.PlacementMode.MousePoint);
    }

    private void OnListMenu(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: SongListItem item } button) ShowListMenu(item, button, System.Windows.Controls.Primitives.PlacementMode.Bottom);
    }

    private void ShowListMenu(SongListItem item, UIElement at, System.Windows.Controls.Primitives.PlacementMode placement)
    {
        if (Music is not { } music) return;
        var menu = new ContextMenu { PlacementTarget = at, Placement = placement };
        void Add(string header, string glyph, ICommand command) => menu.Items.Add(new MenuItem { Header = header, Tag = glyph, Command = command, CommandParameter = item });
        Add("Play", Icons.Play, music.PlayListCommand);
        if (item.IsSmart) Add("Edit the rules…", Icons.Edit, music.Playlists.EditSmartCommand);
        Add("Rename…", Icons.Rename, music.Playlists.RenameCommand);
        Add("Export as .m3u8…", Icons.Export, music.Playlists.ExportCommand);
        menu.Items.Add(new Separator());
        Add("Delete", Icons.Delete, music.Playlists.DeleteCommand);
        menu.IsOpen = true;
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
            if (QueueList.Items.Count > 0) Select(QueueList, Math.Min(i, QueueList.Items.Count - 1));
            e.Handled = true;
        }
        else if (ReorderKey(e) is not 0 and var step) { Step(QueueList, step); e.Handled = true; }
    }

    // ------------------------------------------------------------------ reordering: up next, and an open playlist

    /// <summary>Alt+↑ is -1, Alt+↓ is 1, anything else 0.</summary>
    private static int ReorderKey(KeyEventArgs e) => Keyboard.Modifiers != ModifierKeys.Alt ? 0 : e.SystemKey switch { Key.Up => -1, Key.Down => 1, _ => 0 };

    private void Step(ListBox list, int step)
    {
        int from = list.SelectedIndex, to = from + step;
        if (from < 0 || to < 0 || to >= list.Items.Count) return;
        Move(list, from, to);
    }

    private void Move(ListBox list, int from, int to)
    {
        if (list == QueueList) Music?.MoveInQueue(from, to); else Music?.MoveInOpenList(from, to);
        Select(list, Math.Clamp(to, 0, list.Items.Count - 1));
    }

    private static void Select(ListBox list, int index)
    {
        list.SelectedIndex = index;
        list.ScrollIntoView(list.SelectedItem);
        list.UpdateLayout(); // the list may have been rebuilt: its rows exist after this
        (list.ItemContainerGenerator.ContainerFromIndex(index) as ListBoxItem)?.Focus();
    }

    // Drag to reorder: a few pixels of movement on an item starts the drag; the drop slot follows the mouse.

    private void OnReorderMouseDown(object sender, MouseButtonEventArgs e)
    {
        var list = (ListBox)sender;
        var item = list == QueueList || Music is { CanReorder: true } ? ContainerUnder(e.OriginalSource) : null;
        _dragStart = item is null ? null : e.GetPosition(list);
        _dragIndex = item is null ? -1 : list.ItemContainerGenerator.IndexFromContainer(item);
    }

    private void OnReorderMouseMove(object sender, MouseEventArgs e)
    {
        var list = (ListBox)sender;
        if (_dragStart is not { } start || e.LeftButton != MouseButtonState.Pressed || _dragIndex < 0) return;
        var d = e.GetPosition(list) - start;
        if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        int index = _dragIndex;
        _dragStart = null;
        DragDrop.DoDragDrop(list, new DataObject(ReorderFormat, index), DragDropEffects.Move);
    }

    private void OnReorderDragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(ReorderFormat)) return; // files: the window takes those
        e.Effects = DragDropEffects.Move;
        e.Handled = true;
    }

    private void OnReorderDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(ReorderFormat) is not int from) return;
        e.Handled = true;
        var list = (ListBox)sender;
        int to;
        if (ContainerUnder(e.OriginalSource) is { } target)
        {
            to = list.ItemContainerGenerator.IndexFromContainer(target);
            // Lower half of an item: the slot after it.
            if (e.GetPosition(target).Y > target.ActualHeight / 2) to++;
            if (from < to) to--; // removing the dragged item first shifts the slot up
        }
        else to = list.Items.Count - 1; // below the last item
        Move(list, from, to);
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
