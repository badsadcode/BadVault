using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BadVault.ViewModels;

/// <summary>A row in the command palette.</summary>
public sealed class PaletteItem
{
    public required string Title { get; init; }
    public string? Detail { get; init; }
    public string Glyph { get; init; } = Icons.File;
    public string? Shortcut { get; init; }
    public required Action Execute { get; init; }
    public int Score { get; set; }
    /// <summary>A theme to show while this row is highlighted (put back if the palette closes without running it).</summary>
    public string? PreviewTheme { get; init; }
}

/// <summary>A command that shows up in the palette (and usually has a shortcut).</summary>
public sealed record PaletteCommand(string Title, string? Shortcut, string Glyph, Action Execute)
{
    /// <inheritdoc cref="PaletteItem.PreviewTheme"/>
    public string? PreviewTheme { get; init; }
}

public sealed class TagItem
{
    public required string Name { get; init; }
    public int Count { get; init; }
}

public sealed class NoteLink
{
    public required string Path { get; init; }
    public string Name => System.IO.Path.GetFileNameWithoutExtension(Path);
    public string? Context { get; init; }
}

public sealed class SearchFileGroup
{
    public required string Path { get; init; }
    public required string RelativePath { get; init; }
    public string FileName => System.IO.Path.GetFileName(Path);
    public string? Folder => System.IO.Path.GetDirectoryName(RelativePath);
    public List<SearchHit> Hits { get; init; } = new();
    public int Count => Hits.Count;
}

public sealed class SearchHit
{
    public required string Path { get; init; }
    public int Line { get; init; }
    public int Column { get; init; }
    public int Length { get; init; }
    public string Before { get; init; } = "";
    public string Match { get; init; } = "";
    public string After { get; init; } = "";
}

public sealed partial class Toast : ObservableObject
{
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private bool _isVisible;
}

/// <summary>An icon on one of the activity bars (left or right edge): one per docked panel.</summary>
public sealed partial class PanelTab : ObservableObject
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public required string Glyph { get; init; }
    public string? Shortcut { get; init; }
    public string ToolTip => Shortcut is null ? Title : $"{Title} ({Shortcut})";

    [ObservableProperty] private bool _isActive;
    /// <summary>A small count on the icon (backlinks); 0 hides it.</summary>
    [ObservableProperty] private int _badge;
}
