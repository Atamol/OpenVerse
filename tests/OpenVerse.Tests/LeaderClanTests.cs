using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using OpenVerse.Battle;
using OpenVerse.Common;
using OpenVerse.Engine;

namespace OpenVerse.Tests;

[Collection("Engine")]
public class LeaderClanTests
{
    const int Lucius = 128041010;   // レジェンドティーチャー・ルシウス
    const int Ghost = 900511020;    // ゴースト
    const int Necro = 5, Vampire = 6;
    const BindingFlags MF = BindingFlags.NonPublic | BindingFlags.Instance;

    static MirrorPair? Boot(string csv, string name)
    {
        var p = MirrorPair.Boot(csv, name);
        if (p.Ready) return p;
        p.Dispose();
        return null;
    }

    static int[] Deck() => Enumerable.Repeat(MirrorPair.Dummy, 40).ToArray();

    static string? Line(ShadowMirror m, string key) =>
        m.TryBoard(out var text) ? text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith(key + "="))?[(key.Length + 1)..] : null;

    static void Observe(MirrorPair p, string uri, string json, bool fromA)
    {
        p.Observe(uri, JsonNode.Parse(json)!.AsObject(), fromA, _ => { });
        p.WaitIdle();
    }

    static string TurnStart(params int[] draw) =>
        $$$"""{"orderList":[{"playerParam":{"isSelf":1,"maxPP":1}},{"trigger":{"isSelf":1,"turnStartRestore":1}},{"trigger":{"isSelf":0,"turnDamageFromUnit":0}},{"move":{"idx":[{{{string.Join(",", draw)}}}],"isSelf":1,"from":0,"to":10}}],"turnState":0}""";

    static void Turn(MirrorPair p, bool fromA, params int[] draw)
    {
        Observe(p, "TurnStart", TurnStart(draw), fromA);
        Observe(p, "TurnEndActions", """{"orderList":[{"trigger":{"isSelf":1,"maxAtk":0}}],"turnState":0}""", fromA);
        Observe(p, "TurnEnd", """{"type":0,"cemetery":[0,0],"turnState":0}""", fromA);
    }

    static void AssertLeaders(MirrorPair p, int a, int b)
    {
        Assert.Equal($"{a}", Line(p.A, "self.clan"));
        Assert.Equal($"{b}", Line(p.A, "enemy.clan"));
        Assert.Equal($"{b}", Line(p.B, "self.clan"));
        Assert.Equal($"{a}", Line(p.B, "enemy.clan"));
    }

    [Fact]
    public void EveryClanBuildsABoardWithTheLeadersItWasGiven()
    {
        if (Fixtures.CardMasterCsv() is not { } csv) return;
        using var p = Boot(csv, "leaders-all");
        if (p is null) return;

        for (int clan = 1; clan <= 8; clan++)
        {
            p.Begin(7, aFirst: true, Deck(), Deck(), [1, 2, 3], [1, 2, 3], _ => { }, aClan: clan, bClan: 9 - clan);
            Assert.True(p.WaitIdle());
            AssertLeaders(p, clan, 9 - clan);
            p.End((_, _, _) => { });
            Assert.True(p.WaitIdle());
        }

        // With no leaders given the boot pair comes back, not the last match's
        p.Begin(7, aFirst: true, Deck(), Deck(), [1, 2, 3], [1, 2, 3], _ => { });
        Assert.True(p.WaitIdle());
        foreach (var m in new[] { p.A, p.B })
        {
            Assert.Equal("1", Line(m, "self.clan"));
            Assert.Equal("2", Line(m, "enemy.clan"));
        }
    }

    // For a Necromancer leader ルシウス summons two ゴースト and gives no PP back
    [Fact]
    public void LuciusTakesTheBranchOfTheRealLeaderOnBothBoards()
    {
        using var legacy = LegacyEngine.Pin();
        if (Fixtures.CardMasterCsv() is not { } csv) return;
        using var p = Boot(csv, "leaders-lucius");
        if (p is null) return;
        var deckA = Deck();
        deckA[26] = Lucius;
        p.Begin(7, aFirst: true, deckA, Deck(), [1, 2, 3], [1, 2, 3], _ => { }, aClan: Necro, bClan: Vampire);
        Turn(p, fromA: true, 27);
        Turn(p, fromA: false, 4, 5);
        Turn(p, fromA: true, 4);
        Turn(p, fromA: false, 6);
        Observe(p, "TurnStart", TurnStart(5), fromA: true);

        Observe(p, "PlayActions", """{"playIdx":27,"orderList":[{"move":{"idx":[27],"isSelf":1,"from":10,"to":20}},{"playerParam":{"isSelf":1,"addPP":1}}],"type":30,"turnState":0,"knownList":[{"idx":27,"cardId":128041010,"isSelf":0,"is_open":1,"cost":3}]}""", fromA: true);

        static int Ghosts(string? field) => (field ?? "").Split(' ').Count(c => c.Split(':') is [_, var id, ..] && id == $"{Ghost}");
        Assert.Equal(2, Ghosts(Line(p.A, "self.field")));
        Assert.Equal(2, Ghosts(Line(p.B, "enemy.field")));
        Assert.Equal("0", Line(p.A, "self.pp"));
        Assert.Equal("0", Line(p.B, "enemy.pp"));
        Assert.True(p.B.TryLastVerdict(out var verdict, out var passed));
        Assert.True(passed, verdict);
    }

    static Session Seat(SessionManager sessions, string id, string viewer)
    {
        var s = (Session)RuntimeHelpers.GetUninitializedObject(typeof(Session));
        void Set(string prop, object val) => typeof(Session).GetField($"<{prop}>k__BackingField", MF)!.SetValue(s, val);
        Set("Id", id);
        Set("BattleId", "leaders-room");
        Set("ViewerId", viewer);
        Set("RemoteIp", "");
        Set("Redraws", new Dictionary<int, int>());
        sessions.Add(s);
        return s;
    }

    [Fact]
    public void BeginShadowGivesEachBoardItsSeatsLeader()
    {
        if (Fixtures.CardMasterCsv() is not { } csv) return;
        Assert.True(ShadowBridge.Init(csv), ShadowBridge.Failure);
        var sessions = new SessionManager();
        var store = new BattleDeckStore(Path.Combine(Path.GetTempPath(), $"ov-leaders-{Guid.NewGuid():N}.db"));
        var hub = new BattleHub(sessions, store);
        var owner = Seat(sessions, "owner", "1");
        var guest = Seat(sessions, "guest", "2");
        foreach (var (s, clan, isOwner) in new[] { (owner, Necro, true), (guest, Vampire, false) })
        {
            store.Set(new BattleDeck { RoomId = "leaders-room", IsOwner = isOwner, ClassId = clan, CharaId = clan, CardIds = Deck() });
            typeof(BattleHub).GetMethod("PinSeat", MF)!.Invoke(hub, [s, isOwner]);
        }

        try
        {
            typeof(BattleHub).GetMethod("BeginShadow", MF)!.Invoke(hub, [owner, guest]);
            var pair = ShadowBridge.For("leaders-room");
            Assert.NotNull(pair);
            Assert.True(pair!.WaitIdle());
            AssertLeaders(pair, Necro, Vampire);
        }
        finally { ShadowBridge.Release("leaders-room"); }
    }
}
