using BadVault.Services;
using BadVault.Services.Audio;
using NAudio.Wave;
using Xunit;

namespace BadVault.Tests;

/// <summary>Equalizer, limiter, loudness measuring and levelling, with generated sine waves.</summary>
public class SoundTests
{
    private const int Rate = 48000;

    private static float[] Sine(double frequency, double amplitude, double seconds, int rate = Rate)
    {
        var s = new float[(int)(seconds * rate) * 2];
        for (int i = 0; i < s.Length / 2; i++) s[2 * i] = s[2 * i + 1] = (float)(amplitude * Math.Sin(2 * Math.PI * frequency * i / rate));
        return s;
    }

    private static double PeakDb(ReadOnlySpan<float> s)
    {
        float peak = 0;
        foreach (var v in s) peak = Math.Max(peak, Math.Abs(v));
        return 20 * Math.Log10(peak);
    }

    /// <summary>How much the EQ changes a steady tone, in dB (after it settled).</summary>
    private static double Response(Equalizer eq, double frequency)
    {
        var s = Sine(frequency, 0.25, 1, eq.SampleRate);
        eq.Process(s);
        return PeakDb(s.AsSpan(s.Length / 2)) - 20 * Math.Log10(0.25);
    }

    private static double[] OneBand(int band, double gain)
    {
        var g = new double[Equalizer.BandCount];
        g[band] = gain;
        return g;
    }

    private static WaveStream Stream(float[] samples)
    {
        var bytes = new byte[samples.Length * 4];
        Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length);
        return new RawSourceWaveStream(bytes, 0, bytes.Length, WaveFormat.CreateIeeeFloatWaveFormat(Rate, 2));
    }

    private static void Near(double expected, double actual, double tolerance) => Assert.InRange(actual, expected - tolerance, expected + tolerance);

    // ------------------------------------------------------------------ equalizer

    [Theory]
    [InlineData(44100)]
    [InlineData(48000)]
    [InlineData(96000)]
    public void A_cut_lands_on_its_own_frequency_and_leaves_distant_ones_alone(int rate)
    {
        var eq = new Equalizer { SampleRate = rate };
        eq.SetGains(OneBand(5, -6)); // 1 kHz
        Near(-6, Response(eq, 1000), 0.1);
        Near(0, Response(eq, 62), 0.1);
        Near(0, Response(eq, 12000), 0.15);
    }

    [Fact]
    public void A_boost_is_relative_the_rest_is_turned_down_to_make_room()
    {
        var eq = new Equalizer();
        eq.SetGains(OneBand(5, 6));
        Near(0, Response(eq, 1000), 0.1);
        Near(-6, Response(eq, 62), 0.1);
    }

    [Fact]
    public void Flat_and_off_leave_every_sample_untouched()
    {
        var eq = new Equalizer();
        eq.SetGains(OneBand(3, 9));
        Response(eq, 1000);
        eq.SetGains(null);
        Response(eq, 1000); // gliding back
        Assert.False(eq.IsActive);
        var s = Sine(440, 0.3, 0.1);
        var before = s.ToArray();
        eq.Process(s);
        Assert.Equal(before, s);
    }

    [Fact]
    public void Switching_presets_glides_instead_of_clicking()
    {
        var eq = new Equalizer();
        var s = Sine(100, 0.25, 0.4);
        eq.Process(s.AsSpan(0, s.Length / 2));
        eq.SetGains(OneBand(2, 12));
        eq.Process(s.AsSpan(s.Length / 2));
        float biggest = 0;
        for (int i = 2; i < s.Length; i += 2) biggest = Math.Max(biggest, Math.Abs(s[i] - s[i - 2]));
        // The sine itself moves 0.0033 per sample; a jump of 12 dB would be many times that.
        Assert.True(biggest < 0.02, $"jumped by {biggest}");
    }

    [Fact]
    public void Bands_above_what_the_rate_can_carry_do_nothing()
    {
        var eq = new Equalizer { SampleRate = 22050 };
        eq.SetGains(OneBand(9, -12));
        Near(0, Response(eq, 5000), 0.05);
    }

    [Fact]
    public void Every_built_in_preset_has_ten_sensible_bands()
        => Assert.All(EqPreset.BuiltIn, p => { Assert.Equal(Equalizer.BandCount, p.Gains.Length); Assert.All(p.Gains, g => Assert.InRange(g, -12, 12)); });

    // ------------------------------------------------------------------ limiter

    [Fact]
    public void The_limiter_holds_the_ceiling_and_leaves_quiet_sound_alone()
    {
        var loud = Sine(100, 2, 0.5);
        new Limiter().Process(loud, Rate);
        Assert.All(loud, v => Assert.InRange(v, -Limiter.Ceiling - 1e-5f, Limiter.Ceiling + 1e-5f));
        var quiet = Sine(100, 0.9, 0.1);
        var before = quiet.ToArray();
        new Limiter().Process(quiet, Rate);
        Assert.Equal(before, quiet);
    }

    // ------------------------------------------------------------------ loudness

    [Theory]
    [InlineData(48000)]
    [InlineData(44100)]
    public void A_reference_tone_measures_what_the_standard_says(int rate)
    {
        // EBU Tech 3341, test 1: a stereo 1 kHz sine at -23 dBFS is -23 LUFS (±0.1).
        var m = new LoudnessMeter(rate);
        m.Add(Sine(1000, Math.Pow(10, -23 / 20.0), 5, rate));
        Near(-23, m.Integrated(), 0.1);
        Near(5, m.Seconds, 0.001);
    }

    [Fact]
    public void Long_quiet_parts_dont_drag_the_loudness_down()
    {
        // EBU Tech 3341, test 3: 10 s at -36, 60 s at -23, 10 s at -36 is still -23.
        var m = new LoudnessMeter(Rate);
        foreach (var (db, s) in new[] { (-36, 10), (-23, 60), (-36, 10) }) m.Add(Sine(1000, Math.Pow(10, db / 20.0), s));
        Near(-23, m.Integrated(), 0.1);
    }

    [Fact]
    public void Silence_and_very_short_sounds_are_handled()
    {
        var silent = new LoudnessMeter(Rate);
        silent.Add(new float[Rate * 2]);
        Assert.Equal(LoudnessMath.Silence, silent.Integrated());
        Assert.Equal(0, LoudnessMath.GainDb(silent.Integrated(), 0));
        var blip = new LoudnessMeter(Rate);
        blip.Add(Sine(1000, 0.5, 0.15));
        Near(-6, blip.Integrated(), 0.5);
    }

    [Fact]
    public void Loud_tracks_come_down_and_quiet_ones_go_up_as_far_as_their_peaks_allow()
    {
        Near(-7, LoudnessMath.GainDb(-9, 1), 0.001);
        Near(4, LoudnessMath.GainDb(-20, 0.1), 0.001);
        Near(6.02, LoudnessMath.GainDb(-30, 0.5), 0.01); // wants 12, has 6 dB of room
        Near(0, LoudnessMath.GainDb(-20, 1.1), 0.001);
    }

    [Fact]
    public void Album_mode_gives_the_whole_album_one_gain()
    {
        var loud = new LoudnessInfo(-8, 1, 200);
        var quiet = new LoudnessInfo(-20, 0.5, 200);
        LoudnessInfo[] album = [loud, quiet];
        double a = LoudnessMath.GainDb(Levelling.Album, loud, album), b = LoudnessMath.GainDb(Levelling.Album, quiet, album);
        Assert.Equal(a, b);
        Near(-5.25, a, 0.1);
        Assert.Equal(LoudnessMath.GainDb(Levelling.Track, quiet, null), LoudnessMath.GainDb(Levelling.Album, quiet, null)); // not all measured yet
        Near(-6, LoudnessMath.GainDb(Levelling.Album, loud with { AlbumLufs = -10 }, album), 0.001); // tags win
        Assert.Equal(0, LoudnessMath.GainDb(Levelling.Off, loud, album));
    }

    // ------------------------------------------------------------------ in the chain

    [Fact]
    public void Each_track_keeps_its_own_level_across_a_gapless_join()
    {
        var chain = new PlaybackChain();
        var flat = Enumerable.Repeat(0.4f, Rate / 10 * 2).ToArray();
        chain.Play(Stream(flat), "a", -6.0206);
        chain.QueueNext(Stream(flat), "b");
        var got = new float[flat.Length * 2];
        chain.Read(got);
        Assert.All(got[..flat.Length], v => Assert.Equal(0.2f, v, 4));
        Assert.All(got[flat.Length..], v => Assert.Equal(0.4f, v, 4));
    }

    [Fact]
    public void A_level_found_while_playing_glides_in()
    {
        var chain = new PlaybackChain();
        chain.Play(Stream(Enumerable.Repeat(0.4f, Rate * 4).ToArray()), "a");
        var got = new float[Rate];
        chain.Read(got); // half a second heard
        chain.SetLevel("a", -6.0206);
        chain.Read(got);
        Near(0.4, got[0], 0.001);
        Near(0.3, got[^1], 0.001); // half way after half a second
        chain.Read(got);
        Near(0.2, got[^1], 0.001);
    }

    [Fact]
    public void Boosting_everything_never_passes_full_scale()
    {
        var chain = new PlaybackChain();
        chain.SetEqualizer(Enumerable.Repeat(12.0, 10).ToArray());
        chain.Play(Stream(Sine(60, 0.9, 1)), "a", 12);
        var got = new float[Rate * 2];
        chain.Read(got);
        Assert.All(got, v => Assert.InRange(v, -1f, 1f));
    }

    // ------------------------------------------------------------------ the cache

    [Fact]
    public void Measured_tracks_are_remembered_until_the_file_changes_and_failures_are_not_retried()
    {
        string dir = Directory.CreateTempSubdirectory("bv-loud").FullName;
        try
        {
            string cache = Path.Combine(dir, "loudness.json"), song = Path.Combine(dir, "a.mp3"), broken = Path.Combine(dir, "b.mp3");
            File.WriteAllText(song, "one");
            File.WriteAllText(broken, "x");
            var info = new LoudnessInfo(-12, 0.9, 180, -11);
            int calls = 0;
            var done = new CountdownEvent(2);
            var lib = new LoudnessLibrary(cache, p => { Interlocked.Increment(ref calls); return p == broken ? throw new IOException() : info; });
            lib.Measured += _ => done.Signal();
            lib.Want([broken, song]);
            Assert.True(done.Wait(5000));
            Assert.Equal(info, lib.Find(song));
            Assert.True(lib.HasFailed(broken));
            Assert.Null(lib.Find(broken));
            Assert.Equal(2, calls);

            var again = new LoudnessLibrary(cache, _ => throw new InvalidOperationException("should be cached"));
            Assert.Equal(info, again.Find(song));
            File.WriteAllText(song, "changed");
            Assert.Null(again.Find(song));
            File.WriteAllText(cache, "{ not json");
            Assert.Null(new LoudnessLibrary(cache, _ => null).Find(song));
        }
        finally { Directory.Delete(dir, true); }
    }
}
