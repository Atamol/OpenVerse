using System.Reflection;
using System.Text.Json.Nodes;
using OpenVerse.Engine;

namespace OpenVerse.Tests;

[Collection("Engine")]
public class ShadowLifetimeTests
{
    static string? Csv() => Fixtures.CardMasterCsv();

    static int[] Deck() =>
        Enumerable.Range(0, 40).Select(i => new[] { 100011010, 900011080, 100011020, 100011030 }[i % 4]).ToArray();

    // The host lives in its own load context, so loading it by path would give another copy with its own statics
    static Type Reconciler()
    {
        var host = (Type?)typeof(ShadowMirror).GetField("_host", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(ShadowBridge.Primary)
                   ?? throw new InvalidOperationException("the bridge has no host");
        return host.Assembly.GetType("ShadowReconciler")
               ?? throw new InvalidOperationException("ShadowReconciler not found in the host");
    }

    // HashSet<int> carries ICollection<int>, not the non-generic one
    static int Census(Type t, string field) =>
        ((System.Collections.IEnumerable)t.GetField(field, BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!)
            .Cast<object>().Count();

    static void Play(bool isPlayer) =>
        ShadowBridge.Observe("PlayActions",
            JsonNode.Parse("""{"type":30,"playIdx":1,"isSelf":1,"orderList":[{"move":{"idx":[1],"isSelf":1,"from":10,"to":30}}]}""")!.AsObject(),
            isPlayer, _ => { });

    // A census left over from the last battle makes the reconciler refuse evictions this one needs
    [Fact]
    public void TheIndexCensusDoesNotSurviveIntoTheNextBattle()
    {
        using var legacy = LegacyEngine.Pin();
        if (Csv() is not { } csv) return;
        Assert.True(ShadowBridge.Init(csv), ShadowBridge.Failure);
        var rec = Reconciler();

        ShadowBridge.Begin(7, playerFirst: true, Deck(), Deck(), [1, 2, 3], [1, 2, 3], _ => { });
        Play(isPlayer: true);
        Play(isPlayer: false);
        Assert.True(ShadowBridge.WaitIdle());
        var seen = Census(rec, "SeenSelf") + Census(rec, "SeenOppo");
        Assert.True(seen > 0, "the first battle never populated the census, so this test proves nothing");

        ShadowBridge.End((_, _) => { });
        Assert.True(ShadowBridge.WaitIdle());

        ShadowBridge.Begin(9, playerFirst: false, Deck(), Deck(), [4, 5, 6], [4, 5, 6], _ => { });
        Assert.True(ShadowBridge.WaitIdle());
        Assert.Equal(0, Census(rec, "SeenSelf") + Census(rec, "SeenOppo"));

        ShadowBridge.End((_, _) => { });
        Assert.True(ShadowBridge.WaitIdle());
    }

    [Fact]
    public void ABattleLeftOpenIsEvictedAndSaidSoOutLoud()
    {
        if (Csv() is not { } csv) return;
        Assert.True(ShadowBridge.Init(csv), ShadowBridge.Failure);

        ShadowBridge.Begin(7, playerFirst: true, Deck(), Deck(), [1, 2, 3], [1, 2, 3], _ => { });
        Assert.True(ShadowBridge.WaitIdle());

        var lines = new List<string>();
        ShadowBridge.Begin(9, playerFirst: false, Deck(), Deck(), [4, 5, 6], [4, 5, 6], lines.Add);
        Assert.True(ShadowBridge.WaitIdle());

        Assert.Contains(lines, l => l.Contains("never closed"));
        Assert.Contains(lines, l => l.Contains("observing"));

        ShadowBridge.End((_, _) => { });
        Assert.True(ShadowBridge.WaitIdle());
    }
}
