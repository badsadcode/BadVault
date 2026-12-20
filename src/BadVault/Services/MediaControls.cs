using System.ComponentModel;
using System.IO;
using System.Windows.Threading;
using BadVault.ViewModels;
using Windows.Media;
using Windows.Storage.Streams;

namespace BadVault.Services;

/// <summary>
/// Windows' System Media Transport Controls for the music and video players: media keys work while BadVault is in
/// the background, and the volume overlay / lock screen show the song, artist, artwork and a seek bar.
/// Whichever played last has them (<see cref="MainViewModel.VideoHasMediaKeys"/>); for a video, next and previous
/// go through its folder.
///
/// Mirrors <see cref="MusicViewModel"/> and <see cref="VideoViewModel"/> one way (title, state, position) and sends the buttons back. If
/// Windows refuses (very old build, no shell), <see cref="TryCreate"/> returns null and the player works as
/// before, with media keys only while focused.
/// </summary>
public sealed class MediaControls : IDisposable
{
    private readonly SystemMediaTransportControls _smtc;
    private readonly MainViewModel _vm;
    private readonly MusicViewModel _music;
    private readonly VideoViewModel _video;
    private readonly Dispatcher _ui;
    private DateTime _lastTimeline = DateTime.MinValue;
    private double _lastPosition;
    private TrackViewModel? _watched; // tags arrive in the background, so the title may change after the track starts

    private MediaControls(SystemMediaTransportControls smtc, MainViewModel vm, Dispatcher ui)
    {
        _smtc = smtc;
        _vm = vm;
        _music = vm.Music;
        _video = vm.Video;
        _ui = ui;
        _smtc.IsPlayEnabled = true;
        _smtc.IsPauseEnabled = true;
        _smtc.IsNextEnabled = true;
        _smtc.IsPreviousEnabled = true;
        _smtc.IsStopEnabled = false;
        _smtc.ButtonPressed += OnButtonPressed;
        _smtc.PlaybackPositionChangeRequested += OnSeekRequested;
        _music.PropertyChanged += OnMusicChanged;
        _video.PropertyChanged += OnVideoChanged;
        _vm.PropertyChanged += OnMainChanged;
        UpdateTrack();
        UpdateState();
    }

    /// <summary>Hook the controls to a window (its HWND). Null if this Windows can't.</summary>
    public static MediaControls? TryCreate(IntPtr hwnd, MainViewModel vm)
    {
        try
        {
            var smtc = SystemMediaTransportControlsInterop.GetForWindow(hwnd);
            return smtc is null ? null : new MediaControls(smtc, vm, Dispatcher.CurrentDispatcher);
        }
        catch (Exception ex)
        {
            App.Log("System media controls unavailable", ex);
            return null;
        }
    }

    // ------------------------------------------------------------------ Windows → player (pool thread)

    private void OnButtonPressed(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs args)
    {
        var button = args.Button;
        _ui.BeginInvoke(() =>
        {
            if (VideoActive)
            {
                switch (button)
                {
                    case SystemMediaTransportControlsButton.Play: _video.Play(); break;
                    case SystemMediaTransportControlsButton.Pause: _video.Pause(); break;
                    case SystemMediaTransportControlsButton.Next: if (_video.HasNext) _video.NextInFolder(); break;
                    case SystemMediaTransportControlsButton.Previous: if (_video.HasPrevious) _video.PreviousInFolder(); break;
                }
                return;
            }
            switch (button)
            {
                case SystemMediaTransportControlsButton.Play: _music.Resume(); break;
                case SystemMediaTransportControlsButton.Pause: _music.Pause(); break;
                case SystemMediaTransportControlsButton.Next: _music.Next(); break;
                case SystemMediaTransportControlsButton.Previous: _music.Previous(); break;
            }
        });
    }

    private void OnSeekRequested(SystemMediaTransportControls sender, PlaybackPositionChangeRequestedEventArgs args)
    {
        var to = args.RequestedPlaybackPosition.TotalSeconds;
        _ui.BeginInvoke(() =>
        {
            if (VideoActive) _video.Position = Math.Clamp(to, 0, _video.Duration);
            else _music.SeekTo(to);
            Quietly(UpdateTimeline);
        });
    }

    // ------------------------------------------------------------------ player → Windows (UI thread)

    private InMemoryRandomAccessStream? _art; // kept alive: Windows reads it later
    private bool _complained;

    /// <summary>The overlay is a nicety: if the Windows shell hiccups, log it once and keep the music going.</summary>
    private void Quietly(Action update)
    {
        try { update(); }
        catch (Exception ex)
        {
            if (!_complained) App.Log("System media controls", ex);
            _complained = true;
        }
    }

    private bool VideoActive => _vm.VideoHasMediaKeys;
    private bool HasSomething => VideoActive ? _video.AreControlsShown : _music.CurrentTrack is not null;
    private bool IsPlaying => VideoActive ? _video.IsPlaying : _music.IsPlaying;
    private double Duration => VideoActive ? _video.Duration : _music.Duration;
    private double Position => VideoActive ? _video.Position : _music.Position;

    private void OnMusicChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!VideoActive) Quietly(() => Mirror(e.PropertyName));
    }

    private void OnVideoChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!VideoActive) return;
        string? same = e.PropertyName switch
        {
            nameof(VideoViewModel.FilePath) or nameof(VideoViewModel.Problem) => nameof(MusicViewModel.CurrentTrack),
            nameof(VideoViewModel.IsPlaying) or nameof(VideoViewModel.Duration) or nameof(VideoViewModel.Position) => e.PropertyName,
            _ => null,
        };
        if (same is not null) Quietly(() => Mirror(same));
    }

    private void OnMainChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.VideoHasMediaKeys)) Quietly(UpdateTrack);
    }

    private void Mirror(string? property)
    {
        switch (property)
        {
            case nameof(MusicViewModel.CurrentTrack):
            case nameof(MusicViewModel.AlbumArt): // loads a moment after the track starts
                UpdateTrack();
                break;
            case nameof(MusicViewModel.IsPlaying):
                UpdateState();
                UpdateTimeline();
                break;
            case nameof(MusicViewModel.Duration):
                UpdateTimeline();
                break;
            case nameof(MusicViewModel.Position):
                // Windows interpolates while playing; tell it again only now and then, or after a jump.
                double p = Position;
                double expected = _lastPosition + (IsPlaying ? (DateTime.UtcNow - _lastTimeline).TotalSeconds : 0);
                if (Math.Abs(p - expected) > 2 || DateTime.UtcNow - _lastTimeline > TimeSpan.FromSeconds(10)) UpdateTimeline();
                break;
        }
    }

    private void UpdateState()
    {
        _smtc.IsEnabled = HasSomething;
        _smtc.PlaybackStatus = !HasSomething ? MediaPlaybackStatus.Closed
                             : IsPlaying ? MediaPlaybackStatus.Playing : MediaPlaybackStatus.Paused;
    }

    private void UpdateTrack()
    {
        var u = _smtc.DisplayUpdater;
        if (VideoActive)
        {
            u.ClearAll();
            if (_video.AreControlsShown)
            {
                u.Type = MediaPlaybackType.Video;
                u.AppMediaId = "BadVault";
                u.VideoProperties.Title = _video.Title;
                u.VideoProperties.Subtitle = Path.GetFileName(Path.GetDirectoryName(_video.FilePath)) ?? "";
            }
            u.Update();
            _smtc.IsNextEnabled = _smtc.IsPreviousEnabled = true;
            UpdateState();
            UpdateTimeline();
            return;
        }
        var t = _music.CurrentTrack;
        if (_watched != t)
        {
            if (_watched is not null) _watched.PropertyChanged -= OnTrackTagsChanged;
            _watched = t;
            if (t is not null) t.PropertyChanged += OnTrackTagsChanged;
        }
        if (t is null)
        {
            u.ClearAll();
            u.Update();
            UpdateState();
            return;
        }
        u.Type = MediaPlaybackType.Music;
        u.AppMediaId = "BadVault";
        u.MusicProperties.Title = t.Title;
        u.MusicProperties.Artist = t.Artist;
        u.MusicProperties.AlbumTitle = t.Album;
        _art = _music.AlbumArtData is { } art ? ToWindowsStream(art) : null;
        u.Thumbnail = _art is null ? null : RandomAccessStreamReference.CreateFromStream(_art);
        u.Update();
        UpdateState();
        UpdateTimeline();
    }

    /// <summary>
    /// The shell reads the artwork from its own process, which only works with Windows' own stream:
    /// a wrapped MemoryStream (AsRandomAccessStream) silently shows no picture.
    /// </summary>
    private static InMemoryRandomAccessStream ToWindowsStream(byte[] data)
    {
        var stream = new InMemoryRandomAccessStream();
        using (var writer = stream.GetOutputStreamAt(0).AsStreamForWrite()) writer.Write(data);
        return stream;
    }

    private void OnTrackTagsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TrackViewModel.Title) or nameof(TrackViewModel.Artist) or nameof(TrackViewModel.Album))
            _ui.BeginInvoke(() => { if (sender == _music.CurrentTrack) Quietly(UpdateTrack); });
    }

    private void UpdateTimeline()
    {
        var duration = Math.Max(0, Duration);
        var position = Math.Clamp(Position, 0, duration);
        _smtc.UpdateTimelineProperties(new SystemMediaTransportControlsTimelineProperties
        {
            StartTime = TimeSpan.Zero,
            MinSeekTime = TimeSpan.Zero,
            Position = TimeSpan.FromSeconds(position),
            MaxSeekTime = TimeSpan.FromSeconds(duration),
            EndTime = TimeSpan.FromSeconds(duration),
        });
        _lastTimeline = DateTime.UtcNow;
        _lastPosition = position;
    }

    public void Dispose()
    {
        _music.PropertyChanged -= OnMusicChanged;
        _video.PropertyChanged -= OnVideoChanged;
        _vm.PropertyChanged -= OnMainChanged;
        if (_watched is not null) _watched.PropertyChanged -= OnTrackTagsChanged;
        _smtc.ButtonPressed -= OnButtonPressed;
        _smtc.PlaybackPositionChangeRequested -= OnSeekRequested;
        try
        {
            _smtc.DisplayUpdater.ClearAll();
            _smtc.DisplayUpdater.Update();
            _smtc.PlaybackStatus = MediaPlaybackStatus.Closed;
            _smtc.IsEnabled = false;
        }
        catch { /* the window is going away anyway */ }
    }
}
