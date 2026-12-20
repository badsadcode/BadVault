using System.IO;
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

    internal VideoEngine Engine { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(HasVideo), nameof(IsEmpty), nameof(AreControlsShown))]
    private string? _filePath;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlayGlyph), nameof(IsPausedShown))]
    private bool _isPlaying;

    /// <summary>Why this video doesn't play; null when it does.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem), nameof(AreControlsShown), nameof(IsPausedShown))]
    private string? _problem;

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
    public bool IsPausedShown => !IsPlaying && !HasProblem && Engine.HasPicture;
    /// <summary>There is nothing to see: a file with only sound.</summary>
    public bool IsSoundOnly { get; private set; }

    public event Action<string>? Notify;
    /// <summary>The panel should be on screen now.</summary>
    public event Action? ShowRequested;

    public VideoViewModel(AppSettings settings)
    {
        _settings = settings;
        Engine.Volume = settings.VideoVolume;
        Engine.Opened += OnOpened;
        Engine.Ended += () => { IsPlaying = false; Tick(); };
        Engine.Failed += why => { IsPlaying = false; Problem = why; NotifyPicture(); };
        Engine.Warned += why => Notify?.Invoke(why);
        Engine.PictureChanged += NotifyPicture;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _timer.Tick += (_, _) => Tick();
    }

    // ------------------------------------------------------------------ opening and closing

    /// <summary>Show a video in the panel and play it.</summary>
    public void Open(string path)
    {
        ShowRequested?.Invoke();
        Load(path, play: true, at: 0);
    }

    private void Load(string path, bool play, double at)
    {
        Problem = null;
        IsPlaying = false;
        FilePath = path;
        IsSoundOnly = false;
        Duration = 0;
        SetPosition(at);
        Engine.Open(path, play, at);
        if (!HasProblem) IsPlaying = play;
        NotifyPicture();
    }

    private void OnOpened()
    {
        Duration = Engine.DurationSeconds;
        IsSoundOnly = !Engine.HasPicture;
        NotifyPicture();
    }

    /// <summary>Put the video away.</summary>
    [RelayCommand]
    public void Close()
    {
        Engine.Close();
        IsPlaying = false;
        Problem = null;
        FilePath = null;
        IsSoundOnly = false;
        Duration = 0;
        SetPosition(0);
        NotifyPicture();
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
        bool inside = file.StartsWith(path + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        if (!inside && !file.Equals(path, StringComparison.OrdinalIgnoreCase)) return null;
        var (playing, at) = (IsPlaying, Engine.PositionSeconds);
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
        if (Duration > 0 && Engine.PositionSeconds >= Duration - 0.25) Position = 0; // from the end it starts over
        Engine.Play();
        IsPlaying = true;
    }

    public void Pause()
    {
        if (!IsPlaying) return;
        Engine.Pause();
        IsPlaying = false;
    }

    partial void OnIsPlayingChanged(bool value)
    {
        VideoEngine.KeepScreenOn(value);
        _stoppedTicks = 0;
        if (value) _timer.Start(); else _timer.Stop();
    }

    private void Tick()
    {
        if (!IsUserSeeking) SetPosition(Engine.PositionSeconds);
        // A moment of patience: right after Play, Windows still says "paused".
        _stoppedTicks = Engine.StoppedByItself ? _stoppedTicks + 1 : 0;
        if (_stoppedTicks >= 5) Pause();
    }

    /// <summary>In seconds. Setting it from the seek bar jumps there.</summary>
    public double Position
    {
        get => _position;
        set { if (SetProperty(ref _position, value) && !_updatingFromTimer) Engine.PositionSeconds = value; }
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
        set { Engine.Speed = value; OnPropertyChanged(); OnPropertyChanged(nameof(SpeedText)); OnPropertyChanged(nameof(IsSpeedChanged)); }
    }

    public bool IsSpeedChanged => Speed != 1;
    public string SpeedText => SpeedName(Speed);
    public static string SpeedName(double speed) => speed.ToString("0.##") + "×";

    private void NotifyPicture()
    {
        OnPropertyChanged(nameof(Picture));
        OnPropertyChanged(nameof(PictureWidth));
        OnPropertyChanged(nameof(PictureHeight));
        OnPropertyChanged(nameof(IsPausedShown));
        OnPropertyChanged(nameof(IsSoundOnly));
    }
}
