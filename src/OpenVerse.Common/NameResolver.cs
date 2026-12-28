namespace OpenVerse.Common;

// The name from the official service is gone for good, since the client only read it off load/index and never saved it
public static class NameResolver
{
    public static string? Resolve() =>
        Environment.GetEnvironmentVariable("OPENVERSE_NAME") is { Length: > 0 } name ? name : FromSteam();

    public static string? FromSteam()
    {
        try
        {
            var vdf = Path.Combine(GameInstall.SteamDir() ?? "", "config", "loginusers.vdf");
            return File.Exists(vdf) ? MostRecentPersona(File.ReadAllLines(vdf)) : null;
        }
        catch { return null; }
    }

    public static string? PersonaFromVdf(string vdf) => MostRecentPersona(vdf.Split('\n'));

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
