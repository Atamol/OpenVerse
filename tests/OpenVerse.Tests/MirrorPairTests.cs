using System.Text.Json.Nodes;
using OpenVerse.Engine;

namespace OpenVerse.Tests;

[Collection("Engine")]
public class MirrorPairTests
{
    static string? Csv() => Fixtures.CardMasterCsv();

    static int[] DeckA() => Enumerable.Repeat(101334020, 40).ToArray();
    static int[] DeckB() => Enumerable.Repeat(113131030, 40).ToArray();

    // With OPENVERSE_ENGINE_TWIN=0 a board answers nothing until it has seen a TurnStart
    static MirrorPair? Pair(string csv)
    {
        var p = MirrorPair.Boot(csv, "test");
        if (!p.Ready) { p.Dispose(); return null; }
        p.Begin(7, aFirst: true, DeckA(), DeckB(), [1, 2, 3], [1, 2, 3], _ => { });
        p.Observe("TurnStart", JsonNode.Parse("""{"turn":1,"isSelf":1}""")!.AsObject(), fromA: true, _ => { });
        p.WaitIdle();
        return p;
    }

    [Fact]
    public void EachMirrorHoldsItsOwnDeck()
    {
        if (Csv() is not { } csv) return;
        using var p = Pair(csv);
        if (p is null) return;

        Assert.True(p.A.TryCardIdOf(isSelfPlayer: true, 1, out var a));
        Assert.True(p.B.TryCardIdOf(isSelfPlayer: true, 1, out var b));

        Assert.Equal(101334020, a);
        Assert.Equal(113131030, b);
    }

    [Fact]
    public void EachMirrorFacesDummiesNotTheRealOpponent()
    {
        if (Csv() is not { } csv) return;
        using var p = Pair(csv);
        if (p is null) return;

        Assert.True(p.A.TryCardIdOf(isSelfPlayer: false, 1, out var seenByA));
        Assert.True(p.B.TryCardIdOf(isSelfPlayer: false, 1, out var seenByB));

        Assert.Equal(MirrorPair.Dummy, seenByA);
        Assert.Equal(MirrorPair.Dummy, seenByB);
    }

    [Fact]
    public void TheTwoBoardsAreNotTheSameBoard()
    {
        if (Csv() is not { } csv) return;
        using var p = Pair(csv);
        if (p is null) return;

        Assert.True(p.A.TryCardIdOf(isSelfPlayer: true, 1, out var a));
        Assert.True(p.B.TryCardIdOf(isSelfPlayer: true, 1, out var b));
        Assert.NotEqual(a, b);
    }

    [Fact]
    public void ActorAndReceiverAreOppositeEnds()
    {
        if (Csv() is not { } csv) return;
        using var p = Pair(csv);
        if (p is null) return;

        Assert.Same(p.A, p.Actor(fromA: true));
        Assert.Same(p.B, p.Receiver(fromA: true));
        Assert.Same(p.B, p.Actor(fromA: false));
        Assert.Same(p.A, p.Receiver(fromA: false));
    }

    [Fact]
    public void SpinIsZeroWhileTheCursorsAgree()
    {
        if (Csv() is not { } csv) return;
        using var p = Pair(csv);
        if (p is null) return;

        Assert.True(p.TrySpin(fromA: true, out var spin), "neither cursor was readable");
        Assert.Equal(0, spin);
    }

    [Fact]
    public void ProjectsACardOffTheActorsBoard()
    {
        if (Csv() is not { } csv) return;
        using var p = Pair(csv);
        if (p is null) return;

        Assert.True(p.TryProject(fromA: true, 1, out var entry), "the actor's board projected nothing");
        Assert.Equal(101334020, (int)entry["cardId"]!);
        Assert.Equal(1, (int)entry["idx"]!);
        Assert.True(entry.ContainsKey("cost"), "a projection with no cost is the whole problem restated");
    }

    [Fact]
    public void OneMessageIsSelfToOneMirrorAndPeerToTheOther()
    {
        if (Csv() is not { } csv) return;
        using var p = Pair(csv);
        if (p is null) return;

        var seen = new List<string>();
        p.Observe("TurnStart", JsonNode.Parse("""{"turn":1,"isSelf":1}""")!.AsObject(), fromA: true, seen.Add);
        Assert.True(p.WaitIdle());

        Assert.DoesNotContain(seen, l => l.Contains("not applied"));
    }
}
