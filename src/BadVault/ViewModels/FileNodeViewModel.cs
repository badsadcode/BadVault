using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using BadVault.Services;

namespace BadVault.ViewModels;

/// <summary>One file or folder in the Explorer tree.</summary>
public sealed partial class FileNodeViewModel : ObservableObject
{
    public FileNodeViewModel(string fullPath, bool isDirectory)
    {
        FullPath = fullPath;
        IsDirectory = isDirectory;
    }

    public string FullPath { get; }
    public bool IsDirectory { get; }
    public ObservableCollection<FileNodeViewModel> Children { get; } = new();

    [ObservableProperty] private bool _isExpanded;
    [ObservableProperty] private bool _isSelected;

    public string Name => Path.GetFileName(FullPath);

    /// <summary>Markdown notes show without ".md", like a proper vault.</summary>
    public string DisplayName => !IsDirectory && LanguageService.IsMarkdown(FullPath) ? Path.GetFileNameWithoutExtension(FullPath) : Name;

    public bool IsNote => !IsDirectory && LanguageService.IsMarkdown(FullPath);

    /// <summary>A picture the Sketchpad can draw on.</summary>
    public bool IsPicture => !IsDirectory && LanguageService.IsImage(FullPath) && !FullPath.EndsWith(".svg", StringComparison.OrdinalIgnoreCase);

    public string Glyph => IsDirectory
        ? (IsExpanded ? Icons.FolderOpen : Icons.Folder)
        : LanguageService.IsImage(FullPath) ? Icons.Image
        : MusicViewModel.AudioExtensions.Contains(Path.GetExtension(FullPath), StringComparer.OrdinalIgnoreCase) ? Icons.Music
        : Services.Video.VideoFormats.IsVideo(FullPath) ? Icons.Video
        : LanguageService.FromPath(FullPath).Glyph;

    public Brush GlyphBrush
    {
        get
        {
            if (IsDirectory) return ThemeService.Brush("Folder");
            string color = LanguageService.IsImage(FullPath) ? "#86EFAC"
                : Glyph == Icons.Music ? "#F0ABFC"
                : Glyph == Icons.Video ? "#93C5FD"
                : LanguageService.FromPath(FullPath).Color;
            return BrushCache.Get(color);
        }
    }

    partial void OnIsExpandedChanged(bool value) => OnPropertyChanged(nameof(Glyph));

    /// <summary>Theme switched: glyph colours may change.</summary>
    public void RefreshGlyph() => OnPropertyChanged(nameof(GlyphBrush));
}

/// <summary>Frozen brushes by hex string, so the tree doesn't allocate one per node.</summary>
public static class BrushCache
{
    private static readonly Dictionary<string, Brush> Cache = new();

    /// <summary>Theme switched: glyph colours may need re-tuning for the new background.</summary>
    public static void Clear() => Cache.Clear();

    /// <summary>A frozen brush for a glyph colour, adjusted for the current theme (darkened on light themes).</summary>
    public static Brush Get(string hex)
    {
        if (!Cache.TryGetValue(hex, out var brush))
        {
            var c = ThemeService.Current?.Glyph(hex) ?? Rgba.Parse(hex);
            brush = new SolidColorBrush(ThemeService.ToColor(c));
            brush.Freeze();
            Cache[hex] = brush;
        }
        return brush;
    }
}
