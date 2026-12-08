using System.IO;
using System.Text.Json;

namespace Grimoire.Services;

/// <summary>
/// Everything Grimoire remembers between runs. Stored as JSON in %AppData%\Grimoire\settings.json.
/// Add a property here and it gets saved automatically; that's the whole persistence layer.
/// </summary>
public sealed class AppSettings
{
    // Vault / session
    public string? LastVault { get; set; }
    public List<string> RecentVaults { get; set; } = new();
    public List<string> OpenFiles { get; set; } = new();
    public string? ActiveFile { get; set; }
    public List<string> RecentFiles { get; set; } = new();
    public bool RestoreSession { get; set; } = true;

    // Editor
    public string EditorFontFamily { get; set; } = "Cascadia Code, Cascadia Mono, Consolas";
    public double EditorFontSize { get; set; } = 14;
    public int TabSize { get; set; } = 4;
    public bool InsertSpaces { get; set; } = true;
    public bool WordWrap { get; set; } = false;
    public bool MarkdownWordWrap { get; set; } = true;
    public bool ShowLineNumbers { get; set; } = true;
    public bool HighlightCurrentLine { get; set; } = true;
    public bool ShowWhitespace { get; set; } = false;
    public bool AutoCloseBrackets { get; set; } = true;
    public bool AutoComplete { get; set; } = true;
    public bool AutoSave { get; set; } = true;
    public int AutoSaveDelaySeconds { get; set; } = 2;
    public double PreviewFontSize { get; set; } = 15;

    // Layout
    public double SidebarWidth { get; set; } = 270;
    public double RightPanelWidth { get; set; } = 250;
    public bool SidebarVisible { get; set; } = true;
    public bool RightPanelVisible { get; set; } = true;
    public string ActivePanel { get; set; } = "Explorer";

    // Window
    public double WindowLeft { get; set; } = double.NaN;
    public double WindowTop { get; set; } = double.NaN;
    public double WindowWidth { get; set; } = 1400;
    public double WindowHeight { get; set; } = 860;
    public bool WindowMaximized { get; set; }

    // Music
    public List<string> MusicFolders { get; set; } = new();
    public double Volume { get; set; } = 0.6;
    public bool Shuffle { get; set; }
    public string RepeatMode { get; set; } = "All";
    public string? LastTrack { get; set; }

    // Notes
    public string DailyNotesFolder { get; set; } = "Daily";
    public string TemplatesFolder { get; set; } = "Templates";
    public string AttachmentsFolder { get; set; } = "Attachments";

    // ------------------------------------------------------------------

    public static string AppDataDir { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Grimoire");

    private static string FilePath => Path.Combine(AppDataDir, "settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), JsonOptions) ?? new();
        }
        catch
        {
            // A corrupt settings file should never stop the app from starting.
        }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(AppDataDir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOptions));
        }
        catch
        {
            // Best effort.
        }
    }

    public static void PushRecent(List<string> list, string item, int max = 15)
    {
        list.RemoveAll(x => string.Equals(x, item, StringComparison.OrdinalIgnoreCase));
        list.Insert(0, item);
        if (list.Count > max) list.RemoveRange(max, list.Count - max);
    }
}
