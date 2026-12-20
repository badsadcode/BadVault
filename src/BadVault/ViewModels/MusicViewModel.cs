using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using BadVault.Services;
using BadVault.Services.Audio;
using Microsoft.Win32;

namespace BadVault.ViewModels;

/// <summary>What the Music panel shows below the player.</summary>
public enum MusicPage { Songs, Playlists, UpNext }

public sealed partial class TrackViewModel : ObservableObject, ISongRow
{
    public required string Path { get; set; }
    [ObservableProperty] private string _title = "";
    [ObservableProperty] private string _artist = "";
    [ObservableProperty] private string _album = "";
    public string Genre { get; set; } = "";
    [ObservableProperty] private double _durationSeconds;
    [ObservableProperty] private bool _isCurrent;

    public string Subtitle => string.IsNullOrEmpty(Artist) ? Album : string.IsNullOrEmpty(Album) ? Artist : $"{Artist} · {Album}";
    /// <summary>In one of the music folders (not a loose file dropped on the window).</summary>
    public bool IsInLibrary { get; set; }
    /// <summary>How old the song is (see <see cref="Song.Date"/>); loose files count as new.</summary>
    public DateTime Date { get; set; } = DateTime.UtcNow;
    /// <summary>1 to 5 stars, 0 if not rated.</summary>
    [ObservableProperty] private int _rating;
    [ObservableProperty] private int _plays;
    [ObservableProperty] private DateTime? _lastPlayed;

    public string Stars => new('★', Rating);

    /// <summary>The tooltip: the full title, and what the list has no room for.</summary>
    public string Details
    {
        get
        {
            var lines = new List<string> { Title };
            if (Subtitle.Length > 0) lines.Add(Subtitle);
            lines.Add("From " + Day(Date));
            lines.Add(Plays == 0 ? "Not played yet" : $"Played {(Plays == 1 ? "once" : $"{Plays:N0} times")}{(LastPlayed is { } d ? ", last on " + Day(d) : "")}");
            return string.Join("\n", lines);

            static string Day(DateTime utc) => utc.ToLocalTime().ToString("d MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    public void Show(SongStat stat)
    {
        Rating = stat.Rating;
        Plays = stat.Plays;
        LastPlayed = stat.LastPlayed;
        OnPropertyChanged(nameof(Details));
    }

    partial void OnRatingChanged(int value) => OnPropertyChanged(nameof(Stars));

    /// <summary>See <see cref="SongGroup.IsHeader"/>.</summary>
    public bool IsHeader => false;

    public void Show(Song song)
    {
        IsInLibrary = true;
        Date = song.Date;
        Show(song.Tags);
        OnPropertyChanged(nameof(Details));
    }

    /// <summary>Everything the library knows from the tags (the tag editor starts from it).</summary>
    public SongTags Tags { get; private set; } = new();

    public void Show(SongTags tags)
    {
        Tags = tags;
        Title = tags.Title.Length > 0 ? tags.Title : System.IO.Path.GetFileNameWithoutExtension(Path);
        Artist = tags.Artist;
        Album = tags.Album;
        Genre = tags.Genre;
        DurationSeconds = tags.Seconds;
    }

    partial void OnArtistChanged(string value) => OnPropertyChanged(nameof(Subtitle));
    partial void OnAlbumChanged(string value) => OnPropertyChanged(nameof(Subtitle));
}

/// <summary>
/// The built-in music player: the songs in the user's music folders (remembered by <see cref="MusicLibrary"/>), an up next queue, shuffle/repeat, seek and volume.
/// Because every serious note-taking session needs a soundtrack.
/// </summary>
public sealed partial class MusicViewModel : ObservableObject
{
    /// <summary>A list that can be swapped in one go, instead of thousands of change events.</summary>
    private sealed class BulkList<T> : ObservableCollection<T>
    {
        public void ReplaceAll(IEnumerable<T> items)
        {
            Items.Clear();
            foreach (var t in items) Items.Add(t);
            OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
            OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }
    }

    public static readonly string[] AudioExtensions = { ".mp3", ".wav", ".wma", ".m4a", ".aac", ".flac", ".ogg", ".opus" };

    private readonly AudioEngine _engine = new();
    private readonly AppSettings _settings;
    private readonly DispatcherTimer _timer;
    private readonly PlayOrder<TrackViewModel> _order = new();
    private readonly List<TrackViewModel> _history = new();
    private Pick<TrackViewModel> _queued; // what the engine will play next, gaplessly
    private bool _requeuePending;

    private readonly BulkList<TrackViewModel> _tracks = new();
    private readonly BulkList<object> _rows = new();
    private List<TrackViewModel> _shown = new(); // the list on screen, filtered and sorted
    private SongListItem? _source;               // which list that is (null: the library)
    private List<TrackViewModel> _playing = new(); // the list that plays, when it isn't the one on screen
    private SongListItem? _playingSource;
    private readonly HashSet<string> _collapsed = new(StringComparer.OrdinalIgnoreCase);
    private bool _arrangePending;
    private readonly MusicLibrary _library;
    private readonly SongStats _stats = new(Path.Combine(AppSettings.AppDataDir, "music-stats.json"));
    private readonly PlayCounter _counter = new();
    private readonly TagWriter _tagWriter = new(Path.Combine(AppSettings.AppDataDir, "tag-undo"));
    private readonly SongMover _mover = new(Path.Combine(AppSettings.AppDataDir, "move-undo"));
    private CancellationTokenSource? _writeCancel;
    private Task _writing = Task.CompletedTask;
    private long _lastTick;
    private readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
    private CancellationTokenSource? _scanCancel;
    private Task _scan = Task.CompletedTask;

    /// <summary>Every song, in library order.</summary>
    public ObservableCollection<TrackViewModel> Tracks => _tracks;
    /// <summary>The song list as shown: <see cref="TrackViewModel"/>s, and <see cref="SongGroup"/> headings between them.</summary>
    public ObservableCollection<object> Rows => _rows;
    /// <summary>Equalizer and loudness levelling.</summary>
    public SoundViewModel Sound { get; }
    public PlaylistsViewModel Playlists { get; }
    /// <summary>The up next queue, front first: plays before the list carries on.</summary>
    public ObservableCollection<TrackViewModel> UpNext => _order.UpNext;

    [ObservableProperty] private TrackViewModel? _currentTrack;
    [ObservableProperty] private bool _isPlaying;
    [ObservableProperty] private double _duration;
    [ObservableProperty] private bool _isUserSeeking;
    [ObservableProperty] private ImageSource? _albumArt;
    [ObservableProperty] private string _filter = "";
    [ObservableProperty] private bool _isMuted;
    /// <summary>What the library scan is doing ("" when there is nothing to say).</summary>
    [ObservableProperty] private string _scanText = "";
    /// <summary>0 to 1 while songs are being read.</summary>
    [ObservableProperty] private double _scanFraction;
    [ObservableProperty] private MusicPage _page;
    /// <summary>The playlist or smart collection that is open on the Playlists page (null: the list of them).</summary>
    [ObservableProperty] private SongListItem? _openList;

    private double _position;
    /// <summary>Playback position in seconds. Setting it from the UI seeks.</summary>
    public double Position
    {
        get => _position;
        set
        {
            if (SetProperty(ref _position, value) && !_updatingFromTimer)
                _engine.PositionSeconds = value;
        }
    }
    private bool _updatingFromTimer;

    public double Volume
    {
        get => _settings.Volume;
        set
        {
            _settings.Volume = Math.Clamp(value, 0, 1);
            _engine.Volume = _settings.Volume;
            OnPropertyChanged();
            OnPropertyChanged(nameof(VolumeGlyph));
        }
    }

    public bool Shuffle
    {
        get => _settings.Shuffle;
        set { _settings.Shuffle = value; OnPropertyChanged(); RequeueSoon(); }
    }

    public RepeatMode Repeat
    {
        get => Enum.TryParse<RepeatMode>(_settings.RepeatMode, out var r) ? r : RepeatMode.All;
        set
        {
            _settings.RepeatMode = value.ToString();
            OnPropertyChanged();
            OnPropertyChanged(nameof(RepeatGlyph));
            OnPropertyChanged(nameof(IsRepeatOn));
            RequeueSoon();
        }
    }

    public bool IsRepeatOn => Repeat != RepeatMode.Off;
    public string RepeatGlyph => Repeat == RepeatMode.One ? Icons.RepeatOne : Icons.Repeat;
    public string PlayGlyph => IsPlaying ? Icons.Pause : Icons.Play;
    public string VolumeGlyph => IsMuted || Volume == 0 ? Icons.VolumeOff : Volume < 0.33 ? Icons.VolumeLow : Volume < 0.66 ? Icons.VolumeMedium : Icons.VolumeHigh;
    public bool HasTracks => Tracks.Count > 0;
    /// <summary>The "add a folder" invitation; not while the first scan is still looking.</summary>
    public bool IsEmptyShown => !HasTracks && ScanText.Length == 0;
    public bool HasQueue => UpNext.Count > 0;
    // The Songs | Playlists | Up next switch.
    public bool ShowSongs { get => Page == MusicPage.Songs; set { if (value) Page = MusicPage.Songs; } }
    public bool ShowPlaylists { get => Page == MusicPage.Playlists; set { if (value) Page = MusicPage.Playlists; } }
    public bool ShowQueue { get => Page == MusicPage.UpNext; set { if (value) Page = MusicPage.UpNext; else if (ShowQueue) Page = MusicPage.Songs; } }
    public bool IsListOfListsShown => ShowPlaylists && OpenList is null;
    public bool IsOpenListShown => ShowPlaylists && OpenList is not null;
    /// <summary>The song list is on screen: the library, or an open playlist.</summary>
    public bool IsSongListShown => ShowSongs || IsOpenListShown;
    public bool IsOpenListEmpty => IsOpenListShown && Rows.Count == 0;
    public string OpenListHint => Filter.Length > 0 ? "No song in here matches the filter."
        : OpenList is { IsSmart: true } ? "No songs match its rules right now."
        : "Nothing in here yet. Right-click songs and choose Add to playlist.";
    /// <summary>Songs can be dragged around: a playlist in its own order, all of it showing.</summary>
    public bool CanReorder => IsOpenListShown && OpenList!.IsPlaylist && !IsArranged && Filter.Length == 0;
    public bool CanClearQueue => ShowQueue && HasQueue;
    public bool IsQueueEmptyShown => ShowQueue && !HasQueue && HasTracks;
    public string UpNextLabel => UpNext.Count == 0 ? "Up next" : $"Up next · {UpNext.Count}";
    public bool HasCurrentTrack => CurrentTrack is not null;
    public string NowPlayingText => CurrentTrack is null ? "Nothing playing" : CurrentTrack.Title;

    /// <summary>Raised when something worth a status-bar toast happens.</summary>
    public event Action<string>? Notify;
    /// <summary>The current track's embedded artwork as encoded bytes (for the system media overlay).</summary>
    public byte[]? AlbumArtData { get; private set; }

    public MusicViewModel(AppSettings settings)
    {
        _settings = settings;
        _engine.Volume = settings.Volume;
        Sound = new SoundViewModel(settings, _engine, Tracks);
        Sound.Notify += msg => Notify?.Invoke(msg);
        Playlists = new PlaylistsViewModel(this);
        Playlists.Notify += msg => Notify?.Invoke(msg);
        Playlists.Changed += item => { if (item == _source) { Arrange(); OnPropertyChanged(nameof(OpenList)); RequeueSoon(); } };
        Playlists.Deleted += item => { if (item == OpenList) OpenList = null; };
        _engine.Ended += OnTrackEnded;
        _engine.Advanced += OnAdvanced;
        _engine.Opened += () => Duration = _engine.DurationSeconds;
        _engine.Failed += msg => { Notify?.Invoke($"Can't play {CurrentTrack?.Title}: {msg}"); IsPlaying = false; }; // and see PlayOrSkip

        Tracks.CollectionChanged += (_, e) =>
        {
            OnPropertyChanged(nameof(HasTracks));
            OnPropertyChanged(nameof(IsEmptyShown));
            OnPropertyChanged(nameof(IsQueueEmptyShown));
            if (e.Action is NotifyCollectionChangedAction.Remove or NotifyCollectionChangedAction.Reset)
            {
                var still = Tracks.ToHashSet();
                _order.RemoveWhere(t => t.IsInLibrary && !still.Contains(t));
                _playing.RemoveAll(t => t.IsInLibrary && !still.Contains(t));
            }
            ArrangeSoon();
            if (_queued.Track is null || (e.Action != NotifyCollectionChangedAction.Add && !Tracks.Contains(_queued.Track))) RequeueSoon();
        };
        UpNext.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasQueue));
            OnPropertyChanged(nameof(CanClearQueue));
            OnPropertyChanged(nameof(IsQueueEmptyShown));
            OnPropertyChanged(nameof(UpNextLabel));
            _settings.UpNext = UpNext.Select(t => t.Path).ToList();
            RequeueSoon();
        };

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _timer.Tick += (_, _) =>
        {
            CountListening();
            if (IsUserSeeking) return;
            _updatingFromTimer = true;
            Position = _engine.PositionSeconds;
            _updatingFromTimer = false;
            if (Duration <= 0) Duration = _engine.DurationSeconds;
        };

        // What we knew last time, right away; then see what changed once the window is up.
        _library = new MusicLibrary(Path.Combine(AppSettings.AppDataDir, "music.json"), AudioExtensions, ReadTags);
        _library.LeaveAlone(settings.MusicLeftAlone);
        CatchUpWithMoves();
        _tracks.ReplaceAll(_library.In(settings.MusicFolders).Select(ToTrack));
        RestoreSession();
        if ((_stats.Problem ?? Playlists.Problem) is { } problem) _ui.BeginInvoke(() => Notify?.Invoke(problem), DispatcherPriority.ApplicationIdle);
        _ui.BeginInvoke(() => _ = ScanAsync(ScanReason.Start), DispatcherPriority.ApplicationIdle);
    }

    /// <summary>The song and the up next queue from last time, once their tracks are there.</summary>
    private void RestoreSession()
    {
        if (CurrentTrack is not null || Tracks.Count == 0) return;
        var byPath = Tracks.ToDictionary(t => t.Path, StringComparer.OrdinalIgnoreCase);
        var queue = _settings.UpNext.Select(p => byPath.GetValueOrDefault(p)).OfType<TrackViewModel>().ToList();
        if (_settings.LastTrack is { } last) CurrentTrack = byPath.GetValueOrDefault(last);
        if (CurrentTrack is not null) Duration = CurrentTrack.DurationSeconds;
        _order.Context = CurrentTrack;
        if (UpNext.Count == 0) _order.Add(queue);
    }

    partial void OnPageChanged(MusicPage value) => ShowSource();
    partial void OnOpenListChanged(SongListItem? value) => ShowSource();

    /// <summary>Show the list that belongs to the page. Whatever is playing carries on in its own list.</summary>
    private void ShowSource()
    {
        var source = ShowSongs ? null : IsOpenListShown ? OpenList : _source; // other pages don't show songs: leave it
        if (source != _source)
        {
            Filter = "";
            if (_arrangePending) Arrange();
            if (_playingSource == _source) _playing = _shown;
            _source = source;
            _collapsed.Clear();
            Arrange();
        }
        if (IsListOfListsShown) Playlists.RefreshCounts();
        foreach (var p in new[] { nameof(ShowSongs), nameof(ShowPlaylists), nameof(ShowQueue), nameof(IsListOfListsShown), nameof(IsOpenListShown),
                     nameof(IsSongListShown), nameof(CanClearQueue), nameof(IsQueueEmptyShown) }) OnPropertyChanged(p);
        ArrangementChanged();
        OnPropertyChanged(nameof(IsOpenListEmpty));
    }

    private void ArrangementChanged()
    {
        foreach (var p in new[] { nameof(Sort), nameof(SortReversed), nameof(Grouping), nameof(IsGrouped), nameof(IsArranged), nameof(OwnOrderLabel), nameof(CanReorder) })
            OnPropertyChanged(p);
    }

    /// <summary>Open a playlist or smart collection.</summary>
    [RelayCommand]
    public void Open(SongListItem? item)
    {
        if (item is null) return;
        OpenList = item;
        Page = MusicPage.Playlists;
    }

    [RelayCommand]
    private void CloseList() => OpenList = null;

    /// <summary>Open a list and play it: from the top, or anywhere with shuffle on.</summary>
    [RelayCommand]
    public void PlayList(SongListItem? item)
    {
        if (item is null) return;
        Open(item);
        if (_shown.Count == 0) { Notify?.Invoke($"“{item.Name}” has no songs to play"); return; }
        PlayTrack(Shuffle ? _order.Random(_shown, CurrentTrack) : _shown[0]);
    }

    /// <summary>Delete key and menu in an open playlist.</summary>
    public void RemoveFromOpenList(IReadOnlyList<TrackViewModel> tracks)
    {
        if (OpenList is { IsPlaylist: true } list) Playlists.Remove(list, tracks);
    }

    /// <summary>Drag and drop, Alt+↑/↓ in an open playlist.</summary>
    public void MoveInOpenList(int from, int to)
    {
        if (!CanReorder || from < 0 || from >= _shown.Count) return;
        to = Math.Clamp(to, 0, _shown.Count - 1);
        if (to == from) return;
        int before = to > from ? to + 1 : to;
        Playlists.Move(OpenList!, _shown[from], before < _shown.Count ? _shown[before] : null);
    }

    partial void OnFilterChanged(string value)
    {
        Arrange();
        RequeueSoon();
        OnPropertyChanged(nameof(CanReorder));
        OnPropertyChanged(nameof(OpenListHint));
    }
    partial void OnScanTextChanged(string value) => OnPropertyChanged(nameof(IsEmptyShown));
    partial void OnIsPlayingChanged(bool value) => OnPropertyChanged(nameof(PlayGlyph));
    partial void OnIsMutedChanged(bool value) { _engine.IsMuted = value; OnPropertyChanged(nameof(VolumeGlyph)); }

    partial void OnCurrentTrackChanged(TrackViewModel? oldValue, TrackViewModel? newValue)
    {
        if (oldValue is not null) oldValue.IsCurrent = false;
        if (newValue is not null) newValue.IsCurrent = true;
        _settings.LastTrack = newValue?.Path;
        OnPropertyChanged(nameof(NowPlayingText));
        OnPropertyChanged(nameof(HasCurrentTrack));
        OnPropertyChanged(nameof(CurrentRating));
        AlbumArtData = null;
        if (newValue is null) AlbumArt = null;
        else _ = LoadAlbumArtAsync(newValue);
    }

    /// <summary>In the background: the drive may have to wake up first. The old picture stays until then.</summary>
    private async Task LoadAlbumArtAsync(TrackViewModel track)
    {
        var (data, image) = await Task.Run(() =>
        {
            var d = ReadAlbumArt(track.Path);
            return (d, d is null ? null : DecodeAlbumArt(d));
        });
        if (CurrentTrack != track) return;
        AlbumArtData = data;
        AlbumArt = image;
    }

    // ------------------------------------------------------------------ the song list: filter, order, headings

    public SongSort Sort
    {
        get => _source?.Sort ?? (Enum.TryParse<SongSort>(_settings.MusicSort, out var s) ? s : SongSort.File);
        set { if (_source is { } list) list.Sort = value; else _settings.MusicSort = value.ToString(); ArrangementChanged(); Arrange(); RequeueSoon(); }
    }

    public bool SortReversed
    {
        get => _source?.SortReversed ?? _settings.MusicSortReversed;
        set { if (_source is { } list) list.SortReversed = value; else _settings.MusicSortReversed = value; ArrangementChanged(); Arrange(); RequeueSoon(); }
    }

    public SongGrouping Grouping
    {
        get => _source?.Grouping ?? (Enum.TryParse<SongGrouping>(_settings.MusicGrouping, out var g) ? g : SongGrouping.None);
        set
        {
            if (_source is { } list) list.Grouping = value; else _settings.MusicGrouping = value.ToString();
            _collapsed.Clear();
            ArrangementChanged();
            Arrange();
            RequeueSoon();
        }
    }

    public string OwnOrderLabel => _source is null ? "File order" : _source.IsSmart ? "The collection's order" : "The playlist's order";
    public bool IsGrouped => Grouping != SongGrouping.None;
    /// <summary>Anything but the plain library order (the sort button lights up).</summary>
    public bool IsArranged => Sort != SongSort.File || SortReversed || IsGrouped;

    [RelayCommand] private void SortBy(SongSort sort) { SortReversed = false; Sort = sort; }
    [RelayCommand] private void GroupBy(SongGrouping grouping) => Grouping = grouping;
    [RelayCommand] private void ReverseSort() => SortReversed = !SortReversed;

    /// <summary>Fold or unfold one heading.</summary>
    [RelayCommand]
    public void ToggleGroup(SongGroup? group)
    {
        if (group is null) return;
        if (!_collapsed.Remove(group.Key)) _collapsed.Add(group.Key);
        ShowRows();
    }

    [RelayCommand]
    private void CollapseGroups()
    {
        _collapsed.UnionWith(SongArranger.Keys(_shown, Grouping));
        ShowRows();
    }

    [RelayCommand]
    private void ExpandGroups()
    {
        _collapsed.Clear();
        ShowRows();
    }

    private bool Matches(TrackViewModel t) => Filter.Length == 0
        || t.Title.Contains(Filter, StringComparison.OrdinalIgnoreCase)
        || t.Artist.Contains(Filter, StringComparison.OrdinalIgnoreCase)
        || t.Album.Contains(Filter, StringComparison.OrdinalIgnoreCase);

    private void ArrangeSoon()
    {
        if (_arrangePending) return;
        _arrangePending = true;
        _ui.BeginInvoke(() => { if (_arrangePending) Arrange(); }, DispatcherPriority.DataBind);
    }

    private void Arrange()
    {
        _arrangePending = false;
        _shown = SongArranger.Sort((_source is null ? Tracks : Playlists.SongsOf(_source).AsEnumerable()).Where(Matches), Sort, SortReversed, Grouping);
        ShowRows();
    }

    private static readonly HashSet<string> NothingCollapsed = new();

    private void ShowRows()
    {
        // While filtering, matches in folded groups should be seen.
        var rows = SongArranger.Rows(_shown, Grouping, Filter.Length > 0 ? NothingCollapsed : _collapsed, _settings.MusicFolders);
        if (!rows.SequenceEqual(_rows)) _rows.ReplaceAll(rows);
        OnPropertyChanged(nameof(IsOpenListEmpty));
    }

    // ------------------------------------------------------------------ the library

    private enum ScanReason { Start, AddedFolder, Asked }

    [RelayCommand]
    private void OpenFolder()
    {
        var dlg = new OpenFolderDialog { Title = "Choose a music folder" };
        if (dlg.ShowDialog() == true) _ = AddFolderAsync(dlg.FolderName);
    }

    [RelayCommand]
    private void AddFiles()
    {
        var dlg = new OpenFileDialog
        {
            Title = "Add music",
            Multiselect = true,
            Filter = "Audio|" + string.Join(';', AudioExtensions.Select(e => "*" + e)) + "|All files|*.*",
        };
        if (dlg.ShowDialog() == true) AddTracks(dlg.FileNames);
    }

    [RelayCommand]
    private void ClearPlaylist()
    {
        StopPlayback();
        Tracks.Clear();
        CurrentTrack = null;
        _settings.MusicFolders.Clear();
        _ = ScanAsync(ScanReason.Start); // forgets the remembered songs too
    }

    /// <summary>Look for new, changed and deleted files in the music folders.</summary>
    [RelayCommand]
    public Task Rescan() => ScanAsync(ScanReason.Asked);

    public Task AddFolderAsync(string folder)
    {
        if (!_settings.MusicFolders.Contains(folder, StringComparer.OrdinalIgnoreCase)) _settings.MusicFolders.Add(folder);
        // Adding it says clearly that it is music after all.
        _settings.MusicLeftAlone = _settings.MusicLeftAlone.Where(f => !LeftAlone.Covers([f], folder)).ToList();
        _library.LeaveAlone(_settings.MusicLeftAlone);
        return ScanAsync(ScanReason.AddedFolder);
    }

    /// <summary>The folders this song is in, and how many songs each has: the menu offers to leave one alone.</summary>
    public IReadOnlyList<(string Folder, string Name, int Songs)> FoldersOf(TrackViewModel track)
    {
        var above = LeftAlone.Above(track.Path, _settings.MusicFolders);
        if (above.Count == 0) return [];
        string top = LeftAlone.Root(Path.GetDirectoryName(above[0])!);
        return above.Select(f => (f, f[top.Length..], Tracks.Count(t => LeftAlone.Covers([f], t.Path)))).ToList();
    }

    /// <summary>This folder isn't music (a game, a project): its songs leave the list, and the organizer won't touch them.</summary>
    public void LeaveAlone(string folder)
    {
        if (IsWriting) { Notify?.Invoke(StillBusy); return; }
        int before = Tracks.Count;
        _settings.MusicLeftAlone = LeftAlone.With(_settings.MusicLeftAlone, folder);
        _settings.Save();
        LeftAloneChanged();
        Notify?.Invoke($"“{Path.GetFileName(folder)}” is left alone: {Songs(before - Tracks.Count)} fewer in the list. Settings → Music undoes that");
    }

    /// <summary>The list of folders to leave alone was changed.</summary>
    public void LeftAloneChanged()
    {
        _library.LeaveAlone(_settings.MusicLeftAlone);
        if (!IsWriting) ShowLibrary(_library.In(_settings.MusicFolders)); // right away; a scan finds what wasn't known before
        _ = ScanAsync(ScanReason.Start);
    }

    /// <summary>Scan in the background and show what changed. A new scan replaces one that is still running.</summary>
    private async Task ScanAsync(ScanReason reason)
    {
        _scanCancel?.Cancel();
        var cancel = _scanCancel = new CancellationTokenSource();
        var before = _scan;
        var done = new TaskCompletionSource();
        _scan = done.Task;
        try
        {
            await before;
            if (cancel.IsCancellationRequested) return;
            var folders = _settings.MusicFolders.ToList();
            if (folders.Count == 0)
            {
                if (_library.Count > 0) await Task.Run(() => _library.KeepOnly([]));
                return;
            }

            bool quiet = reason == ScanReason.Start && HasTracks; // a routine check: speak up only if there's work
            var result = await Task.Run(() => _library.Scan(folders,
                p => _ui.BeginInvoke(() => { if (!cancel.IsCancellationRequested && _scanCancel == cancel) ShowProgress(p, quiet); }),
                songs => _ui.BeginInvoke(() => { if (!cancel.IsCancellationRequested) ShowNew(songs); }),
                cancel.Token));
            if (cancel.IsCancellationRequested) return;
            _stats.Adopt(result.Songs.Select(s => (s.Path, s.Size))); // songs that moved keep their stars
            ShowLibrary(result.Songs);
            Playlists.Follow(result.Songs);
            RestoreSession();
            Report(result, reason);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Log("Music scan", ex);
            Notify?.Invoke("Couldn't scan your music: " + ex.Message);
        }
        finally
        {
            if (_scanCancel == cancel)
            {
                _scanCancel = null; // progress still on its way is now stale
                ScanText = "";
                ScanFraction = 0;
            }
            done.SetResult();
        }
    }

    private void ShowProgress(ScanProgress p, bool quiet)
    {
        if (p.Total == 0 && quiet) return;
        ScanText = p.Total == 0 ? "Looking for music…" : $"Reading songs: {p.Done:N0} of {p.Total:N0}";
        ScanFraction = p.Total == 0 ? 0 : (double)p.Done / p.Total;
    }

    private void Report(ScanResult r, ScanReason reason)
    {
        if (r.Unreachable.Count > 0)
            Notify?.Invoke($"Can't reach {string.Join(", ", r.Unreachable)}. Its songs stay in the list for when it's back");
        else if (reason == ScanReason.AddedFolder)
            Notify?.Invoke(r.Added == 0 ? "No new songs in that folder" : $"🎵 Added {r.Added:N0} songs");
        else if (r.AnyChange)
        {
            var parts = new List<string>();
            if (r.Added > 0) parts.Add($"{r.Added:N0} new");
            if (r.Changed > 0) parts.Add($"{r.Changed:N0} changed");
            if (r.Removed > 0) parts.Add($"{r.Removed:N0} gone");
            Notify?.Invoke("🎵 Music library: " + string.Join(", ", parts));
        }
        else if (reason == ScanReason.Asked) Notify?.Invoke("🎵 Your music library is up to date");
    }

    private TrackViewModel ToTrack(Song song)
    {
        var t = new TrackViewModel { Path = song.Path };
        t.Show(song);
        t.Show(_stats.Of(song.Path));
        return t;
    }

    /// <summary>Songs found so far in a running scan: at the end for now, <see cref="ShowLibrary"/> sorts them in.</summary>
    private void ShowNew(IReadOnlyList<Song> songs)
    {
        var known = Tracks.Select(t => t.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var s in songs)
            if (known.Add(s.Path)) Tracks.Add(ToTrack(s));
    }

    /// <summary>
    /// Make the list match the library: existing tracks keep their objects (they may be playing or queued), loose files
    /// stay at the end. Small changes are made in place so the list doesn't jump; big ones swap it in one go.
    /// </summary>
    private void ShowLibrary(IReadOnlyList<Song> songs)
    {
        var existing = Tracks.ToDictionary(t => t.Path, StringComparer.OrdinalIgnoreCase);
        var target = new List<TrackViewModel>(songs.Count);
        foreach (var s in songs)
        {
            if (existing.TryGetValue(s.Path, out var t)) { t.Show(s); t.Show(_stats.Of(s.Path)); }
            else t = ToTrack(s);
            target.Add(t);
        }
        var inTarget = target.ToHashSet();
        target.AddRange(Tracks.Where(t => !t.IsInLibrary && !inTarget.Contains(t)));
        inTarget.UnionWith(target);

        var kept = Tracks.Where(inTarget.Contains).ToList();
        var before = Tracks.ToHashSet();
        int changes = target.Count + Tracks.Count - 2 * kept.Count;
        ArrangeSoon(); // even without new songs, titles and dates may have changed
        if (changes > 100 || !kept.SequenceEqual(target.Where(before.Contains))) { _tracks.ReplaceAll(target); return; }
        if (changes == 0) return;
        for (int i = Tracks.Count - 1; i >= 0; i--)
            if (!inTarget.Contains(Tracks[i])) Tracks.RemoveAt(i);
        for (int i = 0; i < target.Count; i++)
            if (i >= Tracks.Count || Tracks[i] != target[i]) Tracks.Insert(i, target[i]);
    }

    /// <summary>Loose files (dropped on the window, opened from the explorer): in the list until the app closes.</summary>
    public int AddTracks(IEnumerable<string> files)
    {
        var existing = new HashSet<string>(Tracks.Select(t => t.Path), StringComparer.OrdinalIgnoreCase);
        var newTracks = new List<TrackViewModel>();
        foreach (var f in files)
        {
            if (!existing.Add(f)) continue;
            var t = NewLoose(f, "");
            Tracks.Add(t);
            newTracks.Add(t);
        }
        ReadLooseTags(newTracks);
        return newTracks.Count;
    }

    /// <summary>A song that is only in a playlist, not in the library.</summary>
    public TrackViewModel LooseTrack(string path, string title)
    {
        var t = NewLoose(path, title);
        ReadLooseTags([t]);
        return t;
    }

    private TrackViewModel NewLoose(string path, string title)
    {
        var t = new TrackViewModel { Path = path, Title = title.Length > 0 ? title : Path.GetFileNameWithoutExtension(path) };
        t.Show(_stats.Of(path));
        return t;
    }

    /// <summary>In the background; the list shows file names until then.</summary>
    private static void ReadLooseTags(IReadOnlyList<TrackViewModel> tracks) => Task.Run(() =>
    {
        foreach (var t in tracks)
            try { if (ReadTags(t.Path) is { } tags) t.Show(tags); } catch { /* broken tags: keep the file name */ }
    });

    private static SongTags? ReadTags(string path)
    {
        using var file = Patient.Open(() => TagLib.File.Create(path));
        var tag = file.Tag;
        return new SongTags
        {
            Title = tag.Title?.Trim() ?? "",
            Artist = tag.FirstPerformer ?? tag.FirstAlbumArtist ?? "",
            Album = tag.Album ?? "",
            AlbumArtist = tag.FirstAlbumArtist ?? "",
            Genre = tag.FirstGenre ?? "",
            Track = tag.Track,
            Disc = tag.Disc,
            Year = tag.Year,
            Seconds = file.Properties?.Duration.TotalSeconds ?? 0,
            Created = SongTags.CreatedIn(tag.Comment),
        };
    }

    // ------------------------------------------------------------------ editing tags

    private const string StillBusy = "Still busy with your music files";
    /// <summary>Files are being changed or moved (the progress line has a stop button then).</summary>
    public bool IsWriting => _writeCancel is not null;
    public bool CanUndoTags => !IsWriting && _tagWriter.Last() is not null;

    /// <summary>Open the tag editor for these songs, in list order.</summary>
    public async Task EditTags(IReadOnlyList<TrackViewModel> tracks)
    {
        if (tracks.Count == 0) return;
        if (IsWriting) { Notify?.Invoke(StillBusy); return; }
        // For a handful, straight from the files; the library only keeps the first artist and may be a scan behind.
        var (tags, art) = await Task.Run(() => (
            tracks.Count > 100 ? tracks.Select(t => t.Tags).ToList() : tracks.Select(t => ReadAllTags(t.Path) ?? t.Tags).ToList(),
            tracks.Count == 1 && ReadAlbumArt(tracks[0].Path) is { } bytes ? DecodeAlbumArt(bytes) : null));
        var editor = new TagEditorViewModel(tags, art, Path.GetDirectoryName(tracks[0].Path));
        if (!BadVault.Views.TagEditorWindow.Edit(editor)) return;
        await EditTagsAsync(tracks.Select((t, i) => (t.Path, editor.EditFor(i))).ToList());
    }

    private static SongTags? ReadAllTags(string path)
    {
        try
        {
            using var file = Patient.Open(() => TagLib.File.Create(path));
            var tag = file.Tag;
            return new SongTags
            {
                Title = tag.Title ?? "", Artist = string.Join("; ", tag.Performers ?? []), Album = tag.Album ?? "", AlbumArtist = string.Join("; ", tag.AlbumArtists ?? []),
                Genre = string.Join("; ", tag.Genres ?? []), Track = tag.Track, Disc = tag.Disc, Year = tag.Year,
            };
        }
        catch { return null; }
    }

    /// <summary>Write tags in the background. Songs stay playable; the one that plays pauses for a moment when it's its turn.</summary>
    public Task EditTagsAsync(IReadOnlyList<(string Path, TagEdit Edit)> edits) => WriteFilesAsync("Writing tags", cancel =>
    {
        var batch = _tagWriter.Begin();
        var changed = new List<string>();
        var failed = new List<(string Path, string Why)>();
        for (int i = 0; i < edits.Count && !cancel.IsCancellationRequested; i++)
        {
            var (path, edit) = edits[i];
            try
            {
                BeforeWriting(path, i, edits.Count, "Writing tags", cancel);
                var sound = Sound.BeforeTagging(path);
                if (!batch.Write(path, edit)) continue;
                changed.Add(path);
                Sound.AfterTagging(path, sound);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) { failed.Add((path, ex.Message)); }
            finally { AfterWriting(path); }
        }
        string stopped = cancel.IsCancellationRequested ? "Stopped. " : "";
        return (changed, failed, stopped + (changed.Count == 0 ? "No tags needed changing" : $"🏷 Changed the tags of {Songs(changed.Count)}"));
    });

    [RelayCommand]
    private void UndoTags()
    {
        if (IsWriting || _tagWriter.Last() is not { } last) { Notify?.Invoke("There are no tag changes to undo"); return; }
        string what = last.Paths.Count == 1 ? $"“{Path.GetFileName(last.Paths[0])}” goes" : $"{last.Paths.Count:N0} songs go";
        if (BadVault.Views.Dialogs.Confirm("Undo tag changes?", $"{what} back to exactly how they were before the change of {last.When.ToString("d MMMM, H:mm", System.Globalization.CultureInfo.InvariantCulture)}.", "Undo")) _ = UndoTagsAsync();
    }

    public Task UndoTagsAsync() => WriteFilesAsync("Undoing", cancel =>
    {
        var sounds = new Dictionary<string, LoudnessInfo?>();
        var (restored, failed) = _tagWriter.UndoLast((path, done, total) =>
        {
            BeforeWriting(path, done, total, "Undoing", cancel);
            sounds[path] = Sound.BeforeTagging(path);
        }, AfterWriting, cancel);
        foreach (var p in restored) Sound.AfterTagging(p, sounds.GetValueOrDefault(p));
        return (restored.Distinct().ToList(), failed, $"🏷 Put back the tags of {Songs(restored.Distinct().Count())}");
    });

    // ------------------------------------------------------------------ organizing: moving and renaming files

    public bool CanUndoMoves => !IsWriting && _mover.Last() is not null;

    /// <summary>The Music menu: every song that is listed now (all of them, or the filtered ones, or an open playlist).</summary>
    [RelayCommand]
    private void OrganizeShown()
    {
        if (_arrangePending) Arrange();
        _ = Organize(_shown);
    }

    /// <summary>Show the organizer for these songs, and move them if the user says so.</summary>
    public async Task Organize(IReadOnlyList<TrackViewModel> tracks)
    {
        if (IsWriting) { Notify?.Invoke(StillBusy); return; }
        if (tracks.Count == 0) { Notify?.Invoke("There are no songs to organize"); return; }
        var organizer = new OrganizeViewModel(tracks.Select(t => new SongToMove(t.Path, t.Tags, t.Date)).ToList(), _settings.MusicFolders, _settings.OrganizePattern, _settings.OrganizeNumber, _settings.MusicLeftAlone);
        if (!BadVault.Views.OrganizeWindow.Ask(organizer) || organizer.Plan is not { } plan) return;
        _settings.OrganizePattern = organizer.Pattern;
        _settings.OrganizeNumber = organizer.Number;
        await OrganizeAsync(plan);
    }

    /// <summary>Move songs in the background. They stay playable; the one that plays pauses for a moment when it's its turn.</summary>
    public Task OrganizeAsync(IReadOnlyList<PlannedMove> plan) => MoveFilesAsync("Moving songs", "Moved",
        (before, moved, cancel) => _mover.Move(plan, before, moved, cancel));

    [RelayCommand]
    private void UndoMoves()
    {
        if (IsWriting || _mover.Last() is not { } last) { Notify?.Invoke("There is nothing to undo"); return; }
        string what = last.Songs == 1 ? "1 song goes" : $"{last.Songs:N0} songs go";
        if (BadVault.Views.Dialogs.Confirm("Undo organizing?", $"{what} back to the folders and names from before {last.When.ToString("d MMMM, H:mm", System.Globalization.CultureInfo.InvariantCulture)}.", "Undo")) _ = UndoMovesAsync();
    }

    public Task UndoMovesAsync() => MoveFilesAsync("Moving songs back", "Put back", _mover.UndoLast);

    private Dictionary<string, List<TrackViewModel>> _tracksByPath = new();

    private Task MoveFilesAsync(string what, string did, Func<Action<string, int, int>, Action<string, string>, CancellationToken, SongMover.Result?> move)
    {
        // Every track object there is, so whatever the user plays meanwhile is looked for in the right place.
        _tracksByPath = Tracks.Concat(_shown).Concat(_playing).Concat(UpNext).Concat(_history).Append(CurrentTrack).OfType<TrackViewModel>().Distinct()
            .GroupBy(t => t.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        SongMover.Result? result = null;
        return WriteFilesAsync(what, cancel =>
        {
            result = move((path, done, total) => BeforeWriting(path, done, total, what, cancel), (from, to) => _ui.BeginInvoke(() => Moved(from, to)), cancel);
            int count = result?.Moved.Count ?? 0;
            return ([], result?.Failed ?? [], (cancel.IsCancellationRequested ? "Stopped. " : "") + (count == 0 ? "No songs were moved" : $"📁 {did} {Songs(count)}"));
        }, async _ =>
        {
            if (result is null) return;
            await Task.Run(() =>
            {
                _library.Move(result.Moved);
                Sound.Moved(result.Moved);
                _tagWriter.Moved(result.Moved);
            });
            _stats.Move(result.Moved);
            _settings.LastTrack = CurrentTrack?.Path;
            _settings.UpNext = UpNext.Select(t => t.Path).ToList();
            ShowLibrary(_library.In(_settings.MusicFolders));
            Playlists.Moved(result.Moved);
            _mover.Settle(result);
        });
    }

    /// <summary>A file was moved (or not: then both are the same). The player carries on with it.</summary>
    private void Moved(string from, string to)
    {
        if (from != to && _tracksByPath.Remove(from, out var tracks))
        {
            if (_tracksByPath.Remove(to, out var ghosts)) foreach (var g in ghosts) Tracks.Remove(g); // its file was gone already
            foreach (var t in tracks) t.Path = to;
            _tracksByPath[to] = tracks;
        }
        if (_released is { } r && r.Path == from) _released = (to, r.At, r.Playing);
        Reopen(to);
    }

    /// <summary>BadVault closed or crashed after moving songs, before everything knew where they are: that happens now.</summary>
    private void CatchUpWithMoves()
    {
        try
        {
            foreach (var r in _mover.Unsettled())
            {
                _library.Move(r.Moved);
                Sound.Moved(r.Moved);
                _tagWriter.Moved(r.Moved);
                _stats.Move(r.Moved, catchingUp: true);
                Playlists.Moved(r.Moved);
                if (_settings.LastTrack is { } last) _settings.LastTrack = r.Moved.GetValueOrDefault(last) ?? last;
                _settings.UpNext = _settings.UpNext.Select(p => r.Moved.GetValueOrDefault(p) ?? p).ToList();
                _mover.Settle(r);
            }
        }
        catch (Exception ex) { App.Log("Catching up with moved songs", ex); } // it stays unsettled: the next start tries again
    }

    [RelayCommand]
    private void StopWriting() => _writeCancel?.Cancel();

    /// <summary>The app is closing: finish the file that is being written, and no more.</summary>
    public void FinishWriting()
    {
        _writeCancel?.Cancel();
        try { _writing.Wait(TimeSpan.FromSeconds(15)); } catch { /* reported already */ }
    }

    /// <summary>Change files in the background, one thing at a time (scans wait), then show the songs as they are now.</summary>
    private async Task WriteFilesAsync(string what, Func<CancellationToken, (List<string> Changed, List<(string Path, string Why)> Failed, string Message)> work, Func<List<string>, Task>? show = null)
    {
        if (IsWriting) return;
        var cancel = _writeCancel = new CancellationTokenSource();
        WritingChanged();
        var before = _scan;
        var done = new TaskCompletionSource();
        _scan = done.Task;
        try
        {
            await before;
            ScanText = what + "…";
            var run = Task.Run(() => work(cancel.Token));
            _writing = run;
            var (changed, failed, message) = await run;
            await (show ?? ShowNewTags)(changed);
            Notify?.Invoke(failed.Count == 0 ? message : $"{message}. {Songs(failed.Count)} couldn't be changed: {Path.GetFileName(failed[0].Path)}: {failed[0].Why}");
            foreach (var (path, why) in failed) App.Log($"{what}: {path}", new IOException(why));
        }
        catch (Exception ex)
        {
            App.Log(what, ex);
            Notify?.Invoke($"{what} stopped: {ex.Message}");
        }
        finally
        {
            _writeCancel = null;
            ScanText = "";
            ScanFraction = 0;
            WritingChanged();
            done.SetResult();
        }
    }

    private async Task ShowNewTags(List<string> changed)
    {
        var songs = await Task.Run(() => _library.Refresh(changed));
        _stats.RefreshSizes(changed);
        var byPath = songs.ToDictionary(s => s.Path, StringComparer.OrdinalIgnoreCase);
        var set = changed.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var t in Tracks.Concat(_shown).Distinct().Where(t => set.Contains(t.Path)).ToList())
            if (byPath.TryGetValue(t.Path, out var song)) t.Show(song);
            else ReadLooseTags([t]);
        if (changed.Count > 0) ArrangeSoon();
        if (CurrentTrack is { } now && set.Contains(now.Path)) { OnPropertyChanged(nameof(NowPlayingText)); await LoadAlbumArtAsync(now); }
    }

    private void WritingChanged() { foreach (var p in new[] { nameof(IsWriting), nameof(CanUndoTags), nameof(CanUndoMoves) }) OnPropertyChanged(p); }

    private static string Songs(int n) => n == 1 ? "1 song" : $"{n:N0} songs";

    private long _lastWriteReport;
    private (string Path, double At, bool Playing)? _released; // the song we closed to write to it

    /// <summary>On the writing thread: show progress, and let go of the file if the player has it open.</summary>
    private void BeforeWriting(string path, int done, int total, string what, CancellationToken cancel)
    {
        if (total > 1 && Environment.TickCount64 - _lastWriteReport > 200)
        {
            _lastWriteReport = Environment.TickCount64;
            _ui.BeginInvoke(() => { if (IsWriting) { ScanText = $"{what}: {done:N0} of {total:N0}"; ScanFraction = (double)done / total; } });
        }
        _ui.InvokeAsync(() => Release(path)).Task.Wait(cancel); // cancelled when the app closes, or we'd wait for each other
    }

    private void AfterWriting(string path) => _ui.BeginInvoke(() => Reopen(path));

    private void Release(string path)
    {
        if (_engine.DurationSeconds <= 0) return;
        if (CurrentTrack is { } now && now.Path.Equals(path, StringComparison.OrdinalIgnoreCase))
        {
            _released = (path, _engine.PositionSeconds, IsPlaying);
            _queued = Pick<TrackViewModel>.None;
            _engine.Stop();
        }
        else if (_queued.Track is { } next && next.Path.Equals(path, StringComparison.OrdinalIgnoreCase))
        {
            _queued = Pick<TrackViewModel>.None;
            _engine.QueueNext(null);
            _released = (path, -1, false);
        }
    }

    private void Reopen(string path)
    {
        if (_released is not { } r || r.Path != path) return;
        _released = null;
        if (r.At < 0) { QueueNext(); return; }
        if (CurrentTrack?.Path != path || _engine.DurationSeconds > 0) return; // the user started something else meanwhile
        if (!_engine.Open(path, Sound.LevelFor(CurrentTrack))) return;
        _engine.PositionSeconds = r.At;
        if (r.Playing && IsPlaying) _engine.Play();
        QueueNext();
    }

    private static byte[]? ReadAlbumArt(string path)
    {
        try
        {
            using var file = Patient.Open(() => TagLib.File.Create(path));
            var data = file.Tag.Pictures?.FirstOrDefault()?.Data?.Data;
            return data is { Length: > 0 } ? data : null;
        }
        catch
        {
            return null;
        }
    }

    private static ImageSource? DecodeAlbumArt(byte[] data)
    {
        try
        {
            var bmp = new BitmapImage();
            using var ms = new MemoryStream(data);
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 400;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    // ------------------------------------------------------------------ transport

    /// <summary>Play a track from the list on screen (double-click, Enter): that list carries on after it.</summary>
    [RelayCommand]
    public void PlayTrack(TrackViewModel? track)
    {
        if (track is null) return;
        if (_arrangePending) Arrange();
        if (_shown.Contains(track)) _playingSource = _source;
        else
        {
            // From the command palette or the explorer, while another list is open: the library carries on.
            _playingSource = null;
            _playing = Tracks.ToList();
        }
        Play(new(track, false));
    }

    /// <summary>Play an item of the up next queue (it leaves the queue).</summary>
    [RelayCommand]
    public void PlayFromQueue(TrackViewModel? track) => Play(new(track, true));

    /// <summary>False if it can't be played; the user has been told then.</summary>
    private bool Play(Pick<TrackViewModel> pick)
    {
        if (pick.Track is not { } track) return false;
        if (CurrentTrack is not null && CurrentTrack != track) _history.Add(CurrentTrack);
        CurrentTrack = track;
        _counter.Start();
        _order.Started(track, pick.FromQueue);
        Duration = track.DurationSeconds;
        _updatingFromTimer = true;
        Position = 0;
        _updatingFromTimer = false;
        _queued = Pick<TrackViewModel>.None;
        if (!_engine.Open(track.Path, Sound.LevelFor(track))) return false;
        _engine.Play();
        IsPlaying = true;
        _timer.Start();
        QueueNext();
        return true;
    }

    private const int MostSkips = 10;

    /// <summary>
    /// Carry on with the next song, passing over ones that can't be played (damaged, gone, an unknown format): one bad file
    /// shouldn't end the music. After ten in a row something else is wrong, like an unplugged drive.
    /// </summary>
    private void PlayOrSkip(Pick<TrackViewModel> pick)
    {
        for (int tries = 1; pick.Track is { } track; tries++)
        {
            if (Play(pick)) return;
            if (tries == MostSkips) { Notify?.Invoke($"Stopped: {MostSkips} songs in a row couldn't be played"); break; }
            pick = PickNext(userRequested: false);
            if (pick.Track == track) pick = PickNext(userRequested: true); // repeat one: not this one again
            if (pick.Track == track) break; // it's the only one
        }
        StopPlayback();
        Position = 0;
    }

    // ------------------------------------------------------------------ ratings and play counts

    /// <summary>The playing song's stars.</summary>
    public int CurrentRating
    {
        get => CurrentTrack?.Rating ?? 0;
        set { if (CurrentTrack is { } t && t.Rating != value) Rate([t], value); }
    }

    /// <summary>
    /// Give songs 1 to 5 stars (0: none). A list sorted by rating isn't reshuffled right away: rows jumping out from
    /// under the mouse, or a changed play order in the middle of a song, would be worse than a stale order.
    /// </summary>
    public void Rate(IReadOnlyList<TrackViewModel> tracks, int stars)
    {
        if (tracks.Count == 0) return;
        _stats.Rate(tracks.Select(t => t.Path), stars);
        foreach (var t in tracks) t.Show(_stats.Of(t.Path));
        OnPropertyChanged(nameof(CurrentRating));
        if (tracks.Count > 1) Notify?.Invoke(stars == 0 ? $"Cleared the rating of {tracks.Count:N0} songs" : $"{new string('★', stars)} for {tracks.Count:N0} songs");
    }

    /// <summary>Called by the timer: adds up what was really heard, and counts the play once it is enough.</summary>
    private void CountListening()
    {
        long now = Environment.TickCount64, since = now - _lastTick;
        _lastTick = now;
        // Longer gaps are a pause or the PC sleeping, not listening.
        if (!IsPlaying || since > 2000 || CurrentTrack is not { } t || !_counter.Heard(since / 1000.0, Duration)) return;
        _stats.CountPlay(t.Path, DateTime.UtcNow);
        t.Show(_stats.Of(t.Path));
    }

    // ------------------------------------------------------------------ up next

    /// <summary>"Play next": after the current song, before everything else queued.</summary>
    [RelayCommand]
    public void PlayNext(object? tracks) => EditQueue(tracks, front: true);

    /// <summary>"Add to queue": at the end of up next.</summary>
    [RelayCommand]
    public void AddToQueue(object? tracks) => EditQueue(tracks, front: false);

    private void EditQueue(object? tracks, bool front)
    {
        var list = AsTracks(tracks);
        if (list.Count == 0) return;
        if (front) _order.PlayNext(list); else _order.Add(list);
        string what = list.Count == 1 ? $"“{list[0].Title}”" : $"{list.Count} songs";
        Notify?.Invoke(front ? $"🎵 {what} will play next" : $"🎵 Added {what} to up next");
    }

    [RelayCommand]
    public void RemoveFromQueue(object? tracks)
    {
        foreach (var t in AsTracks(tracks)) UpNext.Remove(t);
    }

    [RelayCommand]
    public void ClearQueue() => UpNext.Clear();

    /// <summary>Move a queued item (drag and drop, Alt+↑/↓ in the queue view).</summary>
    public void MoveInQueue(int from, int to) => _order.Move(from, to);

    /// <summary>One track, or a ListBox's SelectedItems.</summary>
    private static List<TrackViewModel> AsTracks(object? tracks) => tracks switch
    {
        TrackViewModel t => new() { t },
        System.Collections.IEnumerable items => items.OfType<TrackViewModel>().ToList(),
        _ => new(),
    };

    // ------------------------------------------------------------------ gapless: the next track, ready in advance

    /// <summary>Tell the engine what follows the current track, so it starts without a gap.</summary>
    private void QueueNext()
    {
        _requeuePending = false;
        var next = CurrentTrack is null ? Pick<TrackViewModel>.None : PickNext(userRequested: false);
        Sound.SetPlaying(CurrentTrack, next.Track);
        if (next == _queued && !(Shuffle && !next.FromQueue)) return; // already queued (shuffle re-rolls on purpose)
        _queued = next;
        _engine.QueueNext(next.Track?.Path, next.Track is null ? 0 : Sound.LevelFor(next.Track));
    }

    /// <summary>Shuffle, repeat, the filter, the list or up next changed: re-pick the next track once things settle.</summary>
    private void RequeueSoon()
    {
        if (_requeuePending || CurrentTrack is null || _engine.DurationSeconds <= 0) return;
        _requeuePending = true;
        Dispatcher.CurrentDispatcher.BeginInvoke(QueueNext, DispatcherPriority.Background);
    }

    /// <summary>The engine moved on to the queued track by itself.</summary>
    private void OnAdvanced(string path)
    {
        var pick = _queued.Track is not null && _queued.Track.Path == path ? _queued
                 : new(Tracks.FirstOrDefault(t => t.Path.Equals(path, StringComparison.OrdinalIgnoreCase)), false);
        _queued = Pick<TrackViewModel>.None;
        if (pick.Track is not { } next) return;
        if (CurrentTrack is not null && CurrentTrack != next) _history.Add(CurrentTrack);
        CurrentTrack = next;
        _counter.Start();
        _order.Started(next, pick.FromQueue);
        Duration = _engine.DurationSeconds > 0 ? _engine.DurationSeconds : next.DurationSeconds;
        _updatingFromTimer = true;
        Position = 0;
        _updatingFromTimer = false;
        QueueNext();
    }

    // ------------------------------------------------------------------ transport

    [RelayCommand]
    public void TogglePlay()
    {
        if (CurrentTrack is null)
        {
            if (UpNext.Count > 0) { Play(new(UpNext[0], true)); return; }
            if (_arrangePending) Arrange();
            PlayTrack(Shuffle ? _order.Random(_shown, null) : _shown.FirstOrDefault());
            return;
        }
        if (IsPlaying) Pause();
        else Resume();
    }

    /// <summary>Pause (no-op when paused). The system media controls send play and pause separately.</summary>
    public void Pause()
    {
        if (!IsPlaying) return;
        _engine.Pause();
        IsPlaying = false;
    }

    /// <summary>Play (no-op when playing).</summary>
    public void Resume()
    {
        if (IsPlaying) return;
        if (CurrentTrack is null) { TogglePlay(); return; }
        // After a restart the track is selected but not opened yet.
        if (_engine.DurationSeconds <= 0)
        {
            double at = Position; // where the seek bar was dragged to meanwhile
            Play(new(CurrentTrack, false));
            if (at > 0 && IsPlaying) Position = at;
            return;
        }
        _engine.Play();
        IsPlaying = true;
        _timer.Start();
    }

    /// <summary>Jump within the song (the system media overlay's seek bar).</summary>
    public void SeekTo(double seconds)
    {
        Position = Math.Clamp(seconds, 0, Math.Max(0, Duration));
    }

    [RelayCommand]
    public void Next()
    {
        if (PickNext(userRequested: true) is { Track: not null } next) PlayOrSkip(next);
    }

    [RelayCommand]
    public void Previous()
    {
        // Like every music app ever: "previous" restarts the song unless you're near the start.
        if (Position > 3) { SeekTo(0); return; }
        if (Shuffle && _history.Count > 0)
        {
            var prev = _history[^1];
            _history.RemoveAt(_history.Count - 1);
            CurrentTrack = null; // don't push the current one onto history
            Play(new(prev, false));
            return;
        }
        // A queued song is a detour: "previous" goes back to the list song it interrupted.
        if (_order.Context is { } from && CurrentTrack is not null && CurrentTrack != from) { Play(new(from, false)); return; }
        var list = PlayingList();
        if (list.Count == 0) return;
        int i = CurrentTrack is null ? 0 : list.IndexOf(CurrentTrack);
        Play(new(list[(i - 1 + list.Count) % list.Count], false));
    }

    /// <summary>A random track from the list that plays, shuffle or not.</summary>
    [RelayCommand]
    public void PlayRandom() => Play(new(_order.Random(PlayingList(), CurrentTrack), false));

    [RelayCommand]
    private void CycleRepeat() => Repeat = Repeat switch
    {
        RepeatMode.Off => RepeatMode.All,
        RepeatMode.All => RepeatMode.One,
        _ => RepeatMode.Off,
    };

    [RelayCommand]
    private void ToggleShuffle() => Shuffle = !Shuffle;

    [RelayCommand]
    private void ToggleMute() => IsMuted = !IsMuted;

    public void StopPlayback()
    {
        _engine.Stop();
        IsPlaying = false;
        _timer.Stop();
    }

    private void OnTrackEnded()
    {
        PlayOrSkip(PickNext(userRequested: false));
    }

    /// <summary>
    /// What plays, in order: the list on screen (filtered and sorted, songs in folded groups included), or the one the
    /// music was started in if the user is looking at another one now.
    /// </summary>
    private List<TrackViewModel> PlayingList()
    {
        if (_arrangePending) Arrange();
        return _playingSource == _source ? _shown : _playing;
    }

    private Pick<TrackViewModel> PickNext(bool userRequested) =>
        _order.Next(PlayingList(), CurrentTrack, Shuffle, Repeat, userRequested);
}
