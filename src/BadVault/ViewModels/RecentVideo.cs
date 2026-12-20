using System.IO;

namespace BadVault.ViewModels;

/// <summary>A row of "recently watched".</summary>
public sealed record RecentVideo(string Path, string Left, double Progress)
{
    public string Title => System.IO.Path.GetFileNameWithoutExtension(Path);
    public string Folder => System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(Path)) ?? "";
    public bool IsStarted => Progress > 0;
}
