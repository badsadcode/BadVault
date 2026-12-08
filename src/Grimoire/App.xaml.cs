using System.IO;
using System.Windows;
using System.Windows.Threading;
using Grimoire.Services;
using Grimoire.ViewModels;
using Grimoire.Views;

namespace Grimoire;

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
        try
        {
            Trace("startup: highlighting");
            LanguageService.RegisterHighlighting();
            Trace("startup: settings");
            var settings = AppSettings.Load();
            Trace("startup: view model");
            var vm = new MainViewModel(settings);
            Trace("startup: main window");
            var window = new MainWindow(vm);
            MainWindow = window;
            window.Show();
            _started = true;
            Trace("startup: window shown");

            // BadVault.exe "C:\some\folder"  → open as vault;  BadVault.exe file.lua → open the file
            string? arg = e.Args.FirstOrDefault();
            if (arg is not null && Directory.Exists(arg)) await vm.OpenVaultAsync(arg);
            else
            {
                await vm.RestoreSessionAsync();
                if (arg is not null && File.Exists(arg)) vm.OpenFile(Path.GetFullPath(arg));
            }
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
        try
        {
            MessageBox.Show(
                $"Grimoire failed to start.\n\n{ex}\n\nThis was also written to:\n{LogPath}",
                "Grimoire — startup error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        catch { }
        Environment.Exit(1);
    }

    private static void Log(string where, Exception? ex) => Write($"[{DateTime.Now:u}] {where}: {ex}\n\n");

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
