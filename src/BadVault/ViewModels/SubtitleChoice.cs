namespace BadVault.ViewModels;

/// <summary>Subtitles that can be shown: a file (<see cref="File"/>) or a track inside the video (<see cref="Track"/>).</summary>
public sealed record SubtitleChoice(string Name, int Track = -1, string? File = null)
{
    public bool IsInside => File is null;
}
