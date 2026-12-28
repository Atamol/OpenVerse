using System.IO;
using System.Linq;
using System.Text.Json;
using OpenVerse.Common;

namespace OpenVerse.Decker.Data;

public static class GameTexts
{
    private static readonly string Folder = Path.Combine(Layout.Data, "decker");

    public static string CardNames => Path.Combine(Folder, "master_cardnametext.json");
    public static string SkillDescs => Path.Combine(Folder, "master_skilldesctext.json");
    public static string Keywords => Path.Combine(Folder, "master_battlekeyword.json");
    public static string KeywordBaseForms => Path.Combine(Folder, "master_battlekeywordreplace.json");
    public static string TribeNames => Path.Combine(Folder, "master_tribenametext.json");
    public static string Leaders => Path.Combine(Folder, "master_class_chara_master.csv");
    public static string LeaderNames => Path.Combine(Folder, "master_classcharanametext.json");

    public static string[] Prepare(string bundleDirectory)
    {
        foreach (var table in new[] { CardNames, SkillDescs, Keywords, KeywordBaseForms, TribeNames, Leaders, LeaderNames })
        {
            var bundle = new FileInfo(Path.Combine(bundleDirectory, Path.ChangeExtension(Path.GetFileName(table), ".unity3d")));
            if (bundle.Exists && (!File.Exists(table) || File.GetLastWriteTimeUtc(table) < bundle.LastWriteTimeUtc))
            {
                Directory.CreateDirectory(Folder);
                File.WriteAllText(table + ".tmp", GameData.TextOf(bundle.FullName));
                File.Move(table + ".tmp", table, overwrite: true);
            }
        }
        return File.Exists(CardNames) && File.Exists(SkillDescs) ? [.. LanguagesOf(CardNames).Intersect(LanguagesOf(SkillDescs))] : [];
    }

    private static string[] LanguagesOf(string json)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(json));
        return [.. doc.RootElement.EnumerateObject().First().Value.EnumerateObject().Select(lang => lang.Name)];
    }
}
