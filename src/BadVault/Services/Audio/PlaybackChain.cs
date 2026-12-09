using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace BadVault.Services.Audio;

/// <summary>
/// The music player's sample pipeline, between the decoders and the sound card: one output format
/// (stereo float at the device's own rate), so any track can follow any other without a gap; the current track plus the
/// next one queued (gapless: when the current track runs dry, the next one carries on in the same buffer);
/// volume, mute and short gain ramps (no clicks on pause / resume / track change).
///
/// No WPF and no sound card in here, so it can be tested with generated audio. <see cref="AudioEngine"/>
/// plugs it into WASAPI. <see cref="Read"/> runs on the audio thread, everything else on the UI thread;
/// one lock keeps them apart. Events are raised on the audio thread, outside the lock.
/// </summary>
public sealed class PlaybackChain : ISampleProvider
{
    public const int Channels = 2;

    /// <summary>Output rate. Set it to the device's mix rate before handing the chain to a device (Windows' shared mode doesn't resample).</summary>
    public int SampleRate
    {
        get { lock (_gate) return _rate; }
        set
        {
            lock (_gate)
            {
                if (value <= 0 || value == _rate) return;
                var at = _current?.Position ?? TimeSpan.Zero; // measured at the old rate
                _rate = value;
                WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(value, Channels);
                // Rebuild the converters at the new rate, keeping each track's place.
                _current?.Seek(at);
                _next?.Seek(TimeSpan.Zero);
            }
        }
    }

    public WaveFormat WaveFormat { get; private set; } = WaveFormat.CreateIeeeFloatWaveFormat(48000, Channels);
    private int _rate = 48000;

    private readonly object _gate = new();
    private Track? _current;
    private Track? _next;
    private bool _ended;            // the current track ran out and nothing was queued
    private int _generation;        // bumped by every Play(): lets listeners ignore stale events

    private float _gain = 1f;       // the ramp's current value
    private float _gainTarget = 1f;
    private float _gainStep;        // per frame
    private float _volume = 1f;
    private bool _muted;

    /// <summary>The current track ran out with nothing queued. Argument: the generation it belonged to.</summary>
    public event Action<int>? Ended;

    /// <summary>The queued track took over without a gap. Arguments: generation and the new track's id.</summary>
    public event Action<int, string>? Advanced;

    /// <summary>How finished streams are disposed (decoders may want their own thread). Default: right away.</summary>
    public Action<WaveStream> DisposeStream { get; set; } = s => s.Dispose();

    // ------------------------------------------------------------------ control (UI thread)

    /// <summary>Start a new track from the beginning (the queued one is dropped). Returns its generation.</summary>
    public int Play(WaveStream stream, string id)
    {
        lock (_gate)
        {
            Retire(_current);
            Retire(_next);
            _next = null;
            _current = new Track(stream, id, this);
            _ended = false;
            return ++_generation;
        }
    }

    /// <summary>The track to continue with when the current one ends (null: none). Replaces any queued one.</summary>
    public void QueueNext(WaveStream? stream, string? id)
    {
        lock (_gate)
        {
            Retire(_next);
            _next = stream is null ? null : new Track(stream, id ?? "", this);
        }
    }

    /// <summary>Drop everything (Stop).</summary>
    public void Clear()
    {
        lock (_gate)
        {
            Retire(_current);
            Retire(_next);
            _current = _next = null;
            _ended = false;
            _generation++;
        }
    }

    public string? CurrentId { get { lock (_gate) return _current?.Id; } }
    public string? QueuedId { get { lock (_gate) return _next?.Id; } }
    public bool HasEnded { get { lock (_gate) return _ended; } }
    public int Generation { get { lock (_gate) return _generation; } }

    public TimeSpan Duration { get { lock (_gate) return _current?.Stream.TotalTime ?? TimeSpan.Zero; } }

    /// <summary>Where playback is in the current track (what has been handed to the sound card).</summary>
    public TimeSpan Position
    {
        get { lock (_gate) return _current?.Position ?? TimeSpan.Zero; }
        set
        {
            lock (_gate)
            {
                if (_current is null) return;
                var total = _current.Stream.TotalTime;
                var to = value < TimeSpan.Zero ? TimeSpan.Zero : total > TimeSpan.Zero && value > total ? total : value;
                _current.Seek(to);
                _ended = false;
            }
        }
    }

    public float Volume { get { lock (_gate) return _volume; } set { lock (_gate) _volume = Math.Clamp(value, 0f, 1f); } }
    public bool Muted { get { lock (_gate) return _muted; } set { lock (_gate) _muted = value; } }

    /// <summary>The ramp's current gain (0 = silent).</summary>
    public float Gain { get { lock (_gate) return _gain; } }

    /// <summary>Jump the gain (no ramp), e.g. to 0 before starting the sound card, then FadeTo(1).</summary>
    public void SetGain(float gain)
    {
        lock (_gate) { _gain = _gainTarget = Math.Clamp(gain, 0f, 1f); _gainStep = 0; }
    }

    /// <summary>Ramp the gain to <paramref name="target"/> over <paramref name="over"/>.</summary>
    public void FadeTo(float target, TimeSpan over)
    {
        lock (_gate)
        {
            _gainTarget = Math.Clamp(target, 0f, 1f);
            double frames = Math.Max(1, over.TotalSeconds * _rate);
            _gainStep = (float)(Math.Abs(_gainTarget - _gain) / frames);
            if (_gainStep == 0) _gain = _gainTarget;
        }
    }

    // ------------------------------------------------------------------ audio thread

    public int Read(Span<float> buffer)
    {
        int ended = -1;
        (int Generation, string Id)? advanced = null;
        lock (_gate)
        {
            int written = 0;
            while (written < buffer.Length && _current is not null && !_ended)
            {
                int n = _current.Samples.Read(buffer[written..]);
                n -= n % Channels; // whole frames only
                _current.FramesOut += n / Channels;
                written += n;
                if (n > 0) continue;

                // The current track is done: carry on with the queued one, or stop.
                if (_next is not null)
                {
                    Retire(_current);
                    _current = _next;
                    _next = null;
                    advanced = (_generation, _current.Id);
                }
                else
                {
                    _ended = true;
                    ended = _generation;
                }
            }
            buffer[written..].Clear(); // keep the sound card fed with silence
            ApplyGain(buffer);
        }
        if (advanced is { } a) Advanced?.Invoke(a.Generation, a.Id);
        if (ended >= 0) Ended?.Invoke(ended);
        return buffer.Length;
    }

    private void ApplyGain(Span<float> buffer)
    {
        float level = _muted ? 0f : _volume;
        for (int i = 0; i < buffer.Length; i += Channels)
        {
            if (_gain != _gainTarget)
            {
                _gain = _gain < _gainTarget ? Math.Min(_gainTarget, _gain + _gainStep) : Math.Max(_gainTarget, _gain - _gainStep);
            }
            float g = _gain * level;
            for (int c = 0; c < Channels && i + c < buffer.Length; c++) buffer[i + c] *= g;
        }
    }

    private void Retire(Track? track)
    {
        if (track is not null) DisposeStream(track.Stream);
    }

    /// <summary>One decoded track, converted to the chain's format.</summary>
    private sealed class Track
    {
        public readonly WaveStream Stream;
        public readonly string Id;
        public ISampleProvider Samples = null!;
        public long FramesOut;
        private readonly PlaybackChain _chain;
        private TimeSpan _start;

        public Track(WaveStream stream, string id, PlaybackChain chain)
        {
            Stream = stream;
            Id = id;
            _chain = chain;
            Build();
        }

        public TimeSpan Position => _start + TimeSpan.FromSeconds((double)FramesOut / _chain._rate);

        public void Seek(TimeSpan to)
        {
            Stream.CurrentTime = to;
            _start = to;
            FramesOut = 0;
            Build(); // a fresh resampler: nothing from before the seek leaks out
        }

        private void Build()
        {
            ISampleProvider s = Stream.ToSampleProvider();
            if (s.WaveFormat.Channels == 1) s = new MonoToStereoSampleProvider(s);
            else if (s.WaveFormat.Channels > 2) s = new FrontPair(s);
            if (s.WaveFormat.SampleRate != _chain._rate) s = new WdlResamplingSampleProvider(s, _chain._rate);
            Samples = s;
        }
    }

    /// <summary>Multichannel (5.1 …) to stereo: keeps front left and right.</summary>
    private sealed class FrontPair(ISampleProvider source) : ISampleProvider
    {
        private float[] _wide = [];
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 2);

        public int Read(Span<float> buffer)
        {
            int ch = source.WaveFormat.Channels, frames = buffer.Length / 2;
            if (_wide.Length < frames * ch) _wide = new float[frames * ch];
            int got = source.Read(_wide.AsSpan(0, frames * ch)) / ch;
            for (int f = 0; f < got; f++) { buffer[2 * f] = _wide[f * ch]; buffer[2 * f + 1] = _wide[f * ch + 1]; }
            return got * 2;
        }
    }
}
