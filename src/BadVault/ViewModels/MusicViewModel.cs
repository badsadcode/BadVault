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

public sealed partial class TrackViewModel : ObservableObject
{
    public required string Path { get; init; }
    [ObservableProperty] private string _title = "";
    [ObservableProperty] private string _artist = "";
    [ObservableProperty] private string _album = "";
    [ObservableProperty] private double _durationSeconds;
    [ObservableProperty] private bool _isCurrent;

    public string Subtitle => string.IsNullOrEmpty(Artist) ? Album : string.IsNullOrEmpty(Album) ? Artist : $"{Artist} · {Album}";
    partial void OnArtistChanged(string value) => OnPropertyChanged(nameof(Subtitle));
    partial void OnAlbumChanged(string value) => OnPropertyChanged(nameof(Subtitle));
}

/// <summary>
/// The built-in music player: a playlist built from folders, an up next queue, shuffle/repeat, seek and volume.
/// Because every serious note-taking session needs a soundtrack.
/// </summary>
public sealed partial class MusicViewModel : ObservableObject
{
    public static readonly string[] AudioExtensions = { ".mp3", ".wav", ".wma", ".m4a", ".aac", ".flac", ".ogg", ".opus" };

    private readonly AudioEngine _engine = new();
    private readonly AppSettings _settings;
    private readonly DispatcherTimer _timer;
    private readonly PlayOrder<TrackViewModel> _order = new();
    private readonly List<TrackViewModel> _history = new();
    private Pick<TrackViewModel> _queued; // what the engine will play next, gaplessly
    private bool _requeuePending;

    public ObservableCollection<TrackViewModel> Tracks { get; } = new();
    public ICollectionView TracksView { get; }
    /// <summary>Equalizer and loudness levelling.</summary>
    public SoundViewModel Sound { get; }
    /// <summary>The up next queue, front first: plays before the list carries on.</summary>
    public ObservableCollection<TrackViewModel> UpNext => _order.UpNext;

    [ObservableProperty] private TrackViewModel? _currentTrack;
    [ObservableProperty] private bool _isPlaying;
    [ObservableProperty] private double _duration;
    [ObservableProperty] private bool _isUserSeeking;
    [ObservableProperty] private ImageSource? _albumArt;
    [ObservableProperty] private string _filter = "";
    [ObservableProperty] private bool _isMuted;
    /// <summary>The panel shows the up next queue instead of the song list.</summary>
    [ObservableProperty] private bool _showQueue;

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
    public string RepeatGlyph => Repeat == RepeatMode.One ? "\uE8ED" : "\uE8EE";
    public string PlayGlyph => IsPlaying ? "\uE769" : "\uE768";
    public string VolumeGlyph => IsMuted || Volume == 0 ? "\uE74F" : Volume < 0.33 ? "\uE993" : Volume < 0.66 ? "\uE994" : "\uE995";
    public bool HasTracks => Tracks.Count > 0;
    public bool HasQueue => UpNext.Count > 0;
    /// <summary>The Songs half of the Songs | Up next switch.</summary>
    public bool ShowSongs { get => !ShowQueue; set => ShowQueue = !value; }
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
        _engine.Ended += OnTrackEnded;
        _engine.Advanced += OnAdvanced;
        _engine.Opened += () => Duration = _engine.DurationSeconds;
        _engine.Failed += msg => { Notify?.Invoke($"Can't play {CurrentTrack?.Title}: {msg}"); IsPlaying = false; };

        TracksView = CollectionViewSource.GetDefaultView(Tracks);
        TracksView.Filter = o => o is TrackViewModel t && (Filter.Length == 0
            || t.Title.Contains(Filter, StringComparison.OrdinalIgnoreCase)
            || t.Artist.Contains(Filter, StringComparison.OrdinalIgnoreCase)
            || t.Album.Contains(Filter, StringComparison.OrdinalIgnoreCase));

        Tracks.CollectionChanged += (_, e) =>
        {
            OnPropertyChanged(nameof(HasTracks));
            OnPropertyChanged(nameof(IsQueueEmptyShown));
            if (e.Action is NotifyCollectionChangedAction.Remove or NotifyCollectionChangedAction.Reset)
            {
                var still = Tracks.ToHashSet();
                _order.RemoveWhere(t => !still.Contains(t));
            }
            if (_queued.Track is null || !Tracks.Contains(_queued.Track)) RequeueSoon();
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
            if (IsUserSeeking) return;
            _updatingFromTimer = true;
            Position = _engine.PositionSeconds;
            _updatingFromTimer = false;
            if (Duration <= 0) Duration = _engine.DurationSeconds;
        };

        foreach (var folder in settings.MusicFolders.Where(Directory.Exists))
            AddFolder(folder, remember: false);

        if (settings.LastTrack is not null)
            CurrentTrack = Tracks.FirstOrDefault(t => t.Path.Equals(settings.LastTrack, StringComparison.OrdinalIgnoreCase));
        _order.Context = CurrentTrack;

        var byPath = Tracks.GroupBy(t => t.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        _order.Add(settings.UpNext.Select(p => byPath.GetValueOrDefault(p)).OfType<TrackViewModel>().ToList());
    }

    partial void OnShowQueueChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowSongs));
        OnPropertyChanged(nameof(CanClearQueue));
        OnPropertyChanged(nameof(IsQueueEmptyShown));
    }

    partial void OnFilterChanged(string value) { TracksView.Refresh(); RequeueSoon(); }
    partial void OnIsPlayingChanged(bool value) => OnPropertyChanged(nameof(PlayGlyph));
    partial void OnIsMutedChanged(bool value) { _engine.IsMuted = value; OnPropertyChanged(nameof(VolumeGlyph)); }

    partial void OnCurrentTrackChanged(TrackViewModel? oldValue, TrackViewModel? newValue)
    {
        if (oldValue is not null) oldValue.IsCurrent = false;
        if (newValue is not null) newValue.IsCurrent = true;
        _settings.LastTrack = newValue?.Path;
        OnPropertyChanged(nameof(NowPlayingText));
        OnPropertyChanged(nameof(HasCurrentTrack));
        AlbumArtData = newValue is null ? null : ReadAlbumArt(newValue.Path);
        AlbumArt = AlbumArtData is null ? null : DecodeAlbumArt(AlbumArtData);
    }

    // ------------------------------------------------------------------ playlist building

    [RelayCommand]
    private void OpenFolder()
    {
        var dlg = new OpenFolderDialog { Title = "Choose a music folder" };
        if (dlg.ShowDialog() == true) AddFolder(dlg.FolderName, remember: true);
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
    }

    public void AddFolder(string folder, bool remember)
    {
        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(folder, "*.*", SearchOption.AllDirectories)
                .Where(f => AudioExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex)
        {
            Notify?.Invoke($"Couldn't read {folder}: {ex.Message}");
            return;
        }

        int added = AddTracks(files);
        if (remember)
        {
            if (!_settings.MusicFolders.Contains(folder, StringComparer.OrdinalIgnoreCase)) _settings.MusicFolders.Add(folder);
            Notify?.Invoke($"🎵 Added {added} tracks from {Path.GetFileName(folder)}");
        }
    }

    public int AddTracks(IEnumerable<string> files)
    {
        var existing = new HashSet<string>(Tracks.Select(t => t.Path), StringComparer.OrdinalIgnoreCase);
        var newTracks = new List<TrackViewModel>();
        foreach (var f in files)
        {
            if (!existing.Add(f)) continue;
            var t = new TrackViewModel { Path = f, Title = Path.GetFileNameWithoutExtension(f) };
            Tracks.Add(t);
            newTracks.Add(t);
        }
        // Read tags in the background; the list shows file names until then.
        _ = Task.Run(() => { foreach (var t in newTracks) ReadTags(t); });
        return newTracks.Count;
    }

    private static void ReadTags(TrackViewModel t)
    {
        try
        {
            using var file = TagLib.File.Create(t.Path);
            if (!string.IsNullOrWhiteSpace(file.Tag.Title)) t.Title = file.Tag.Title;
            t.Artist = file.Tag.FirstPerformer ?? file.Tag.FirstAlbumArtist ?? "";
            t.Album = file.Tag.Album ?? "";
            t.DurationSeconds = file.Properties?.Duration.TotalSeconds ?? 0;
        }
        catch
        {
            // Unsupported or broken tags: keep the file name.
        }
    }

    private static byte[]? ReadAlbumArt(string path)
    {
        try
        {
            using var file = TagLib.File.Create(path);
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

    /// <summary>Play a track from the list (double-click, Enter): the list carries on after it.</summary>
    [RelayCommand]
    public void PlayTrack(TrackViewModel? track) => Play(new(track, false));

    /// <summary>Play an item of the up next queue (it leaves the queue).</summary>
    [RelayCommand]
    public void PlayFromQueue(TrackViewModel? track) => Play(new(track, true));

    private void Play(Pick<TrackViewModel> pick)
    {
        if (pick.Track is not { } track) return;
        if (CurrentTrack is not null && CurrentTrack != track) _history.Add(CurrentTrack);
        CurrentTrack = track;
        _order.Started(track, pick.FromQueue);
        Duration = track.DurationSeconds;
        _updatingFromTimer = true;
        Position = 0;
        _updatingFromTimer = false;
        _queued = Pick<TrackViewModel>.None;
        if (!_engine.Open(track.Path, Sound.LevelFor(track))) return; // couldn't open it: Failed has told the user
        _engine.Play();
        IsPlaying = true;
        _timer.Start();
        QueueNext();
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
            Play(UpNext.Count > 0 ? new(UpNext[0], true) : new(Shuffle ? _order.Random(VisibleTracks(), null) : VisibleTracks().FirstOrDefault(), false));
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
        if (_engine.DurationSeconds <= 0 && Position <= 0) { Play(new(CurrentTrack, false)); return; }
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
    public void Next() => Play(PickNext(userRequested: true));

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
            PlayTrack(prev);
            return;
        }
        // A queued song is a detour: "previous" goes back to the list song it interrupted.
        if (_order.Context is { } from && CurrentTrack is not null && CurrentTrack != from) { PlayTrack(from); return; }
        var list = VisibleTracks();
        if (list.Count == 0) return;
        int i = CurrentTrack is null ? 0 : list.IndexOf(CurrentTrack);
        PlayTrack(list[(i - 1 + list.Count) % list.Count]);
    }

    /// <summary>A random track from the (filtered) list, shuffle or not.</summary>
    [RelayCommand]
    public void PlayRandom() => PlayTrack(_order.Random(VisibleTracks(), CurrentTrack));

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
        var next = PickNext(userRequested: false);
        if (next.Track is null) { StopPlayback(); Position = 0; return; }
        Play(next);
    }

    private List<TrackViewModel> VisibleTracks() => TracksView.Cast<TrackViewModel>().ToList();

    private Pick<TrackViewModel> PickNext(bool userRequested) =>
        _order.Next(VisibleTracks(), CurrentTrack, Shuffle, Repeat, userRequested);
}
