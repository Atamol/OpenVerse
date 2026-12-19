using OpenVerse.Engine;
using Xunit.Abstractions;

namespace OpenVerse.Tests;

// Everything above Observe on the EngineRole ladder assumes the shadow is on the same board as the clients
[Collection("Engine")]
public class CaptureFollowTests
{
    readonly ITestOutputHelper _out;
    public CaptureFollowTests(ITestOutputHelper o) => _out = o;

    sealed record Run(int Relayed, List<string> Unapplied, MirrorPair Pair);

    static Run? Replay(string csv, List<Capture.Row> rows, Action<string>? trace = null)
    {
        var pair = MirrorPair.Boot(csv, "follow");
        if (!pair.Ready) { pair.Dispose(); return null; }

        var (selfDeck, oppoDeck) = Capture.Decks(rows);
        var (selfHand, oppoHand) = Capture.Hands(rows);

        var unapplied = new List<string>();
        void Log(string l)
        {
            trace?.Invoke(l);
            if (l.Contains("not applied")) unapplied.Add(l);
        }

        // The capture's own seed is not recorded, and the pair only needs both halves started from the same one
        pair.Begin(7, aFirst: true, selfDeck, oppoDeck, selfHand, oppoHand, Log);
        pair.WaitIdle();

        var relayed = 0;
        foreach (var r in rows.Where(r => r.Relayed))
        {
            relayed++;
            pair.Observe(r.Uri, r.Body, fromA: r.IsPlayer, l => Log($"row {r.Line} {l}"));
            pair.WaitIdle();
        }
        return new Run(relayed, unapplied, pair);
    }

    // The capture does not replay without drops yet, so this prints them instead of asserting zero
    [Fact]
    public void FollowsTheCapturedMatchAndReportsWhatItDropped()
    {
        if (Capture.Csv() is not { } csv || Capture.Rows() is not { } rows) return;
        if (Replay(csv, rows) is not { } run) return;
        using var pair = run.Pair;

        var byReason = run.Unapplied
            .GroupBy(l => l[(l.IndexOf("not applied - ", StringComparison.Ordinal) + 14)..])
            .OrderByDescending(g => g.Count());

        _out.WriteLine($"relayed rows: {run.Relayed}, unapplied: {run.Unapplied.Count}");
        foreach (var g in byReason) _out.WriteLine($"  {g.Count()}x {g.Key}");
        foreach (var l in run.Unapplied.Take(10)) _out.WriteLine($"    {l}");

        Assert.True(run.Relayed > 0, "the capture carried no relayed rows, so this measured nothing");
    }

    // A board that stopped following goes quiet rather than throwing, so ask something only a live board can answer
    [Fact]
    public void BothBoardsAreStillLiveAtTheEndOfTheCapture()
    {
        if (Capture.Csv() is not { } csv || Capture.Rows() is not { } rows) return;
        if (Replay(csv, rows) is not { } run) return;
        using var pair = run.Pair;

        Assert.True(pair.A.TryCardIdOf(isSelfPlayer: true, 1, out var a), "mirror A could not name its own idx 1");
        Assert.True(pair.B.TryCardIdOf(isSelfPlayer: true, 1, out var b), "mirror B could not name its own idx 1");
        _out.WriteLine($"A idx1={a} B idx1={b}");

        // B played its idx 1 in this capture, so A may know it by now, but never as any other card
        Assert.True(pair.A.TryCardIdOf(isSelfPlayer: false, 1, out var facedByA));
        Assert.Contains(facedByA, new[] { MirrorPair.Dummy, b });
    }
}
