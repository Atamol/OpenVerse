using System.Text.Json.Nodes;
using OpenVerse.Battle;

namespace OpenVerse.Tests;

// The sender nests selectCard, but the peer's ConvertToListInt reads it flat
public class KeyActionNormalizeTests
{
    static JsonObject Norm(string json)
    {
        var body = JsonNode.Parse(json)!.AsObject();
        BattleHub.NormalizeKeyAction(body);
        return body;
    }

    const string Captured = """
        {"playIdx":30,"keyAction":[{"type":2,"cardId":120031020},{"type":1,"cardId":800034040,"selectCard":{"cardId":[109034010],"open":0}}],"type":30}
        """;

    [Fact]
    public void ChoiceSelectCardBecomesABareArray()
    {
        var e = Norm(Captured)["keyAction"]!.AsArray()[1]!.AsObject();
        Assert.Equal("[109034010]", e["selectCard"]!.ToJsonString());
    }

    [Fact]
    public void OpenIsDroppedWithTheWrapper()
    {
        var e = Norm(Captured)["keyAction"]!.AsArray()[1]!.AsObject();
        Assert.False(e["selectCard"] is JsonObject);
        Assert.Null(e["open"]);
    }

    // The receiver reads transformBeforeCardId in entry order, so the Accelerated entry has to stay ahead of the Choice
    [Fact]
    public void EntryOrderAndOtherFieldsSurvive()
    {
        var ka = Norm(Captured)["keyAction"]!.AsArray();
        Assert.Equal(2, ka[0]!["type"]!.GetValue<int>());
        Assert.Equal(120031020, ka[0]!["cardId"]!.GetValue<int>());
        Assert.Equal(1, ka[1]!["type"]!.GetValue<int>());
        Assert.Equal(800034040, ka[1]!["cardId"]!.GetValue<int>());
    }

    [Fact]
    public void BurialRateCardIdxIsHoistedOntoTheEntry()
    {
        var body = Norm("""{"keyAction":[{"type":6,"selectCard":{"cardIdx":[7,9],"open":1}}]}""");
        var e = body["keyAction"]!.AsArray()[0]!.AsObject();
        Assert.Equal("[7,9]", e["cardIdx"]!.ToJsonString());
        Assert.Null(e["selectCard"]);
    }

    [Fact]
    public void AlreadyFlatIsLeftAlone()
    {
        var body = Norm("""{"keyAction":[{"type":1,"selectCard":[5]}]}""");
        Assert.Equal("[5]", body["keyAction"]!.AsArray()[0]!["selectCard"]!.ToJsonString());
    }

    [Fact]
    public void NoKeyActionIsANoOp()
    {
        Assert.Null(Norm("""{"playIdx":3,"type":30}""")["keyAction"]);
    }
}
