using OpenVerse.Engine;

namespace OpenVerse.Tests;

// battleCode weighs each hand card by its slot, so a hand in index order reads as drifted at the first TurnEnd
[Collection("Engine")]
public class MulliganBoardTests
{
    static string? Csv() => Fixtures.CardMasterCsv();

    static int[] DeckA() => Enumerable.Repeat(101334020, 40).ToArray();
    static int[] DeckB() => Enumerable.Repeat(113131030, 40).ToArray();

    static Dictionary<string, string> Board(ShadowMirror m)
    {
        Assert.True(m.TryBoard(out var text), $"{m.Name} did not answer");
        return text.Split('\n').Select(l => l.Split('=', 2)).ToDictionary(p => p[0], p => p[1]);
    }

    // A clicked position 2 and then 0, so idx 4 went to 2 and idx 5 to 0
    [Fact]
    public void EachBoardHoldsTheHandsInPositionOrder()
    {
        using var legacy = LegacyEngine.Pin();
        if (Csv() is not { } csv) return;
        using var p = MirrorPair.Boot(csv, "mulligan");
        if (!p.Ready) return;
        p.Begin(7, aFirst: true, DeckA(), DeckB(), [5, 2, 4], [1, 2, 3], _ => { }, aSwap: [3, 1], bSwap: []);
        Assert.True(p.WaitIdle());

        var a = Board(p.A);
        var b = Board(p.B);
        Assert.Equal("5 2 4", a["self.handOrder"]);
        Assert.Equal("1 2 3", a["enemy.handOrder"]);
        Assert.Equal("1 2 3", b["self.handOrder"]);
        Assert.Equal("5 2 4", b["enemy.handOrder"]);
        foreach (var board in new[] { a, b })
        {
            Assert.Equal("37", board["self.deck"]);
            Assert.Equal("37", board["enemy.deck"]);
        }
    }

    [Fact]
    public void AHandWithoutASwapIsDealtInTheOrderGiven()
    {
        using var legacy = LegacyEngine.Pin();
        if (Csv() is not { } csv) return;
        using var p = MirrorPair.Boot(csv, "mulligan");
        if (!p.Ready) return;
        p.Begin(7, aFirst: true, DeckA(), DeckB(), [4, 2, 3], [1, 2, 3], _ => { });
        Assert.True(p.WaitIdle());

        Assert.Equal("4 2 3", Board(p.A)["self.handOrder"]);
        Assert.Equal("4 2 3", Board(p.B)["enemy.handOrder"]);
    }
}
