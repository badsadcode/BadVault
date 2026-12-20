using System.Runtime.InteropServices;
using BadVault.Services.Audio;
using NAudio.Wave;
using Xunit;

namespace BadVault.Tests;

/// <summary>
/// Ogg Vorbis and Opus. The samples are 2.5 seconds of two rising and falling tones made with ffmpeg, so the right sound
/// at any moment is known:  left 0.5 sin(2π(200 + 900t)t), right 0.4 sin(2π(3000 − 700t)t). mono.opus has both mixed.
/// </summary>
public sealed class OggAudioTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("bv-ogg").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private static string Sample(string name) => Path.Combine(AppContext.BaseDirectory, "Samples", name);

    private static WaveStream Open(string path) => OggAudio.Open(path) ?? throw new Xunit.Sdk.XunitException("not recognised");

    private static float[] Read(WaveStream s, int frames = int.MaxValue)
    {
        var all = new List<float>();
        var buffer = new float[1000 * s.WaveFormat.Channels];
        while (all.Count < (long)frames * s.WaveFormat.Channels)
        {
            int n = s.Read(MemoryMarshal.AsBytes(buffer.AsSpan())) / sizeof(float);
            if (n == 0) break;
            all.AddRange(buffer.AsSpan(0, n));
        }
        return all.Take((int)Math.Min(int.MaxValue, (long)frames * s.WaveFormat.Channels)).ToArray();
    }

    /// <summary>1: the same sound, 0: nothing to do with each other.</summary>
    private static double Likeness(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        double ab = 0, aa = 0, bb = 0;
        for (int i = 0; i < Math.Min(a.Length, b.Length); i++) { ab += a[i] * b[i]; aa += a[i] * a[i]; bb += b[i] * b[i]; }
        return ab / Math.Sqrt(aa * bb);
    }

    private static float[] Expected(double from, int frames, int rate) => Enumerable.Range(0, frames).SelectMany(i =>
    {
        double t = from + (double)i / rate;
        return new[] { (float)(0.5 * Math.Sin(2 * Math.PI * (200 + 900 * t) * t)), (float)(0.4 * Math.Sin(2 * Math.PI * (3000 - 700 * t) * t)) };
    }).ToArray();

    [Theory]
    [InlineData("sweep.ogg", 44100, 2)]
    [InlineData("sweep.opus", 48000, 2)]
    [InlineData("mono.opus", 48000, 1)]
    public void Plays_to_the_exact_end(string name, int rate, int channels)
    {
        using var s = Open(Sample(name));
        Assert.Equal((rate, channels), (s.WaveFormat.SampleRate, s.WaveFormat.Channels));
        Assert.Equal(2.5, s.TotalTime.TotalSeconds, 6);
        Assert.Equal((int)(2.5 * rate) * channels, Read(s).Length); // not a sample more or less: gapless needs that
        Assert.Equal(s.Length, s.Position);
        Assert.Empty(Read(s));
    }

    [Theory]
    [InlineData("sweep.ogg")]
    [InlineData("sweep.opus")]
    public void Every_place_sounds_as_it_should(string name)
    {
        using var s = Open(Sample(name));
        int rate = s.WaveFormat.SampleRate;
        var whole = Read(s);
        Assert.True(Likeness(whole, Expected(0, whole.Length / 2, rate)) > 0.98);
        foreach (double at in new[] { 1.3, 0, 2.4, 0.001, 0.5, 2.4999, 0.02, 1.7 })
        {
            s.CurrentTime = TimeSpan.FromSeconds(at);
            int frame = (int)(s.Position / s.BlockAlign), frames = Math.Min(4000, whole.Length / 2 - frame);
            var part = Read(s, frames);
            Assert.Equal(frames * 2, part.Length);
            Assert.True(Likeness(part, whole.AsSpan(frame * 2)) > 0.99, $"{name} at {at}: {Likeness(part, whole.AsSpan(frame * 2))}");
        }
        s.CurrentTime = TimeSpan.FromSeconds(9); // past the end
        Assert.Empty(Read(s));
        s.Position = 0;
        Assert.Equal(whole.Length, Read(s).Length);
    }

    [Theory]
    [InlineData("sweep.ogg")]
    [InlineData("sweep.opus")]
    public void Damaged_files_end_instead_of_hanging_or_crashing(string name)
    {
        var good = File.ReadAllBytes(Sample(name));
        var random = new Random(4);
        for (int i = 0; i < 120; i++)
        {
            var bytes = good.ToArray();
            if (i % 3 == 0) bytes = bytes[..random.Next(bytes.Length)]; // cut off
            else for (int k = 0; k < (i % 3 == 1 ? 1 : 50); k++) bytes[random.Next(bytes.Length)] = (byte)random.Next(256);
            string file = Path.Combine(_dir, i + Path.GetExtension(name));
            File.WriteAllBytes(file, bytes);
            WaveStream? s = null;
            try { s = OggAudio.Open(file); } catch { continue; } // it can't be played, and says so
            if (s is null) continue;
            using (s)
            {
                Assert.True(Read(s, 500_000).Length <= s.Length / sizeof(float));
                s.CurrentTime = s.TotalTime / 2;
                Read(s, 500_000);
            }
        }
    }

    [Fact]
    public void The_content_counts_not_the_name()
    {
        string wrong = Path.Combine(_dir, "really opus.ogg"), text = Path.Combine(_dir, "text.ogg"), empty = Path.Combine(_dir, "empty.opus");
        File.Copy(Sample("mono.opus"), wrong);
        File.WriteAllText(text, "hello");
        File.WriteAllText(empty, "");
        using (var s = Open(wrong)) Assert.Equal(1, s.WaveFormat.Channels);
        Assert.Null(OggAudio.Open(text));
        Assert.Null(OggAudio.Open(empty));
        File.Delete(text); // and nothing keeps it open
        File.Delete(wrong);
    }

    [Fact]
    public void Fits_in_the_player_without_a_gap()
    {
        var chain = new PlaybackChain { SampleRate = 48000 };
        int advanced = 0, ended = 0;
        chain.Advanced += (_, _) => advanced++;
        chain.Ended += _ => ended++;
        chain.Play(Open(Sample("sweep.opus")), "a");
        chain.QueueNext(Open(Sample("sweep.opus")), "b");
        var got = new float[48000 * 2 * 5];
        chain.Read(got);
        Assert.Equal((1, 0), (advanced, ended));
        Assert.True(Likeness(got.AsSpan(48000 * 5), Expected(0, 48000 * 5 / 2, 48000)) > 0.98); // the second one starts on the very next sample
        chain.Read(new float[2000]);
        Assert.Equal(1, ended);
    }
}
