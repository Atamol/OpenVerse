using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using OpenVerse.Battle;
using OpenVerse.Common;

namespace OpenVerse.Tests;

public class HiddenCardsTests
{
    static CountOnEvolve Ub(int ix) => ix == 2 ? CountOnEvolve.UnionBurst : CountOnEvolve.None;

    static JsonObject Alter(string json) => JsonNode.Parse(json)!.AsObject();

    [Fact]
    public void OnlyCardsInHandCountAnEvolution()
    {
        var h = new HiddenCards(new[] { 1, 2, 3 });
        h.Evolved(1, Ub);
        h.Move(2, 10, 20);
        h.Evolved(1, Ub);
        Assert.Equal(1, h.At(2)!.UnionBurst);
    }

    [Fact]
    public void ACardDrawnLaterStartsFromNothing()
    {
        var h = new HiddenCards(new[] { 1, 3 });
        h.Evolved(2, Ub);
        h.Move(2, 0, 10);
        h.Evolved(1, Ub);
        Assert.Equal(1, h.At(2)!.UnionBurst);
    }

    [Fact]
    public void ASimultaneousEvolutionCountsEachUnit()
    {
        var h = new HiddenCards(new[] { 2 });
        h.Evolved(2, Ub);
        Assert.Equal(2, h.At(2)!.UnionBurst);
    }

    [Fact]
    public void AReturnFromTheBoardResets()
    {
        var h = new HiddenCards(new[] { 2 });
        h.Evolved(3, Ub);
        h.Move(2, 10, 20);
        h.Move(2, 20, 10);
        Assert.Null(h.At(2));
        h.Evolved(1, Ub);
        Assert.Equal(1, h.At(2)!.UnionBurst);
    }

    [Fact]
    public void AUnionBurstAlterAdds()
    {
        var h = new HiddenCards(new[] { 2, 5 });
        h.Alter(new[] { 2, 5 }, Alter("""{"idx":[2,5],"isSelf":1,"type":"add","unionburst":"a+2","attachTarget":"31"}"""));
        h.Evolved(1, Ub);
        Assert.Equal(3, h.At(2)!.UnionBurst);
        Assert.Equal(2, h.At(5)!.UnionBurst);
        Assert.Empty(h.At(2)!.Attach);
    }

    [Fact]
    public void ASetWipesTheAddsBeforeItButNotAfter()
    {
        var h = new HiddenCards(new[] { 4 });
        h.Alter(new[] { 4 }, Alter("""{"idx":[4],"isSelf":1,"type":"add","atk":"a+2","life":"a+2","attachTarget":"10"}"""));
        h.Alter(new[] { 4 }, Alter("""{"idx":[4],"isSelf":1,"type":"add","atk":"s+1","life":"s+1","attachTarget":"11"}"""));
        h.Alter(new[] { 4 }, Alter("""{"idx":[4],"isSelf":1,"type":"add","atk":"a+1","attachTarget":"12"}"""));
        var m = h.At(4)!;
        Assert.Equal(1, m.SetAtk);
        Assert.Equal(1, m.SetLife);
        Assert.Equal(1, m.AddAtk);
        Assert.Equal(0, m.AddLife);
        Assert.Equal(new[] { "10", "11", "12" }, m.Attach);
    }

    [Fact]
    public void AnAttachAndItsDelCancel()
    {
        var h = new HiddenCards(new[] { 7 });
        h.Alter(new[] { 7 }, Alter("""{"idx":[7],"isSelf":1,"type":"add","other":"o","attachTarget":"88"}"""));
        Assert.Equal(new[] { "88" }, h.At(7)!.Attach);
        h.Alter(new[] { 7 }, Alter("""{"idx":[7],"isSelf":1,"type":"del","other":"o","attachTarget":"88"}"""));
        Assert.Null(h.At(7));
    }

    [Fact]
    public void TheSameAttachTwiceIsSentTwice()
    {
        var h = new HiddenCards(new[] { 12 });
        for (var turn = 0; turn < 2; turn++)
        {
            h.Alter(new[] { 12 }, Alter("""{"idx":[12],"isSelf":1,"type":"add","life":"a+2","attachTarget":"44"}"""));
            h.Alter(new[] { 12 }, Alter("""{"idx":[12],"isSelf":1,"type":"add","other":"o","attachTarget":"45"}"""));
        }
        Assert.Equal(new[] { "44", "45", "44", "45" }, h.At(12)!.Attach);
        Assert.Equal(4, h.At(12)!.AddLife);
        h.Alter(new[] { 12 }, Alter("""{"idx":[12],"isSelf":1,"type":"del","other":"o","attachTarget":"45"}"""));
        Assert.Equal(new[] { "44", "44", "45" }, h.At(12)!.Attach);
    }

    [Fact]
    public void ANegativeValueParses()
    {
        var h = new HiddenCards(new[] { 7 });
        h.Alter(new[] { 7 }, Alter("""{"idx":[7],"isSelf":1,"type":"add","atk":"a+-1","attachTarget":"5"}"""));
        Assert.Equal(-1, h.At(7)!.AddAtk);
    }

    [Fact]
    public void ADeckBuffSurvivesTheDraw()
    {
        var h = new HiddenCards(Array.Empty<int>());
        h.Alter(new[] { 30 }, Alter("""{"idx":[30],"isSelf":1,"type":"add","atk":"a+1","life":"a+1","attachTarget":"9"}"""));
        h.Move(30, 0, 10);
        Assert.Equal(1, h.At(30)!.AddLife);
    }

    [Fact]
    public void ATribeChangeIsKeptWithItsTarget()
    {
        var h = new HiddenCards(new[] { 2, 5, 31, 35 });
        h.Alter(new[] { 5, 31, 35, 2 }, Alter("""{"idx":[5,31,35,2],"isSelf":1,"type":"add","tribe":"a4","attachTarget":"17"}"""));
        var m = h.At(35)!;
        Assert.Equal(new[] { 4 }, m.TribesOver(Array.Empty<int>()));
        Assert.Equal(new[] { 4, 16 }, m.TribesOver(new[] { 4, 16 }));
        Assert.Equal(new[] { "17" }, m.Attach);
    }

    [Fact]
    public void ATribeChangeOverridesWhatCameBefore()
    {
        var h = new HiddenCards(new[] { 7 });
        h.Alter(new[] { 7 }, Alter("""{"idx":[7],"isSelf":1,"type":"add","tribe":"a4","attachTarget":"17"}"""));
        h.Alter(new[] { 7 }, Alter("""{"idx":[7],"isSelf":1,"type":"add","clan":"3","tribe":"s7","attachTarget":"20"}"""));
        var m = h.At(7)!;
        Assert.Equal(new[] { 7 }, m.TribesOver(new[] { 1 }));
        Assert.Equal(3, m.Clan[^1].Id);
    }

    // NetworkSkill_change_affiliation.RegisterStop sends the del with the attachTarget alone
    [Fact]
    public void AnAffiliationDelTakesItsChangeOff()
    {
        var h = new HiddenCards(new[] { 35 });
        h.Alter(new[] { 35 }, Alter("""{"idx":[35],"isSelf":1,"type":"add","tribe":"a4","attachTarget":"17"}"""));
        h.Alter(new[] { 35, 9 }, Alter("""{"idx":[35,9],"isSelf":1,"type":"del","attachTarget":"17"}"""));
        Assert.Null(h.At(35));
        Assert.Null(h.Peek(9));
    }

    // AddToDeckCardIndexChange trades the two cards' indices, and their modifiers stay on the card objects
    [Fact]
    public void AReshuffleCarriesWhatTheCardHad()
    {
        var h = new HiddenCards(Array.Empty<int>());
        h.Alter(new[] { 30 }, Alter("""{"idx":[30],"isSelf":1,"type":"add","atk":"a+1","attachTarget":"9"}"""));
        h.Of(30).Charges = 2;
        h.Swap(30, 12);
        Assert.Null(h.Peek(30));
        Assert.Equal((1, 2), (h.At(12)!.AddAtk, h.Peek(12)!.Charges));
    }
}

[Collection("Sqlite")]
public class HandStateRelayTests
{
    const int Kokkoro = 115141020;      // 導きの巫女・コッコロ, union burst 10
    const int Milin = 119231010;        // サムライドリーマー・ミリン, skybound art 10 / super 15
    const int FutureFlight = 119044010; // 未来への飛翔, super skybound art only
    const int MagicalCat = 122331010;   // マジカルキャット, odd charges -1 cost, even charges +1 atk
    const int Filler = 100111010;

    const BindingFlags MF = BindingFlags.NonPublic | BindingFlags.Instance;

    static string? DataDir() => Fixtures.DataDir();

    static void SetAuto(object obj, string prop, object val) =>
        obj.GetType().GetField($"<{prop}>k__BackingField", MF)!.SetValue(obj, val);

    static object? Call(BattleHub hub, string name, params object[] args) =>
        (typeof(BattleHub).GetMethod(name, MF) ?? throw new MissingMethodException("BattleHub", name)).Invoke(hub, args);

    static (BattleHub Hub, Session A) Rig(string dir, params (int idx, int cardId)[] slots)
    {
        var sessions = new SessionManager();
        var decks = new BattleDeckStore(Path.Combine(Path.GetTempPath(), $"ov-hand-{Guid.NewGuid():N}.db"));
        var hub = new BattleHub(sessions, decks, BaseCardIdMap.Load(dir), CardCostMap.Load(dir));
        var a = (Session)RuntimeHelpers.GetUninitializedObject(typeof(Session));
        SetAuto(a, "Id", "sessA");
        SetAuto(a, "BattleId", "battle1");
        SetAuto(a, "ViewerId", "1001");
        SetAuto(a, "Redraws", new Dictionary<int, int>());
        sessions.Add(a);
        var deck = Enumerable.Repeat(Filler, 40).ToArray();
        foreach (var (idx, cardId) in slots) deck[idx - 1] = cardId;
        ((System.Collections.IDictionary)typeof(BattleHub).GetField("_shuffled", MF)!.GetValue(hub)!)[a.Id] = deck;
        return (hub, a);
    }

    // same order as RelayBattle
    static JsonObject Relay(BattleHub hub, Session a, string json)
    {
        var body = JsonNode.Parse(json)!.AsObject();
        Call(hub, "InjectKnownCard", a, "PlayActions", body);
        Call(hub, "UpdateLedger", a, body);
        Call(hub, "TrackHidden", a, body);
        return body;
    }

    static string Evolve(int idx) =>
        $$$"""{"type":20,"playIdx":{{{idx}}},"orderList":[{"evolution":{"idx":[{{{idx}}}],"isSelf":1}}]}""";

    static string Play(int idx) =>
        $$$"""{"type":30,"playIdx":{{{idx}}},"orderList":[{"move":{"idx":[{{{idx}}}],"isSelf":1,"from":10,"to":20}}]}""";

    static JsonObject Played(JsonObject body) => body["knownList"]![0]!.AsObject();

    [Fact]
    public void AReshuffleCarriesWhichCardIsACopy()
    {
        if (DataDir() is not { } dir) return;
        var (hub, a) = Rig(dir, (5, Kokkoro));
        Relay(hub, a, """{"type":30,"playIdx":1,"orderList":[{"add":{"idx":[41],"isSelf":1,"card":{"baseIdx":5,"isPremium":0}}}]}""");
        var copied = (HashSet<int>)Call(hub, "CopiedFor", a)!;
        Assert.Equal([41], copied);

        object New(string type, params object[] args) => Activator.CreateInstance(
            typeof(BattleHub).GetNestedType(type, BindingFlags.NonPublic)!, BindingFlags.Public | BindingFlags.Instance, null, args, null)!;
        void Put(string field, string key, object value) =>
            ((System.Collections.IDictionary)typeof(BattleHub).GetField(field, MF)!.GetValue(hub)!)[key] = value;
        System.Collections.IList Cards(IEnumerable<object> cards)
        {
            var list = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(cards.First().GetType()))!;
            foreach (var c in cards) list.Add(c);
            return list;
        }
        var deck = Enumerable.Range(1, 41).Select(i =>
        {
            var c = New("DeckCard");
            c.GetType().GetField("Index")!.SetValue(c, i);
            return c;
        }).ToList();
        Put("_rng", a.Id, New("XorShift", 7));
        Put("_mulliganEnd", a.BattleId, true);
        Put("_deck", a.Id, Cards(deck));
        Put("_addQueue", a.Id, Cards([deck[40]]));
        Call(hub, "FlushQueue", a);

        var at = Assert.Single(copied);
        Assert.NotEqual(41, at);
        Assert.Equal(Kokkoro, ((Dictionary<int, int>)Call(hub, "LedgerFor", a)!)[at]);
    }

    [Fact]
    public void TheMasterNamesTheCountCards()
    {
        if (DataDir() is not { } dir) return;
        var map = CardCostMap.Load(dir);
        Assert.Equal(CountOnEvolve.UnionBurst, map[Kokkoro].CountOnEvolve);
        Assert.Equal(CountOnEvolve.SkyboundArt | CountOnEvolve.SuperSkyboundArt, map[Milin].CountOnEvolve);
        Assert.Equal(CountOnEvolve.SuperSkyboundArt, map[FutureFlight].CountOnEvolve);
        Assert.Equal(CountOnEvolve.None, map[115031020].CountOnEvolve);   // プリンセスナイト lowers the others, not itself
        Assert.Equal((0, 1, 1), (map[MagicalCat].SpellboostStep, map[MagicalCat].OddChargeStep, map[MagicalCat].EvenChargeAtk));
    }

    [Fact]
    public void AUnionBurstCountIsStatedOnThePlay()
    {
        if (DataDir() is not { } dir) return;
        var (hub, a) = Rig(dir, (2, Kokkoro), (20, 900111010), (21, 900111010));
        Relay(hub, a, Evolve(20));
        Relay(hub, a, Evolve(21));
        Relay(hub, a, """{"type":30,"playIdx":5,"orderList":[{"move":{"idx":[5],"isSelf":1,"from":10,"to":20}},{"evolution":{"idx":[5,6],"isSelf":1}}]}""");
        var e = Played(Relay(hub, a, Play(2)));
        Assert.Equal(Kokkoro, e["cardId"]!.GetValue<int>());
        Assert.Equal(4, e["unionburst"]!.GetValue<int>());
        Assert.Null(e["skyboundArt"]);
    }

    [Fact]
    public void ASkyboundCountIsStatedOnThePlay()
    {
        if (DataDir() is not { } dir) return;
        var (hub, a) = Rig(dir, (3, Milin), (20, 900111010));
        Relay(hub, a, Evolve(20));
        var e = Played(Relay(hub, a, Play(3)));
        Assert.Equal(1, e["skyboundArt"]!.GetValue<int>());
        Assert.Null(e["unionburst"]);
    }

    [Fact]
    public void ThePeersEvolutionDoesNotCount()
    {
        if (DataDir() is not { } dir) return;
        var (hub, a) = Rig(dir, (2, Kokkoro));
        Relay(hub, a, """{"type":30,"playIdx":9,"orderList":[{"evolution":{"idx":[4],"isSelf":0}}]}""");
        Assert.Null(Played(Relay(hub, a, Play(2)))["unionburst"]);
    }

    [Fact]
    public void AnAbilityGivenInHandIsStatedOnThePlay()
    {
        if (DataDir() is not { } dir) return;
        var (hub, a) = Rig(dir, (3, 119841030));
        Relay(hub, a, """{"type":30,"playIdx":1,"orderList":[{"alter":{"idx":[3],"isSelf":1,"type":"add","other":"o","attachTarget":"57"}}]}""");
        Assert.Equal("57", Played(Relay(hub, a, Play(3)))["attachTarget"]!.GetValue<string>());
    }

    [Fact]
    public void AnAbilityGivenInTheDeckIsStillThereAfterTheDraw()
    {
        if (DataDir() is not { } dir) return;
        var (hub, a) = Rig(dir, (8, 119841030));
        Relay(hub, a, """{"type":30,"playIdx":1,"orderList":[{"alter":{"idx":[8],"isSelf":1,"type":"add","other":"o","attachTarget":"57"}}]}""");
        Relay(hub, a, """{"orderList":[{"move":{"idx":[8],"isSelf":1,"from":0,"to":10}}]}""");
        Assert.Equal("57", Played(Relay(hub, a, Play(8)))["attachTarget"]!.GetValue<string>());
    }

    [Fact]
    public void ASetInHandIsStatedAsASet()
    {
        if (DataDir() is not { } dir) return;
        var (hub, a) = Rig(dir, (2, Milin));
        Relay(hub, a, """{"type":30,"playIdx":1,"orderList":[{"alter":{"idx":[2],"isSelf":1,"type":"add","atk":"s+1","life":"s+1","attachTarget":"40"}}]}""");
        var e = Played(Relay(hub, a, Play(2)));
        Assert.Equal(1, e["setAtk"]!.GetValue<int>());
        Assert.Equal(1, e["setLife"]!.GetValue<int>());
        Assert.Null(e["addAtk"]);
    }

    [Fact]
    public void MagicalCatIsPricedOffItsOddCharges()
    {
        if (DataDir() is not { } dir) return;
        var (hub, a) = Rig(dir, (2, MagicalCat));
        for (var i = 0; i < 3; i++)
            Relay(hub, a, """{"type":30,"playIdx":9,"orderList":[{"alter":{"idx":[2],"isSelf":1,"type":"add","spellboost":"a1","attachTarget":"3"}}]}""");
        var e = Played(Relay(hub, a, Play(2)));
        Assert.Equal(2, e["cost"]!.GetValue<int>());
        Assert.Equal(3, e["spellboost"]!.GetValue<int>());
        Assert.Equal(1, e["addAtk"]!.GetValue<int>());
    }

    [Fact]
    public void ACardBackFromTheBoardForgetsItsPrice()
    {
        if (DataDir() is not { } dir) return;
        var (hub, a) = Rig(dir, (5, Filler));
        Relay(hub, a, """{"orderList":[{"alter":{"idx":[5],"isSelf":1,"type":"add","cost":"s0"}}]}""");
        Assert.Equal(0, Played(Relay(hub, a, Play(5)))["cost"]!.GetValue<int>());
        Relay(hub, a, """{"orderList":[{"move":{"idx":[5],"isSelf":1,"from":20,"to":10}}]}""");
        Assert.Null(Played(Relay(hub, a, Play(5)))["cost"]);
    }

    const string ManariaMagic = """
        {"playIdx":3,"orderList":[{"move":{"idx":[3],"isSelf":1,"from":10,"to":20}},
          {"alter":{"idx":[5,31,35,2],"isSelf":1,"type":"add","tribe":"a4","attachTarget":"17"}},
          {"alter":{"idx":[1,8,10,11,12,13,14,15,17,18,21,22,23,24,25,26,27,28,29,30,32,33,34,36,37,38,39,40],"isSelf":1,"type":"add","tribe":"a4","attachTarget":"18"}}],
         "uList":[{"idxList":[5,31,35,2],"from":10,"to":10,"isSelf":1,"skill":"3|17|0","randomTargetIdx":[0,0,0,0]},
          {"idxList":[1,8,10,11,12,13,14,15,17,18,21,22,23,24,25,26,27,28,29,30,32,33,34,36,37,38,39,40],"from":0,"to":0,"isSelf":1,"skill":"3|18|0","randomTargetIdx":[0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0]}],"type":30}
        """;

    [Fact]
    public void ATribeGivenInHandOrDeckIsStatedOnThePlay()
    {
        if (DataDir() is not { } dir) return;
        const int Wisdom = 100314010, Party = 128334010;
        var (hub, a) = Rig(dir, (3, 125341020), (35, Wisdom), (25, Wisdom), (14, Party));
        Relay(hub, a, ManariaMagic);
        var e35 = Played(Relay(hub, a, """
            {"playIdx":35,"orderList":[{"move":{"idx":[35],"isSelf":1,"from":10,"to":30}},{"alter":{"idx":[4,5,31,9,2,40],"isSelf":1,"type":"add","spellboost":"a1","attachTarget":"24"}},{"move":{"idx":[34],"isSelf":1,"from":0,"to":10}},{"trigger":{"isSelf":1,"resonance":0}},{"trigger":{"isSelf":1,"avarice":1}}],"type":30}
            """));
        Assert.Equal((Wisdom, "4", "17"), (e35["cardId"]!.GetValue<int>(), e35["tribe"]!.GetValue<string>(), e35["attachTarget"]!.GetValue<string>()));
        Relay(hub, a, """{"orderList":[{"move":{"idx":[25],"isSelf":1,"from":0,"to":10}}]}""");
        var e25 = Played(Relay(hub, a, """
            {"playIdx":25,"orderList":[{"move":{"idx":[25],"isSelf":1,"from":10,"to":30}},{"alter":{"idx":[31,36,42,10,30,19,20],"isSelf":1,"type":"add","spellboost":"a1","attachTarget":"101"}},{"move":{"idx":[14],"isSelf":1,"from":0,"to":10}},{"trigger":{"isSelf":1,"resonance":1}},{"trigger":{"isSelf":1,"avarice":1}}],"type":30}
            """));
        Assert.Equal(("4", "18"), (e25["tribe"]!.GetValue<string>(), e25["attachTarget"]!.GetValue<string>()));
        var e14 = Played(Relay(hub, a, """
            {"playIdx":14,"orderList":[{"move":{"idx":[14],"isSelf":1,"from":10,"to":30}},{"alter":{"idx":[31,42,10,30],"isSelf":1,"type":"add","spellboost":"a1","attachTarget":"111"}},{"playerParam":{"isSelf":1,"buffUnit":1}}],"type":30}
            """));
        Assert.Equal("4,16", e14["tribe"]!.GetValue<string>());
        Assert.Null(e14["clan"]);
    }

    // MetamorphoseCard builds a new card object, so nothing the old one had carries over
    [Fact]
    public void ACardTransformedInHandForgetsItsPrice()
    {
        if (DataDir() is not { } dir) return;
        var (hub, a) = Rig(dir, (5, Filler));
        Relay(hub, a, """{"orderList":[{"alter":{"idx":[5],"isSelf":1,"type":"add","cost":"s0"}}]}""");
        Relay(hub, a, """{"orderList":[{"metamorphose":{"idx":[5],"isSelf":1,"after":{"cardId":100111010}}}]}""");
        Assert.Null(Played(Relay(hub, a, Play(5)))["cost"]);
    }
}
