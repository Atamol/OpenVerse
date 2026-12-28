using System.Text.Json;

namespace OpenVerse.Common;

public sealed class LauncherSettings
{
    static string File => Path.Combine(Layout.Data, "settings.json");
    static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    // as typed, so nobody may ever have answered there
    public string Host { get; set; } = "";
    public string Joined { get; set; } = "";
    public string Name { get; set; } = "";
    // only set when Steam did not know where the game is
    public string Game { get; set; } = "";

    public static LauncherSettings Load()
    {
        try { return JsonSerializer.Deserialize<LauncherSettings>(System.IO.File.ReadAllText(File)) ?? new(); }
        catch (Exception e) when (e is IOException or JsonException) { return new(); }
    }

    public void Save()
    {
        Directory.CreateDirectory(Layout.Data);
        System.IO.File.WriteAllText(File, JsonSerializer.Serialize(this, Options));
    }
}
