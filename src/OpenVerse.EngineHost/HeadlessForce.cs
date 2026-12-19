using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Wizard;
using Wizard.Battle;

// kind is play, accelerate, crystallize, enhance[:pp], choice:<n>, evolve[:<n>] or fusion[:<n>]. n is an option from 1
// or its card id, and for fusion the most ingredients. fusion:=<n> waits until exactly n can go in at once, for
// conditions that count a single fusion's ingredients
public sealed class ForceRule
{
    public int Card;
    public string Kind;
    public int Arg;
    public bool Exact;
    public int From = 1;
    public int Times = 1;
    public int Used;
    public int LastTurn = -1;
    public string Why;
    public bool Seen;

    public string Name => Arg > 0 ? $"{Kind}:{(Exact ? "=" : "")}{Arg}" : Kind;
}

// Takes the touch UI's path, so accelerate, crystallize and enhance are the engine's own pick at the PP left. The
// BattleCardSelect and Start/Complete select calls only move views and feed the replay recorder, so they are left out
public static class ForcedPlays
{
    static readonly List<ForceRule> Rules = new List<ForceRule>();
    static readonly List<Dictionary<string, object>> Log = new List<Dictionary<string, object>>();
    static Pending _pending;

    sealed class Pending
    {
        public ForceRule Rule;
        public int Idx, CardId, Outbox, Pp, Ep, Turn, Option;
        public string Threw;
        public List<int> Fused;
    }

    public static bool Any => Rules.Count > 0;

    public static void Load(IEnumerable<string> lines)
    {
        Rules.Clear();
        string[] head = null;
        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith("#")) continue;
            var f = line.Split('\t');
            if (head == null) { head = f; continue; }
            string Col(string name, string dflt)
            {
                var i = Array.IndexOf(head, name);
                return i >= 0 && i < f.Length && f[i].Length > 0 ? f[i] : dflt;
            }
            var kind = Col("kind", "play").Split(':');
            var exact = kind[0] == "fusion" && kind.Length > 1 && kind[1].StartsWith("=");
            Rules.Add(new ForceRule
            {
                Card = int.Parse(Col("card", "0")), Kind = kind[0], Arg = kind.Length > 1 ? int.Parse(exact ? kind[1].Substring(1) : kind[1]) : 0, Exact = exact,
                From = int.Parse(Col("from", "1")), Times = int.Parse(Col("times", "1")),
            });
        }
    }

    public static void Reset()
    {
        foreach (var r in Rules) { r.Used = 0; r.LastTurn = -1; r.Why = null; r.Seen = false; }
        Log.Clear();
        _pending = null;
    }

    static bool Same(BattleCardBase c, int id)
    {
        if (c == null) return false;
        if (c.CardId == id || c.BaseParameter.BaseCardId == id) return true;
        try { return CardMaster.GetInstanceForBattle().GetCardParameterFromId(id)?.BaseCardId == c.BaseParameter.BaseCardId; }
        catch { return false; }
    }

    static IEnumerable<ForceRule> Open(int turn) =>
        Rules.Where(r => r.Used < r.Times && turn >= r.From && r.LastTurn != turn);

    static List<BattleCardBase> Cards(SelfPlayMgr mgr, ForceRule r) =>
        (r.Kind == "evolve" ? mgr.BattlePlayer.InPlayCards.Where(c => c.IsUnit && !c.IsEvolution) : mgr.BattlePlayer.HandCardList)
        .Where(c => Same(c, r.Card)).ToList();

    public static bool Wanted(SelfPlayMgr mgr, int turn) =>
        _pending == null && Open(turn).Any(r => Cards(mgr, r).Count > 0);

    public static bool Start(SelfPlayMgr mgr, int turn)
    {
        if (_pending != null) return false;
        foreach (var r in Open(turn).ToList())
        {
            var cards = Cards(mgr, r);
            if (cards.Count == 0) continue;
            r.Seen = true;
            foreach (var card in cards)
            {
                PlayPlan plan;
                try { plan = r.Kind == "evolve" ? PlanEvolve(mgr, r, card) : r.Kind == "fusion" ? PlanFusion(mgr, r, card) : Plan(mgr, r, card); }
                catch (Exception e) { plan = No("checking it threw: " + Headless.Root(e)); }
                if (plan.Why != null) { r.Why ??= plan.Why; continue; }
                _pending = new Pending
                {
                    Rule = r, Idx = card.Index, CardId = card.CardId, Outbox = mgr.Outbox.Count, Pp = mgr.BattlePlayer.Pp,
                    Ep = mgr.BattlePlayer.CurrentEpCount, Turn = turn, Option = plan.Option,
                    Fused = r.Kind == "fusion" ? plan.Selected.Select(c => c.CardId).ToList() : null,
                };
                r.LastTurn = turn;
                r.Used++;
                try
                {
                    mgr.Notes.Add($"trace: forced {r.Name} {card.Index}:{card.CardId} at pp {mgr.BattlePlayer.Pp}/{mgr.BattlePlayer.PpTotal}" +
                                  (plan.Selected?.Count > 0 ? " -> " + string.Join(",", plan.Selected.Select(c => $"{(c.IsPlayer ? "" : "e")}{c.Index}:{c.CardId}")) : ""));
                    plan.Run();
                }
                // The AI's own handlers run after the network's send, so the message may be out already
                catch (Exception e) { _pending.Threw = Headless.Root(e); }
                return true;
            }
        }
        return false;
    }

    public static void Settle(SelfPlayMgr mgr)
    {
        var p = _pending;
        if (p == null) return;
        _pending = null;
        bool evolve = p.Rule.Kind == "evolve", fusion = p.Rule.Kind == "fusion";
        var own = mgr.Outbox.Skip(p.Outbox).Where(o => (string)o["uri"] == "PlayActions")
            .Select(o => (Dictionary<string, object>)o["body"])
            .Where(b => b.TryGetValue("playIdx", out var i) && Convert.ToInt32(i) == p.Idx).ToList();
        int TypeOf(Dictionary<string, object> b) => Convert.ToInt32(b["type"]);
        var sent = own.FirstOrDefault(b => evolve ? TypeOf(b) is 20 or 21 : !fusion || TypeOf(b) == 40);
        var actions = sent != null && sent.TryGetValue("keyAction", out var ka) && ka is IEnumerable list
            ? list.OfType<Dictionary<string, object>>().ToList()
            : new List<Dictionary<string, object>>();
        var keys = actions.Select(k => Convert.ToInt32(k["type"])).ToList();
        List<int> Picked(params int[] types) => actions.Where(k => types.Contains(Convert.ToInt32(k["type"])))
            .SelectMany(k => k.TryGetValue("selectCard", out var sc) && sc is IDictionary<string, object> d && d.TryGetValue("cardId", out var ids) && ids is IEnumerable idList
                ? idList.Cast<object>().Select(Convert.ToInt32) : Enumerable.Empty<int>())
            .ToList();
        // 7 is the choice of what to evolve into
        var chosen = Picked(1, 5, 7);
        var want = p.Rule.Kind == "accelerate" ? 2 : p.Rule.Kind == "crystallize" ? 3 : fusion ? 4
            : p.Rule.Kind == "choice" || (evolve && p.Option != 0) ? -1 : 0;
        string why = null;
        if (sent == null) why = own.Count > 0 ? $"a type {TypeOf(own[0])} went out instead"
            : p.Threw != null ? "threw before its PlayActions went out" : "no PlayActions went out";
        else if (want > 0 && !keys.Contains(want)) why = $"sent keyAction [{string.Join(",", keys)}], not {want}";
        else if (want < 0 && !keys.Any(k => k == 1 || k == 5 || k == 7)) why = $"sent keyAction [{string.Join(",", keys)}], no choice";
        else if (want < 0 && p.Option != 0 && !chosen.Contains(p.Option)) why = $"chose [{string.Join(",", chosen)}], not {p.Option}";
        else if (fusion && !Picked(4).SequenceEqual(p.Fused)) why = $"fused [{string.Join(",", Picked(4))}], not [{string.Join(",", p.Fused)}]";
        var e = Entry(p.Rule, p.Turn, p.CardId, why == null, why);
        e["idx"] = p.Idx;
        e["pp"] = $"{p.Pp}->{mgr.BattlePlayer.Pp}";
        if (evolve) e["ep"] = $"{p.Ep}->{mgr.BattlePlayer.CurrentEpCount}";
        if (keys.Count > 0) e["keyAction"] = keys.Cast<object>().ToList();
        if (evolve && chosen.Count > 0) e["chose"] = chosen.Cast<object>().ToList();
        if (fusion && p.Fused.Count > 0) e["fused"] = p.Fused.Cast<object>().ToList();
        if (fusion && p.Fused.Count < p.Rule.Arg) e["asked"] = p.Rule.Arg;
        if (p.Threw != null) e["threw"] = p.Threw;
    }

    public static void EndTurn(SelfPlayMgr mgr, int turn)
    {
        Settle(mgr);
        foreach (var r in Rules.Where(r => r.Why != null && r.LastTurn != turn))
            Entry(r, turn, r.Card, false, r.Why);
        foreach (var r in Rules) r.Why = null;
    }

    public static List<Dictionary<string, object>> Take(SelfPlayMgr mgr, bool final)
    {
        if (final)
            foreach (var r in Rules.Where(r => !r.Seen && r.Used == 0 && mgr.BattlePlayer.BattleStartDeckCardList.Any(c => Same(c, r.Card))))
                Entry(r, 0, r.Card, false, r.Kind == "evolve" ? "never on the board when it could have been evolved" : "never in hand when it could have been played");
        var taken = Log.ToList();
        Log.Clear();
        return taken;
    }

    static Dictionary<string, object> Entry(ForceRule r, int turn, int card, bool ok, string why)
    {
        var e = new Dictionary<string, object> { ["ownTurn"] = turn, ["card"] = card, ["rule"] = r.Card, ["kind"] = r.Name, ["ok"] = ok };
        if (why != null) e["why"] = why;
        Log.Add(e);
        return e;
    }

    sealed class PlayPlan
    {
        public string Why;
        public int Option;
        public List<BattleCardBase> Selected;
        public Action Run;
    }

    static PlayPlan No(string why) => new PlayPlan { Why = why };

    static string Blocked(SelfPlayMgr mgr) =>
        !mgr.BattlePlayer.IsSelfTurn || mgr.IsBattleEnd ? "not this side's turn"
        : BattleManagerBase.IsForecast || mgr.IsRecovery ? "the AI's lookahead has the flags up" : null;

    static PlayPlan Plan(SelfPlayMgr mgr, ForceRule r, BattleCardBase act)
    {
        var self = mgr.BattlePlayer;
        int pp = self.Pp;
        if (Blocked(mgr) is { } blocked) return No(blocked);
        // TouchControl.WillPlayCardFromHand
        if (!act.Movable() || !act.AreCanPlayConditionsFulfilled) return No($"not playable at {pp} pp (cost {act.Cost})");

        // TouchControl.CreateSetCardProcessor and SetCardProcessor.Start
        var selectSkills = act.GetSelectTypeSkill().Where(s => s.OnWhenChoiceBrave == 0).ToList();
        BattleCardBase transformCard = null;
        List<SkillBase> transformSkills = null;
        var mutation = false;
        var t = act.GetAccelerateOrCrystallizeTransformSkill();
        if (t != null)
        {
            var owner = t.SkillPrm.ownerCard;
            transformCard = mgr.CreateTransformCardRegisterVfx(owner, t.TransformId + (owner.BaseParameter.IsFoil ? 1 : 0), owner.IsPlayer);
            transformSkills = transformCard.GetSelectTypeSkill().ToList();
            mutation = act.CheckConditionFixedUseCost(isPrePlay: true) && act.CalcFixedUseCost(pp) < act.Cost;
        }
        var accelerateSelect = mutation && transformSkills.Count > 0 && !transformSkills.Any(s => s.IsChoiceType);

        switch (r.Kind)
        {
            case "accelerate":
            case "crystallize":
                var accelerate = r.Kind == "accelerate";
                if (!(accelerate ? act.HasSkillAccelerate : act.HasSkillCrystallize)) return No($"has no {r.Kind}");
                if (!mutation || (accelerate ? t.OnWhenAccelerate : t.OnWhenCrystallize) == 0)
                    return No($"{pp} pp does not {r.Kind} it (cost {act.Cost})");
                break;
            case "enhance":
                if (mutation) return No($"{pp} pp would accelerate or crystallize it");
                var use = act.CheckConditionFixedUseCost(isPrePlay: true) ? act.CalcFixedUseCost(pp) : -1;
                if (use < 0 || !act.Skills.Any(s => s is Skill_pp_fixeduse f && f._fixedUsePP == use && !f.IsAccelerateOrCrystallize))
                    return No($"no enhance at {pp} pp");
                if (r.Arg > 0 && use != r.Arg) return No($"{pp} pp enhances at {use}, not {r.Arg}");
                break;
            case "play":
                // An accelerated or crystallized play skips the fanfare, which is what a play rule is for
                if (mutation) return No($"{pp} pp would accelerate or crystallize it");
                break;
            case "choice":
                break;
            default:
                return No($"unknown kind {r.Kind}");
        }
        var played = mutation ? transformCard : act;
        if (!(played is SpellBattleCard) && self.InPlayCards.Count() >= 5) return No("the board is full");

        // SetCardProcessor.End's branches
        List<BattleCardBase> selected = null;
        string stop = null;
        var steps = new List<Func<Wizard.Battle.View.Vfx.VfxBase>>();
        var chose = false;
        var option = 0;
        if (selectSkills.Any(s => s.IsChoiceType))
        {
            chose = true;
            selected = Choose(mgr, r, act, selectSkills, null, steps, out stop, out option);
        }
        else if (transformCard != null && transformSkills != null)
        {
            chose = transformSkills.Any(s => s.IsChoiceType);
            if (chose) selected = Choose(mgr, r, act, transformSkills, transformCard, steps, out stop, out option);
            else if (transformSkills.Count > 0) selected = Targets(mgr, act, transformSkills, null, transformCard, out stop);
        }
        else if (selectSkills.Count > 0) selected = Targets(mgr, act, selectSkills, null, null, out stop);
        if (stop != null) return No(stop);
        // A choice whose condition fails is not offered
        if (r.Kind == "choice" && !chose) return No("offers no choice now");

        return new PlayPlan
        {
            Option = option,
            Selected = selected,
            Run = () =>
            {
                mgr.VfxMgr.RegisterSequentialVfx(mgr.OperateMgr.InitSetCard(act, true, selectSkills.Count > 0, isRecovery: false,
                    isChoiceSelect: false, isAccelerateSelect: accelerateSelect, registerDirectlyToVfxManager: true, isFusionWait: false));
                foreach (var step in steps) mgr.VfxMgr.RegisterSequentialVfx(step());
                mgr.VfxMgr.RegisterSequentialVfx(mgr.OperateMgr.PlayCard(act, true, selected, isRecovery: false, selectChoiceId: null, isChoiceBrave: false));
            },
        };
    }

    // EvolutionSimpleProcessor and CheckEvolutionCardProcessor's branches
    static PlayPlan PlanEvolve(SelfPlayMgr mgr, ForceRule r, BattleCardBase act)
    {
        var self = mgr.BattlePlayer;
        if (Blocked(mgr) is { } blocked) return No(blocked);
        if (!act.CanEvolution(isSkill: false, isSelfBattlePlayer: true))
            return No(self.EvolveWaitTurnCount > 0 ? $"evolving opens in {self.EvolveWaitTurnCount} turns"
                : !self.NowTurnEvol ? "this turn's evolve is spent"
                : act.SkillApplyInformation.CantEvolutionList.Any(f => (f & Skill_cant_evolution.BIT_FLAG_EPUSE) != 0) ? "an effect keeps it from being evolved"
                : $"{self.CurrentEpCount} ep left, needs {act.SkillApplyInformation.GetEp()}");
        if (mgr.IsStopOperate || !act.AreCanEvolveConditionsFulfilled) return No("the evolve button is off");

        List<BattleCardBase> selected = null;
        string stop = null;
        var steps = new List<Func<Wizard.Battle.View.Vfx.VfxBase>>();
        var option = 0;
        var chose = false;
        // The UI holds this until EvolutionCardProcessor, so GetBurialRiteCount counts the evolve skills for the picks
        self.PlayerBattleView._isEvolutionSkillSelect = true;
        try
        {
            var skills = act.GetSelectTypeSkill(isEvolve: true, isFusion: false, isRegister: false, isEvolutionSimpleProcessor: true).ToList();
            if (skills.Count > 0) ClearLastTargets(act);
            chose = skills.Any(s => s.IsChoiceType);
            if (chose) selected = Choose(mgr, r, act, skills, null, steps, out stop, out option);
            else if (skills.Count > 0) selected = Targets(mgr, act, skills, null, null, out stop);
        }
        finally { self.PlayerBattleView._isEvolutionSkillSelect = false; }
        if (stop != null) return No(stop);
        if (r.Arg > 0 && !chose) return No("offers no choice now");

        return new PlayPlan
        {
            Option = option,
            Selected = selected,
            Run = () =>
            {
                foreach (var step in steps) mgr.VfxMgr.RegisterSequentialVfx(step());
                mgr.VfxMgr.RegisterSequentialVfx(mgr.OperateMgr.EvolutionCard(act, true, selected));
            },
        };
    }

    // FusionTargetSelectTouchProcessor
    static PlayPlan PlanFusion(SelfPlayMgr mgr, ForceRule r, BattleCardBase act)
    {
        if (Blocked(mgr) is { } blocked) return No(blocked);
        var fusion = act.Skills.FirstOrDefault(s => s is Skill_fusion);
        if (fusion == null) return No("has no fusion");
        if (act.IsAlreadyFusionInThisTurn) return No("already fused this turn");
        var offered = fusion.GetSelectableCards(mgr.GetBattlePlayerPair(true), new SkillConditionCheckerOption()).ToList();
        if (offered.Count == 0) return No("nothing in hand to fuse with");
        if (!act.IsFusionable) return No("its fusion condition is not met");

        var picks = offered;
        if (!act.HasNoSelectFusionSkill)
        {
            // The decide button lights up from one pick at the usual cap of eight, and at exactly the cap below that
            var max = fusion.GetSkillSelectCount();
            var least = max < 8 ? max : 1;
            var count = Math.Min(r.Arg > 0 ? Math.Min(r.Arg, max) : least, offered.Count);
            if (count < least) return No($"{count} ingredients to pick, and the UI takes {least}");
            picks = offered.Take(count).ToList();
        }
        if (r.Exact && picks.Count != r.Arg) return No($"{picks.Count} ingredients could go in at once, not {r.Arg}");
        ClearLastTargets(act);
        return new PlayPlan
        {
            Selected = picks,
            Run = () => mgr.VfxMgr.RegisterSequentialVfx(mgr.OperateMgr.FusionCard(act, true, picks)),
        };
    }

    // Each select processor does this as it opens
    static void ClearLastTargets(BattleCardBase act)
    {
        act.SelfBattlePlayer.LastTargetCardsList.Clear();
        act.OpponentBattlePlayer.LastTargetCardsList.Clear();
    }

    // The forms one card can evolve into share a base id, so it names an option only when no other has it
    static BattleCardBase OptionOf(List<BattleCardBase> options, int id)
    {
        var own = options.FirstOrDefault(o => o.CardId == id || o.BaseParameter.NormalCardId == id);
        if (own != null) return own;
        var same = options.Where(o => Same(o, id)).ToList();
        return same.Count == 1 ? same[0] : null;
    }

    // ChoiceTouchProcessor. The picked options lead the selection list and their targets follow
    static List<BattleCardBase> Choose(SelfPlayMgr mgr, ForceRule r, BattleCardBase act, List<SkillBase> choiceSkills,
                                       BattleCardBase accelerateCard, List<Func<Wizard.Battle.View.Vfx.VfxBase>> steps, out string stop, out int option)
    {
        stop = null;
        option = 0;
        var skill = choiceSkills[0];
        var pair = new BattlePlayerReadOnlyInfoPair(skill.SkillPrm.selfBattlePlayer, skill.SkillPrm.opponentBattlePlayer);
        var options = skill.GetSelectableCards(pair, new SkillConditionCheckerOption())
            .Select(c => mgr.CreateTransformCardRegisterVfx(act, c.CardId, act.IsPlayer, null, isRecoveryFinish: false, isChoice: true)).ToList();
        var need = Wizard.Battle.Touch.ChoiceUtility.GetNumberOfCardsToSelect(skill);
        if (options.Count < need) { stop = $"{options.Count} choice options, {need} to pick"; return null; }
        BattleCardBase wanted = null;
        if (r.Kind == "evolve" && r.Arg == 0) wanted = options[0];
        else if (r.Kind == "choice" || r.Kind == "evolve")
        {
            wanted = r.Arg >= 1000 ? OptionOf(options, r.Arg) : r.Arg >= 1 && r.Arg <= options.Count ? options[r.Arg - 1] : null;
            if (wanted == null)
            {
                stop = $"option {r.Arg} not among [{string.Join(",", options.Select(o => o.CardId))}]";
                return null;
            }
        }
        if (wanted != null) option = wanted.CardId;
        var picked = new List<BattleCardBase>();
        if (wanted != null) picked.Add(wanted);
        picked.AddRange(options.Where(o => o != wanted).Take(need - picked.Count));
        picked = options.Where(picked.Contains).ToList();

        var holder = accelerateCard ?? act;
        var transforms = holder.Skills.HaveChoiceTransformSkill();
        var selected = new List<BattleCardBase>(picked);
        if (!transforms && act.IsInHand)
            foreach (var _ in picked) steps.Add(() => mgr.OperateMgr.InitSetCard(act, true, isSelect: true, isRecovery: false, isChoiceSelect: true));
        else if (transforms && picked.LastOrDefault(c => c.GetSelectTypeSkill().Any(s => s != skill)) is { } withTargets)
            steps.Add(() => mgr.OperateMgr.InitSetCard(withTargets, true, isSelect: true));

        // CreateAfterSelectTouchProcessor
        var rest = choiceSkills.Skip(1).ToList();
        if (holder.Skills.Any(s => s is Skill_transform))
        {
            var first = picked[0];
            var skills = first.GetSelectTypeSkill().ToList();
            if (skills.Count > 0) return Targets(mgr, act, skills, selected, first, out stop);
        }
        else if (rest.Count > 0) return Targets(mgr, act, rest, selected, null, out stop);
        return selected;
    }

    // SkillTargetSelectTouchProcessor, one per pick
    static List<BattleCardBase> Targets(SelfPlayMgr mgr, BattleCardBase act, List<SkillBase> skills, List<BattleCardBase> selected,
                                        BattleCardBase transformCard, out string stop)
    {
        stop = null;
        selected = selected ?? new List<BattleCardBase>();
        var queue = act.GetSelectSkillsNoDuplication(skills);
        var sameSkill = new List<BattleCardBase>();
        var pair = mgr.GetBattlePlayerPair(true);
        var holder = transformCard ?? act;
        var burials = (mgr.BattlePlayer.PlayerBattleView._isEvolutionSkillSelect ? holder.EvolutionSkills : holder.Skills).Count(s => s.IsBurialRite);
        var askedAgain = new HashSet<SkillBase>();
        while (queue.Count > 0)
        {
            // ExtractionSelectSkill: a necromance skill right behind takes the same pick, and is the one asked
            var skill = queue[0];
            queue.RemoveAt(0);
            var count = 1;
            while (queue.Count > 0 && queue[0].PreprocessList.Any(p => p is SkillPreprocessNecromance))
            {
                skill = queue[0];
                queue.RemoveAt(0);
                count++;
            }
            List<BattleCardBase> offered;
            if (!queue.Contains(skill) && skill.IsBurialRite && selected.Count < burials)
            {
                // A burial rite that also targets asks again for its target once the rest are picked
                if (skill.IsUserSelectType && askedAgain.Add(skill)) queue.Add(skill);
                offered = SkillPreprocessBurialRite.GetBurialRiteTarget(holder.SelfBattlePlayer, holder).Where(c => !selected.Contains(c)).ToList();
            }
            else
            {
                var option = new SkillConditionCheckerOption();
                foreach (var s in selected) option.SelectedCards.Add(new SkillConditionCheckerOption.SkillAndSelectTarget(s, null));
                offered = skill.GetSelectableCards(pair, option, false, sameSkill).ToList();
                if (offered.Count == 0) offered = skill.GetSelectableCards(pair, option, true, sameSkill).ToList();
            }
            if (offered.Count == 0) continue;
            if (skill.IsBurialRite && selected.Count == 0 && offered.Any(c => !c.IsInHand || !c.IsPlayer))
            {
                stop = "its burial rite offers a card outside the hand";
                return null;
            }
            if (transformCard != null) offered.Remove(transformCard);
            if (skill.OnWhenEvolveStart == 0 && !(act is ClassBattleCardBase)) offered.Remove(act);
            offered = offered.Where(c => c.AreCanBeSelectedConditionsFulfilled).ToList();
            // Unlike an empty offer, one emptied by these drops is a pick a person can only cancel
            if (offered.Count == 0)
            {
                stop = "a pick offers only cards that cannot be touched";
                return null;
            }
            var pick = offered[0];
            for (var i = 0; i < count; i++) selected.Add(pick);
            if (queue.Count > 0)
            {
                if (queue[0] == skill) sameSkill.Add(pick);
                else sameSkill.Clear();
            }
        }
        return selected;
    }
}
