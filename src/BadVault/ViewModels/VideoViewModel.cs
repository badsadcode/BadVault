using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using BadVault.Services;
using BadVault.Services.Video;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;

namespace BadVault.ViewModels;

/// <summary>The Video panel: one video at a time, with its controls. The playing itself is in <see cref="VideoEngine"/>.</summary>
public sealed partial class VideoViewModel : ObservableObject
{
    private readonly AppSettings _settings;
    private readonly DispatcherTimer _timer;
    private bool _updatingFromTimer;
    private int _stoppedTicks;
    private int _ticksSinceNote;
    private readonly VideoMemory _memory = new(Path.Combine(AppSettings.AppDataDir, "video.json"));
    private readonly DispatcherTimer _saveTimer;
    private string? _next, _previous;

    internal VideoEngine Engine { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(HasVideo), nameof(IsEmpty), nameof(AreControlsShown), nameof(IsEndShown))]
    private string? _filePath;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlayGlyph), nameof(IsPausedShown))]
    private bool _isPlaying;

    /// <summary>It played to the end: the picture offers the next video in the folder, or watching it again.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEndShown), nameof(IsPausedShown))]
    private bool _hasEnded;

    /// <summary>The next video in this folder, by name; null at the end of the folder.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNext))]
    private string? _nextTitle;

    /// <summary>Why this video doesn't play; null when it does.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem), nameof(AreControlsShown), nameof(IsPausedShown), nameof(IsEndShown))]
    private string? _problem;

    /// <summary>A full-screen window shows it.</summary>
    [ObservableProperty] private bool _isFullScreen;

    /// <summary>A word on the picture after a key ("Volume 60%"); null when gone.</summary>
    [ObservableProperty] private string? _hint;

    /// <summary>The subtitles shown now; null is off.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSubtitles))]
    private SubtitleChoice? _subtitle;

    /// <summary>The line to show this very moment, or null.</summary>
    [ObservableProperty] private string? _subtitleText;
    [ObservableProperty] private bool _subtitleItalic;

    [ObservableProperty] private double _duration;
    [ObservableProperty] private bool _isUserSeeking;
    private double _position;

    public string Title => FilePath is null ? "" : Path.GetFileNameWithoutExtension(FilePath);
    public bool HasVideo => FilePath is not null;
    public bool IsEmpty => !HasVideo;
    public bool HasProblem => Problem is not null;
    public bool AreControlsShown => HasVideo && !HasProblem;
    public string PlayGlyph => IsPlaying ? Icons.Pause : Icons.Play;
    public string VolumeGlyph => IsMuted || Volume == 0 ? Icons.VolumeOff : Volume < 0.33 ? Icons.VolumeLow : Volume < 0.66 ? Icons.VolumeMedium : Icons.VolumeHigh;

    public ImageSource? Picture => Engine.Picture;
    public double PictureWidth => Engine.VideoWidth;
    public double PictureHeight => Engine.VideoHeight;
    /// <summary>The big ▶ on the picture.</summary>
    public bool IsPausedShown => !IsPlaying && !HasProblem && !HasEnded && Engine.HasPicture;
    public bool IsEndShown => HasEnded && AreControlsShown;
    public bool HasNext => NextTitle is not null;
    public bool HasPrevious => _previous is not null;

    /// <summary>Recently watched, last first; not the one that's open.</summary>
    public ObservableCollection<RecentVideo> Recent { get; } = new();
    public bool HasRecent => Recent.Count > 0;
    /// <summary>There is nothing to see: a file with only sound.</summary>
    public bool IsSoundOnly { get; private set; }

    public bool HasSubtitles => Subtitle is not null;
    /// <summary>What can be shown for this video: tracks inside it, files next to it, one chosen by hand.</summary>
    public IReadOnlyList<SubtitleChoice> SubtitleChoices { get; private set; } = [];
    public IReadOnlyList<VideoEngine.Track> SoundTracks => Engine.SoundTracks;

    /// <summary>Seconds the subtitles come later (or earlier, when negative). Back to 0 with every video.</summary>
    public double SubtitleDelay { get; private set; }

    public double SubtitleSize
    {
        get => _settings.SubtitleSize;
        set { _settings.SubtitleSize = Math.Clamp(value, 0.5, 3); OnPropertyChanged(); }
    }

    private List<SubtitleCue> _cues = new();
    private string? _chosenFile; // picked by hand for this video
    private readonly DispatcherTimer _subtitleClock;

    public event Action<string>? Notify;
    /// <summary>The panel should be on screen now.</summary>
    public event Action? ShowRequested;
    /// <summary>Into full screen or out of it (the panel does the window).</summary>
    public event Action? FullScreenToggleRequested;

    private readonly DispatcherTimer _hintTimer;
    private readonly Dictionary<object, (double Width, double Height)> _screens = new();

    public VideoViewModel(AppSettings settings)
    {
        _settings = settings;
        Engine.Volume = settings.VideoVolume;
        Engine.Opened += OnOpened;
        Engine.Ended += () => { IsPlaying = false; Tick(); HasEnded = true; Remember(); };
        Engine.Failed += why => { IsPlaying = false; Problem = why; NotifyPicture(); };
        Engine.Warned += why => Notify?.Invoke(why);
        Engine.PictureChanged += NotifyPicture;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _timer.Tick += (_, _) => Tick();
        _hintTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
        _hintTimer.Tick += (_, _) => { _hintTimer.Stop(); Hint = null; };
        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); _memory.Save(); };
        Recent.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasRecent));
        _subtitleClock = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(50) };
        _subtitleClock.Tick += (_, _) => ShowSubtitleLine();
        Engine.CueArrived += OnCueArrived;
        RefreshRecent();
    }

    // ------------------------------------------------------------------ opening and closing

    /// <summary>Show a video in the panel and play it, from where it was stopped last time.</summary>
    public void Open(string path)
    {
        path = Path.GetFullPath(path); // one way of writing it, so the places it remembers are found again
        ShowRequested?.Invoke();
        if (AreControlsShown && path.Equals(FilePath, StringComparison.OrdinalIgnoreCase)) { Play(); return; }
        double at = _memory.ResumeAt(path);
        Load(path, play: true, at);
        if (at > 0 && !HasProblem) Flash($"Carrying on from {Time(at)}. Home starts over", 3.5);
    }

    /// <summary>Show a video at this moment (a time link in a note) and play.</summary>
    public void OpenAt(string path, double seconds)
    {
        path = Path.GetFullPath(path);
        ShowRequested?.Invoke();
        if (AreControlsShown && Duration > 0 && path.Equals(FilePath, StringComparison.OrdinalIgnoreCase))
        {
            Position = Math.Min(seconds, Duration);
            Play();
        }
        else Load(path, play: true, seconds);
        if (!HasProblem) Flash(Time(seconds));
    }

    /// <summary>Where it is right now, to the frame (<see cref="Position"/> follows a fifth of a second behind).</summary>
    public double CurrentSeconds => HasEnded ? Duration : Engine.PositionSeconds;

    /// <summary>The picture right now, in the video's full size.</summary>
    public System.Windows.Media.Imaging.BitmapSource? Grab() => Engine.Grab();

    /// <summary>T: a link to this moment into the note.</summary>
    public event Action? LinkRequested;
    /// <summary>S: a picture of this moment into the note.</summary>
    public event Action? PictureRequested;

    [RelayCommand]
    private void LinkMoment() => LinkRequested?.Invoke();

    [RelayCommand]
    private void PictureMoment() => PictureRequested?.Invoke();

    /// <summary>At the start: the video that was open last time, paused where it was.</summary>
    public void RestoreLast()
    {
        if (_settings.LastVideo is { } last && File.Exists(last)) Load(last, play: false, _memory.ResumeAt(last));
        else _settings.LastVideo = null;
    }

    private void Load(string path, bool play, double at)
    {
        path = Path.GetFullPath(path);
        Remember();
        if (!path.Equals(FilePath, StringComparison.OrdinalIgnoreCase)) _chosenFile = null;
        _settings.LastVideo = path;
        HasEnded = false;
        ChooseSubtitle(null, quietly: true);
        SubtitleChoices = [];
        SubtitleDelay = 0;
        FindNeighbours(path);
        Problem = null;
        IsPlaying = false;
        FilePath = path;
        IsSoundOnly = false;
        Duration = 0;
        SetPosition(at);
        Engine.Open(path, play, at);
        OnPropertyChanged(nameof(IsOlderPlayer));
        if (!HasProblem) IsPlaying = play;
        NotifyPicture();
    }

    /// <summary>Windows' older player plays this one (see <see cref="VideoEngine.IsOlderPlayer"/>).</summary>
    public bool IsOlderPlayer => Engine.IsOlderPlayer;
    public string OlderPlayerTip => (Engine.WhyOlderPlayer is { } why ? why + "\n\n" : "")
        + "So Windows' older player plays it. It can't show the subtitles inside the video or switch sound tracks, "
        + "it plays only at normal speed, and , . step about a frame. Subtitle files next to the video work as usual.";

    private void OnOpened()
    {
        Duration = Engine.DurationSeconds;
        OnPropertyChanged(nameof(IsOlderPlayer));
        OnPropertyChanged(nameof(OlderPlayerTip));
        OnPropertyChanged(nameof(SpeedText));
        OnPropertyChanged(nameof(IsSpeedChanged));
        IsSoundOnly = !Engine.HasPicture;
        NotifyPicture();
        Remember(); // it counts as watched from now on
        FindSubtitles();
        OnPropertyChanged(nameof(SoundTracks));
        OnPropertyChanged(nameof(SoundTrack));
    }

    /// <summary>Put the video away: it isn't there next time BadVault starts either.</summary>
    [RelayCommand]
    public void Close()
    {
        Remember();
        _settings.LastVideo = null;
        ChooseSubtitle(null, quietly: true);
        SubtitleChoices = [];
        Engine.Close();
        IsPlaying = false;
        Problem = null;
        FilePath = null;
        IsSoundOnly = false;
        Duration = 0;
        SetPosition(0);
        HasEnded = false;
        NotifyPicture();
        FindNeighbours(null);
        RefreshRecent();
        if (IsFullScreen) FullScreenToggleRequested?.Invoke();
    }

    /// <summary>BadVault is closing: remember where it was, and keep it for next time.</summary>
    public void Shutdown()
    {
        Remember();
        _memory.Save();
        Engine.Close();
        VideoEngine.KeepScreenOn(false);
    }

    [RelayCommand]
    private void OpenVideo()
    {
        var dlg = new OpenFileDialog { Title = "Open a video", Filter = DialogFilter + "|All files|*.*" };
        if (FilePath is { } f && Path.GetDirectoryName(f) is { } folder && Directory.Exists(folder)) dlg.InitialDirectory = folder;
        if (dlg.ShowDialog() == true) Open(dlg.FileName);
    }

    public static string DialogFilter => "Videos|" + string.Join(';', VideoFormats.Extensions.Select(e => "*" + e));

    /// <summary>Open it with whatever Windows uses for such files.</summary>
    [RelayCommand]
    private void OpenElsewhere()
    {
        if (FilePath is not { } path) return;
        Pause();
        MainViewModel.ShellOpen(path);
    }

    /// <summary>
    /// A file or folder is about to be renamed or deleted: let go of the video if it's in there. Returns what opens it again,
    /// given the new place of that file or folder (the old one if it didn't work out).
    /// </summary>
    public Action<string>? LetGo(string path)
    {
        if (FilePath is not { } file) return null;
        path = Path.GetFullPath(path).TrimEnd('\\');
        bool inside = file.StartsWith(path + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        if (!inside && !file.Equals(path, StringComparison.OrdinalIgnoreCase)) return null;
        var (playing, at) = (IsPlaying, HasEnded ? Duration : Engine.PositionSeconds);
        Close();
        return now => Load(now + file[path.Length..], playing, at);
    }

    // ------------------------------------------------------------------ transport

    [RelayCommand]
    public void TogglePlay()
    {
        if (IsPlaying) Pause(); else Play();
    }

    public void Play()
    {
        if (!HasVideo || HasProblem || IsPlaying) return;
        if (HasEnded || Duration > 0 && Engine.PositionSeconds >= Duration - 0.25) Position = 0; // from the end it starts over
        HasEnded = false;
        Engine.Play();
        IsPlaying = true;
    }

    public void Pause()
    {
        if (!IsPlaying) return;
        Engine.Pause();
        IsPlaying = false;
        Remember();
    }

    partial void OnIsPlayingChanged(bool value)
    {
        VideoEngine.KeepScreenOn(value);
        _stoppedTicks = 0;
        if (value) _timer.Start(); else _timer.Stop();
        RunSubtitleClock();
    }

    private void Tick()
    {
        if (!IsUserSeeking) SetPosition(Engine.PositionSeconds);
        ShowSubtitleLine();
        if (IsPlaying && ++_ticksSinceNote >= 50) Remember(); // every 10 s, in case BadVault doesn't get to close properly
        // A moment of patience: right after Play, Windows still says "paused".
        _stoppedTicks = Engine.StoppedByItself ? _stoppedTicks + 1 : 0;
        if (_stoppedTicks >= 5) Pause();
    }

    /// <summary>In seconds. Setting it from the seek bar jumps there.</summary>
    public double Position
    {
        get => _position;
        set
        {
            if (!SetProperty(ref _position, value) || _updatingFromTimer) return;
            Engine.PositionSeconds = value;
            HasEnded = false;
            ShowSubtitleLine();
        }
    }

    private void SetPosition(double seconds)
    {
        _updatingFromTimer = true;
        Position = seconds;
        _updatingFromTimer = false;
    }

    public double Volume
    {
        get => _settings.VideoVolume;
        set
        {
            Engine.Volume = _settings.VideoVolume = Math.Clamp(value, 0, 1);
            if (IsMuted && value > 0) IsMuted = false;
            OnPropertyChanged();
            OnPropertyChanged(nameof(VolumeGlyph));
        }
    }

    public bool IsMuted
    {
        get => Engine.IsMuted;
        set { Engine.IsMuted = value; OnPropertyChanged(); OnPropertyChanged(nameof(VolumeGlyph)); }
    }

    [RelayCommand]
    private void ToggleMute() => IsMuted = !IsMuted;

    /// <summary>1 is normal. Stays for the next video, until BadVault closes.</summary>
    public double Speed
    {
        get => Engine.Speed;
        set
        {
            if (IsOlderPlayer && value != 1) { Flash("Only at normal speed with the older player", 2.5); return; }
            Engine.Speed = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SpeedText));
            OnPropertyChanged(nameof(IsSpeedChanged));
        }
    }

    /// <summary>One step faster or slower through <see cref="VideoFormats.Speeds"/>.</summary>
    public void ChangeSpeed(int steps)
    {
        if (IsOlderPlayer) { Speed = 2; return; } // says why not
        var speeds = VideoFormats.Speeds;
        int at = Array.FindIndex(speeds, s => s >= Speed - 0.001);
        Speed = speeds[Math.Clamp((at < 0 ? speeds.Length - 1 : at) + steps, 0, speeds.Length - 1)];
        Flash(Speed == 1 ? "Normal speed" : SpeedText);
    }

    /// <summary>The older player plays at normal speed whatever was chosen; the choice waits for the next video.</summary>
    public bool IsSpeedChanged => Speed != 1 && !IsOlderPlayer;
    public string SpeedText => SpeedName(IsOlderPlayer ? 1 : Speed);
    public static string SpeedName(double speed) => speed.ToString("0.##") + "×";

    // ------------------------------------------------------------------ full screen, keys

    [RelayCommand]
    public void ToggleFullScreen()
    {
        if (HasVideo && !HasProblem || IsFullScreen) FullScreenToggleRequested?.Invoke();
    }

    /// <summary>The panel stays above other programs when it has its own window.</summary>
    public bool StayOnTop
    {
        get => _settings.VideoOnTop;
        set { _settings.VideoOnTop = value; OnPropertyChanged(); }
    }

    /// <summary>Jump this many seconds on (or back, when negative).</summary>
    public void Jump(double seconds)
    {
        if (Duration <= 0) return;
        double to = Math.Clamp(Engine.PositionSeconds + seconds, 0, Duration);
        Position = to;
        Flash((seconds > 0 ? "+" : "−") + Math.Abs(seconds).ToString("0") + " s");
    }

    /// <summary>One frame on or back; pauses first.</summary>
    public void StepFrame(bool forward)
    {
        if (!AreControlsShown) return;
        IsPlaying = false;
        Engine.StepFrame(forward);
        var later = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        later.Tick += (_, _) => { later.Stop(); SetPosition(Engine.PositionSeconds); ShowSubtitleLine(); };
        later.Start();
    }

    /// <summary>A few words on the picture for a moment.</summary>
    public void Flash(string text, double seconds = 1.2)
    {
        Hint = text;
        _hintTimer.Stop();
        _hintTimer.Interval = TimeSpan.FromSeconds(seconds);
        _hintTimer.Start();
    }

    public static string Time(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
    }

    // ------------------------------------------------------------------ remembering

    /// <summary>Note where the open video is (and save soon).</summary>
    private void Remember()
    {
        _ticksSinceNote = 0;
        if (FilePath is not { } path || HasProblem || Duration <= 0) return;
        _memory.Note(path, HasEnded ? Duration : Engine.PositionSeconds, Duration, DateTime.UtcNow);
        _saveTimer.Stop();
        _saveTimer.Start();
        RefreshRecent();
    }

    /// <summary>A file or folder was renamed or moved in the Explorer.</summary>
    public void Moved(string from, string to)
    {
        _memory.Moved(Path.GetFullPath(from), Path.GetFullPath(to));
        _memory.Save();
        RefreshRecent();
    }

    /// <summary>A file or folder went to the Recycle Bin.</summary>
    public void Deleted(string path)
    {
        _memory.Forget(Path.GetFullPath(path));
        _memory.Save();
        RefreshRecent();
    }

    private void RefreshRecent()
    {
        var now = new List<RecentVideo>();
        foreach (var e in _memory.Recent().Take(60))
        {
            if (now.Count == 12) break;
            if (e.Path.Equals(FilePath, StringComparison.OrdinalIgnoreCase) || !File.Exists(e.Path)) continue;
            now.Add(new RecentVideo(e.Path, VideoMemory.Left(e), VideoMemory.Progress(e)));
        }
        if (now.SequenceEqual(Recent)) return;
        Recent.Clear();
        foreach (var r in now) Recent.Add(r);
    }

    [RelayCommand]
    private void OpenRecent(RecentVideo? video)
    {
        if (video is not null) Open(video.Path);
    }

    [RelayCommand]
    private void ForgetRecent(RecentVideo? video)
    {
        if (video is null) return;
        _memory.Forget(video.Path);
        _memory.Save();
        RefreshRecent();
    }

    [RelayCommand]
    private void ForgetAllRecent()
    {
        _memory.ForgetAll();
        _memory.Save();
        RefreshRecent();
    }

    // ------------------------------------------------------------------ the folder

    private void FindNeighbours(string? path)
    {
        string[] files = [];
        try { if (path is not null && Path.GetDirectoryName(path) is { } folder) files = Directory.GetFiles(folder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        _next = path is null ? null : VideoMemory.Neighbour(path, files, 1);
        _previous = path is null ? null : VideoMemory.Neighbour(path, files, -1);
        NextTitle = _next is null ? null : Path.GetFileNameWithoutExtension(_next);
        OnPropertyChanged(nameof(HasPrevious));
        NextInFolderCommand.NotifyCanExecuteChanged();
        PreviousInFolderCommand.NotifyCanExecuteChanged();
    }

    /// <summary>The next video in this folder, by name.</summary>
    [RelayCommand(CanExecute = nameof(HasNext))]
    public void NextInFolder() => OpenNeighbour(_next);

    [RelayCommand(CanExecute = nameof(HasPrevious))]
    public void PreviousInFolder() => OpenNeighbour(_previous);

    private void OpenNeighbour(string? path)
    {
        if (path is null) return;
        if (File.Exists(path)) { Open(path); return; }
        FindNeighbours(FilePath); // it went away meanwhile
        Flash("It's gone from the folder");
    }

    // ------------------------------------------------------------------ subtitles and sound

    private void FindSubtitles()
    {
        if (FilePath is not { } path) return;
        string[] files = [];
        try { files = Directory.GetFiles(Path.GetDirectoryName(path)!); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        string language = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        var nextTo = Subtitles.NextTo(path, files, language);
        if (_chosenFile is { } chosen && !nextTo.Contains(chosen, StringComparer.OrdinalIgnoreCase)) nextTo.Insert(0, chosen);
        var inside = Engine.SubtitleTracks.OrderBy(t => t.Language == language ? 0 : 1).ThenBy(t => t.Index);
        SubtitleChoices = nextTo.Select(f => new SubtitleChoice(Path.GetFileName(f), File: f))
            .Concat(inside.Select(t => new SubtitleChoice(t.Name, Track: t.Index)))
            .ToList();
        OnPropertyChanged(nameof(SubtitleChoices));

        // Auto: a file next to the video says "these are for it"; tracks inside may be anything, so only when asked for.
        var pick = _settings.Subtitles switch
        {
            "Off" => null,
            "On" => SubtitleChoices.FirstOrDefault(),
            _ => SubtitleChoices.FirstOrDefault(c => c.File is not null),
        };
        if (_chosenFile is { } own) pick = SubtitleChoices.FirstOrDefault(c => c.File == own) ?? pick;
        ChooseSubtitle(pick, quietly: true);
    }

    /// <summary>Show these subtitles; null for none.</summary>
    public void ChooseSubtitle(SubtitleChoice? choice, bool quietly = false)
    {
        Engine.ShowSubtitleTrack(-1);
        _cues = new();
        if (choice?.File is { } file)
        {
            try { _cues = Subtitles.Load(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Notify?.Invoke($"Can't read {Path.GetFileName(file)}: {ex.Message}");
                choice = null;
            }
            if (choice is not null && _cues.Count == 0)
            {
                Notify?.Invoke($"No subtitles found in {Path.GetFileName(file)}");
                choice = null;
            }
        }
        else if (choice is not null) Engine.ShowSubtitleTrack(choice.Track);
        Subtitle = choice;
        RunSubtitleClock();
        ShowSubtitleLine();
        if (!quietly) Flash(choice is null ? "Subtitles off" : "Subtitles: " + choice.Name, 2);
    }

    /// <summary>A choice from the menu: also what new videos get from now on.</summary>
    [RelayCommand]
    private void PickSubtitle(SubtitleChoice? choice)
    {
        _settings.Subtitles = choice is null ? "Off" : choice.File is not null && _settings.Subtitles == "Auto" ? "Auto" : "On";
        ChooseSubtitle(choice);
    }

    /// <summary>C: subtitles on or off.</summary>
    [RelayCommand]
    public void ToggleSubtitles()
    {
        if (Subtitle is not null) { PickSubtitle(null); return; }
        if (SubtitleChoices.FirstOrDefault() is not { } first) { Flash("No subtitles for this video. Choose a file from the CC menu", 2.5); return; }
        _settings.Subtitles = "On";
        ChooseSubtitle(first);
    }

    [RelayCommand]
    private void ChooseSubtitleFile()
    {
        var dlg = new OpenFileDialog
        {
            Title = "Subtitles for " + Title,
            Filter = "Subtitles|" + string.Join(';', Subtitles.Extensions.Select(e => "*" + e)) + "|All files|*.*",
        };
        if (FilePath is { } f && Path.GetDirectoryName(f) is { } folder && Directory.Exists(folder)) dlg.InitialDirectory = folder;
        if (dlg.ShowDialog() != true) return;
        UseSubtitleFile(dlg.FileName);
    }

    /// <summary>A subtitle file for this video, chosen by hand or dropped on it.</summary>
    public void UseSubtitleFile(string file)
    {
        if (!AreControlsShown) return;
        _chosenFile = Path.GetFullPath(file);
        FindSubtitles();
        _settings.Subtitles = _settings.Subtitles == "Off" ? "Auto" : _settings.Subtitles;
        ChooseSubtitle(SubtitleChoices.FirstOrDefault(c => c.File == _chosenFile));
    }

    /// <summary>G and H: a tenth of a second earlier or later. Earlier only works well with subtitle files: Windows hands
    /// over the lines inside a video just as they are due.</summary>
    public void ShiftSubtitles(double seconds)
    {
        if (Subtitle is null) { Flash("Subtitles are off"); return; }
        SubtitleDelay = Math.Round(SubtitleDelay + seconds, 1);
        OnPropertyChanged(nameof(SubtitleDelay));
        ShowSubtitleLine();
        Flash(DelayText, 1.5);
    }

    public string DelayText => SubtitleDelay switch
    {
        0 => "Subtitles on time",
        > 0 => $"Subtitles {SubtitleDelay:0.0} s later",
        _ => $"Subtitles {-SubtitleDelay:0.0} s earlier",
    };

    [RelayCommand]
    private void ResetSubtitleDelay()
    {
        SubtitleDelay = 0;
        OnPropertyChanged(nameof(SubtitleDelay));
        ShowSubtitleLine();
        Flash(DelayText);
    }

    private void OnCueArrived(SubtitleCue cue)
    {
        if (Subtitle is not { File: null }) return;
        int at = _cues.FindIndex(c => c.Start > cue.Start);
        if (_cues.Any(c => c.Start == cue.Start && c.Text == cue.Text)) return;
        _cues.Insert(at < 0 ? _cues.Count : at, cue);
        ShowSubtitleLine();
    }

    private void RunSubtitleClock()
    {
        if (IsPlaying && Subtitle is not null) _subtitleClock.Start(); else _subtitleClock.Stop();
    }

    private void ShowSubtitleLine()
    {
        var cue = Subtitle is null ? null : Subtitles.At(_cues, Engine.PositionSeconds - SubtitleDelay);
        SubtitleText = cue?.Text;
        SubtitleItalic = cue?.Italic ?? false;
    }

    /// <summary>Which sound track plays.</summary>
    public int SoundTrack
    {
        get => Engine.SoundTrack;
        set
        {
            if (value == Engine.SoundTrack) return;
            Engine.SoundTrack = value;
            OnPropertyChanged();
            if (SoundTracks.FirstOrDefault(t => t.Index == value) is { } t) Flash("Sound: " + t.Name, 2);
        }
    }

    /// <summary>The next sound track (A).</summary>
    public void NextSoundTrack()
    {
        if (SoundTracks.Count < 2) { Flash("This video has one sound track"); return; }
        SoundTrack = (SoundTrack + 1) % SoundTracks.Count;
    }

    [RelayCommand]
    private void WatchAgain()
    {
        Position = 0;
        Play();
    }

    /// <summary>
    /// The video's keys, while it has the focus: space or K play/pause, ←/→ 5 s, J/L 10 s, ↑/↓ volume, M mute, F full screen, N/P next/previous in the folder, C subtitles, G/H subtitles earlier/later, A sound track,
    /// T a link to this moment into the note, S a picture of it,
    /// &lt; &gt; speed, , . one frame, Home/End, 0–9 a tenth of the way each, Esc leaves full screen. True when it was one of them.
    /// </summary>
    public bool HandleKey(Key key, ModifierKeys modifiers)
    {
        if (key == Key.Escape && IsFullScreen) { FullScreenToggleRequested?.Invoke(); return true; }
        if (!AreControlsShown || (modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) != 0) return false;
        bool shift = modifiers.HasFlag(ModifierKeys.Shift);
        switch (key)
        {
            case Key.Space or Key.K or Key.MediaPlayPause: TogglePlay(); Flash(IsPlaying ? "Play" : "Pause"); return true;
            case Key.Left: Jump(-5); return true;
            case Key.Right: Jump(5); return true;
            case Key.J: Jump(-10); return true;
            case Key.L: Jump(10); return true;
            case Key.Up or Key.Down:
                Volume = Math.Round(Volume + (key == Key.Up ? 0.05 : -0.05), 2);
                Flash($"Volume {Volume * 100:0}%");
                return true;
            case Key.M: IsMuted = !IsMuted; Flash(IsMuted ? "Muted" : $"Volume {Volume * 100:0}%"); return true;
            case Key.F: ToggleFullScreen(); return true;
            case Key.T: LinkMoment(); return true;
            case Key.S: PictureMoment(); return true;
            case Key.C: ToggleSubtitles(); return true;
            case Key.G: ShiftSubtitles(-0.1); return true;
            case Key.H: ShiftSubtitles(0.1); return true;
            case Key.A: NextSoundTrack(); return true;
            case Key.N: if (HasNext) NextInFolder(); else Flash("Last one in this folder"); return true;
            case Key.P: if (HasPrevious) PreviousInFolder(); else Flash("First one in this folder"); return true;
            case Key.OemComma when shift: ChangeSpeed(-1); return true;
            case Key.OemPeriod when shift: ChangeSpeed(1); return true;
            case Key.OemComma: StepFrame(false); return true;
            case Key.OemPeriod: StepFrame(true); return true;
            case Key.Home: Position = 0; return true;
            case Key.End: Position = Duration; return true;
            case >= Key.D0 and <= Key.D9 when !shift: Position = Duration * (key - Key.D0) / 10; return true;
            case >= Key.NumPad0 and <= Key.NumPad9: Position = Duration * (key - Key.NumPad0) / 10; return true;
        }
        return false;
    }

    /// <summary>
    /// How many real pixels a screen gives the picture (the panel, the full-screen window). Frames are drawn for the biggest,
    /// so going full screen is sharp and coming back saves the work again. Null size: that screen is gone.
    /// </summary>
    public void SetScreenSize(object screen, double width, double height)
    {
        _screens[screen] = (width, height);
        var biggest = _screens.Values.MaxBy(s => s.Width * s.Height);
        Engine.SetScreenSize(biggest.Width, biggest.Height);
    }

    public void ForgetScreen(object screen)
    {
        if (!_screens.Remove(screen)) return;
        var biggest = _screens.Values.MaxBy(s => s.Width * s.Height);
        Engine.SetScreenSize(biggest.Width, biggest.Height);
    }

    private void NotifyPicture()
    {
        OnPropertyChanged(nameof(Picture));
        OnPropertyChanged(nameof(PictureWidth));
        OnPropertyChanged(nameof(PictureHeight));
        OnPropertyChanged(nameof(IsPausedShown));
        OnPropertyChanged(nameof(IsSoundOnly));
    }
}
