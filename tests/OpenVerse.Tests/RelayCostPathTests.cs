using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using OpenVerse.Battle;
using OpenVerse.Common;

namespace OpenVerse.Tests;

[Collection("Sqlite")]
public class RelayCostPathTests
{

    const int DimShift = 101334020;   // base 18, spellboostStep 1
    const int Everyday = 102311050;   // base 3, spellboostStep 1
    const int Rirara = 125211020;     // base 2, Royal, spellboostStep 0
    const int Filler = 100111010;

    static string DataDir() => Fixtures.DataDir() ?? Path.Combine(Path.GetTempPath(), "openverse-no-master");

    const BindingFlags MF = BindingFlags.NonPublic | BindingFlags.Instance;

    static MethodInfo M(string name) => typeof(BattleHub).GetMethod(name, MF)
        ?? throw new MissingMethodException("BattleHub", name);

    static object? GetField(object obj, string name) =>
        obj.GetType().GetField(name, MF)!.GetValue(obj);

    static void SetAuto(object obj, string prop, object val) =>
        obj.GetType().GetField($"<{prop}>k__BackingField", MF)!.SetValue(obj, val);

    // The Session ctor needs a WebSocket, so this skips it and sets the three ids
    static Session MakeSession(SessionManager sessions, string id, string battleId, string viewerId)
    {
        var s = (Session)RuntimeHelpers.GetUninitializedObject(typeof(Session));
        SetAuto(s, "Id", id);
        SetAuto(s, "BattleId", battleId);
        SetAuto(s, "ViewerId", viewerId);
        sessions.Add(s);
        return s;
    }

    sealed class Rig
    {
        public BattleHub Hub = null!;
        public SessionManager Sessions = null!;
        public Session A = null!;
        public Session? B;

        public void SeedDeck(Session s, params (int idx, int cardId)[] slots)
        {
            var deck = Enumerable.Repeat(Filler, 40).ToArray();
            foreach (var (idx, cardId) in slots) deck[idx - 1] = cardId;
            var shuffled = (System.Collections.IDictionary)GetField(Hub, "_shuffled")!;
            shuffled[s.Id] = deck;
        }

        public void Charge(Session s, JsonObject body) =>
            M("TrackHidden").Invoke(Hub, new object[] { s, body });

        // same order as RelayBattle
        public void Relay(Session s, JsonObject body)
        {
            M("TrackHidden").Invoke(Hub, new object[] { s, body });
            M("ApplyDeckMoves").Invoke(Hub, new object[] { s, body });
        }

        public (bool ok, int cost) FinalCost(Session s, int idx, int cardId)
        {
            var args = new object?[] { s, idx, cardId, 0 };
            var ok = (bool)M("TryFinalCost").Invoke(Hub, args)!;
            return (ok, (int)args[3]!);
        }

        // null when the relay states no price, which leaves the peer on the printed one
        public int? PlayPin(Session s, int playIdx, int type = 30)
        {
            var body = new JsonObject { ["type"] = type, ["playIdx"] = playIdx, ["orderList"] = new JsonArray() };
            M("InjectKnownCard").Invoke(Hub, new object[] { s, "PlayActions", body });
            if (body["knownList"] is not JsonArray kl || kl.Count == 0 || kl[0] is not JsonObject e0) return null;
            return e0["cost"] is JsonValue v && v.TryGetValue<int>(out var c) ? c : null;
        }

        public bool CostBlind(Session s) =>
            ((HashSet<string>)GetField(Hub, "_costBlind")!).Contains(s.Id);

        public void SetDeck(Session s, IEnumerable<int> idxs)
        {
            var t = typeof(BattleHub).GetNestedType("DeckCard", BindingFlags.NonPublic)!;
            var list = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(t))!;
            foreach (var i in idxs)
            {
                var dc = Activator.CreateInstance(t, nonPublic: true)!;
                t.GetField("Index")!.SetValue(dc, i);
                list.Add(dc);
            }
            ((System.Collections.IDictionary)GetField(Hub, "_deck")!)[s.Id] = list;
        }

        public bool AsksTheEngine(Session s, int idx, int cardId, int? relayCost)
        {
            var args = new object?[] { s, idx, cardId, relayCost, 0 };
            return (bool)M("TryEngineCostAdvice").Invoke(Hub, args)!;
        }

        public (bool ok, int cost) FoldCost(Session s, int idx, int cardId)
        {
            var args = new object?[] { s, idx, cardId, 0 };
            var ok = (bool)M("TryFoldCost").Invoke(Hub, args)!;
            return (ok, (int)args[3]!);
        }

        public bool InCostWindow(Session s, int idx, int cardId, int cost) =>
            (bool)M("InCostWindow").Invoke(Hub, new object[] { s, idx, cardId, cost })!;
    }

    Rig NewRig(bool withPeer = false)
    {
        var dir = DataDir();
        var sessions = new SessionManager();
        var db = Path.Combine(Path.GetTempPath(), $"ov-cost-{Guid.NewGuid():N}.db");
        var decks = new BattleDeckStore(db);
        var baseIds = BaseCardIdMap.Load(dir);
        var costs = CardCostMap.Load(dir);
        var hub = new BattleHub(sessions, decks, baseIds, costs);
        var a = MakeSession(sessions, "sessA", "battle1", "1001");
        var rig = new Rig { Hub = hub, Sessions = sessions, A = a };
        if (withPeer) rig.B = MakeSession(sessions, "sessB", "battle1", "1002");
        return rig;
    }

    static JsonObject ChargeIdxList(int[] idxs, int isSelf, string? spellboost = "a1", string type = "add", string? cost = null)
    {
        var idxArr = new JsonArray();
        foreach (var i in idxs) idxArr.Add(i);
        var alter = new JsonObject { ["idx"] = idxArr, ["isSelf"] = isSelf, ["type"] = type };
        if (spellboost is not null) alter["spellboost"] = spellboost;
        if (cost is not null) alter["cost"] = cost;
        return new JsonObject { ["orderList"] = new JsonArray { new JsonObject { ["alter"] = alter } } };
    }

    [Fact]
    public void DimensionShift_18Charges_PinsZero()
    {
        if (!File.Exists(Path.Combine(DataDir(), "card_master_full.csv.gz"))) return;
        var r = NewRig();
        r.SeedDeck(r.A, (1, DimShift));
        for (int k = 0; k < 18; k++) r.Charge(r.A, ChargeIdxList(new[] { 1 }, isSelf: 1));
        var (ok, cost) = r.FinalCost(r.A, 1, DimShift);
        var pin = r.PlayPin(r.A, 1);
        Assert.True(ok, "TryFinalCost declined for a fully-boosted Dimension Shift");
        Assert.Equal(0, cost);
        Assert.Equal(0, pin);
    }

    // A charge lands on every card in the target set, so having one says nothing about whether a card discounts on it
    [Fact]
    public void ACostModSurvivesACharge_OnACardWithNoSpellboostDiscount()
    {
        if (!File.Exists(Path.Combine(DataDir(), "card_master_full.csv.gz"))) return;
        var r = NewRig();
        r.SeedDeck(r.A, (36, Rirara));
        r.Charge(r.A, ChargeIdxList(new[] { 36 }, isSelf: 1, spellboost: null, cost: "a-1"));
        r.Charge(r.A, ChargeIdxList(new[] { 36 }, isSelf: 1));

        var (ok, cost) = r.FinalCost(r.A, 36, Rirara);
        Assert.True(ok, "TryFinalCost declined a card that carries a real discount and no spellboost rule");
        Assert.Equal(1, cost);
    }

    // In hand mode the engine only fills in for a price the relay cannot prove
    [Fact]
    public void NeverOverrulesAPriceTheRelayProved()
    {
        if (!File.Exists(Path.Combine(DataDir(), "card_master_full.csv.gz"))) return;
        var r = NewRig();
        r.SeedDeck(r.A, (5, Everyday));
        r.Charge(r.A, ChargeIdxList(new[] { 5 }, isSelf: 1));

        Assert.False(r.AsksTheEngine(r.A, 5, Everyday, relayCost: 2));
    }

    // The peer bills the printed cost on silence, so every silence goes to the engine. None runs here, so it declines
    [Fact]
    public void AsksTheEngineWheneverItHasNoPriceOfItsOwn()
    {
        if (!File.Exists(Path.Combine(DataDir(), "card_master_full.csv.gz"))) return;
        var r = NewRig();
        r.SeedDeck(r.A, (5, Everyday));

        Assert.False(r.CostBlind(r.A));
        Assert.False(r.AsksTheEngine(r.A, 5, Everyday, relayCost: null));

        var alter = new JsonObject { ["idx"] = "g1", ["isSelf"] = 1, ["type"] = "add", ["cost"] = "a-2" };
        r.Charge(r.A, new JsonObject { ["orderList"] = new JsonArray { new JsonObject { ["alter"] = alter } } });
        Assert.True(r.CostBlind(r.A));
        Assert.Null(r.PlayPin(r.A, 5));
    }

    static JsonObject GroupAlter(int isSelf, string cost, string attachTarget, string type = "add") => new()
    {
        ["orderList"] = new JsonArray
        {
            new JsonObject { ["alter"] = new JsonObject
                { ["idx"] = "g1", ["isSelf"] = isSelf, ["type"] = type, ["cost"] = cost, ["attachTarget"] = attachTarget } },
        },
    };

    Rig GroupRig()
    {
        var r = NewRig(withPeer: true);
        r.SeedDeck(r.A, (5, Everyday), (12, Everyday));
        r.SetDeck(r.A, Enumerable.Range(1, 40).Where(i => i != 5));
        r.Charge(r.B!, GroupAlter(isSelf: 0, "a1", "88"));
        return r;
    }

    [Fact]
    public void AGroupAlterOnlyUnpricesTheCardsOutsideTheDeck()
    {
        if (!File.Exists(Path.Combine(DataDir(), "card_master_full.csv.gz"))) return;
        var r = GroupRig();
        Assert.False(r.CostBlind(r.A));
        r.Charge(r.A, ChargeIdxList(new[] { 5 }, isSelf: 1));
        r.Charge(r.A, ChargeIdxList(new[] { 12 }, isSelf: 1));
        Assert.False(r.FinalCost(r.A, 5, Everyday).ok);
        Assert.Equal((true, 2), r.FinalCost(r.A, 12, Everyday));
    }

    [Fact]
    public void ASetPricesAnUnpricedCardAgain()
    {
        if (!File.Exists(Path.Combine(DataDir(), "card_master_full.csv.gz"))) return;
        var r = GroupRig();
        r.Charge(r.A, ChargeIdxList(new[] { 5 }, isSelf: 1, spellboost: null, cost: "s0"));
        Assert.Equal((true, 0), r.FinalCost(r.A, 5, Everyday));
        Assert.Equal(0, r.PlayPin(r.A, 5));
    }

    // gN restarts every message, so the del is matched on attachTarget and value
    [Fact]
    public void AMatchingDelLiftsTheMark()
    {
        if (!File.Exists(Path.Combine(DataDir(), "card_master_full.csv.gz"))) return;
        var r = GroupRig();
        r.Charge(r.B!, GroupAlter(isSelf: 0, "a1", "88", type: "del"));
        r.Charge(r.A, ChargeIdxList(new[] { 5 }, isSelf: 1));
        Assert.Equal((true, 2), r.FinalCost(r.A, 5, Everyday));
    }

    [Fact]
    public void EachDelTakesOffOneAdd()
    {
        if (!File.Exists(Path.Combine(DataDir(), "card_master_full.csv.gz"))) return;
        var r = GroupRig();
        r.Charge(r.B!, GroupAlter(isSelf: 0, "a1", "88"));
        r.Charge(r.B!, GroupAlter(isSelf: 0, "a1", "88", type: "del"));
        r.Charge(r.A, ChargeIdxList(new[] { 5 }, isSelf: 1));
        Assert.False(r.FinalCost(r.A, 5, Everyday).ok);
        r.Charge(r.B!, GroupAlter(isSelf: 0, "a1", "88", type: "del"));
        Assert.Equal((true, 2), r.FinalCost(r.A, 5, Everyday));
    }

    [Fact]
    public void ADelFromAnotherSourceLeavesTheMark()
    {
        if (!File.Exists(Path.Combine(DataDir(), "card_master_full.csv.gz"))) return;
        var r = GroupRig();
        r.Charge(r.B!, GroupAlter(isSelf: 0, "a1", "63", type: "del"));
        r.Charge(r.A, ChargeIdxList(new[] { 5 }, isSelf: 1));
        Assert.False(r.FinalCost(r.A, 5, Everyday).ok);
    }

    static JsonObject Draw(int idx) => new()
    {
        ["move"] = new JsonObject { ["idx"] = new JsonArray(idx), ["isSelf"] = 1, ["from"] = 0, ["to"] = 10 },
    };

    [Fact]
    public void ACardDrawnAfterTheAlterIsPriced()
    {
        if (!File.Exists(Path.Combine(DataDir(), "card_master_full.csv.gz"))) return;
        var r = NewRig(withPeer: true);
        r.SeedDeck(r.A, (12, Everyday));
        r.SetDeck(r.A, Enumerable.Range(1, 40));
        var body = new JsonObject
        {
            ["orderList"] = new JsonArray
            {
                new JsonObject { ["alter"] = new JsonObject
                    { ["idx"] = "g1", ["isSelf"] = 1, ["type"] = "add", ["cost"] = "a-1", ["attachTarget"] = "7" } },
                Draw(12),
            },
        };
        r.Relay(r.A, body);
        r.Relay(r.A, ChargeIdxList(new[] { 12 }, isSelf: 1));
        Assert.Equal((true, 2), r.FinalCost(r.A, 12, Everyday));
    }

    [Fact]
    public void AGroupSetDelLeavesLaterDrawsPriced()
    {
        if (!File.Exists(Path.Combine(DataDir(), "card_master_full.csv.gz"))) return;
        var r = NewRig(withPeer: true);
        r.SeedDeck(r.A, (5, Everyday), (12, Everyday));
        r.SetDeck(r.A, Enumerable.Range(1, 40).Where(i => i != 5));
        r.Relay(r.B!, GroupAlter(isSelf: 0, "s1", "88"));
        r.Relay(r.A, new JsonObject { ["orderList"] = new JsonArray { Draw(12) } });
        r.Relay(r.A, ChargeIdxList(new[] { 12 }, isSelf: 1));
        r.Relay(r.B!, GroupAlter(isSelf: 0, "s1", "88", type: "del"));
        Assert.Equal((true, 2), r.FinalCost(r.A, 12, Everyday));
        Assert.False(r.FinalCost(r.A, 5, Everyday).ok);
    }

    // A group set cleared modifiers the relay still holds, so only an index set can price the card again
    [Fact]
    public void AGroupSetIsNotLiftedByADel()
    {
        if (!File.Exists(Path.Combine(DataDir(), "card_master_full.csv.gz"))) return;
        var r = NewRig(withPeer: true);
        r.SeedDeck(r.A, (5, Everyday));
        r.SetDeck(r.A, Enumerable.Range(1, 40).Where(i => i != 5));
        r.Charge(r.A, ChargeIdxList(new[] { 5 }, isSelf: 1));
        r.Charge(r.B!, GroupAlter(isSelf: 0, "s1", "88"));
        r.Charge(r.B!, GroupAlter(isSelf: 0, "s1", "88", type: "del"));
        Assert.False(r.FinalCost(r.A, 5, Everyday).ok);
        r.Charge(r.A, ChargeIdxList(new[] { 5 }, isSelf: 1, spellboost: null, cost: "s2"));
        Assert.Equal((true, 2), r.FinalCost(r.A, 5, Everyday));
    }

    // An unreadable opcode may be resident, so not even a set prices the card again
    [Fact]
    public void AnUnknownGroupOpcodeOutlivesASet()
    {
        if (!File.Exists(Path.Combine(DataDir(), "card_master_full.csv.gz"))) return;
        var r = NewRig(withPeer: true);
        r.SeedDeck(r.A, (5, Everyday));
        r.SetDeck(r.A, Enumerable.Range(1, 40).Where(i => i != 5));
        r.Charge(r.B!, GroupAlter(isSelf: 0, "x1", "88"));
        r.Charge(r.A, ChargeIdxList(new[] { 5 }, isSelf: 1, spellboost: null, cost: "s2"));
        Assert.False(r.FinalCost(r.A, 5, Everyday).ok);
    }

    [Fact]
    public void ACardDrawnEarlierInTheSameMessageIsUnpricedToo()
    {
        if (!File.Exists(Path.Combine(DataDir(), "card_master_full.csv.gz"))) return;
        var r = NewRig(withPeer: true);
        r.SeedDeck(r.A, (12, Everyday));
        r.SetDeck(r.A, Enumerable.Range(1, 40));
        var body = new JsonObject
        {
            ["orderList"] = new JsonArray
            {
                new JsonObject { ["move"] = new JsonObject { ["idx"] = new JsonArray(12), ["isSelf"] = 1, ["from"] = 0, ["to"] = 10 } },
                new JsonObject { ["alter"] = new JsonObject
                    { ["idx"] = "g1", ["isSelf"] = 1, ["type"] = "add", ["cost"] = "a-1", ["attachTarget"] = "7" } },
            },
        };
        r.Charge(r.A, body);
        r.Charge(r.A, ChargeIdxList(new[] { 12 }, isSelf: 1));
        Assert.False(r.FinalCost(r.A, 12, Everyday).ok);
    }

    [Fact]
    public void EverydayCard_2Charges_PinsOne()
    {
        if (!File.Exists(Path.Combine(DataDir(), "card_master_full.csv.gz"))) return;
        var r = NewRig();
        r.SeedDeck(r.A, (5, Everyday));
        for (int k = 0; k < 2; k++) r.Charge(r.A, ChargeIdxList(new[] { 5 }, isSelf: 1));
        var (ok, cost) = r.FinalCost(r.A, 5, Everyday);
        var pin = r.PlayPin(r.A, 5);
        Assert.True(ok, "TryFinalCost declined for a 2x-boosted everyday card");
        Assert.Equal(1, cost);
        Assert.Equal(1, pin);
    }

    const int Craig = 125331020;          // マナリアの詠唱者・クレイグ, base 10
    const int DragonicCall = 117434010;   // ドラゴニックコール, base 2

    static JsonObject Msg(string json) => JsonNode.Parse(json)!.AsObject();

    // クレイグ also drops per マナリア card played, and only the charges are on the wire
    [Fact]
    public void ACardThatChangesItsOwnCostInHandLeavesThePriceToTheEngine()
    {
        if (!File.Exists(Path.Combine(DataDir(), "card_master_full.csv.gz"))) return;
        var r = NewRig();
        r.SeedDeck(r.A, (40, Craig));
        foreach (var m in new[]
        {
            """{"playIdx":3,"orderList":[{"move":{"idx":[3],"isSelf":1,"from":10,"to":30}},{"alter":{"idx":[1,2,40],"isSelf":1,"type":"add","spellboost":"a1","attachTarget":"0"}},{"move":{"idx":[12],"isSelf":1,"from":0,"to":10}}],"type":30,"turnState":0}""",
            """{"playIdx":1,"orderList":[{"move":{"idx":[1],"isSelf":1,"from":10,"to":30}},{"alter":{"idx":[2,40,12,15],"isSelf":1,"type":"add","spellboost":"a1","attachTarget":"4"}},{"move":{"idx":[26],"isSelf":1,"from":0,"to":10}}],"type":30,"turnState":0}""",
            """{"playIdx":2,"orderList":[{"move":{"idx":[2],"isSelf":1,"from":10,"to":30}},{"alter":{"idx":[40,12,15,26],"isSelf":1,"type":"add","spellboost":"a1","attachTarget":"6"}},{"move":{"idx":[24],"isSelf":1,"from":0,"to":10}}],"type":30,"turnState":0}""",
            """{"playIdx":12,"orderList":[{"move":{"idx":[12],"isSelf":1,"from":10,"to":30}},{"alter":{"idx":[40,15,26,24,8],"isSelf":1,"type":"add","spellboost":"a1","attachTarget":"15"}},{"move":{"idx":[31],"isSelf":1,"from":0,"to":10}}],"type":30,"turnState":0}""",
            """{"playIdx":8,"orderList":[{"move":{"idx":[8],"isSelf":1,"from":10,"to":30}},{"alter":{"idx":[40,15,24,31,36,34],"isSelf":1,"type":"add","spellboost":"a1","attachTarget":"29"}},{"add":{"idx":[41],"isSelf":1,"card":{"cardId":109331010},"isChoice":"1"}},{"move":{"idx":[41],"isSelf":1,"from":50,"to":10}},{"alter":{"idx":[41],"isSelf":1,"type":"add","cost":"a-1","attachTarget":"32"}}],"type":30,"turnState":0}""",
        })
            r.Charge(r.A, Msg(m));

        Assert.False(r.FinalCost(r.A, 40, Craig).ok);
        Assert.Equal((true, 5), r.FoldCost(r.A, 40, Craig));
        // With no engine to ask, the wire-only price still beats the printed 10 the peer bills on silence
        Assert.Equal(5, r.PlayPin(r.A, 40));
    }

    [Fact]
    public void AGroupRaiseWidensTheEngineWindowUntilItsDel()
    {
        if (!File.Exists(Path.Combine(DataDir(), "card_master_full.csv.gz"))) return;
        var r = NewRig(withPeer: true);
        r.SeedDeck(r.A, (4, DragonicCall));
        r.SetDeck(r.A, Enumerable.Range(1, 40).Where(i => i != 4));
        Assert.False(r.InCostWindow(r.A, 4, DragonicCall, 3));

        r.Charge(r.B!, Msg("""{"playIdx":31,"orderList":[{"move":{"idx":[31],"isSelf":1,"from":10,"to":20}},{"target":{"isSelf":0,"group":["g1"],"conditions":[{"state":10,"charType":[4,2,3]}]}},{"alter":{"idx":"g1","isSelf":0,"type":"add","cost":"a1","attachTarget":"27"}}],"type":30,"turnState":0}"""));
        Assert.False(r.FinalCost(r.A, 4, DragonicCall).ok);
        Assert.True(r.InCostWindow(r.A, 4, DragonicCall, 3));
        Assert.True(r.InCostWindow(r.A, 4, DragonicCall, 0));
        Assert.False(r.InCostWindow(r.A, 4, DragonicCall, 4));
        Assert.False(r.InCostWindow(r.A, 4, DragonicCall, -1));
        Assert.False(r.InCostWindow(r.A, 4, 999999999, 3));

        r.Charge(r.B!, Msg("""{"orderList":[{"playerParam":{"isSelf":1,"maxPP":1}},{"target":{"idx":[32,35,37],"isSelf":0,"group":["g1"],"conditions":[{"charType":[4,2,3]}]}},{"alter":{"idx":"g1","isSelf":0,"type":"del","cost":"a1","attachTarget":"27"}}],"turnState":0}"""));
        Assert.False(r.InCostWindow(r.A, 4, DragonicCall, 3));
    }

    [Fact]
    public void RaisesAddUp()
    {
        if (!File.Exists(Path.Combine(DataDir(), "card_master_full.csv.gz"))) return;
        var r = GroupRig();
        r.Charge(r.B!, GroupAlter(isSelf: 0, "a1", "88"));
        Assert.True(r.InCostWindow(r.A, 5, Everyday, 5));
        Assert.False(r.InCostWindow(r.A, 5, Everyday, 6));
        r.Charge(r.A, ChargeIdxList(new[] { 5 }, isSelf: 1, spellboost: null, cost: "a1"));
        Assert.True(r.InCostWindow(r.A, 5, Everyday, 6));
    }

    [Fact]
    public void ASetAbovePrintedWidensTheWindow()
    {
        if (!File.Exists(Path.Combine(DataDir(), "card_master_full.csv.gz"))) return;
        var r = NewRig(withPeer: true);
        r.SeedDeck(r.A, (5, Everyday));
        r.SetDeck(r.A, Enumerable.Range(1, 40).Where(i => i != 5));
        Assert.False(r.InCostWindow(r.A, 5, Everyday, 4));
        r.Charge(r.A, ChargeIdxList(new[] { 5 }, isSelf: 1, spellboost: null, cost: "s7"));
        Assert.True(r.InCostWindow(r.A, 5, Everyday, 6));
        Assert.True(r.InCostWindow(r.A, 5, Everyday, 7));
        Assert.False(r.InCostWindow(r.A, 5, Everyday, 8));
        r.Charge(r.A, ChargeIdxList(new[] { 5 }, isSelf: 1, spellboost: null, cost: "s1"));
        Assert.False(r.InCostWindow(r.A, 5, Everyday, 4));
        Assert.True(r.InCostWindow(r.A, 5, Everyday, 3));
    }
}
