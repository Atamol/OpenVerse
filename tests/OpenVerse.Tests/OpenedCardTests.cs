using System.Text.Json.Nodes;
using OpenVerse.Battle;

namespace OpenVerse.Tests;

public class OpenedCardTests
{
    static JsonObject Open(string json, Dictionary<int, int> ledger, List<string>? said = null)
    {
        var body = JsonNode.Parse(json)!.AsObject();
        BattleHub.AddOpenedCards(body, ix => ledger.GetValueOrDefault(ix), said is null ? null : said.Add);
        return body;
    }

    const string GaleSelfDraw = """
        {"orderList":[{"trigger":{"isSelf":1,"maxAtk":1}},{"move":{"idx":[6],"isSelf":1,"from":0,"to":10,"is_open":[0]}}],
         "uList":[{"idxList":[6],"from":0,"to":10,"isSelf":1,"skill":"6|-1|0"}],"turnState":0}
        """;

    // is_open holds positions into idx, so this opens idx 8
    const string LioDraw = """
        {"playIdx":26,"orderList":[{"move":{"idx":[26],"isSelf":1,"from":10,"to":30}},
          {"move":{"idx":[16,10,8],"isSelf":1,"from":0,"to":10,"is_open":[2]}},
          {"alter":{"idx":[16,10,8],"isSelf":1,"type":"add","cost":"s0","attachTarget":"82"}}],"type":30,
         "knownList":[{"idx":26,"cardId":717334010,"isSelf":0,"is_open":1,"cost":1}]}
        """;

    [Fact]
    public void ATurnEndSelfDrawGetsAKnownList()
    {
        var kl = Open(GaleSelfDraw, new() { [6] = 125134010 })["knownList"]!.AsArray();
        var e = Assert.Single(kl)!;
        Assert.Equal(6, e["idx"]!.GetValue<int>());
        Assert.Equal(125134010, e["cardId"]!.GetValue<int>());
        Assert.Equal(1, e["is_open"]!.GetValue<int>());
        Assert.Equal(0, e["isSelf"]!.GetValue<int>());
        Assert.Equal(0, e["from"]!.GetValue<int>());
        Assert.Null(e["to"]);
    }

    [Fact]
    public void OnlyTheOpenedPositionIsNamedAndThePlayStaysFirst()
    {
        var kl = Open(LioDraw, new() { [8] = 123341030, [16] = 111, [10] = 222 })["knownList"]!.AsArray();
        Assert.Equal(2, kl.Count);
        Assert.Equal(26, kl[0]!["idx"]!.GetValue<int>());
        Assert.Equal(8, kl[1]!["idx"]!.GetValue<int>());
        Assert.Equal(123341030, kl[1]!["cardId"]!.GetValue<int>());
        Assert.Null(kl[1]!["cost"]);
    }

    [Fact]
    public void AnIndexAlreadyNamedIsNotNamedTwice()
    {
        var json = GaleSelfDraw.Replace("\"turnState\":0", "\"knownList\":[{\"idx\":6,\"cardId\":125134010,\"isSelf\":0,\"is_open\":1}]");
        Assert.Single(Open(json, new() { [6] = 125134010 })["knownList"]!.AsArray());
    }

    [Fact]
    public void AConditionRowDoesNotCountAsNamed()
    {
        var json = GaleSelfDraw.Replace("\"turnState\":0", "\"knownList\":[{\"idx\":6,\"skillIdx\":1,\"skillCount\":1,\"activate\":1}]");
        Assert.Equal(2, Open(json, new() { [6] = 125134010 })["knownList"]!.AsArray().Count);
    }

    [Fact]
    public void AMoveWithoutIsOpenStaysHidden()
    {
        var body = Open("""{"orderList":[{"move":{"idx":[6],"isSelf":1,"from":0,"to":10}}]}""", new() { [6] = 125134010 });
        Assert.Null(body["knownList"]);
    }

    // A token (from 50) is named by its add record instead
    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 50)]
    public void OnlyTheActorsDeckAndHandAreOpened(int isSelf, int from)
    {
        var body = Open($$$"""{"orderList":[{"move":{"idx":[6],"isSelf":{{{isSelf}}},"from":{{{from}}},"to":10,"is_open":[0]}}]}""",
            new() { [6] = 125134010 });
        Assert.Null(body["knownList"]);
    }

    [Fact]
    public void AnUnknownCardIsLeftOutAndSaysSo()
    {
        var said = new List<string>();
        var body = Open(GaleSelfDraw, new(), said);
        Assert.Null(body["knownList"]);
        Assert.Single(said);
    }

    // The receiver would latch the opened card as the accelerate result
    [Fact]
    public void AnUnnamedAccelerateLeavesOpenedCardsAlone()
    {
        var said = new List<string>();
        var body = Open("""
            {"playIdx":36,"type":30,"keyAction":[{"type":2,"cardId":120841010}],
             "orderList":[{"move":{"idx":[6],"isSelf":1,"from":0,"to":10,"is_open":[0]}}]}
            """, new() { [6] = 125134010 }, said);
        Assert.Null(body["knownList"]);
        Assert.Single(said);
    }

    [Fact]
    public void ANamedAccelerateStillOpensCards()
    {
        var kl = Open("""
            {"playIdx":36,"type":30,"keyAction":[{"type":2,"cardId":120841010}],
             "orderList":[{"move":{"idx":[6],"isSelf":1,"from":0,"to":10,"is_open":[0]}}],
             "knownList":[{"idx":36,"cardId":120841010,"isSelf":0,"is_open":1}]}
            """, new() { [6] = 125134010 })["knownList"]!.AsArray();
        Assert.Equal(2, kl.Count);
        Assert.Equal(36, kl[0]!["idx"]!.GetValue<int>());
    }

    [Fact]
    public void TheStateCallbackWritesOnTheOpenedEntry()
    {
        var body = JsonNode.Parse(GaleSelfDraw)!.AsObject();
        BattleHub.AddOpenedCards(body, ix => ix == 6 ? 125134010 : 0, state: (ix, id, entry) => entry["attachTarget"] = $"{ix}:{id}");
        Assert.Equal("6:125134010", body["knownList"]![0]!["attachTarget"]!.GetValue<string>());
    }

    [Fact]
    public void APositionOutsideTheMoveIsIgnored()
    {
        var body = Open("""{"orderList":[{"move":{"idx":[6],"isSelf":1,"from":0,"to":10,"is_open":[3]}}]}""", new() { [6] = 125134010 });
        Assert.Null(body["knownList"]);
    }

    static JsonObject Shown(string json, Dictionary<int, int> ledger, Action<int, int, JsonObject>? state = null, List<string>? said = null,
                            Func<int, int?>? zone = null)
    {
        var body = JsonNode.Parse(json)!.AsObject();
        BattleHub.AddOpenMyCards(body, ix => ledger.GetValueOrDefault(ix), state, said is null ? null : said.Add, zone);
        return body;
    }

    const string FreeCatTurnEnd = """
        {"orderList":[{"trigger":{"isSelf":1,"turnEndRestore":[1,2,3,29,41,44,46],"canEvolve":1}},{"trigger":{"isSelf":1,"maxAtk":3}},
          {"openMyCards":{"idx":[46]}},{"playerParam":{"isSelf":1,"buffUnit":1}}],"turnState":0}
        """;

    const string GeothTurnEnd = """
        {"orderList":[{"trigger":{"isSelf":1,"maxAtk":5}},
          {"skillConditionCheck":{"idx":23,"skillIdx":0,"skillCount":42,"type":"count_check","target":[{"charType":[1],"state":10,"baseCardId":[120341020]}],"condition":"le3","isIncludeSelf":1}},
          {"openMyCards":{"idx":[23]}},{"add":{"idx":[43],"isSelf":1,"card":{"cardId":104011040}}},{"move":{"idx":[43],"isSelf":1,"from":50,"to":20}}],
         "turnState":0,"knownList":[{"idx":23,"skillIdx":0,"skillCount":42,"activate":1}]}
        """;

    [Fact]
    public void AHandCardShownAtTurnEndIsNamed()
    {
        var kl = Shown(FreeCatTurnEnd, new() { [46] = 900131040 }, zone: ix => ix == 46 ? 10 : null)["knownList"]!.AsArray();
        var e = Assert.Single(kl)!;
        Assert.Equal(46, e["idx"]!.GetValue<int>());
        Assert.Equal(900131040, e["cardId"]!.GetValue<int>());
        Assert.Equal(1, e["is_open"]!.GetValue<int>());
        Assert.Equal(0, e["isSelf"]!.GetValue<int>());
        Assert.Equal(10, e["from"]!.GetValue<int>());
        Assert.Null(e["to"]);
    }

    // With no from, the receiver looks the index up on its own side
    [Fact]
    public void AnUnknownZoneIsLeftOut()
    {
        var e = Assert.Single(Shown(FreeCatTurnEnd, new() { [46] = 900131040 })["knownList"]!.AsArray())!;
        Assert.Null(e["from"]);
    }

    // The zone lookup may already be past this message, so the card's own first move wins
    [Fact]
    public void AShownCardsFirstMoveSaysWhereItWas()
    {
        var kl = Shown("""
            {"playIdx":24,"orderList":[{"move":{"idx":[24],"isSelf":1,"from":10,"to":20}},{"move":{"idx":[19,14],"isSelf":1,"from":0,"to":40}},
              {"openMyCards":{"idx":[14]}},{"add":{"idx":[44],"isSelf":1,"card":{"cardId":120341030}}},{"move":{"idx":[44],"isSelf":1,"from":50,"to":10}}],
             "type":30,"turnState":0,"knownList":[{"idx":24,"cardId":120341010,"isSelf":0,"is_open":1,"cost":3}]}
            """, new() { [14] = 120341030 }, zone: _ => 40)["knownList"]!.AsArray();
        Assert.Equal(2, kl.Count);
        Assert.Equal((14, 0), (kl[1]!["idx"]!.GetValue<int>(), kl[1]!["from"]!.GetValue<int>()));
    }

    [Fact]
    public void ADeckCardShownInPlaceSaysItIsInTheDeck()
    {
        var kl = Shown("""{"orderList":[{"openMyCards":{"idx":[33]}},{"playerParam":{"isSelf":1,"heal":2}}],"turnState":0}""",
            new() { [33] = 120341030 }, zone: ix => ix == 33 ? 0 : null)["knownList"]!.AsArray();
        Assert.Equal(0, Assert.Single(kl)!["from"]!.GetValue<int>());
    }

    [Fact]
    public void AConditionRowDoesNotCountAsNamingTheCard()
    {
        var kl = Shown(GeothTurnEnd, new() { [23] = 120341020 }, (ix, id, entry) => entry["spellboost"] = 5)["knownList"]!.AsArray();
        Assert.Equal(2, kl.Count);
        var e = kl[1]!;
        Assert.Equal(23, e["idx"]!.GetValue<int>());
        Assert.Equal(120341020, e["cardId"]!.GetValue<int>());
        Assert.Equal(5, e["spellboost"]!.GetValue<int>());
    }

    [Fact]
    public void AShownCardNobodyCanNameIsLeftOut()
    {
        var said = new List<string>();
        var body = Shown(FreeCatTurnEnd, new(), said: said);
        Assert.Null(body["knownList"]);
        Assert.Contains(said, l => l.Contains("NOT NAMED idx=46"));
    }
}
