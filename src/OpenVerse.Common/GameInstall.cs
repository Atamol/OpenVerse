using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace OpenVerse.Common;

public static class GameInstall
{
    public const string AppId = "453480";

    public static string Managed(string game) => Path.Combine(game, "Shadowverse_Data", "Managed");

    public static bool IsGame(string? dir) =>
        !string.IsNullOrWhiteSpace(dir) && File.Exists(Path.Combine(Managed(dir), "Assembly-CSharp.dll"));

    public static string? Find() =>
        Libraries().Select(l => Path.Combine(l, "steamapps", "common", "Shadowverse")).FirstOrDefault(IsGame);

    public static string ClientData() =>
        OperatingSystem.IsWindows()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), LocalLow)
            : Libraries().Select(l => Path.Combine(l, "steamapps", "compatdata", AppId, "pfx", "drive_c", "users", "steamuser", LocalLow))
                .FirstOrDefault(Directory.Exists) ?? Path.Combine(Layout.Data, "Shadowverse");

    static string LocalLow => Path.Combine("AppData", "LocalLow", "Cygames", "Shadowverse");

    public static string? SteamDir() => SteamDirs().FirstOrDefault(Directory.Exists);

    static IEnumerable<string> SteamDirs()
    {
        if (OperatingSystem.IsWindows())
        {
            if (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) is string path && path.Length > 0)
                yield return path.Replace('/', '\\');
            yield return @"C:\Program Files (x86)\Steam";
            yield return @"C:\Program Files\Steam";
            yield break;
        }
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        yield return Path.Combine(home, ".steam", "steam");
        yield return Path.Combine(home, ".local", "share", "Steam");
        yield return Path.Combine(home, "snap", "steam", "common", ".local", "share", "Steam");
        yield return Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam");
    }

    static IEnumerable<string> Libraries()
    {
        foreach (var steam in SteamDirs())
        {
            yield return steam;
            var vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(vdf)) continue;
            foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
                yield return m.Groups[1].Value.Replace(@"\\", @"\");
        }
    }
}
