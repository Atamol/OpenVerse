using System.IO;
using System.Windows;
using OpenVerse.Common;
using OpenVerse.Decker.Internal;
using OpenVerse.Decker.View;

namespace OpenVerse.Decker;

public partial class App : Application
{
    private IDisposable? _single;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        I18n.Apply();
        Theme.Apply();

        _single = SingleInstance.Claim("OpenVerse.Decker", I18n.Text("AppTitle"));
        if (_single is null)
        {
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            LogError(args.Exception);
            MessageBox.Show(I18n.Format("StartFailed", args.Exception.Message), I18n.Text("AppTitle"));
            args.Handled = true;
        };

        new CoreWindow().Show();
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        base.OnSessionEnding(e);
        // Windows would end the app before the window can ask about the unsaved deck
        if (MainWindow is CoreWindow { HasUnsavedChanges: true } window)
        {
            e.Cancel = true;
            window.Close();
        }
    }

    public static void LogError(Exception e)
    {
        Directory.CreateDirectory(Layout.Log);
        File.AppendAllText(Path.Combine(Layout.Log, "decker.log"), $"{DateTime.Now:s} {BuildInfo.Version} {e}\n");
    }
}
