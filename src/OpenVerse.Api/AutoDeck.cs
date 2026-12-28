using OpenVerse.Common;

namespace OpenVerse.Api;

public sealed class AutoDeck
{
    const int Size = 40;

    static readonly int SetCol = Array.IndexOf(CardMasterCodec.Columns, "card_set_id");
    static readonly int BaseCol = Array.IndexOf(CardMasterCodec.Columns, "base_card_id");

    readonly List<IntroDeck> _decks;
    readonly List<DefaultDeckBuilder.DefaultDeck> _starters;
    readonly Rotation _rotation;
    readonly Dictionary<int, (int Set, int Base)> _cards = [];

    public AutoDeck(IEnumerable<IntroDeck> decks, IEnumerable<DefaultDeckBuilder.DefaultDeck> starters, string cardCsv, string? loadIndex)
    {
        _decks = decks.ToList();
        _starters = starters.ToList();
        _rotation = new(loadIndex);
        foreach (var line in cardCsv.Split('\n'))
        {
            var fields = BaseCardIdMap.SplitCsv(line);
            if (fields.Count > BaseCol && int.TryParse(fields[0], out var id) && int.TryParse(fields[SetCol], out var set) && int.TryParse(fields[BaseCol], out var b))
                _cards[id] = (set, b);
        }
    }

    public int[] Finish(int format, int classId, int[] chosen)
    {
        var deck = chosen.Take(Size).ToList();
        foreach (var source in Sources(format, classId, deck))
            // The cards a deck runs three of matter most to it, so the single copies are the ones that get cut
            foreach (var copies in source.GroupBy(Base).OrderByDescending(g => g.Count()))
                foreach (var id in copies.Skip(deck.Count(c => Base(c) == copies.Key)))
                {
                    if (deck.Count == Size) return [.. deck];
                    deck.Add(id);
                }
        return [.. deck];
    }

    IEnumerable<int[]> Sources(int format, int classId, List<int> chosen)
    {
        var wanted = chosen.Select(Base).Distinct().ToList();
        return _decks.Where(d => d.Clan == classId && d.Format == (format == 1 ? 1 : 2) && Fits(d.CardIds, format))
            .OrderByDescending(d => d.CardIds.Select(Base).Intersect(wanted).Count())
            .ThenBy(_ => Random.Shared.Next())
            .Select(d => d.CardIds)
            .Concat(_starters.Where(s => s.ClassId == classId).Select(s => s.CardIdArray));
    }

    public bool Fits(IEnumerable<int> cards, int format) => cards.All(id => Usable(id, format));

    int Base(int id) => _cards.TryGetValue(id, out var card) ? card.Base : id;

    // The editor hangs on a card its master does not have
    bool Usable(int id, int format) =>
        _cards.TryGetValue(id, out var card) && (format != 1 || _rotation.Allows(card.Set, card.Base));
}
