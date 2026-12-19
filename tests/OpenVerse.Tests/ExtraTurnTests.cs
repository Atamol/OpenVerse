using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using OpenVerse.Battle;
using OpenVerse.Common;

namespace OpenVerse.Tests;

// The turn goes to whoever gets the Judge echoed back, normally its sender. An extra turn's Judge comes from the
// opponent, so that echo has to go to the caster instead
[Collection("Sqlite")]
public class ExtraTurnTests
{
    const BindingFlags MF = BindingFlags.NonPublic | BindingFlags.Instance;

    static MethodInfo M(string name) => typeof(BattleHub).GetMethod(name, MF)
        ?? throw new MissingMethodException("BattleHub", name);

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

        public void OwnsTheTurn(Session s) =>
            ((System.Collections.IDictionary)typeof(BattleHub).GetField("_turnOwner", MF)!.GetValue(Hub)!)[s.BattleId] = s;

        public Session? TurnGoesTo(Session s) => (Session?)M("TurnGoesTo").Invoke(Hub, [s]);

        public void Play(Session s, JsonObject body) => M("NoteExtraTurn").Invoke(Hub, [s, body]);
    }

    static Rig NewRig()
    {
        var sessions = new SessionManager();
        var db = Path.Combine(Path.GetTempPath(), $"ov-ex-{Guid.NewGuid():N}.db");
        var hub = new BattleHub(sessions, new BattleDeckStore(db), new(), new());
        return new Rig
        {
            Hub = hub,
            A = MakeSession(sessions, "sessA", "battle1", "1001"),
            B = MakeSession(sessions, "sessB", "battle1", "1002"),
        };
    }

    static JsonObject ExtraTurn(int count, int isSelf = 1) => new()
    {
        ["orderList"] = new JsonArray
        {
            new JsonObject { ["move"] = new JsonObject { ["idx"] = new JsonArray { 4 }, ["to"] = 30 } },
            new JsonObject { ["exTurn"] = new JsonObject { ["count"] = count, ["isSelf"] = isSelf } },
        },
    };

    [Fact]
    public void HandsTheTurnToWhoeverDoesNotHaveIt()
    {
        var r = NewRig();
        r.OwnsTheTurn(r.A);
        Assert.Same(r.B, r.TurnGoesTo(r.B));
    }

    [Fact]
    public void DropsARepeatedJudgeFromTheTurnOwner()
    {
        var r = NewRig();
        r.OwnsTheTurn(r.A);
        Assert.Null(r.TurnGoesTo(r.A));
    }

    [Fact]
    public void SendsTheTurnBackToTheCasterWhenTheOpponentJudges()
    {
        var r = NewRig();
        r.OwnsTheTurn(r.A);
        r.Play(r.A, ExtraTurn(1));

        Assert.Same(r.A, r.TurnGoesTo(r.B));
        Assert.Same(r.B, r.TurnGoesTo(r.B));
    }

    [Fact]
    public void CountsEveryGrantedTurn()
    {
        var r = NewRig();
        r.OwnsTheTurn(r.A);
        r.Play(r.A, ExtraTurn(2));

        Assert.Same(r.A, r.TurnGoesTo(r.B));
        Assert.Same(r.A, r.TurnGoesTo(r.B));
        Assert.Same(r.B, r.TurnGoesTo(r.B));
    }

    [Fact]
    public void CreditsTheGrantToTheSideItNames()
    {
        var r = NewRig();
        r.OwnsTheTurn(r.A);
        r.Play(r.A, ExtraTurn(1, isSelf: 0));

        Assert.Same(r.B, r.TurnGoesTo(r.A));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void IgnoresAGrantOfNothing(int count)
    {
        var r = NewRig();
        r.OwnsTheTurn(r.A);
        r.Play(r.A, ExtraTurn(count));

        Assert.Null(r.TurnGoesTo(r.A));
    }
}
