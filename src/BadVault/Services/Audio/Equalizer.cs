namespace BadVault.Services.Audio;

/// <summary>A second-order filter for interleaved stereo (transposed direct form II).</summary>
public sealed class StereoBiquad
{
    private double _b0 = 1, _b1, _b2, _a1, _a2;
    private double _l1, _l2, _r1, _r2;

    public void Set(double b0, double b1, double b2, double a0, double a1, double a2)
        => (_b0, _b1, _b2, _a1, _a2) = (b0 / a0, b1 / a0, b2 / a0, a1 / a0, a2 / a0);

    /// <summary>Boost or cut around a frequency (the Audio EQ Cookbook's peaking filter).</summary>
    public void SetPeaking(double rate, double frequency, double q, double gainDb)
    {
        double a = Math.Pow(10, gainDb / 40), w = 2 * Math.PI * frequency / rate;
        double alpha = Math.Sin(w) / (2 * q), cos = Math.Cos(w);
        Set(1 + alpha * a, -2 * cos, 1 - alpha * a, 1 + alpha / a, -2 * cos, 1 - alpha / a);
    }

    public void Reset() => _l1 = _l2 = _r1 = _r2 = 0;

    public void Process(ref double left, ref double right)
    {
        double l = _b0 * left + _l1;
        _l1 = _b1 * left - _a1 * l + _l2;
        _l2 = _b2 * left - _a2 * l;
        double r = _b0 * right + _r1;
        _r1 = _b1 * right - _a1 * r + _r2;
        _r2 = _b2 * right - _a2 * r;
        left = l;
        right = r;
    }

    /// <summary>Let a decayed tail be exactly zero: endlessly tiny numbers are slow to compute with.</summary>
    public void FlushTail()
    {
        if (Math.Abs(_l1) + Math.Abs(_l2) + Math.Abs(_r1) + Math.Abs(_r2) < 1e-15) Reset();
    }
}

/// <summary>
/// The 10-band equalizer. Gains glide to their new values (about 10 dB in 25 ms), so dragging a slider or
/// switching presets doesn't click. Boosts come with the same amount of headroom: the whole signal is turned
/// down by the biggest boost, so the EQ shapes the sound instead of overloading it.
/// Used inside <see cref="PlaybackChain"/>'s lock.
/// </summary>
public sealed class Equalizer
{
    public const int BandCount = 10;
    public const double MaxGainDb = 12;
    public static readonly double[] Frequencies = [31, 62, 125, 250, 500, 1000, 2000, 4000, 8000, 16000];

    private const double Q = 1.41;           // one octave per band
    private const int StepFrames = 64;       // how often gliding gains move
    private const double StepDb = 0.5;

    private readonly StereoBiquad[] _filters = Enumerable.Range(0, BandCount).Select(_ => new StereoBiquad()).ToArray();
    private readonly double[] _gains = new double[BandCount];
    private readonly double[] _targets = new double[BandCount];
    private double _headroomDb, _headroomTarget, _preamp = 1;
    private bool _gliding;
    private int _rate = 48000;

    public int SampleRate
    {
        get => _rate;
        set
        {
            if (value <= 0 || value == _rate) return;
            _rate = value;
            for (int b = 0; b < BandCount; b++) { _filters[b].Reset(); Tune(b); }
        }
    }

    /// <summary>False when flat: the audio then passes through untouched.</summary>
    public bool IsActive { get; private set; }

    /// <summary>New band gains in dB (null: off, the same as flat).</summary>
    public void SetGains(IReadOnlyList<double>? gains)
    {
        double max = 0;
        for (int b = 0; b < BandCount; b++)
        {
            double g = gains is not null && b < gains.Count && double.IsFinite(gains[b]) ? gains[b] : 0;
            _targets[b] = Math.Clamp(g, -MaxGainDb, MaxGainDb);
            max = Math.Max(max, _targets[b]);
        }
        _headroomTarget = -max;
        _gliding = true;
        IsActive = true; // Process turns it off again once everything has arrived at flat
    }

    public void Process(Span<float> buffer)
    {
        if (!IsActive) return;
        for (int start = 0; start < buffer.Length; start += StepFrames * 2)
        {
            if (_gliding) Glide();
            if (!IsActive) return;
            var part = buffer.Slice(start, Math.Min(StepFrames * 2, buffer.Length - start));
            for (int i = 0; i + 1 < part.Length; i += 2)
            {
                double l = part[i] * _preamp, r = part[i + 1] * _preamp;
                for (int b = 0; b < BandCount; b++)
                    if (_gains[b] != 0) _filters[b].Process(ref l, ref r);
                part[i] = (float)l;
                part[i + 1] = (float)r;
            }
        }
        foreach (var f in _filters) f.FlushTail();
    }

    private void Glide()
    {
        bool moving = false, flat = true;
        for (int b = 0; b < BandCount; b++)
        {
            if (_gains[b] != _targets[b])
            {
                _gains[b] = Toward(_gains[b], _targets[b]);
                Tune(b);
                if (_gains[b] == 0) _filters[b].Reset();
                moving |= _gains[b] != _targets[b];
            }
            flat &= _gains[b] == 0;
        }
        _headroomDb = Toward(_headroomDb, _headroomTarget);
        _preamp = Math.Pow(10, _headroomDb / 20);
        _gliding = moving || _headroomDb != _headroomTarget;
        if (!_gliding && flat && _headroomDb == 0) IsActive = false;
    }

    private static double Toward(double from, double to)
        => Math.Abs(to - from) <= StepDb ? to : from + Math.Sign(to - from) * StepDb;

    private void Tune(int band)
    {
        // A band the sample rate can't represent (16 kHz at a 22 kHz rate) does nothing.
        bool possible = Frequencies[band] < _rate * 0.45;
        _filters[band].SetPeaking(_rate, possible ? Frequencies[band] : 1000, Q, possible ? _gains[band] : 0);
    }
}

/// <summary>An equalizer preset: a name and ten gains in dB.</summary>
public sealed record EqPreset(string Name, double[] Gains)
{
    public static readonly EqPreset[] BuiltIn =
    [
        //                    31    62   125   250   500    1k    2k    4k    8k   16k
        new("Flat",         [  0,    0,    0,    0,    0,    0,    0,    0,    0,    0]),
        new("Bass boost",   [  6,    5,    4,    2,    0,    0,    0,    0,    0,    0]),
        new("Treble boost", [  0,    0,    0,    0,    0,    0,    2,    3,    5,    6]),
        new("Vocal",        [ -4,   -3,   -2,    0,    2,    4,    4,    3,    1,    0]),
        new("Rock",         [  4,    3,    2,    0,   -1,   -1,    1,    2,    3,    4]),
        new("Electronic",   [  5,    4,    1,    0,   -2,    1,    0,    1,    4,    5]),
        new("Acoustic",     [  2,    3,    2,    1,    1,    1,    2,    2,    2,    1]),
        new("Late night",   [ -8,   -6,   -4,   -1,    1,    3,    3,    1,   -2,   -4]),
    ];
}
