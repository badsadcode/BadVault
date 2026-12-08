using System.Windows.Media;

namespace BadVault.Services;

/// <summary>
/// Thin wrapper around WPF's MediaPlayer (Windows Media Foundation under the hood),
/// so mp3, wav, wma, m4a/aac and flac all work with zero extra dependencies.
/// Must be used from the UI thread.
/// </summary>
public sealed class AudioEngine
{
    private readonly MediaPlayer _player = new();

    public event Action? Ended;
    public event Action<string>? Failed;
    public event Action? Opened;

    public AudioEngine()
    {
        _player.MediaEnded += (_, _) => Ended?.Invoke();
        _player.MediaFailed += (_, e) => Failed?.Invoke(e.ErrorException?.Message ?? "Unknown error");
        _player.MediaOpened += (_, _) => Opened?.Invoke();
    }

    public void Open(string path)
    {
        _player.Open(new Uri(path, UriKind.Absolute));
    }

    public void Play() => _player.Play();
    public void Pause() => _player.Pause();
    public void Stop() => _player.Stop();

    public double Volume
    {
        get => _player.Volume;
        set => _player.Volume = Math.Clamp(value, 0, 1);
    }

    public bool IsMuted
    {
        get => _player.IsMuted;
        set => _player.IsMuted = value;
    }

    public double PositionSeconds
    {
        get => _player.Position.TotalSeconds;
        set => _player.Position = TimeSpan.FromSeconds(Math.Max(0, value));
    }

    public double DurationSeconds =>
        _player.NaturalDuration.HasTimeSpan ? _player.NaturalDuration.TimeSpan.TotalSeconds : 0;
}
