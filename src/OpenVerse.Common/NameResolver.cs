using Microsoft.Win32;

namespace OpenVerse.Common;

// The name from the official service is gone for good, since the client only read it off load/index and never saved it
public static class NameResolver
{
    // name.txt still works, or an install that has one would lose its name
    public static readonly string[] Files = ["username.txt", "name.txt"];

    public static string? Resolve(string baseDir) => FromFile(baseDir) ?? FromSteam();

    public static string? FromFile(string baseDir)
    {
        foreach (var name in Files)
        {
            var f = Path.Combine(baseDir, name);
            if (!File.Exists(f)) continue;
            var line = File.ReadLines(f).Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && !l.StartsWith('#'));
            if (!string.IsNullOrWhiteSpace(line)) return line;
        }
        return null;
    }

    public static string? FromSteam()
    {
        try
        {
            var vdf = Path.Combine(SteamPath() ?? "", "config", "loginusers.vdf");
            return File.Exists(vdf) ? MostRecentPersona(File.ReadAllLines(vdf)) : null;
        }
        catch { return null; }
    }

    public static string? PersonaFromVdf(string vdf) => MostRecentPersona(vdf.Split('\n'));

    static string? SteamPath()
    {
        var reg = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;
        if (!string.IsNullOrEmpty(reg) && Directory.Exists(reg)) return reg;
        foreach (var p in new[] { @"C:\Program Files (x86)\Steam", @"C:\Program Files\Steam" })
            if (Directory.Exists(p)) return p;
        return null;
    }

    // Each loginusers.vdf block is an account, and Steam launches the game as the one flagged MostRecent
    static string? MostRecentPersona(string[] lines)
    {
        string? persona = null, first = null;
        foreach (var line in lines)
        {
            var v = Value(line, "PersonaName");
            if (v is not null) { persona = v; first ??= v; }
            else if (Value(line, "MostRecent") == "1" && persona is not null) return persona;
            else if (line.Trim() == "}") persona = null;
        }
        return first;
    }

    // A vdf line is "Key"<tabs>"Value"
    static string? Value(string line, string key)
    {
        var t = line.Trim();
        if (!t.StartsWith($"\"{key}\"", StringComparison.OrdinalIgnoreCase)) return null;
        var rest = t[(key.Length + 2)..];
        var open = rest.IndexOf('"');
        if (open < 0) return null;
        var close = rest.IndexOf('"', open + 1);
        return close < 0 ? null : rest[(open + 1)..close];
    }
}
