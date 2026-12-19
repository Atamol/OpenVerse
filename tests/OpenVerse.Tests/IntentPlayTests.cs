using System.Text.Json.Nodes;
using OpenVerse.Engine;

namespace OpenVerse.Tests;

// A client runs its own action through OperateMgr and never receives it, and the two paths use StableRandom differently
[Collection("Engine")]
public class IntentPlayTests
{
    static string? Csv() => Fixtures.CardMasterCsv();

    // a 1 PP 1/1 with no targeting
    const int Plain = 100011010;
    static int[] Deck() => Enumerable.Repeat(Plain, 40).ToArray();

    static MirrorPair? Started(string csv)
    {
        var p = MirrorPair.Boot(csv, "intent");
        if (!p.Ready) { p.Dispose(); return null; }
        p.Begin(7, aFirst: true, Deck(), Deck(), [1, 2, 3], [1, 2, 3], _ => { });
        p.Observe("TurnStart", JsonNode.Parse("""{"turn":1,"isSelf":1}""")!.AsObject(), fromA: true, _ => { });
        p.WaitIdle();
        return p;
    }

    [Fact]
    public void TheActorsBoardCanPlayItsOwnCardThroughOperateMgr()
    {
        if (Csv() is not { } csv) return;
        using var p = Started(csv);
        if (p is null) return;

        var ok = p.A.TryPlayByIntent(1, [], [], out var why);
        p.WaitIdle();

        Assert.True(ok, $"the intent seam refused a plain hand play: {why}");
    }

    [Fact]
    public void AnIndexNotInHandIsRefusedWithAReason()
    {
        if (Csv() is not { } csv) return;
        using var p = Started(csv);
        if (p is null) return;

        Assert.False(p.A.TryPlayByIntent(999, [], [], out var why));
        Assert.Contains("999", why);
    }

    [Fact]
    public void ATargetThatIsNotOnTheBoardIsRefused()
    {
        if (Csv() is not { } csv) return;
        using var p = Started(csv);
        if (p is null) return;

        Assert.False(p.A.TryPlayByIntent(1, [999], [], out var why));
        Assert.Contains("target", why);
    }

    [Fact]
    public void IntentDrivingIsOffUnlessAskedFor()
    {
        if (Environment.GetEnvironmentVariable("OPENVERSE_ENGINE_INTENT") is not null) return;
        Assert.False(MirrorPair.IntentDriven);
    }
}
