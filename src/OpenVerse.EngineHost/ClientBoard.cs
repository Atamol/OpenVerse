using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Wizard;
using Wizard.Battle;
using Wizard.Battle.View.Vfx;
using Wizard.BattleMgr;

public static class ClientBoard
{
    public static SelfPlayMgr Build(int seed, bool first, int[] deck, int[] ownHand, int[] enemyHand, int selfIdxSeed = -1, int oppoIdxSeed = -1)
    {
        var mgr = Open(seed, first, deck);
        Deal(mgr, mgr.BattlePlayer, ownHand);
        Deal(mgr, mgr.BattleEnemy, enemyHand);
        Pump(mgr, null);
        // as at the end of the mulligan, or the first TurnStart carries the opening draw
        mgr.ClearRegisterCardList();
        return Close(mgr, selfIdxSeed, oppoIdxSeed);
    }

    public static SelfPlayMgr BuildToMulligan(int seed, bool first, int[] deck)
    {
        var mgr = Open(seed, first, deck);
        // Matched's turnState, read at Ready to tell who starts
        GameMgr.GetIns().GetNetworkUserInfoData().TurnState = first ? 0 : 1;
        HeadlessMulligan.Install(mgr);
        mgr.networkBattleData.SetReceiveData(new NetworkBattleReceiver.ReceiveData());
        return mgr;
    }

    public static SelfPlayMgr BuildAfterMulligan(int seed, bool first, int[] deck, int[] ownHand, int[] ownSwap, int[] enemyHand,
                                                 int selfIdxSeed, int oppoIdxSeed)
    {
        var mgr = Open(seed, first, deck);
        HeadlessMulligan.Replay(mgr, ownHand, ownSwap, enemyHand);
        return Close(mgr, selfIdxSeed, oppoIdxSeed);
    }

    static SelfPlayMgr Open(int seed, bool first, int[] deck)
    {
        UnityEngine.Random.InitState(seed);
        var mgr = new SelfPlayMgr(new HeadlessContentsCreator(seed));
        Headless.T("GameMgr").GetField("_battleMgr", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(Headless.GameMgrIns, mgr);
        typeof(BattlePlayer).GetProperty("PlayerBattleView").SetValue(mgr.BattlePlayer, new Wizard.Battle.View.NullPlayerView());
        typeof(BattleEnemy).GetProperty("BattleEnemyView").SetValue(mgr.BattleEnemy, new Wizard.Battle.View.NullBattlePlayerView());
        mgr.TurnPanelControl = new HeadlessTurnPanelControl();
        mgr.BattleUIContainer = new BattleUIContainer();
        Headless.SeedInstance(mgr.BattleUIContainer, 2);
        mgr.BtlUIContainer = new UnityEngine.GameObject("BtlUI");
        mgr.BtlContainer = new UnityEngine.GameObject("Btl");
        mgr.Battle3DContainer = new UnityEngine.GameObject("Battle3D");
        mgr.DetailMgr.DetailPanelControl = new HeadlessDetailPanelControl();
        HeadlessFix.Apply(mgr);
        // The relay stamps 0 on everything it relays after Ready
        GameMgr.GetIns().GetNetworkUserInfoData().TurnState = 0;

        // decks after the player events, or OnEvolveEvent is subscribed twice
        mgr.SetupBattlePlayersEvent();
        Fill(mgr, mgr.BattlePlayer, true, deck);
        Fill(mgr, mgr.BattleEnemy, false, Enumerable.Repeat(100011010, 40).ToArray());
        mgr.SetupInitialGameState(first, true, 20, 20);
        mgr.StartOpening(first ? 0 : 1);
        Pump(mgr, null);
        // Hooks the turn triggers. The client calls it on a resource load that never comes headless
        typeof(NetworkStandardBattleMgr).GetMethod("SetupNetworkBattlePlayersEvent", BindingFlags.NonPublic | BindingFlags.Instance)
            .Invoke(mgr, null);
        return mgr;
    }

    static SelfPlayMgr Close(SelfPlayMgr mgr, int selfIdxSeed, int oppoIdxSeed)
    {
        // the Deal's idxChangeSeed and oppoIdxChangeSeed, which pick the slot a card put back into a deck takes
        mgr.CreateXorShift(selfIdxSeed, oppoIdxSeed);
        mgr.IsMulliganEnd = true;
        // Network skills read the last received message on every check, and a real client always has one
        mgr.networkBattleData.SetReceiveData(new NetworkBattleReceiver.ReceiveData());
        return mgr;
    }

    public static string Receive(SelfPlayMgr mgr, string uri, Dictionary<string, object> body, int playSeq)
    {
        if (!Enum.TryParse(uri, out NetworkBattleDefine.NetworkBattleURI parsed)) return "unknown uri " + uri;
        body["uri"] = uri;
        body["playSeq"] = playSeq;
        var ok = mgr.GetNetworkBattleReceiver().ReceivedMessage(parsed, true, body);
        Pump(mgr, null);
        return ok ? "" : "receiver rejected it";
    }

    public static string Replay(SelfPlayMgr mgr, string uri, Dictionary<string, object> body)
    {
        try
        {
            if (uri == "TurnEndActions")
            {
                if (mgr.BattlePlayer.IsSelfTurn && !mgr.IsBattleEnd)
                {
                    mgr.VfxMgr.RegisterSequentialVfx(mgr.OperateMgr.TurnEndOperation(true));
                    Pump(mgr, null);
                }
                return "";
            }
            if (uri != "PlayActions") return "";
            int type = Convert.ToInt32(body["type"]), idx = Convert.ToInt32(body["playIdx"]);
            var targets = ReplayTargets(mgr, body);
            var choices = ReplayChoices(body);
            BattleCardBase Own(IEnumerable<BattleCardBase> zone) => zone.FirstOrDefault(c => c != null && c.Index == idx);
            VfxBase v;
            switch (type)
            {
                case 30 when IsChoiceBrave(body):
                case 31 when IsChoiceBrave(body):
                {
                    v = mgr.OperateMgr.PlayCard(mgr.BattlePlayer.Class, true, targets, false, BraveChoices(body), isChoiceBrave: true);
                    break;
                }
                case 30:
                case 31:
                {
                    var card = Own(mgr.BattlePlayer.HandCardList);
                    if (card == null) return $"play of idx {idx}: not in hand";
                    mgr.VfxMgr.RegisterSequentialVfx(mgr.OperateMgr.InitSetCard(card, true, targets.Count > 0));
                    v = mgr.OperateMgr.PlayCard(card, true, targets, false, choices.Count > 0 ? choices : null);
                    break;
                }
                case 20:
                case 21:
                {
                    var card = Own(mgr.BattlePlayer.InPlayCards);
                    if (card == null) return $"evolution of idx {idx}: not in play";
                    v = mgr.OperateMgr.EvolutionCard(card, true, targets, choices.Count > 0 ? choices : null);
                    break;
                }
                case 10:
                {
                    var card = Own(mgr.BattlePlayer.InPlayCards);
                    if (card == null) return $"attack by idx {idx}: not in play";
                    if (targets.Count == 0) return $"attack by idx {idx}: no target";
                    v = mgr.OperateMgr.Attack(card, targets[0], true);
                    break;
                }
                case 40:
                {
                    var card = Own(mgr.BattlePlayer.HandCardList);
                    if (card == null) return $"fusion of idx {idx}: not in hand";
                    v = mgr.OperateMgr.FusionCard(card, true, targets);
                    break;
                }
                default:
                    return $"type {type} is not replayed";
            }
            mgr.VfxMgr.RegisterSequentialVfx(v);
            Pump(mgr, null);
            return "";
        }
        catch (Exception e) { return "threw: " + Headless.Root(e); }
    }

    static List<BattleCardBase> ReplayTargets(SelfPlayMgr mgr, Dictionary<string, object> body)
    {
        var r = new List<BattleCardBase>();
        // The relay renames it oppoTargetList for the peer
        if (!(body.TryGetValue("targetList", out var tl) || body.TryGetValue("oppoTargetList", out tl)) || !(tl is IEnumerable<object> entries)) return r;
        foreach (var e in entries.OfType<Dictionary<string, object>>())
        {
            int idx = Convert.ToInt32(e["targetIdx"]);
            var side = e.TryGetValue("isSelf", out var s) && Convert.ToInt32(s) == 1 ? (BattlePlayerBase)mgr.BattlePlayer : mgr.BattleEnemy;
            var card = idx == 0 ? side.Class : new IEnumerable<BattleCardBase>[]
                { side.InPlayCards, side.HandCardList, side.DeckCardList, side.CemeteryList, side.BanishList }
                .SelectMany(z => z ?? Enumerable.Empty<BattleCardBase>()).FirstOrDefault(c => c != null && c.Index == idx);
            if (card != null) r.Add(card);
        }
        return r;
    }

    // keyAction's Choice, HaveBeforeSkillChoice and ChoiceEvolution. selectCard is {cardId:[..]} from the client and a
    // bare list once the relay has reshaped it
    static readonly int[] ChoiceKeys = { 1, 5, 7 };

    static IEnumerable<Dictionary<string, object>> Keys(Dictionary<string, object> body, int type) =>
        body.TryGetValue("keyAction", out var ka) && ka is IEnumerable<object> keys
            ? keys.OfType<Dictionary<string, object>>().Where(k => k.TryGetValue("type", out var t) && Convert.ToInt32(t) == type)
            : Enumerable.Empty<Dictionary<string, object>>();

    static bool IsChoiceBrave(Dictionary<string, object> body) => Keys(body, 8).Any();

    static List<int> BraveChoices(Dictionary<string, object> body)
    {
        var r = new List<int>();
        foreach (var k in Keys(body, 8))
        {
            if (!k.TryGetValue("selectCard", out var sc)) continue;
            var picked = sc is Dictionary<string, object> pick && pick.TryGetValue("cardId", out var inner) ? inner : sc;
            if (picked is IEnumerable<object> ids) r.AddRange(ids.Select(Convert.ToInt32));
        }
        return r;
    }

    static List<int> ReplayChoices(Dictionary<string, object> body)
    {
        var r = new List<int>();
        if (body.TryGetValue("keyAction", out var ka) && ka is IEnumerable<object> keys)
            foreach (var k in keys.OfType<Dictionary<string, object>>())
            {
                if (!k.TryGetValue("type", out var t) || !ChoiceKeys.Contains(Convert.ToInt32(t)) || !k.TryGetValue("selectCard", out var sc)) continue;
                var picked = sc is Dictionary<string, object> pick && pick.TryGetValue("cardId", out var inner) ? inner : sc;
                if (picked is IEnumerable<object> ids) r.AddRange(ids.Select(Convert.ToInt32));
            }
        if (body.TryGetValue("choiceIdList", out var cl) && cl is IEnumerable<object> list)
            r.AddRange(list.Select(Convert.ToInt32));
        return r;
    }

    static void Fill(BattleManagerBase mgr, BattlePlayerBase p, bool isPlayer, int[] ids)
    {
        var master = CardMaster.GetInstanceForBattle();
        p.cardTotalNum = 1;
        foreach (var id in ids)
        {
            var card = mgr.CreateBattleCard(id, isPlayer, null, master.GetCardParameterFromId(id), p, p.cardTotalNum);
            p.cardTotalNum++;
            p.AddToDeck(card);
        }
        p.BattleStartDeckCardList = new List<BattleCardBase>(p.DeckCardList);
    }

    static void Deal(BattleManagerBase mgr, BattlePlayerBase p, int[] hand)
    {
        // Keep the given order, as battleCode's hand term weighs each card by its slot
        var draw = hand.Select(ix => p.DeckCardList.First(c => c.Index == ix)).ToList();
        mgr.VfxMgr.RegisterSequentialVfx(p.DrawCards(draw, new SkillProcessor(), isOpen: false, isMulligan: true).Vfx);
    }

    // A round that frees nothing can still be a long chain playing out, so give up only once the queue stops moving
    public static void Pump(BattleManagerBase mgr, Action<string> threw, int rounds = 8)
    {
        string seen = null;
        for (int round = 0; round < rounds; round++)
        {
            for (int i = 0; i < 600; i++)
            {
                bool end;
                try { end = mgr.VfxMgr.IsEnd; } catch { return; }
                if (end) return;
                try { mgr.VfxMgr.Update(1f / 60f); } catch (Exception e) { threw?.Invoke(Headless.Root(e)); return; }
            }
            var freed = VfxUnstick.Release(mgr.VfxMgr);
            var now = VfxDiag.Pending(mgr.VfxMgr);
            if (freed == 0 && now == seen) return;
            seen = now;
        }
    }
}
