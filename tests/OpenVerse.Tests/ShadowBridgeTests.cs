using System.Text.Json.Nodes;
using OpenVerse.Engine;

namespace OpenVerse.Tests;

// The server calls the engine host by reflection, so a compile proves nothing about those calls
[Collection("Engine")]
public class ShadowBridgeTests
{
    static string? Csv() => Fixtures.CardMasterCsv();

    static int[] Deck() =>
        Enumerable.Range(0, 40).Select(i => new[] { 100011010, 900011080, 100011020, 100011030 }[i % 4]).ToArray();

    [Fact]
    public void ReachesTheNet48HostAndStartsAMatch()
    {
        if (Csv() is not { } csv) return;
        Assert.True(ShadowBridge.Init(csv), ShadowBridge.Failure);

        var lines = new List<string>();
        ShadowBridge.Begin(7, playerFirst: true, Deck(), Deck(), new[] { 1, 2, 3 }, new[] { 1, 2, 3 }, lines.Add);
        Assert.True(ShadowBridge.WaitIdle(), "the shadow worker never caught up");

        Assert.True(lines.Any(l => l.Contains("observing")), string.Join(" | ", lines));
        ShadowBridge.End((_, _) => { });
        Assert.True(ShadowBridge.WaitIdle());
    }

    [Fact]
    public void SwallowsMessagesItCannotMakeSenseOf()
    {
        if (Csv() is not { } csv) return;
        Assert.True(ShadowBridge.Init(csv), ShadowBridge.Failure);
        ShadowBridge.Begin(7, playerFirst: true, Deck(), Deck(), new[] { 1, 2, 3 }, new[] { 1, 2, 3 }, _ => { });
        Assert.True(ShadowBridge.WaitIdle());

        var junk = new[]
        {
            JsonNode.Parse("""{"type":30,"playIdx":1,"isSelf":1}""")!.AsObject(),
            JsonNode.Parse("""{"type":21,"playIdx":1,"isSelf":1,"targetList":[]}""")!.AsObject(),
            JsonNode.Parse("""{"type":"not a number","playIdx":null}""")!.AsObject(),
            JsonNode.Parse("""{}""")!.AsObject(),
            JsonNode.Parse("""{"type":999999,"playIdx":-1,"isSelf":7,"targetList":[{"vid":"x"}]}""")!.AsObject(),
        };
        foreach (var j in junk)
        {
            ShadowBridge.Observe("PlayActions", j, isPlayer: true, _ => { });
            ShadowBridge.Observe("NotAUriAtAll", j, isPlayer: false, _ => { });
        }
        Assert.True(ShadowBridge.WaitIdle(), "the worker died on a message it could not parse");

        string state = "";
        ShadowBridge.End((_, s) => state = s);
        Assert.True(ShadowBridge.WaitIdle());
        Assert.Contains("life=", state);
    }

    [Fact]
    public void ReportsABoardItCanRead()
    {
        if (Csv() is not { } csv) return;
        Assert.True(ShadowBridge.Init(csv), ShadowBridge.Failure);

        ShadowBridge.Begin(7, playerFirst: true, Deck(), Deck(), new[] { 1, 2, 3 }, new[] { 1, 2, 3 }, _ => { });
        Assert.True(ShadowBridge.WaitIdle());

        int verdict = -1;
        string state = "";
        ShadowBridge.End((v, s) => { verdict = v; state = s; });
        Assert.True(ShadowBridge.WaitIdle());

        Assert.Contains("life=20", state);
        Assert.Contains("hand=3", state);
        Assert.Contains("deck=37", state);
        // NotFinish
        Assert.Equal(0, verdict);
    }
}
