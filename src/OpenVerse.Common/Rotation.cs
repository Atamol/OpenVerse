using System.Text.Json;

namespace OpenVerse.Common;

public sealed class Rotation
{
    readonly HashSet<int> _sets = [], _reprints = [];

    public Rotation(string? loadIndex)
    {
        if (loadIndex is null) return;
        using var doc = JsonDocument.Parse(loadIndex);
        _sets.UnionWith(doc.RootElement.GetProperty("rotation_card_set_id_list").EnumerateArray().Select(e => e.GetProperty("card_set_id").GetInt32()));
        _reprints.UnionWith(doc.RootElement.GetProperty("reprinted_base_card_ids").EnumerateArray().Select(e => e.GetInt32()));
    }

    public bool Allows(int cardSetId, int baseCardId) => _sets.Contains(cardSetId) || _reprints.Contains(baseCardId);
}
