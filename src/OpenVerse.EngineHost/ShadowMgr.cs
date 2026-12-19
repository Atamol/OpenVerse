using System;
using System.Collections.Generic;
using System.Linq;
using Wizard;
using Wizard.Battle;
using Wizard.Battle.View.Vfx;
using Wizard.BattleMgr;

public class ShadowBattlePlayer : BattlePlayer
{
    public ShadowBattlePlayer(BattleManagerBase m, BattleCamera c, BackGroundBase bg, IInnerOptionsBuilder b)
        : base(m, c, bg, b) { }

    public override BattleCardBase CreateCard(int cardId, int cardIndex, bool isChoiceBrave = false)
    {
        var prm = CardMaster.GetInstanceForBattle().GetCardParameterFromId(cardId);
        return BattleMgr.CreateBattleCard(cardId, IsPlayer, null, prm, this, cardIndex);
    }
}

public class ShadowBattleEnemy : BattleEnemy
{
    public ShadowBattleEnemy(BattleManagerBase m, BattleCamera c, BackGroundBase bg, IInnerOptionsBuilder b)
        : base(m, c, bg, b) { }

    public override BattleCardBase CreateCard(int cardId, int cardIndex, bool isChoiceBrave = false)
    {
        var prm = CardMaster.GetInstanceForBattle().GetCardParameterFromId(cardId);
        return BattleMgr.CreateBattleCard(cardId, IsPlayer, null, prm, this, cardIndex);
    }
}

// Attack registers the pair only so the arrow UI can draw
public class ShadowInPlayCardReflection : InPlayCardReflection
{
    public ShadowInPlayCardReflection(BattleManagerBase m, OperateMgr o) : base(m, o) { }
    protected override void RegisterPairToAttackSelectControl(BattleCardBase a, BattleCardBase t) { }
}

public class ShadowOperateReceive : OperateReceive
{
    public ShadowOperateReceive(NetworkBattleManagerBase m, RegisterActionManager r, OperateMgr o, NetworkBattleData d)
        : base(m, r, o, d) { }
    protected override InPlayCardReflection CreateNetworkInPlayAction() => new ShadowInPlayCardReflection(_battleMgr, _operateMgr);
}

// WatchOperationCollection is the only one that honours _isPlayer on both sides. Its ctor leaves _watchBattleMgr null,
// so every member that reaches through it is stubbed here
public class ShadowOperationCollection : WatchOperationCollection
{
    public ShadowOperationCollection(NetworkBattleManagerBase m, OperateMgr o, NetworkBattleReceiver.ReceiveData d, NetworkBattleData n, bool isPlayer)
        : base(m, o, d, n, isPlayer) { }

    protected override void PlayCancelSlide() { }
    public override void TouchOperation() { }
    public override void SlideObject() { }
    public override void TurnEndReady() { }
    public override void SelectObjectOperation() { }

    // the stock body minus SlideObjectReceiveCtrl and ClearSelectSkillActCard, which go through _watchBattleMgr
    public override void SelectSkillOperation(PlayHandCardReflection play, InPlayCardReflection inPlay)
    {
        var act = _receivedData._isEvolveTargetSelect
            ? (ReceivePlayActionsReflectionBase)inPlay
            : play;
        switch (_receivedData._selectSkillOperation)
        {
            case NetworkBattleSender.SELECT_SKILL_OPERATION.StartSelect:
                CheckStateAndCancel(play, inPlay, _receivedData.isSelf);
                act.CurrentState = ReceivePlayActionsReflectionBase.SelectChoiceState.SELECT;
                act.StartSelect(_receivedData.idx, _receivedData.isSelf);
                break;
            case NetworkBattleSender.SELECT_SKILL_OPERATION.SelectCard:
                act.SelectCard(_receivedData._selectedCardIndex, TargetIsPlayerSide(), _receivedData._isEvolveTargetSelect,
                               _receivedData.isSelf, _receivedData._isBurialRiteSelect, false, false);
                break;
            case NetworkBattleSender.SELECT_SKILL_OPERATION.CompleteSelect:
                act.CurrentState = ReceivePlayActionsReflectionBase.SelectChoiceState.NONE;
                act.CompleteSelectCard(_receivedData._selectedCardIndex, TargetIsPlayerSide(), _receivedData._isEvolveTargetSelect,
                                       _receivedData.isSelf, _receivedData._isBurialRiteSelect, _receivedData.IsChoiceBraveSelect);
                break;
            case NetworkBattleSender.SELECT_SKILL_OPERATION.CancelSelect:
                act.CurrentState = ReceivePlayActionsReflectionBase.SelectChoiceState.NONE;
                act.CancelSelect(_receivedData.isSelf);
                break;
            default:
                UnityEngine.Debug.LogError("select skill op not wired in the shadow host: " + _receivedData._selectSkillOperation);
                break;
        }
    }

    // WatchOperationCollection.IsTargetSelf, which is private
    bool TargetIsPlayerSide() => _receivedData.isSelf == _receivedData._isPlayerCard;
    public override void TurnEndWithSkillActivationOperation(PlayHandCardReflection p, InPlayCardReflection i) { }
    public override void MaintenanceOperation() { }
    public override void ChatStampOperation() { }

    // The stock body calls JudgeResultReceive then BattleFinishReceiveAfterFinishBattleSend, which emits on the wire
    public static NetworkBattleReceiver.RESULT_CODE LastFinishCode = NetworkBattleReceiver.RESULT_CODE.NotFinish;
    public override void BattleFinishOperation() { LastFinishCode = _receivedData.result; }
    public override void JudgeResultOperation() { LastFinishCode = _receivedData.result; }
}

// The checkers are socket watchdogs, and the BattleCoroutine they run on needs a scene prefab
public class NullReceiveIntervalTrigger : ReceiveIntervalTrigger
{
    public override void ReceiveDataCheck(NetworkBattleManagerBase m, NetworkBattleData d, bool isPlayer, bool isExTurn) { }
}

public class ShadowMgr : NetworkBattleManagerBase
{
    public ShadowMgr(IBattleMgrContentsCreator c) : base(c)
    {
        // The base built these around the stock battle data, whose card replacement needs a prefab and loses knownList
        networkBattleData = new HeadlessBattleData(this);
        _networkBattleSetupCardEventBase = new NetworkBattleSetupCardEvent(this, RegisterActionManager, networkBattleData);
        operateReceiveChecker = new OperateReceiveChecker(this, networkBattleData);
        OperateReceive = new ShadowOperateReceive(this, RegisterActionManager, OperateMgr, networkBattleData);
        receiveIntervalTrigger = new NullReceiveIntervalTrigger();
        // NetworkSkill_token_draw calls CreateBattleCardWithGameObject directly and lands on a card prefab. This is the
        // view-less builder recovery installs, without raising IsRecovery
        SetupCreateBattleCardFunc(true);
        // Only NetworkWatchBattleReceiver parses the SelectSkill payload
        typeof(NetworkBattleManagerBase)
            .GetField("networkReceiver", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
            .SetValue(this, new NetworkWatchBattleReceiver(this));
    }

    public override bool IsVirtualBattle => true;

    // The stock body clones a scene prefab, and the vfx player swallows the throw, so the token silently goes missing
    protected override BattleCardBase CreateTransformCardWithGameObject(int cardId, BattleCardBase originalCard, bool isPlayer, bool isChoice)
    {
        var hit = TransformCardList.FirstOrDefault(c => c.CardId == cardId && c.IsPlayer == isPlayer
                                                        && (isChoice || c.TransformInfo.OriginalCard == originalCard));
        if (hit != null) return hit;
        var prm = CardMaster.GetInstanceForBattle().GetCardParameterFromId(cardId);
        var made = CreateChoiceCard(cardId, isPlayer, null, prm, GetBattlePlayer(isPlayer));
        TransformCardList.Add(made);
        return made;
    }

    protected override BattlePlayer CreateBattlePlayer()
        => new ShadowBattlePlayer(this, _battleCamera, _backGround, CreatePlayerInnerOptionsBuilder());

    protected override BattleEnemy CreateBattleEnemy()
        => new ShadowBattleEnemy(this, _battleCamera, _backGround, CreateEnemyInnerOptionsBuilder());

    // The routing ignores the verdict, which is kept so a play the stock client would drop does not pass unseen
    public readonly List<string> CheckerVerdicts = new List<string>();
    public bool LastCheckerPassed = true;

    protected override NetworkOperationCollectionBase CreateNetworkOperationCollection(NetworkBattleReceiver.ReceiveData d, bool isPlayer)
    {
        LastCheckerPassed = IsOperateReceiveCheck();
        CheckerVerdicts.Add(d.dataUri + "/" + d.actionType + "/isPlayer=" + isPlayer + " -> " + (LastCheckerPassed ? "pass" : "FAIL " + RefusalReason(d)));
        return new ShadowOperationCollection(this, OperateMgr, d, networkBattleData, isPlayer);
    }

    // The stock check only writes its reason to the client's trace file, so a hand play's steps are retaken in order
    string RefusalReason(NetworkBattleReceiver.ReceiveData d)
    {
        try
        {
            if (d.actionType != NetworkBattleDefine.PlayActionType.PLAY_HAND && d.actionType != NetworkBattleDefine.PlayActionType.PLAY_HAND_SELECT)
                return "";
            var play = networkBattleData.GetPlayCard();
            if (play == null) return "(no knownList entry for the played card)";
            var card = NetworkBattleGenericTool.GetIndexToCardBase(this, BattleEnemy, play.Index);
            if (card == null) return $"(idx {play.Index} is on no board)";
            var at = NetworkBattleGenericTool.GetCardPlaceState(BattleEnemy, play.Index);
            if (at != NetworkBattleDefine.NetworkCardPlaceState.Hand) return $"(idx {play.Index} {card.CardId} is in {at}, not hand)";
            if (d.IsAcceleratedOrCrystallize) return "(accelerate or crystallize check)";
            var cost = card.CheckConditionFixedUseCost(isPrePlay: true) ? card.CalcFixedUseCost(card.SelfBattlePlayer.Pp) : card.Cost;
            if (BattleEnemy.Pp < cost) return $"(pp {BattleEnemy.Pp}/{BattleEnemy.PpTotal} below cost {cost} of {card.CardId})";
            if (!card.IsSpell && BattleEnemy.ClassAndInPlayCardList.Count > 5) return "(field full)";
            if (card.SelfBattlePlayer.Class.SkillApplyInformation.IsCantPlay(card)) return "(cannot be played)";
            return "(select or choice check)";
        }
        catch (Exception e) { return "(" + e.GetType().Name + " while naming the reason)"; }
    }

    // base reaches SBattleLoad.m_TurnEndBtnUI, so the rest of BattleManagerBase.StartOpening is replayed here
    public override void StartOpening(int firstAttack)
    {
        SetupInitialGameState(firstAttack == 0, true, 20, 20);
        VfxMgr.RegisterSequentialVfx(ChangePhase(PhaseCreator.CreateOpeningPhase()));
        VfxMgr.RegisterSequentialVfx(BattlePlayer.StartSkillWhenBattleStart(new SkillProcessor()));
    }

    // The networked override is the finish handshake. It hangs AckEmitBattleFinish off RealTimeNetworkAgent.OnAck,
    // which is null here, and emits TurnEndFinal
    public NetworkBattleReceiver.RESULT_CODE TerminalCode = NetworkBattleReceiver.RESULT_CODE.NotFinish;

    public override VfxBase JudgeBattleResult()
    {
        var c = JudgeCurrentFinishStatus();
        if (c != NetworkBattleReceiver.RESULT_CODE.NotFinish) TerminalCode = c;
        return NullVfx.GetInstance();
    }

    // wire emissions with no rules behind them
    protected override void SetupNetworkEvent(bool isRecovery) { }
    public override void SendEcho(int playIndex, NetworkBattleDefine.PlayActionType t, bool isNotActiveSeq = false, bool isTurnStart = false) { }
}
