using System.Threading;
using System.Windows;
using ResticDesktop.UI.ViewModels;

namespace ResticDesktop.UI;

public partial class App : Application
{
    private Mutex? _singleInstanceMutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstanceMutex = new Mutex(true, @"Local\ResticDesktop_UI_SingleInstance_v1", out bool isFirstInstance);
        if (!isFirstInstance)
        {
            MessageBox.Show(
                "Restic Desktop is already running. Check your taskbar or system tray.",
                "Restic Desktop",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(
                $"An unexpected interface error occurred:\n{args.Exception.Message}",
                "Restic Desktop Error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            args.Handled = true;
        };

        ThemeManager.SetTheme(ThemeManager.IsDarkMode, persist: false);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_singleInstanceMutex != null)
        {
            try
            {
                _singleInstanceMutex.ReleaseMutex();
            }
            catch { }
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
        }
        base.OnExit(e);
    }
}
