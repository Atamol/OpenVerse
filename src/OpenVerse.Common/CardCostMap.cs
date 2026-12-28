using System.IO.Compression;
using System.Text.RegularExpressions;

namespace OpenVerse.Common;

// MutationAfterId is what the receiver checks an accelerate/crystallize play against, 0 for none. CharType is 1 follower,
// 2/3 amulet, 4 spell. Clan is -1 when unknown, since 0 is neutral.
// HandSelfCostChange (クレイグ) and HandSelfAttach (実りの参謀・ムニャール) change the card itself in hand and are never sent.
// TargetsHand and DeckPowerup are effects a stock receiver hangs on every opponent card there, not only the picked ones.
// FusionSkill is the place of the fusion skill on a card that also checks the rest of the hand, -1 for every other card
public readonly record struct CardCost(int BaseCost, int SpellboostStep, int BaseAtk, int BaseLife, int MutationAfterId = 0,
    CountOnEvolve CountOnEvolve = CountOnEvolve.None, int OddChargeStep = 0, int EvenChargeAtk = 0,
    int CharType = 0, int[]? Tribes = null, int Clan = -1, bool HandSelfCostChange = false, bool HandSelfAttach = false,
    bool TargetsHand = false, bool DeckPowerup = false, int FusionSkill = -1);

// counts a card in hand lowers on itself for each unit evolving on its owner's turn, which never reaches the wire
[Flags]
public enum CountOnEvolve { None = 0, UnionBurst = 1, SkyboundArt = 2, SuperSkyboundArt = 4 }

// The spellboost step is never sent either, since NetworkSkill_cost_change.IsSend is false for a card face-down in hand
public static class CardCostMap
{
    const int CardIdCol = 0, FoilCol = 4, CharTypeCol = 6, ClanCol = 7, TribeCol = 8, CostCol = 10, AtkCol = 11, LifeCol = 12,
              SkillCol = 17, TimingCol = 18, ConditionCol = 19, TargetCol = 20, OptionCol = 21, PreprocessCol = 22;

    public static Dictionary<int, CardCost> Load(string dataDir)
    {
        var map = new Dictionary<int, CardCost>();
        var path = Path.Combine(dataDir, "card_master_full.csv.gz");
        if (!File.Exists(path))
        {
            Console.WriteLine($"CardCostMap: {path} missing, cost synthesis disabled");
            return map;
        }
        try
        {
            using var fs = File.OpenRead(path);
            using var gz = new GZipStream(fs, CompressionMode.Decompress);
            using var sr = new StreamReader(gz);
            while (sr.ReadLine() is { } line)
            {
                var f = BaseCardIdMap.SplitCsv(line);
                if (f.Count <= OptionCol) continue;
                if (!int.TryParse(f[CardIdCol], out var id) || !int.TryParse(f[CostCol], out var cost)) continue;
                // Some rows carry -1 or -99 instead of a cost, and no price is better than pinning that on the peer
                if (cost < 0) continue;
                map[id] = new CardCost(cost, SpellboostStep(f), Stat(f, AtkCol), Stat(f, LifeCol), MutationAfter(f),
                    EvolveCounts(f), ChargeParity(f, "cost_change", "add=ADD_ODD_CHARGE_COUNT*-"),
                    ChargeParity(f, "powerup", "add_offense=ADD_EVEN_CHARGE_COUNT*"),
                    int.TryParse(f[CharTypeCol], out var ct) ? ct : 0,
                    f[TribeCol].Split(',').Select(t => int.TryParse(t, out var n) ? n : 0).Where(n => n > 0).ToArray(),
                    int.TryParse(f[ClanCol], out var cl) ? cl : -1, HandSelfCostChange(f), HandSelfAttach(f),
                    TargetsHand(f[TargetCol]) || TargetsHand(f[OptionCol]), DeckPowerup(f), FusionSkill(f));
            }
        }
        catch (Exception e)
        {
            Console.WriteLine($"CardCostMap: load failed ({e.Message}), cost synthesis disabled");
            return new Dictionary<int, CardCost>();
        }
        Console.WriteLine($"CardCostMap: {map.Count} cards from {path}");
        return map;
    }

    // A charge lands on cards that have no discount at all, so 0 must mean "no such skill" and not "cannot price this"
    public const int UnreadableStep = -1;

    // skill/timing/target/option are parallel comma lists, "//" splitting the normal half from the evolve half
    static int SpellboostStep(List<string> f)
    {
        string[] sk = Normal(f[SkillCol]), tm = Normal(f[TimingCol]), tg = Normal(f[TargetCol]), op = Normal(f[OptionCol]);
        const string key = "add=ADD_CHARGE_COUNT*-";
        var unreadable = false;
        for (int i = 0; i < sk.Length; i++)
        {
            if (sk[i] != "cost_change" || i >= tm.Length || tm[i] != "when_spell_charge") continue;
            if (i >= tg.Length || !tg[i].Contains("target=self")) continue;
            if (i < op.Length && op[i].StartsWith(key) && int.TryParse(op[i][key.Length..], out var n)) return n;
            // priced off the odd charges instead, see ChargeParity
            if (i < op.Length && op[i].StartsWith("add=ADD_ODD_CHARGE_COUNT*-")) continue;
            unreadable = true;
        }
        return unreadable ? UnreadableStep : 0;
    }

    // マジカルキャット: odd charges cut the cost, even ones add attack
    static int ChargeParity(List<string> f, string skill, string key)
    {
        string[] sk = Normal(f[SkillCol]), tm = Normal(f[TimingCol]), tg = Normal(f[TargetCol]), op = Normal(f[OptionCol]);
        for (int i = 0; i < sk.Length; i++)
        {
            if (sk[i] != skill || i >= tm.Length || tm[i] != "when_spell_charge") continue;
            if (i >= tg.Length || !tg[i].Contains("target=self") || i >= op.Length || !op[i].StartsWith(key)) continue;
            if (int.TryParse(op[i][key.Length..], out var n)) return n;
        }
        return 0;
    }

    // IsSend lets these through only on return to hand, fusion or an opened card, and a charge is priced off SpellboostStep.
    // Skill_cost_change.IsOpen also counts the open_card of a when_draw skill right before another
    static bool HandSelfCostChange(List<string> f)
    {
        string[] sk = Normal(f[SkillCol]), tm = Normal(f[TimingCol]), tg = Normal(f[TargetCol]),
                 pp = f.Count > PreprocessCol ? Normal(f[PreprocessCol]) : Array.Empty<string>();
        bool Opened(int i) => i < pp.Length && pp[i].Split('&').Contains("open_card");
        for (int i = 0; i < sk.Length && i < tm.Length && i < tg.Length; i++)
            if (sk[i] == "cost_change" && tg[i].Split('&').Any(t => t is "target=self" or "target=hand_self")
                && tm[i] is not ("when_spell_charge" or "when_return" or "when_fusion")
                && !Opened(i) && !(i > 0 && tm[i] == "when_draw" && tm[i - 1] == "when_draw" && Opened(i - 1)))
                return true;
        return false;
    }

    // The when_draw kind is left out, since the actor sends that one as an alter
    static bool HandSelfAttach(List<string> f)
    {
        string[] sk = Normal(f[SkillCol]), tm = Normal(f[TimingCol]), tg = Normal(f[TargetCol]);
        for (int i = 0; i < sk.Length && i < tm.Length && i < tg.Length; i++)
            if (sk[i] == "attach_skill" && tm[i] == "self_turn_end" && tg[i].Contains("target=hand_self"))
                return true;
        return false;
    }

    // hand_self is left out, since it is only the card itself
    static readonly Regex HandTarget = new(@"(?<![a-z_])target=(hand|hand_other_self)(?![a-z_])", RegexOptions.Compiled);

    public static bool TargetsHand(string targets) => HandTarget.IsMatch(targets);

    // The client puts a spell_charge of its own in front of every spell's skills
    static int FusionSkill(List<string> f)
    {
        if (!Normal(f[ConditionCol]).Any(c => c.Contains(".hand_other_self.") || c.Contains(".hand_other_oldest."))) return -1;
        var at = Array.IndexOf(Normal(f[SkillCol]), "fusion");
        return at < 0 ? -1 : f[CharTypeCol] == "4" ? at + 1 : at;
    }

    // both halves, since an evolved card's powerup reaches the deck the same way
    static bool DeckPowerup(List<string> f)
    {
        string[] sk = f[SkillCol].Replace("//", ",").Split(','), tg = f[TargetCol].Replace("//", ",").Split(',');
        for (int i = 0; i < sk.Length && i < tg.Length; i++)
            if (sk[i] == "powerup" && tg[i].Split('&').Contains("target=deck")) return true;
        return false;
    }

    static CountOnEvolve EvolveCounts(List<string> f)
    {
        string[] sk = Normal(f[SkillCol]), tm = Normal(f[TimingCol]), tg = Normal(f[TargetCol]), op = Normal(f[OptionCol]);
        var kinds = CountOnEvolve.None;
        for (int i = 0; i < sk.Length; i++)
        {
            if (i >= tm.Length || tm[i] != "when_evolve_other" || i >= tg.Length || !tg[i].Contains("target=self")) continue;
            if (i >= op.Length || !op[i].Contains("evolution_card")) continue;
            kinds |= sk[i] switch
            {
                "change_union_burst_count" => CountOnEvolve.UnionBurst,
                "change_skybound_art_count" => CountOnEvolve.SkyboundArt,
                "change_super_skybound_art_count" => CountOnEvolve.SuperSkyboundArt,
                _ => CountOnEvolve.None,
            };
        }
        return kinds;
    }

    static string[] Normal(string col) => col.Split("//")[0].Split(',');

    // OperateReceiveChecker int.Parses every card_id= in order until a match, so only the first one is safe. A later one can
    // be "a:b:c", which throws and drops the play silently
    public static int MutationAfter(string option, bool foil)
    {
        var halves = option.Replace(" ", "").Split("//", StringSplitOptions.RemoveEmptyEntries);
        if (halves.Length == 0) return 0;
        foreach (var el in halves[0].Split(','))
        {
            if (!el.Contains("card_id=")) continue;
            return int.TryParse(el.Replace("card_id=", ""), out var id) ? id + (foil ? 1 : 0) : 0;
        }
        return 0;
    }

    static int MutationAfter(List<string> f) => MutationAfter(f[OptionCol], f[FoilCol] == "1");

    // -1 for spells and amulets, which print no stats
    static int Stat(List<string> f, int col) => int.TryParse(f[col], out var v) ? v : -1;
}
