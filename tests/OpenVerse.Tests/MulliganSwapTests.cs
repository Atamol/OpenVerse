using System.Reflection;
using System.Text.Json.Nodes;
using OpenVerse.Battle;
using OpenVerse.Common;

namespace OpenVerse.Tests;

[Collection("Sqlite")]
public class MulliganSwapTests
{
    const BindingFlags MF = BindingFlags.NonPublic | BindingFlags.Instance;

    sealed class Rig
    {
        public BattleHub Hub = null!;
        public Session A = null!, B = null!;

        // Without a link the sends stay in the session
        static Session Seat(SessionManager sessions, string viewer)
        {
            var s = new Session(null!, "battle1", viewer);
            sessions.Add(s);
            return s;
        }

        public static Rig New()
        {
            var sessions = new SessionManager();
            var db = Path.Combine(Path.GetTempPath(), $"ov-swap-{Guid.NewGuid():N}.db");
            var r = new Rig { Hub = new BattleHub(sessions, new BattleDeckStore(db), new(), new()) };
            r.A = Seat(sessions, "1001");
            r.B = Seat(sessions, "1002");
            var shuffled = (System.Collections.IDictionary)typeof(BattleHub).GetField("_shuffled", MF)!.GetValue(r.Hub)!;
            shuffled[r.A.Id] = Enumerable.Range(0, 40).Select(i => 100000 + i + 1).ToArray();
            shuffled[r.B.Id] = Enumerable.Range(0, 40).Select(i => 200000 + i + 1).ToArray();
            return r;
        }

        public Task Send(Session s, string json) => Hub.Dispatch(s, "Swap", JsonNode.Parse(json));

        public static List<JsonObject> Sent(Session s)
        {
            var kept = (List<(int Seq, string Json)>)typeof(Session).GetField("_unconfirmed", MF)!.GetValue(s)!;
            var found = kept.Select(m => JsonNode.Parse(m.Json)!.AsObject()).ToList();
            kept.Clear();
            return found;
        }
    }

    static string Cards(JsonObject msg) =>
        string.Join(" ", msg["cards"]!.AsArray().Select(c => $"{c!["pos"]}:{c["idx"]}:{c["cardId"]}"));

    [Fact]
    public async Task TheSwapKeepsTheClickOrderAndAnswersByPosition()
    {
        var r = Rig.New();
        await r.Send(r.A, """{"uri":"Swap","idxList":[3,1],"pubSeq":4,"try":0}""");

        var reply = Assert.Single(Rig.Sent(r.A));
        Assert.Equal("Swap", reply["uri"]!.GetValue<string>());
        Assert.Equal("2:4:100004 0:5:100005", Cards(reply));
        Assert.Equal(new[] { 3, 1 }, r.A.SwapOrder!);
        Assert.Empty(Rig.Sent(r.B));
    }

    // The client keeps the first answer and ignores later ones, so a new roll would leave the peer with other cards
    [Fact]
    public async Task ASecondSwapIsAnsweredWithTheFirstRedraws()
    {
        var r = Rig.New();
        await r.Send(r.A, """{"uri":"Swap","idxList":[3,1],"pubSeq":4,"try":0}""");
        var first = Cards(Assert.Single(Rig.Sent(r.A)));

        await r.Send(r.A, """{"uri":"Swap","idxList":[3,1],"pubSeq":4,"try":1}""");

        Assert.Equal(first, Cards(Assert.Single(Rig.Sent(r.A))));
        Assert.Equal(6, r.A.NextDeckIdx);
        Assert.Equal(new[] { 3, 1 }, r.A.SwapOrder!);
        Assert.Empty(Rig.Sent(r.B));
    }

    [Fact]
    public async Task KeepingAllThreeIsAnsweredWithNoCards()
    {
        var r = Rig.New();
        await r.Send(r.A, """{"uri":"Swap","idxList":[],"pubSeq":4,"try":0}""");

        Assert.Equal("", Cards(Assert.Single(Rig.Sent(r.A))));
        Assert.Empty(r.A.SwapOrder!);
        Assert.True(r.A.MulliganDone);
    }
}
