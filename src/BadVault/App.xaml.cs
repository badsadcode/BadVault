using System.IO;
using System.Windows;
using System.Windows.Threading;
using BadVault.Diagnostics;
using BadVault.Services;
using BadVault.ViewModels;
using BadVault.Views;

namespace BadVault;

public partial class App : Application
{
    private static readonly string LogPath = Path.Combine(AppSettings.AppDataDir, "errors.log");
    private bool _started;

    public App()
    {
        // Hooked before anything else so even resource or XAML failures leave a trace.
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Fatal("Unhandled (AppDomain)", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => { Log("Unobserved task", e.Exception); e.SetObserved(); };
        DispatcherUnhandledException += OnUnhandledException;
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        string[] args = e.Args;
        string? smokeVault = null;
        if (args.Length >= 3 && args[0] == "--smoke-test")
        {
            SmokeTest.Enable(args[1]);
            smokeVault = args[2];
            args = [];
        }
        try
        {
            Trace("startup: settings");
            var settings = AppSettings.Load();
            Trace("startup: theme + highlighting");
            ThemeService.LoadCatalog();
            ThemeService.Apply(settings.Theme, settings.AccentOverride);   // also registers syntax highlighting
            Trace("startup: view model");
            var vm = new MainViewModel(settings);
            Trace("startup: main window");
            var window = new MainWindow(vm);
            MainWindow = window;
            window.Show();
            _started = true;
            Trace("startup: window shown");

            if (smokeVault is not null) { await SmokeTest.RunAsync(window, vm, smokeVault); return; }

            // BadVault.exe "C:\some\folder"  → open as vault;  BadVault.exe file.lua → open the file
            string? arg = args.FirstOrDefault();
            if (arg is not null && Directory.Exists(arg)) await vm.OpenVaultAsync(arg);
            else
            {
                await vm.RestoreSessionAsync();
                if (arg is not null && File.Exists(arg)) vm.OpenFile(Path.GetFullPath(arg));
            }
            vm.RecoverDrafts();
            Trace("startup: done");
        }
        catch (Exception ex)
        {
            if (_started) Log("Startup (after window)", ex);
            else Fatal("Startup", ex);
        }
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        // Before the window exists there is nothing to keep alive: say what broke and exit,
        // instead of lingering as an invisible process.
        if (!_started) { Fatal("Startup (dispatcher)", e.Exception); return; }

        // Log and keep going. Losing someone's notes to a crash is the one truly bad idea.
        Log("Unhandled", e.Exception);
        if (MainWindow?.DataContext is MainViewModel vm) vm.ShowToast("⚠ Something went wrong: " + e.Exception.Message);
    }

    private static void Fatal(string where, Exception? ex)
    {
        Log(where, ex);
        if (SmokeTest.IsActive) { SmokeTest.FatalReport(); Environment.Exit(2); }   // no dialog: nobody is there to click OK
        try
        {
            MessageBox.Show(
                $"BadVault failed to start.\n\n{ex}\n\nThis was also written to:\n{LogPath}",
                "BadVault — startup error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        catch { }
        Environment.Exit(1);
    }

    internal static void Log(string where, Exception? ex)
    {
        SmokeTest.ReportException(where, ex);
        Write($"[{DateTime.Now:u}] {where}: {ex}\n\n");
    }

    /// <summary>Into the same file, for things BadVault got over by itself.</summary>
    internal static void Note(string what, Exception? ex) =>
        Write($"[{DateTime.Now:u}] {what}{(ex is null ? "" : $" ({ex.GetType().Name}: {ex.Message})")}\n\n");

    private static void Trace(string step) => Write($"[{DateTime.Now:u}] {step}\n");

    private static void Write(string text)
    {
        try
        {
            Directory.CreateDirectory(AppSettings.AppDataDir);
            File.AppendAllText(LogPath, text);
        }
        catch { }
    }
}
