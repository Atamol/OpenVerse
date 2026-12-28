using System.IO;
using System.Text.Json;

namespace OpenVerse.Decker.Data;

// {"table": {"Jpn": {"key": "text"}}}
public static class LanguageTable
{
    public static OrderedDictionary<string, string> Read(string json, string lang)
    {
        var rows = new OrderedDictionary<string, string>();
        if (!File.Exists(json))
        {
            return rows;
        }
        using var doc = JsonDocument.Parse(File.ReadAllText(json));
        if (doc.RootElement.EnumerateObject().First().Value.TryGetProperty(lang, out var texts))
        {
            foreach (var text in texts.EnumerateObject())
            {
                rows[text.Name] = text.Value.GetString() ?? "";
            }
        }
        return rows;
    }
}
