using System.ComponentModel;
using System.IO;
using System.Windows.Threading;
using BadVault.ViewModels;
using Windows.Media;
using Windows.Storage.Streams;

namespace BadVault.Services;

/// <summary>
/// Windows' System Media Transport Controls for the music player: media keys work while BadVault is in
/// the background, and the volume overlay / lock screen show the song, artist, artwork and a seek bar.
///
/// Mirrors <see cref="MusicViewModel"/> one way (title, state, position) and sends the buttons back. If
/// Windows refuses (very old build, no shell), <see cref="TryCreate"/> returns null and the player works as
/// before, with media keys only while focused.
/// </summary>
public sealed class MediaControls : IDisposable
{
    private readonly SystemMediaTransportControls _smtc;
    private readonly MusicViewModel _music;
    private readonly Dispatcher _ui;
    private DateTime _lastTimeline = DateTime.MinValue;
    private double _lastPosition;
    private TrackViewModel? _watched; // tags arrive in the background, so the title may change after the track starts

    private MediaControls(SystemMediaTransportControls smtc, MusicViewModel music, Dispatcher ui)
    {
        _smtc = smtc;
        _music = music;
        _ui = ui;
        _smtc.IsPlayEnabled = true;
        _smtc.IsPauseEnabled = true;
        _smtc.IsNextEnabled = true;
        _smtc.IsPreviousEnabled = true;
        _smtc.IsStopEnabled = false;
        _smtc.ButtonPressed += OnButtonPressed;
        _smtc.PlaybackPositionChangeRequested += OnSeekRequested;
        _music.PropertyChanged += OnMusicChanged;
        UpdateTrack();
        UpdateState();
    }

    /// <summary>Hook the controls to a window (its HWND). Null if this Windows can't.</summary>
    public static MediaControls? TryCreate(IntPtr hwnd, MusicViewModel music)
    {
        try
        {
            var smtc = SystemMediaTransportControlsInterop.GetForWindow(hwnd);
            return smtc is null ? null : new MediaControls(smtc, music, Dispatcher.CurrentDispatcher);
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
        _ui.BeginInvoke(() => { _music.SeekTo(to); Quietly(UpdateTimeline); });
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

    private void OnMusicChanged(object? sender, PropertyChangedEventArgs e) => Quietly(() => Mirror(e.PropertyName));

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
                double p = _music.Position;
                double expected = _lastPosition + (_music.IsPlaying ? (DateTime.UtcNow - _lastTimeline).TotalSeconds : 0);
                if (Math.Abs(p - expected) > 2 || DateTime.UtcNow - _lastTimeline > TimeSpan.FromSeconds(10)) UpdateTimeline();
                break;
        }
    }

    private void UpdateState()
    {
        _smtc.IsEnabled = _music.CurrentTrack is not null;
        _smtc.PlaybackStatus = _music.CurrentTrack is null ? MediaPlaybackStatus.Closed
                             : _music.IsPlaying ? MediaPlaybackStatus.Playing : MediaPlaybackStatus.Paused;
    }

    private void UpdateTrack()
    {
        var u = _smtc.DisplayUpdater;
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
        var duration = Math.Max(0, _music.Duration);
        var position = Math.Clamp(_music.Position, 0, duration);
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
