using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using Wizard;
using Wizard.Battle.Mulligan;
using Wizard.Battle.View;
using Wizard.Battle.View.Vfx;

// NetworkMulliganPhase needs the MulliganInfo prefab, so the state steps of StartDeal, PlayerChangeCardVfx and
// EnemyChangeCardVfx are taken here in their order, without the vfx
public sealed class HeadlessMulligan : IMulliganMgr
{
    const BindingFlags Inst = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    static readonly MethodInfo MoveNewCardToHand = typeof(MulliganCtrl).GetMethod("_MoveNewCardToHand", Inst);
    static readonly MethodInfo ReturnAbandonToDeck = typeof(MulliganCtrl).GetMethod("_ReturnAbandonToDeck", Inst);

    // what the relay deals both sides
    public static readonly int[] Dealt = { 1, 2, 3 };

    readonly NetworkBattleManagerBase _mgr;

    public Action OnSubmit { get; set; }
    public PlayerMulliganCtrl PlayerMlgCtrl { get; }
    public OpponentMulliganCtrl OpponentMlgCtrl { get; }

    public HeadlessMulligan(NetworkBattleManagerBase mgr)
    {
        _mgr = mgr;
        // what the constructor sets, minus the PlayerMulliganView
        var p = (NetworkPlayerMulliganCtrl)FormatterServices.GetUninitializedObject(typeof(NetworkPlayerMulliganCtrl));
        Set(typeof(MulliganCtrl), p, "_battlePlayer", mgr.BattlePlayer);
        Set(typeof(MulliganCtrl), p, "_firstDrawList", new List<BattleCardBase>(3));
        Set(typeof(MulliganCtrl), p, "_stockList", new List<BattleCardBase>(3));
        Set(typeof(MulliganCtrl), p, "_mulliganChangedNum", -1);
        Set(typeof(PlayerMulliganCtrl), p, "m_AbandonList", new List<BattleCardBase>());
        p.DealIdxList = new List<int>();
        PlayerMlgCtrl = p;
        OpponentMlgCtrl = new NetworkOpponentMulliganCtrl(mgr.BattleEnemy, null, isUseExchangeMark: false);
    }

    static void Set(Type t, object o, string field, object value) => t.GetField(field, Inst).SetValue(o, value);

    // the receive hooks NetworkMulliganPhase.MulliganEventSetting adds
    public static HeadlessMulligan Install(NetworkBattleManagerBase mgr)
    {
        var m = new HeadlessMulligan(mgr);
        mgr.MulliganMgr = m;
        var r = mgr.OperateReceive;
        r.OnReceiveDeal += m.ReceiveDeal;
        r.OnReceivePlayerMulligan += m.SwapSelf;
        r.OnReceiveOpponentMulligan += m.SwapOppo;
        return m;
    }

    // ownSwap is in the order the player picked the cards, enemyHand in position order as Ready gives it
    public static void Replay(NetworkBattleManagerBase mgr, int[] ownHand, int[] ownSwap, int[] enemyHand)
    {
        var m = new HeadlessMulligan(mgr);
        m.Deal(Dealt.ToList(), Dealt.ToList());
        m.Abandon(ownSwap);
        m.SwapSelf(ownHand.ToList());
        m.SwapOppo(enemyHand.ToList());
    }

    void ReceiveDeal(List<int> self, List<int> oppo)
    {
        if (self != null && self.Count == 3 && oppo != null && oppo.Count == 3) Deal(self, oppo);
    }

    public void Deal(List<int> self, List<int> oppo)
    {
        PlayerMlgCtrl.DealIdxList = self;
        OpponentMlgCtrl.DealIdxList = oppo;
        PlayerMlgCtrl.CreateMulliganDealList(self);
        OpponentMlgCtrl.CreateMulliganDealList(oppo);
        // The opponent's dealt cards stay in its deck until SwapOppo
        var drawn = PlayerMlgCtrl.GetFirstDrawList();
        PlayerMlgCtrl.DrawFirstMulliganCard();
        _mgr.BattlePlayer.CallRecordingMulliganStart(drawn);
        foreach (var c in drawn) c.SetOnDraw(draw: false);
        _mgr.BattleEnemy.CallRecordingMulliganStart(OpponentMlgCtrl.GetFirstDrawList());
    }

    // PlayerMulliganCtrl.RegisterAbandonCard without its sound
    public void Abandon(IEnumerable<int> idx)
    {
        var dealt = PlayerMlgCtrl.GetFirstDrawList();
        foreach (var i in idx)
        {
            var card = dealt.FirstOrDefault(c => c.Index == i);
            if (card != null && !PlayerMlgCtrl.AbandonList.Contains(card)) PlayerMlgCtrl.AbandonList.Add(card);
        }
    }

    public VfxBase SwapSelf(List<int> after)
    {
        PlayerMlgCtrl.SetMulliganAfterCardIndexList(after);
        var abandon = PlayerMlgCtrl.AbandonList;
        Swap(PlayerMlgCtrl, abandon);
        var player = _mgr.BattlePlayer;
        player.CallRecordingMulligan(abandon, player.HandCardList.Select(c => c.Index).ToList());
        player.CallRecordingMulliganEnd(player.HandCardList);
        return NullVfx.GetInstance();
    }

    public VfxBase SwapOppo(List<int> after)
    {
        OpponentMlgCtrl.SetMulliganAfterCardIndexList(after);
        List<BattleCardBase> abandon = null;
        List<int> positions = null;
        OpponentMlgCtrl.GetAbandonCardList(_mgr, ref abandon, ref positions);
        OpponentMlgCtrl.DrawFirstMulliganCard();
        _mgr.BattleEnemy.CallRecordingMulligan(abandon, after);
        _mgr.BattleEnemy.CallRecordingMulliganEnd(after);
        Swap(OpponentMlgCtrl, abandon);
        _mgr.ClearRegisterCardList();
        return NullVfx.GetInstance();
    }

    // MulliganCtrl._MulliganCardChange minus _MulliganSwap, whose vfx do view work in their constructors
    static void Swap(MulliganCtrl ctrl, IList<BattleCardBase> abandon)
    {
        Set(typeof(MulliganCtrl), ctrl, "_mulliganChangedNum", abandon.Count);
        if (abandon.Count == 0) return;
        MoveNewCardToHand.Invoke(ctrl, new object[] { abandon });
        ReturnAbandonToDeck.Invoke(ctrl, new object[] { abandon });
    }

    public VfxBase StartDeal(List<int> playerDealIdxList, List<int> oppoDealIdxList, SkillProcessor skillProcessor)
    {
        Deal(playerDealIdxList, oppoDealIdxList);
        return NullVfx.GetInstance();
    }

    public VfxBase MulliganStartDraw(bool firstAttack, SkillProcessor skillProcessor) => NullVfx.GetInstance();
    public VfxBase Submit(BattleManagerBase m_BtlMgrIns) => NullVfx.GetInstance();
    public VfxBase EnemyChangeCardVfx(BattleManagerBase btlMgrIns) => NullVfx.GetInstance();
    public VfxBase CompleteMulligan(BattleManagerBase m_BtlMgrIns) => NullVfx.GetInstance();
    public VfxBase InitMulligan(MulliganInfoControl mulliganInfo, IPlayerView view) => NullVfx.GetInstance();
    public VfxBase RecoverMulligan(bool didPlayerSubmitMulligan, BattleManagerBase battleMgr) => NullVfx.GetInstance();
    public MulliganInfoControl GetMulliganInfo() => null;
}
