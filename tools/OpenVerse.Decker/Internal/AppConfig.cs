using System.IO;
using System.Text.Json;
using OpenVerse.Common;

namespace OpenVerse.Decker.Internal;

public sealed class AppConfig
{
    private static string FilePath => Path.Combine(Layout.Data, "decker.json");

    public static AppConfig Instance { get; } = Load();

    public string Language { get; set; } = "";

    public string CardLanguage { get; set; } = "";

    public bool? Dark { get; set; }

    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }
    public bool Maximized { get; set; }

    public double CardWidth { get; set; } = 140;

    private static AppConfig Load()
    {
        try
        {
            return JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(FilePath)) ?? new();
        }
        catch (Exception e) when (e is IOException or JsonException)
        {
            return new();
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(Layout.Data);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this));
    }
}
