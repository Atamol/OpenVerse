using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Wizard;

// The acting client puts these questions on the wire and never answers them, as the official server added the answers
// to knownList. Without one CheckCondition drops its own reading for IsReceivedSkillConditionCheck, and the skill does
// not fire on the peer
// The net10 caller comes in by reflection, so the public surface is BCL types only
public static class Answer
{
    const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    public static string LastError { get; private set; }

    public static List<string> LastTrace { get; private set; } = new List<string>();

    // not reentrant. HideFromHand lifts the played card out of its hand, so this runs on the shadow worker and never
    // beside an ingest
    public static List<object> AnswerConditions(NetworkBattleManagerBase mgr, bool isSelfPlayer, int cardIdx, List<object> specs)
        => AnswerConditions(mgr, isSelfPlayer, cardIdx, specs, kept: null);

    // Without kept (any board but a twin) the numbers come off the finished board
    public static List<object> AnswerConditions(NetworkBattleManagerBase mgr, bool isSelfPlayer, int cardIdx, List<object> specs,
                                                Dictionary<(int Idx, int SkillCount), List<(string Key, int Value)>> kept)
    {
        LastTrace = new List<string>();
        var rows = new List<object>();
        if (specs == null || specs.Count == 0 || mgr == null) return rows;

        // Two specs for one skill are its two option slots (attack and life), told apart by order on the receiver
        var nth = new Dictionary<SkillBase, int>();
        var nthKept = new Dictionary<(int, int), int>();

        foreach (var raw in specs)
        {
            var spec = raw as Dictionary<string, object>;
            if (spec == null) { LastTrace.Add("spec is not a dictionary -> declined"); continue; }
            Dictionary<string, object> row = null;
            try
            {
                var at = (Int(spec, "idx", cardIdx), Int(spec, "skillCount", -1));
                if (kept != null && kept.TryGetValue(at, out var said))
                {
                    var n = nthKept.TryGetValue(at, out var seen) ? seen : 0;
                    nthKept[at] = n + 1;
                    if (n < said.Count) row = Row(at.Item1, Int(spec, "skillIdx", -1), at.Item2, said[n].Key, said[n].Value);
                    Note(at.Item1, Int(spec, "skillIdx", -1), at.Item2,
                         n < said.Count ? "kept as it fired -> " + said[n].Key + "=" + said[n].Value : "fired " + n + " times only -> declined");
                }
                else row = One(mgr, isSelfPlayer, cardIdx, spec, nth, kept != null);
            }
            catch (Exception e) { LastError = Root(e); LastTrace.Add("threw " + Root(e) + " -> declined"); row = null; }
            if (row != null) rows.Add(row);
        }
        return rows;
    }

    // read as the skill fires, since the rest of the play can change the hand it counts
    public static void Keep(SelfPlayMgr mgr, SkillBase skill, SkillConditionCheckerOption option)
    {
        var card = skill.SkillPrm.ownerCard;
        // CreateList throws on a gate with a second preprocess (131441010)
        bool gate = RegisterSkillConditionCheck.IsContainPreprocessLoadOrLastTarget(skill)
                    && RegisterSkillConditionCheck.IsPreprocessConditionCheck(skill);
        if (!card.IsPlayer || !gate && !RegisterSkillConditionCheck.DoesSkillUsePrivateCount(skill)
                                    && !ReadsDrewCards(skill)) return;
        int count = NetworkBattleGenericTool.GetPublishSkillCount(skill);
        var asks = RegisterSkillConditionCheck.CreateList(card.Index, count, skill, option.SelectedCards, option.ProcessSkillList,
                                                          new List<RegisterActionBase>());
        if (asks == null) return;
        if (!mgr.Kept.TryGetValue((card.Index, count), out var said)) mgr.Kept[(card.Index, count)] = said = new List<(string, int)>();
        for (int slot = 0; slot < asks.Count; slot++)
            switch (asks[slot].ConditionType)
            {
                case RegisterSkillConditionCheck.SkillConditionType.callCount:
                    // asked on the first of the calls only
                    if (said.Count == 0) said.Add(("callCount", skill.OptionValue.ParseInt(skill.CallCountText)));
                    break;
                // Over saved targets (戦果のオークション) the receiver only reads that an answer came, and a draw has no option
                // slot to read a number from
                case RegisterSkillConditionCheck.SkillConditionType.count when gate:
                    said.Add(("count", skill.PreprocessList.OfType<SkillPreprocessConditionCheck>()
                        .SelectMany(g => g.GetFilter().VariableCompareFilter).Sum(f => skill.OptionValue.ParseInt(f.Lhs))));
                    break;
                case RegisterSkillConditionCheck.SkillConditionType.count:
                case RegisterSkillConditionCheck.SkillConditionType.param:
                    if (ReadSlot(mgr, skill, slot, out var v))
                        said.Add((asks[slot].ConditionType == RegisterSkillConditionCheck.SkillConditionType.count ? "count" : "param", v));
                    break;
            }
    }

    static Dictionary<string, object> One(NetworkBattleManagerBase mgr, bool isSelfPlayer, int cardIdx,
                                          Dictionary<string, object> spec, Dictionary<SkillBase, int> nth, bool twin)
    {
        // The actor's type, target and condition only restate a filter this side already has
        int idx = Int(spec, "idx", cardIdx);
        int skillIdx = Int(spec, "skillIdx", -1);
        int skillCount = Int(spec, "skillCount", -1);

        var card = FindCard(mgr, isSelfPlayer, idx);
        if (card == null) { Note(idx, skillIdx, skillCount, "no card at that index -> declined"); return null; }

        var skill = ResolveSkill(card, skillIdx, skillCount);
        if (skill == null) { Note(idx, skillIdx, skillCount, "skill not resolvable on " + card.CardId + " -> declined"); return null; }

        // A when_play_other skill sits on another card and names the play through target=played_card, which would
        // otherwise resolve to nothing and read false
        var played = idx == cardIdx ? card : FindCard(mgr, isSelfPlayer, cardIdx);

        int slot = nth.TryGetValue(skill, out var n) ? n : 0;
        nth[skill] = slot + 1;

        var kind = Classify(idx, skillCount, skill, slot);
        if (kind == RegisterSkillConditionCheck.SkillConditionType.NONE)
        { Note(idx, skillIdx, skillCount, "CreateList produced nothing -> declined"); return null; }

        switch (kind)
        {
            case RegisterSkillConditionCheck.SkillConditionType.count_check:
            case RegisterSkillConditionCheck.SkillConditionType.count_compare:
            case RegisterSkillConditionCheck.SkillConditionType.add_deck_count_check:
            case RegisterSkillConditionCheck.SkillConditionType.check_highlander:
            case RegisterSkillConditionCheck.SkillConditionType.moved_to_hand_count:
            {
                bool ok = Evaluate(mgr, card, played, skill);
                Note(idx, skillIdx, skillCount, kind + " -> activate=" + (ok ? 1 : 0) + " [" + skill.GetType().Name + "]");
                return Row(idx, skillIdx, skillCount, "activate", ok ? 1 : 0);
            }

            case RegisterSkillConditionCheck.SkillConditionType.count:
            case RegisterSkillConditionCheck.SkillConditionType.param:
            case RegisterSkillConditionCheck.SkillConditionType.callCount:
            {
                if (twin)
                {
                    // Once the counts differ every later number is declined too, and CheckMirror does not catch it
                    if (skill.PublishedActiveSkillCount != skillCount)
                        Console.WriteLine($"  skill {skillIdx} of {card.CardId} is number {skill.PublishedActiveSkillCount} on this board and {skillCount} on its client");
                    Note(idx, skillIdx, skillCount, "this board did not fire it -> declined");
                    return null;
                }
                int v;
                if (ReadsDrewCards(skill) && !DrewCardsKnown(mgr, skill))
                { Note(idx, skillIdx, skillCount, kind + " over skill_drew_card on a board that has not played it -> declined"); return null; }
                var read = kind == RegisterSkillConditionCheck.SkillConditionType.callCount
                    ? CallCountOf(mgr, card, played, skill, out v)
                    : Number(mgr, card, played, skill, slot, out v);
                if (!read)
                { Note(idx, skillIdx, skillCount, kind + " -> value not readable, declined"); return null; }
                string key = kind == RegisterSkillConditionCheck.SkillConditionType.count ? "count"
                           : kind == RegisterSkillConditionCheck.SkillConditionType.param ? "param" : "callCount";
                // count, param and callCount each set activate = 1 on the receiver by themselves, and it never reaches
                // a second entry for the same skill
                Note(idx, skillIdx, skillCount, kind + " slot" + slot + " -> " + key + "=" + v + " [" + skill.GetType().Name + "]");
                return Row(idx, skillIdx, skillCount, key, v);
            }
        }
        Note(idx, skillIdx, skillCount, "unhandled " + kind + " -> declined");
        return null;
    }


    // ClassAndInPlayCardList because InPlayCards skips the leader, which attached abilities ask about at idx 0
    static BattleCardBase FindCard(NetworkBattleManagerBase mgr, bool isSelfPlayer, int idx)
    {
        BattlePlayerBase side = mgr.GetBattlePlayer(isSelfPlayer);
        foreach (var zone in new IEnumerable<BattleCardBase>[]
                 { side.HandCardList, side.ClassAndInPlayCardList, side.DeckCardList, side.CemeteryList, side.BanishList })
        {
            if (zone == null) continue;
            foreach (var c in zone) if (c != null && c.Index == idx) return c;
        }
        return null;
    }

    // MakeSendData writes skillIdx as Skills.IndexOf(skill), then NormalSkills.IndexOf. skillCount is only assigned
    // once the skill has fired, so it is the weaker key
    static SkillBase ResolveSkill(BattleCardBase card, int skillIdx, int skillCount)
    {
        if (skillIdx >= 0)
        {
            var byIdx = At(card.Skills, skillIdx) ?? At(card.NormalSkills, skillIdx) ?? At(card.EvolutionSkills, skillIdx);
            if (byIdx != null) return byIdx;
        }
        if (skillCount >= 0)
        {
            foreach (var s in All(card))
            {
                int pub = -1;
                try { pub = s.PublishedActiveSkillCount; } catch { }
                if (pub == skillCount) return s;
            }
        }
        return null;
    }

    static IEnumerable<SkillBase> All(BattleCardBase c)
    {
        var l = new List<SkillBase>();
        try { if (c.Skills != null) l.AddRange(c.Skills); } catch { }
        try { if (c.EvolutionSkills != null) l.AddRange(c.EvolutionSkills); } catch { }
        return l;
    }

    static SkillBase At(SkillCollectionBase col, int i)
    {
        try
        {
            if (col == null) return null;
            int k = 0;
            foreach (var s in col) { if (k++ == i) return s; }
        }
        catch { }
        return null;
    }

    // A powerup that reads discarded_card throws in RegisterDiscardInfo without selected cards, and is declined
    static RegisterSkillConditionCheck.SkillConditionType Classify(int idx, int skillCount, SkillBase skill, int slot)
    {
        try
        {
            var list = RegisterSkillConditionCheck.CreateList(idx, skillCount, skill, null,
                                                              new List<SkillBase>(), new List<RegisterActionBase>());
            if (list == null || list.Count == 0) return RegisterSkillConditionCheck.SkillConditionType.NONE;
            return list[Math.Min(slot, list.Count - 1)].ConditionType;
        }
        catch { return RegisterSkillConditionCheck.SkillConditionType.NONE; }
    }


    // ActionProcessor fills both with the same card. A field left null reads as a silent false and not as an error
    static SkillConditionCheckerOption OptionForPlay(NetworkBattleManagerBase mgr, BattleCardBase played, SkillBase skill)
    {
        var option = new SkillConditionCheckerOption { PlayedCard = played, SummonedCard = played };
        if (DrewCardsKnown(mgr, skill)) option.SkillDrewCards.AddRange(skill.SkillDrewCards);
        return option;
    }

    // Only CallStart fills SkillDrewCards, so the skill's copy is current only on a twin, which has played the message
    static bool DrewCardsKnown(NetworkBattleManagerBase mgr, SkillBase skill) => mgr is SelfPlayMgr && skill.SkillDrewCards != null;

    static bool ReadsDrewCards(SkillBase skill) =>
        skill.IsRefVariable("skill_drew_card") || RegisterSkillConditionCheck.DoesSkillCallCountUseSkillDrewCard(skill);

    static bool Evaluate(NetworkBattleManagerBase mgr, BattleCardBase card, BattleCardBase played, SkillBase skill)
    {
        var pair = mgr.GetBattlePlayerInfoPair(card.IsPlayer);
        var option = OptionForPlay(mgr, played, skill);
        BattlePlayerBase owner;
        int at = HideFromHand(played, out owner);
        try
        {
            // nx.CheckCondition would answer with the injected value, and CheckScanCondition goes straight to the base
            var nx = skill._executionInfoCreator as NetworkExecutionInfoCreator;
            if (nx != null) return nx.CheckScanCondition(pair, option, false);
            return skill._executionInfoCreator.CheckCondition(pair, option, false);
        }
        finally { Restore(played, owner, at); }
    }

    static bool Number(NetworkBattleManagerBase mgr, BattleCardBase card, BattleCardBase played, SkillBase skill, int slot, out int value)
    {
        var pair = mgr.GetBattlePlayerInfoPair(card.IsPlayer);
        var option = OptionForPlay(mgr, played, skill);
        BattlePlayerBase owner;
        int at = HideFromHand(played, out owner);
        try
        {
            // A variable slot only reads back once the filter variable is live, so the setup comes first
            SkillCollectionBase.SetupOptionValue(skill.OptionValue, pair, card, skill, option, false);
            return ReadSlot(mgr, skill, slot, out value);
        }
        finally { Restore(played, owner, at); }
    }

    // The number is a variable's value in the option text (add_life={me.hand_other_self.tribe=levin.count}), and
    // GetReplaceOption names the slot an injected one lands in
    static bool ReadSlot(NetworkBattleManagerBase mgr, SkillBase skill, int slot, out int value)
    {
        value = 0;
        var keyword = ReplaceOption(mgr, skill, slot);
        if (keyword == SkillFilterCreator.ContentKeyword.none) return false;
        var text = skill.OptionValue.GetOption(keyword);
        if (string.IsNullOrEmpty(text)) return false;
        int full = skill.OptionValue.GetInt(keyword, null, isRemoveReplaceData: false);

        // ReplaceParameter applies the option's own leading "N*" and trailing "/N" itself, so divide them out first
        int mul = 1, div = 1;
        int i = text.IndexOfAny("*".ToCharArray());
        if (i >= 1 && int.TryParse(text.Substring(0, i), out var m) && m != 0) mul = m;
        int j = text.IndexOfAny("/".ToCharArray());
        if (j >= 1 && int.TryParse(text.Substring(j + 1), out var d) && d != 0) div = d;
        value = (mul == 1 && div == 1) ? full : full * div / mul;
        return true;
    }

    // The slot Number reads is what each call does (思わぬ躓き's damage=3), not how many calls there are. The count is
    // not scaled, as ReplaceSkillCallCount installs the text verbatim. CallCountTextValue would be a past injected answer
    static bool CallCountOf(NetworkBattleManagerBase mgr, BattleCardBase card, BattleCardBase played, SkillBase skill, out int value)
    {
        value = 0;
        if (string.IsNullOrEmpty(skill.CallCountText)) return false;
        var pair = mgr.GetBattlePlayerInfoPair(card.IsPlayer);
        var option = OptionForPlay(mgr, played, skill);
        BattlePlayerBase owner;
        int at = HideFromHand(played, out owner);
        try
        {
            SkillCollectionBase.SetupOptionValue(skill.OptionValue, pair, card, skill, option, false);
            value = skill.OptionValue.ParseInt(skill.CallCountText);
            return true;
        }
        finally { Restore(played, owner, at); }
    }

    static SkillFilterCreator.ContentKeyword ReplaceOption(NetworkBattleManagerBase mgr, SkillBase skill, int slot)
    {
        try
        {
            var ev = mgr._networkBattleSetupCardEventBase;
            var m = typeof(NetworkBattleSetupCardEvent).GetMethod("GetReplaceOption", Any);
            return (SkillFilterCreator.ContentKeyword)m.Invoke(ev, new object[] { skill, slot });
        }
        catch { return SkillFilterCreator.ContentKeyword.none; }
    }

    // The play is not ingested yet, while the actor evaluated with its card already out of hand. Restore puts it back
    // in place and not at the end, because hand_other_oldest reads hand order
    static int HideFromHand(BattleCardBase card, out BattlePlayerBase owner)
    {
        owner = null;
        try
        {
            var p = card.SelfBattlePlayer;
            if (p == null || p.HandCardList == null) return -1;
            // A twin has already played it, so a card still in hand is one the play put back
            if (p.BattleMgr is SelfPlayMgr) return -1;
            int at = p.HandCardList.IndexOf(card);
            if (at < 0) return -1;
            p.HandCardList.RemoveAt(at);
            owner = p;
            return at;
        }
        catch { return -1; }
    }

    static void Restore(BattleCardBase card, BattlePlayerBase owner, int at)
    {
        try { if (owner != null && at >= 0 && !owner.HandCardList.Contains(card)) owner.HandCardList.Insert(Math.Min(at, owner.HandCardList.Count), card); }
        catch { }
    }


    // The receiver matches activate on skillCount or skillIdx and the numbers on skillCount alone, so echo both as the
    // actor wrote them
    static Dictionary<string, object> Row(int idx, int skillIdx, int skillCount, string key, int value)
    {
        var d = new Dictionary<string, object> { { "idx", idx } };
        if (skillIdx >= 0) d["skillIdx"] = skillIdx;
        if (skillCount >= 0) d["skillCount"] = skillCount;
        d[key] = value;
        return d;
    }

    static int Int(Dictionary<string, object> d, string key, int fallback)
    {
        object v;
        if (d == null || !d.TryGetValue(key, out v) || v == null) return fallback;
        try { return Convert.ToInt32(v.ToString()); } catch { return fallback; }
    }

    static void Note(int idx, int skillIdx, int skillCount, string what)
        => LastTrace.Add("idx=" + idx + " skillIdx=" + skillIdx + " skillCount=" + skillCount + ": " + what);

    static string Root(Exception e)
    {
        while (e.InnerException != null) e = e.InnerException;
        return e.GetType().Name + ": " + e.Message;
    }
}

public class KeepingCardEvents : NetworkBattleSetupCardEvent
{
    public const string Threw = "keep threw";
    readonly SelfPlayMgr _mgr;

    public KeepingCardEvents(SelfPlayMgr mgr, RegisterActionManager actions, NetworkBattleData data) : base(mgr, actions, data) => _mgr = mgr;

    // after the base, whose first subscriber publishes the skill's count
    protected override void SkillEventSetting(BattleCardBase card, SkillBase skill)
    {
        base.SkillEventSetting(card, skill);
        skill.OnSkillStart -= Keep;
        skill.OnSkillStart += Keep;
    }

    void Keep(SkillBase skill, List<BattleCardBase> cards, SkillConditionCheckerOption option)
    {
        // The AI looks ahead on the same cards
        if (_mgr.IsVirtualBattle) return;
        try { Answer.Keep(_mgr, skill, option); }
        catch (Exception e) { _mgr.Notes.Add(Threw + " on " + skill.SkillPrm.ownerCard.CardId + ": " + e.Message); }
    }
}
