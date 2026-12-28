using System.IO;
using OpenVerse.Common;

namespace OpenVerse.Decker.Data;

public sealed record LeaderSkin(int Id, int ClassId, string Name)
{
    public Artwork? Art => Id > 0 ? Artwork.Leader(Id) : null;
}

public sealed class LeaderSkins
{
    private readonly List<LeaderSkin> _all = [];

    public LeaderSkins(string tableCsv, string namesJson, string lang)
    {
        if (!File.Exists(tableCsv))
        {
            return;
        }

        var names = LanguageTable.Read(namesJson, lang);
        var rows = File.ReadLines(tableCsv).Select(BaseCardIdMap.SplitCsv).ToList();
        var header = rows[0];
        var (name, clan, usable, skin) = (header.IndexOf("class_chara_name"), header.IndexOf("clan"), header.IndexOf("is_usable"), header.IndexOf("skin_id"));
        foreach (var row in rows.Skip(1).Where(row => row.Count > skin && row[usable] == "1"))
        {
            if (int.TryParse(row[skin], out var id) && int.TryParse(row[clan], out var classId))
            {
                _all.Add(new(id, classId, names.TryGetValue(row[name], out var text) ? text : $"#{id}"));
            }
        }
        // A leader with several voices or stories has a row for each
        _all = [.. _all.DistinctBy(leader => leader.Id)];
    }

    public IEnumerable<LeaderSkin> OfClass(int classId) => _all.Where(leader => leader.ClassId == classId);
}
