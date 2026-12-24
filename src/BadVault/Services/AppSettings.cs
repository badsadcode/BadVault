using System.IO;
using System.Text.Json;

namespace BadVault.Services;

/// <summary>
/// Everything BadVault remembers between runs. Stored as JSON in %AppData%\BadVault\settings.json.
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

    // Appearance: theme name (built-in or a file in %AppData%\BadVault\themes) and an optional accent colour.
    public string Theme { get; set; } = "Night";
    public string? AccentOverride { get; set; }
    /// <summary>Themes starred in the Theme Browser: listed first there and in View → Theme.</summary>
    public List<string> FavoriteThemes { get; set; } = new();

    // Local history (File > History): how often routine saves keep a version, and for how long.
    public int HistoryIntervalMinutes { get; set; } = 10;
    public int HistoryMaxVersions { get; set; } = 100;
    public int HistoryMaxAgeDays { get; set; } = 90;
    public double PreviewFontSize { get; set; } = 15;
    /// <summary>How notes open: Edit, Split, Preview or Write.</summary>
    public string DefaultNoteView { get; set; } = "Split";
    /// <summary>Formatting buttons along the top of Write mode.</summary>
    public bool WriteToolbar { get; set; } = true;

    // Layout
    public double SidebarWidth { get; set; } = 270;
    public double RightPanelWidth { get; set; } = 250;
    /// <summary>Which panel is docked where (left, right, popped out). Null until first saved: then the three
    /// older fields below are read once to keep people's layout.</summary>
    public PanelLayoutState? Panels { get; set; }
    public bool SidebarVisible { get; set; } = true;
    public bool RightPanelVisible { get; set; } = true;
    public string ActivePanel { get; set; } = "Explorer";
    public bool MiniPlayerHidden { get; set; }

    // Focus mode (Ctrl+Shift+F11)
    public bool FocusDim { get; set; } = true;
    public bool FocusTypewriter { get; set; } = true;
    public string FocusGoal { get; set; } = "None";      // None, Words, Minutes
    public int FocusGoalTarget { get; set; } = 500;
    public bool FocusSoundtrack { get; set; }
    public int FocusColumnChars { get; set; } = 72;

    // Window
    public double WindowLeft { get; set; } = double.NaN;
    public double WindowTop { get; set; } = double.NaN;
    public double WindowWidth { get; set; } = 1400;
    public double WindowHeight { get; set; } = 860;
    public bool WindowMaximized { get; set; }

    // Music
    public List<string> MusicFolders { get; set; } = new();
    /// <summary>Folders in there that aren't music, like a game with its sounds.</summary>
    public List<string> MusicLeftAlone { get; set; } = new();
    public double Volume { get; set; } = 0.6;
    public bool Shuffle { get; set; }
    public string RepeatMode { get; set; } = "All";
    public string? LastTrack { get; set; }
    /// <summary>The up next queue (file paths, front first), so it survives a restart.</summary>
    public List<string> UpNext { get; set; } = new();
    /// <summary>The song list: File, Date, Title, Artist or Length; and None, Month or Folder headings.</summary>
    public string MusicSort { get; set; } = "File";
    public bool MusicSortReversed { get; set; }
    public string MusicGrouping { get; set; } = "None";
    /// <summary>The organizer's last pattern, and whether songs with the same name get a number.</summary>
    public string OrganizePattern { get; set; } = "{albumartist}/[{album}/][{track:00} ]{title}";
    public bool OrganizeNumber { get; set; } = true;
    public bool EqOn { get; set; }
    /// <summary>The ten equalizer sliders in dB, 31 Hz to 16 kHz.</summary>
    public double[] EqGains { get; set; } = new double[10];
    /// <summary>The user's own equalizer presets, by name.</summary>
    public Dictionary<string, double[]> EqPresets { get; set; } = new();
    /// <summary>Loudness levelling: Off, Track or Album.</summary>
    public string Levelling { get; set; } = "Off";

    // Video
    public double VideoVolume { get; set; } = 0.8;
    /// <summary>The Video panel's own window stays above other programs.</summary>
    public bool VideoOnTop { get; set; }
    /// <summary>The video that was open when BadVault closed: it is ready again at the start, paused.</summary>
    public string? LastVideo { get; set; }
    /// <summary>Subtitles: Auto (a subtitle file next to the video, not the ones inside), On (also those) or Off. C switches.</summary>
    public string Subtitles { get; set; } = "Auto";
    /// <summary>1 is normal.</summary>
    public double SubtitleSize { get; set; } = 1;

    // Sketchpad
    public string SketchColor { get; set; } = "#1F2328";
    public int SketchWidth { get; set; } = 1;
    public string SketchPaper { get; set; } = "Free";
    public bool SketchTransparent { get; set; }
    public bool SketchGrid { get; set; }
    public bool SketchDarkPaper { get; set; } = true;
    /// <summary>The window's [left, top, width, height].</summary>
    public double[]? SketchBounds { get; set; }

    // Notes
    public string DailyNotesFolder { get; set; } = "Daily";
    public string TemplatesFolder { get; set; } = "Templates";
    public string AttachmentsFolder { get; set; } = "Attachments";

    // ------------------------------------------------------------------

    /// <summary>%AppData%\BadVault, or BADVAULT_DATA_DIR when set (the CI smoke test uses a throwaway folder).</summary>
    public static string AppDataDir { get; } =
        Environment.GetEnvironmentVariable("BADVAULT_DATA_DIR") is { Length: > 0 } custom
            ? Path.GetFullPath(custom)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BadVault");

    private static string FilePath => Path.Combine(AppDataDir, "settings.json");

    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        // WindowLeft/Top default to NaN ("let Windows place it"); plain JSON cannot hold NaN.
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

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
            AtomicFile.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOptions));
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
