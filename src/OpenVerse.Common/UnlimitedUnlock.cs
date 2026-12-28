using System.Text;

namespace OpenVerse.Common;

// The deck size and the usual copy cap are constants in the client, and these are the only per-card overrides it reads
public static class UnlimitedUnlock
{
    public const int MaxCopies = 40;

    static readonly int ResurgentCol = Array.IndexOf(CardMasterCodec.Columns, "IsResurgentCard");
    static readonly int BaseCardIdCol = Array.IndexOf(CardMasterCodec.Columns, "base_card_id");

    // IsAvailableFormat and GetSameKindNumMaxInFormat both read this column, so clearing it is the whole unlock
    public static string ClearResurgent(string csv)
    {
        if (ResurgentCol < 0) return csv;
        var sb = new StringBuilder(csv.Length);
        var first = true;
        foreach (var line in csv.Split('\n'))
        {
            if (!first) sb.Append('\n');
            first = false;
            var (start, end) = FieldRange(line, ResurgentCol);
            if (start < 0 || (end - start == 1 && line[start] == '0')) sb.Append(line);
            else sb.Append(line, 0, start).Append('0').Append(line, end, line.Length - end);
        }
        return sb.ToString();
    }

    // The list is meant for nerfs, but the client never checks that the count is below the usual 3
    public static string RestrictedListJson(string csv, int copies = MaxCopies)
    {
        if (BaseCardIdCol < 0) return "{}";
        var ids = new SortedSet<int>();
        foreach (var line in csv.Split('\n'))
        {
            var (start, end) = FieldRange(line, BaseCardIdCol);
            if (start >= 0 && int.TryParse(line.AsSpan(start, end - start), out var id) && id > 0) ids.Add(id);
        }
        var sb = new StringBuilder("{");
        var first = true;
        foreach (var id in ids)
        {
            if (!first) sb.Append(',');
            first = false;
            sb.Append('"').Append(id).Append("\":").Append(copies);
        }
        return sb.Append('}').ToString();
    }

    // The voice columns are quoted and hold commas, so a plain Split lands on the wrong field
    public static (int Start, int End) FieldRange(string line, int index)
    {
        var field = 0;
        var start = 0;
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '"') quoted = !quoted;
            else if (c == ',' && !quoted)
            {
                if (field == index) return (start, i);
                field++;
                start = i + 1;
            }
        }
        return field == index && start < line.Length ? (start, line.Length) : (-1, -1);
    }
}
