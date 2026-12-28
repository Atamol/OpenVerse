using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using OpenVerse.Battle;
using OpenVerse.Common;

namespace OpenVerse.Tests;

// Nobody reports a natural lethal in time, so the relay calls it off the leader life it tracks
[Collection("Sqlite")]
public class NaturalFinishTests
{
    const BindingFlags MF = BindingFlags.NonPublic | BindingFlags.Instance;

    static void SetAuto(object obj, string prop, object val) =>
        obj.GetType().GetField($"<{prop}>k__BackingField", MF)!.SetValue(obj, val);

    static Session MakeSession(SessionManager sessions, string id, string battleId, string viewerId)
    {
        var s = (Session)RuntimeHelpers.GetUninitializedObject(typeof(Session));
        SetAuto(s, "Id", id);
        SetAuto(s, "BattleId", battleId);
        SetAuto(s, "ViewerId", viewerId);
        sessions.Add(s);
        return s;
    }

    sealed class Rig
    {
        public BattleHub Hub = null!;
        public Session A = null!, B = null!;

        static object Field(BattleHub h, string name) => typeof(BattleHub).GetField(name, MF)!.GetValue(h)!;

        public void Hold(Session s, int reporterCode, int peerCode) =>
            typeof(BattleHub).GetMethod("HoldVerdict", MF)!.Invoke(Hub, [s, reporterCode, peerCode]);

        public void Sent(Session s, string order) =>
            typeof(BattleHub).GetMethod("TrackVitals", MF)!.Invoke(Hub, [s, new JsonObject { ["orderList"] = JsonNode.Parse(order) }]);

        public void TurnOf(Session s) =>
            ((System.Collections.Concurrent.ConcurrentDictionary<string, Session>)Field(Hub, "_turnOwner"))[s.BattleId] = s;

        public (int, int)? Outcome(Session s) => ((int, int)?)typeof(BattleHub).GetMethod("Outcome", MF)!.Invoke(Hub, [s]);

        public int HeldCount => ((System.Collections.IDictionary)Field(Hub, "_pendingFinish")).Count;

        // set right before BattleFinish goes out
        public bool Decided => ((System.Collections.IDictionary)Field(Hub, "_finished")).Count > 0;
    }

    static Rig NewRig()
    {
        var sessions = new SessionManager();
        var db = Path.Combine(Path.GetTempPath(), $"ov-fin-{Guid.NewGuid():N}.db");
        var hub = new BattleHub(sessions, new BattleDeckStore(db), new(), new());
        return new Rig
        {
            Hub = hub,
            A = MakeSession(sessions, "sessA", "battle1", "1001"),
            B = MakeSession(sessions, "sessB", "battle1", "1002"),
        };
    }

    [Fact]
    public void LethalDoesNotEndTheMatchOnTheSpot()
    {
        var r = NewRig();
        r.Hold(r.A, 101, 102);

        Assert.Equal(1, r.HeldCount);
        Assert.False(r.Decided);
    }

    // The player who is not on turn reports the end
    [Theory]
    [InlineData("[{\"deckOut\":{\"isSelf\":1}}]", 103, 104)]
    [InlineData("[{\"deckOut\":{\"isSelf\":0}}]", 104, 103)]
    // Spartacus turns a deck-out into a win for the player who played him
    [InlineData("[{\"reverseDeckOut\":{\"isSelf\":1}},{\"deckOut\":{\"isSelf\":1}}]", 104, 103)]
    [InlineData("[{\"reverseDeckOut\":{\"isSelf\":0}},{\"deckOut\":{\"isSelf\":0}}]", 103, 104)]
    [InlineData("[{\"reverseDeckOut\":{\"isSelf\":0}},{\"deckOut\":{\"isSelf\":1}}]", 103, 104)]
    [InlineData("[{\"specialWin\":{\"isSelf\":1}}]", 108, 107)]
    // Both decks run out at once, in A's turn
    [InlineData("[{\"deckOut\":{\"isSelf\":1}},{\"deckOut\":{\"isSelf\":0}}]", 103, 104)]
    [InlineData("[{\"reverseDeckOut\":{\"isSelf\":1}},{\"deckOut\":{\"isSelf\":1}},{\"deckOut\":{\"isSelf\":0}}]", 104, 103)]
    [InlineData("[{\"reverseDeckOut\":{\"isSelf\":0}},{\"deckOut\":{\"isSelf\":1}},{\"deckOut\":{\"isSelf\":0}}]", 103, 104)]
    [InlineData("[{\"playerParam\":{\"isSelf\":0,\"damage\":20}}]", 102, 101)]
    [InlineData("[{\"playerParam\":{\"isSelf\":1,\"damage\":20}}]", 101, 102)]
    public void TheReportSaysThatItEndedAndTheBoardSaysWhoLost(string sentByA, int toB, int toA)
    {
        var r = NewRig();
        r.TurnOf(r.A);
        r.Sent(r.A, sentByA);

        Assert.Equal((toB, toA), r.Outcome(r.B));
    }

    [Fact]
    public void ABoardWithoutALoserSaysSo()
    {
        var r = NewRig();
        r.Sent(r.A, """[{"playerParam":{"isSelf":0,"damage":19}}]""");

        Assert.Null(r.Outcome(r.B));
    }

    [Fact]
    public void HoldsOneVerdictPerBattle()
    {
        var r = NewRig();
        r.Hold(r.A, 101, 102);
        r.Hold(r.B, 102, 101);

        Assert.Equal(1, r.HeldCount);
    }
}
