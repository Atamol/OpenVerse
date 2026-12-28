using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Wizard;
using Wizard.BattleMgr;

namespace OpenVerse.EngineHost
{
    public static class ShadowMatch
    {
        const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

        public static string LastError { get; private set; }

        static readonly Dictionary<int, ShadowBattle> _live = new Dictionary<int, ShadowBattle>();
        static int _nextHandle = 1;

        public static bool Boot(string cardMasterCsv)
        {
            try
            {
                Headless.Boot(cardMasterCsv);
                Wire.Init();
                return true;
            }
            catch (Exception e) { LastError = Headless.Root(e); return false; }
        }

        public static int CardCount => Headless.CardCount;

        public static int Create(int seed, bool playerFirst, int[] playerDeck, int[] enemyDeck, int[] playerHand, int[] enemyHand,
                                 int playerClan = 0, int enemyClan = 0, int playerSubClass = 10, int enemySubClass = 10)
        {
            try
            {
                // The engine keeps the current battle on GameMgr, so a second one would steal the first's manager
                if (_live.Count > 0) { LastError = "a shadow match is already running"; return -1; }
                Headless.SetLeaders(playerClan, enemyClan, playerSubClass, enemySubClass);
                var b = ShadowBattle.Start(seed, playerFirst, playerDeck, enemyDeck, playerHand, enemyHand);
                int h = _nextHandle++;
                _live[h] = b;
                return h;
            }
            catch (Exception e) { LastError = Headless.Root(e); return -1; }
        }

        // The hands are as after the mulligan in position order, and playerSwap is the idxList this board's client sent
        public static int CreateAfterMulligan(int seed, bool playerFirst, int[] playerDeck, int[] enemyDeck, int[] playerHand,
                                              int[] playerSwap, int[] enemyHand, int playerClan, int enemyClan,
                                              int playerSubClass, int enemySubClass, int selfIdxSeed, int oppoIdxSeed)
        {
            try
            {
                if (_live.Count > 0) { LastError = "a shadow match is already running"; return -1; }
                Headless.SetLeaders(playerClan, enemyClan, playerSubClass, enemySubClass);
                var b = ShadowBattle.Start(seed, playerFirst, playerDeck, enemyDeck, playerHand, enemyHand, playerSwap, selfIdxSeed, oppoIdxSeed);
                int h = _nextHandle++;
                _live[h] = b;
                return h;
            }
            catch (Exception e) { LastError = Headless.Root(e); return -1; }
        }

        // A client gives a card put back into a deck a new slot off a XorShift seeded in the Deal, which the shadow
        // never receives. IsMulliganEnd gates that too, and only the mulligan flow sets it
        public static bool SetDeckMirror(int handle, int selfIdxSeed, int oppoIdxSeed)
        {
            ShadowBattle b;
            if (!_live.TryGetValue(handle, out b)) return false;
            try
            {
                b.Mgr.CreateXorShift(selfIdxSeed, oppoIdxSeed);
                b.Mgr.IsMulliganEnd = true;
                return true;
            }
            catch (Exception e) { LastError = Headless.Root(e); return false; }
        }

        // "" when the engine applied it, otherwise the reason
        public static string Ingest(int handle, string uri, Dictionary<string, object> body, bool isPlayer)
        {
            ShadowBattle b;
            if (!_live.TryGetValue(handle, out b)) return "no such match";
            try { return b.Ingest(uri, body, isPlayer); }
            catch (Exception e) { return "threw: " + Headless.Root(e); }
        }

        // the engine's RESULT_CODE, where 0 is NotFinish
        public static int Verdict(int handle)
        {
            ShadowBattle b;
            if (!_live.TryGetValue(handle, out b)) return 0;
            try { return (int)b.Mgr.JudgeCurrentFinishStatus(); }
            catch (Exception e) { LastError = Headless.Root(e); return 0; }
        }

        public static int CostOf(int handle, bool isSelfPlayer, int idx)
        {
            ShadowBattle b;
            if (!_live.TryGetValue(handle, out b)) return -1;
            try { return b.CostOf(isSelfPlayer, idx); }
            catch (Exception e) { LastError = Headless.Root(e); return -1; }
        }

        // The actor leaves cardId 0 for a card leaving a zone the peer cannot see
        public static int CardIdOf(int handle, bool isSelfPlayer, int idx)
        {
            ShadowBattle b;
            if (!_live.TryGetValue(handle, out b)) return 0;
            try { return b.CardIdOf(isSelfPlayer, idx); }
            catch (Exception e) { LastError = Headless.Root(e); return 0; }
        }

        // Must run before the play is ingested, unlike AnswerConditionsFromTwin
        public static List<object> AnswerConditions(int handle, bool isSelfPlayer, int cardIdx, List<object> specs)
        {
            ShadowBattle b;
            if (!_live.TryGetValue(handle, out b)) return new List<object>();
            try { return global::Answer.AnswerConditions(b.Mgr, isSelfPlayer, cardIdx, specs); }
            catch (Exception e) { LastError = Headless.Root(e); return new List<object>(); }
        }

        // Must run after the twin has played the message
        public static List<object> AnswerConditionsFromTwin(int handle, bool isSelfPlayer, int cardIdx, List<object> specs)
        {
            ShadowBattle b;
            if (!_live.TryGetValue(handle, out b)) return new List<object>();
            try { return global::Answer.AnswerConditions(b.Mgr, isSelfPlayer, cardIdx, specs, (b.Mgr as SelfPlayMgr)?.Kept); }
            catch (Exception e) { LastError = Headless.Root(e); return new List<object>(); }
        }

        public static Dictionary<string, object> Project(int handle, bool isSelfPlayer, int idx)
        {
            ShadowBattle b;
            if (!_live.TryGetValue(handle, out b)) return new Dictionary<string, object>();
            try { return b.Project(isSelfPlayer, idx); }
            catch (Exception e) { LastError = Headless.Root(e); return new Dictionary<string, object>(); }
        }

        public static Dictionary<int, Dictionary<string, object>> ProjectMany(int handle, bool isSelfPlayer, List<object> idxs)
        {
            var r = new Dictionary<int, Dictionary<string, object>>();
            ShadowBattle b;
            if (!_live.TryGetValue(handle, out b) || idxs == null) return r;
            foreach (var o in idxs)
            {
                int idx;
                try { idx = Convert.ToInt32(o); } catch { continue; }
                if (r.ContainsKey(idx)) continue;
                try
                {
                    var one = b.Project(isSelfPlayer, idx);
                    if (one.Count > 0) r[idx] = one;
                }
                catch (Exception e) { LastError = Headless.Root(e); }
            }
            return r;
        }

        public static Dictionary<int, Dictionary<string, object>> ProjectBeforeTurn(int handle, bool isSelfPlayer, List<object> idxs)
        {
            ShadowBattle b;
            if (!_live.TryGetValue(handle, out b) || !isSelfPlayer || b.BeforeTurn == null || idxs == null) return null;
            var r = new Dictionary<int, Dictionary<string, object>>();
            foreach (var o in idxs)
            {
                int idx;
                try { idx = Convert.ToInt32(o); } catch { continue; }
                Dictionary<string, object> one;
                if (b.BeforeTurn.TryGetValue(idx, out one)) r[idx] = one;
            }
            return r;
        }

        // A client never receives its own action, and the receive path draws from StableRandom differently, so a board
        // fed its own play drifts from its client. Anything but "" means the caller falls back to that path
        public static string PlayByIntent(int handle, int idx, List<object> selectIdxs, List<object> choiceIds)
        {
            ShadowBattle b;
            if (!_live.TryGetValue(handle, out b)) return "no such match";
            try { return b.PlayByIntent(idx, selectIdxs, choiceIds); }
            catch (Exception e) { var why = Headless.Root(e); LastError = why; return why; }
        }

        public static string LastVerdict(int handle)
        {
            ShadowBattle b;
            if (!_live.TryGetValue(handle, out b)) return "";
            try
            {
                var (v, passed) = b.Mgr is SelfPlayMgr t ? (t.CheckerVerdicts, t.LastCheckerPassed)
                    : (((ShadowMgr)b.Mgr).CheckerVerdicts, ((ShadowMgr)b.Mgr).LastCheckerPassed);
                return v.Count == 0 ? "" : (passed ? "pass " : "FAIL ") + v[v.Count - 1];
            }
            catch (Exception e) { LastError = Headless.Root(e); return ""; }
        }

        // battleCode, as the clients ship it on TurnEnd and Judge
        public static string Consistency(int handle)
        {
            ShadowBattle b;
            if (!_live.TryGetValue(handle, out b)) return "";
            try { return b.Consistency(); }
            catch (Exception e) { LastError = Headless.Root(e); return ""; }
        }

        public static string Board(int handle)
        {
            ShadowBattle b;
            if (!_live.TryGetValue(handle, out b)) return "";
            try { return BoardView.Text(b.Mgr); }
            catch (Exception e) { LastError = Headless.Root(e); return ""; }
        }

        public static Dictionary<string, string> Cards(int handle, bool isSelfPlayer)
        {
            ShadowBattle b;
            if (!_live.TryGetValue(handle, out b)) return new Dictionary<string, string>();
            try { return BoardView.Cards(isSelfPlayer ? (BattlePlayerBase)b.Mgr.BattlePlayer : b.Mgr.BattleEnemy, isSelfPlayer); }
            catch (Exception e) { LastError = Headless.Root(e); return new Dictionary<string, string>(); }
        }

        public static int RandomCursor(int handle)
        {
            ShadowBattle b;
            if (!_live.TryGetValue(handle, out b)) return -1;
            try { return b.RandomCursor(); }
            catch (Exception e) { LastError = Headless.Root(e); return -1; }
        }

        public static string State(int handle)
        {
            ShadowBattle b;
            if (!_live.TryGetValue(handle, out b)) return "";
            try { return b.State(); }
            catch (Exception e) { return "unreadable: " + Headless.Root(e); }
        }

        public static void Close(int handle)
        {
            _live.Remove(handle);
            // Each battle leaves a callback here that keeps it alive. The stock code throws without a screen before it drops them
            var ui = UIManager.GetInstance();
            if (ui != null) typeof(UIManager).GetField("m_OnFinishChangeView", Any).SetValue(ui, null);
        }

        public static int LiveCount => _live.Count;
    }

    sealed class ShadowBattle
    {
        public NetworkBattleManagerBase Mgr;
        // a copy of its client, not a watcher of both sides
        public bool Twin;
        int _playSeq;

        // Must read the switch the same way as MirrorPair.TwinDriven
        public static bool TwinMode => (Environment.GetEnvironmentVariable("OPENVERSE_ENGINE_TWIN") ?? "").Trim().ToLowerInvariant() is not ("0" or "false" or "off");

        public static ShadowBattle Start(int seed, bool playerFirst, int[] playerDeck, int[] enemyDeck,
                                         int[] playerHand, int[] enemyHand, int[] playerSwap = null,
                                         int selfIdxSeed = -1, int oppoIdxSeed = -1)
        {
            if (TwinMode)
            {
                var board = playerSwap == null
                    ? ClientBoard.Build(seed, playerFirst, playerDeck, playerHand, enemyHand)
                    : ClientBoard.BuildAfterMulligan(seed, playerFirst, playerDeck, playerHand, playerSwap, enemyHand, selfIdxSeed, oppoIdxSeed);
                var twin = new ShadowBattle { Mgr = board, Twin = true, _sawTurnStart = true };
                // The first player's first turn starts inside StartBattle
                if (playerFirst) twin.KeepBeforeTurn();
                board.VfxMgr.RegisterSequentialVfx(board.StartBattle());
                ClientBoard.Pump(board, null);
                board.Outbox.Clear();
                return twin;
            }
            ShadowReconciler.Reset();
            UnityEngine.Random.InitState(seed);
            var mgr = new ShadowMgr(new HeadlessContentsCreator(seed));

            Headless.T("GameMgr").GetField("_battleMgr", BindingFlags.NonPublic | BindingFlags.Instance)
                .SetValue(Headless.GameMgrIns, mgr);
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

            // Fill after SetupBattlePlayersEvent, or OnEvolveEvent is subscribed twice and every evolution costs two EP
            mgr.SetupBattlePlayersEvent();
            Fill(mgr, mgr.BattlePlayer, true, playerDeck);
            Fill(mgr, mgr.BattleEnemy, false, enemyDeck);
            mgr.SetupInitialGameState(playerFirst, true, 20, 20);
            mgr.StartOpening(playerFirst ? 0 : 1);
            Pump(mgr);

            // The relay's Deal and Swap never reach the shadow, and with an empty hand every play is a silent no-op, so
            // draw the post-mulligan indices here
            if (playerSwap == null)
            {
                DealOpeningHand(mgr, mgr.BattlePlayer, playerHand);
                DealOpeningHand(mgr, mgr.BattleEnemy, enemyHand);
            }
            else
            {
                HeadlessMulligan.Replay(mgr, playerHand, playerSwap, enemyHand);
                mgr.CreateXorShift(selfIdxSeed, oppoIdxSeed);
                mgr.IsMulliganEnd = true;
            }
            Pump(mgr);

            return new ShadowBattle { Mgr = mgr };
        }

        const string ShadowKnown = "shadowKnown";

        const int HandZone = 10, FieldZone = 20, NoneZone = 50;

        static bool Holds(BattlePlayerBase p, int idx)
        {
            foreach (var zone in new IEnumerable<BattleCardBase>[]
                     { p.HandCardList, p.DeckCardList, p.CemeteryList, p.BanishList, p.ClassAndInPlayCardList })
                if (zone != null)
                    foreach (var c in zone.ToList())
                        try { if (c != null && c.Index == idx) return true; } catch { }
            return false;
        }

        // A card created mid-match is on no board until the wire names it, and the receiver throws on it.
        // CreateBattleCard needs no view
        static void Materialize(BattleManagerBase mgr, Dictionary<string, object> body, bool isPlayer, int type, int playIdx)
        {
            object raw;
            if (!body.TryGetValue(ShadowKnown, out raw)) return;
            body.Remove(ShadowKnown);
            var entries = raw as List<object>;
            if (entries == null) return;

            BattlePlayerBase side = isPlayer ? (BattlePlayerBase)mgr.BattlePlayer : mgr.BattleEnemy;
            var master = CardMaster.GetInstanceForBattle();
            var from = new Dictionary<int, int>();
            foreach (var m in ShadowReconciler.Moves(body)) if (!from.ContainsKey(m.idx)) from[m.idx] = m.from;

            foreach (var e in entries.OfType<Dictionary<string, object>>())
            {
                object idxO, idO;
                if (!e.TryGetValue("idx", out idxO) || !e.TryGetValue("cardId", out idO)) continue;
                if (idxO == null || idO == null) continue;
                int idx = Convert.ToInt32(idxO), cardId = Convert.ToInt32(idO);
                if (idx <= 0 || cardId <= 0) continue;
                if (Holds(mgr.BattlePlayer, idx) || Holds(mgr.BattleEnemy, idx)) continue;
                // The engine mints this one as it plays the message, so built here too it would be in hand twice
                if (from.TryGetValue(idx, out var origin) && origin == NoneZone) continue;

                CardParameter param;
                try { param = master.GetCardParameterFromId(cardId); } catch { continue; }
                if (param == null) continue;

                BattleCardBase card;
                try { card = mgr.CreateBattleCard(cardId, side.IsPlayer, null, param, side, idx); } catch { continue; }
                if (card == null) continue;

                // Only an attack or an evolution names a card already in play
                int zone = from.TryGetValue(idx, out var f) && f >= 0 ? f
                         : idx == playIdx && (type == 10 || type == 20 || type == 21) ? FieldZone
                         : HandZone;
                try
                {
                    if (zone == FieldZone) side.ClassAndInPlayCardList.Add(card);
                    else side.HandCardList.Add(card);
                    Built++;
                }
                catch { }
            }
        }

        public static int Built;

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

        static void DealOpeningHand(BattleManagerBase mgr, BattlePlayerBase p, int[] handIdx)
        {
            if (handIdx == null || handIdx.Length == 0) return;
            // Keep the given order, as battleCode's hand term weighs each card by its slot
            var draw = handIdx.Select(ix => p.DeckCardList.FirstOrDefault(c => c != null && c.Index == ix)).Where(c => c != null).ToList();
            if (draw.Count == 0) return;
            mgr.VfxMgr.RegisterSequentialVfx(p.DrawCards(draw, new SkillProcessor(), isOpen: false, isMulligan: true).Vfx);
        }

        bool _sawTurnStart;

        // A twin starts its turn at the Judge, but its client's later TurnStart is read against the cards before that
        public Dictionary<int, Dictionary<string, object>> BeforeTurn;

        // Must not throw, as a board that misses the Judge is off for the rest of the match
        void KeepBeforeTurn()
        {
            BeforeTurn = null;
            int total;
            try { total = Mgr.BattlePlayer.cardTotalNum; }
            catch { return; }
            var kept = new Dictionary<int, Dictionary<string, object>>();
            for (var idx = 1; idx < total; idx++)
            {
                try
                {
                    var one = Project(true, idx);
                    if (one.Count > 0) kept[idx] = one;
                }
                catch { }
            }
            BeforeTurn = kept;
        }

        public string Ingest(string uri, Dictionary<string, object> body, bool isPlayer)
        {
            if (Twin)
            {
                var board = (SelfPlayMgr)Mgr;
                if (!isPlayer && uri == "Judge") KeepBeforeTurn();
                else if (isPlayer && uri == "TurnStart") BeforeTurn = null;
                // Its turn start was already played at the Judge, and the TurnStart asks about the skills kept there
                if (!isPlayer || uri != "TurnStart") board.Kept.Clear();
                var why = isPlayer ? ClientBoard.Replay(board, uri, body) : ClientBoard.Receive(board, uri, body, ++_playSeq);
                board.Outbox.Clear();
                foreach (var n in board.Notes)
                    if (n.StartsWith(KeepingCardEvents.Threw)) Console.WriteLine("  " + n);
                board.Notes.Clear();
                return why;
            }
            if (uri == "TurnStart") _sawTurnStart = true;

            NetworkBattleDefine.NetworkBattleURI parsed;
            if (!Enum.TryParse(uri, out parsed)) return "unknown uri " + uri;

            var recv = (NetworkBattleReceiver)typeof(NetworkBattleManagerBase)
                .GetField("networkReceiver", BindingFlags.NonPublic | BindingFlags.Instance)
                .GetValue(Mgr);

            NormalizeSelfTargetList(body, isPlayer);
            int type = body.TryGetValue("type", out var t) && t is not null ? Convert.ToInt32(t) : -1;
            int playIdx = body.TryGetValue("playIdx", out var p) && p is not null ? Convert.ToInt32(p) : -1;
            Materialize(Mgr, body, isPlayer, type, playIdx);
            ShadowReconciler.Repair(Mgr, uri, body, isPlayer, type, playIdx);

            if (!recv.ReceivedMessage(parsed, true, body, isPlayer, Wire.Handler))
                return "receiver rejected it";
            // State does not move until the queue drains
            Pump(Mgr);
            ShadowReconciler.RepairAfter(Mgr, uri, body, isPlayer);
            Pump(Mgr);
            return "";
        }

        static void Pump(BattleManagerBase mgr, int maxFrames = 600)
        {
            for (int round = 0; round < 8; round++)
            {
                for (int i = 0; i < maxFrames; i++)
                {
                    bool end;
                    try { end = mgr.VfxMgr.IsEnd; } catch { return; }
                    if (end) return;
                    try { mgr.VfxMgr.Update(1f / 60f); } catch { return; }
                }
                int freed;
                try { freed = VfxUnstick.Release(mgr.VfxMgr); } catch { return; }
                if (freed == 0) return;
            }
        }

        public int CardIdOf(bool isSelfPlayer, int idx)
        {
            if (!Trusted) return 0;
            BattlePlayerBase side = isSelfPlayer ? (BattlePlayerBase)Mgr.BattlePlayer : Mgr.BattleEnemy;
            foreach (var zone in new IEnumerable<BattleCardBase>[]
                     { side.HandCardList, side.DeckCardList, side.CemeteryList, side.BanishList, side.InPlayCards })
                if (zone != null)
                    foreach (var c in zone)
                        if (c != null && c.Index == idx) return c.CardId;
            return 0;
        }

        // The relay passes targets on as oppoTargetList, but for a self-side action WatchOperationCollection reads
        // targetList, and InPlayCardReflection.Attack indexes [0] on the empty one. The isWatch parse takes the side
        // from a vid, so the sender-relative isSelf goes too. The enemy side is right as it comes
        static void NormalizeSelfTargetList(Dictionary<string, object> body, bool isPlayer)
        {
            if (!isPlayer) return;
            if (!body.TryGetValue("oppoTargetList", out var v) || v is not System.Collections.IList oppo || oppo.Count == 0) return;

            var targetList = new List<object>();
            foreach (var item in oppo)
            {
                if (item is not IDictionary<string, object> o) { targetList.Add(item); continue; }
                var e = new Dictionary<string, object>();
                foreach (var kv in o) if (kv.Key != "isSelf") e[kv.Key] = kv.Value;
                int rel = o.TryGetValue("isSelf", out var s) && s is not null ? Convert.ToInt32(s) : 0;
                e["vid"] = rel == 1 ? Wire.SelfVid : Wire.OppoVid;
                targetList.Add(e);
            }
            body.Remove("oppoTargetList");
            body["targetList"] = targetList;
        }

        // Without the turn messages the shadow plays another match. A drifted Pp does not matter, since a hand card's
        // cost comes from its own modifiers
        bool Trusted => _sawTurnStart;

        public int CostOf(bool isSelfPlayer, int idx)
        {
            if (!Trusted) return -1;
            BattlePlayerBase side = isSelfPlayer ? (BattlePlayerBase)Mgr.BattlePlayer : Mgr.BattleEnemy;
            foreach (var c in side.HandCardList)
                if (c.Index == idx) return c.Cost;
            return -1;
        }

        // This path skips ShadowReconciler.Repair, so a card the wire put in hand can still sit in this board's deck
        public string PlayByIntent(int idx, List<object> selectIdxs, List<object> choiceIds)
        {
            if (!Trusted) return "not trusted yet";
            var hand = Mgr.BattlePlayer.HandCardList;
            BattleCardBase card = null;
            foreach (var c in hand) if (c != null && c.Index == idx) { card = c; break; }
            if (card == null) return "idx " + idx + " is not in this board's hand";

            var selected = new List<BattleCardBase>();
            if (selectIdxs != null)
                foreach (var o in selectIdxs)
                {
                    var want = Convert.ToInt32(o);
                    var found = FindAnywhere(want);
                    if (found == null) return "target idx " + want + " is not on this board";
                    selected.Add(found);
                }

            List<int> choices = null;
            if (choiceIds != null && choiceIds.Count > 0)
            {
                choices = new List<int>();
                foreach (var o in choiceIds) choices.Add(Convert.ToInt32(o));
            }

            Mgr.OperateMgr.InitSetCard(card, true);
            Mgr.OperateMgr.PlayCard(card, true, selected, false, choices);
            return "";
        }

        BattleCardBase FindAnywhere(int idx)
        {
            foreach (BattlePlayerBase side in new BattlePlayerBase[] { Mgr.BattlePlayer, Mgr.BattleEnemy })
                foreach (var zone in new IEnumerable<BattleCardBase>[]
                         { side.InPlayCards, side.HandCardList, side.DeckCardList, side.CemeteryList, side.BanishList })
                {
                    if (zone == null) continue;
                    foreach (var c in zone) if (c != null && c.Index == idx) return c;
                }
            return null;
        }

        public int RandomCursor()
        {
            var f = typeof(BattleManagerBase).GetField("stableRandomCount",
                BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Public);
            return f == null ? -1 : Convert.ToInt32(f.GetValue(Mgr));
        }

        public Dictionary<string, object> Project(bool isSelfPlayer, int idx)
        {
            var r = new Dictionary<string, object>();
            if (!Trusted) return r;
            BattlePlayerBase side = isSelfPlayer ? (BattlePlayerBase)Mgr.BattlePlayer : Mgr.BattleEnemy;
            // in the order ReplaceReceivedCard searches. The necromance zone has no NetworkCardPlaceState
            foreach (var (zone, place) in new (IEnumerable<BattleCardBase>, int)[]
                     { (side.DeckCardList, 0), (side.HandCardList, HandZone), (side.CemeteryList, 30), (side.NecromanceZoneList, -1),
                       (side.ReservedCardList, 80), (side.BanishList, 40), (side.InPlayCards, FieldZone) })
            {
                if (zone == null) continue;
                foreach (var c in zone)
                {
                    if (c == null || c.Index != idx) continue;
                    r["idx"] = c.Index;
                    r["cardId"] = c.CardId;
                    if (place >= 0) r["zone"] = place;
                    // Cost is the fold over every cost modifier, and not the fixed-use or accelerate price, which the
                    // peer works out itself
                    r["cost"] = c.Cost;
                    r["atk"] = c.Atk;
                    r["life"] = c.Life;
                    Add(r, c, "spellboost", "SpellChargeCount");
                    Add(r, c, "clan", "Clan");
                    if (place == HandZone && SelfAttached(c) is { Length: > 0 } attach) r["attach"] = attach;
                    // all or nothing, so a half-read card never passes for one with no buffs
                    var st = new Dictionary<string, object>();
                    try { State(c, st); foreach (var kv in st) r[kv.Key] = kv.Value; }
                    catch { }
                    return r;
                }
            }
            return r;
        }

        // what ReplaceReceivedCard can put back on a card it rebuilds
        static void State(BattleCardBase c, Dictionary<string, object> r)
        {
            var info = c.SkillApplyInformation;
            if (info == null) return;
            r["atkAll"] = info.GetAtk(true);
            r["maxLife"] = info.GetMaxLife();
            var atkSet = info.OffenseModifierList?.LastOrDefault(m => m != null && m.IsClearBeforeModifier);
            if (atkSet != null) r["atkSet"] = atkSet.CalcOffense(0);
            var lifeSet = info.LifeModifierList?.LastOrDefault(m => m != null && m.IsClearBeforeModifier && m.IsChangeMaxLife);
            if (lifeSet != null) r["lifeSet"] = lifeSet.CalcMaxLife(0);
            r["ub"] = 10 - info.UnionBurstCount;
            r["sky"] = 10 - info.SkyboundArtCount;
            r["superSky"] = 15 - info.SuperSkyboundArtCount;
            if (info.TribeSkinInfo is { Count: > 0 }) r["tribeSkin"] = string.Join(",", c.Tribe.Select(t => ((int)t).ToString()));
            if (info.ClanSkinInfo is { Count: > 0 }) r["clanSkin"] = (int)c.Clan;
            r["chantCount"] = c.ChantCount;
            r["chantBase"] = c.BaseParameter.ChantCount;
            var lasting = Lasting(c);
            if (lasting != c.Cost) r["costLasting"] = lasting ?? -1;
            Attaches(c, info, r);
        }

        static readonly FieldInfo HeldBuffs = typeof(SkillBase).GetField("buffInfoContainer", BindingFlags.NonPublic | BindingFlags.Instance);

        // the price once lapsing changes (turn_end_stop and the like) are gone. It is null where a change cannot be told
        // apart, or where the price now says nothing about it: a fold clipped at 0, a half, or a lapsing set over one that stays
        static int? Lasting(BattleCardBase c)
        {
            var lapsing = new List<ICardCostModifier>();
            foreach (var b in c.BuffInfoList ?? new List<BuffInfo>())
            {
                if (!(b?.SkillFrom is Skill_cost_change s) || s.PreprocessList == null
                    || !s.PreprocessList.Any(p => p != null && p.GetType().Name.Contains("Stop"))) continue;
                if (!(HeldBuffs?.GetValue(s) is List<SkillBase.BuffInfoContainer> held)) return null;
                foreach (var h in held)
                    if (h != null && h._targetCard == c && h.CostModifier != null && !lapsing.Any(m => ReferenceEquals(m, h.CostModifier)))
                        lapsing.Add(h.CostModifier);
            }
            if (lapsing.Count == 0 || c.IsChoiceBraveSkillCard) return c.Cost;
            bool Lapses(ICardCostModifier m) => lapsing.Any(x => ReferenceEquals(x, m));
            var mods = c.CostModifierList.Where(m => m != null).ToList();
            var lasting = Math.Max(0, Fold(c.BaseParameter.Cost, mods.Where(m => !Lapses(m))));
            if (lasting == c.Cost) return lasting;
            if (Fold(c.BaseParameter.Cost, mods) < 0 || mods.Any(m => m is CostHalfModifier)) return null;
            for (var i = 0; i < mods.Count; i++)
                if (mods[i] is CostSetModifier && Lapses(mods[i]) && mods.Take(i).Any(m => !Lapses(m))) return null;
            return lasting;
        }

        // BattleCardBase.Cost without its clip at 0
        static int Fold(int cost, IEnumerable<ICardCostModifier> mods)
        {
            var list = mods.ToList();
            foreach (var m in list) if (!(m is CostHalfModifier)) cost = m.CalcCost(cost);
            foreach (var m in list) if (m is CostHalfModifier) cost = m.CalcCost(cost);
            return cost;
        }

        // in BuffInfo order, as the receiver puts a rebuilt buff at its place in the list and attaches in list order. An
        // attach with no BuffInfo keeps its place among the attaches, as in the client's RegisterUnapproved
        static void Attaches(BattleCardBase c, ISkillApplyInformation info, Dictionary<string, object> r)
        {
            var codes = new List<string>();
            var kinds = new System.Text.StringBuilder();
            var unknown = false;
            var creators = info.AttachedSkillsInfo?.CreatorSkillList ?? new List<SkillBase>();
            var buffs = c.BuffInfoList ?? new List<BuffInfo>();
            var listed = new bool[creators.Count];
            var buffed = new bool[creators.Count];
            var creatorOf = new int[buffs.Count];
            for (var b = 0; b < buffs.Count; b++)
            {
                creatorOf[b] = -1;
                if (!(buffs[b]?.SkillFrom is Skill_attach_skill from)) continue;
                for (var k = 0; k < creators.Count; k++)
                    if (!buffed[k] && ReferenceEquals(creators[k], from)) { buffed[k] = true; creatorOf[b] = k; break; }
            }
            void Attach(int k)
            {
                listed[k] = true;
                var creator = creators[k];
                if (IsSelfAttach(c, creator)) { codes.Add(NetworkBattleGenericTool.MakeLogCode(creator)); kinds.Append('a'); return; }
                var n = NetworkBattleGenericTool.GetPublishSkillCount(creator);
                if (n >= 0) { codes.Add(n.ToString()); kinds.Append('a'); }
                else unknown = true;
            }
            var next = 0;
            for (var b = 0; b < buffs.Count; b++)
            {
                if (creatorOf[b] is var k && k >= 0)
                {
                    for (; next < k; next++) if (!listed[next] && !buffed[next]) Attach(next);
                    if (!listed[k]) Attach(k);
                    continue;
                }
                var from = buffs[b]?.SkillFrom;
                if (!(from is Skill_powerup || from is Skill_power_down || from is Skill_change_affiliation || from is Skill_attack_by_life)) continue;
                var n = NetworkBattleGenericTool.GetPublishSkillCount(from);
                if (n >= 0) { codes.Add(n.ToString()); kinds.Append('f'); }
                else if (from.SkillPrm?.ownerCard != c) unknown = true;
                // Its stats go out as numbers either way, and of these only the when_draw kind reaches the wire
                else if (RidesAsCode(c, from, turnEnd: false)) { codes.Add(NetworkBattleGenericTool.MakeLogCode(from)); kinds.Append('f'); }
                else if (from is Skill_powerup && RebuiltFromCode(from)) { codes.Add(NetworkBattleGenericTool.MakeLogCode(from)); kinds.Append('s'); }
            }
            for (var k = 0; k < creators.Count; k++) if (!listed[k]) Attach(k);
            if (codes.Count > 0)
            {
                r["attachAll"] = string.Join(",", codes);
                r["attachKinds"] = kinds.ToString();
            }
            if (unknown) r["attachUnknown"] = 1;
        }

        static bool IsSelfAttach(BattleCardBase c, SkillBase s) => s is Skill_attach_skill && RidesAsCode(c, s, turnEnd: true);

        // the powerup timings ReplaceBuffInfoList rebuilds from a cardId|skill|isEvol code
        static bool RebuiltFromCode(SkillBase s) =>
            s.OnWhenPlayOtherStart != 0 || s.OnWhenEvolveOtherStart != 0 || s.OnWhenEvolveSelfAndOtherStart != 0
            || s.OnWhenBanishOther != 0 || s.OnWhenSpellChargeStart != 0
            || (s.OnSelfTurnEndStart != 0 || s.OnWhenDraw != 0) && s.ApplyingTargetFilter is SkillTargetHandSelfFilter;

        // the hand self kinds ReplaceBuffInfoList rebuilds from the same code
        static bool RidesAsCode(BattleCardBase c, SkillBase s, bool turnEnd) =>
            s.SkillPrm?.ownerCard == c && s.ApplyingTargetFilter is SkillTargetHandSelfFilter
            && (s.OnWhenDraw != 0 || turnEnd && s.OnSelfTurnEndStart != 0);

        // what a hand card gave itself at its owner's turn end (実りの参謀・ムニャール). IsUnapprovedTarget sends only the
        // when_draw kind, so these reach the peer no other way. Their order is the fanfare order there
        static string SelfAttached(BattleCardBase c)
        {
            var codes = new List<string>();
            foreach (SkillBase s in c.Skills)
            {
                if (s == null || !s.IsAttachedSkill || !(s.GetAttachSkill is Skill_attach_skill src)) continue;
                if (src.SkillPrm.ownerCard != c || src.OnSelfTurnEndStart == 0 || !(src.ApplyingTargetFilter is SkillTargetHandSelfFilter)) continue;
                codes.Add(NetworkBattleGenericTool.MakeLogCode(src));
            }
            return string.Join(",", codes);
        }

        public string Consistency()
        {
            if (!Trusted) return "";
            var nc = new NetworkConsistency(Mgr);
            nc.SetupConsistency();
            var d = nc.GetConsistency();
            var keys = new string[6];
            var found = 0;
            for (int i = 0; i < 6; i++)
            {
                object v;
                if (!d.TryGetValue("key" + (i + 1), out v)) continue;
                keys[i] = Convert.ToString(v);
                found++;
            }
            // A partial fold would read as a drifted board
            return found == 6 ? string.Join("/", keys) : "";
        }

        // The properties differ between builds, so a missing one is a key the caller does not get rather than a throw
        static void Add(Dictionary<string, object> into, BattleCardBase c, string key, string prop)
        {
            var p = c.GetType().GetProperty(prop, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (p == null) return;
            try
            {
                var v = p.GetValue(c);
                if (v != null) into[key] = Convert.ToInt32(v);
            }
            catch { }
        }

        public string State()
        {
            var p = Mgr.BattlePlayer;
            var e = Mgr.BattleEnemy;
            return Side("P", p) + " | " + Side("E", e);
        }

        static string Side(string tag, BattlePlayerBase s)
            => tag + " life=" + s.Class.Life + " pp=" + s.Pp + " ep=" + s.CurrentEpCount
             + " hand=" + s.HandCardList.Count + " deck=" + s.DeckCardList.Count + " board=" + s.InPlayCards.Count();
    }
}
