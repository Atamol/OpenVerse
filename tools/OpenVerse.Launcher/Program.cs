using OpenVerse.Common;

namespace OpenVerse.Launcher;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if (args.Contains("--cleanup")) return OldSetup.Remove();
        if (args is ["--move-decks", var folder, var answer]) return OldDecks.Move(folder, answer);

        using (var single = SingleInstance.Claim("OpenVerse.Launcher", MainWindow.Title))
        {
            if (single is null) return 0;
            Application.SetColorMode(SystemColorMode.System);
            ApplicationConfiguration.Initialize();
            Application.Run(new MainWindow(args));
        }
        // The installer refuses to go on while the launcher's mutex is held, so it starts after the using block
        Updates.RunInstaller();
        return 0;
    }
}
