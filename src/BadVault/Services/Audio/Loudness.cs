namespace BadVault.Services.Audio;

public enum Levelling { Off, Track, Album }

/// <summary>
/// How loud a track is. <see cref="Lufs"/> is the integrated loudness, <see cref="Peak"/> the highest sample (1 = full
/// scale). The album values come from ReplayGain tags only; otherwise an album is worked out from its tracks.
/// </summary>
public sealed record LoudnessInfo(double Lufs, double Peak, double Seconds, double? AlbumLufs = null, double? AlbumPeak = null);

/// <summary>How much to turn a track up or down so everything plays at a similar loudness.</summary>
public static class LoudnessMath
{
    /// <summary>The loudness to aim for. Most modern music is louder than this, so it is usually turned down.</summary>
    public const double TargetLufs = -16;
    public const double MaxBoostDb = 12, MaxCutDb = 24;
    /// <summary>Anything this quiet is silence.</summary>
    public const double Silence = -70;
    /// <summary>ReplayGain tags say how far a track is from this loudness.</summary>
    public const double ReplayGainReference = -18;

    /// <summary>The gain in dB. Never boosts past the track's own peak, so levelling alone can't distort.</summary>
    public static double GainDb(double lufs, double peak)
    {
        if (!double.IsFinite(lufs) || lufs <= Silence) return 0;
        double gain = Math.Clamp(TargetLufs - lufs, -MaxCutDb, MaxBoostDb);
        if (gain > 0 && peak > 0) gain = Math.Min(gain, Math.Max(0, -20 * Math.Log10(peak)));
        return gain;
    }

    /// <summary>
    /// The gain for one track. Album mode gives every track of an album the same gain, keeping quiet songs quiet
    /// next to loud ones. <paramref name="album"/>: all its tracks (null while some aren't measured yet).
    /// </summary>
    public static double GainDb(Levelling mode, LoudnessInfo? track, IReadOnlyCollection<LoudnessInfo>? album)
    {
        if (mode == Levelling.Off || track is null) return 0;
        if (mode == Levelling.Album)
        {
            if (track.AlbumLufs is { } tagged) return GainDb(tagged, track.AlbumPeak ?? track.Peak);
            if (album is { Count: > 1 }) return GainDb(Combined(album), album.Max(t => t.Peak));
        }
        return GainDb(track.Lufs, track.Peak);
    }

    /// <summary>The loudness of several tracks played in a row (their energies averaged by length).</summary>
    public static double Combined(IEnumerable<LoudnessInfo> tracks)
    {
        double energy = 0, seconds = 0;
        foreach (var t in tracks.Where(t => t.Lufs > Silence))
        {
            energy += Math.Pow(10, t.Lufs / 10) * t.Seconds;
            seconds += t.Seconds;
        }
        return seconds > 0 ? 10 * Math.Log10(energy / seconds) : Silence;
    }
}

/// <summary>
/// Integrated loudness as in EBU R128 / ITU-R BS.1770: filter the way ears hear (K-weighting), measure 400 ms blocks,
/// ignore the silent and the much-quieter-than-average ones. Feed it interleaved stereo.
/// </summary>
public sealed class LoudnessMeter
{
    private readonly int _rate;
    private readonly StereoBiquad _shelf = new(), _highPass = new();
    private readonly List<double> _slices = new(); // mean square per 100 ms; four in a row make a block
    private readonly int _sliceFrames;
    private double _sum;
    private int _inSlice;
    private long _frames;

    public LoudnessMeter(int sampleRate)
    {
        _rate = sampleRate;
        _sliceFrames = sampleRate / 10;
        // The standard gives coefficients for 48 kHz; this is the same pair of filters for any rate.
        double k = Math.Tan(Math.PI * 1681.974450955533 / sampleRate), q = 0.7071752369554196;
        double vh = Math.Pow(10, 3.999843853973347 / 20), vb = Math.Pow(vh, 0.4996667741545416);
        _shelf.Set(vh + vb * k / q + k * k, 2 * (k * k - vh), vh - vb * k / q + k * k,
                   1 + k / q + k * k, 2 * (k * k - 1), 1 - k / q + k * k);
        k = Math.Tan(Math.PI * 38.13547087602444 / sampleRate);
        q = 0.5003270373238773;
        double a0 = 1 + k / q + k * k;
        _highPass.Set(a0, -2 * a0, a0, a0, 2 * (k * k - 1), 1 - k / q + k * k); // numerator is exactly 1, -2, 1
    }

    public double Peak { get; private set; }
    public double Seconds => (double)_frames / _rate;

    public void Add(ReadOnlySpan<float> stereo)
    {
        for (int i = 0; i + 1 < stereo.Length; i += 2)
        {
            double l = stereo[i], r = stereo[i + 1];
            Peak = Math.Max(Peak, Math.Max(Math.Abs(l), Math.Abs(r)));
            _shelf.Process(ref l, ref r);
            _highPass.Process(ref l, ref r);
            _sum += l * l + r * r;
            _frames++;
            if (++_inSlice < _sliceFrames) continue;
            _slices.Add(_sum / _sliceFrames);
            _sum = 0;
            _inSlice = 0;
        }
        _shelf.FlushTail();
        _highPass.FlushTail();
    }

    /// <summary>The result so far, in LUFS (<see cref="LoudnessMath.Silence"/> for silence).</summary>
    public double Integrated()
    {
        var blocks = new List<double>();
        for (int i = 0; i + 4 <= _slices.Count; i++) blocks.Add((_slices[i] + _slices[i + 1] + _slices[i + 2] + _slices[i + 3]) / 4);
        // Shorter than one block (a sound effect): measure what there is.
        if (blocks.Count == 0 && _frames > 0) blocks.Add((_slices.Sum() * _sliceFrames + _sum) / _frames);

        var loud = blocks.Where(b => ToLufs(b) > LoudnessMath.Silence).ToList();
        if (loud.Count == 0) return LoudnessMath.Silence;
        double gate = ToLufs(loud.Average()) - 10;
        return ToLufs(loud.Where(b => ToLufs(b) > gate).DefaultIfEmpty(loud.Average()).Average());
    }

    private static double ToLufs(double meanSquare) => meanSquare > 0 ? -0.691 + 10 * Math.Log10(meanSquare) : double.NegativeInfinity;
}

/// <summary>
/// Safety net at the end of the chain: turns peaks down the moment they would pass the ceiling, then eases back.
/// Leaves anything below the ceiling alone.
/// </summary>
public sealed class Limiter
{
    public const float Ceiling = 0.98f;
    private const double ReleaseSeconds = 0.2;
    private float _gain = 1;

    /// <summary>Still easing back from a peak.</summary>
    public bool IsWorking => _gain < 1;

    public void Process(Span<float> stereo, int sampleRate)
    {
        float release = (float)(1 - Math.Exp(-1 / (ReleaseSeconds * sampleRate)));
        for (int i = 0; i + 1 < stereo.Length; i += 2)
        {
            _gain += (1 - _gain) * release;
            if (_gain > 0.9999f) _gain = 1;
            float peak = Math.Max(Math.Abs(stereo[i]), Math.Abs(stereo[i + 1]));
            if (peak * _gain > Ceiling) _gain = Ceiling / peak;
            stereo[i] *= _gain;
            stereo[i + 1] *= _gain;
        }
    }
}
