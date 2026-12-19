using System.Text.Json.Nodes;
using OpenVerse.Battle;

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
        Assert.False(e.ContainsKey("vid"));  // The receiver's handler is null in live play, so a vid would throw
    }

    [Fact]
    public void NoTargetListIsANoOp()
    {
        var body = Norm("""{"playIdx":3,"type":30}""");
        Assert.Null(body["oppoTargetList"]);
        Assert.Equal(3, body["playIdx"]!.GetValue<int>());
    }
}
