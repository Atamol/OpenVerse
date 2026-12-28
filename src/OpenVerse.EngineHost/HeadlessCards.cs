using System;
using System.Collections.Generic;
using System.Linq;
using Wizard;
using Wizard.Battle;

public class HeadlessBattleData : NetworkBattleData
{
    public HeadlessBattleData(NetworkBattleManagerBase m) : base(m) { }

    protected override ReplaceReceivedCard CreateReplaceReceivedCard(CardDataModel cardData) => new HeadlessReplaceReceivedCard(_battleMgr, cardData);

    // At Ready the stock body reads turnState through the socket agent, and mulligan messages carry no cards to set up
    public override void BeforeSettingReceiveData()
    {
        var uri = receiveData.dataUri;
        if (uri != NetworkBattleDefine.NetworkBattleURI.Deal && uri != NetworkBattleDefine.NetworkBattleURI.Swap
            && uri != NetworkBattleDefine.NetworkBattleURI.Ready)
        {
            base.BeforeSettingReceiveData();
            return;
        }
        if (uri == NetworkBattleDefine.NetworkBattleURI.Ready && GameMgr.GetIns().GetNetworkUserInfoData().TurnState == 1)
            isEnemyFirstTurn = true;
    }
}

// The stock CreateActualCard also moves the new card's view, which needs a card prefab
public class HeadlessReplaceReceivedCard : ReplaceReceivedCard
{
    public HeadlessReplaceReceivedCard(NetworkBattleManagerBase m, CardDataModel d) : base(m, d) { }

    protected override BattleCardBase CreateActualCard(BattlePlayerBase battlePlayer, bool isCardInDeck, bool isOpenDrawSkill)
    {
        var card = _networkBattleMgr.CreateBattleCardWithGameObject(
            new BattleManagerBase.CardCreateInfo(CardId, battlePlayer.IsPlayer, isChoice: false, NetworkBattleDefine.NetworkCardPlaceState.None),
            new BattleManagerBase.IndexInfo(CardIdx), -1, isVirtual: false, isActualCard: true);
        if (!GameMgr.GetIns().IsWatchBattle && _isOpen && _fromState == NetworkBattleDefine.NetworkCardPlaceState.Deck
            && _toStateList.Contains(NetworkBattleDefine.NetworkCardPlaceState.Banish)
            && card.Skills.Any(s => s is Skill_banish && s.OnWhenDraw != 0 && s.ApplyingTargetFilter is SkillTargetSelfFilter))
            return CardCreatorBase.GetDummyInstance();
        InheritedCardData(card);
        if (!(card is SpellBattleCard)) card.Skills.InitTimingInfo();
        ReplaceBuffInfoList(card, _originalDummyCard);
        card.ShallowCopyBuffInfoList(_originalDummyCard);
        SettingTargetDeckSelfCardAddDeckSkillCardList(card, isCardInDeck);
        RemoveOpenCardRemoveAfterActionSkills(card);
        return card;
    }
}

public static class BoardView
{
    public static Dictionary<string, object> Side(BattlePlayerBase p, bool own)
    {
        var d = new Dictionary<string, object>
        {
            ["clan"] = (int)p.Class.Clan,
            ["life"] = p.Class.Life,
            ["pp"] = p.Pp,
            ["ppTotal"] = p.PpTotal,
            ["ep"] = p.CurrentEpCount,
            ["hand"] = p.HandCardList.Count,
            ["buried"] = p.GameBurialRiteCards.Count,
            ["deck"] = p.DeckCardList.Count,
            ["cemetery"] = p.CemeteryList.Count,
            ["field"] = string.Join(" ", p.InPlayCards.OrderBy(c => c.Index)
                .Select(c => $"{c.Index}:{c.CardId}:{c.Atk}/{c.Life}{(c.IsEvolution ? "e" : "")}")),
        };
        // unsorted, as battleCode's hand term weighs each card by its slot
        d["handOrder"] = string.Join(" ", p.HandCardList.Select(c => c.Index));
        if (own)
            d["handCards"] = string.Join(" ", p.HandCardList.OrderBy(c => c.Index).Select(c => $"{c.Index}:{c.CardId}:{c.Cost}"));
        return d;
    }

    public static string Text(BattleManagerBase mgr) => string.Join("\n",
        Side(mgr.BattlePlayer, true).Select(kv => $"self.{kv.Key}={kv.Value}")
            .Concat(Side(mgr.BattleEnemy, false).Select(kv => $"enemy.{kv.Key}={kv.Value}")));

    const int Dummy = 100011010;

    enum Detail { Id, Gone, Full }

    // apart from Side, so a new key here moves none of the checks built on it
    public static Dictionary<string, string> Cards(BattlePlayerBase p, bool own)
    {
        var d = new Dictionary<string, string>();
        bool Hidden(BattleCardBase c) => c == null || !own && c.CardId == Dummy;
        Card(d, "leader", p.Class, Detail.Full);
        foreach (var c in p.InPlayCards.ToList()) Card(d, "field", c, Detail.Full);
        foreach (var c in p.HandCardList.ToList()) if (!Hidden(c)) Card(d, "hand", c, Detail.Full);
        foreach (var c in p.DeckCardList.ToList()) if (!Hidden(c)) Card(d, "deck", c, Detail.Id);
        foreach (var (zone, list) in new[] { ("cemetery", p.CemeteryList), ("banish", p.BanishList) })
        {
            if (list == null) continue;
            d[zone + ".order"] = string.Join(" ", list.Select(c => Hidden(c) ? "?" : c.Index.ToString()));
            foreach (var c in list.ToList()) if (!Hidden(c)) Card(d, zone, c, Detail.Gone);
        }
        return d;
    }

    static void Card(Dictionary<string, string> d, string zone, BattleCardBase c, Detail detail)
    {
        if (c == null) return;
        var at = zone + "." + c.Index + ".";
        void Put(string key, Func<object> read)
        {
            string v;
            try { v = Convert.ToString(read()); }
            catch (Exception e) { v = "threw " + e.GetType().Name; }
            d[at + key] = v;
        }
        Put("id", () => c.CardId);
        if (detail == Detail.Id) return;
        Put("cost", () => c.Cost);
        Put("atk", () => c.Atk);
        Put("life", () => c.Life);
        Put("buffs", () => Sorted(Buffs(c, true)));
        if (detail == Detail.Gone) return;
        var info = c.SkillApplyInformation;
        Put("maxLife", () => c.MaxLife);
        Put("clan", () => (int)c.Clan);
        Put("tribe", () => Sorted(c.Tribe.Select(t => ((int)t).ToString())));
        Put("spellboost", () => c.SpellChargeCount);
        Put("chant", () => c.ChantCount);
        Put("ub", () => info.UnionBurstCount);
        Put("sky", () => info.SkyboundArtCount);
        Put("superSky", () => info.SuperSkyboundArtCount);
        Put("buffCount", () => info.BuffCount);
        Put("buffLifeCount", () => info.BuffLifeCount);
        Put("debuffCount", () => info.DebuffCount);
        Put("kw", () => Keywords(info));
        Put("skills", () => Sorted(Skills(c)));
        Put("skills.order", () => string.Join(",", Skills(c)));
        Put("attach", () => Sorted(Attaches(info)));
        Put("attach.order", () => string.Join(",", Attaches(info)));
        Put("buffs.order", () => string.Join(",", Buffs(c, true)));
        Put("buffs.all", () => Sorted(Buffs(c, false)));
    }

    static string Sorted(IEnumerable<string> xs) => string.Join(",", xs.OrderBy(x => x, StringComparer.Ordinal));

    // A received skill is rebuilt as its NetworkSkill_ subclass
    static string KindOf(SkillBase s)
    {
        var n = s?.GetType().Name ?? "";
        return n.StartsWith("NetworkSkill_") ? n.Substring("Network".Length) : n;
    }

    static string Timing(SkillBase s) => KindOf(s) + "/" + s.SkillPrm?.buildInfo?._timing;

    static int BaseOf(int cardId)
    {
        try { return CardMaster.GetInstanceForBattle().GetCardParameterFromId(cardId)?.BaseCardId ?? cardId; }
        catch { return cardId; }
    }

    static List<string> Skills(BattleCardBase c)
    {
        var r = new List<string>();
        foreach (SkillBase s in c.Skills)
        {
            if (s == null) continue;
            var creator = s.IsAttachedSkill ? s.GetAttachSkill?.SkillPrm?.ownerCard : null;
            r.Add(Timing(s) + (creator != null ? "@" + creator.BaseParameter.BaseCardId : ""));
        }
        return r;
    }

    static List<string> Attaches(ISkillApplyInformation info) =>
        (info?.AttachedSkillsInfo?.CreatorSkillList ?? new List<SkillBase>())
        .Select(s => s == null ? "?" : s.SkillPrm?.ownerCard?.BaseParameter.BaseCardId + ":" + Timing(s)).ToList();

    // InsertBuffInfoIfNeeded files some under the card id and some under the base one, so both go by the base
    static List<string> Buffs(BattleCardBase c, bool stated) =>
        (c.BuffInfoList ?? new List<BuffInfo>())
        .Where(b => b != null && (!stated || b.SkillFrom is Skill_powerup || b.SkillFrom is Skill_power_down
                                  || b.SkillFrom is Skill_attach_skill || b.SkillFrom is Skill_change_affiliation
                                  || b.SkillFrom is Skill_attack_by_life))
        .Select(b => BaseOf(b.BaseCardIDFrom) + ":" + KindOf(b.SkillFrom) + ":" + (b.IsEvolutionSkill ? 1 : 0)).ToList();

    static readonly System.Reflection.PropertyInfo[] Flags = new[]
    {
        "IsGuard", "IsQuick", "QuickCount", "IsRush", "IsKiller", "KillerCount", "IsDrain", "DrainCount", "IsSneak", "SneakCount",
        "IsShieldAll", "IsShieldSkill", "IsShieldSpell", "IsShieldAttack", "IsUntouchable", "IsUntouchableBySpell",
        "IsIndestructible", "IsIgnoreGuard", "IsDamageCut", "NotBeAttackedCount", "IsInfiniteAttack", "IsSkillCantAtkClass",
        "IsSkillCantAtkUnit", "IsAttackByLifeTypeAttack", "IsAttackByLifeTypeBeAttacked", "IsReflectionClass",
        "IsForceAttackUnit", "IsNotBeDebuffed", "IsIndependent",
    }.Select(n => typeof(ISkillApplyInformation).GetProperty(n)).Where(pi => pi != null).ToArray();

    static string Keywords(ISkillApplyInformation info)
    {
        var on = new List<string>();
        foreach (var pi in Flags)
            switch (pi.GetValue(info))
            {
                case true: on.Add(pi.Name); break;
                case int n when n != 0: on.Add(pi.Name + "=" + n); break;
            }
        return string.Join(",", on);
    }
}

public static class HeadlessCards
{
    static int _forecastIndex = 100000;

    // from a patched catch in SequentialVfxPlayer.Update. A received play runs inside one, so a throw loses it unseen
    public static readonly Dictionary<string, int> Swallowed = new Dictionary<string, int>();

    public static void Swallow(Exception e)
    {
        var key = e.GetType().Name + " at " + Frames(e, 5);
        lock (Swallowed) Swallowed[key] = Swallowed.TryGetValue(key, out var n) ? n + 1 : 1;
    }

    // from a patched catch in EnemyAI_Play.CalcMostValuableHandPtnJob, after which the AI plays no hand card that turn
    public static readonly Dictionary<string, int> AIJobThrown = new Dictionary<string, int>();

    public static void AIJobThrew(Exception e)
    {
        var key = e.GetType().Name + " at " + Frames(e, 8);
        lock (AIJobThrown) AIJobThrown[key] = AIJobThrown.TryGetValue(key, out var n) ? n + 1 : 1;
    }

    static string Frames(Exception e, int n) => string.Join(" <- ", new System.Diagnostics.StackTrace(e, false).GetFrames()?.Take(n)
        .Select(f => $"{f.GetMethod()?.DeclaringType?.Name}.{f.GetMethod()?.Name}+IL{f.GetILOffset():x}") ?? Enumerable.Empty<string>());

    // Keeps the AI's lookahead off the real player's index count, as a person's client has no lookahead
    public static int ForecastIndex() => _forecastIndex++;

    // Replaces SkillBaseSummon.CreateDummyToken, which needs the scene's card template
    public static BattleCardBase OverflowToken(bool isPlayer, int tokenId)
    {
        var mgr = BattleManagerBase.GetIns();
        var skills = SkillCreator.CreateBuildInfo(CardMaster.GetInstanceForBattle().GetCardParameterFromId(tokenId));
        return CardCreatorBase.CreateToken(new BattleCardBase.BuildInfo(null, tokenId, mgr.GetBattlePlayer(isPlayer), mgr.GetBattlePlayer(!isPlayer),
            mgr.GetBattlePlayer(isPlayer), skills.normalSkillBuildInfos, skills.evolveSkillBuildInfos, isPlayer, 0,
            NullInnerOptionsBuilder.GetInstance().CreateCardOptions(), mgr, mgr.BattleResourceMgr), createNullView: true);
    }

    // Replaces the SetActive in Skill_fusion_metamorphose.Start, where a view-less card has no wrap object
    public static void SetActiveIfAny(UnityEngine.GameObject go, bool on)
    {
        if (go != null) go.SetActive(on);
    }

    // AIOperationProcessor can swap in a target off its cloned board. The peer resolves it by index, but the sender's
    // skill matches by reference and misses it
    public static List<BattleCardBase> LiveTargets(List<BattleCardBase> targets)
    {
        if (targets == null) return null;
        var mgr = BattleManagerBase.GetIns();
        for (var i = 0; i < targets.Count; i++)
        {
            var c = targets[i];
            if (c == null) continue;
            var owner = mgr.GetBattlePlayer(c.IsPlayer);
            var live = owner.ClassAndInPlayCardList.FirstOrDefault(x => x.Index == c.Index)
                       ?? owner.HandCardList.FirstOrDefault(x => x.Index == c.Index);
            if (live != null) targets[i] = live;
        }
        return targets;
    }

    // CheckSelectTypeSkillTarget's own reads are unbounded, and the throw ends the AI's turn
    public static BattleCardBase SelectableAt(IEnumerable<BattleCardBase> cards, int n) => cards.ElementAtOrDefault(n);

    public static void SetTarget(List<BattleCardBase> targets, int at, BattleCardBase card)
    {
        if (card == null || at < 0 || at >= targets.Count) return;
        // only a trace, as what goes out is a pick a person could make
        if (BattleManagerBase.GetIns() is SelfPlayMgr mgr)
            mgr.Notes.Add($"trace: AI pick {targets[at]?.Index}:{targets[at]?.CardId} is not selectable, swapped for {card.Index}:{card.CardId}");
        targets[at] = card;
    }

    // Skill_select takes a pick but has the default select-all filter, which CheckSelectTypeSkillTarget reads as no pick
    public static bool TakesNoPick(SkillBase skill) => skill.ApplySelectFilter is SkillSelectAllFilter && !(skill is Skill_select);

    sealed class Evolving
    {
        public int Index;
        public bool IsPlayer;
    }

    static volatile Evolving _evolving;

    // GetBurialRiteCount reads the evolve skills only while the evolve UI holds this flag, which the AI never raises.
    // The card is matched by Index, since the AI's lookahead clones are other objects
    public static bool EvolveSelecting(Wizard.Battle.View.IPlayerView view, BattleCardBase card)
    {
        if (view != null && view._isEvolutionSkillSelect) return true;
        var e = _evolving;
        return e != null && card != null && card.Index == e.Index && card.IsPlayer == e.IsPlayer;
    }

    public static void AISelecting(AIVirtualCard card, AIOperationType op) =>
        _evolving = op == AIOperationType.EVOLVE && card != null ? new Evolving { Index = card.CardIndex, IsPlayer = card.IsPlayer } : null;

    public static void AIEvolving(BattleCardBase card) =>
        _evolving = card != null ? new Evolving { Index = card.Index, IsPlayer = card.IsPlayer } : null;

    // lowered before OperateMgr.EvolutionCard, as the UI does, so the evolve itself runs on the stock count
    public static void AIEvolved() => _evolving = null;

    // The AI can come back with no pick for a play that needs one. A person cannot send that, and the stock receiver
    // only echoes such a spell (PlayHandCardReflection.PlayMove)
    public static List<BattleCardBase> FillSelection(BattleCardBase actor, List<BattleCardBase> targets)
    {
        if (actor == null || (targets != null && targets.Count > 0)) return targets;
        var card = actor;
        var transform = actor.GetAccelerateOrCrystallizeTransformSkill();
        if (transform != null) card = BattleManagerBase.GetIns().CreateTransformCardRegisterVfx(actor, transform.TransformId, actor.IsPlayer);
        var pair = new BattlePlayerReadOnlyInfoPair(card.SelfBattlePlayer, card.OpponentBattlePlayer);
        var option = new SkillConditionCheckerOption();
        var skills = card.Skills.ToList();
        var dontStart = skills.FindLastIndex(s => s.PreprocessList.Any(p => p is SkillPreprocessDontSelectStart) && s.CheckCondition(pair, option, isPrePlay: true));
        var fixedUse = skills.FindIndex(s => s is Skill_pp_fixeduse);
        var need = skills.Where((s, i) => s.IsWhenPlaySkill && s.IsUserSelectType && !s.IsEmptyHandedUserSelectType
                                          && i > dontStart && (dontStart == -1 || fixedUse == -1 || i < fixedUse)).ToList();
        if (need.Count == 0) return targets;
        var picked = new List<BattleCardBase>();
        // A burial rite or a choice takes its own slots in the list, in an order this does not rebuild
        if (!skills.Any(s => s.IsBurialRite || s.IsChoiceType))
            foreach (var s in need.Where(s => s.CheckCondition(pair, option, isPrePlay: true)))
                picked.AddRange(s.GetSelectableCards(pair, new SkillConditionCheckerOption()).Where(c => !picked.Contains(c)).Take(s.GetSkillSelectCount()));
        if (picked.Count > 0) return picked;
        if (card is SpellBattleCard && BattleManagerBase.GetIns() is SelfPlayMgr mgr)
            mgr.Notes.Add($"AI played {actor.Index}:{actor.CardId} without the pick its spell {card.CardId} needs, which the stock peer drops (PlayHandCardReflection.PlayMove)");
        return targets;
    }

    // Without a condChoice row the AI gets a null option and still queues the play, which AIPlayCard then indexes. This
    // is what CondChoiceTagCollection falls back to when none of its rows pass
    public static List<AIVirtualCard> UntaggedChoice(AIVirtualCard actor, List<AIVirtualCard> candidates, int count)
    {
        if (candidates == null || count <= 0 || candidates.Count < count) return null;
        var picked = candidates.Take(count).ToList();
        // The hand search looks a pick up in the default token pool, which fanfareChoice ids never go into (ラブロマンスレディ)
        var tokens = actor?.SelfField?.AI?.tokenManager;
        if (tokens != null)
            foreach (var c in picked)
                if (c != null && !tokens.IsRegisteredToken(c.BaseId, actor.IsAlly)) tokens.AddTokenFromId(c.BaseId, actor.IsAlly);
        return picked;
    }

    // Tags go on in hand, where an IS_ON_FIELD one makes no activate counter. IS_SKILL_OCCURRED then stays false for a
    // card the lookahead plays, and Master Chef's healHeal (ai_ally_common_21_5) heals forever
    public static void AICounters(AIVirtualCard card)
    {
        if (card == null || !card.IsOnField) return;
        var counts = card.TagCollectionContainer?.ActivateCountTags;
        if (counts == null || !counts.HasTag) return;
        foreach (var tag in counts.TagList.ToList()) counts.ExecuteWhenAddTag(card, card.SelfField, tag, null);
    }
}
