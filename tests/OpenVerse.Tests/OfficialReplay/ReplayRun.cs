using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using OpenVerse.Battle;
using OpenVerse.Common;

namespace OpenVerse.Tests.OfficialReplay;

enum Side { Me, Opp }

// Asserted is false where the record cannot show the whole input, e.g. the opponent's charge targets
sealed record Mismatch(string Check, string Record, int Group, Side Side, int Idx, int CardId, int Expected, int Stated,
    string Note = "", bool Asserted = true);

sealed class ReplayTally
{
    public readonly SortedDictionary<string, int> Counts = new(StringComparer.Ordinal);
    public readonly List<Mismatch> Mismatches = new();
    public readonly List<string> Notes = new();

    public void Add(string key, int n = 1) => Counts[key] = Counts.GetValueOrDefault(key) + n;

    public void Merge(ReplayTally o)
    {
        foreach (var (k, v) in o.Counts) Add(k, v);
        Mismatches.AddRange(o.Mismatches);
        Notes.AddRange(o.Notes);
    }
}

// The record is the truth for the recorder's own plays, and what the official server told it for the opponent's. Only what
// rides the wire is rebuilt, and a play touched by anything else is skipped
sealed class ReplayRun
{
    const BindingFlags MF = BindingFlags.NonPublic | BindingFlags.Instance;
    static readonly MethodInfo Prepare = typeof(BattleHub).GetMethod("PrepareForPeer", MF)!;
    static readonly FieldInfo LedgerField = typeof(BattleHub).GetField("_ledger", MF)!;

    const int InDeck = 0, InHand = 10, OnField = 20, InCemetery = 30, Banished = 40, Nowhere = 50, FusionIngredient = 60;
    const int PrincessKnight = 115031020;
    const int HandLimit = 9;

    // ReplayOperationType
    const int MulliganEnd = 1, TurnStart = 2, TurnEnd = 4, Draw = 11, TokenDraw = 12, Play = 13, SummonToken = 15,
        SummonCard = 16, CostChange = 19, RemoveCostChange = 20, PowerUp = 21, SpellCharge = 25, Discard = 28,
        Evolve = 30, SkillEvolve = 31, Return = 32, CompFusion = 42, AttachSkill = 56,
        StatusPanel = 71;

    readonly ReplayRecord _rec;
    readonly Dictionary<int, CardCost> _costs;
    readonly BattleHub _hub;
    readonly Session _me, _opp;
    readonly ReplayTally _t = new();
    readonly Dictionary<Side, HashSet<int>> _hand = new() { [Side.Me] = new(), [Side.Opp] = new() };
    readonly Dictionary<Side, HashSet<int>> _field = new() { [Side.Me] = new(), [Side.Opp] = new() };
    readonly Dictionary<Side, Dictionary<int, string>> _untracked = new() { [Side.Me] = new(), [Side.Opp] = new() };
    readonly Dictionary<Side, Dictionary<int, int>> _seenId = new() { [Side.Me] = new(), [Side.Opp] = new() };
    readonly HashSet<int> _charged = new();
    readonly Dictionary<(Side, int), Stack<string>> _applied = new();
    readonly Dictionary<Side, int> _handDiff = new() { [Side.Me] = 0, [Side.Opp] = 0 };
    readonly Dictionary<Side, HashSet<int>> _outOfDeck = new() { [Side.Me] = new(), [Side.Opp] = new() };
    readonly Dictionary<Side, HashSet<int>> _drawnCost = new() { [Side.Me] = new(), [Side.Opp] = new() };
    int _group, _spellPlayed, _playedIdx;
    readonly HashSet<(Side, int)> _evolvedThisGroup = new();

    void Note(string what, int ix) => _t.Notes.Add($"{_rec.Label}/{_rec.BattleId}\tg{_group}\t{what}\tidx {ix}");

    public ReplayRun(ReplayRecord rec, Dictionary<int, CardCost> costs, Dictionary<int, int> baseIds, BattleDeckStore decks)
    {
        _rec = rec;
        _costs = costs;
        var sessions = new SessionManager();
        _hub = new BattleHub(sessions, decks, baseIds, costs);
        _me = NewSession(sessions, "me", rec.BattleId, "1");
        _opp = NewSession(sessions, "opp", rec.BattleId, "2");
    }

    static Session NewSession(SessionManager sessions, string id, string battle, string viewer)
    {
        var s = (Session)RuntimeHelpers.GetUninitializedObject(typeof(Session));
        void Set(string prop, object val) => typeof(Session).GetField($"<{prop}>k__BackingField", MF)!.SetValue(s, val);
        Set("Id", id);
        Set("BattleId", battle);
        Set("ViewerId", viewer);
        Set("RemoteIp", "");
        Set("Redraws", new Dictionary<int, int>());
        sessions.Add(s);
        return s;
    }

    Session Of(Side side) => side == Side.Me ? _me : _opp;

    static Side Other(Side side) => side == Side.Me ? Side.Opp : Side.Me;

    public ReplayTally Run()
    {
        SeedLedgers();
        Side? turn = null;
        for (var g = 0; g < _rec.Groups.Count; g++)
        {
            var grp = _rec.Groups[g];
            _group = g;
            _spellPlayed = _playedIdx = -1;
            _evolvedThisGroup.Clear();
            foreach (var r in grp)
                if (Type(r) == MulliganEnd) OpeningHand(r);
            if (grp.FirstOrDefault(r => Type(r) == TurnStart) is { } ts) turn = Int(ts["1"]) == 1 ? Side.Me : Side.Opp;
            if (turn is not { } sender) continue;
            var ol = new JsonArray();
            JsonObject? play = null;
            foreach (var r in grp) Emit(r, sender, ol, ref play);
            var uri = grp.Any(r => Type(r) == TurnStart) ? "TurnStart" : grp.Any(r => Type(r) == TurnEnd) ? "TurnEndActions" : "PlayActions";
            var body = new JsonObject { ["orderList"] = ol, ["type"] = 0 };
            int playIdx = 0, playId = 0;
            if (play is not null && uri == "PlayActions" && play["11"] is JsonObject ci && Int(ci["1"]) is int pi && Int(ci["0"]) is int pid)
            {
                body["type"] = 30;
                body["playIdx"] = playIdx = pi;
                playId = pid;
                // The server knows every deck card, so name the played one here. Other tests cover the relay's own naming
                var ledger = Ledger(sender);
                if (ledger.TryGetValue(pi, out var had) && had != pid) _t.Add("diag.ledger-had-another-id");
                ledger[pi] = pid;
            }
            Prepare.Invoke(_hub, [Of(sender), uri, body, null]);
            if (grp.LastOrDefault(r => Type(r) == StatusPanel) is { } panel) HandCount(panel, grp);
            if (playIdx > 0) Check(play!, sender, g, playIdx, playId, body);
        }
        return _t;
    }

    Dictionary<int, int> Ledger(Side side)
    {
        var all = (IDictionary<string, Dictionary<int, int>>)LedgerField.GetValue(_hub)!;
        return all.TryGetValue(Of(side).Id, out var m) ? m : all[Of(side).Id] = new Dictionary<int, int>();
    }

    // The relay knows the whole deck from the start, but a record names a card only once it is seen
    void SeedLedgers()
    {
        Side? turn = null;
        foreach (var grp in _rec.Groups)
            foreach (var r in grp)
            {
                var t = Type(r);
                if (t == TurnStart) turn = Int(r["1"]) == 1 ? Side.Me : Side.Opp;
                if (t == Play && turn is { } who && r["11"] is JsonObject ci) Seen(who, ci);
                if (t is Draw or TokenDraw or SummonToken or SummonCard or CompFusion && SideOf(r) is { } s)
                {
                    foreach (var c in Cards(r["12"])) Seen(s, c);
                    if (r["11"] is JsonObject fc) Seen(s, fc);
                }
                // RecordReturn writes the card only for the recorder's own cards
                if (t == Return)
                    foreach (var c in Cards(r["12"])) Seen(Side.Me, c);
            }
        foreach (var side in new[] { Side.Me, Side.Opp })
        {
            var ledger = Ledger(side);
            foreach (var (ix, id) in _seenId[side]) ledger[ix] = id;
        }
    }

    void Seen(Side side, JsonObject card)
    {
        if (Int(card["1"]) is int ix && Int(card["0"]) is int id && id > 0) _seenId[side].TryAdd(ix, id);
    }

    void OpeningHand(JsonObject r)
    {
        var side = Int(r["1"]) == 1 ? Side.Me : Side.Opp;
        var idx = side == Side.Me ? Cards(r["2"]).Select(c => Int(c["1"]) ?? 0).ToList() : Ints(r["3"]).ToList();
        if (idx.Count != 3) { _t.Add("diag.opening-hand-not-3"); return; }
        var redraws = Of(side).Redraws;
        for (var pos = 0; pos < 3; pos++) redraws[pos] = idx[pos];
        _hand[side] = new HashSet<int>(idx);
        _outOfDeck[side].UnionWith(idx);
    }

    void Emit(JsonObject r, Side sender, JsonArray ol, ref JsonObject? play)
    {
        var type = Type(r);
        switch (type)
        {
            case Draw or TokenDraw when SideOf(r) is { } owner:
                foreach (var c in Cards(r["12"]))
                    if (Int(c["1"]) is int ix)
                    {
                        var to = _hand[owner].Count >= HandLimit ? InCemetery : InHand;
                        if (type == TokenDraw)
                        {
                            if (Int(c["0"]) is int id && id > 0) ol.Add(Add(sender, owner, ix, id));
                            Move(ol, sender, owner, ix, Nowhere, to);
                        }
                        else
                        {
                            Move(ol, sender, owner, ix, InDeck, to);
                            if (to == InHand) DrawnCost(ol, sender, owner, ix, c);
                        }
                    }
                break;
            case Play when r["11"] is JsonObject ci && Int(ci["1"]) is int ix:
                play ??= r;
                var becomes = Int(r["49"]) is int morph && morph > 0 ? morph : Int(ci["0"]) ?? 0;
                var spell = _costs.TryGetValue(becomes, out var cc) && cc.CharType == 4;
                if (spell) _spellPlayed = ix;
                _playedIdx = ix;
                Move(ol, sender, sender, ix, InHand, spell ? InCemetery : OnField);
                break;
            case Evolve when r["11"] is JsonObject ci && Int(ci["1"]) is int ix:
                _evolvedThisGroup.Add((Int(ci["2"]) == 1 ? Side.Me : Side.Opp, ix));
                Evolution(ol, sender, Int(ci["2"]) == 1 ? Side.Me : Side.Opp, [ix]);
                PrincessKnightCount(ol, sender, Int(ci["2"]) == 1 ? Side.Me : Side.Opp, ix);
                break;
            case SkillEvolve when SideOf(r) is { } owner:
                var units = Cards(r["12"]).Select(c => Int(c["1"])).OfType<int>().ToList();
                if (units.Count > 0) Evolution(ol, sender, owner, units);
                foreach (var u in units) _evolvedThisGroup.Add((owner, u));
                foreach (var u in units) PrincessKnightCount(ol, sender, owner, u);
                break;
            // A banish that follows a return is written into the return's list too
            case Return:
                var banished = Names(r["40"]).ToHashSet();
                foreach (var (owner, ix) in Names(r["38"]))
                    if (!banished.Contains((owner, ix)))
                        Move(ol, sender, owner, ix, Where(owner, ix), _hand[owner].Count >= HandLimit ? InCemetery : InHand);
                break;
            case Discard:
                foreach (var (owner, ix) in Names(r["38"])) Move(ol, sender, owner, ix, InHand, InCemetery);
                break;
            case SummonCard when SideOf(r) is { } owner:
                foreach (var c in Cards(r["12"]))
                    if (Int(c["1"]) is int ix) Move(ol, sender, owner, ix, _hand[owner].Contains(ix) ? InHand : InDeck, OnField);
                break;
            // 90 is IsOverFlow, a token with no room on the board
            case SummonToken when SideOf(r) is { } owner:
                foreach (var c in Cards(r["12"]))
                    if (Int(c["1"]) is int ix && Int(c["90"]) != 1)
                    {
                        if (Int(c["0"]) is int id && id > 0) ol.Add(Add(sender, owner, ix, id));
                        Move(ol, sender, owner, ix, Nowhere, OnField);
                    }
                break;
            case CompFusion when SideOf(r) is { } owner:
                foreach (var c in Cards(r["12"]))
                    if (Int(c["1"]) is int ix) Move(ol, sender, owner, ix, InHand, FusionIngredient);
                break;
            case SpellCharge when Name(r["37"]) is { } src:
                SpellCharges(ol, sender, r, src);
                break;
            // 59 is IsSpellCharge, a discount the relay prices from the charges. NetworkSkill_cost_change.IsSend is false
            // while the card making the change sits in hand, so those plays go unchecked
            case CostChange when Int(r["59"]) != 1:
                if (Name(r["37"]) is not { } from) { foreach (var (owner, ix) in Names(r["38"])) Untrack(owner, ix, "cost-with-no-source"); break; }
                if (_hand[from.Owner].Contains(from.Idx))
                {
                    var why = Names(r["38"]).All(t => t == from) ? "cost-of-itself-in-hand" : "cost-by-a-card-in-hand";
                    foreach (var (owner, ix) in Names(r["38"])) Untrack(owner, ix, why);
                    break;
                }
                // one value for all of them or one for each
                var (adds, sets, nth) = (Ints(r["13"]).ToList(), Ints(r["14"]).ToList(), 0);
                foreach (var (owner, ix) in Names(r["38"]))
                {
                    int? Value(List<int> all) => all.Count == 0 ? null : all[Math.Min(nth, all.Count - 1)];
                    var text = Int(r["61"]) == 1 ? null : Value(adds) is int add ? "a" + add : Value(sets) is int set ? "s" + set : null;
                    nth++;
                    if (text is null) { Untrack(owner, ix, "cost-halved"); continue; }
                    ol.Add(CostAlter(sender, owner, ix, "add", text));
                    (_applied.TryGetValue((owner, ix), out var st) ? st : _applied[(owner, ix)] = new Stack<string>()).Push(text);
                }
                break;
            // The record has only a position, -1 once gone, and the wire wants a value, so take the last one put on
            case RemoveCostChange when Int(r["59"]) != 1:
                foreach (var (owner, ix) in Names(r["38"]))
                {
                    if (Ints(r["22"]).All(i => i < 0)) continue;
                    if (_applied.TryGetValue((owner, ix), out var st) && st.TryPop(out var last)) ol.Add(CostAlter(sender, owner, ix, "del", last));
                    else Untrack(owner, ix, "cost-removed");
                }
                break;
            case PowerUp:
                foreach (var (owner, ix) in Names(r["38"]))
                    if (_hand[owner].Contains(ix)) Untrack(owner, ix, "buff-in-hand");
                break;
            case AttachSkill:
                foreach (var (owner, ix) in Names(r["38"]))
                    if (_hand[owner].Contains(ix)) Untrack(owner, ix, "attach-in-hand");
                break;
        }
        // 39 is DestroyCardNameList and 40 BanishCardNameList, which ride on whatever record caused them
        foreach (var (owner, ix) in Names(r["39"]))
            if (Where(owner, ix) is var at && at != InCemetery) Move(ol, sender, owner, ix, at, InCemetery);
        foreach (var (owner, ix) in Names(r["40"]))
            if (Where(owner, ix) is var at && at != Banished) Move(ol, sender, owner, ix, at, Banished);
    }

    // The sender names every card it charges, but the record only those that spellboost and none of the opponent's, so the
    // targets come from the hand and the source's skill in the master
    void SpellCharges(JsonArray ol, Side sender, JsonObject r, (Side Owner, int Idx) src)
    {
        var adds = Ints(r["15"]).ToList();
        var listed = Names(r["38"]).ToList();
        int Listed(int i) => i < adds.Count ? adds[i] : adds.LastOrDefault();
        foreach (var (o, ix) in listed)
            if (Ledger(o).TryGetValue(ix, out var charged)) _charged.Add(charged);
        var shared = src.Owner == sender && src.Idx == _spellPlayed;
        if (shared) _spellPlayed = -1;
        var timing = src.Owner == sender && src.Idx == _playedIdx ? "when_play" : _evolvedThisGroup.Contains(src) ? "when_evolve" : null;
        var rule = shared ? (Units: false, Add: 1)
            : Ledger(src.Owner).TryGetValue(src.Idx, out var sid) ? ChargeRule(sid, timing, adds.Count > 0 ? adds[0] : null) : null;
        if (rule is not { } whole)
        {
            for (var i = 0; i < listed.Count; i++)
                if (Listed(i) is var v && v > 0) ol.Add(ChargeAlter(sender, listed[i].Owner, [listed[i].Idx], v));
            _t.Add("diag.charge-from-the-record");
            return;
        }
        var targets = _hand[src.Owner].Where(t => t != src.Idx && (!whole.Units || IsUnit(src.Owner, t))).Order().ToList();
        if (targets.Count > 0) ol.Add(ChargeAlter(sender, src.Owner, targets, whole.Add));
        // e.g. a card that counts a charge double
        for (var i = 0; i < listed.Count; i++)
            if (listed[i].Owner == src.Owner && targets.Contains(listed[i].Idx) && Listed(i) - whole.Add is var more && more > 0)
                ol.Add(ChargeAlter(sender, src.Owner, [listed[i].Idx], more));
        _t.Add(shared ? "diag.charge-from-a-spell" : "diag.charge-from-the-master");
    }

    bool IsUnit(Side owner, int ix) => Ledger(owner).TryGetValue(ix, out var id) && _costs.TryGetValue(id, out var cc) && cc.CharType == 1;

    // null when no single skill hits the whole hand by a fixed amount, and the record's own list has to do
    static (bool Units, int Add)? ChargeRule(int cardId, string? timing, int? listedAdd)
    {
        var skills = ChargeSkills.Value;
        if (!skills.TryGetValue(cardId, out var list) && !skills.TryGetValue(cardId - 1, out list)) return null;
        var fits = list.Where(k => timing is null ? k.Timing is not ("when_play" or "when_evolve") : k.Timing == timing).ToList();
        if (listedAdd is int seen && fits.Any(k => Whole(k) is { } w && w.Add != seen)) fits = fits.Where(k => Whole(k)?.Add == seen).ToList();
        var whole = fits.Select(Whole).Distinct().ToList();
        return whole.Count == 1 ? whole[0] : null;
    }

    static (bool Units, int Add)? Whole((string Timing, string Target, string Option) k)
    {
        var parts = k.Target.Split('&');
        if (!parts.Contains("character=me") || !(parts.Contains("target=hand") || parts.Contains("target=hand_other_self"))) return null;
        if (parts.Any(x => x.StartsWith("select_count") || x.StartsWith("random_count") || x.StartsWith("ability="))) return null;
        var units = parts.Contains("card_type=unit");
        if (!units && !parts.Contains("card_type=all")) return null;
        if (!k.Option.StartsWith("add_charge=") || !int.TryParse(k.Option["add_charge=".Length..], out var add)) return null;
        return (units, add);
    }

    static readonly Lazy<Dictionary<int, List<(string Timing, string Target, string Option)>>> ChargeSkills = new(() =>
    {
        var map = new Dictionary<int, List<(string, string, string)>>();
        if (Fixtures.DataDir() is not { } dir) return map;
        using var gz = new System.IO.Compression.GZipStream(File.OpenRead(Path.Combine(dir, "card_master_full.csv.gz")),
            System.IO.Compression.CompressionMode.Decompress);
        using var sr = new StreamReader(gz);
        sr.ReadLine();
        while (sr.ReadLine() is { } line)
        {
            var f = CsvFields(line);
            if (f.Count < 22 || !int.TryParse(f[0], out var id)) continue;
            var skill = f[17].Split(',');
            var timing = f[18].Split(',');
            var target = f[20].Split(',');
            var option = f[21].Split(',');
            for (var i = 0; i < skill.Length && i < timing.Length && i < target.Length && i < option.Length; i++)
            {
                var (sk, tm, tg, op) = (skill[i].Split("//"), timing[i].Split("//"), target[i].Split("//"), option[i].Split("//"));
                for (var j = 0; j < sk.Length; j++)
                    if (sk[j] == "spell_charge")
                        (map.TryGetValue(id, out var l) ? l : map[id] = new())
                            .Add((j < tm.Length ? tm[j] : tm[0], j < tg.Length ? tg[j] : "", j < op.Length ? op[j] : ""));
            }
        }
        return map;
    });

    static List<string> CsvFields(string line)
    {
        var fields = new List<string>();
        var sb = new System.Text.StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (quoted)
            {
                if (ch == '"' && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                else if (ch == '"') quoted = false;
                else sb.Append(ch);
            }
            else if (ch == '"') quoted = true;
            else if (ch == ',') { fields.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(ch);
        }
        fields.Add(sb.ToString());
        return fields;
    }

    static JsonObject ChargeAlter(Side sender, Side owner, List<int> idx, int add)
    {
        var a = new JsonArray();
        foreach (var i in idx) a.Add(i);
        return new JsonObject { ["alter"] = new JsonObject { ["idx"] = a, ["isSelf"] = owner == sender ? 1 : 0, ["type"] = "add", ["spellboost"] = "a" + add } };
    }

    int Where(Side owner, int ix) =>
        _hand[owner].Contains(ix) ? InHand : _field[owner].Contains(ix) ? OnField : _outOfDeck[owner].Contains(ix) ? InCemetery : InDeck;

    void Untrack(Side owner, int ix, string why) => _untracked[owner].TryAdd(ix, why);

    void Move(JsonArray ol, Side sender, Side owner, int ix, int from, int to)
    {
        ol.Add(new JsonObject
        {
            ["move"] = new JsonObject { ["idx"] = new JsonArray(ix), ["isSelf"] = owner == sender ? 1 : 0, ["from"] = from, ["to"] = to },
        });
        if (from == InHand) _hand[owner].Remove(ix);
        if (from == OnField) _field[owner].Remove(ix);
        if (to == InHand) _hand[owner].Add(ix);
        if (to == OnField) _field[owner].Add(ix);
        if (to == InDeck) _outOfDeck[owner].Remove(ix);
        else _outOfDeck[owner].Add(ix);
        // A card back from the board or back in the deck is a new one. Check clears a played one after reading it
        if (to is InHand && from is not (InDeck or InHand) || from is InHand && to is InDeck)
        {
            _untracked[owner].Remove(ix);
            _applied.Remove((owner, ix));
            _drawnCost[owner].Remove(ix);
        }
    }

    static JsonObject CostAlter(Side sender, Side owner, int ix, string type, string cost) => new()
    {
        ["alter"] = new JsonObject { ["idx"] = new JsonArray(ix), ["isSelf"] = owner == sender ? 1 : 0, ["type"] = type, ["cost"] = cost },
    };

    static JsonObject Add(Side sender, Side owner, int ix, int id) => new()
    {
        ["add"] = new JsonObject { ["idx"] = new JsonArray(ix), ["isSelf"] = owner == sender ? 1 : 0, ["card"] = new JsonObject { ["cardId"] = id } },
    };

    static void Evolution(JsonArray ol, Side sender, Side owner, List<int> units)
    {
        var idx = new JsonArray();
        foreach (var u in units) idx.Add(u);
        ol.Add(new JsonObject { ["evolution"] = new JsonObject { ["idx"] = idx, ["isSelf"] = owner == sender ? 1 : 0 } });
    }

    // The sender's alter names every other card in hand, and the record only the recorder's own that have a union burst
    void PrincessKnightCount(JsonArray ol, Side sender, Side owner, int ix)
    {
        if (!Ledger(owner).TryGetValue(ix, out var id) || id is not (PrincessKnight or PrincessKnight + 1)) return;
        var idx = new JsonArray();
        foreach (var t in _hand[owner].Order())
            if (t != ix) idx.Add(t);
        if (idx.Count == 0) return;
        ol.Add(new JsonObject { ["alter"] = new JsonObject { ["idx"] = idx, ["isSelf"] = owner == sender ? 1 : 0, ["type"] = "add", ["unionburst"] = "a+2" } });
        _t.Add("diag.princess-knight-alter");
    }

    // A cost changed in the deck shows only once drawn, and is checked apart since it only copies the record back
    void DrawnCost(JsonArray ol, Side sender, Side owner, int ix, JsonObject card)
    {
        if (Int(card["4"]) is not int cost || !Ledger(owner).TryGetValue(ix, out var id) || !_costs.TryGetValue(id, out var cc)) return;
        if (cost == cc.BaseCost) return;
        ol.Add(new JsonObject { ["alter"] = new JsonObject { ["idx"] = new JsonArray(ix), ["isSelf"] = owner == sender ? 1 : 0, ["type"] = "add", ["cost"] = "s" + cost } });
        _t.Add("diag.drawn-at-another-cost");
        _drawnCost[owner].Add(ix);
    }

    // The hand list (UpdateHandInfo) can lag a draw by a group, but the status panel is current when the group ends
    void HandCount(JsonObject panel, IReadOnlyList<JsonObject> grp)
    {
        foreach (var (side, key) in new[] { (Side.Me, "71"), (Side.Opp, "72") })
        {
            if (panel[key] is not JsonObject info || Int(info["47"]) is not int count) continue;
            var diff = _hand[side].Count - count;
            _t.Add(diff == 0 ? $"diag.hand-count.{side}.match" : $"diag.hand-count.{side}.differs");
            if (diff != _handDiff[side])
                Note($"hand count {side} now off by {diff} after types {string.Join(",", grp.Select(Type).Where(t => t is not (81 or 74 or 77 or 67 or 72 or 76 or 79 or 80 or 78 or 71 or 73 or 66)))}", 0);
            _handDiff[side] = diff;
        }
    }

    void Check(JsonObject r, Side side, int g, int idx, int cardId, JsonObject body)
    {
        var ci = (JsonObject)r["11"]!;
        var entry = (body["knownList"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(e => Int(e["idx"]) == idx && Int(e["isSelf"]) == 0);
        if (entry is null) { _t.Add("play.unnamed"); return; }
        _t.Add($"play.{side}");
        _costs.TryGetValue(cardId, out var cc);
        var key = _rec.Label + "/" + _rec.BattleId;
        // plain is the value when nothing changed, which the relay gets right by saying nothing
        void Compare(string check, int expected, int stated, string note = "", int plain = 0, bool asserted = true)
        {
            _t.Add($"{check}.{side}.checked");
            if (expected != stated) _t.Mismatches.Add(new Mismatch(check, key, g, side, idx, cardId, expected, stated, note, asserted));
            else _t.Add(expected == plain ? $"{check}.{side}.match-plain" : $"{check}.{side}.match");
        }

        // A choice or accelerate reaches the peer as the card it became, which carries counts of its own
        var transformed = Int(r["49"]) is int morph && morph > 0;
        if (transformed) _t.Add("count.skip.transform");
        else Counts(ci, entry, cc, (check, expected, stated, note, plain) => Compare(check, expected, stated, note, plain));
        // The record lists charges only for cards that read them, so the rest are checked apart
        var charge = Math.Max(0, Int(ci["91"]) ?? 0);
        var statedCharge = Int(entry["spellboost"]) ?? 0;
        var reads = _charged.Contains(cardId) || cc.SpellboostStep > 0 || cc.OddChargeStep > 0 || cc.EvenChargeAtk > 0;
        if (!transformed && (charge > 0 || statedCharge > 0))
            Compare(reads ? "spellboost" : "spellboost-unread", charge, statedCharge, asserted: reads && side == Side.Me);
        if (side != Side.Me) return;

        var why = _untracked[side].GetValueOrDefault(idx);
        _untracked[side].Remove(idx);
        if (transformed) { _t.Add("cost.skip.transform"); return; }
        // 9 is ExecutedFixedUseCostIndex, so paid would be an enhance or another fixed price
        if (ci.ContainsKey("9")) { _t.Add("cost.skip.enhance"); return; }
        if (why is not null) { _t.Add($"cost.skip.{why}"); return; }
        if (Int(r["16"]) is not int paid) { _t.Add("cost.skip.no-paid"); return; }
        if (cc.BaseCost < 0 || !_costs.ContainsKey(cardId)) { _t.Add("cost.skip.not-in-master"); return; }
        Compare(_drawnCost[side].Remove(idx) ? "cost-drawn" : "cost", paid, Int(entry["cost"]) ?? cc.BaseCost, plain: cc.BaseCost);
    }

    // A count stated on a card without one changes nothing, so it is not a mismatch
    void Counts(JsonObject ci, JsonObject entry, CardCost cc, Action<string, int, int, string, int> compare)
    {
        int? ub = NegSum(ci["11"]), sba = NegSum(ci["12"]), ssba = NegSum(ci["13"]);
        var statedUb = Int(entry["unionburst"]) ?? 0;
        var statedSb = Int(entry["skyboundArt"]) ?? 0;
        if (cc.CountOnEvolve.HasFlag(CountOnEvolve.UnionBurst) || ub is not null) compare("unionburst", ub ?? 0, statedUb, "", 0);
        else if (statedUb != 0) _t.Add("info.unionburst-on-a-card-without-one");
        if ((cc.CountOnEvolve & (CountOnEvolve.SkyboundArt | CountOnEvolve.SuperSkyboundArt)) != 0 || sba is not null || ssba is not null)
            compare("skyboundArt", sba ?? ssba ?? 0, statedSb, sba is int a && ssba is int b && a != b ? $"super {b}" : "", 0);
        else if (statedSb != 0) _t.Add("info.skybound-on-a-card-without-one");
    }

    static int Type(JsonObject r) => Int(r["0"]) ?? -1;

    static Side? SideOf(JsonObject r) => Int(r["1"]) switch { 1 => Side.Me, 0 => Side.Opp, _ => null };

    static IEnumerable<JsonObject> Cards(JsonNode? n) => n as JsonArray is { } a ? a.OfType<JsonObject>() : [];

    static IEnumerable<int> Ints(JsonNode? n) => n as JsonArray is { } a ? a.Select(Int).OfType<int>() : [];

    static IEnumerable<(Side Owner, int Idx)> Names(JsonNode? n)
    {
        if (n is not JsonArray a) yield break;
        foreach (var v in a)
            if (v is JsonValue jv && jv.TryGetValue<string>(out var s) && s.Length > 1 && s[0] is 'p' or 'e' && int.TryParse(s[1..], out var ix))
                yield return (s[0] == 'p' ? Side.Me : Side.Opp, ix);
    }

    static (Side Owner, int Idx)? Name(JsonNode? n) =>
        n is JsonValue v && v.TryGetValue<string>(out var s) ? Names(new JsonArray(s)).Select(x => ((Side, int)?)x).FirstOrDefault() : null;

    static int? NegSum(JsonNode? n) => n is JsonArray a && a.Count > 0 ? -a.Select(Int).OfType<int>().Sum() : null;

    static int? Int(JsonNode? n) => n is JsonValue v && v.TryGetValue<int>(out var i) ? i : null;
}
