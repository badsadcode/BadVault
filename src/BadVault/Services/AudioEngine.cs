using System.Windows.Threading;
using BadVault.Services.Audio;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace BadVault.Services;

/// <summary>
/// The music player's engine: NAudio decoders → <see cref="PlaybackChain"/> (gapless, fades, volume) →
/// WASAPI on the default output device. Windows itself moves the stream when the default device changes
/// (headphones plugged in, Bluetooth connecting): "default device stream routing".
///
/// Decoding is Windows' own Media Foundation (mp3, aac/m4a, wma, flac, wav, and ogg/opus when Windows has
/// the Web Media Extensions), so format support is what it always was.
///
/// Use from the UI thread; events are raised on it too. The sound card is only opened on the first Play,
/// so machines without one (CI) never notice the player.
/// </summary>
public sealed class AudioEngine : IDisposable
{
    private static readonly TimeSpan FadeIn = TimeSpan.FromMilliseconds(25);
    private static readonly TimeSpan FadeOut = TimeSpan.FromMilliseconds(60);

    private readonly PlaybackChain _chain = new();
    private readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
    private readonly DispatcherTimer _pauseTimer;
    private WasapiPlayer? _out;
    private Task<bool>? _opening;
    private bool _wantPlaying;
    private int _generation;

    /// <summary>The track ran out and nothing was queued.</summary>
    public event Action? Ended;
    /// <summary>The queued track took over without a gap (argument: its path).</summary>
    public event Action<string>? Advanced;
    public event Action<string>? Failed;
    public event Action? Opened;

    public AudioEngine()
    {
        // Media Foundation readers are COM objects made on a pool thread; dispose them on one too.
        _chain.DisposeStream = s => ThreadPool.QueueUserWorkItem(_ => { try { s.Dispose(); } catch { } });
        _chain.Ended += gen => _ui.BeginInvoke(() => { if (gen == _generation) Ended?.Invoke(); });
        _chain.Advanced += (gen, path) => _ui.BeginInvoke(() => { if (gen == _generation) Advanced?.Invoke(path); });

        // Pause = fade out, then stop the sound card (an idle stream would keep Windows awake).
        _pauseTimer = new DispatcherTimer { Interval = FadeOut + TimeSpan.FromMilliseconds(40) };
        _pauseTimer.Tick += (_, _) => { _pauseTimer.Stop(); if (!_wantPlaying) _out?.Pause(); };
    }

    // ------------------------------------------------------------------ tracks

    /// <summary>Load a track (from the start). False if it can't be read; Failed says why.
    /// <paramref name="levelDb"/>: loudness levelling for this track.</summary>
    public bool Open(string path, double levelDb = 0)
    {
        var stream = OpenStream(path, out string? error);
        if (stream is null) { _chain.Clear(); _generation = _chain.Generation; Failed?.Invoke(error ?? "Unknown error"); return false; }
        _generation = _chain.Play(stream, path, levelDb);
        _ui.BeginInvoke(() => Opened?.Invoke());
        return true;
    }

    /// <summary>What to play when the current track ends, gaplessly (null: nothing, Ended fires instead).</summary>
    public void QueueNext(string? path, double levelDb = 0)
    {
        if (path is null) { _chain.QueueNext(null, null); return; }
        var stream = OpenStream(path, out _);
        _chain.QueueNext(stream, stream is null ? null : path, levelDb); // unreadable: Ended, then the player reports it
    }

    /// <summary>Media Foundation reader, made on a pool (MTA) thread: one made on the UI thread can't be read from the audio thread.</summary>
    private static WaveStream? OpenStream(string path, out string? error)
    {
        try
        {
            error = null;
            return Task.Run(() => new MediaFoundationReader(path, new MediaFoundationReader.MediaFoundationReaderSettings
            {
                RequestFloatOutput = true,
                RepositionInRead = true, // a seek from the UI thread happens on the audio thread
            })).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return null;
        }
    }

    // ------------------------------------------------------------------ transport

    public void Play()
    {
        _wantPlaying = true;
        _pauseTimer.Stop();
        _ = StartAsync();
    }

    private async Task StartAsync()
    {
        if (_out is null)
        {
            _opening ??= OpenOutputAsync();
            bool ok = await _opening;
            _opening = null;
            if (!ok) { _wantPlaying = false; return; }
        }
        if (!_wantPlaying || _out is null) return; // paused again while the device was opening
        if (_out.PlaybackState != PlaybackState.Playing)
        {
            _chain.SetGain(0);
            try { _out.Play(); }
            catch (Exception ex) { DropOutput(); _wantPlaying = false; Failed?.Invoke("Couldn't start the sound device: " + ex.Message); return; }
        }
        _chain.FadeTo(1, FadeIn);
    }

    public void Pause()
    {
        _wantPlaying = false;
        _chain.FadeTo(0, FadeOut);
        _pauseTimer.Stop();
        _pauseTimer.Start();
    }

    public void Stop()
    {
        _wantPlaying = false;
        _pauseTimer.Stop();
        DropOutput();
        _chain.Clear();
        _generation = _chain.Generation;
    }

    /// <summary>A track's loudness became known (or the mode changed): adjust it, gently if it is playing.</summary>
    public void SetLevel(string path, double levelDb) => _chain.SetLevel(path, levelDb);

    /// <summary>Equalizer band gains in dB (null: off).</summary>
    public void SetEqualizer(IReadOnlyList<double>? gains) => _chain.SetEqualizer(gains);

    public double Volume
    {
        get => _chain.Volume;
        set => _chain.Volume = (float)Math.Clamp(value, 0, 1);
    }

    public bool IsMuted
    {
        get => _chain.Muted;
        set => _chain.Muted = value;
    }

    public double PositionSeconds
    {
        get => _chain.Position.TotalSeconds;
        set => _chain.Position = TimeSpan.FromSeconds(Math.Max(0, value));
    }

    public double DurationSeconds => _chain.Duration.TotalSeconds;

    // ------------------------------------------------------------------ the sound card

    /// <summary>Open the default output device (shared mode, following the default), at its own mix rate.</summary>
    private async Task<bool> OpenOutputAsync()
    {
        WasapiPlayer? player = null;
        try
        {
            player = await new WasapiPlayerBuilder()
                .WithSharedMode()
                .WithDefaultDeviceStreamRouting()
                .WithCategory(AudioStreamCategory.Media)
                .WithLatency(100)
                .BuildAsync();
            _chain.SampleRate = player.DeviceMixFormat.SampleRate;
            player.PlaybackStopped += OnPlaybackStopped;
            player.Init(new NAudio.Wave.SampleProviders.SampleToWaveProvider(_chain));
            _out = player;
            return true;
        }
        catch (Exception ex)
        {
            try { player?.Dispose(); } catch { }
            Failed?.Invoke("No sound device to play on: " + ex.Message);
            return false;
        }
    }

    private void DropOutput()
    {
        var old = _out;
        _out = null;
        if (old is null) return;
        old.PlaybackStopped -= OnPlaybackStopped;
        try { old.Stop(); } catch { }
        try { old.Dispose(); } catch { }
    }

    /// <summary>The device failed mid-song (driver reset, all devices gone): try again shortly.</summary>
    private void OnPlaybackStopped(object? sender, StoppedEventArgs e) => _ui.BeginInvoke(() =>
    {
        if (sender != _out || e.Exception is null) return;
        DropOutput();
        if (!_wantPlaying) return;
        var retry = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        retry.Tick += (_, _) => { retry.Stop(); if (_wantPlaying && _out is null) Play(); };
        retry.Start();
    });

    public void Dispose() => Stop();
}
