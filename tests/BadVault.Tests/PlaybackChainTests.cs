using BadVault.Services.Audio;
using NAudio.Wave;
using Xunit;

namespace BadVault.Tests;

/// <summary>The music pipeline with generated "tracks" (constant levels, so every sample says where it came from).</summary>
public class PlaybackChainTests
{
    private const int Rate = 48000;

    /// <summary>A track that holds <paramref name="level"/> for <paramref name="seconds"/>.</summary>
    private static WaveStream Tone(float level, double seconds, int rate = Rate, int channels = 2)
        => Segments(rate, channels, (level, seconds));

    private static WaveStream Segments(int rate, int channels, params (float Level, double Seconds)[] parts)
    {
        var samples = new List<float>();
        foreach (var (level, seconds) in parts)
            for (long i = 0, n = (long)(seconds * rate) * channels; i < n; i++) samples.Add(level);
        var bytes = new byte[samples.Count * 4];
        Buffer.BlockCopy(samples.ToArray(), 0, bytes, 0, bytes.Length);
        return new RawSourceWaveStream(bytes, 0, bytes.Length, WaveFormat.CreateIeeeFloatWaveFormat(rate, channels));
    }

    private static float[] Pull(PlaybackChain chain, double seconds)
    {
        var buffer = new float[(int)(seconds * chain.SampleRate) * PlaybackChain.Channels];
        Assert.Equal(buffer.Length, chain.Read(buffer));
        return buffer;
    }

    [Fact]
    public void Plays_the_track_and_counts_the_position()
    {
        var chain = new PlaybackChain();
        chain.Play(Tone(0.5f, 1), "a");
        var got = Pull(chain, 0.25);
        Assert.All(got, s => Assert.Equal(0.5f, s, 4));
        Assert.Equal(0.25, chain.Position.TotalSeconds, 3);
        Assert.Equal(1.0, chain.Duration.TotalSeconds, 3);
    }

    [Fact]
    public void The_queued_track_follows_without_a_gap()
    {
        var chain = new PlaybackChain();
        var advanced = new List<string>();
        int ended = 0;
        chain.Advanced += (_, id) => advanced.Add(id);
        chain.Ended += _ => ended++;
        chain.Play(Tone(0.5f, 0.1), "a");
        chain.QueueNext(Tone(0.25f, 1), "b");

        var got = Pull(chain, 0.2); // straddles the join
        int join = (int)(0.1 * Rate) * 2;
        Assert.All(got[..join], s => Assert.Equal(0.5f, s, 4));
        Assert.All(got[join..], s => Assert.Equal(0.25f, s, 4)); // not one silent sample in between
        Assert.Equal(["b"], advanced);
        Assert.Equal(0, ended);
        Assert.Equal("b", chain.CurrentId);
        Assert.Equal(0.1, chain.Position.TotalSeconds, 3); // the position restarts with the new track
    }

    [Fact]
    public void With_nothing_queued_the_end_is_reported_once_and_silence_follows()
    {
        var chain = new PlaybackChain();
        int ended = 0;
        chain.Ended += _ => ended++;
        chain.Play(Tone(0.5f, 0.05), "a");
        var got = Pull(chain, 0.1);
        Assert.All(got[(int)(0.05 * Rate * 2)..], s => Assert.Equal(0f, s));
        Pull(chain, 0.1);
        Assert.Equal(1, ended);
        Assert.True(chain.HasEnded);
    }

    [Fact]
    public void Ended_carries_the_generation_so_a_newer_track_can_ignore_it()
    {
        var chain = new PlaybackChain();
        int gen = -1;
        chain.Ended += g => gen = g;
        int first = chain.Play(Tone(0.5f, 0.01), "a");
        Pull(chain, 0.05);
        int second = chain.Play(Tone(0.5f, 1), "b");
        Assert.Equal(first, gen);
        Assert.NotEqual(first, second);
    }

    [Fact]
    public void Mono_and_other_sample_rates_come_out_as_stereo_at_the_chain_rate()
    {
        var chain = new PlaybackChain();
        chain.Play(Tone(0.5f, 1, rate: 44100, channels: 1), "mono");
        var got = Pull(chain, 0.5);
        // After the resampler settles, both channels carry the tone.
        var middle = got[(Rate / 10 * 2)..(Rate / 5 * 2)];
        Assert.All(middle, s => Assert.Equal(0.5f, s, 2));
        Assert.Equal(0.5, chain.Position.TotalSeconds, 2);
    }

    [Fact]
    public void Volume_mute_and_fades_shape_the_level()
    {
        var chain = new PlaybackChain();
        chain.Play(Tone(1f, 2), "a");
        chain.Volume = 0.5f;
        Assert.All(Pull(chain, 0.01), s => Assert.Equal(0.5f, s, 4));

        chain.Muted = true;
        Assert.All(Pull(chain, 0.01), s => Assert.Equal(0f, s));
        chain.Muted = false;

        chain.SetGain(0);
        chain.FadeTo(1, TimeSpan.FromMilliseconds(10));
        var fade = Pull(chain, 0.02);
        Assert.True(fade[0] < 0.01f, "starts silent");
        Assert.True(fade[Rate / 200 * 2] is > 0.2f and < 0.3f, "halfway at 5 ms");
        Assert.Equal(0.5f, fade[^1], 4); // full (volume 0.5) after 10 ms
        for (int i = 2; i < fade.Length; i += 2) Assert.True(fade[i] >= fade[i - 2], "never steps back");
    }

    [Fact]
    public void Seeking_jumps_to_that_part_of_the_track()
    {
        var chain = new PlaybackChain();
        chain.Play(Segments(Rate, 2, (0.1f, 1), (0.9f, 1)), "a");
        chain.Position = TimeSpan.FromSeconds(1.5);
        Assert.All(Pull(chain, 0.1), s => Assert.Equal(0.9f, s, 4));
        Assert.Equal(1.6, chain.Position.TotalSeconds, 3);
    }

    [Fact]
    public void Changing_the_rate_keeps_the_place()
    {
        var chain = new PlaybackChain();
        chain.Play(Segments(Rate, 2, (0.1f, 1), (0.9f, 1)), "a");
        Pull(chain, 1.2);
        chain.SampleRate = 44100;
        Assert.Equal(1.2, chain.Position.TotalSeconds, 2);
        Assert.Equal(44100, chain.WaveFormat.SampleRate);
        var got = Pull(chain, 0.3);
        Assert.Equal(0.9f, got[got.Length / 2], 2);
    }

    [Fact]
    public void Clear_drops_both_tracks_and_disposes_them()
    {
        var disposed = 0;
        var chain = new PlaybackChain { DisposeStream = s => { disposed++; s.Dispose(); } };
        chain.Play(Tone(0.5f, 1), "a");
        chain.QueueNext(Tone(0.5f, 1), "b");
        chain.Clear();
        Assert.Equal(2, disposed);
        Assert.Null(chain.CurrentId);
        Assert.All(Pull(chain, 0.01), s => Assert.Equal(0f, s));
    }
}
