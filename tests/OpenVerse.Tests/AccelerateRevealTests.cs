using System.Text.Json.Nodes;
using OpenVerse.Battle;
using OpenVerse.Common;

namespace OpenVerse.Tests;

public class AccelerateRevealTests
{
    static readonly Dictionary<int, int> Results = new()
    {
        [120841010] = 800844080, [120841011] = 800844081, [128141030] = 800144100, [120031020] = 800034040,
    };

    static JsonObject Peer(JsonObject body) => BattleHub.AccelerateForPeer(body, id => Results.GetValueOrDefault(id));

    const string Spine = """
        {"playIdx":36,"keyAction":[{"type":2,"cardId":120841010}],
         "orderList":[{"metamorphose":{"idx":[36],"isSelf":1,"after":{"cardId":800844080}}}],"type":30,"turnState":0,
         "knownList":[{"idx":36,"cardId":120841010,"isSelf":0,"is_open":1},{"idx":41,"cardId":900841010,"isSelf":0,"is_open":1}]}
        """;

    // The receiver latches the first card it reads as the accelerate result, so uList may not come first
    const string RootedHand = """
        {"playIdx":38,"keyAction":[{"type":2,"cardId":128141030}],"orderList":[],
         "uList":[{"idxList":[33],"from":0,"to":20,"isSelf":1,"skill":"33|61|0","cardId":129131030}],"type":31,"turnState":0,
         "knownList":[{"idx":38,"cardId":128141030,"isSelf":0,"is_open":1,"spellboost":1},{"idx":33,"cardId":129131030,"isSelf":0,"is_open":1}]}
        """;

    [Fact]
    public void ThePeerGetsTheResultIdAndKeepsTheRest()
    {
        var wire = Peer(JsonNode.Parse(Spine)!.AsObject());
        var k0 = wire["knownList"]![0]!;
        Assert.Equal(800844080, k0["cardId"]!.GetValue<int>());
        Assert.Equal(36, k0["idx"]!.GetValue<int>());
        Assert.Equal(900841010, wire["knownList"]![1]!["cardId"]!.GetValue<int>());
    }

    [Fact]
    public void ThePremiumHandCardGetsThePremiumResult()
    {
        var body = JsonNode.Parse(Spine.Replace("120841010}]", "120841011}]").Replace("\"cardId\":120841010,", "\"cardId\":120841011,"))!.AsObject();
        Assert.Equal(800844081, Peer(body)["knownList"]![0]!["cardId"]!.GetValue<int>());
    }

    // With the twin off the actor's board takes this body, so it has to keep the hand card's id
    [Fact]
    public void TheRelayCopyIsLeftAlone()
    {
        var body = JsonNode.Parse(Spine)!.AsObject();
        var wire = Peer(body);
        Assert.NotSame(body, wire);
        Assert.Equal(120841010, body["knownList"]![0]!["cardId"]!.GetValue<int>());
    }

    [Fact]
    public void UListMovesBehindKnownList()
    {
        var wire = Peer(JsonNode.Parse(RootedHand)!.AsObject());
        var keys = wire.Select(kv => kv.Key).ToList();
        Assert.True(keys.IndexOf("keyAction") < keys.IndexOf("knownList"));
        Assert.True(keys.IndexOf("knownList") < keys.IndexOf("uList"));
        Assert.Equal(129131030, wire["uList"]![0]!["cardId"]!.GetValue<int>());
        Assert.Equal(1, wire["knownList"]![0]!["spellboost"]!.GetValue<int>());
    }

    // The receiver keeps the Accelerated card as transformBeforeCardId and skips the Choice after it
    [Fact]
    public void AChoiceAfterAnAccelerateDoesNotReplaceTheHandId()
    {
        var body = JsonNode.Parse("""
            {"playIdx":12,"keyAction":[{"type":2,"cardId":120031020},{"type":1,"cardId":800034040,"selectCard":[114031020]}],
             "type":30,"knownList":[{"idx":12,"cardId":120031020,"isSelf":0,"is_open":1}]}
            """)!.AsObject();
        Assert.Equal(800034040, Peer(body)["knownList"]![0]!["cardId"]!.GetValue<int>());
    }

    [Fact]
    public void AnOrdinaryPlayIsPassedThrough()
    {
        var body = JsonNode.Parse("""{"playIdx":5,"type":30,"knownList":[{"idx":5,"cardId":120841010,"isSelf":0}]}""")!.AsObject();
        Assert.Same(body, Peer(body));
        var choice = JsonNode.Parse("""
            {"playIdx":5,"type":30,"keyAction":[{"type":1,"cardId":129834010,"selectCard":[900841010]}],
             "knownList":[{"idx":5,"cardId":129834010,"isSelf":0}]}
            """)!.AsObject();
        Assert.Same(choice, Peer(choice));
    }

    // knownList holds condition rows only here, and uList behind it would make the receiver's list[0] throw
    [Fact]
    public void WithoutThePlayEntryNothingChanges()
    {
        var body = JsonNode.Parse("""
            {"playIdx":36,"keyAction":[{"type":2,"cardId":120841010}],"type":30,
             "uList":[{"idxList":[3],"from":0,"to":20,"isSelf":1}],
             "knownList":[{"idx":36,"skillIdx":1,"skillCount":1,"activate":1}]}
            """)!.AsObject();
        Assert.Same(body, Peer(body));
    }

    [Fact]
    public void WithNoResultIdUListStillMovesBehindKnownList()
    {
        var body = JsonNode.Parse(RootedHand)!.AsObject();
        var wire = BattleHub.AccelerateForPeer(body, _ => 0);
        var keys = wire.Select(kv => kv.Key).ToList();
        Assert.True(keys.IndexOf("knownList") < keys.IndexOf("uList"));
        Assert.Equal(128141030, wire["knownList"]![0]!["cardId"]!.GetValue<int>());
    }

    [Fact]
    public void AConditionRowAheadOfThePlayEntryIsSkipped()
    {
        var body = JsonNode.Parse("""
            {"playIdx":36,"keyAction":[{"type":2,"cardId":120841010}],"type":30,
             "knownList":[{"idx":7,"skillIdx":1,"skillCount":1,"activate":1},{"idx":36,"cardId":120841010,"isSelf":0}]}
            """)!.AsObject();
        var kl = Peer(body)["knownList"]!.AsArray();
        Assert.Null(kl[0]!["cardId"]);
        Assert.Equal(800844080, kl[1]!["cardId"]!.GetValue<int>());
    }

    [Fact]
    public void AnUnknownCardIsPassedThroughAndSaysSo()
    {
        var said = new List<string>();
        var body = JsonNode.Parse(Spine.Replace("120841010", "199999999"))!.AsObject();
        Assert.Same(body, BattleHub.AccelerateForPeer(body, _ => 0, said.Add));
        Assert.Single(said);
    }

    [Theory]
    [InlineData("card_id=800844080,card_id=900811100:900811090:900811080", false, 800844080)]
    [InlineData("card_id=800844080,card_id=900811100:900811090:900811080", true, 800844081)]
    [InlineData("none,card_id=800544030,card_id=800544040//card_id=1", false, 800544030)]
    [InlineData("//card_id=800544030", false, 800544030)]
    [InlineData("card_id=1:2,card_id=800544030", false, 0)]
    [InlineData("none", false, 0)]
    public void MutationAfterReadsTheFirstCardIdOfTheNormalHalf(string option, bool foil, int expected)
    {
        Assert.Equal(expected, CardCostMap.MutationAfter(option, foil));
    }

    [Fact]
    public void TheMasterGivesSpineItsResult()
    {
        if (Fixtures.DataDir() is not { } dir) return;
        var costs = CardCostMap.Load(dir);
        Assert.Equal(800844080, costs[120841010].MutationAfterId);
        Assert.Equal(800844081, costs[120841011].MutationAfterId);
        Assert.Equal(800634010, costs[109631010].MutationAfterId);
    }
}
