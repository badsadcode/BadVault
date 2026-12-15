using BadVault.Services.Audio;
using NAudio.Wave;

namespace BadVault.Services;

/// <summary>Finds out how loud a file is: from its ReplayGain tags if it has them, else by decoding and measuring it.</summary>
public static class LoudnessScanner
{
    public static LoudnessInfo? Measure(string path) => FromTags(path) ?? FromAudio(path);

    private static LoudnessInfo? FromTags(string path)
    {
        try
        {
            using var file = TagLib.File.Create(path);
            var tag = file.Tag;
            if (Known(tag.ReplayGainTrackGain) is not { } gain) return null;
            return new LoudnessInfo(LoudnessMath.ReplayGainReference - gain, Known(tag.ReplayGainTrackPeak) ?? 1,
                file.Properties?.Duration.TotalSeconds ?? 0,
                Known(tag.ReplayGainAlbumGain) is { } album ? LoudnessMath.ReplayGainReference - album : null,
                Known(tag.ReplayGainAlbumPeak));
        }
        catch { return null; }

        static double? Known(double v) => double.IsFinite(v) ? v : null; // TagLib says NaN for "no tag"
    }

    private static LoudnessInfo? FromAudio(string path)
    {
        using var reader = new MediaFoundationReader(path, new MediaFoundationReader.MediaFoundationReaderSettings { RequestFloatOutput = true });
        var samples = PlaybackChain.ToStereo(reader.ToSampleProvider());
        var meter = new LoudnessMeter(samples.WaveFormat.SampleRate);
        var buffer = new float[samples.WaveFormat.SampleRate * 2];
        int n;
        while ((n = samples.Read(buffer)) > 0) meter.Add(buffer.AsSpan(0, n));
        return meter.Seconds > 0 ? new LoudnessInfo(meter.Integrated(), meter.Peak, meter.Seconds) : null;
    }
}
