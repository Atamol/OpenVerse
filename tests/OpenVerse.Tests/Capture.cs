using System.Text.Json.Nodes;
using OpenVerse.Engine;

namespace OpenVerse.Tests;

static class Capture
{
    public const string SelfSession = "8ec5668bd6ed";
    public const int DeckSize = 40;

    // The capture is older than MirrorPair.Dummy, so its unnamed cards still carry this id
    public const int WireFiller = 100111010;

    public sealed record Row(int Line, string To, string Uri, JsonObject Body)
    {
        public bool Relayed => Uri is "TurnStart" or "PlayActions" or "TurnEndActions" or "TurnEnd" or "TurnEndFinal"
                                  or "SelectSkill" or "SelectObject";
        // A relayed message comes from the peer of whoever it went to
        public bool IsPlayer => (Relayed ? (To == SelfSession ? "peer" : SelfSession) : To) == SelfSession;
    }

    public static string? Csv() => Fixtures.CardMasterCsv();

    public static List<Row>? Rows()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "assets", "battle_capture.tsv");
        if (!File.Exists(path)) return null;
        var rows = new List<Row>();
        var line = 0;
        foreach (var raw in File.ReadAllLines(path))
        {
            line++;
            var p = raw.Split('\t');
            if (p.Length < 3 || p[1].Length == 0 || p[2].Length == 0) continue;
            if (JsonNode.Parse(p[2]) is JsonObject body) rows.Add(new Row(line, p[0], p[1], body));
        }
        return rows;
    }

    public static int Int(JsonNode? n) => n is JsonValue v && v.TryGetValue<int>(out var i) ? i : 0;

    public static (int[] self, int[] oppo) Decks(List<Row> rows)
    {
        Dictionary<int, int> self = new(), oppo = new();

        static void Put(Dictionary<int, int> d, int idx, int cardId)
        {
            if (idx <= 0 || idx > DeckSize || cardId <= 0 || cardId == WireFiller) return;
            d.TryAdd(idx, cardId);
        }

        foreach (var r in rows)
        {
            // Deal, Swap and Ready answer the recipient, so isSelf 1 is the recipient's own card
            var owner = r.To == SelfSession ? self : oppo;
            if (r.Body["cards"] is JsonArray cards)
                foreach (var c in cards.OfType<JsonObject>())
                    if (Int(c["isSelf"]) == 1) Put(owner, Int(c["idx"]), Int(c["cardId"]));

            var side = r.IsPlayer ? self : oppo;
            if (r.Body["knownList"] is JsonArray kl)
                foreach (var e in kl.OfType<JsonObject>()) Put(side, Int(e["idx"]), Int(e["cardId"]));
            if (r.Body["uList"] is JsonArray ul)
                foreach (var e in ul.OfType<JsonObject>())
                    if (e["cardId"] is not null && e["idxList"] is JsonArray idxs && idxs.Count > 0)
                        Put(side, Int(idxs[0]), Int(e["cardId"]));
        }

        // WireFiller will not do here, since it is ウォーターフェアリー and would bring a Last Words the client never had
        static int[] Build(Dictionary<int, int> known) =>
            [.. Enumerable.Range(1, DeckSize).Select(i => known.GetValueOrDefault(i, MirrorPair.Dummy))];

        return (Build(self), Build(oppo));
    }

    public static (int[] self, int[] oppo) Hands(List<Row> rows)
    {
        int[] self = [1, 2, 3], oppo = [1, 2, 3];
        foreach (var r in rows.Where(r => r.Uri is "Deal" or "Swap"))
        {
            var h = r.To == SelfSession ? self : oppo;
            if (r.Body["cards"] is not JsonArray cards) continue;
            foreach (var c in cards.OfType<JsonObject>())
            {
                if (Int(c["isSelf"]) != 1) continue;
                var pos = Int(c["pos"]);
                if (pos is >= 0 and < 3) h[pos] = Int(c["idx"]);
            }
        }
        return (self, oppo);
    }
}
