using System.Text.Json.Nodes;
using OpenVerse.Battle;
using OpenVerse.Common;

namespace OpenVerse.Tests;

// The client sends targetList but reads isSelf only out of oppoTargetList
public class TargetListNormalizeTests
{
    static JsonObject Norm(string json)
    {
        var body = JsonNode.Parse(json)!.AsObject();
        BattleHub.NormalizeTargetList(body);
        return body;
    }

    const string SelfTarget = """
        {"playIdx":35,"targetList":[{"targetIdx":12,"isSelf":1,"selectSkillIndex":[1],"skillIndex":[1]}],"type":31}
        """;

    [Fact]
    public void TargetListIsRenamedToOppoTargetList()
    {
        var body = Norm(SelfTarget);
        Assert.Null(body["targetList"]);
        Assert.NotNull(body["oppoTargetList"]);
    }

    // With both keys there, dictionary order could pick the parse that loses isSelf
    [Fact]
    public void OriginalKeyIsRemovedNotCopied()
    {
        Assert.False(Norm(SelfTarget).ContainsKey("targetList"));
    }

    // This renames the key and must never flip isSelf
    [Fact]
    public void EntriesSurviveUntouched()
    {
        var e = Norm(SelfTarget)["oppoTargetList"]!.AsArray()[0]!.AsObject();
        Assert.Equal(12, e["targetIdx"]!.GetValue<int>());
        Assert.Equal(1, e["isSelf"]!.GetValue<int>());
        Assert.Equal("[1]", e["selectSkillIndex"]!.ToJsonString());
        Assert.Equal("[1]", e["skillIndex"]!.ToJsonString());
    }

    [Fact]
    public void VidIsNeverInjected()
    {
        var e = Norm(SelfTarget)["oppoTargetList"]!.AsArray()[0]!.AsObject();
        Assert.False(e.ContainsKey("vid"));
    }

    [Fact]
    public void NoTargetListIsANoOp()
    {
        var body = Norm("""{"playIdx":3,"type":30}""");
        Assert.Null(body["oppoTargetList"]);
        Assert.Equal(3, body["playIdx"]!.GetValue<int>());
    }

    const int FusionCard = 820744030;

    static JsonObject Vouched(string json) =>
        BattleHub.VouchForFusion(JsonNode.Parse(json)!.AsObject(), id => id == FusionCard ? 1 : -1);

    // Without the entry the receiver never draws for this card, and both clients are out of step from there on
    [Fact]
    public void APlainPlayOfAFusionCardNamesTheFusionSkill()
    {
        var wire = Vouched("""{"playIdx":5,"type":30,"knownList":[{"idx":5,"cardId":820744030}]}""");
        Assert.Equal("""[{"skillIndex":[1]}]""", wire["oppoTargetList"]!.ToJsonString());
    }

    [Theory]
    [InlineData("""{"playIdx":5,"type":30,"knownList":[{"idx":5,"cardId":100011010}]}""")]
    [InlineData("""{"playIdx":5,"type":40,"knownList":[{"idx":5,"cardId":820744030}]}""")]
    [InlineData("""{"playIdx":5,"type":30,"knownList":[{"idx":7,"cardId":820744030}]}""")]
    public void OtherPlaysStayAsTheyAre(string json) => Assert.Null(Vouched(json)["oppoTargetList"]);

    [Fact]
    public void OnlyCardsThatCheckTheRestOfTheHandHaveOne()
    {
        if (Fixtures.DataDir() is not { } dir) return;
        var costs = CardCostMap.Load(dir);
        Assert.Equal(1, costs[FusionCard].FusionSkill);
        // an ordinary fusion card
        Assert.Equal(-1, costs[121114010].FusionSkill);
    }
}
