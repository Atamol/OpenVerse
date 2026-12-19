using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace OpenVerse.Tests.OfficialReplay;

// what one client drew on screen, keyed by its replay enums, not the messages it sent or received
sealed class ReplayRecord
{
    public required string Label { get; init; }
    public required string BattleId { get; init; }
    public required IReadOnlyList<IReadOnlyList<JsonObject>> Groups { get; init; }

    // Official ids are 12 digits. OpenVerse leaves its own 32-hex matches in the same folder
    public static IEnumerable<ReplayRecord> Find(string roots)
    {
        foreach (var root in roots.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!Directory.Exists(root)) continue;
            foreach (var dir in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                var id = Path.GetFileName(dir);
                if (id.Length != 12 || !id.All(char.IsAsciiDigit)) continue;
                var net = Path.Combine(dir, "replay_network.json");
                var label = Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root))) + "/"
                    + Path.GetRelativePath(root, Path.GetDirectoryName(dir)!).Replace('\\', '/');
                if (File.Exists(net) && Load(label.TrimEnd('.', '/'), id, net) is { } r) yield return r;
            }
        }
    }

    static ReplayRecord? Load(string label, string id, string net)
    {
        JsonArray root;
        try { root = JsonNode.Parse(ReadText(net)) as JsonArray ?? throw new FormatException(); }
        catch (Exception e) when (e is FormatException or CryptographicException or System.Text.Json.JsonException or InvalidDataException)
        {
            return null;
        }
        var groups = new List<IReadOnlyList<JsonObject>>();
        foreach (var g in root)
            groups.Add(g switch
            {
                JsonArray a => a.OfType<JsonObject>().ToList(),
                JsonObject o => [o],
                _ => [],
            });
        return new ReplayRecord { Label = label, BattleId = id, Groups = groups };
    }

    static string ReadText(string path)
    {
        var t = File.ReadAllText(path).Trim();
        if (t.Length == 0 || t[0] is '[' or '{') return t;
        var key = Encoding.UTF8.GetBytes(t[..32]);
        using var aes = Aes.Create();
        aes.Key = key;
        var plain = aes.DecryptCbc(Convert.FromBase64String(t[32..]), key[..16]);
        if (plain is not [0x1f, 0x8b, ..]) return Encoding.UTF8.GetString(plain);
        using var gz = new GZipStream(new MemoryStream(plain), CompressionMode.Decompress);
        using var sr = new StreamReader(gz);
        return sr.ReadToEnd();
    }
}
