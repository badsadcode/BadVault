using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using BadVault.Services;
using Microsoft.Win32;

namespace BadVault.ViewModels;

public enum RepeatMode { Off, All, One }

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
/// The built-in music player: a playlist built from folders, shuffle/repeat, seek and volume.
/// Because every serious note-taking session needs a soundtrack.
/// </summary>
public sealed partial class MusicViewModel : ObservableObject
{
    public static readonly string[] AudioExtensions = { ".mp3", ".wav", ".wma", ".m4a", ".aac", ".flac", ".ogg", ".opus" };

    private readonly AudioEngine _engine = new();
    private readonly AppSettings _settings;
    private readonly DispatcherTimer _timer;
    private readonly Random _random = new();
    private readonly List<TrackViewModel> _history = new();
    private TrackViewModel? _queued;      // what the engine will play next, gaplessly
    private bool _requeuePending;

    public ObservableCollection<TrackViewModel> Tracks { get; } = new();
    public ICollectionView TracksView { get; }

    [ObservableProperty] private TrackViewModel? _currentTrack;
    [ObservableProperty] private bool _isPlaying;
    [ObservableProperty] private double _duration;
    [ObservableProperty] private bool _isUserSeeking;
    [ObservableProperty] private ImageSource? _albumArt;
    [ObservableProperty] private string _filter = "";
    [ObservableProperty] private bool _isMuted;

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
    public bool HasCurrentTrack => CurrentTrack is not null;
    public string NowPlayingText => CurrentTrack is null ? "Nothing playing" : CurrentTrack.Title;

    /// <summary>Raised when something worth a status-bar toast happens.</summary>
    public event Action<string>? Notify;

    public MusicViewModel(AppSettings settings)
    {
        _settings = settings;
        _engine.Volume = settings.Volume;
        _engine.Ended += OnTrackEnded;
        _engine.Advanced += OnAdvanced;
        _engine.Opened += () => Duration = _engine.DurationSeconds;
        _engine.Failed += msg => { Notify?.Invoke($"Can't play {CurrentTrack?.Title}: {msg}"); IsPlaying = false; };

        TracksView = CollectionViewSource.GetDefaultView(Tracks);
        TracksView.Filter = o => o is TrackViewModel t && (Filter.Length == 0
            || t.Title.Contains(Filter, StringComparison.OrdinalIgnoreCase)
            || t.Artist.Contains(Filter, StringComparison.OrdinalIgnoreCase)
            || t.Album.Contains(Filter, StringComparison.OrdinalIgnoreCase));

        Tracks.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasTracks));
            if (_queued is null || !Tracks.Contains(_queued)) RequeueSoon();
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
        AlbumArt = newValue is null ? null : LoadAlbumArt(newValue.Path);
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

    private static ImageSource? LoadAlbumArt(string path)
    {
        try
        {
            using var file = TagLib.File.Create(path);
            var pic = file.Tag.Pictures?.FirstOrDefault();
            if (pic is null) return null;
            var bmp = new BitmapImage();
            using var ms = new MemoryStream(pic.Data.Data);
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

    [RelayCommand]
    public void PlayTrack(TrackViewModel? track)
    {
        if (track is null) return;
        if (CurrentTrack is not null && CurrentTrack != track) _history.Add(CurrentTrack);
        CurrentTrack = track;
        Duration = track.DurationSeconds;
        _updatingFromTimer = true;
        Position = 0;
        _updatingFromTimer = false;
        _queued = null;
        if (!_engine.Open(track.Path)) return; // couldn't open it: Failed has told the user
        _engine.Play();
        IsPlaying = true;
        _timer.Start();
        QueueNext();
    }

    // ------------------------------------------------------------------ gapless: the next track, ready in advance

    /// <summary>Tell the engine what follows the current track, so it starts without a gap.</summary>
    private void QueueNext()
    {
        _requeuePending = false;
        var next = CurrentTrack is null ? null
                 : Repeat == RepeatMode.One ? CurrentTrack
                 : PickNext(userRequested: false);
        if (next == _queued && !Shuffle) return; // already queued (shuffle re-rolls on purpose)
        _queued = next;
        _engine.QueueNext(next?.Path);
    }

    /// <summary>Shuffle, repeat, the filter or the list changed: re-pick the next track once things settle.</summary>
    private void RequeueSoon()
    {
        if (_requeuePending || CurrentTrack is null || _engine.DurationSeconds <= 0) return;
        _requeuePending = true;
        Dispatcher.CurrentDispatcher.BeginInvoke(QueueNext, DispatcherPriority.Background);
    }

    /// <summary>The engine moved on to the queued track by itself.</summary>
    private void OnAdvanced(string path)
    {
        var next = _queued is not null && _queued.Path == path ? _queued
                 : Tracks.FirstOrDefault(t => t.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
        _queued = null;
        if (next is null) return;
        if (CurrentTrack is not null && CurrentTrack != next) _history.Add(CurrentTrack);
        CurrentTrack = next;
        Duration = _engine.DurationSeconds > 0 ? _engine.DurationSeconds : next.DurationSeconds;
        _updatingFromTimer = true;
        Position = 0;
        _updatingFromTimer = false;
        QueueNext();
    }

    [RelayCommand]
    public void TogglePlay()
    {
        if (CurrentTrack is null)
        {
            PlayTrack(Shuffle ? RandomTrack() : VisibleTracks().FirstOrDefault());
            return;
        }
        if (IsPlaying)
        {
            _engine.Pause();
            IsPlaying = false;
        }
        else
        {
            // After a restart the track is selected but not opened yet.
            if (_engine.DurationSeconds <= 0 && Position <= 0) { PlayTrack(CurrentTrack); return; }
            _engine.Play();
            IsPlaying = true;
            _timer.Start();
        }
    }

    [RelayCommand]
    public void Next() => PlayTrack(PickNext(userRequested: true));

    [RelayCommand]
    public void Previous()
    {
        // Like every music app ever: "previous" restarts the song unless you're near the start.
        if (Position > 3) { Position = 0; return; }
        if (Shuffle && _history.Count > 0)
        {
            var prev = _history[^1];
            _history.RemoveAt(_history.Count - 1);
            CurrentTrack = null; // don't push the current one onto history
            PlayTrack(prev);
            return;
        }
        var list = VisibleTracks();
        if (list.Count == 0) return;
        int i = CurrentTrack is null ? 0 : list.IndexOf(CurrentTrack);
        PlayTrack(list[(i - 1 + list.Count) % list.Count]);
    }

    /// <summary>A random track from the (filtered) list, shuffle or not.</summary>
    [RelayCommand]
    public void PlayRandom() => PlayTrack(RandomTrack());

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
        if (Repeat == RepeatMode.One && CurrentTrack is not null) { PlayTrack(CurrentTrack); return; }
        var next = PickNext(userRequested: false);
        if (next is null) { StopPlayback(); Position = 0; return; }
        PlayTrack(next);
    }

    private List<TrackViewModel> VisibleTracks() => TracksView.Cast<TrackViewModel>().ToList();

    private TrackViewModel? RandomTrack()
    {
        var list = VisibleTracks();
        if (list.Count == 0) return null;
        if (list.Count == 1) return list[0];
        TrackViewModel pick;
        do pick = list[_random.Next(list.Count)]; while (pick == CurrentTrack);
        return pick;
    }

    private TrackViewModel? PickNext(bool userRequested)
    {
        var list = VisibleTracks();
        if (list.Count == 0) return null;
        if (Shuffle) return RandomTrack();
        int i = CurrentTrack is null ? -1 : list.IndexOf(CurrentTrack);
        if (i + 1 < list.Count) return list[i + 1];
        return Repeat == RepeatMode.All || userRequested ? list[0] : null;
    }
}
