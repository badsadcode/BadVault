using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Threading;
using Windows.Media.Core;
using Windows.Media.Playback;
using MediaPlayer = Windows.Media.Playback.MediaPlayer;

namespace BadVault.Services.Video;

/// <summary>
/// Plays one video with Windows' own player, which hands us every frame so the picture is an ordinary part of the window
/// (see <see cref="VideoCanvas"/>). Use it from the UI thread; its events arrive there too.
///
/// A video Windows can't decode still "opens" and then only the sound plays, so <see cref="OnOpened"/> asks for the decoder.
/// </summary>
public sealed class VideoEngine : IDisposable
{
    private readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
    private readonly DispatcherTimer _resize;
    private MediaPlayer? _player;
    private MediaPlaybackItem? _item;
    private volatile VideoCanvas? _canvas;
    private string? _path;
    private bool _opened, _wantPlay;
    private double _startAt;
    private double _volume = 1, _speed = 1;
    private bool _muted;
    private (double Width, double Height) _screen;
    private volatile bool _visible = true;
    private int _showQueued;   // 1 while a frame waits for the UI thread: a busy app skips frames instead of piling them up
    private int _troubleQueued;
    private readonly List<long> _troubles = new(); // when the picture had to be rebuilt
    private long _lastReopen = long.MinValue / 2;

    /// <summary>The video is ready: its length and size are known.</summary>
    public event Action? Opened;
    public event Action? Ended;
    /// <summary>It can't be played, and why, in plain words.</summary>
    public event Action<string>? Failed;
    /// <summary>It plays, but something is missing (no sound, say).</summary>
    public event Action<string>? Warned;
    /// <summary><see cref="Picture"/> is another object now.</summary>
    public event Action? PictureChanged;
    /// <summary>A line of the subtitle track inside the file that is shown (<see cref="ShowSubtitleTrack"/>), just as it's due.</summary>
    public event Action<SubtitleCue>? CueArrived;

    /// <summary>A sound or subtitle track inside the file: its number there, and a name for people.</summary>
    public sealed record Track(int Index, string Name, string Language = "");

    public IReadOnlyList<Track> SoundTracks { get; private set; } = [];
    public IReadOnlyList<Track> SubtitleTracks { get; private set; } = [];
    private readonly List<TimedMetadataTrack> _hooked = new();
    private TimedMetadataTrack? _shownTrack;

    public ImageSource? Picture { get; private set; }
    public int VideoWidth { get; private set; }
    public int VideoHeight { get; private set; }
    public double DurationSeconds { get; private set; }
    public bool HasPicture => VideoWidth > 0;

    /// <summary>How many frames reached the screen, and how big they are drawn (for tests).</summary>
    internal long FramesShown { get; private set; }
    internal (int Width, int Height, bool Slow) Drawn => _canvas is { } c ? (c.Width, c.Height, c.IsSlow) : default;
    /// <summary>For tests: never use the shared Direct3D 9 picture.</summary>
    internal bool ForceSlow { get; set; }

    public VideoEngine()
    {
        _resize = new DispatcherTimer(DispatcherPriority.Background, _ui) { Interval = TimeSpan.FromMilliseconds(120) };
        _resize.Tick += (_, _) => { _resize.Stop(); FitCanvas(); };
    }

    // ------------------------------------------------------------------ opening and closing

    public void Open(string path, bool play, double at = 0)
    {
        Close();
        _path = path;
        _wantPlay = play;
        _startAt = at;
        try
        {
            if (new FileInfo(path).Length == 0) { Fail("The file is empty."); return; }
            var player = new MediaPlayer { AutoPlay = false, IsVideoFrameServerEnabled = true, Volume = _volume, IsMuted = _muted };
            player.CommandManager.IsEnabled = false; // the media keys stay with the music
            _player = player;
            _item = new MediaPlaybackItem(MediaSource.CreateFromUri(new Uri(path)));
            player.MediaOpened += OnPlayerOpened;
            player.MediaEnded += OnPlayerEnded;
            player.MediaFailed += OnPlayerFailed;
            player.VideoFrameAvailable += OnFrame;
            player.PlaybackSession.SeekCompleted += OnPlayerSeeked;
            player.Source = _item;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { Fail("The file isn't there any more."); }
        catch (UnauthorizedAccessException) { Fail("Windows doesn't let BadVault read this file."); }
        catch (IOException ex) { Fail(ex.Message); }
        catch (Exception ex)
        {
            // Windows editions without media features ("N") end up here.
            App.Note("Video: the player didn't start", ex);
            Fail("Windows' video player didn't start. Windows “N” editions need Microsoft's free Media Feature Pack.");
        }
    }

    /// <summary>Stop, let go of the file, and free the pictures.</summary>
    public void Close()
    {
        var player = _player;
        _player = null;
        _opening++; // from here on its events are ignored
        _path = null;
        _opened = _wantPlay = _seeking = false;
        _nextSeek = null;
        _startAt = 0;
        foreach (var t in _hooked) t.CueEntered -= OnCue;
        _hooked.Clear();
        _shownTrack = null;
        SoundTracks = SubtitleTracks = [];
        VideoWidth = VideoHeight = 0;
        DurationSeconds = 0;
        _resize.Stop();
        DropCanvas();
        if (player is not null)
        {
            // Unhook everything: a handler left behind keeps the whole player alive, with its threads and memory.
            player.MediaOpened -= OnPlayerOpened;
            player.MediaEnded -= OnPlayerEnded;
            player.MediaFailed -= OnPlayerFailed;
            player.VideoFrameAvailable -= OnFrame;
            player.PlaybackSession.SeekCompleted -= OnPlayerSeeked;
            player.Source = null;
            player.Dispose();
        }
        _item?.Source.Dispose();
        _item = null;
    }

    private void OnOpened()
    {
        var video = _item!.VideoTracks.Count > 0 ? _item.VideoTracks[0] : null;
        if (video is not null && Cant(video.SupportInfo.DecoderStatus)) { Fail(VideoFormats.CantShow(Subtype(() => video.GetEncodingProperties().Subtype))); return; }

        var session = _player!.PlaybackSession;
        _opened = true;
        DurationSeconds = session.NaturalDuration.TotalSeconds;
        VideoWidth = video is null ? 0 : (int)session.NaturalVideoWidth;
        VideoHeight = video is null ? 0 : (int)session.NaturalVideoHeight;
        session.PlaybackRate = _speed;
        SoundTracks = _item.AudioTracks.Select((t, i) => new Track(i, TrackName(t.Name, t.Language, i), Lang(t.Language))).ToList();
        SubtitleTracks = _item.TimedMetadataTracks
            .Select((t, i) => (t, i))
            .Where(x => x.t.TimedMetadataKind is TimedMetadataKind.Subtitle or TimedMetadataKind.Caption)
            .Select(x => new Track(x.i, TrackName(x.t.Label, x.t.Language, SubtitleTracksBefore(x.i)), Lang(x.t.Language)))
            .ToList();
        if (HasPicture) FitCanvas();
        if (_player is null) return; // no picture possible at all: FitCanvas gave up
        if (_startAt > 0) PositionSeconds = _startAt;
        Opened?.Invoke();
        if (_wantPlay) _player?.Play();

        if (_item is { AudioTracks: { Count: > 0 } sounds } && Cant(sounds[0].SupportInfo.DecoderStatus))
            Warned?.Invoke($"No sound: it's in {VideoFormats.FriendlyName(Subtype(() => sounds[0].GetEncodingProperties().Subtype))}, which Windows can't play");

        static bool Cant(MediaDecoderStatus s) => s is MediaDecoderStatus.UnsupportedSubtype or MediaDecoderStatus.UnsupportedEncoderProperties;
        static string Subtype(Func<string> read) { try { return read(); } catch { return ""; } }
    }

    private int SubtitleTracksBefore(int index) =>
        _item!.TimedMetadataTracks.Take(index).Count(t => t.TimedMetadataKind is TimedMetadataKind.Subtitle or TimedMetadataKind.Caption);

    /// <summary>The two-letter language ("pl"), or "".</summary>
    private static string Lang(string? code)
    {
        if (code is not { Length: > 0 } || code == "und") return "";
        try { return CultureInfo.GetCultureInfo(code).TwoLetterISOLanguageName; } catch (CultureNotFoundException) { return ""; }
    }

    /// <summary>"Komentarz (Polish)", "English", or "Track 2" when the file says nothing.</summary>
    private static string TrackName(string? name, string? language, int index)
    {
        string? lang = null;
        if (language is { Length: > 0 } code && code != "und")
            try { lang = CultureInfo.GetCultureInfo(code).EnglishName; } catch (CultureNotFoundException) { lang = code; }
        name = name?.Trim();
        return (name is { Length: > 0 }, lang) switch
        {
            (true, { } l) when !name!.Equals(l, StringComparison.OrdinalIgnoreCase) => $"{name} ({l})",
            (true, _) => name!,
            (false, { } l) => l,
            _ => $"Track {index + 1}",
        };
    }

    /// <summary>Which sound track plays (an index into <see cref="SoundTracks"/>).</summary>
    public int SoundTrack
    {
        get => _item is { } item && _opened ? item.AudioTracks.SelectedIndex : -1;
        set { if (_item is { } item && _opened && value >= 0 && value < item.AudioTracks.Count) item.AudioTracks.SelectedIndex = value; }
    }

    /// <summary>Show this subtitle track from inside the file (its <see cref="Track.Index"/>), or none with -1.</summary>
    public void ShowSubtitleTrack(int index)
    {
        if (_item is not { } item || !_opened) return;
        _shownTrack = null;
        for (int i = 0; i < item.TimedMetadataTracks.Count; i++)
        {
            var track = item.TimedMetadataTracks[i];
            bool show = i == index;
            item.TimedMetadataTracks.SetPresentationMode((uint)i, show ? TimedMetadataTrackPresentationMode.ApplicationPresented : TimedMetadataTrackPresentationMode.Disabled);
            if (!show) continue;
            _shownTrack = track;
            if (!_hooked.Contains(track)) { track.CueEntered += OnCue; _hooked.Add(track); }
        }
    }

    /// <summary>On one of the player's threads.</summary>
    private void OnCue(TimedMetadataTrack track, MediaCueEventArgs e)
    {
        if (!ReferenceEquals(track, _shownTrack) || e.Cue is not TimedTextCue cue) return;
        double start = cue.StartTime.TotalSeconds, end = start + cue.Duration.TotalSeconds;
        string text = string.Join('\n', cue.Lines.Select(l => l.Text).Where(l => !string.IsNullOrWhiteSpace(l)));
        if (text.Length > 0) OnUi(() => CueArrived?.Invoke(new SubtitleCue(start, end, text)));
    }

    private void OnFailed(MediaPlayerError error, int code)
    {
        // It was playing fine: most likely the graphics driver restarted. Pick up where it was, but not forever.
        if (_opened && _path is { } path && File.Exists(path) && Environment.TickCount64 - _lastReopen > 10_000)
        {
            _lastReopen = Environment.TickCount64;
            App.Note($"Video: carrying on after {error} 0x{code:X8}", null);
            Open(path, _wantPlay, _lastPosition);
            return;
        }
        Fail(error switch
        {
            MediaPlayerError.SourceNotSupported => "Windows doesn't recognise it as a video it can play. The file may be damaged, or in a rare format.",
            MediaPlayerError.DecodingError => "Windows got stuck reading it. The file may be damaged.",
            MediaPlayerError.NetworkError => "The file couldn't be read. Is the drive still connected?",
            _ => $"Windows couldn't play it (0x{code:X8}).",
        });
    }

    private void Fail(string why)
    {
        Close();
        Failed?.Invoke(why);
    }

    // The player calls these on its own threads.
    private void OnPlayerOpened(MediaPlayer p, object _) => OnUi(OnOpened);
    private void OnPlayerEnded(MediaPlayer p, object _) => OnUi(() => { _wantPlay = false; Ended?.Invoke(); });
    private void OnPlayerSeeked(MediaPlaybackSession s, object _) => OnUi(OnSeeked);
    private void OnPlayerFailed(MediaPlayer p, MediaPlayerFailedEventArgs e)
    {
        var (error, code) = (e.Error, e.ExtendedErrorCode?.HResult ?? 0);
        OnUi(() => OnFailed(error, code));
    }

    /// <summary>Run on the UI thread, unless that video was closed meanwhile.</summary>
    private void OnUi(Action what)
    {
        int video = _opening;
        _ui.BeginInvoke(() => { if (video == _opening) what(); });
    }
    private volatile int _opening; // counts up with every Open and Close, so late events of an old video are ignored

    // ------------------------------------------------------------------ transport

    public void Play()
    {
        _wantPlay = true;
        if (_opened) _player?.Play();
    }

    public void Pause()
    {
        _wantPlay = false;
        if (_opened) _player?.Pause();
    }

    /// <summary>One frame on or back. It pauses first.</summary>
    public void StepFrame(bool forward)
    {
        if (!_opened || _player is not { } player) return;
        _wantPlay = false;
        player.Pause();
        if (forward) player.StepForwardOneFrame(); else player.StepBackwardOneFrame();
        // While paused no frame comes by itself: show the new one when it's there.
        var later = new DispatcherTimer(DispatcherPriority.Background, _ui) { Interval = TimeSpan.FromMilliseconds(60) };
        later.Tick += (_, _) => { later.Stop(); if (ReferenceEquals(player, _player)) Redraw(); };
        later.Start();
    }

    /// <summary>Windows stopped it by itself (the headphones were unplugged, say).</summary>
    public bool StoppedByItself => _opened && _wantPlay && !_seeking && _player?.PlaybackSession.PlaybackState == MediaPlaybackState.Paused;

    public double Volume { get => _volume; set { _volume = Math.Clamp(value, 0, 1); if (_player is { } p) p.Volume = _volume; } }
    public bool IsMuted { get => _muted; set { _muted = value; if (_player is { } p) p.IsMuted = value; } }
    public double Speed { get => _speed; set { _speed = value; if (_opened && _player is { } p) p.PlaybackSession.PlaybackRate = value; } }

    // Dragging the seek bar asks for far more jumps than a player can make: do one at a time, and then only the latest.
    private bool _seeking;
    private long _seekStarted;
    private double _seekTo, _lastPosition;
    private double? _nextSeek;

    public double PositionSeconds
    {
        get
        {
            if (!_opened) return _startAt;
            if (_nextSeek is { } next) return next;
            if (_seeking && Environment.TickCount64 - _seekStarted < 2000) return _seekTo;
            return _lastPosition = _player!.PlaybackSession.Position.TotalSeconds;
        }
        set
        {
            if (!_opened) { _startAt = value; return; }
            value = Math.Clamp(value, 0, Math.Max(0, DurationSeconds));
            if (_seeking && Environment.TickCount64 - _seekStarted < 2000) { _nextSeek = value; return; }
            _seeking = true;
            _seekStarted = Environment.TickCount64;
            _lastPosition = _seekTo = value;
            _player!.PlaybackSession.Position = TimeSpan.FromSeconds(value);
        }
    }

    private void OnSeeked()
    {
        _seeking = false;
        if (_nextSeek is not { } next) return;
        _nextSeek = null;
        PositionSeconds = next;
    }

    // ------------------------------------------------------------------ the picture

    /// <summary>How many real pixels the picture gets on screen. Big videos are drawn at that size, which saves a lot of work.</summary>
    public void SetScreenSize(double width, double height)
    {
        _screen = (width, height);
        if (_opened && HasPicture) { _resize.Stop(); _resize.Start(); }
    }

    /// <summary>Hidden: no frames are drawn.</summary>
    public bool IsVisible
    {
        get => _visible;
        set { if (_visible == value) return; _visible = value; if (value) Redraw(); }
    }

    private void FitCanvas()
    {
        if (_player is null || !HasPicture) return;
        var (w, h) = VideoFormats.DrawSize(VideoWidth, VideoHeight, _screen.Width, _screen.Height);
        try
        {
            if (_canvas is null)
            {
                long now = Environment.TickCount64;
                _troubles.RemoveAll(t => now - t > 30_000);
                var canvas = VideoCanvas.Create(w, h, ForceSlow || _troubles.Count > 2);
                canvas.Returned += Redraw;
                _canvas = canvas;
            }
            else if (_canvas.Width == w && _canvas.Height == h) return;
            else _canvas.Resize(w, h);
            Redraw();
        }
        catch (Exception ex) { OnTrouble(ex); }
    }

    /// <summary>Draw the current frame again: after a resize, or when the screen comes back. While paused no new one would come.</summary>
    private void Redraw()
    {
        if (_canvas is not { } canvas || _player is not { } player || !_opened) return;
        try { canvas.Receive(player); }
        catch { return; } // no frame yet: the first one is on its way
        ShowFrame();
    }

    /// <summary>On one of the player's threads, for every frame.</summary>
    private void OnFrame(MediaPlayer player, object _)
    {
        if (!_visible || _canvas is not { } canvas) return;
        try { canvas.Receive(player); }
        catch (Exception ex)
        {
            if (Interlocked.Exchange(ref _troubleQueued, 1) == 0)
                _ui.BeginInvoke(() => { _troubleQueued = 0; if (ReferenceEquals(canvas, _canvas)) OnTrouble(ex); });
            return;
        }
        if (Interlocked.Exchange(ref _showQueued, 1) == 0)
            _ui.BeginInvoke(DispatcherPriority.Render, () => { Interlocked.Exchange(ref _showQueued, 0); if (ReferenceEquals(canvas, _canvas)) ShowFrame(); });
    }

    private void ShowFrame()
    {
        try { _canvas!.Show(); }
        catch (Exception ex) { OnTrouble(ex); return; }
        FramesShown++;
        if (ReferenceEquals(Picture, _canvas.Picture)) return;
        Picture = _canvas.Picture;
        PictureChanged?.Invoke();
    }

    /// <summary>The graphics card went away (its driver restarted or was updated): start the picture over. The sound just goes on.</summary>
    private void OnTrouble(Exception ex)
    {
        App.Note("Video: starting the picture over", ex);
        _troubles.Add(Environment.TickCount64);
        bool hopeless = _troubles.Count > 5;
        DropCanvas();
        if (hopeless) { _troubles.Clear(); Fail("The graphics card doesn't want to show it."); return; }
        _resize.Stop();
        _resize.Start();
    }

    private void DropCanvas()
    {
        var canvas = _canvas;
        _canvas = null;
        if (canvas is not null)
        {
            canvas.Returned -= Redraw;
            canvas.Dispose();
        }
        if (Picture is null) return;
        Picture = null;
        PictureChanged?.Invoke();
    }

    // ------------------------------------------------------------------ the screen stays on

    /// <summary>Keep Windows from dimming the screen while a video plays.</summary>
    public static void KeepScreenOn(bool on) =>
        SetThreadExecutionState(on ? 0x80000003 /* continuous, system, display */ : 0x80000000);

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);

    public void Dispose() => Close();
}
