using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using OpenVerse.Battle;
using OpenVerse.Common;

namespace OpenVerse.Tests;

// A fusion sends no move record for its ingredients, and the peer drops the fusion when it reads one as a placeholder
[Collection("Sqlite")]
public class FusionRevealTests
{
    const BindingFlags MF = BindingFlags.NonPublic | BindingFlags.Instance;

    static void SetAuto(object obj, string prop, object val) =>
        obj.GetType().GetField($"<{prop}>k__BackingField", MF)!.SetValue(obj, val);

    sealed class Rig
    {
        public BattleHub Hub = null!;
        public Session A = null!;

        public Dictionary<int, int> Ledger =>
            (Dictionary<int, int>)typeof(BattleHub).GetMethod("LedgerFor", MF)!.Invoke(Hub, [A])!;

        public JsonArray? Reveal(string json)
        {
            var body = JsonNode.Parse(json)!.AsObject();
            typeof(BattleHub).GetMethod("InjectKnownCard", MF)!.Invoke(Hub, [A, "PlayActions", body]);
            return body["knownList"] as JsonArray;
        }
    }

    static Rig NewRig()
    {
        var sessions = new SessionManager();
        var db = Path.Combine(Path.GetTempPath(), $"ov-fuse-{Guid.NewGuid():N}.db");
        var s = (Session)RuntimeHelpers.GetUninitializedObject(typeof(Session));
        SetAuto(s, "Id", "sessA");
        SetAuto(s, "BattleId", "battle1");
        SetAuto(s, "ViewerId", "1001");
        SetAuto(s, "RemoteIp", "");
        sessions.Add(s);
        var r = new Rig { Hub = new BattleHub(sessions, new BattleDeckStore(db), new(), new()), A = s };
        r.Ledger[5] = 119241030;
        r.Ledger[1] = 121231010;
        r.Ledger[2] = 114241010;
        return r;
    }

    const string Fusion = """
        {"uri":"PlayActions","type":40,"playIdx":5,
         "keyAction":[{"type":4,"cardId":119241030,"selectCard":[121231010]}],
         "orderList":[{"fusion":{"idx":[5],"isSelf":1,"ingredients":[1],"attachTarget":"119241030|2|0"}}],
         "oppoTargetList":[{"targetIdx":1,"isSelf":1}]}
        """;

    [Fact]
    public void TheFusionIngredientIsNamed()
    {
        var list = NewRig().Reveal(Fusion);

        Assert.NotNull(list);
        Assert.Equal(2, list!.Count);
        Assert.Contains(list, e => e!["idx"]!.GetValue<int>() == 1 && e["cardId"]!.GetValue<int>() == 121231010);
    }

    [Fact]
    public void TheDestinationPassAloneWouldHaveMissedIt()
    {
        var body = JsonNode.Parse(Fusion)!.AsObject();
        Assert.DoesNotContain(body["orderList"]!.AsArray(), o => o!.AsObject().ContainsKey("move"));
    }

    [Fact]
    public void APeerSideTargetIsNotRevealed()
    {
        var list = NewRig().Reveal("""
            {"uri":"PlayActions","type":31,"playIdx":5,
             "oppoTargetList":[{"targetIdx":2,"isSelf":0,"selectSkillIndex":[1]}]}
            """)!;

        Assert.Single(list);
    }

    [Fact]
    public void AnActorSideTargetOnAnyPlayIsNamed()
    {
        var list = NewRig().Reveal("""
            {"uri":"PlayActions","type":31,"playIdx":5,
             "oppoTargetList":[{"targetIdx":2,"isSelf":1}]}
            """)!;

        Assert.Equal(2, list.Count);
        Assert.Equal(114241010, list[1]!["cardId"]!.GetValue<int>());
    }

    [Fact]
    public void ThePlayedCardIsNotNamedTwice()
    {
        var list = NewRig().Reveal("""
            {"uri":"PlayActions","type":40,"playIdx":5,
             "oppoTargetList":[{"targetIdx":5,"isSelf":1}],
             "orderList":[{"fusion":{"idx":[5],"isSelf":1,"ingredients":[5]}}]}
            """)!;

        Assert.Single(list);
    }

    // An unresolved deck is padded with the filler, so stating it would name a card nobody knows
    [Fact]
    public void TheFillerIsNeverStated()
    {
        var r = NewRig();
        r.Ledger[1] = OpenVerse.Engine.MirrorPair.Dummy;
        var list = r.Reveal(Fusion)!;

        Assert.Single(list);
    }
}
