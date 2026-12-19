using System.Reflection;
using System.Runtime.CompilerServices;
using OpenVerse.Battle;
using OpenVerse.Common;

namespace OpenVerse.Tests;

// The client draws deck slots in order and never shuffles, so the draw order is all up to the relay
[Collection("Sqlite")]
public class DeckShuffleTests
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
        SetAuto(s, "RemoteIp", "");
        sessions.Add(s);
        return s;
    }

    // A deck of one repeated card would pass every test here
    static BattleHub NewHub(out SessionManager sessions)
    {
        sessions = new SessionManager();
        var db = Path.Combine(Path.GetTempPath(), $"ov-shuf-{Guid.NewGuid():N}.db");
        var decks = new BattleDeckStore(db);
        foreach (var owner in new[] { true, false })
            decks.Set(new BattleDeck
            {
                RoomId = "room1",
                IsOwner = owner,
                CardIds = [.. Enumerable.Range(0, 40).Select(i => 100111010 + i * 10)],
            });
        return new BattleHub(sessions, decks, new(), new());
    }

    static int[] Deck(BattleHub hub, Session s) =>
        (int[])typeof(BattleHub).GetMethod("ShuffledDeckFor", MF)!.Invoke(hub, [s])!;

    // same as Matched
    static void StartBattle(BattleHub hub, params Session[] players)
    {
        var seeds = (System.Collections.IDictionary)typeof(BattleHub).GetField("_deckSeed", MF)!.GetValue(hub)!;
        var shuffled = (System.Collections.IDictionary)typeof(BattleHub).GetField("_shuffled", MF)!.GetValue(hub)!;
        var roll = typeof(BattleHub).GetMethod("RollSeed", BindingFlags.NonPublic | BindingFlags.Static)!;
        var key = typeof(BattleHub).GetMethod("DeckKey", MF)!;
        foreach (var p in players)
        {
            seeds[key.Invoke(hub, [p])!] = roll.Invoke(null, null)!;
            shuffled.Remove(p.Id);
        }
    }

    [Fact]
    public void TheSameMatchKeepsOneOrderHoweverOftenItIsAsked()
    {
        var hub = NewHub(out var sessions);
        var a = MakeSession(sessions, "sessA", "room1", "1001");
        StartBattle(hub, a);

        Assert.Equal(Deck(hub, a), Deck(hub, a));
    }

    [Fact]
    public void AReconnectKeepsTheDeckItWasDealt()
    {
        var hub = NewHub(out var sessions);
        var a = MakeSession(sessions, "sessA", "room1", "1001");
        StartBattle(hub, a);
        var before = Deck(hub, a);

        sessions.Remove(a);
        var reconnected = MakeSession(sessions, "sessA-again", "room1", "1001");
        Assert.Equal(before, Deck(hub, reconnected));
    }

    // A copied install sends the same cached viewer id for both players
    [Fact]
    public void TwoPlayersSharingACachedViewerIdStillGetTheirOwnOrder()
    {
        var hub = NewHub(out var sessions);
        var a = MakeSession(sessions, "sessA", "room1", "100000001");
        var b = MakeSession(sessions, "sessB", "room1", "100000001");
        StartBattle(hub, a, b);

        Assert.NotEqual(Deck(hub, a), Deck(hub, b));
    }

    [Fact]
    public void ARematchInTheSameRoomDealsADifferentOrder()
    {
        var hub = NewHub(out var sessions);
        var a = MakeSession(sessions, "sessA", "room1", "1001");
        StartBattle(hub, a);
        var first = Deck(hub, a);

        var again = MakeSession(sessions, "sessA-2", "room1", "1001");
        StartBattle(hub, again);

        Assert.NotEqual(first, Deck(hub, again));
    }

    [Fact]
    public void TwoPlayersInOneRoomDoNotShareAnOrder()
    {
        var hub = NewHub(out var sessions);
        var a = MakeSession(sessions, "sessA", "room1", "1001");
        var b = MakeSession(sessions, "sessB", "room1", "1002");
        StartBattle(hub, a, b);

        Assert.NotEqual(Deck(hub, a), Deck(hub, b));
    }
}
