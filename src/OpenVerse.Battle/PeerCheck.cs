using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Text.Json.Nodes;
using OpenVerse.Common;
using OpenVerse.Engine;

namespace OpenVerse.Battle;

// Known kinds of difference between the receiver's twin and the owner's get a class, so a new one shows up as unexplained
public static class PeerCheck
{
    public const string Unexplained = "unexplained";

    // The relay's last word to the peer on a card. Was is the owner's own price then, set only where Cost is a lasting price
    public readonly record struct Naming(int CardId, int? Cost, int? Was, int Message);

    public sealed record Facts(ImmutableDictionary<int, Naming> Named, ImmutableHashSet<int> Fused,
                               ImmutableDictionary<int, (int CardId, int Message)> Turned)
    {
        public static readonly Facts None = new(ImmutableDictionary<int, Naming>.Empty, ImmutableHashSet<int>.Empty,
                                                ImmutableDictionary<int, (int, int)>.Empty);
    }

    public readonly record struct Diff(string Owner, string Key, string? Own, string? Seen)
    {
        // The self-play card check joins on this, so the format has to match
        public string Id => $"{Owner}|{Key}|{Own}|{Seen}";
    }

    // Outside the board and the leader the receiver may not know a card, so only its own keys count. A ? is a face-down card
    public static List<Diff> Compare(string owner, IReadOnlyDictionary<string, string> own, IReadOnlyDictionary<string, string> seen,
                                     out int compared)
    {
        var diffs = new List<Diff>();
        compared = 0;
        foreach (var k in seen.Keys.Concat(own.Keys.Where(k => k.StartsWith("field.") || k.StartsWith("leader."))).Distinct())
        {
            var o = own.GetValueOrDefault(k);
            var v = seen.GetValueOrDefault(k);
            compared++;
            if (o == v || k.Count(ch => ch == '.') == 1 && k.EndsWith(".order") && SameOrder(o, v)) continue;
            diffs.Add(new Diff(owner, k, o, v));
        }
        return diffs;
    }

    static bool SameOrder(string? own, string? seen)
    {
        if (own is null || seen is null) return false;
        var a = own.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var b = seen.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return a.Length == b.Length && a.Zip(b).All(x => x.Second == "?" || x.First == x.Second);
    }

    static readonly string[] Powered = ["buffs", "buffs.order", "buffs.all", "atk", "life", "maxLife", "buffCount", "buffLifeCount"];

    public static string Classify(Diff d, IReadOnlyDictionary<string, string> own, IReadOnlyDictionary<string, string> seen,
                                  Facts facts, IReadOnlyDictionary<int, CardCost> cards, int message, IReadOnlySet<int> compared,
                                  IReadOnlyDictionary<int, int>? bases = null)
    {
        var (zone, idx, field) = Split(d.Key);
        var kind = field.Split('.')[0];
        var (o, v) = (Items(d.Own), Items(d.Seen));
        bool TargetsHand(string creator) => int.TryParse(creator, out var id) && cards.TryGetValue(id, out var c) && c.TargetsHand;

        // ReplaceBuffInfoList keeps what the dead card was buffed with, which its owner drops
        if (zone is "cemetery" or "banish" && field == "buffs" && Minus(o, v).Count == 0 && Minus(v, o).Count > 0)
            return "K4 grave buffs";
        // IsPrivateCard hangs an effect aimed at its owner's hand on every card of the opponent's hand
        if (zone == "hand" && kind is "attach" or "skills" or "buffs" && Minus(o, v).Count == 0
            && Minus(v, o) is { Count: > 0 } extra && extra.All(x => TargetsHand(Creator(x))))
            return "K4 private attach";
        if (idx >= 0 && facts.Fused.Contains(idx) && (kind == "buffs" || field == "buffCount"))
            return "K4 fusion";
        // With a buff missing as well, the count is off because of the relay
        if (zone == "field" && field == "buffLifeCount" && int.TryParse(d.Own, out var ol) && int.TryParse(d.Seen, out var sl) && ol > sl
            && SameBuffs($"{zone}.{idx}.", own, seen))
            return "K4 buffLifeCount";
        // GiveSkill files the reminder of an individual-id token_draw or summon_token on its owner's side only
        static bool Reminder(string x) => x.Contains(":Skill_token_draw:") || x.Contains(":Skill_summon_token:");
        if (field == "buffs.all" && Minus(v, o).Count == 0 && Minus(o, v) is { Count: > 0 } mine && mine.All(Reminder))
            return "K4 individual-id reminder";
        // ReplaceBuffInfoList cannot rebuild a cost change. The rest is the private attach above
        static bool CostChange(string x) => x.Contains(":Skill_cost_change:");
        if (field == "buffs.all" && Minus(o, v).All(CostChange)
            && Minus(v, o).All(x => CostChange(x) || zone == "hand" && TargetsHand(Creator(x))))
            return "cost_change BuffInfo";
        Naming? named = facts.Named.TryGetValue(idx, out var nm) ? nm : null;
        // The word is read before its message plays, so a difference right after it means the word was wrong, unless that
        // message changed the card itself. Only one that turns up later is a change since
        var now = named?.Message == message;
        var later = named is { } w && w.Message < message && compared.Contains(w.Message);
        // MetamorphoseCard turns a card in its enemy's hand back into the base card of what it was
        if (zone == "hand" && own.GetValueOrDefault($"hand.{idx}.id") is { } ownId && seen.GetValueOrDefault($"hand.{idx}.id") is { } seenId
            && ownId != seenId)
            return named is { } was && (was.CardId.ToString() == seenId
                                        || facts.Turned.ContainsKey(idx) && (bases?.GetValueOrDefault(was.CardId, was.CardId) ?? was.CardId).ToString() == seenId)
                   && (later || now && facts.Turned.TryGetValue(idx, out var t) && t.Message == message && t.CardId.ToString() == ownId)
                ? "N5 changed in hand" : Unexplained;
        if (field == "cost" && zone is "hand" or "cemetery" or "banish")
        {
            if (named?.Cost is not int stated) return "cost not stated";
            var held = d.Seen == stated.ToString();
            // A lasting price is not the price of the moment, and the same message can move both (a second -1 on 機械樹の番人)
            if (named.Value.Was is int was && (held && later
                    || now && int.TryParse(d.Own, out var ownNow) && int.TryParse(d.Seen, out var seenNow) && ownNow - was == seenNow - stated))
                return "cost lasting";
            if (zone == "hand" && held && later) return "cost pin";
        }
        // IsDeckAllSelect powers up every opponent deck card the receiver knows, whatever the owner picked
        if (idx >= 0 && Powered.Contains(field) && PoweredInDeck(zone, idx, own, seen, cards)) return "N3 deck powerup";
        return Unexplained;
    }

    static bool SameBuffs(string at, IReadOnlyDictionary<string, string> own, IReadOnlyDictionary<string, string> seen)
    {
        var key = own.ContainsKey(at + "buffs.all") || seen.ContainsKey(at + "buffs.all") ? at + "buffs.all" : at + "buffs";
        return own.GetValueOrDefault(key) == seen.GetValueOrDefault(key);
    }

    static bool PoweredInDeck(string zone, int idx, IReadOnlyDictionary<string, string> own, IReadOnlyDictionary<string, string> seen,
                              IReadOnlyDictionary<int, CardCost> cards)
    {
        var at = $"{zone}.{idx}.";
        var key = own.ContainsKey(at + "buffs.all") || seen.ContainsKey(at + "buffs.all") ? at + "buffs.all" : at + "buffs";
        var (o, v) = (Items(own.GetValueOrDefault(key)), Items(seen.GetValueOrDefault(key)));
        return Minus(o, v).Count == 0 && Minus(v, o) is { Count: > 0 } extra
            && extra.All(x => x.Split(':') is [var by, "Skill_powerup", _] && int.TryParse(by, out var id)
                              && cards.TryGetValue(id, out var c) && c.DeckPowerup);
    }

    static (string Zone, int Idx, string Field) Split(string key)
    {
        var p = key.Split('.', 3);
        return p.Length == 3 && int.TryParse(p[1], out var idx) ? (p[0], idx, p[2]) : (p[0], -1, p.Length > 1 ? key[(p[0].Length + 1)..] : "");
    }

    // An attached skill names its maker after @, an attach or a buff before the first :
    static string Creator(string item) => item.IndexOf('@') is var at and >= 0 ? item[(at + 1)..] : item.Split(':')[0];

    static List<string> Items(string? v) => string.IsNullOrEmpty(v) ? [] : [.. v.Split(',').Where(x => x.Length > 0)];

    static List<string> Minus(List<string> a, List<string> b)
    {
        var left = new List<string>(b);
        return a.Where(x => !left.Remove(x)).ToList();
    }

    static int? AsInt(JsonNode? n) => n is JsonValue v && v.TryGetValue<int>(out var i) ? i : null;

    static IEnumerable<int> Idx(JsonNode? node)
    {
        if (node is JsonArray arr)
            foreach (var e in arr) { if (AsInt(e) is int i) yield return i; }
        else if (AsInt(node) is int one) yield return one;
    }

    // isSelf is the receiver's view in knownList and the sender's in uList and orderList
    public static Facts Learn(Facts facts, JsonObject delivered, IReadOnlyDictionary<int, (int Cost, int Was)> lasting, int message)
    {
        var named = facts.Named;
        var fused = facts.Fused;
        var turned = facts.Turned;
        var play = AsInt(delivered["playIdx"]);
        var type = AsInt(delivered["type"]);
        // The receiver builds an added card off its add, so that names it too
        named = Added(named, delivered, own: true, message);
        if (delivered["uList"] is JsonArray ul)
            foreach (var u in ul.OfType<JsonObject>())
                if ((AsInt(u["isSelf"]) ?? 1) == 1 && AsInt(u["cardId"]) is int id and > 0)
                    foreach (var ix in Idx(u["idxList"] ?? u["idx"]))
                        named = named.SetItem(ix, new Naming(id, AsInt(u["cost"]), null, message));
        if (delivered["knownList"] is JsonArray kl)
            foreach (var e in kl.OfType<JsonObject>())
            {
                if (AsInt(e["isSelf"]) != 0 || AsInt(e["idx"]) is not int ix) continue;
                // A lasting price that is the printed one is left out, since the receiver falls back on it
                var note = lasting.TryGetValue(ix, out var l) ? l : ((int Cost, int Was)?)null;
                var cost = AsInt(e["cost"]) ?? note?.Cost;
                named = named.SetItem(ix, new Naming(AsInt(e["cardId"]) ?? 0, cost, cost is int c && note?.Cost == c ? note.Value.Was : null,
                                                     message));
                if (type == 40) fused = fused.Add(ix);
            }
        if (delivered["orderList"] is JsonArray ol)
        {
            foreach (var fu in ol.OfType<JsonObject>().Select(o => o["fusion"]).OfType<JsonObject>())
            {
                if ((AsInt(fu["isSelf"]) ?? 1) == 1) fused = fused.Union(Idx(fu["ingredients"]));
                if (play is int p) fused = fused.Add(p);
            }
            foreach (var mo in ol.OfType<JsonObject>().Select(o => o["metamorphose"]).OfType<JsonObject>())
                if ((AsInt(mo["isSelf"]) ?? 1) == 1 && AsInt(mo["after"]?["cardId"]) is int into and > 0)
                    foreach (var ix in Idx(mo["idx"]))
                        turned = turned.SetItem(ix, (into, message));
        }
        return named == facts.Named && fused == facts.Fused && turned == facts.Turned ? facts : new Facts(named, fused, turned);
    }

    public static Facts LearnGiven(Facts facts, JsonObject delivered, int message) =>
        Added(facts.Named, delivered, own: false, message) is var named && named == facts.Named ? facts : facts with { Named = named };

    static ImmutableDictionary<int, Naming> Added(ImmutableDictionary<int, Naming> named, JsonObject delivered, bool own, int message)
    {
        if (delivered["orderList"] is JsonArray ol)
            foreach (var add in ol.OfType<JsonObject>().Select(o => o["add"]).OfType<JsonObject>())
                if ((AsInt(add["isSelf"]) ?? 1) == (own ? 1 : 0) && AsInt(add["card"]?["cardId"]) is int id and > 0)
                    foreach (var ix in Idx(add["idx"]))
                        named = named.SetItem(ix, new Naming(id, null, null, message));
        return named;
    }
}

// Comparisons run on their own queue under _found, so neither the relay, which only takes _gate, nor a board waits on one
public sealed class PeerTally
{
    // A pair that has drifted finds something new on every message
    public const int MaxDifferences = 2000;

    readonly object _gate = new();
    readonly string _a, _b;
    PeerCheck.Facts _factsA = PeerCheck.Facts.None, _factsB = PeerCheck.Facts.None;
    readonly Dictionary<string, Dictionary<int, (int Cost, int Was)>> _lasting = new();
    readonly Dictionary<string, int> _judgesAtSend = new();
    int _judges;

    readonly object _found = new();
    readonly HashSet<int> _compared = new();
    readonly Dictionary<string, string> _seen = new();
    readonly HashSet<string> _offSaid = new();
    volatile bool _full;

    readonly ConcurrentQueue<Action> _queue = new();
    readonly object _idle = new();
    int _queued, _draining;

    public int Messages { get; private set; }
    public int Checked { get; private set; }
    public int Skipped { get; private set; }
    public long KeysCompared { get; private set; }
    public int Unexplained { get; private set; }
    public bool Full => _full;
    public Dictionary<string, int> Classes { get; } = new();
    public Dictionary<string, int> SkippedWhy { get; } = new();

    public PeerTally(string seatA, string seatB) => (_a, _b) = (seatA, seatB);

    public Dictionary<string, string> Differences() { lock (_found) return new(_seen); }

    // Called before the message goes out, for Learn to take. was is the owner's price then
    public void NoteLasting(string seat, int idx, int cost, int was)
    {
        lock (_gate) (_lasting.TryGetValue(seat, out var l) ? l : _lasting[seat] = new())[idx] = (cost, was);
    }

    public int Learn(string sender, JsonObject delivered)
    {
        lock (_gate)
        {
            var lasting = _lasting.Remove(sender, out var l) ? l : new Dictionary<int, (int, int)>();
            var n = ++Messages;
            if (sender == _a) (_factsA, _factsB) = (PeerCheck.Learn(_factsA, delivered, lasting, n), PeerCheck.LearnGiven(_factsB, delivered, n));
            else if (sender == _b) (_factsB, _factsA) = (PeerCheck.Learn(_factsB, delivered, lasting, n), PeerCheck.LearnGiven(_factsA, delivered, n));
            return n;
        }
    }

    // A turn handoff goes straight to the taker's board, so one ahead of the reads would leave the two boards a turn apart
    public void Sending(string sender) { lock (_gate) _judgesAtSend[sender] = _judges; }

    public void Judge(Action observe) { lock (_gate) { _judges++; observe(); } }

    public void Skip(string sender, string why, string detail, Action<string> say)
    {
        lock (_gate) _judgesAtSend.Remove(sender);
        Later(() => SkipNow(sender, why, detail, say));
    }

    void SkipNow(string sender, string why, string detail, Action<string> say)
    {
        Skipped++;
        SkippedWhy[why] = SkippedWhy.GetValueOrDefault(why) + 1;
        if (_offSaid.Add(why)) say($"[{sender}] peer check off: {why}{(detail.Length > 0 ? $" ({detail})" : "")}");
    }

    // Posts the reads under the lock, so no handoff slips in after the check
    public void Check(string sender, string uri, int message, MirrorPair pair, IReadOnlyDictionary<int, CardCost> cards, Action<string> say,
                      IReadOnlyDictionary<int, int>? bases = null)
    {
        lock (_gate)
        {
            if (_judgesAtSend.Remove(sender, out var then) && then != _judges)
                Later(() => SkipNow(sender, "a turn handoff reached a board first", "", say));
            else if (_full)
                Later(() => SkipNow(sender, $"{MaxDifferences} differences already", "", say));
            else
            {
                var (fa, fb) = (_factsA, _factsB);
                pair.ReadCardsLater(c => Later(() => Compare(c, sender, fa, fb, uri, message, cards, say, bases)));
            }
        }
    }

    void Compare(PeerCards c, string sender, PeerCheck.Facts fa, PeerCheck.Facts fb, string uri, int message,
                 IReadOnlyDictionary<int, CardCost> cards, Action<string> say, IReadOnlyDictionary<int, int>? bases)
    {
        if (c.ASelf is null || c.AEnemy is null || c.BSelf is null || c.BEnemy is null)
        {
            SkipNow(sender, "a board did not answer", "", say);
            return;
        }
        Checked++;
        foreach (var (owner, own, seen, facts) in new[] { (_a, c.ASelf, c.BEnemy, fa), (_b, c.BSelf, c.AEnemy, fb) })
        {
            var diffs = PeerCheck.Compare(owner, own, seen, out var n);
            KeysCompared += n;
            foreach (var d in diffs)
            {
                if (_seen.Count >= MaxDifferences) { _full = true; return; }
                if (_seen.ContainsKey(d.Id)) continue;
                var kind = _seen[d.Id] = PeerCheck.Classify(d, own, seen, facts, cards, message, _compared, bases);
                Classes[kind] = Classes.GetValueOrDefault(kind) + 1;
                if (kind == PeerCheck.Unexplained) Unexplained++;
                say($"[{owner}] PEER {kind}: {owner}'s {d.Key} is {d.Own ?? "-"}, the receiver's twin sees {d.Seen ?? "-"} ({uri} #{message})");
            }
        }
        _compared.Add(message);
    }

    public void After(Action then) => Later(then);

    public bool WaitIdle(int timeoutMs = 120_000)
    {
        var until = Environment.TickCount64 + timeoutMs;
        lock (_idle)
        {
            while (_queued > 0)
            {
                var left = until - Environment.TickCount64;
                if (left <= 0) return false;
                Monitor.Wait(_idle, (int)left);
            }
            return true;
        }
    }

    void Later(Action job)
    {
        lock (_idle) _queued++;
        _queue.Enqueue(job);
        if (Interlocked.Exchange(ref _draining, 1) == 0) ThreadPool.QueueUserWorkItem(_ => Drain());
    }

    void Drain()
    {
        do
        {
            while (_queue.TryDequeue(out var job))
            {
                try { lock (_found) job(); }
                // The console may be closed already
                catch (Exception e) { try { Console.WriteLine($"peer check threw: {e.Message}"); } catch { } }
                lock (_idle) if (--_queued == 0) Monitor.PulseAll(_idle);
            }
            Volatile.Write(ref _draining, 0);
        } while (!_queue.IsEmpty && Interlocked.Exchange(ref _draining, 1) == 0);
    }

    public string Summary()
    {
        lock (_found)
            return $"peer check: {Checked} messages, {KeysCompared} keys, {_seen.Count} differences" +
                   (Classes.Count > 0 ? $" ({string.Join(", ", Classes.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key} {kv.Value}"))})" : "") +
                   $", {Unexplained} unexplained, {Skipped} skipped" +
                   (SkippedWhy.Count > 0 ? $" ({string.Join(", ", SkippedWhy.Select(kv => $"{kv.Key} {kv.Value}"))})" : "");
    }
}
