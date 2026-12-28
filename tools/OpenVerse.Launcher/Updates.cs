using System.Diagnostics;
using System.Text.Json;
using OpenVerse.Common;

namespace OpenVerse.Launcher;

static class Updates
{
    const string Installer = "OpenVerse-Setup.exe";
    static string? _installer;

    public static async Task<Update?> Find()
    {
        try { return await Releases.Find(Installer); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException) { return null; }
    }

    public static async Task Download(Update update, IProgress<int> progress)
    {
        var file = Path.Combine(Path.GetTempPath(), Installer);
        if (!await Releases.Download(update, file, progress))
            throw new InvalidDataException(Text.L("ダウンロードしたファイルが公開されているものと一致しません．", "The download is not the file that was published."));
        _installer = file;
    }

    public static void RunInstaller()
    {
        if (_installer is not null) Process.Start(new ProcessStartInfo(_installer, "/SILENT /NORESTART /relaunch=1") { UseShellExecute = true });
    }
}
