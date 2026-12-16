using NAudio.Wave;

namespace BadVault.Services;

/// <summary>Opens music files through Windows' Media Foundation. Call it on a pool (MTA) thread.</summary>
public static class AudioFile
{
    /// <param name="path">The file.</param>
    /// <param name="seekWhileReading">Seeks are asked for on one thread and carried out on the audio thread.</param>
    public static WaveStream Open(string path, bool seekWhileReading = false)
        => Patient.Open(() => new MediaFoundationReader(path, new MediaFoundationReader.MediaFoundationReaderSettings
        {
            RequestFloatOutput = true,
            RepositionInRead = seekWhileReading,
        }));
}
