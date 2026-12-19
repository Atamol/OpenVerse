using System.Text.Json.Nodes;
using OpenVerse.Common;

namespace OpenVerse.Battle;

// Card values come off the sender's twin. The relay's own trackers fill in where it cannot, and
// OPENVERSE_RELAY_SOURCE=hand puts them in charge
public static class RelaySource
{
    internal static bool HandSourced =
        string.Equals(Environment.GetEnvironmentVariable("OPENVERSE_RELAY_SOURCE")?.Trim(), "hand", StringComparison.OrdinalIgnoreCase);

    const int Deck = 0, Hand = 10, Field = 20, Cemetery = 30, Banish = 40, Riding = 70, Unite = 90;
    const int Placeholder = Engine.MirrorPair.Dummy;

    static readonly string[] Stats = ["setAtk", "addAtk", "setLife", "addLife"];

    public static List<int> Gather(JsonObject body)
    {
        var r = new List<int>();
        void Add(int ix) { if (ix > 0 && !r.Contains(ix)) r.Add(ix); }
        bool Mine(JsonObject o) => (AsInt(o["isSelf"]) ?? 1) == 1;
        if (AsInt(body["type"]) is 20 or 21 or 30 or 31 or 40 && AsInt(body["playIdx"]) is int p) Add(p);
        if (body["oppoTargetList"] is JsonArray tl)
            foreach (var t in tl)
                if (t is JsonObject to && (AsInt(to["isSelf"]) ?? 0) == 1 && AsInt(to["targetIdx"]) is int i) Add(i);
        if (body["orderList"] is JsonArray ol)
            foreach (var o in ol)
            {
                if (o is not JsonObject oo) continue;
                if (oo["fusion"] is JsonObject fu && Mine(fu))
                    foreach (var ix in Idx(fu["ingredients"])) Add(ix);
                if (oo["move"] is JsonObject mv && Mine(mv))
                {
                    var idxs = Idx(mv["idx"] ?? mv["idxList"]).ToList();
                    if (AsInt(mv["to"]) is Field or Cemetery or Banish or Riding or Unite) idxs.ForEach(Add);
                    if (mv["is_open"] is JsonArray open && AsInt(mv["from"]) is Deck or Hand)
                        foreach (var pos in open)
                            if (AsInt(pos) is int at && at >= 0 && at < idxs.Count) Add(idxs[at]);
                }
                if (oo["openMyCards"] is JsonObject om)
                    foreach (var ix in Idx(om["idx"])) Add(ix);
            }
        if (body["uList"] is JsonArray ul)
            foreach (var u in ul)
                if (u is JsonObject uo && Mine(uo) && AsInt(uo["from"]) is Deck or Hand)
                    foreach (var ix in Idx(uo["idxList"] ?? uo["idx"])) Add(ix);
        return r;
    }

    public static HashSet<int> Added(JsonObject body)
    {
        var r = new HashSet<int>();
        if (body["orderList"] is JsonArray ol)
            foreach (var o in ol)
                if (o is JsonObject oo && oo["add"] is JsonObject add && (AsInt(add["isSelf"]) ?? 1) == 1)
                    foreach (var ix in Idx(add["idx"])) r.Add(ix);
        return r;
    }

    public sealed class Ctx
    {
        public readonly bool Usable;
        // The snapshot timed out. Each later question would wait out a budget of its own, so they all share one more
        public readonly bool Unanswered;
        // The live board cannot answer instead, since it may already have started the turn
        public readonly bool NoStandIn;
        public readonly string Why;
        public readonly Dictionary<int, JsonObject> Pre;
        public int Entries, Compared, Disagreed, HandOnly, TwinOnly, FellBack, Born, Seen;
        readonly Action<string> _say;
        readonly ISet<int> _born;
        readonly long _askUntil;
        readonly int _timeouts;

        public bool Touched => Entries + Compared + HandOnly + TwinOnly + FellBack > 0;

        public Ctx(Dictionary<int, JsonObject>? pre, Action<string> say, string why = "", bool unanswered = false,
                   bool noStandIn = false, int timeouts = 0, ISet<int>? born = null)
        {
            _born = born ?? new HashSet<int>();
            Usable = pre is not null;
            Unanswered = unanswered;
            NoStandIn = unanswered || noStandIn;
            Pre = pre ?? new Dictionary<int, JsonObject>();
            Why = why;
            _say = say;
            _timeouts = timeouts;
            if (unanswered) _askUntil = Environment.TickCount64 + Engine.ShadowMirror.AnswerBudgetMs;
        }

        // The timeout count decides too, since the clock alone can leave a few ms after a question timed out
        public int AskBudget(int timeouts) =>
            !Unanswered ? Engine.ShadowMirror.AnswerBudgetMs
            : timeouts > _timeouts ? 0
            : (int)Math.Max(0, _askUntil - Environment.TickCount64);

        public int? CardIdOf(int ix) => Usable && Pre.TryGetValue(ix, out var p) ? AsInt(p["cardId"]) : null;

        public int? ZoneOf(int ix) => Usable && Pre.TryGetValue(ix, out var p) ? AsInt(p["zone"]) : null;

        public JsonObject? Twin(int ix, int cardId)
        {
            Entries++;
            var p = Usable ? Pre.GetValueOrDefault(ix) : null;
            if (p is not null && (cardId is <= 0 or Placeholder || AsInt(p["cardId"]) == cardId) && AsInt(p["zone"]) is Deck or Hand)
                return p;
            // Neither is a hole in the snapshot. The receiver keeps a card it saw on the field or banished, but rebuilds
            // one from the cemetery
            if (Usable && p is null && _born.Contains(ix)) Born++;
            else if (p is not null && AsInt(p["cardId"]) == cardId && AsInt(p["zone"]) is Field or Banish) Seen++;
            else FellBack++;
            return null;
        }

        public void Say(string line) => _say(line);

        public void Compare(int ix, int cardId, string key, string? hand, string? twin, bool asSet = false, string? kinds = null)
        {
            if (twin is { } t && kinds is { } k) (twin, kinds) = WithoutOwnBuffs(t, k);
            if (hand is null && twin is null) return;
            if (hand is not null && twin is not null)
            {
                Compared++;
                if (Same(key, hand, twin, asSet, kinds)) return;
                Disagreed++;
            }
            else if (hand is null) TwinOnly++;
            else HandOnly++;
            _say($"hand vs twin idx={ix} card={cardId} key={key}: hand {hand ?? "-"} twin {twin ?? "-"}");
        }

        public void CompareEntry(int ix, int cardId, JsonObject hand, JsonObject sent, IEnumerable<string> keys, string? kinds)
        {
            foreach (var k in keys)
                Compare(ix, cardId, k, Text(hand[k]), Text(sent[k]), asSet: k == "tribe", kinds: k == "attachTarget" ? kinds : null);
        }

        public void Report(string uri) =>
            _say(Usable
                ? $"source twin uri={uri} compared={Compared} disagreed={Disagreed} handOnly={HandOnly} twinOnly={TwinOnly} fellback={FellBack}" +
                  (Born + Seen > 0 ? $" born={Born} seen={Seen}" : "")
                : $"source hand-fallback uri={uri} compared=0 disagreed=0 handOnly=0 twinOnly=0 fellback={FellBack} ({Why})");
    }

    public static (List<string> Hand, List<string> Twin) State(JsonObject entry, JsonObject twin, CardCost? cc, bool withCost)
    {
        var hand = new List<string>();
        var spoke = new List<string>();
        if (withCost)
        {
            if (AsInt(twin["cost"]) is int c && c >= 0) { entry["cost"] = c; spoke.Add("cost"); }
            else hand.Add("cost");
        }
        if (twin.ContainsKey("spellboost"))
        {
            if (AsInt(twin["spellboost"]) is int sb && sb > 0) entry["spellboost"] = sb;
            spoke.Add("spellboost");
        }
        else hand.Add("spellboost");

        // ReplaceReceivedCard starts from the master, puts the set on and the add over it
        if (cc is { BaseAtk: >= 0, BaseLife: >= 0 } k && AsInt(twin["atkAll"]) is int atkAll && AsInt(twin["maxLife"]) is int maxLife
            && maxLife > 0)
        {
            var atkSet = AsInt(twin["atkSet"]);
            var lifeSet = AsInt(twin["lifeSet"]);
            if (atkSet is int sa) entry["setAtk"] = sa;
            if (atkAll - (atkSet ?? k.BaseAtk) is var addAtk && addAtk != 0) entry["addAtk"] = addAtk;
            if (lifeSet is int sl) entry["setLife"] = sl;
            if (maxLife - (lifeSet ?? k.BaseLife) is var addLife && addLife != 0) entry["addLife"] = addLife;
            spoke.AddRange(Stats);
        }
        else hand.AddRange(Stats);

        if (AsInt(twin["ub"]) is int ub)
        {
            if (ub > 0) entry["unionburst"] = ub;
            spoke.Add("unionburst");
        }
        else hand.Add("unionburst");

        // The receiver lowers both by the one number
        if (AsInt(twin["sky"]) is int sky && AsInt(twin["superSky"]) is int super && super == sky)
        {
            if (sky > 0) entry["skyboundArt"] = sky;
            spoke.Add("skyboundArt");
        }
        else hand.Add("skyboundArt");

        if (twin.ContainsKey("atkAll") && AsInt(twin["attachUnknown"]) is not > 0)
        {
            if (Text(twin["attachAll"]) is { Length: > 0 } all) entry["attachTarget"] = all;
            spoke.Add("attachTarget");
        }
        else hand.Add("attachTarget");

        if (twin.ContainsKey("atkAll"))
        {
            if (Text(twin["tribeSkin"]) is { Length: > 0 } tribe) entry["tribe"] = tribe;
            if (AsInt(twin["clanSkin"]) is int clan) entry["clan"] = clan;
            spoke.Add("tribe");
            spoke.Add("clan");
        }
        else { hand.Add("tribe"); hand.Add("clan"); }
        return (hand, spoke);
    }

    // The receiver matches a question by these. isInvoke tells a skill another card set off again from its first run
    public static JsonObject Row(JsonObject question)
    {
        var row = new JsonObject { ["idx"] = question["idx"]?.DeepClone() };
        foreach (var key in new[] { "skillIdx", "skillCount", "isInvoke" })
            if (question[key] is { } v) row[key] = v.DeepClone();
        return row;
    }

    // Keep the order asked, since the receiver tells two slots of one skill apart by it. A yes/no question is only asked
    // once the skill passed, so it is always yes
    public static List<JsonObject> Answers(List<(JsonObject Spec, string Type)> specs, JsonArray? twinRows,
        Func<JsonObject, int?> count, Ctx ctx, int playIdx, Func<int, int> cardIdOf, ISet<string> yesNo,
        out (int Twin, int Hand, int YesNo, int Unanswered, int Muted) tally)
    {
        tally = default;
        string Key(int? idx, JsonNode? skillIdx, JsonNode? skillCount, string type) =>
            $"{idx ?? playIdx}|{AsInt(skillIdx) ?? -1}|{AsInt(skillCount) ?? -1}|{type}";
        var pool = new Dictionary<string, Queue<JsonObject>>();
        foreach (var a in twinRows?.OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>())
        {
            var type = new[] { "activate", "count", "param", "callCount" }.FirstOrDefault(a.ContainsKey) ?? "";
            var k = Key(AsInt(a["idx"]), a["skillIdx"], a["skillCount"], type);
            (pool.TryGetValue(k, out var q) ? q : pool[k] = new Queue<JsonObject>()).Enqueue(a);
        }

        var rows = new List<JsonObject>();
        foreach (var (sc, type) in specs)
        {
            var row = Row(sc);
            if (yesNo.Contains(type))
            {
                row["activate"] = 1;
                rows.Add(row);
                tally.YesNo++;
                continue;
            }
            var hand = count(sc);
            var twin = pool.TryGetValue(Key(AsInt(sc["idx"]), sc["skillIdx"], sc["skillCount"], type), out var tq) && tq.Count > 0
                ? tq.Dequeue() : null;
            var idx = AsInt(sc["idx"]) ?? playIdx;
            ctx.Compare(idx, cardIdOf(idx), $"count:{type}", hand?.ToString(), Text(twin?[type]));
            if (twin is not null)
            {
                tally.Twin++;
                // The peer does the same with no answer at all
                if (AsInt(twin["activate"]) == 0) tally.Muted++;
                else
                {
                    if (row["isInvoke"] is { } again) twin["isInvoke"] = again.DeepClone();
                    rows.Add(twin);
                }
            }
            else if (hand is int v)
            {
                ctx.FellBack++;
                tally.Hand++;
                row[type] = v;
                rows.Add(row);
            }
            else tally.Unanswered++;
        }
        // answers the twin keyed some other way than the question
        foreach (var a in pool.Values.SelectMany(q => q))
            if (AsInt(a["activate"]) != 0) rows.Add(a);
        return rows;
    }

    // 's' marks a card's own buff, which no wire carries and the trackers cannot know
    static (string? Twin, string Kinds) WithoutOwnBuffs(string twin, string kinds)
    {
        var all = twin.Split(',');
        if (kinds.Length != all.Length || !kinds.Contains('s')) return (twin, kinds);
        var rest = all.Where((_, i) => kinds[i] != 's').ToArray();
        return (rest.Length == 0 ? null : string.Join(",", rest), kinds.Replace("s", ""));
    }

    // The receiver attaches the 'a' codes in list order and only looks the buff numbers up, so only the codes are ordered
    static bool Same(string key, string hand, string twin, bool asSet, string? kinds)
    {
        if (hand == twin) return true;
        if (asSet) return hand.Split(',').ToHashSet().SetEquals(twin.Split(','));
        if (key != "attachTarget" || kinds is null) return false;
        var h = hand.Split(',').ToList();
        var t = twin.Split(',');
        if (kinds.Length != t.Length) return false;
        var attaches = t.Where((_, i) => kinds[i] == 'a').ToList();
        var spare = new List<string>(attaches);
        var handAttaches = h.Where(x => spare.Remove(x)).ToList();
        return handAttaches.SequenceEqual(attaches)
               && h.OrderBy(x => x, StringComparer.Ordinal).SequenceEqual(t.OrderBy(x => x, StringComparer.Ordinal));
    }

    public static string? Text(JsonNode? n) => n is JsonValue v
        ? v.TryGetValue<string>(out var s) ? s : v.TryGetValue<int>(out var i) ? i.ToString() : v.ToJsonString()
        : n?.ToJsonString();

    static int? AsInt(JsonNode? n) => n is JsonValue v && v.TryGetValue<int>(out var i) ? i : null;

    static IEnumerable<int> Idx(JsonNode? node)
    {
        if (node is JsonArray arr)
            foreach (var e in arr) { if (AsInt(e) is int i) yield return i; }
        else if (AsInt(node) is int one) yield return one;
    }
}
