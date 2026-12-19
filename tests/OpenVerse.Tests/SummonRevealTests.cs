using System.Text.Json.Nodes;
using OpenVerse.Battle;

namespace OpenVerse.Tests;

// Without a cardId the peer leaves the slot a placeholder and the summon never happens
public class SummonRevealTests
{
    static JsonObject Reveal(string json, Dictionary<int, int> ledger)
    {
        var body = JsonNode.Parse(json)!.AsObject();
        BattleHub.InjectSummonedCardIds(body, ledger);
        return body;
    }

    const string Captured = """
        {"uList":[{"idxList":[2],"from":0,"to":20,"isSelf":1,"skill":"2|55|0"},
                  {"idxList":[28],"from":0,"to":20,"isSelf":1,"skill":"28|59|0"}]}
        """;

    static readonly Dictionary<int, int> Ledger = new() { [2] = 113131030, [28] = 113131030, [9] = 720314020 };

    [Fact]
    public void DirectSummonEntriesGetTheirCardId()
    {
        var ul = Reveal(Captured, Ledger)["uList"]!.AsArray();
        Assert.Equal(113131030, ul[0]!["cardId"]!.GetValue<int>());
        Assert.Equal(113131030, ul[1]!["cardId"]!.GetValue<int>());
    }

    [Fact]
    public void OtherFieldsAreUntouched()
    {
        var e = Reveal(Captured, Ledger)["uList"]!.AsArray()[1]!.AsObject();
        Assert.Equal("[28]", e["idxList"]!.ToJsonString());
        Assert.Equal(1, e["isSelf"]!.GetValue<int>());
        Assert.Equal("28|59|0", e["skill"]!.GetValue<string>());
    }

    [Fact]
    public void DeckToHandIsNeverRevealed()
    {
        var body = Reveal("""{"uList":[{"idxList":[9],"from":0,"to":10,"isSelf":1}]}""", Ledger);
        Assert.Null(body["uList"]!.AsArray()[0]!["cardId"]);
    }

    // With isSelf 0 the index is the peer's own, so the ledger would give the wrong card
    [Fact]
    public void PeerOwnedEntriesAreSkipped()
    {
        var body = Reveal("""{"uList":[{"idxList":[2],"from":0,"to":20,"isSelf":0}]}""", Ledger);
        Assert.Null(body["uList"]!.AsArray()[0]!["cardId"]);
    }

    [Fact]
    public void AClientSuppliedCardIdWins()
    {
        var body = Reveal("""{"uList":[{"idxList":[2],"from":0,"to":20,"isSelf":1,"cardId":999}]}""", Ledger);
        Assert.Equal(999, body["uList"]!.AsArray()[0]!["cardId"]!.GetValue<int>());
    }

    // The sender merges records whose fields all match, and cardId is 0 on all of these, so two cards become one entry
    [Fact]
    public void MixedIdEntryIsSplitOnePerCard()
    {
        var ledger = new Dictionary<int, int> { [14] = 130141030, [2] = 121134010 };
        var ul = Reveal("""{"uList":[{"idxList":[14,2],"from":0,"to":20,"isSelf":1,"skill":"9|129|0"}]}""", ledger)["uList"]!.AsArray();
        Assert.Equal(2, ul.Count);
        Assert.Equal("[14]", ul[0]!["idxList"]!.ToJsonString());
        Assert.Equal(130141030, ul[0]!["cardId"]!.GetValue<int>());
        Assert.Equal("[2]", ul[1]!["idxList"]!.ToJsonString());
        Assert.Equal(121134010, ul[1]!["cardId"]!.GetValue<int>());
    }

    // The receiver applies every non-positional field to each index
    [Fact]
    public void SplitEntriesKeepTheirOtherFields()
    {
        var ledger = new Dictionary<int, int> { [14] = 130141030, [2] = 121134010 };
        var ul = Reveal("""{"uList":[{"idxList":[14,2],"from":0,"to":20,"isSelf":1,"skill":"9|129|0"}]}""", ledger)["uList"]!.AsArray();
        foreach (var e in ul)
        {
            Assert.Equal("9|129|0", e!["skill"]!.GetValue<string>());
            Assert.Equal(0, e["from"]!.GetValue<int>());
            Assert.Equal(20, e["to"]!.GetValue<int>());
            Assert.Equal(1, e["isSelf"]!.GetValue<int>());
        }
    }

    // randomTargetIdx is read by position against idxList
    [Fact]
    public void MixedIdWithRandomTargetIdxIsSliced()
    {
        var ledger = new Dictionary<int, int> { [14] = 130141030, [2] = 121134010 };
        var ul = Reveal("""{"uList":[{"idxList":[14,2],"from":0,"to":20,"isSelf":1,"randomTargetIdx":[3,4]}]}""", ledger)["uList"]!.AsArray();
        Assert.Equal(2, ul.Count);
        Assert.Equal("[14]", ul[0]!["idxList"]!.ToJsonString());
        Assert.Equal(130141030, ul[0]!["cardId"]!.GetValue<int>());
        Assert.Equal("[3]", ul[0]!["randomTargetIdx"]!.ToJsonString());
        Assert.Equal("[2]", ul[1]!["idxList"]!.ToJsonString());
        Assert.Equal(121134010, ul[1]!["cardId"]!.GetValue<int>());
        Assert.Equal("[4]", ul[1]!["randomTargetIdx"]!.ToJsonString());
    }

    [Fact]
    public void MagnoliasTwoFilterSummonIsSliced()
    {
        var ledger = new Dictionary<int, int> { [7] = 111211030, [6] = 100211010 };
        var ul = Reveal("""
            {"playIdx":24,"type":20,
             "uList":[{"idxList":[7,6],"from":0,"to":20,"isSelf":1,"skill":"24|30|0","randomTargetIdx":[0,1]}]}
            """, ledger)["uList"]!.AsArray();
        Assert.Equal(2, ul.Count);
        Assert.Equal((7, 111211030, "[0]"), (ul[0]!["idxList"]![0]!.GetValue<int>(), ul[0]!["cardId"]!.GetValue<int>(), ul[0]!["randomTargetIdx"]!.ToJsonString()));
        Assert.Equal((6, 100211010, "[1]"), (ul[1]!["idxList"]![0]!.GetValue<int>(), ul[1]!["cardId"]!.GetValue<int>(), ul[1]!["randomTargetIdx"]!.ToJsonString()));
        Assert.All(ul, e => Assert.Equal("24|30|0", e!["skill"]!.GetValue<string>()));
    }

    // A position past the end reads as -1 on the receiver, the same as no key at all
    [Fact]
    public void AShortRandomTargetIdxLeavesTheRestWithout()
    {
        var ledger = new Dictionary<int, int> { [14] = 130141030, [2] = 121134010 };
        var ul = Reveal("""{"uList":[{"idxList":[14,2],"from":0,"to":20,"isSelf":1,"randomTargetIdx":[3]}]}""", ledger)["uList"]!.AsArray();
        Assert.Equal("[3]", ul[0]!["randomTargetIdx"]!.ToJsonString());
        Assert.Null(ul[1]!["randomTargetIdx"]);
    }

    // -99 is the shortage sentinel
    [Fact]
    public void MixedIdWithAnUnknownIndexIsDeclined()
    {
        var ledger = new Dictionary<int, int> { [14] = 130141030 };
        var ul = Reveal("""{"uList":[{"idxList":[14,-99],"from":0,"to":20,"isSelf":1}]}""", ledger)["uList"]!.AsArray();
        Assert.Single(ul);
        Assert.Null(ul[0]!["cardId"]);
    }

    // The first entry's cardId is latched for accelerate, so the order has to hold
    [Fact]
    public void OtherEntriesKeepTheirOrderAroundASplit()
    {
        var ledger = new Dictionary<int, int> { [14] = 130141030, [2] = 121134010 };
        var ul = Reveal("""
            {"uList":[{"idxList":[5],"from":10,"to":30,"isSelf":1,"cardId":111},
                      {"idxList":[14,2],"from":0,"to":20,"isSelf":1},
                      {"idxList":[6],"from":10,"to":30,"isSelf":1,"cardId":222}]}
            """, ledger)["uList"]!.AsArray();
        Assert.Equal(4, ul.Count);
        Assert.Equal(111, ul[0]!["cardId"]!.GetValue<int>());
        Assert.Equal(130141030, ul[1]!["cardId"]!.GetValue<int>());
        Assert.Equal(121134010, ul[2]!["cardId"]!.GetValue<int>());
        Assert.Equal(222, ul[3]!["cardId"]!.GetValue<int>());
    }

    [Fact]
    public void UnknownIndexIsDeclined()
    {
        var body = Reveal("""{"uList":[{"idxList":[77],"from":0,"to":20,"isSelf":1}]}""", Ledger);
        Assert.Null(body["uList"]!.AsArray()[0]!["cardId"]);
    }

    [Fact]
    public void NoUListIsANoOp()
    {
        Assert.Null(Reveal("""{"playIdx":3}""", Ledger)["uList"]);
    }

    [Theory]
    [InlineData(30)]  // Cemetery
    [InlineData(40)]  // Banish
    [InlineData(80)]  // Reservation
    public void AnyHiddenZoneArrivingOnTheFieldIsRevealed(int from)
    {
        var body = Reveal($$"""{"uList":[{"idxList":[2],"from":{{from}},"to":20,"isSelf":1}]}""", Ledger);
        Assert.Equal(113131030, body["uList"]!.AsArray()[0]!["cardId"]!.GetValue<int>());
    }

    // InjectKnownCard already names a card played out of hand
    [Fact]
    public void HandToFieldIsLeftToTheNormalPlayPath()
    {
        var body = Reveal("""{"playIdx":2,"uList":[{"idxList":[2],"from":10,"to":20,"isSelf":1}]}""", Ledger);
        Assert.Null(body["uList"]!.AsArray()[0]!["cardId"]);
    }

    // No play names this one, so the peer would summon a dummy
    [Fact]
    public void AnEffectSummonFromHandIsRevealed()
    {
        var body = Reveal("""{"uList":[{"idxList":[2],"from":10,"to":20,"isSelf":1}]}""", Ledger);
        Assert.Equal(113131030, body["uList"]!.AsArray()[0]!["cardId"]!.GetValue<int>());
    }

    [Fact]
    public void AnotherCardOutOfHandDuringAPlayIsRevealed()
    {
        var body = Reveal("""{"playIdx":9,"uList":[{"idxList":[2],"from":10,"to":20,"isSelf":1}]}""", Ledger);
        Assert.Equal(113131030, body["uList"]!.AsArray()[0]!["cardId"]!.GetValue<int>());
    }

    [Theory]
    [InlineData(30)]  // Cemetery
    [InlineData(40)]  // Banish
    public void ArrivingInHandIsNeverRevealed(int from)
    {
        var body = Reveal($$"""{"uList":[{"idxList":[2],"from":{{from}},"to":10,"isSelf":1}]}""", Ledger);
        Assert.Null(body["uList"]!.AsArray()[0]!["cardId"]);
    }

    [Fact]
    public void MissingFromIsDeclined()
    {
        var body = Reveal("""{"uList":[{"idxList":[2],"to":20,"isSelf":1}]}""", Ledger);
        Assert.Null(body["uList"]!.AsArray()[0]!["cardId"]);
    }

    [Fact]
    public void EntombingFromHandIsRevealed()
    {
        var body = Reveal("""{"uList":[{"idxList":[2],"from":10,"to":30,"isSelf":1}]}""", Ledger);
        Assert.Equal(113131030, body["uList"]!.AsArray()[0]!["cardId"]!.GetValue<int>());
    }

    [Fact]
    public void ReanimatingOutOfTheCemeteryIsRevealed()
    {
        var body = Reveal("""{"uList":[{"idxList":[2],"from":30,"to":20,"isSelf":1}]}""", Ledger);
        Assert.Equal(113131030, body["uList"]!.AsArray()[0]!["cardId"]!.GetValue<int>());
    }

    [Fact]
    public void BanishingFromHandIsRevealed()
    {
        var body = Reveal("""{"uList":[{"idxList":[2],"from":10,"to":40,"isSelf":1}]}""", Ledger);
        Assert.Equal(113131030, body["uList"]!.AsArray()[0]!["cardId"]!.GetValue<int>());
    }

    [Fact]
    public void AHandPlayOntoTheFieldIsStillLeftAlone()
    {
        var body = Reveal("""{"playIdx":2,"type":30,"uList":[{"idxList":[2],"from":10,"to":20,"isSelf":1}]}""", Ledger);
        Assert.Null(body["uList"]!.AsArray()[0]!["cardId"]);
    }

    [Theory]
    [InlineData(0)]   // Deck
    [InlineData(50)]  // None
    [InlineData(80)]  // Reservation
    public void APrivateDestinationIsStillDeclined(int to)
    {
        var body = Reveal($$"""{"uList":[{"idxList":[2],"from":10,"to":{{to}},"isSelf":1}]}""", Ledger);
        Assert.Null(body["uList"]!.AsArray()[0]!["cardId"]);
    }

    [Theory]
    [InlineData(70)]  // Riding
    [InlineData(90)]  // Unite
    public void ArrivingOnABoardUnitIsRevealed(int to)
    {
        var body = Reveal($$"""{"uList":[{"idxList":[2],"from":10,"to":{{to}},"isSelf":1}]}""", Ledger);
        Assert.Equal(113131030, body["uList"]!.AsArray()[0]!["cardId"]!.GetValue<int>());
    }

    static JsonArray Stated(string json, Dictionary<int, int> ledger, Dictionary<int, int> addLife)
    {
        var body = JsonNode.Parse(json)!.AsObject();
        BattleHub.InjectSummonedCardIds(body, ix => ledger.GetValueOrDefault(ix), state: (ix, id, _, entry) =>
        {
            if (addLife.TryGetValue(ix, out var life)) entry["addLife"] = life;
        });
        return body["uList"]!.AsArray();
    }

    // The receiver applies one set of stats per row
    [Fact]
    public void TwoCopiesWithDifferentDeckBuffsAreSplit()
    {
        var ul = Stated("""{"uList":[{"idxList":[2,28],"from":0,"to":20,"isSelf":1,"skill":"9|129|0","randomTargetIdx":[0,1]}]}""",
            Ledger, new() { [2] = 2 });
        Assert.Equal(2, ul.Count);
        Assert.Equal(("[2]", 2, "[0]"), (ul[0]!["idxList"]!.ToJsonString(), ul[0]!["addLife"]!.GetValue<int>(), ul[0]!["randomTargetIdx"]!.ToJsonString()));
        Assert.Equal(("[28]", "[1]"), (ul[1]!["idxList"]!.ToJsonString(), ul[1]!["randomTargetIdx"]!.ToJsonString()));
        Assert.Null(ul[1]!["addLife"]);
        Assert.All(ul, e => Assert.Equal(113131030, e!["cardId"]!.GetValue<int>()));
    }

    [Fact]
    public void TwoCopiesWithTheSameDeckBuffsStayOneRow()
    {
        var ul = Stated("""{"uList":[{"idxList":[2,28],"from":0,"to":20,"isSelf":1,"skill":"9|129|0"}]}""",
            Ledger, new() { [2] = 2, [28] = 2 });
        var e = Assert.Single(ul)!;
        Assert.Equal("[2,28]", e["idxList"]!.ToJsonString());
        Assert.Equal((113131030, 2), (e["cardId"]!.GetValue<int>(), e["addLife"]!.GetValue<int>()));
    }

    // A card from anywhere but the deck or hand comes onto the field as a new one
    [Theory]
    [InlineData(0, true)]
    [InlineData(10, true)]
    [InlineData(30, false)]
    [InlineData(40, false)]
    public void OnlyACardOutOfTheDeckOrHandIsStated(int from, bool stated)
    {
        var ul = Stated($$"""{"uList":[{"idxList":[2],"from":{{from}},"to":20,"isSelf":1}]}""", Ledger, new() { [2] = 2 });
        Assert.Equal(stated, ul[0]!["addLife"] is not null);
        Assert.Equal(113131030, ul[0]!["cardId"]!.GetValue<int>());
    }

    static List<string> Declines(string json, Dictionary<int, int> ledger)
    {
        var said = new List<string>();
        BattleHub.InjectSummonedCardIds(JsonNode.Parse(json)!.AsObject(),
            ix => ledger.TryGetValue(ix, out var c) ? c : 0,
            (from, to, idx, why) => said.Add($"{from}->{to} idx={idx}: {why}"));
        return said;
    }

    // 60 is FusionIngredient, which is declined for now
    [Fact]
    public void AnUnhandledDestinationSaysSo()
    {
        Assert.Single(Declines("""{"uList":[{"idxList":[2],"from":20,"to":60,"isSelf":1}]}""", Ledger));
    }

    [Fact]
    public void AnUnnamedPublicArrivalSaysSo()
    {
        var said = Declines("""{"uList":[{"idxList":[77],"from":30,"to":20,"isSelf":1}]}""", Ledger);
        Assert.Single(said);
        Assert.Contains("77", said[0]);
    }

    [Theory]
    [InlineData(10, 20)]   // a summon out of hand
    [InlineData(0, 10)]    // a draw
    [InlineData(0, 20)]    // a direct summon
    public void TheRoutesThatWorkStayQuiet(int from, int to)
    {
        Assert.Empty(Declines($$"""{"uList":[{"idxList":[2],"from":{{from}},"to":{{to}},"isSelf":1}]}""", Ledger));
    }
}
