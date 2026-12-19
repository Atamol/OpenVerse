using System.IO.Compression;
using System.Text;

namespace OpenVerse.Common;

// Two arts of one card count as the same card for a highlander check. Foil ids differ between master builds (id+1 or
// id*10), so no arithmetic replaces the table
public static class BaseCardIdMap
{
    const int CardIdCol = 0;
    const int BaseCardIdCol = 63;

    // Only the real master. The reconstruction makes up its own foil ids, and a map that disagrees with the deck would
    // set a wrong highlander bit
    public static Dictionary<int, int> Load(string dataDir)
    {
        var map = new Dictionary<int, int>();
        var path = Path.Combine(dataDir, "card_master_full.csv.gz");
        if (!File.Exists(path))
        {
            Console.WriteLine($"BaseCardIdMap: {path} missing, highlander synthesis disabled");
            return map;
        }
        try
        {
            using var fs = File.OpenRead(path);
            using var gz = new GZipStream(fs, CompressionMode.Decompress);
            using var sr = new StreamReader(gz);
            while (sr.ReadLine() is { } line)
            {
                var f = SplitCsv(line);
                if (f.Count <= BaseCardIdCol) continue;
                if (int.TryParse(f[CardIdCol], out var id) && int.TryParse(f[BaseCardIdCol], out var b)) map[id] = b;
            }
        }
        catch (Exception e)
        {
            Console.WriteLine($"BaseCardIdMap: load failed ({e.Message}), highlander synthesis disabled");
            return new Dictionary<int, int>();
        }
        Console.WriteLine($"BaseCardIdMap: {map.Count} cards from {path}");
        return map;
    }

    // The voice columns are quoted and hold commas, and base_card_id comes after them
    internal static List<string> SplitCsv(string line)
    {
        var fields = new List<string>();
        var cur = new StringBuilder();
        var quoted = false;
        for (int i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (quoted)
            {
                if (c != '"') cur.Append(c);
                else if (i + 1 < line.Length && line[i + 1] == '"') { cur.Append('"'); i++; }
                else quoted = false;
            }
            else if (c == '"') quoted = true;
            else if (c == ',') { fields.Add(cur.ToString()); cur.Clear(); }
            else cur.Append(c);
        }
        fields.Add(cur.ToString());
        return fields;
    }
}
