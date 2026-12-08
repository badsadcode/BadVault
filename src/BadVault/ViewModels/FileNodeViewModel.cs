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

    public string Glyph => IsDirectory
        ? (IsExpanded ? "\uE838" : "\uE8B7")
        : LanguageService.IsImage(FullPath) ? "\uEB9F"
        : MusicViewModel.AudioExtensions.Contains(Path.GetExtension(FullPath), StringComparer.OrdinalIgnoreCase) ? "\uE8D6"
        : LanguageService.FromPath(FullPath).Glyph;

    public Brush GlyphBrush
    {
        get
        {
            string color = IsDirectory ? "#C4A86B"
                : LanguageService.IsImage(FullPath) ? "#86EFAC"
                : Glyph == "\uE8D6" ? "#F0ABFC"
                : LanguageService.FromPath(FullPath).Color;
            return BrushCache.Get(color);
        }
    }

    partial void OnIsExpandedChanged(bool value) => OnPropertyChanged(nameof(Glyph));
}

/// <summary>Frozen brushes by hex string, so the tree doesn't allocate one per node.</summary>
public static class BrushCache
{
    private static readonly Dictionary<string, Brush> Cache = new();

    public static Brush Get(string hex)
    {
        if (!Cache.TryGetValue(hex, out var brush))
        {
            brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            Cache[hex] = brush;
        }
        return brush;
    }
}
