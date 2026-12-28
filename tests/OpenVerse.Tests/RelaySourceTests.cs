using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using OpenVerse.Battle;
using OpenVerse.Common;

namespace OpenVerse.Tests;

// The twin tests flip the same static mode, so this runs in their collection
[Collection("Engine")]
public class RelaySourceTests
{
    const int RedDragon = 900441100;   // 悲哀の赤竜, 5 cost 4/4
    const int Filler = 100111010;      // 1 cost 1/1

    const BindingFlags MF = BindingFlags.NonPublic | BindingFlags.Instance;

    static string? DataDir() => Fixtures.DataDir() is { } d && File.Exists(Path.Combine(d, "card_master_full.csv.gz")) ? d : null;

    static readonly FieldInfo Mode = typeof(RelaySource).GetField("HandSourced", BindingFlags.NonPublic | BindingFlags.Static)!;

    static IDisposable Sourced(bool hand)
    {
        var was = (bool)Mode.GetValue(null)!;
        Mode.SetValue(null, hand);
        return new Restore(() => Mode.SetValue(null, was));
    }

    sealed class Restore(Action undo) : IDisposable
    {
        public void Dispose() => undo();
    }

    sealed class Rig
    {
        public BattleHub Hub = null!;
        public Session A = null!;
        public readonly List<string> Said = new();

        public void Wire(params JsonObject[] alters)
        {
            var ol = new JsonArray();
            foreach (var a in alters) ol.Add(new JsonObject { ["alter"] = a });
            typeof(BattleHub).GetMethod("TrackHidden", MF)!.Invoke(Hub, [A, new JsonObject { ["orderList"] = ol }]);
        }

        public RelaySource.Ctx Source(params JsonObject[] projected)
        {
            var ctx = new RelaySource.Ctx(projected.ToDictionary(p => (int)p["idx"]!, p => p), Said.Add);
            ((ConcurrentDictionary<string, RelaySource.Ctx>)typeof(BattleHub).GetField("_source", MF)!.GetValue(Hub)!)[A.Id] = ctx;
            return ctx;
        }

        public JsonObject Play(int idx, JsonArray? orderList = null)
        {
            var body = new JsonObject { ["type"] = 30, ["playIdx"] = idx, ["orderList"] = orderList ?? new JsonArray() };
            typeof(BattleHub).GetMethod("InjectKnownCard", MF)!.Invoke(Hub, [A, "PlayActions", body]);
            return body;
        }
    }

    static Rig NewRig(string dir, params (int idx, int cardId)[] slots)
    {
        var sessions = new SessionManager();
        var hub = new BattleHub(sessions, new BattleDeckStore(Path.Combine(Path.GetTempPath(), $"ov-source-{Guid.NewGuid():N}.db")),
                                BaseCardIdMap.Load(dir), CardCostMap.Load(dir));
        var a = (Session)RuntimeHelpers.GetUninitializedObject(typeof(Session));
        void Set(string prop, object val) => typeof(Session).GetField($"<{prop}>k__BackingField", MF)!.SetValue(a, val);
        Set("Id", "sessA");
        Set("BattleId", "battle1");
        Set("ViewerId", "1001");
        Set("Redraws", new Dictionary<int, int>());
        sessions.Add(a);
        var deck = Enumerable.Repeat(Filler, 40).ToArray();
        foreach (var (idx, cardId) in slots) deck[idx - 1] = cardId;
        ((System.Collections.IDictionary)typeof(BattleHub).GetField("_shuffled", MF)!.GetValue(hub)!)[a.Id] = deck;
        return new Rig { Hub = hub, A = a };
    }

    static JsonObject Plain(int idx, int cardId, int cost, int atk, int life, int zone = 10) => new()
    {
        ["idx"] = idx, ["cardId"] = cardId, ["zone"] = zone, ["cost"] = cost, ["atk"] = atk, ["life"] = life, ["spellboost"] = 0,
        ["atkAll"] = atk, ["maxLife"] = life, ["ub"] = 0, ["sky"] = 0, ["superSky"] = 0, ["chantCount"] = 0, ["chantBase"] = 0,
    };

    static JsonObject Alter(int idx, string key, string value, string? attachTarget = null)
    {
        var a = new JsonObject { ["idx"] = new JsonArray(idx), ["isSelf"] = 1, ["type"] = "add", [key] = value };
        if (attachTarget is not null) a["attachTarget"] = attachTarget;
        return a;
    }

    static JsonObject Played(JsonObject body) => body["knownList"]![0]!.AsObject();

    // The wire never carries a card's own discount in hand
    [Fact]
    public void ASetAbovePrintedThenAnOwnDiscountGoesOutAtTheTwinsPrice()
    {
        if (DataDir() is not { } dir) return;
        using var mode = Sourced(hand: false);
        var r = NewRig(dir, (5, RedDragon));
        r.Wire(Alter(5, "cost", "s7"));
        var p = Plain(5, RedDragon, 6, 4, 4);
        var ctx = r.Source(p);

        var e = Played(r.Play(5));
        Assert.Equal(6, (int)e["cost"]!);
        Assert.Contains(r.Said, l => l == $"hand vs twin idx=5 card={RedDragon} key=cost: hand 7 twin 6");
        Assert.Equal((1, 1, 0), (ctx.Disagreed, ctx.Entries, ctx.FellBack));
    }

    [Fact]
    public void EveryAttachTheTwinHoldsGoesOutInItsOrder()
    {
        if (DataDir() is not { } dir) return;
        using var mode = Sourced(hand: false);
        var r = NewRig(dir, (5, Filler));
        r.Wire(Alter(5, "other", "x", attachTarget: "27"));
        var p = Plain(5, Filler, 1, 1, 1);
        p["attachAll"] = "27,27,31";
        p["attachKinds"] = "aaf";
        r.Source(p);

        Assert.Equal("27,27,31", (string)Played(r.Play(5))["attachTarget"]!);
        Assert.Contains(r.Said, l => l.EndsWith("key=attachTarget: hand 27 twin 27,27,31"));
    }

    // The receiver rebuilds in list order, so the twin's order goes out
    [Fact]
    public void AnAttachListGoesInTheTwinsOrder()
    {
        if (DataDir() is not { } dir) return;
        using var mode = Sourced(hand: false);
        var r = NewRig(dir, (5, Filler));
        r.Wire(Alter(5, "atk", "a+1", attachTarget: "32"), Alter(5, "other", "x", attachTarget: "33"));
        var p = Plain(5, Filler, 1, 2, 1);
        p["attachAll"] = "33,32";
        p["attachKinds"] = "af";
        r.Source(p);

        Assert.Equal("33,32", (string)Played(r.Play(5))["attachTarget"]!);
        Assert.DoesNotContain(r.Said, l => l.Contains("key=attachTarget"));
    }

    // Unlike an attach and a buff, two attaches in another order are a real difference
    [Fact]
    public void AttachesInAnotherOrderKeepTheTwinsOrder()
    {
        if (DataDir() is not { } dir) return;
        using var mode = Sourced(hand: false);
        var r = NewRig(dir, (5, Filler));
        r.Wire(Alter(5, "other", "x", attachTarget: "32"), Alter(5, "other", "x", attachTarget: "33"));
        var p = Plain(5, Filler, 1, 1, 1);
        p["attachAll"] = "33,32";
        p["attachKinds"] = "aa";
        r.Source(p);

        Assert.Equal("33,32", (string)Played(r.Play(5))["attachTarget"]!);
        Assert.Contains(r.Said, l => l.EndsWith("key=attachTarget: hand 32,33 twin 33,32"));
    }

    [Theory]
    [InlineData("""{"type":30,"playIdx":5}""", "5")]
    [InlineData("""{"type":21,"playIdx":5}""", "5")]
    [InlineData("""{"type":40,"playIdx":5}""", "5")]
    [InlineData("""{"type":10,"playIdx":5}""", "")]
    [InlineData("""{"type":30,"playIdx":0}""", "")]
    [InlineData("""{"oppoTargetList":[{"isSelf":1,"targetIdx":7},{"isSelf":0,"targetIdx":8},{"targetIdx":9}]}""", "7")]
    [InlineData("""{"orderList":[{"fusion":{"ingredients":[3,4]}},{"fusion":{"isSelf":0,"ingredients":[6]}}]}""", "3,4")]
    [InlineData("""{"orderList":[{"move":{"idx":[9],"isSelf":1,"from":10,"to":30}},{"move":{"idxList":[10],"from":0,"to":40}}]}""", "9,10")]
    [InlineData("""{"orderList":[{"move":{"idx":[11],"from":10,"to":20}},{"move":{"idx":[12],"from":30,"to":70}},{"move":{"idx":[13],"from":20,"to":90}}]}""", "11,12,13")]
    [InlineData("""{"orderList":[{"move":{"idx":[14],"from":0,"to":10}},{"move":{"idx":[15],"from":10,"to":0}},{"move":{"idx":[16],"isSelf":0,"from":10,"to":30}}]}""", "")]
    [InlineData("""{"orderList":[{"move":{"idx":[17,18,19],"from":0,"to":10,"is_open":[1,2,5]}}]}""", "18,19")]
    [InlineData("""{"orderList":[{"move":{"idx":[20,21],"from":10,"to":0,"is_open":[0]}},{"move":{"idx":[22],"from":30,"to":10,"is_open":[0]}}]}""", "20")]
    [InlineData("""{"orderList":[{"openMyCards":{"idx":[23,24]}},{"openMyCards":{"idx":[0]}}]}""", "23,24")]
    [InlineData("""{"uList":[{"idxList":[25],"from":0},{"idx":26,"from":10},{"idxList":[27],"from":20},{"idxList":[28],"from":0,"isSelf":0}]}""", "25,26")]
    [InlineData("""{"type":30,"playIdx":5,"orderList":[{"move":{"idx":[5],"from":10,"to":20}},{"openMyCards":{"idx":[6,5]}}],"uList":[{"idxList":[6,7],"from":10}]}""", "5,6,7")]
    public void GatherNamesTheActorsOwnCardsEachMessageShapeCanState(string body, string want) =>
        Assert.Equal(want, string.Join(",", RelaySource.Gather(JsonNode.Parse(body)!.AsObject())));

    [Fact]
    public void WithNoSnapshotTheEntryIsTheHandPaths()
    {
        if (DataDir() is not { } dir) return;
        string Body(bool hand)
        {
            using var mode = Sourced(hand);
            var r = NewRig(dir, (5, RedDragon));
            r.Wire(Alter(5, "cost", "s7"), Alter(5, "atk", "a+2", attachTarget: "40"));
            return r.Play(5).ToJsonString();
        }
        Assert.Equal(Body(hand: true), Body(hand: false));
    }

    [Fact]
    public void HandModeIgnoresASnapshot()
    {
        if (DataDir() is not { } dir) return;
        string Body(bool withSource)
        {
            using var mode = Sourced(hand: true);
            var r = NewRig(dir, (5, RedDragon));
            r.Wire(Alter(5, "cost", "s7"));
            if (withSource) r.Source(Plain(5, RedDragon, 6, 9, 9));
            return r.Play(5).ToJsonString();
        }
        Assert.Equal(Body(withSource: false), Body(withSource: true));
    }

    [Fact]
    public void ADifferentCardAtTheIndexFallsBack()
    {
        if (DataDir() is not { } dir) return;
        using var mode = Sourced(hand: false);
        string handBody;
        using (Sourced(hand: true))
        {
            var h = NewRig(dir, (5, RedDragon));
            h.Wire(Alter(5, "cost", "s7"));
            handBody = h.Play(5).ToJsonString();
        }
        var r = NewRig(dir, (5, RedDragon));
        r.Wire(Alter(5, "cost", "s7"));
        var ctx = r.Source(Plain(5, Filler, 6, 1, 1));

        Assert.Equal(handBody, r.Play(5).ToJsonString());
        Assert.Equal((1, 1), (ctx.Entries, ctx.FellBack));
        ctx.Report("PlayActions");
        Assert.Contains(r.Said, l => l.StartsWith("source twin uri=PlayActions") && l.EndsWith("fellback=1"));
    }

    [Fact]
    public void ACardBornInTheMessageOrLastSeenFaceUpIsNoFallback()
    {
        var said = new List<string>();
        var pre = new Dictionary<int, JsonObject>
        {
            [12] = JsonNode.Parse("""{"cardId":113131010,"zone":20}""")!.AsObject(),
            [7] = JsonNode.Parse("""{"cardId":111,"zone":10}""")!.AsObject(),
            [9] = JsonNode.Parse("""{"cardId":222,"zone":30}""")!.AsObject(),
        };
        var body = JsonNode.Parse("""
            {"orderList":[{"add":{"idx":[45],"isSelf":1,"card":{"cardId":110631020}}},{"add":{"idx":[47],"isSelf":0,"card":{"cardId":1}}}]}
            """)!.AsObject();
        Assert.Equal(new[] { 45 }, RelaySource.Added(body).ToArray());
        var ctx = new RelaySource.Ctx(pre, said.Add, born: RelaySource.Added(body));
        Assert.Null(ctx.Twin(45, 110631020));
        Assert.Null(ctx.Twin(12, 113131010));
        Assert.Null(ctx.Twin(46, 110631020));
        Assert.Null(ctx.Twin(12, 999));
        Assert.NotNull(ctx.Twin(7, 111));
        // The receiver rebuilds a card out of its cemetery off knownList, so this one is a real fallback
        Assert.Null(ctx.Twin(9, 222));
        Assert.Equal((6, 1, 1, 3), (ctx.Entries, ctx.Born, ctx.Seen, ctx.FellBack));
        ctx.Report("TurnStart");
        Assert.Equal("source twin uri=TurnStart compared=0 disagreed=0 handOnly=0 twinOnly=0 fellback=3 born=1 seen=1", Assert.Single(said));

        var off = new RelaySource.Ctx(null, said.Add, "board not live", born: RelaySource.Added(body));
        Assert.Null(off.Twin(45, 110631020));
        Assert.Equal((0, 0, 1), (off.Born, off.Seen, off.FellBack));
    }

    [Fact]
    public void AnUnreadableAttachListLeavesOnlyThatKeyToTheHandPath()
    {
        if (DataDir() is not { } dir) return;
        using var mode = Sourced(hand: false);
        var r = NewRig(dir, (5, RedDragon));
        r.Wire(Alter(5, "other", "x", attachTarget: "27"));
        var p = Plain(5, RedDragon, 4, 4, 4);
        p["attachAll"] = "99";
        p["attachKinds"] = "a";
        p["attachUnknown"] = 1;
        r.Source(p);

        var e = Played(r.Play(5));
        Assert.Equal("27", (string)e["attachTarget"]!);
        Assert.Equal(4, (int)e["cost"]!);
        Assert.DoesNotContain(r.Said, l => l.StartsWith("hand vs twin") && l.Contains("key=attachTarget"));
        Assert.Contains(r.Said, l => l == $"hand stands in idx=5 card={RedDragon} key=attachTarget: 27");
    }

    // ReplaceReceivedCard puts a set modifier on, then an add over it
    [Fact]
    public void StatsGoOutAsASetAndAnAddOverIt()
    {
        if (DataDir() is not { } dir) return;
        using var mode = Sourced(hand: false);
        var r = NewRig(dir, (5, RedDragon));
        var p = Plain(5, RedDragon, 5, 4, 4);
        p["atkSet"] = 3;
        p["atkAll"] = 5;
        p["maxLife"] = 7;
        r.Source(p);

        var e = Played(r.Play(5));
        Assert.Equal(3, (int)e["setAtk"]!);
        Assert.Equal(2, (int)e["addAtk"]!);
        Assert.False(e.ContainsKey("setLife"));
        Assert.Equal(3, (int)e["addLife"]!);
        Assert.Equal(5, (int)e["cost"]!);
        Assert.Contains(r.Said, l => l.EndsWith("key=addAtk: hand - twin 2"));
    }

    [Fact]
    public void TribeAndClanOnlyWhenTheCardWasGivenThem()
    {
        if (DataDir() is not { } dir) return;
        using var mode = Sourced(hand: false);
        var r = NewRig(dir, (5, RedDragon), (6, RedDragon));
        var plain = Plain(5, RedDragon, 5, 4, 4);
        var skinned = Plain(6, RedDragon, 5, 4, 4);
        skinned["tribeSkin"] = "3,5";
        skinned["clanSkin"] = 2;
        r.Source(plain, skinned);

        var e5 = Played(r.Play(5));
        Assert.False(e5.ContainsKey("tribe"));
        Assert.False(e5.ContainsKey("clan"));
        var e6 = Played(r.Play(6));
        Assert.Equal("3,5", (string)e6["tribe"]!);
        Assert.Equal(2, (int)e6["clan"]!);
    }

    static JsonObject Move(int idx, int from, int to) =>
        new() { ["move"] = new JsonObject { ["idx"] = new JsonArray(idx), ["isSelf"] = 1, ["from"] = from, ["to"] = to } };

    static JsonObject Entry(JsonObject body, int idx) => body["knownList"]!.AsArray().Single(x => (int)x!["idx"]! == idx)!.AsObject();

    // A price the wire did not carry would show what a hidden source did. A card that goes to the board is priced afresh
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AMovedCardsPriceGoesOnlyWhereTheWireCarriedIt(bool wired)
    {
        if (DataDir() is not { } dir) return;
        using var mode = Sourced(hand: false);
        var r = NewRig(dir, (5, Filler), (9, Charger), (10, Charger), (11, Charger));
        if (wired) r.Wire(Alter(9, "cost", "s3"), Alter(10, "cost", "s3"), Alter(11, "cost", "s3"));
        var buried = Plain(9, Charger, 3, 1, 3);
        buried["sky"] = 2;
        buried["superSky"] = 2;
        var ctx = r.Source(Plain(5, Filler, 1, 1, 1), buried, Plain(10, Charger, 3, 1, 3), Plain(11, Charger, 3, 1, 3));

        var body = r.Play(5, new JsonArray { Move(5, 10, 20), Move(9, 10, 30), Move(10, 0, 40), Move(11, 10, 20) });
        Assert.Equal(1, (int)Played(body)["cost"]!);
        var moved = Entry(body, 9);
        Assert.Equal(2, (int)moved["skyboundArt"]!);
        foreach (var gone in new[] { moved, Entry(body, 10) })
            if (wired) Assert.Equal(3, (int)gone["cost"]!);
            else Assert.False(gone.ContainsKey("cost"));
        Assert.False(Entry(body, 11).ContainsKey("cost"));
        if (!wired) Assert.Contains(r.Said, l => l == $"cost idx=9 card={Charger}: twin 3, printed 5, wire 5: not stated");
        Assert.Equal(0, ctx.Disagreed);
    }

    // An until-end-of-turn price lapses in the owner's cemetery, but the receiver keeps whatever it was told
    [Theory]
    [InlineData(5, null)]
    [InlineData(4, 4)]
    [InlineData(-1, null)]
    public void APriceIsStatedAsItWillBeOnceAChangeLapses(int lasting, int? stated)
    {
        if (DataDir() is not { } dir) return;
        using var mode = Sourced(hand: false);
        var r = NewRig(dir, (5, Filler), (9, Charger));
        r.Wire(Alter(9, "cost", "s0"));
        var drawn = Plain(9, Charger, 0, 1, 3);
        drawn["costLasting"] = lasting;
        var ctx = r.Source(Plain(5, Filler, 1, 1, 1), drawn);

        var body = r.Play(5, new JsonArray { Move(5, 10, 20), Move(9, 10, 30) });
        Assert.Equal(stated, AsInt(Entry(body, 9)["cost"]));
        Assert.Contains(r.Said, l => l == $"cost idx=9 card={Charger}: twin 0, printed 5, lasting {(lasting < 0 ? "?" : lasting)}: "
                                          + (stated is int v ? $"stated {v}" : "not stated"));
        Assert.Equal(0, ctx.Disagreed);
    }

    // A printed price is left off the message, but the receiver holds it all the same
    [Theory]
    [InlineData(5, 5)]
    [InlineData(4, 4)]
    [InlineData(-1, null)]
    public void ThePeerCheckHearsTheLastingPrice(int lasting, int? held)
    {
        if (DataDir() is not { } dir) return;
        using var mode = Sourced(hand: false);
        var r = NewRig(dir, (5, Filler), (9, Charger));
        var tally = new PeerTally(r.A.Id, "sessB");
        ((ConcurrentDictionary<string, PeerTally>)typeof(BattleHub).GetField("_peer", MF)!.GetValue(r.Hub)!)[r.A.BattleId] = tally;
        r.Wire(Alter(9, "cost", "s0"));
        var drawn = Plain(9, Charger, 0, 1, 3);
        drawn["costLasting"] = lasting;
        r.Source(Plain(5, Filler, 1, 1, 1), drawn);

        tally.Learn(r.A.Id, r.Play(5, new JsonArray { Move(5, 10, 20), Move(9, 10, 30) }));
        var facts = (PeerCheck.Facts)typeof(PeerTally).GetField("_factsA", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(tally)!;
        Assert.Equal(new PeerCheck.Naming(Charger, held, held is null ? null : 0, 1), facts.Named[9]);
    }

    static int? AsInt(JsonNode? n) => n is JsonValue v && v.TryGetValue<int>(out var i) ? i : null;

    const int Charger = 124311020;    // 5 cost, a point cheaper per spellboost

    static JsonObject Targeting(int play, int target) => new()
    {
        ["type"] = 31, ["playIdx"] = play, ["orderList"] = new JsonArray(),
        ["oppoTargetList"] = new JsonArray(new JsonObject { ["targetIdx"] = target, ["isSelf"] = 1 }),
    };

    static JsonObject Charged(int idx, int cost)
    {
        var t = Plain(idx, Charger, cost, 1, 3);
        t["spellboost"] = 3;
        t["maxLife"] = 5;
        t["attachAll"] = "15";
        t["attachKinds"] = "f";
        return t;
    }

    // The peer looks the target up and rebuilds it, so a bare name leaves it uncharged at its printed price
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AHandTargetGoesOutAsTheTwinHoldsIt(bool hand)
    {
        if (DataDir() is not { } dir) return;
        using var mode = Sourced(hand);
        var r = NewRig(dir, (5, Filler), (9, Charger));
        r.Wire(Alter(9, "spellboost", "a1"), Alter(9, "spellboost", "a1"), Alter(9, "spellboost", "a1"));
        var ctx = r.Source(Plain(5, Filler, 1, 1, 1), Charged(9, 2));

        var body = Targeting(5, 9);
        typeof(BattleHub).GetMethod("InjectKnownCard", MF)!.Invoke(r.Hub, [r.A, "PlayActions", body]);
        var e = Entry(body, 9);
        if (hand)
        {
            Assert.Equal($$"""{"idx":9,"cardId":{{Charger}},"isSelf":0,"is_open":1}""", e.ToJsonString());
            return;
        }
        Assert.Equal((3, 2, "15", 2), ((int)e["spellboost"]!, (int)e["addLife"]!, (string)e["attachTarget"]!, (int)e["cost"]!));
        Assert.Equal(0, ctx.Disagreed);
    }

    [Fact]
    public void AHandTargetsPriceTheWireDidNotCarryIsNotStated()
    {
        if (DataDir() is not { } dir) return;
        using var mode = Sourced(hand: false);
        var r = NewRig(dir, (5, Filler), (9, Charger));
        r.Wire(Alter(9, "spellboost", "a1"), Alter(9, "spellboost", "a1"), Alter(9, "spellboost", "a1"));
        r.Source(Plain(5, Filler, 1, 1, 1), Charged(9, 1));

        var body = Targeting(5, 9);
        typeof(BattleHub).GetMethod("InjectKnownCard", MF)!.Invoke(r.Hub, [r.A, "PlayActions", body]);
        var e = Entry(body, 9);
        Assert.False(e.ContainsKey("cost"));
        Assert.Equal(3, (int)e["spellboost"]!);
        Assert.Contains(r.Said, l => l == $"cost idx=9 card={Charger}: twin 1, printed 5, wire 2: not stated");
    }

    // A target on the board is looked up there and never rebuilt, so it needs nothing
    [Fact]
    public void ATargetOnTheBoardGoesOutBare()
    {
        if (DataDir() is not { } dir) return;
        using var mode = Sourced(hand: false);
        var r = NewRig(dir, (5, Filler), (9, Charger));
        var ctx = r.Source(Plain(5, Filler, 1, 1, 1), Plain(9, Charger, 5, 1, 3, zone: 20));

        var body = Targeting(5, 9);
        typeof(BattleHub).GetMethod("InjectKnownCard", MF)!.Invoke(r.Hub, [r.A, "PlayActions", body]);
        Assert.Equal($$"""{"idx":9,"cardId":{{Charger}},"isSelf":0,"is_open":1}""", Entry(body, 9).ToJsonString());
        Assert.Equal((1, 0), (ctx.Entries, ctx.FellBack));
    }

    // The receiver rebuilds a card it is shown again, so a bare name would lose the 8 it had worked out
    [Fact]
    public void ACardShownAgainKeepsThePriceTheWireGaveIt()
    {
        if (DataDir() is not { } dir) return;
        using var mode = Sourced(hand: false);
        var r = NewRig(dir, (9, RedDragon));
        r.Wire(Alter(9, "cost", "s8"));
        r.Source(Plain(9, RedDragon, 8, 4, 4));

        var body = JsonNode.Parse("""{"orderList":[{"openMyCards":{"idx":[9]}}]}""")!.AsObject();
        typeof(BattleHub).GetMethod("AddOpenMyCards", MF)!.Invoke(r.Hub, [r.A, body, null]);
        Assert.Equal($$"""{"idx":9,"cardId":{{RedDragon}},"isSelf":0,"is_open":1,"from":10,"cost":8}""", Entry(body, 9).ToJsonString());
    }

    static void Summoned(Rig r, JsonObject body) =>
        typeof(BattleHub).GetMethod("InjectSummonedCardIds", MF, [typeof(Session), typeof(JsonObject)])!.Invoke(r.Hub, [r.A, body]);

    static JsonObject Row(JsonObject body, int i = 0) => body["uList"]![i]!.AsObject();

    // The receiver rebuilds a uList card after its knownList row, so what the row leaves out is lost
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARowTheClientNamedGetsWhatTheTwinHoldsAndKeepsWhatItSaid(bool hand)
    {
        if (DataDir() is not { } dir) return;
        using var mode = Sourced(hand);
        var r = NewRig(dir, (6, Charger));
        r.Wire(Alter(6, "spellboost", "a1"), Alter(6, "spellboost", "a1"), Alter(6, "spellboost", "a1"));
        var t = Charged(6, 2);
        t["clanSkin"] = 2;
        var ctx = r.Source(t);
        var json = $$"""{"uList":[{"cardId":{{Charger}},"clan":4,"idxList":[6],"from":10,"to":30,"isSelf":1,"skill":"6|-1|0"}]}""";
        var body = JsonNode.Parse(json)!.AsObject();

        Summoned(r, body);
        if (hand)
        {
            Assert.Equal(json, body.ToJsonString());
            return;
        }
        var row = Row(body);
        Assert.Equal((Charger, 4, 2, 3, 2, "15"), ((int)row["cardId"]!, (int)row["clan"]!, (int)row["cost"]!, (int)row["spellboost"]!,
                                                   (int)row["addLife"]!, (string)row["attachTarget"]!));
        Assert.Equal("[6]", row["idxList"]!.ToJsonString());
        Assert.Contains(r.Said, l => l == $"client row idx=6 card={Charger} keeps clan 4, twin 2");
        Assert.Equal((1, 0, 0), (ctx.Entries, ctx.FellBack, ctx.Disagreed));
    }

    // One row is one set of stats on the receiver
    [Fact]
    public void ARowTheClientNamedForTwoCardsThatDifferIsSplit()
    {
        if (DataDir() is not { } dir) return;
        using var mode = Sourced(hand: false);
        var r = NewRig(dir, (6, Charger), (7, Charger));
        r.Source(Charged(6, 5), Plain(7, Charger, 5, 1, 3));
        var body = JsonNode.Parse($$"""{"uList":[{"cardId":{{Charger}},"clan":4,"idxList":[6,7],"from":10,"to":30,"isSelf":1,"skill":"9|-1|0"}]}""")!.AsObject();

        Summoned(r, body);
        Assert.Equal(2, body["uList"]!.AsArray().Count);
        Assert.Equal(("[6]", 2, "15"), (Row(body, 0)["idxList"]!.ToJsonString(), (int)Row(body, 0)["addLife"]!, (string)Row(body, 0)["attachTarget"]!));
        var plain = Row(body, 1);
        Assert.Equal("[7]", plain["idxList"]!.ToJsonString());
        Assert.Equal(new[] { "cardId", "clan", "from", "idxList", "isSelf", "skill", "to" }, plain.Select(kv => kv.Key).Order());
    }

    [Theory]
    [InlineData(20, Charger)]
    [InlineData(10, Filler)]
    public void ARowTheClientNamedOffTheBoardOrAsAnotherCardIsLeftAlone(int from, int named)
    {
        if (DataDir() is not { } dir) return;
        using var mode = Sourced(hand: false);
        var r = NewRig(dir, (6, Charger));
        var ctx = r.Source(Charged(6, 5));
        var json = $$"""{"uList":[{"cardId":{{named}},"idxList":[6],"from":{{from}},"to":30,"isSelf":1,"skill":"6|-1|0"}]}""";
        var body = JsonNode.Parse(json)!.AsObject();

        Summoned(r, body);
        Assert.Equal(json, body.ToJsonString());
        Assert.Equal((0, 0), (ctx.Entries, ctx.FellBack));
    }

    [Theory]
    [InlineData(30, true)]
    [InlineData(40, true)]
    [InlineData(20, false)]
    public void ARowTheRelayNamesCarriesTheWiredPriceOnlyWhereItIsKept(int to, bool priced)
    {
        if (DataDir() is not { } dir) return;
        using var mode = Sourced(hand: false);
        var r = NewRig(dir, (9, Charger));
        r.Wire(Alter(9, "cost", "s3"));
        r.Source(Plain(9, Charger, 3, 1, 3, zone: 0));
        var body = JsonNode.Parse($$"""{"uList":[{"idxList":[9],"from":0,"to":{{to}},"isSelf":1,"skill":"5|10|0"}]}""")!.AsObject();

        Summoned(r, body);
        Assert.Equal(Charger, (int)Row(body)["cardId"]!);
        if (priced) Assert.Equal(3, (int)Row(body)["cost"]!);
        else Assert.False(Row(body).ContainsKey("cost"));
    }

    // s marks a card's own buff, which no wire carries
    [Theory]
    [InlineData("15", "15,122331010|1|0,122331010|1|0", "fss", 1, 0, 0)]
    [InlineData("16", "15,122331010|1|0,122331010|1|0", "fss", 1, 1, 0)]
    [InlineData(null, "122331010|1|0,122331010|1|0", "ss", 0, 0, 0)]
    [InlineData(null, "15,122331010|1|0", "fs", 0, 0, 1)]
    public void ACardsOwnBuffCodeIsLeftOutOfTheComparison(string? hand, string twin, string kinds, int compared, int disagreed,
                                                          int twinOnly)
    {
        var said = new List<string>();
        var ctx = new RelaySource.Ctx(new Dictionary<int, JsonObject>(), said.Add);
        ctx.Compare(9, Charger, "attachTarget", hand, twin, kinds: kinds);
        Assert.Equal((compared, disagreed, twinOnly), (ctx.Compared, ctx.Disagreed, ctx.TwinOnly));
        Assert.Equal(disagreed + twinOnly, said.Count);
    }

    static (JsonObject Spec, string Type) Spec(int idx, int skillIdx, string type) =>
        (new JsonObject { ["idx"] = idx, ["skillIdx"] = skillIdx, ["type"] = type }, type);

    [Fact]
    public void TheTwinsAnswerGoesInTheQuestionsOrderAndTheRelaysCountStandsIn()
    {
        var said = new List<string>();
        var ctx = new RelaySource.Ctx(new Dictionary<int, JsonObject>(), said.Add);
        var specs = new List<(JsonObject, string)> { Spec(7, 1, "count"), Spec(7, 2, "count_check"), Spec(7, 3, "count"), Spec(7, 4, "param") };
        var twin = new JsonArray
        {
            new JsonObject { ["idx"] = 7, ["skillIdx"] = 4, ["param"] = 9 },
            new JsonObject { ["idx"] = 7, ["skillIdx"] = 1, ["count"] = 2 },
        };
        int? Count(JsonObject sc) => (int)sc["skillIdx"]! switch { 1 => 3, 3 => 5, _ => null };

        var rows = RelaySource.Answers(specs, twin, Count, ctx, 7, _ => 0, new HashSet<string> { "count_check" }, out var t);

        Assert.Equal(
            """[{"idx":7,"skillIdx":1,"count":2},{"idx":7,"skillIdx":2,"activate":1},{"idx":7,"skillIdx":3,"count":5},{"idx":7,"skillIdx":4,"param":9}]""",
            new JsonArray(rows.Select(x => (JsonNode?)x.DeepClone()).ToArray()).ToJsonString());
        Assert.Equal((2, 1, 1, 0), (t.Twin, t.Hand, t.YesNo, t.Unanswered));
        Assert.Contains(said, l => l.EndsWith("key=count:count: hand 3 twin 2"));
        Assert.Equal((1, 1, 1), (ctx.Disagreed, ctx.HandOnly, ctx.FellBack));
    }

    // The receiver drops a row whose isInvoke is not the skill's own
    [Fact]
    public void ASkillSetOffAgainIsAnsweredAsOne()
    {
        var ctx = new RelaySource.Ctx(new Dictionary<int, JsonObject>(), _ => { });
        var specs = new List<(JsonObject, string)> { Spec(7, 1, "count"), Spec(7, 2, "count_check"), Spec(7, 3, "count") };
        foreach (var (sc, _) in specs) sc["isInvoke"] = 1;
        var twin = new JsonArray { new JsonObject { ["idx"] = 7, ["skillIdx"] = 1, ["count"] = 2 } };
        var rows = RelaySource.Answers(specs, twin, sc => (int)sc["skillIdx"]! == 3 ? 5 : null, ctx, 7, _ => 0, new HashSet<string> { "count_check" }, out var t);
        Assert.Equal((1, 1, 1), (t.Twin, t.Hand, t.YesNo));
        Assert.All(rows, r => Assert.Equal(1, (int)r["isInvoke"]!));
    }
}
