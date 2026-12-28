using System.Text.Json.Nodes;
using OpenVerse.Common;

namespace OpenVerse.Battle;

public enum CostOp { Add, Set, HalfUp, HalfDown }

public readonly record struct CostMod(CostOp Op, int Val);

// The receiver rebuilds a played card from the master and drops the orderList, so the play has to state all of this
public sealed class CardState
{
    public readonly List<CostMod> Cost = new();

    // SpellChargeCount, "spellboost" on the wire. It is not a discount as such, since some cards turn it into damage or stats
    public int Charges;

    public readonly List<string> Unpriced = new();
    public bool ChargesUnknown;

    public int UnionBurst, Skybound, AddAtk, AddLife;
    public int? SetAtk, SetLife;
    public readonly List<string> Attach = new();

    // change_affiliation in order. The del that takes one off carries only its attachTarget
    public readonly List<(string? Target, char Op, int Id)> Tribe = new();
    public readonly List<(string? Target, int Id)> Clan = new();

    public bool HasHandMods => UnionBurst > 0 || Skybound > 0 || AddAtk != 0 || AddLife != 0
                               || SetAtk is not null || SetLife is not null || Attach.Count > 0
                               || Tribe.Count > 0 || Clan.Count > 0;

    // Mirrors the client's card.Tribe, where 0 is ALL and goes once another tribe is there
    public List<int> TribesOver(IReadOnlyCollection<int>? printed)
    {
        var list = printed is { Count: > 0 } ? printed.ToList() : new List<int> { 0 };
        foreach (var (_, op, id) in Tribe)
            if (op == 's') list = new List<int> { id };
            else list.Add(id);
        list = list.Distinct().ToList();
        if (list.Count >= 2) list.Remove(0);
        return list;
    }
}

public sealed class HiddenCards
{
    const int Deck = 0, Hand = 10;

    readonly HashSet<int> _hand;
    readonly Dictionary<int, CardState> _cards = new();

    public HiddenCards(IEnumerable<int> openingHand) => _hand = new HashSet<int>(openingHand);

    public IEnumerable<int> Indices => _cards.Keys;

    public IEnumerable<CardState> States => _cards.Values;

    public CardState? Peek(int idx) => _cards.GetValueOrDefault(idx);

    public bool InHand(int idx) => _hand.Contains(idx);

    public CardState Of(int idx) => _cards.TryGetValue(idx, out var c) ? c : _cards[idx] = new CardState();

    public CardState? At(int idx) => Peek(idx) is { HasHandMods: true } c ? c : null;

    public void Move(int idx, int from, int to)
    {
        // A card off the board or out of the graveyard comes back as a new one, but a deck card keeps its buffs when drawn
        if (from is not (Deck or Hand)) _cards.Remove(idx);
        if (from == Hand) _hand.Remove(idx);
        if (to == Hand) _hand.Add(idx);
    }

    // A metamorphose builds a new card object in the old one's place, with nothing carried over
    public void Forget(int idx) => _cards.Remove(idx);

    // The reshuffle after a card goes back to the deck trades two deck slots
    public void Swap(int a, int b)
    {
        var hadA = _cards.Remove(a, out var ca);
        var hadB = _cards.Remove(b, out var cb);
        if (hadA) _cards[b] = ca!;
        if (hadB) _cards[a] = cb!;
    }

    public void Evolved(int units, Func<int, CountOnEvolve> kindOf)
    {
        if (units <= 0) return;
        foreach (var ix in _hand)
        {
            var k = kindOf(ix);
            if (k.HasFlag(CountOnEvolve.UnionBurst)) Of(ix).UnionBurst += units;
            // The receiver puts the one skyboundArt value on both counts
            if ((k & (CountOnEvolve.SkyboundArt | CountOnEvolve.SuperSkyboundArt)) != 0) Of(ix).Skybound += units;
        }
    }

    // "a+N" adds and "s+N" sets. An attach has other set. change_affiliation sends a tribe as "a"/"s" + id and a clan as its
    // number, and leaves both off its del
    public void Alter(IEnumerable<int> idxs, JsonObject alter)
    {
        var del = alter["type"]?.GetValue<string>() == "del";
        var target = Text(alter["attachTarget"]);
        var ub = Delta(alter["unionburst"]);
        var atk = Delta(alter["atk"]);
        var life = Delta(alter["life"]);
        var attach = alter.ContainsKey("other") || atk is not null || life is not null;
        var tribe = Delta(alter["tribe"]) is { Op: 'a' or 's' } t ? t : ((char Op, int Val)?)null;
        int? clan = Text(alter["clan"]) is { } ct && int.TryParse(ct, out var cv) ? cv : null;
        var affiliation = !del && (tribe is not null || clan is not null);
        var undo = del && target is not null;
        if (ub is null && !attach && !affiliation && !undo) return;
        foreach (var ix in idxs)
        {
            var m = ub is null && !attach && !affiliation ? Peek(ix) : Of(ix);
            if (m is null) continue;
            var sign = del ? -1 : 1;
            if (ub is { Op: 'a' } u) m.UnionBurst = Math.Max(0, m.UnionBurst + sign * u.Val);
            Stat(atk, del, ref m.AddAtk, ref m.SetAtk);
            Stat(life, del, ref m.AddLife, ref m.SetLife);
            if (attach && target is not null)
            {
                // The same skill landing twice (an amulet's turn start buff) attaches twice on both clients
                if (del) m.Attach.Remove(target);
                else m.Attach.Add(target);
            }
            if (affiliation)
            {
                if (tribe is { } tr) m.Tribe.Add((target, tr.Op, tr.Val));
                if (clan is int c) m.Clan.Add((target, c));
                // The receiver hooks the skill's buff by it, so a later loss of abilities takes the change off there too
                if (target is { Length: > 0 } && !m.Attach.Contains(target)) m.Attach.Add(target);
            }
            else if (undo && m.Tribe.RemoveAll(x => x.Target == target) + m.Clan.RemoveAll(x => x.Target == target) > 0)
                m.Attach.Remove(target!);
        }
    }

    // The receiver folds sets before adds, so a set wipes the adds ahead of it
    static void Stat((char Op, int Val)? d, bool del, ref int add, ref int? set)
    {
        if (d is not { } v) return;
        if (v.Op == 'a') add += del ? -v.Val : v.Val;
        else if (v.Op == 's')
        {
            if (del) set = null;
            else { set = v.Val; add = 0; }
        }
    }

    // The sender writes "a+" + value, so a negative one comes as "a+-1"
    static (char Op, int Val)? Delta(JsonNode? n) =>
        Text(n) is { Length: > 1 } s && int.TryParse(s[1..].TrimStart('+'), out var v) ? (s[0], v) : null;

    static string? Text(JsonNode? n) => n is JsonValue v
        ? v.TryGetValue<string>(out var s) ? s : v.TryGetValue<int>(out var i) ? i.ToString() : null
        : null;
}
