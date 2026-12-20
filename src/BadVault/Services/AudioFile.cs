using System.IO;
using BadVault.Services.Audio;
using NAudio.Wave;

namespace BadVault.Services;

/// <summary>
/// Opens music files: Ogg Vorbis and Opus with our own decoders (<see cref="OggAudio"/>), everything else through Windows'
/// Media Foundation. Call it on a pool (MTA) thread.
/// </summary>
public static class AudioFile
{
    /// <param name="path">The file.</param>
    /// <param name="seekWhileReading">Seeks are asked for on one thread and carried out on the audio thread.</param>
    public static WaveStream Open(string path, bool seekWhileReading = false)
    {
        if (OggAudio.Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase) && OggAudio.Open(path) is { } ogg) return ogg;
        return Patient.Open(() => new MediaFoundationReader(path, new MediaFoundationReader.MediaFoundationReaderSettings
        {
            RequestFloatOutput = true,
            RepositionInRead = seekWhileReading,
        }));
    }
}
