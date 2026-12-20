using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace BadVault.Views;

/// <summary>A side panel in its own window (Music on a second monitor, say). Closing it docks the panel back.</summary>
public partial class PanelWindow : Window
{
    public string PanelId { get; }

    /// <summary>True when the dock manager closes us (the panel moved); false when the user did.</summary>
    public bool ClosingByCode { get; set; }

    public PanelWindow(string panelId, string title)
    {
        InitializeComponent();
        PanelId = panelId;
        Title = $"{title} — BadVault";
        SourceInitialized += (_, _) => ApplyThemeToChrome();
        Services.ThemeService.Changed += ApplyThemeToChrome;
        Closed += (_, _) => Services.ThemeService.Changed -= ApplyThemeToChrome;
    }

    /// <summary>
    /// Above every other program, also while BadVault itself is minimized: then it can't belong to the main window,
    /// because a window's own windows go down with it.
    /// </summary>
    public void SetStayOnTop(bool on)
    {
        if (on == Topmost && on == (Owner is null)) return;
        Topmost = on;
        var main = Application.Current?.MainWindow;
        Owner = on || main is null || ReferenceEquals(main, this) || !main.IsLoaded ? null : main;
    }

    public FrameworkElement? Panel
    {
        get => Host.Content as FrameworkElement;
        set => Host.Content = value;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private void ApplyThemeToChrome()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            int round = 2;
            DwmSetWindowAttribute(hwnd, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, ref round, sizeof(int));
            int dark = Services.ThemeService.Current?.IsDark == false ? 0 : 1;
            DwmSetWindowAttribute(hwnd, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref dark, sizeof(int));
        }
        catch { }
    }
}
