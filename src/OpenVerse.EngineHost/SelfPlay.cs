using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Wizard;
using Wizard.Battle;
using Wizard.Battle.View.Vfx;
using Wizard.BattleMgr;

// NetworkStandardBattleMgr rather than its base, since skills cast to it
public class SelfPlayMgr : NetworkStandardBattleMgr
{
    public SelfPlayMgr(IBattleMgrContentsCreator c) : base(c)
    {
        // The base built these around the stock battle data
        networkBattleData = new HeadlessBattleData(this);
        _networkBattleSetupCardEventBase = new KeepingCardEvents(this, RegisterActionManager, networkBattleData);
        operateReceiveChecker = new OperateReceiveChecker(this, networkBattleData);
        OperateReceive = new ShadowOperateReceive(this, RegisterActionManager, OperateMgr, networkBattleData);
        receiveIntervalTrigger = new NullReceiveIntervalTrigger();
        SetupCreateBattleCardFunc(true);
    }

    // PlayerCardInnerOptions casts the view to the real BattlePlayerView, and only adds checks on the human's screen
    public override IInnerOptionsBuilder CreatePlayerInnerOptionsBuilder() => NullInnerOptionsBuilder.GetInstance();

    protected override BattlePlayer CreateBattlePlayer()
        => new ShadowBattlePlayer(this, _battleCamera, _backGround, CreatePlayerInnerOptionsBuilder());

    protected override BattleEnemy CreateBattleEnemy()
        => new ShadowBattleEnemy(this, _battleCamera, _backGround, CreateEnemyInnerOptionsBuilder());

    // The stock body clones a scene prefab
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

    // base reaches SBattleLoad.m_TurnEndBtnUI
    public override void StartOpening(int firstAttack)
    {
        SetupInitialGameState(firstAttack == 0, true, 20, 20);
        VfxMgr.RegisterSequentialVfx(ChangePhase(PhaseCreator.CreateOpeningPhase()));
        VfxMgr.RegisterSequentialVfx(BattlePlayer.StartSkillWhenBattleStart(new SkillProcessor()));
    }

    // The networked override is the finish handshake with the server
    public NetworkBattleReceiver.RESULT_CODE TerminalCode = NetworkBattleReceiver.RESULT_CODE.NotFinish;

    public override VfxBase JudgeBattleResult()
    {
        var c = JudgeCurrentFinishStatus();
        if (c != NetworkBattleReceiver.RESULT_CODE.NotFinish) TerminalCode = c;
        return NullVfx.GetInstance();
    }

    public readonly List<Dictionary<string, object>> Outbox = new List<Dictionary<string, object>>();
    public readonly List<string> Notes = new List<string>();
    public readonly Dictionary<(int Idx, int SkillCount), List<(string Key, int Value)>> Kept = new Dictionary<(int, int), List<(string, int)>>();
    public static bool Trace = Environment.GetEnvironmentVariable("OPENVERSE_SELFPLAY_TRACE") == "1";

    SendCardDataMaker _maker;
    SendCardDataMaker Maker => _maker ?? (_maker = new SendCardDataMaker(this, RegisterActionManager, RegisterUnapprovedList));

    public void Out(string uri, Dictionary<string, object> body) =>
        Outbox.Add(new Dictionary<string, object> { ["uri"] = uri, ["body"] = body });

    // the parts of the stock SetupNetworkEvent that feed the wire. The rest is socket liveness
    protected override void SetupNetworkEvent(bool isRecovery)
    {
        BattlePlayer.OnTurnStartComplete = (Action)Delegate.Combine(BattlePlayer.OnTurnStartComplete, (Action)SendTurnStart);
        BattlePlayer.OnPostTurnEndComplete = (Action)Delegate.Combine(BattlePlayer.OnPostTurnEndComplete, (Action)SendTurnEndAction);
        BattlePlayer.OnShortageDeck += () => { RegisterActionManager.Add(new RegisterDeckOut(isSelf: true)); return OnShortageDeck(BattlePlayer); };
        BattleEnemy.OnShortageDeck += () => { RegisterActionManager.Add(new RegisterDeckOut(isSelf: false)); return OnShortageDeck(BattleEnemy); };
    }

    protected override void SendTurnStart() => Out("TurnStart", Maker.MakePlayActionsSendCardData(null, null, null, false, null, true));

    protected override void SendTurnEndAction() => Out("TurnEndActions", Maker.MakePlayActionsSendCardData());

    // NetworkBattleSender.SendTurnEnd, minus the turn sequence the socket keeps
    public override void SendTurnEnd()
    {
        networkConsistency.SetupConsistency();
        Out("TurnEnd", new Dictionary<string, object>
        {
            ["battleCode"] = networkConsistency.GetConsistency(),
            ["type"] = 0,
            ["cemetery"] = new List<object> { BattlePlayer.CemeteryList.Count, BattleEnemy.CemeteryList.Count },
        });
    }

    protected override void SendPlayCard(BattleCardBase c, List<BattleCardBase> sel, SendKeyActionDataManager k)
    {
        var d = Maker.MakePlayActionsSendCardData(c, sel, validateSkillIndexList, false, k, false, registerSelectTypeSkillIndexList);
        d["type"] = sel != null && sel.Count >= 1 ? 31 : 30;
        Out("PlayActions", d);
    }

    protected override void SendEvolveData(BattleCardBase c, List<BattleCardBase> sel, SendKeyActionDataManager k)
    {
        var d = Maker.MakePlayActionsSendCardData(c, sel, validateSkillIndexList, true, k, false, registerSelectTypeSkillIndexList);
        d["type"] = sel != null && sel.Count >= 1 ? 21 : 20;
        Out("PlayActions", d);
    }

    protected override void SendAttackData(BattleCardBase a, BattleCardBase t)
    {
        var d = Maker.MakePlayActionsSendCardData(a, new List<BattleCardBase> { t });
        if (d.Count < 1) return;
        d["type"] = 10;
        Out("PlayActions", d);
    }

    protected override void SendFusionData(BattleCardBase c, List<BattleCardBase> sel, SendKeyActionDataManager k)
    {
        var d = Maker.MakePlayActionsSendCardData(c, sel, null, false, k, false, registerSelectTypeSkillIndexList);
        d["type"] = 40;
        Out("PlayActions", d);
    }

    // NetworkStandardBattleMgr sends it only off its own turn
    protected override void SendJudgement()
    {
        if (Trace) Notes.Add($"trace: SendJudgement selfTurn {BattlePlayer.IsSelfTurn}");
        if (!BattlePlayer.IsSelfTurn) Out("Judge", new Dictionary<string, object>());
    }

    // The relay drops an Echo, but building one clears the registers the opponent's actions left behind, which would
    // otherwise ride out on this client's next message
    public override void SendEcho(int playIndex, NetworkBattleDefine.PlayActionType t, bool isNotActiveSeq = false, bool isTurnStart = false)
        => Out("Echo", Maker.MakeEchoData(playIndex, t, sendKeyActionDataManager));

    public readonly List<string> CheckerVerdicts = new List<string>();
    public bool LastCheckerPassed = true;

    protected override NetworkOperationCollectionBase CreateNetworkOperationCollection(NetworkBattleReceiver.ReceiveData d, bool isPlayer)
    {
        LastCheckerPassed = IsOperateReceiveCheck();
        CheckerVerdicts.Add(d.dataUri + "/" + d.actionType + "/isPlayer=" + isPlayer + " -> " + (LastCheckerPassed ? "pass" : "FAIL"));
        if (!LastCheckerPassed)
        {
            Notes.Add($"ConductError {d.dataUri} type {d.actionType} idx {d.playCardIndex}");
            return new NullOperationCollection();
        }
        if (Trace) Notes.Add($"trace: operate {d.dataUri} type {d.actionType} idx {d.playCardIndex} selfTurn {BattlePlayer.IsSelfTurn}");
        return new SelfPlayOperationCollection(this, OperateMgr, d, networkBattleData, isPlayer);
    }
}

public class SelfPlayOperationCollection : NetworkOperationCollection
{
    public SelfPlayOperationCollection(NetworkBattleManagerBase m, OperateMgr o, NetworkBattleReceiver.ReceiveData d, NetworkBattleData n, bool isPlayer)
        : base(m, o, d, n, isPlayer) { }

    static readonly FieldInfo SendEchoFlag = typeof(NetworkOperationCollection).GetField("_sendEcho", BindingFlags.NonPublic | BindingFlags.Instance);
    static readonly FieldInfo TurnStartFlag = typeof(NetworkOperationCollection).GetField("_isTurnStart", BindingFlags.NonPublic | BindingFlags.Instance);

    // The stock body asks the socket for the turn state. The echo has to stay, as only building it resets each skill's
    // movement count after the opponent's TurnStart
    public override void TurnStartOperation(NetworkBattleDefine.NetworkBattleURI lastReceivedUri, int lastReceivedTime)
    {
        if (GameMgr.GetIns().GetNetworkUserInfoData().TurnState == 0 || _networkBattleMgr.BattleEnemy.IsExtraTurn || _networkBattleData.isEnemyFirstTurn)
        {
            RegisterSequentialVfx(_networkBattleMgr.BattleEnemy.IsExtraTurn ? _networkBattleMgr.ControlTurnStartPlayer() : _networkBattleMgr.ControlTurnStartOpponent());
            SendEchoFlag.SetValue(this, true);
            TurnStartFlag.SetValue(this, true);
        }
    }

    // The stock body sends a finished match to the server's JudgeResult
    public override void JudgeOperation()
    {
        if (_networkBattleMgr.JudgeCurrentFinishStatus() == NetworkBattleReceiver.RESULT_CODE.NotFinish)
            RegisterSequentialVfx(_networkBattleMgr.ControlTurnStartPlayer());
    }

    public override void RetryOperation() { }
    public override void ChatStampOperation() { }
    public override void RetireOperation() { }
}

public class HeadlessAI : SoloBattleEnemyAI
{
    public override VfxBase GetEmote(AIEmoteCmdType cmdType, AISituationInfo situation = null,
        ClassCharaPrm.EmotionType receivedEmoteType = ClassCharaPrm.EmotionType.NULL, int emoteInput = -1) => NullVfx.GetInstance();

    // The stock timer on a stopwatch, since the shim steps WaitForSecondsRealtime as a single frame
    protected override IEnumerator WeakLogicTimerCoroutine()
    {
        _timeOverLogicSec = 0;
        var tick = System.Diagnostics.Stopwatch.StartNew();
        while (!IsBattleEnd)
        {
            if (tick.Elapsed.TotalSeconds >= 1)
            {
                tick.Restart();
                if (!IsRunWeakLogic && ++_timeOverLogicSec > 7 && battleMgr.VfxMgr.IsEnd) ChangeWeakLogic();
            }
            yield return null;
        }
    }

    static readonly MethodInfo Move = typeof(EnemyAI).GetMethod("EnemyAI_Move", BindingFlags.NonPublic | BindingFlags.Instance);

    // Forced plays go in at the top of the move loop with nothing queued, where the AI plans from the board as it is
    public Func<bool> Want, Try;
    public Action Settled;
    const int MaxForcedPerTurn = 8;

    string Field(string name)
    {
        for (var t = GetType(); t != null; t = t.BaseType)
        {
            var f = t.GetField(name, BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
            if (f != null) return Convert.ToString(f.GetValue(this) is ICollection c ? (object)c.Count : f.GetValue(this));
            var p = t.GetProperty(name, BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
            if (p != null) return Convert.ToString(p.GetValue(this) is ICollection c2 ? (object)c2.Count : p.GetValue(this));
        }
        return "?";
    }

    // Stepped a frame at a time, as the AI polls a search on its worker thread. Returns -1 when the turn did not finish
    public int RunTurn(BattleManagerBase mgr, double maxSeconds, out string stuck, out string threwOn)
    {
        stuck = threwOn = null;
        _next = null;
        _nextOn = null;
        var sched = new FrameScheduler();
        UnityEngine.MonoBehaviour.Scheduler = sched.Start;
        try
        {
            var move = (IEnumerator)Move.Invoke(this, new object[] { false });
            var top = sched.Start(move);
            // Nothing yields before the loop top, so the first step stops there
            var state = Want == null ? null : move.GetType().GetField("<>1__state", BindingFlags.NonPublic | BindingFlags.Instance);
            var loopTop = state != null ? (int)state.GetValue(move) : 0;
            bool holding = false, playing = false;
            int forced = 0;
            var holdUntil = DateTime.MaxValue;
            var until = DateTime.UtcNow.AddSeconds(maxSeconds);
            int idle = 0;
            for (int i = 0; DateTime.UtcNow < until; i++)
            {
                if (sched.IsDone(top))
                {
                    // At most one queued operation runs a frame, so the one gone in the frame it threw is it
                    if (sched.ErrorOf(top) != null)
                        threwOn = _next != null && (AIOperationQueue.Count == 0 || !ReferenceEquals(AIOperationQueue.Peek(), _next)) ? _nextOn : "its own planning";
                    return i;
                }
                if (mgr.IsBattleEnd) return i;
                if (!holding && state != null && forced < MaxForcedPerTurn && (int)state.GetValue(move) == loopTop
                    && AIOperationQueue.Count == 0 && !is_onSelectSkillTarget && Want())
                {
                    holding = true;
                    sched.Held = top;
                    holdUntil = DateTime.UtcNow.AddSeconds(20);
                }
                if (holding)
                {
                    var quiet = mgr.VfxMgr.IsEnd && !BattleManagerBase.IsForecast && !mgr.IsRecovery && OpenVerse.EngineHost.SelfPlayClient.AIJobsIdle();
                    if (quiet && playing) { playing = false; Settled(); }
                    if (quiet && !playing && forced < MaxForcedPerTurn && Try()) { playing = true; forced++; }
                    else if ((quiet && !playing) || DateTime.UtcNow > holdUntil)
                    {
                        if (playing) Settled();
                        holding = playing = false;
                        sched.Held = null;
                    }
                }
                NoteNext();
                sched.Frame();
                if (mgr.VfxMgr.IsEnd) { idle = 0; if (i % 64 == 63) System.Threading.Thread.Sleep(1); continue; }
                mgr.VfxMgr.Update(1f / 60f);
                if (++idle > 600) { VfxUnstick.Release(mgr.VfxMgr); idle = 0; }
            }
            var on = sched.Routines().Select(On).Where(x => x != null).Distinct().ToList();
            if (_nextOn != null) on.Insert(0, "queued " + _nextOn);
            stuck = $"waiting: queue {Field("AIOperationQueue")} selecting {Field("is_onSelectSkillTarget")} vfx [{VfxDiag.Pending(mgr.VfxMgr)}], live coroutines: {sched.Live()}" +
                    $", on {(on.Count > 0 ? string.Join(" / ", on) : "nothing that names a card")}";
            return -1;
        }
        finally { UnityEngine.MonoBehaviour.Scheduler = null; }
    }

    // The move dequeues an operation before calling it, so its card has to be read off the queue's head beforehand
    Action _next;
    string _nextOn;

    void NoteNext()
    {
        var head = AIOperationQueue.Count > 0 ? AIOperationQueue.Peek() : null;
        if (ReferenceEquals(head, _next)) return;
        _next = head;
        if (head == null) { _nextOn = null; return; }
        var name = head.Method.Name;
        var close = name.IndexOf('>');
        _nextOn = (name.StartsWith("<") && close > 0 ? name.Substring(1, close - 1) : name)
                  + (head.Target != null && head.Target.GetType().Name.Contains("DisplayClass") ? " " + (On(head.Target) ?? "") : "");
    }

    static string On(object o)
    {
        string card = null, action = null, target = null;
        for (var t = o.GetType(); t != null && t != typeof(object); t = t.BaseType)
            foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                switch (f.GetValue(o))
                {
                    case AISituationInfo s:
                        card = card ?? Card(s.Actor);
                        action = action ?? s.ActionType.ToString();
                        target = target ?? (s is AIVirtualAttackInfo a ? Card(a.AttackTarget) : Targets(s.SelectedTargets));
                        break;
                    case AIVirtualTargetSelectSimulationInfo si:
                        card = card ?? Card(si.OriginalActor);
                        action = action ?? si.OperationType.ToString();
                        break;
                    case AIVirtualCard v: card = card ?? Card(v); break;
                    case AIOperationType op: action = action ?? op.ToString(); break;
                    case AISelectedTargetInfoSet set: target = target ?? Targets(set); break;
                }
        return card == null ? null : $"{action ?? "?"} {card}" + (target != null ? " -> " + target : "");
    }

    static string Card(AIVirtualCard v) => v == null ? null : $"{v.CardIndex}:{v.BaseCard?.CardId}";

    static string Targets(AISelectedTargetInfoSet set)
    {
        if (set == null) return null;
        var all = Enumerable.Range(0, AISelectedTargetInfoSet.LENGTH).Select(set.Get).Where(x => x != null && x.HasTarget)
            .SelectMany(x => x.Targets).Select(Card).ToList();
        return all.Count > 0 ? string.Join(",", all) : null;
    }
}

public static class VfxDiag
{
    public static string Tree(VfxMgr mgr)
    {
        var sb = new System.Text.StringBuilder();
        void Node(object v, int depth)
        {
            if (v == null || depth > 30 || (v is VfxBase vb && vb.IsEnd)) return;
            var t = v.GetType();
            object F(string n) { for (var x = t; x != null; x = x.BaseType) { var f = x.GetField(n, Any | BindingFlags.DeclaredOnly); if (f != null) return f.GetValue(v); } return null; }
            object P(string n) { for (var x = t; x != null; x = x.BaseType) { var p = x.GetProperty(n, Any | BindingFlags.DeclaredOnly); if (p != null) return p.GetValue(v); } return null; }
            var extra = "";
            if (v is SequentialVfxPlayer) extra = $" current={F("_currentVfx")?.GetType().Name ?? "null"} queued={(F("_vfxQueue") as ICollection)?.Count}";
            else if (v is ParallelVfxPlayer) extra = $" children={(F("_vfxList") as ICollection)?.Count}";
            else if (v is VfxWithLoading) extra = $" loadingEnd={(P("LoadingVfx") as VfxBase)?.IsEnd} mainStarted={P("HasMainVfxStartedPlaying")}";
            else if (t.Name == "PlayCRISoundVfx") extra = $" view={(F("_view") == null ? "null" : F("_view").GetType().Name)} cue={F("_cueName") ?? "null"}";
            sb.Append(new string(' ', depth)).Append(t.Name).Append(extra).Append('\n');
            foreach (var name in VfxUnstick.Branches)
            {
                var c = F(name);
                if (c is IEnumerable e && !(c is VfxBase)) { foreach (var x in e) Node(x, depth + 1); }
                else if (c != null) Node(c, depth + 1);
            }
        }
        Node(typeof(VfxMgr).GetField("_sequentialVfxPlayer", Any)?.GetValue(mgr), 0);
        return sb.ToString();
    }

    const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

    public static string Pending(VfxMgr mgr)
    {
        var found = new List<string>();
        foreach (var name in new[] { "_sequentialVfxPlayer", "vfxList", "addedVfxList" })
        {
            var v = typeof(VfxMgr).GetField(name, Any)?.GetValue(mgr);
            if (v is IEnumerable e && !(v is VfxBase)) { foreach (var x in e) Walk(x, 0, name, found); }
            else Walk(v, 0, name, found);
        }
        return string.Join(" | ", found.Take(8));
    }

    static void Walk(object vfx, int depth, string path, List<string> found)
    {
        if (vfx == null || depth > 24 || (vfx is VfxBase vb && vb.IsEnd)) return;
        path += ">" + vfx.GetType().Name;
        int before = found.Count;
        foreach (var name in VfxUnstick.Branches)
        {
            FieldInfo f = null;
            for (var t = vfx.GetType(); t != null && f == null; t = t.BaseType) f = t.GetField(name, Any | BindingFlags.DeclaredOnly);
            var v = f?.GetValue(vfx);
            if (v is IEnumerable e && !(v is VfxBase)) { foreach (var x in e) Walk(x, depth + 1, path, found); }
            else if (v != null) Walk(v, depth + 1, path, found);
        }
        if (found.Count == before) found.Add(path + Extra(vfx));
    }

    static string Extra(object vfx)
    {
        if (!(vfx is PlayEffectVfx)) return "";
        object F(string n) { for (var t = vfx.GetType(); t != null; t = t.BaseType) { var f = t.GetField(n, Any | BindingFlags.DeclaredOnly); if (f != null) return f.GetValue(vfx); } return "?"; }
        return $"(obj {(F("_effectObject") == null ? "null" : "set")} effect {(F("_effect") == null ? "null" : "set")})";
    }
}

public class FrameScheduler
{
    sealed class Handle : UnityEngine.Coroutine { public IEnumerator Routine; public bool Done; public Handle Waiting; public Exception Error; }

    readonly List<Handle> _live = new List<Handle>();

    // Swallowed as the shim does, since most of them are presentation, but counted
    public static readonly Dictionary<string, int> Thrown = new Dictionary<string, int>();
    public static readonly Dictionary<string, string> Detail = new Dictionary<string, string>();

    public UnityEngine.Coroutine Start(IEnumerator r)
    {
        var h = new Handle { Routine = r };
        Step(h);
        if (!h.Done) _live.Add(h);
        return h;
    }

    public bool IsDone(UnityEngine.Coroutine c) => ((Handle)c).Done;

    public Exception ErrorOf(UnityEngine.Coroutine c) => ((Handle)c).Error;

    public string Live() => string.Join(" ", _live.Select(h => h.Routine.GetType().Name));

    public IEnumerable<IEnumerator> Routines() => _live.Select(h => h.Routine);

    public UnityEngine.Coroutine Held;

    public void Frame()
    {
        foreach (var h in _live.ToList()) if (h != Held) Step(h);
        _live.RemoveAll(h => h.Done);
    }

    void Step(Handle h)
    {
        if (h.Done) return;
        if (h.Waiting != null && !h.Waiting.Done) return;
        h.Waiting = null;
        bool moved;
        try { moved = h.Routine.MoveNext(); }
        catch (Exception e)
        {
            var key = h.Routine.GetType().Name + ": " + Headless.Root(e).Split('\n')[0];
            Thrown[key] = Thrown.TryGetValue(key, out var n) ? n + 1 : 1;
            h.Error = e;
            // The lookahead lowers both flags on its way out, which a throw skips
            if (BattleManagerBase.IsForecast)
            {
                BattleManagerBase.IsForecast = false;
                BattleManagerBase.GetIns().IsRecovery = false;
            }
            if (!Detail.ContainsKey(key))
            {
                var inner = e;
                while (inner is TargetInvocationException && inner.InnerException != null) inner = inner.InnerException;
                // The client has no pdbs, so the IL offset is the only way back
                Detail[key] = string.Join(" <- ", new System.Diagnostics.StackTrace(inner, false).GetFrames().Take(6)
                    .Select(f => $"{f.GetMethod()?.DeclaringType?.Name}.{f.GetMethod()?.Name}+IL{f.GetILOffset():x}"));
            }
            moved = false;
        }
        if (!moved) { h.Done = true; return; }
        switch (h.Routine.Current)
        {
            case Handle child: h.Waiting = child; break;
            case IEnumerator nested: h.Waiting = (Handle)Start(nested); break;
        }
    }
}

namespace OpenVerse.EngineHost
{
    // reached by reflection from the net10 driver, so BCL types only
    public static class SelfPlayClient
    {
        public static string LastError { get; private set; }

        static SelfPlayMgr _mgr;
        static HeadlessAI _ai;
        static int _playSeq;

        public static bool Boot(string cardMasterCsv, string aiDataDir)
        {
            try
            {
                Headless.Boot(cardMasterCsv);
                Wire.Init();
                LoadAI(aiDataDir);
                // Both clone a scene prefab for their MonoBehaviour
                foreach (var t in new[] { typeof(BattleCoroutine), typeof(EnemyAICoroutine) })
                {
                    var f = t.GetField("_coroutineObject", BindingFlags.NonPublic | BindingFlags.Static);
                    if (f.GetValue(null) == null) f.SetValue(null, new UnityEngine.MonoBehaviour());
                }
                return true;
            }
            catch (Exception e) { LastError = Headless.Root(e); return false; }
        }

        static void LoadAI(string dir)
        {
            string Text(string name) => File.ReadAllText(Path.Combine(dir, name + ".csv"));
            List<string> Files(string list) => Cute.Utility.ConvertCSV_Array(Text(list)).Select(r => r[0]).Where(x => x.Length > 0).ToList();
            AICardDataAssetSet Load(IEnumerable<string> names)
            {
                var set = new AICardDataAssetSet();
                foreach (var n in names) set.ConvertCsvTextToAsset(Cute.Utility.ConvertCSV_Array(Text(n)));
                return set;
            }
            var master = Data.Master;
            master.AIBasicDataList = Load(new[] { "ai_basic" });
            master.AICommonDataList = Load(Files("ai_common_list"));
            master.AIAllyCommonDataList = Load(Files("ai_ally_common_list"));
            master.AIStyleCommonDataList = Cute.Utility.ConvertCSV_Array(Text("ai_style_common")).Select(r => new AIPolicyDataAsset(r)).ToList();
            GameMgr.GetIns().GetDataMgr().RegisterAICommonData();
        }

        // deck has to be in the order of the relay's idx -> cardId mapping
        public static bool Create(int seed, bool first, int[] deck, int clan, int selfIdxSeed, int oppoIdxSeed, int oppoClan, bool mulligan)
        {
            try
            {
                Headless.SetLeaders(clan, oppoClan);
                var opening = new[] { 1, 2, 3 };
                var mgr = mulligan
                    ? ClientBoard.BuildToMulligan(seed, first, deck)
                    : ClientBoard.Build(seed, first, deck, opening, opening, selfIdxSeed, oppoIdxSeed);

                var ai = new HeadlessAI();
                ai.SetUpBattleState(clan, AI_LOGIC_LV.STRONG, "", "", "");
                ai.InitOnGame(mgr.BattlePlayer, mgr.BattleEnemy);
                _mgr = mgr;
                _ai = ai;
                _playSeq = 0;
                _ownTurn = 0;
                ForcedPlays.Reset();
                _hooked.Clear();
                _fired.Clear();
                Hook();
                return true;
            }
            catch (Exception e) { LastError = Headless.Root(e); return false; }
        }

        public static void RequestDeal() => _mgr.Out("Deal", new Dictionary<string, object>());

        static int RandomCount => (int)typeof(BattleManagerBase).GetField("stableRandomCount", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(_mgr);

        public static int[] ChooseMulligan(string mode)
        {
            var hand = _mgr.BattlePlayer.HandCardList;
            int before = RandomCount;
            int[] picked;
            try
            {
                switch (mode)
                {
                    case "ai":
                        var list = new List<BattleCardBase>();
                        _ai.Mulligan(list, _mgr.BattlePlayer, _mgr.BattleEnemy);
                        picked = list.Select(c => c.Index).ToArray();
                        break;
                    case "curve":
                        picked = hand.Where(c => c.Cost > 3).Select(c => c.Index).ToArray();
                        break;
                    default:
                        picked = new int[0];
                        break;
                }
            }
            catch (Exception e)
            {
                _mgr.Notes.Add("mulligan pick threw: " + Headless.Root(e));
                return new int[0];
            }
            int after = RandomCount;
            _mgr.Notes.Add((before == after ? "trace: " : "") +
                           $"mulligan {mode}: hand {string.Join(" ", hand.Select(c => $"{c.Index}:{c.CardId}:{c.Cost}"))} returns [{string.Join(" ", picked)}], StableRandom {before} -> {after}");
            return picked;
        }

        public static void SubmitMulligan(int[] idx)
        {
            var m = (HeadlessMulligan)_mgr.MulliganMgr;
            m.Abandon(idx);
            _mgr.Out("Swap", new Dictionary<string, object> { ["idxList"] = m.PlayerMlgCtrl.AbandonList.Select(c => c.Index).ToList() });
        }

        public static Dictionary<string, object> Zones() => new Dictionary<string, object>
        {
            ["hand"] = string.Join(" ", _mgr.BattlePlayer.HandCardList.Select(c => $"{c.Index}:{c.CardId}")),
            ["deck"] = string.Join(" ", _mgr.BattlePlayer.DeckCardList.Select(c => $"{c.Index}:{c.CardId}")),
            ["enemyHand"] = string.Join(" ", _mgr.BattleEnemy.HandCardList.Select(c => c.Index)),
            ["enemyDeck"] = string.Join(" ", _mgr.BattleEnemy.DeckCardList.Select(c => c.Index)),
            ["random"] = RandomCount,
            ["mulliganEnd"] = _mgr.IsMulliganEnd,
            ["enemyFirst"] = _mgr.networkBattleData.isEnemyFirstTurn,
        };

        public static void Start()
        {
            _mgr.VfxMgr.RegisterSequentialVfx(_mgr.StartBattle());
            Pump(_mgr);
        }

        public static bool IsMyTurn => _mgr.BattlePlayer.IsSelfTurn;

        public static int ExtraTurns => _mgr.BattlePlayer.extraTurnCount;

        public static int Result() => (int)_mgr.JudgeCurrentFinishStatus();

        static int _ownTurn;

        public static void SetForceRules(string[] lines) => ForcedPlays.Load(lines);

        public static List<object> TakeForced(bool final) => ForcedPlays.Take(_mgr, final).Cast<object>().ToList();

        public static int RunTurn(double maxSeconds)
        {
            int frames;
            string stuck, threwOn;
            Hook();
            _enemyStarts.Clear();
            int before = _mgr.AllPublishedActiveSkillCount;
            var turn = ++_ownTurn;
            if (ForcedPlays.Any)
            {
                _ai.Want = () => ForcedPlays.Wanted(_mgr, turn);
                _ai.Try = () => ForcedPlays.Start(_mgr, turn);
                _ai.Settled = () => ForcedPlays.Settle(_mgr);
            }
            try { frames = _ai.RunTurn(_mgr, maxSeconds, out stuck, out threwOn); }
            catch (Exception e) { _mgr.Notes.Add("AI threw: " + Headless.Root(e)); return -2; }
            finally { if (ForcedPlays.Any) ForcedPlays.EndTurn(_mgr, turn); }
            if (stuck != null) _mgr.Notes.Add("AI turn did not finish, " + stuck);
            if (threwOn != null) _mgr.Notes.Add("AI move threw in " + threwOn);
            HeadlessCards.AIEvolved();
            // A throw in the AI's lookahead leaves both flags up, and every later vfx and send takes the recovery branch
            if (BattleManagerBase.IsForecast || _mgr.IsRecovery)
            {
                _mgr.Notes.Add($"AI left forecast {BattleManagerBase.IsForecast} recovery {_mgr.IsRecovery} raised");
                BattleManagerBase.IsForecast = false;
                _mgr.IsRecovery = false;
            }
            Pump(_mgr);
            if (_mgr.BattlePlayer.IsSelfTurn && !_mgr.IsBattleEnd)
            {
                _mgr.VfxMgr.RegisterSequentialVfx(_mgr.OperateMgr.TurnEndOperation(true));
                Pump(_mgr);
            }
            if (!_mgr.IsBattleEnd) _mgr.SendTurnEnd();
            AwaitAIJobs();
            Hook();
            if (SelfPlayMgr.Trace)
                _mgr.Notes.Add($"trace: own turn published {before}->{_mgr.AllPublishedActiveSkillCount}, skills started: {string.Join(" ", _enemyStarts)}");
            return frames;
        }

        // The search outlives the AI's turn with IsRecovery raised, and a vfx played then (PlayCRISoundVfx) never ends
        static void AwaitAIJobs()
        {
            var until = DateTime.UtcNow.AddSeconds(60);
            while (DateTime.UtcNow < until)
            {
                if (AIJobsIdle()) return;
                System.Threading.Thread.Sleep(5);
            }
            _mgr.Notes.Add("AI worker still busy 60 s after its turn");
        }

        public static bool AIJobsIdle()
        {
            var pool = Cute.LeanThreadPool.Instance;
            var jobs = (System.Collections.ICollection)typeof(Cute.LeanThreadPool).GetField("_jobs", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(pool);
            var threads = (System.Threading.Thread[])typeof(Cute.LeanThreadPool).GetField("_threads", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(pool);
            bool busy;
            lock (jobs) busy = jobs.Count > 0;
            return !busy && threads.All(t => (t.ThreadState & System.Threading.ThreadState.WaitSleepJoin) != 0);
        }

        public static List<object> TakeOutbox()
        {
            var r = _mgr.Outbox.Cast<object>().ToList();
            _mgr.Outbox.Clear();
            return r;
        }

        public static List<string> TakeNotes()
        {
            var r = _mgr.Notes.ToList();
            _mgr.Notes.Clear();
            foreach (var kv in FrameScheduler.Thrown)
                r.Add($"coroutine threw x{kv.Value}: {kv.Key}" + (FrameScheduler.Detail.TryGetValue(kv.Key, out var at) && at.Length > 0 ? " at " + at : ""));
            FrameScheduler.Thrown.Clear();
            FrameScheduler.Detail.Clear();
            lock (HeadlessCards.Swallowed)
            {
                foreach (var kv in HeadlessCards.Swallowed) r.Add($"vfx swallowed x{kv.Value}: {kv.Key}");
                HeadlessCards.Swallowed.Clear();
            }
            lock (HeadlessCards.AIJobThrown)
            {
                foreach (var kv in HeadlessCards.AIJobThrown) r.Add($"AI hand search threw x{kv.Value}: {kv.Key}");
                HeadlessCards.AIJobThrown.Clear();
            }
            return r;
        }

        public static string Replay(string uri, Dictionary<string, object> body) => ClientBoard.Replay(_mgr, uri, body);

        public static string Receive(string uri, Dictionary<string, object> body)
        {
            try
            {
                if (!Enum.TryParse(uri, out NetworkBattleDefine.NetworkBattleURI parsed)) return "unknown uri " + uri;
                // RealTimeNetworkAgent takes turnState off every message before the receiver sees it
                if (body.TryGetValue("turnState", out var ts) && ts != null) GameMgr.GetIns().GetNetworkUserInfoData().TurnState = Convert.ToInt32(ts);
                body["uri"] = uri;
                body["playSeq"] = ++_playSeq;
                Hook();
                // RealTimeNetworkBattleAgent.IsPlayReceiveDataOk holds a message until the queue is done
                if (!_mgr.VfxMgr.IsEnd)
                {
                    Pump(_mgr);
                    if (!_mgr.VfxMgr.IsEnd) _mgr.Notes.Add($"handed {uri} while the vfx queue was busy: [{VfxDiag.Pending(_mgr.VfxMgr)}]");
                }
                bool wasRecovery = _mgr.IsRecovery, wasForecast = BattleManagerBase.IsForecast;
                int before = _mgr.AllPublishedActiveSkillCount;
                if (SelfPlayMgr.Trace) _enemyStarts.Clear();
                var ok = _mgr.GetNetworkBattleReceiver().ReceivedMessage(parsed, true, body);
                Pump(_mgr);
                if (!_mgr.VfxMgr.IsEnd)
                {
                    _mgr.Notes.Add($"vfx queue still busy after {uri}: [{VfxDiag.Pending(_mgr.VfxMgr)}]");
                    if (Environment.GetEnvironmentVariable("OPENVERSE_SELFPLAY_VFXTREE") == "1") _mgr.Notes.Add("vfx tree:\n" + VfxDiag.Tree(_mgr.VfxMgr));
                }
                if (_mgr.IsRecovery || BattleManagerBase.IsForecast)
                    _mgr.Notes.Add($"recovery {_mgr.IsRecovery} forecast {BattleManagerBase.IsForecast} raised after {uri} (before: {wasRecovery}/{wasForecast})");
                Hook();
                if (SelfPlayMgr.Trace && (_enemyStarts.Count > 0 || before != _mgr.AllPublishedActiveSkillCount))
                    _mgr.Notes.Add($"trace: {uri} published {before}->{_mgr.AllPublishedActiveSkillCount}, enemy skills started: {string.Join(" ", _enemyStarts)}" +
                                   $", enemy deck known: {string.Join(" ", _mgr.BattleEnemy.DeckCardList.Where(c => c.CardId != 100011010).Select(c => $"{c.Index}:{c.CardId}:{string.Join("/", c.Skills.Select(k => k.SkillPrm?.buildInfo?._timing))}"))}");
                return ok ? "" : "receiver rejected it";
            }
            catch (Exception e) { return "threw: " + Headless.Root(e); }
        }

        static readonly HashSet<SkillBase> _hooked = new HashSet<SkillBase>();
        static readonly HashSet<string> _fired = new HashSet<string>();

        static readonly List<string> _enemyStarts = new List<string>();

        static void Record(SkillBase s)
        {
            var b = s.SkillPrm?.buildInfo;
            var card = s.SkillPrm?.ownerCard;
            if (b != null && card != null && SelfPlayMgr.Trace)
                _enemyStarts.Add($"{card.Index}:{card.CardId}:{b._type}/{b._timing}#{s.PublishedActiveSkillCount}");
            if (b == null || card == null || !card.IsPlayer) return;
            _fired.Add(string.Join("\t", card.CardId, b._type, b._timing, b._condition, b._target, b._option));
        }

        static void Hook()
        {
            foreach (var side in new BattlePlayerBase[] { _mgr.BattlePlayer, _mgr.BattleEnemy })
            {
                var cards = new IEnumerable<BattleCardBase>[]
                {
                    side.HandCardList, side.DeckCardList, side.ClassAndInPlayCardList, side.CemeteryList, side.BanishList,
                };
                foreach (var zone in cards)
                {
                    if (zone == null) continue;
                    foreach (var card in zone.ToList())
                        foreach (var coll in new[] { card?.NormalSkills, card?.EvolutionSkills, card?.Skills })
                            if (coll != null)
                                foreach (var skill in coll)
                                {
                                    if (skill == null || !_hooked.Add(skill)) continue;
                                    // It may have started before a Hook first met it
                                    if (skill.Used) Record(skill);
                                    skill.OnSkillStart += (sk, targets, option) => Record(sk);
                                }
                }
            }
        }

        public static List<string> Fired()
        {
            Hook();
            return _fired.ToList();
        }

        static void Pump(BattleManagerBase mgr) => ClientBoard.Pump(mgr, e => _mgr?.Notes.Add("vfx threw: " + e), 64);

        public static Dictionary<string, object> State() => new Dictionary<string, object>
        {
            ["self"] = BoardView.Side(_mgr.BattlePlayer, true),
            ["enemy"] = BoardView.Side(_mgr.BattleEnemy, false),
            ["text"] = BoardView.Text(_mgr),
            // Both clients count this on their own, and a received uList names its skill by it
            ["published"] = _mgr.AllPublishedActiveSkillCount,
        };

        public static Dictionary<string, object> Cards() => new Dictionary<string, object>
        {
            ["self"] = BoardView.Cards(_mgr.BattlePlayer, true),
            ["enemy"] = BoardView.Cards(_mgr.BattleEnemy, false),
        };

    }
}
