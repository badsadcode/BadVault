using System.IO;
using System.Windows;
using System.Windows.Threading;
using Grimoire.Services;
using Grimoire.ViewModels;
using Grimoire.Views;

namespace Grimoire;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandledException;

        LanguageService.RegisterHighlighting();

        var settings = AppSettings.Load();
        var vm = new MainViewModel(settings);
        var window = new MainWindow(vm);
        MainWindow = window;
        window.Show();

        // grimoire.exe "C:\some\folder"  → open as vault;  grimoire.exe file.lua → open the file
        string? arg = e.Args.FirstOrDefault();
        if (arg is not null && Directory.Exists(arg)) await vm.OpenVaultAsync(arg);
        else
        {
            await vm.RestoreSessionAsync();
            if (arg is not null && File.Exists(arg)) vm.OpenFile(Path.GetFullPath(arg));
        }
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // Log and keep going. Losing someone's notes to a crash is the one truly bad idea.
        try
        {
            Directory.CreateDirectory(AppSettings.AppDataDir);
            File.AppendAllText(Path.Combine(AppSettings.AppDataDir, "errors.log"), $"[{DateTime.Now:u}] {e.Exception}\n\n");
        }
        catch { }
        if (MainWindow?.DataContext is MainViewModel vm) vm.ShowToast("⚠ Something went wrong: " + e.Exception.Message);
        e.Handled = true;
    }
}
