using System.Runtime.InteropServices;
using System.Windows;

namespace SoundDeck;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs args)
    {
        base.OnStartup(args);
        Marshal.ThrowExceptionForHR(SetCurrentProcessExplicitAppUserModelID("SoundDeck.Desktop"));
        MainWindow = new MainWindow();
        MainWindow.Show();
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);
}
