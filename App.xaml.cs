using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace SOUNDAXA;

public partial class App : Application
{
    private const int MinBuild = 19041; // Windows 10 2004, required for WASAPI process loopback capture

    protected override void OnStartup(StartupEventArgs args)
    {
        DispatcherUnhandledException += (_, e) =>
        {
            MessageBox.Show(e.Exception.ToString(), "SOUNDAXA crash", MessageBoxButton.OK, MessageBoxImage.Error);
            e.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            MessageBox.Show(e.ExceptionObject?.ToString() ?? "Unknown fatal error", "SOUNDAXA fatal", MessageBoxButton.OK, MessageBoxImage.Error);
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            e.SetObserved();
        };

        if (!IsSupportedWindows())
        {
            MessageBox.Show(
                $"This app is not supported on your PC and requires minimum Windows 10 build {MinBuild}.",
                "SOUNDAXA",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        base.OnStartup(args);
        Marshal.ThrowExceptionForHR(SetCurrentProcessExplicitAppUserModelID("GHO5T.SOUNDAXA"));
        MainWindow = new MainWindow();
        MainWindow.Show();
    }

    private static bool IsSupportedWindows()
    {
        var v = Environment.OSVersion.Version;
        if (v.Major > 10) return true;
        if (v.Major < 10) return false;
        return v.Build >= MinBuild;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);
}
