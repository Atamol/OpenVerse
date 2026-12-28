using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using OpenVerse.Battle;
using OpenVerse.Common;
using OpenVerse.Engine;

namespace OpenVerse.Tests;

[Collection("Engine")]
public class TwinSourceTests
{
    const int Filler = 100111010;
    const string Room = "twin-source-room";
    const BindingFlags MF = BindingFlags.NonPublic | BindingFlags.Instance;

    static Session Seat(SessionManager sessions, string id, string viewer)
    {
        var s = (Session)RuntimeHelpers.GetUninitializedObject(typeof(Session));
        void Set(string prop, object val) => typeof(Session).GetField($"<{prop}>k__BackingField", MF)!.SetValue(s, val);
        Set("Id", id);
        Set("BattleId", Room);
        Set("ViewerId", viewer);
        Set("RemoteIp", "");
        Set("Redraws", new Dictionary<int, int>());
        sessions.Add(s);
        return s;
    }

    static string Play(int idx) =>
        $$$"""{"playIdx":{{{idx}}},"orderList":[{"move":{"idx":[{{{idx}}}],"isSelf":1,"from":10,"to":20}}],"type":30,"turnState":0}""";

    static List<string> Send(BattleHub hub, Session s, string json, string uri = "PlayActions") => Send(hub, s, json, uri, out _);

    static List<string> Send(BattleHub hub, Session s, string json, string uri, out JsonObject delivered)
    {
        var said = new StringWriter();
        var stdout = Console.Out;
        Console.SetOut(said);
        try
        {
            var body = JsonNode.Parse(json)!.AsObject();
            delivered = (JsonObject)typeof(BattleHub).GetMethod("PrepareForPeer", MF)!.Invoke(hub, [s, uri, body, body.DeepClone().AsObject()])!;
            ShadowBridge.For(Room)?.WaitIdle();
        }
        finally { Console.SetOut(stdout); }
        return said.ToString().Split('\n').Select(l => l.TrimEnd('\r')).ToList();
    }

    static List<string> Said(Action act)
    {
        var said = new StringWriter();
        var stdout = Console.Out;
        Console.SetOut(said);
        try { act(); }
        finally { Console.SetOut(stdout); }
        return said.ToString().Split('\n').Select(l => l.TrimEnd('\r')).ToList();
    }

    static void SetBoard(ShadowMirror board, string field, int value) =>
        typeof(ShadowMirror).GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(board, value);

    static List<int> HandOrder(ShadowMirror board)
    {
        Assert.True(board.TryBoard(out var text));
        var line = text.Split('\n').Select(l => l.Trim()).First(l => l.StartsWith("self.handOrder="));
        return line["self.handOrder=".Length..].Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToList();
    }

    static void Call(BattleHub hub, string method, params object[] args) =>
        typeof(BattleHub).GetMethod(method, MF)!.Invoke(hub, args);

    static void Stall(ShadowMirror board, int ms)
    {
        var post = typeof(ShadowMirror).GetMethod("Post", BindingFlags.NonPublic | BindingFlags.Instance)!;
        Assert.True((bool)post.Invoke(board, [(Action)(() => Thread.Sleep(ms))])!);
    }

    static void InRoom(Action<BattleHub, Session, Session, MirrorPair> body, int[]? ownerDeck = null, int[]? guestDeck = null,
                       bool inOrder = false)
    {
        if (Fixtures.CardMasterCsv() is not { } csv || Fixtures.DataDir() is not { } dir) return;
        var mode = typeof(RelaySource).GetField("HandSourced", BindingFlags.NonPublic | BindingFlags.Static)!;
        var wasMode = mode.GetValue(null);
        var wasRole = ShadowBridge.Role;
        var wasEnv = Environment.GetEnvironmentVariable("OPENVERSE_ENGINE_ROLE");
        Environment.SetEnvironmentVariable("OPENVERSE_ENGINE_ROLE", "AnswerBlanks");
        mode.SetValue(null, false);
        try
        {
            Assert.True(ShadowBridge.Init(csv), ShadowBridge.Failure);
            var sessions = new SessionManager();
            var store = new BattleDeckStore(Path.Combine(Path.GetTempPath(), $"ov-twin-source-{Guid.NewGuid():N}.db"));
            var hub = new BattleHub(sessions, store, BaseCardIdMap.Load(dir), CardCostMap.Load(dir));
            var owner = Seat(sessions, "owner", "1");
            var guest = Seat(sessions, "guest", "2");
            foreach (var (s, isOwner) in new[] { (owner, true), (guest, false) })
            {
                var deck = (isOwner ? ownerDeck : guestDeck) ?? Enumerable.Repeat(Filler, 40).ToArray();
                store.Set(new BattleDeck { RoomId = Room, IsOwner = isOwner, ClassId = 1, CharaId = 1, CardIds = deck });
                Call(hub, "PinSeat", s, isOwner);
                if (inOrder) ((System.Collections.IDictionary)typeof(BattleHub).GetField("_shuffled", MF)!.GetValue(hub)!)[s.Id] = deck;
            }
            Call(hub, "BeginShadow", owner, guest);
            if (ShadowBridge.For(Room) is not { } pair) return;
            Assert.True(pair.WaitIdle());
            if (!ClientImage.InUse) return;
            body(hub, owner, guest, pair);
        }
        finally
        {
            ShadowBridge.Release(Room);
            Environment.SetEnvironmentVariable("OPENVERSE_ENGINE_ROLE", wasEnv);
            ShadowBridge.Init(csv);
            typeof(ShadowBridge).GetProperty("Role")!.SetValue(null, wasRole);
            mode.SetValue(null, wasMode);
        }
    }

    [Fact]
    public void ThePlayIsStatedOffTheTwinUntilThatSideIsTurnedOff() => InRoom((hub, owner, _, _) =>
    {
        var first = Send(hub, owner, Play(1));
        Assert.Contains(first, l => l.StartsWith("[owner] source twin uri=PlayActions ") && l.EndsWith(" fellback=0"));

        Call(hub, "TwinOff", owner, "a test turned it off");
        var second = Send(hub, owner, Play(2));
        Assert.Contains(second, l => l.StartsWith("[owner] source hand-fallback uri=PlayActions ") && l.Contains("fellback=1"));
        Assert.DoesNotContain(second, l => l.Contains("source twin"));
    });

    [Fact]
    public void ACopyTheLedgerHasWrongIsNamedOffTheTwin() => InRoom((hub, owner, _, _) =>
    {
        Call(hub, "UpdateLedger", owner, Added("""{"idx":[50],"isSelf":1,"card":{"cardId":100111020}}"""));
        Call(hub, "UpdateLedger", owner, Added("""{"idx":[1],"isSelf":1,"card":{"baseIdx":50,"isPremium":0}}"""));
        var said = Send(hub, owner, Play(1), "PlayActions", out var delivered);
        Assert.Equal(Filler, (int)delivered["knownList"]![0]!["cardId"]!);
        Assert.Contains(said, l => l == $"[owner] idx=1 is {Filler} on the twin, the ledger had 100111020");
        Assert.Contains(said, l => l.StartsWith("[owner] source twin uri=PlayActions ") && l.EndsWith(" fellback=0"));
    });

    // The client knows what it added, so a twin that rolled another card there has drifted
    [Fact]
    public void ACardTheClientNamedIsNotRenamedOffTheTwin() => InRoom((hub, owner, _, _) =>
    {
        Call(hub, "UpdateLedger", owner, Added("""{"idx":[1],"isSelf":1,"card":{"cardId":100111020}}"""));
        var said = Send(hub, owner, Play(1), "PlayActions", out var delivered);
        Assert.Equal(100111020, (int)delivered["knownList"]![0]!["cardId"]!);
        Assert.DoesNotContain(said, l => l.Contains("on the twin, the ledger had"));
        Assert.Contains(said, l => l.StartsWith("[owner] source twin uri=PlayActions ") && l.EndsWith(" fellback=1"));
    });

    static JsonObject Added(string add) => new() { ["orderList"] = new JsonArray(new JsonObject { ["add"] = JsonNode.Parse(add) }) };

    [Fact]
    public void ARoomBothSidesLeftGivesItsMirrorBack() => InRoom((hub, owner, guest, _) =>
    {
        var sessions = (SessionManager)typeof(BattleHub).GetField("_sessions", MF)!.GetValue(hub)!;
        var before = ShadowBridge.Pool!.Rented;
        sessions.Remove(owner);
        hub.SessionGone(owner);
        Assert.Equal(before, ShadowBridge.Pool.Rented);
        sessions.Remove(guest);
        hub.SessionGone(guest);
        Assert.Equal(before - 1, ShadowBridge.Pool.Rented);
        // as when both leave while the pair is still booting
        Call(hub, "BeginShadow", owner, guest);
        Assert.Equal(before - 1, ShadowBridge.Pool.Rented);
    });

    [Fact]
    public void EndingABattleTwiceLeavesTheNextRoomAlone() => InRoom((hub, owner, _, pair) =>
    {
        Call(hub, "EndShadow", owner, 101);
        Assert.Same(pair, ShadowBridge.For("next-room"));
        try
        {
            var deck = Enumerable.Repeat(Filler, 40).ToArray();
            pair.Begin(7, aFirst: true, deck, deck, [1, 2, 3], [1, 2, 3], _ => { });
            Assert.True(pair.WaitIdle());
            Call(hub, "EndShadow", owner, 101);
            Assert.True(pair.WaitIdle());
            Assert.True(pair.A.Live);
        }
        finally { ShadowBridge.Release("next-room"); }
    });

    [Theory]
    [InlineData("dropped", "1 dropped jobs")]
    [InlineData("timeouts", "1 questions unanswered")]
    [InlineData("drift", "mirror drifted at TurnEnd")]
    public void EachHoleInTheCopyTurnsTheSideOffUntilTheMatchEnds(string cause, string said) => InRoom((hub, owner, guest, pair) =>
    {
        switch (cause)
        {
            case "dropped": SetBoard(pair.A, "<Dropped>k__BackingField", 1); break;
            case "timeouts": SetBoard(pair.A, "<Timeouts>k__BackingField", 1); break;
            case "drift":
                var code = JsonNode.Parse("""{"battleCode":{"key1":"x","key2":"x","key3":"x","key4":"x","key5":"x","key6":"x"}}""")!.AsObject();
                Assert.Contains(Said(() => Call(hub, "CheckMirror", owner, "TurnEnd", code)),
                                l => l.StartsWith("[owner] TWIN OFF: mirror drifted at TurnEnd"));
                break;
        }
        var off = Send(hub, owner, Play(1));
        if (cause != "drift") Assert.Contains(off, l => l.StartsWith("[owner] TWIN OFF: ") && l.Contains(said));
        Assert.Contains(off, l => l.StartsWith("[owner] source hand-fallback uri=PlayActions ") && l.Contains(said));
        Assert.DoesNotContain(Send(hub, guest, Play(1)), l => l.Contains("TWIN OFF") || l.Contains("hand-fallback"));
        Assert.Contains(Send(hub, owner, Play(2)), l => l.StartsWith("[owner] source hand-fallback uri=PlayActions "));

        Call(hub, "EndShadow", owner, 0);
        Call(hub, "BeginShadow", owner, guest);
        Assert.True(pair.WaitIdle());
        var next = Send(hub, owner, Play(1));
        Assert.DoesNotContain(next, l => l.Contains("TWIN OFF"));
        Assert.Contains(next, l => l.StartsWith("[owner] source twin uri=PlayActions ") && l.EndsWith(" fellback=0"));
    });

    [Fact]
    public void ASnapshotThatTimesOutLeavesTheMessageToTheHandPath() => InRoom((hub, owner, _, pair) =>
    {
        Stall(pair.A, ShadowMirror.AnswerBudgetMs + 1500);

        var late = Send(hub, owner, Play(1));
        Assert.Contains(late, l => l == "[owner] TWIN OFF: snapshot of 1 cards unanswered");
        Assert.Contains(late, l => l.StartsWith("[owner] source hand-fallback uri=PlayActions ") && l.EndsWith("(snapshot of 1 cards unanswered)"));
        Assert.DoesNotContain(late, l => l.Contains("source twin"));
        Assert.Contains(Send(hub, owner, Play(2)), l => l.StartsWith("[owner] source hand-fallback uri=PlayActions "));
    });

    [Fact]
    public void AValueOffATwinThatIsOffIsSaid() => InRoom((hub, owner, _, _) =>
    {
        var ledger = (Dictionary<int, int>)typeof(BattleHub).GetMethod("LedgerFor", MF)!.Invoke(hub, [owner])!;
        ledger.Remove(1);
        ledger.Remove(2);
        Assert.DoesNotContain(Send(hub, owner, Play(1)), l => l.Contains("drifted twin"));

        Call(hub, "TwinOff", owner, "a test turned it off");
        Assert.Contains(Send(hub, owner, Play(2)), l => l == $"[owner] drifted twin gave cardId idx=2: {Filler}");
    });

    // The twin draws at the Judge, before its client sends the TurnStart, so the TurnStart is read off the earlier board
    [Fact]
    public void ATurnStartIsReadOffTheBoardFromBeforeTheTurn() => InRoom((hub, _, guest, pair) =>
    {
        void Observe(string uri, string json) => pair.Observe(uri, JsonNode.Parse(json)!.AsObject(), fromA: true, _ => { });
        Observe("TurnEndActions", """{"orderList":[{"trigger":{"isSelf":1,"maxAtk":0}}],"turnState":0}""");
        Observe("TurnEnd", """{"type":0,"cemetery":[0,0],"turnState":0}""");
        Assert.True(pair.WaitIdle());
        var before = HandOrder(pair.B);
        pair.ObserveJudge(takerIsA: false, JsonNode.Parse("""{"turnState":0}""")!.AsObject(), _ => { });
        Assert.True(pair.WaitIdle());
        var drawn = HandOrder(pair.B).Except(before).ToList();
        Assert.NotEmpty(drawn);
        var d = drawn[^1];

        var said = Send(hub, guest, $$$"""{"orderList":[{"openMyCards":{"idx":[{{{d}}}]}}],"turnState":0}""", "TurnStart", out var sent);
        var entry = sent["knownList"]!.AsArray().Single(e => (int)e!["idx"]! == d)!.AsObject();
        Assert.Equal(0, (int)entry["from"]!);
        Assert.Contains(said, l => l.StartsWith("[guest] source twin uri=TurnStart ") && l.EndsWith(" fellback=0"));
    });

    [Fact]
    public void AFirstTurnStartWaitsForItsBoardToBeBuilt() => InRoom((hub, owner, guest, pair) =>
    {
        pair.End((_, _, _) => { });
        Assert.True(pair.WaitIdle());
        Stall(pair.A, 1_000);
        Call(hub, "BeginShadow", owner, guest);
        Assert.False(pair.A.Live);
        var body = JsonNode.Parse("""{"orderList":[{"move":{"idx":[4],"isSelf":1,"from":0,"to":10,"is_open":[0]}}],"turnState":0}""")!.AsObject();
        var ctx = (RelaySource.Ctx)typeof(BattleHub).GetMethod("Snapshot", MF)!.Invoke(hub, [owner, "TurnStart", body])!;
        Assert.True(pair.A.Live);
        Assert.NotEqual("board not live", ctx.Why);
    });

    [Fact]
    public void AFailedReplayDoesNotHoldTheTwinOffInTheNextMatch() => InRoom((hub, owner, guest, pair) =>
    {
        Send(hub, owner, Play(99));
        var off = Send(hub, owner, Play(1));
        Assert.Contains(off, l => l.StartsWith("[owner] TWIN OFF: ") && l.Contains("1 of its client's messages not played out"));

        Call(hub, "EndShadow", owner, 0);
        Call(hub, "BeginShadow", owner, guest);
        Assert.Same(pair, ShadowBridge.For(Room));
        Assert.True(pair.WaitIdle());

        var next = Send(hub, owner, Play(1));
        Assert.DoesNotContain(next, l => l.Contains("TWIN OFF"));
        Assert.Contains(next, l => l.StartsWith("[owner] source twin uri=PlayActions ") && l.EndsWith(" fellback=0"));
    });

    const int WhenDrawn = 131641010;   // drawn with ten or fewer left in the deck: shows itself and takes +4/+4
    const int Counter = 105331010;     // counts the neutral cards in hand, a number only the engine gives

    const string CountedPlay = """{"playIdx":1,"orderList":[{"move":{"idx":[1],"isSelf":1,"from":10,"to":20}},{"skillConditionCheck":{"idx":1,"skillIdx":1,"skillCount":19,"type":"count","target":[{"clan":[0],"state":10}],"isPreprocess":1}}],"type":30,"turnState":0}""";

    static readonly FieldInfo Mode = typeof(RelaySource).GetField("HandSourced", BindingFlags.NonPublic | BindingFlags.Static)!;

    static int[] Deck(int id, int n = 40) => Enumerable.Repeat(id, n).ToArray();

    // Thirteen cards leave ten in the deck after the opening hand, few enough for WhenDrawn
    static int GuestDraws(MirrorPair pair)
    {
        void Observe(string uri, string json) => pair.Observe(uri, JsonNode.Parse(json)!.AsObject(), fromA: true, _ => { });
        Observe("TurnEndActions", """{"orderList":[{"trigger":{"isSelf":1,"maxAtk":0}}],"turnState":0}""");
        Observe("TurnEnd", """{"type":0,"cemetery":[0,0],"turnState":0}""");
        Assert.True(pair.WaitIdle());
        var before = HandOrder(pair.B);
        pair.ObserveJudge(takerIsA: false, JsonNode.Parse("""{"turnState":0}""")!.AsObject(), _ => { });
        Assert.True(pair.WaitIdle());
        return HandOrder(pair.B).Except(before).Last();
    }

    static string Drawn(int d) =>
        $$$"""{"orderList":[{"move":{"idx":[{{{d}}}],"isSelf":1,"from":0,"to":10,"is_open":[0]}}],"turnState":0}""";

    static JsonObject Named(JsonObject sent, int idx) =>
        sent["knownList"]!.AsArray().Single(e => (int)e!["idx"]! == idx && e["cardId"] is not null)!.AsObject();

    // The peer runs the when_draw itself on the TurnStart, so a stated buff goes on twice. Hand mode still states it
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AWhenDrawnBuffIsLeftToThePeer(bool hand) => InRoom((hub, _, guest, pair) =>
    {
        var d = GuestDraws(pair);
        Assert.True(pair.B.TryProject(true, d, out var now));
        Assert.Equal((WhenDrawn, 5, 5), ((int)now["cardId"]!, (int)now["atk"]!, (int)now["life"]!));
        if (hand) Mode.SetValue(null, true);

        var said = Send(hub, guest, Drawn(d), "TurnStart", out var sent);
        var e = Named(sent, d);
        if (hand)
        {
            Assert.Equal((4, 4), ((int)e["addAtk"]!, (int)e["addLife"]!));
            return;
        }
        Assert.False(e.ContainsKey("addAtk"));
        Assert.False(e.ContainsKey("addLife"));
        Assert.Contains(said, l => l.StartsWith("[guest] source twin uri=TurnStart ") && l.EndsWith(" fellback=0"));
    }, guestDeck: Deck(WhenDrawn, 13));

    [Fact]
    public void WithNoBoardFromBeforeTheTurnTheBoardAfterTheJudgeIsNotRead() => InRoom((hub, _, guest, pair) =>
    {
        var d = GuestDraws(pair);
        var field = typeof(ShadowMirror).GetField("_projectBeforeTurn", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var was = field.GetValue(pair.B);
        field.SetValue(pair.B, null);
        try
        {
            var said = Send(hub, guest, Drawn(d), "TurnStart", out var sent);
            Assert.Contains(said, l => l.StartsWith("[guest] source hand-fallback uri=TurnStart ") && l.EndsWith("(no board from before the turn)"));
            Assert.DoesNotContain(said, l => l.Contains("TWIN OFF"));
            var e = Named(sent, d);
            Assert.False(e.ContainsKey("addAtk"));
            Assert.False(e.ContainsKey("addLife"));
        }
        finally { field.SetValue(pair.B, was); }
    }, guestDeck: Deck(WhenDrawn, 13));

    [Fact]
    public void ATimedOutSnapshotAsksTheBoardNothingMore() => InRoom((hub, _, guest, pair) =>
    {
        var d = GuestDraws(pair);
        Stall(pair.B, 2 * ShadowMirror.AnswerBudgetMs + 1500);

        var said = Send(hub, guest, Drawn(d), "TurnStart", out var sent);
        Assert.Contains(said, l => l == "[guest] TWIN OFF: snapshot of 1 cards unanswered");
        Assert.Single(said, l => l.Contains("TIMED OUT"));
        Assert.Equal(1, pair.B.Timeouts);
        var e = Named(sent, d);
        Assert.False(e.ContainsKey("addAtk"));
        Assert.False(e.ContainsKey("addLife"));
    }, guestDeck: Deck(WhenDrawn, 13));

    [Fact]
    public void ACardShownAfterATimedOutSnapshotGoesOutBare() => InRoom((hub, owner, _, pair) =>
    {
        Stall(pair.A, 2 * ShadowMirror.AnswerBudgetMs + 1500);

        var said = Send(hub, owner, """{"orderList":[{"openMyCards":{"idx":[3]}}],"turnState":0}""", "TurnEndActions", out var sent);
        Assert.Contains(said, l => l == "[owner] TWIN OFF: snapshot of 1 cards unanswered");
        Assert.Single(said, l => l.Contains("TIMED OUT"));
        Assert.Equal(1, pair.A.Timeouts);
        var e = Named(sent, 3);
        Assert.Equal(Filler, (int)e["cardId"]!);
        Assert.Empty(e.Select(kv => kv.Key).Except(["idx", "cardId", "isSelf", "is_open", "from"]));
    });

    // The peer drops a play with no name, bills one with no price wrong and skips a skill with no count, so all are still asked
    [Fact]
    public void APlayTheLedgerCannotNameIsNamedPricedAndCountedAfterATimedOutSnapshot() => InRoom((hub, owner, _, pair) =>
    {
        ((Dictionary<int, int>)typeof(BattleHub).GetMethod("LedgerFor", MF)!.Invoke(hub, [owner])!).Remove(1);
        Stall(pair.A, ShadowMirror.AnswerBudgetMs + 1500);

        var said = Send(hub, owner, CountedPlay, "PlayActions", out var sent);
        Assert.Contains(said, l => l == "[owner] TWIN OFF: snapshot of 1 cards unanswered");
        Assert.Single(said, l => l.Contains("TIMED OUT"));
        Assert.Equal(1, pair.A.Timeouts);
        Assert.Contains(said, l => l == $"[owner] play idx=1: engine named {Counter} (ledger had nothing)");
        Assert.DoesNotContain(said, l => l.Contains(" not asked: "));
        var e = Named(sent, 1);
        Assert.Equal(CardCostMap.Load(Fixtures.DataDir()!)[Counter].BaseCost, (int)e["cost"]!);
        Assert.Contains(sent["knownList"]!.AsArray(), x => (int)x!["idx"]! == 1 && x["count"] is not null);
    }, ownerDeck: Deck(Counter));

    [Fact]
    public void AStuckBoardCostsOneMoreBudgetAtMost() => InRoom((hub, owner, _, pair) =>
    {
        ((Dictionary<int, int>)typeof(BattleHub).GetMethod("LedgerFor", MF)!.Invoke(hub, [owner])!).Remove(1);
        Stall(pair.A, 3 * ShadowMirror.AnswerBudgetMs + 1500);

        var said = Send(hub, owner, CountedPlay, "PlayActions", out var sent);
        Assert.Equal(2, said.Count(l => l.Contains("TIMED OUT")));
        Assert.Equal(2, pair.A.Timeouts);
        Assert.Contains(said, l => l == "[owner] 1 counted conditions (idx 1) not asked: the one budget after the unanswered snapshot is spent");
        Assert.DoesNotContain(sent["knownList"] as JsonArray ?? [], x => x?["cardId"] is not null);
    }, ownerDeck: Deck(Counter));

    [Fact]
    public void AnOffSeatsTurnStartIsNotReadOffTheBoardAfterTheJudge() => InRoom((hub, _, guest, pair) =>
    {
        var d = GuestDraws(pair);
        Call(hub, "TwinOff", guest, "a test turned it off");

        var said = Send(hub, guest, Drawn(d), "TurnStart", out var sent);
        var e = Named(sent, d);
        Assert.False(e.ContainsKey("addAtk"));
        Assert.False(e.ContainsKey("addLife"));
        Assert.DoesNotContain(said, l => l.Contains("drifted twin"));
        Assert.Contains(said, l => l.StartsWith("[guest] source hand-fallback uri=TurnStart "));
    }, guestDeck: Deck(WhenDrawn, 13));

    const int Munyar = 121741020;   // 実りの参謀・ムニャール
    const int Orrery = 106733010;   // 星導の天球儀, a 1-cost amulet

    // Playing the amulet and ending the turn gives 実りの参謀・ムニャール its first fanfare in hand
    static void MunyarTakesAFanfare(MirrorPair pair)
    {
        void Observe(string uri, string json) => pair.Observe(uri, JsonNode.Parse(json)!.AsObject(), fromA: true, _ => { });
        Observe("TurnStart", """{"orderList":[{"playerParam":{"isSelf":1,"maxPP":1}},{"trigger":{"isSelf":1,"turnStartRestore":1}},{"trigger":{"isSelf":0,"turnDamageFromUnit":0}},{"move":{"idx":[4],"isSelf":1,"from":0,"to":10}}],"turnState":0}""");
        Observe("PlayActions", $$$"""{"playIdx":2,"orderList":[{"move":{"idx":[2],"isSelf":1,"from":10,"to":20}}],"type":30,"turnState":0,"knownList":[{"idx":2,"cardId":{{{Orrery}}},"isSelf":0,"is_open":1,"cost":1}]}""");
        Observe("TurnEndActions", """{"orderList":[{"trigger":{"isSelf":1,"turnEndRestore":[1,3,4]}},{"trigger":{"isSelf":1,"maxAtk":0}}],"turnState":0}""");
        Observe("TurnEnd", """{"type":0,"cemetery":[0,0],"turnState":0}""");
        Assert.True(pair.WaitIdle());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASelfAttachOffATwinThatIsOffIsSaid(bool hand)
    {
        var deck = Deck(Filler);
        deck[0] = Munyar;
        deck[1] = Orrery;
        InRoom((hub, owner, _, pair) =>
        {
            MunyarTakesAFanfare(pair);
            Assert.True(pair.A.TryProject(true, 1, out var held), "the owner's twin projected nothing");
            Assert.Equal("121741020|1|0", (string)held["attach"]!);

            if (hand) Mode.SetValue(null, true);
            Call(hub, "TwinOff", owner, "a test turned it off");
            var said = Send(hub, owner, Play(1), "PlayActions", out var sent);
            Assert.Equal("121741020|1|0", (string)Named(sent, 1)["attachTarget"]!);
            if (hand) Assert.DoesNotContain(said, l => l.Contains("drifted twin"));
            else Assert.Equal($"[owner] drifted twin gave self attach idx=1 card={Munyar}: 121741020|1|0",
                              Assert.Single(said.Where(l => l.Contains("drifted twin gave self attach"))));
        }, ownerDeck: deck, inOrder: true);
    }

    [Fact]
    public void ANameOffATwinThatIsOffIsSaidOnlyWhereItGoesOut() => InRoom((hub, owner, _, _) =>
    {
        var ledger = (Dictionary<int, int>)typeof(BattleHub).GetMethod("LedgerFor", MF)!.Invoke(hub, [owner])!;
        ledger.Remove(5);
        Call(hub, "TwinOff", owner, "a test turned it off");
        static string UList(string idxs) => $$$"""{"uList":[{"idxList":[{{{idxs}}}],"isSelf":1,"from":0,"to":20}],"turnState":0}""";

        var declined = Send(hub, owner, UList("5,77"));
        Assert.Contains(declined, l => l.StartsWith("[owner] NOT NAMED idx=5 "));
        Assert.DoesNotContain(declined, l => l.Contains("drifted twin"));
        Assert.Contains(Send(hub, owner, UList("5")), l => l == $"[owner] drifted twin gave cardId idx=5: {Filler}");
    });

    [Theory]
    [InlineData("cost advice", false)]
    [InlineData("cost advice", true)]
    [InlineData("project", false)]
    [InlineData("project", true)]
    [InlineData("hand buff", false)]
    [InlineData("hand buff", true)]
    [InlineData("condition answers", false)]
    [InlineData("condition answers", true)]
    public void EachValueOffATwinThatIsOffIsSaid(string path, bool hand)
    {
        var ownerDeck = path == "condition answers" ? Deck(Counter) : null;
        var guestDeck = path == "hand buff" ? Deck(WhenDrawn, 13) : null;
        InRoom((hub, owner, guest, pair) =>
        {
            var seat = owner;
            string json;
            string marker;
            Action<JsonObject, List<string>> wrote;
            switch (path)
            {
                case "cost advice":
                    json = Play(2);
                    marker = $"[owner] drifted twin gave cost idx=2 card={Filler}: 1";
                    wrote = (sent, _) => Assert.Equal(1, (int)Named(sent, 2)["cost"]!);
                    break;
                case "project":
                    json = Play(30);
                    marker = $"[owner] drifted twin gave cost idx=30 card={Filler}: 1";
                    wrote = (sent, said) =>
                    {
                        Assert.Equal(1, (int)Named(sent, 30)["cost"]!);
                        Assert.Contains(said, l => l == $"[owner] cost idx=30 card={Filler}: projected 1 off the engine's board");
                    };
                    break;
                case "hand buff":
                    // played, since an off seat reads nothing off a TurnStart
                    var d = GuestDraws(pair);
                    (seat, json) = (guest, Play(d));
                    marker = $"[guest] drifted twin gave hand buff idx={d} card={WhenDrawn}: atk +4, life +4";
                    wrote = (sent, _) => Assert.Equal((4, 4), ((int)Named(sent, d)["addAtk"]!, (int)Named(sent, d)["addLife"]!));
                    break;
                default:
                    json = CountedPlay;
                    marker = "[owner] drifted twin gave 1 condition answers (idx 1)";
                    wrote = (sent, _) => Assert.Contains(sent["knownList"]!.AsArray(), e => (int)e!["idx"]! == 1 && e["count"] is not null);
                    break;
            }
            if (hand) Mode.SetValue(null, true);
            Call(hub, "TwinOff", seat, "a test turned it off");
            var said = Send(hub, seat, json, "PlayActions", out var sent);
            wrote(sent, said);
            if (hand) Assert.DoesNotContain(said, l => l.Contains("drifted twin"));
            else Assert.Contains(said, l => l.StartsWith(marker));
        }, ownerDeck, guestDeck);
    }

    // A peer given no answer plays 無私の貴族 as a bare 9/7
    [Theory]
    [InlineData("twin", "twin answered 2, relay counted 0")]
    [InlineData("off", "relay answered 2")]
    [InlineData("hand", "relay answered 2")]
    public void TheNoblesDiscardIsAnsweredWhoeverSpeaks(string source, string by)
    {
        var deck = Deck(Filler);
        deck[0] = DiscardAnswerTests.Noble;
        deck[1] = DiscardAnswerTests.Frog;
        InRoom((hub, owner, _, pair) =>
        {
            pair.Observe("TurnStart", JsonNode.Parse("""{"orderList":[{"playerParam":{"isSelf":1,"maxPP":1}},{"trigger":{"isSelf":1,"turnStartRestore":1}},{"trigger":{"isSelf":0,"turnDamageFromUnit":0}},{"move":{"idx":[4],"isSelf":1,"from":0,"to":10}}],"turnState":0}""")!.AsObject(),
                         fromA: true, _ => { });
            Assert.True(pair.WaitIdle());
            if (source == "hand") Mode.SetValue(null, true);
            if (source == "off") Call(hub, "TwinOff", owner, "a test turned it off");
            var said = Send(hub, owner, DiscardAnswerTests.Play, "PlayActions", out var sent);
            var rows = (sent["knownList"] as JsonArray ?? []).OfType<JsonObject>().Where(e => e.ContainsKey("param")).ToList();
            Assert.Equal(new[] { 2, 2 }, rows.Select(r => (int)r["param"]!).ToArray());
            Assert.Contains(said, l => l.StartsWith($"[owner] PlayActions: {by}"));
            Assert.DoesNotContain(said, l => l.Contains("key=count:param"));
        }, ownerDeck: deck, inOrder: true);
    }

    [Theory]
    [InlineData(SavedTargetAnswerTests.Lord, 3, "1", "[5]", null)]
    [InlineData(SavedTargetAnswerTests.Legion, 2, "2", "[5]", null)]
    [InlineData(SavedTargetAnswerTests.Lord, 3, "1", "[5,6]", "hand 2 twin 1")]
    public void ACountOverSavedTargetsIsHeldAgainstTheRelaysOwn(int drawn, int skill, string tribe, string moved, string? apart)
    {
        var deck = Deck(drawn);
        deck[0] = SavedTargetAnswerTests.Auction;
        InRoom((hub, owner, _, pair) =>
        {
            pair.Observe("TurnStart", JsonNode.Parse(SavedTargetAnswerTests.TurnStart)!.AsObject(), fromA: true, _ => { });
            Assert.True(pair.WaitIdle());
            var said = Send(hub, owner, $$$"""{"playIdx":1,"orderList":[{"move":{"idx":[1],"isSelf":1,"from":10,"to":30}},{"move":{"idx":{{{moved}}},"isSelf":1,"from":0,"to":10,"skillTarget":["12430"]}},{"skillConditionCheck":{"idx":1,"skillIdx":{{{skill}}},"skillCount":{{{skill}}},"type":"count","target":[{"tribe":["{{{tribe}}}"],"skillTarget":"12430"}],"isPreprocess":1}}],"type":30,"turnState":0}""",
                            "PlayActions", out var sent);
            var row = Assert.Single(sent["knownList"]!.AsArray(), e => e!.AsObject().ContainsKey("count"))!;
            Assert.Equal((1, skill, skill, 1), ((int)row["idx"]!, (int)row["skillIdx"]!, (int)row["skillCount"]!, (int)row["count"]!));
            Assert.Contains(said, l => l.StartsWith("[owner] PlayActions: twin answered 1, relay counted 0"));
            var told = said.Where(l => l.Contains("key=count:count")).ToList();
            if (apart is null) Assert.Empty(told);
            else Assert.EndsWith(apart, Assert.Single(told));
        }, ownerDeck: deck, inOrder: true);
    }
}
