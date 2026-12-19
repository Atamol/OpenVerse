using System.Text.Json;
using Microsoft.Data.Sqlite;
using OpenVerse.Api;
using OpenVerse.Common;

namespace OpenVerse.Tests;

public class RoomLimitTests : IDisposable
{
    readonly string _db = Path.Combine(Path.GetTempPath(), $"ov-limit-{Guid.NewGuid():N}.db");
    readonly RoomStore _rooms = new();
    readonly RoomHandler _handler;
    BattleRooms? _battle;

    public RoomLimitTests() =>
        _handler = new RoomHandler(_rooms, new UserStore(), new DeckStore(_db), new BattleDeckStore(_db), () => _battle);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { File.Delete(_db); } catch { }
    }

    static string Udid(string name) => name.PadLeft(32, '0');

    (int Code, string? Room) Create(string owner)
    {
        var (rc, data) = _handler.Handle("/shadowverse/open_room/create_room", "{}", Udid(owner));
        return (rc, JsonDocument.Parse(data).RootElement.TryGetProperty("room_id", out var id) ? id.GetString() : null);
    }

    static void Age(Room r, int ms) =>
        typeof(Room).GetField("<CreatedAt>k__BackingField", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .SetValue(r, Environment.TickCount64 - ms);

    [Fact]
    public void AFullMachineTurnsTheNextRoomAwayWithTheClientsOwnMessage()
    {
        _battle = new([], [], 2);
        Assert.Equal(1, Create("a").Code);
        Assert.Equal(1, Create("b").Code);
        Assert.Equal((RoomHandler.TooManyRooms, null), Create("c"));
        Assert.Equal(2, _rooms.All.Count());
        Assert.Equal(1, _handler.Handle("/shadowverse/open_room/enter_room", $$"""{"room_id":"{{_rooms.All.First().RoomId}}"}""", Udid("c")).ResultCode);
    }

    [Fact]
    public void NoLimitAndNoAnswerBothLetTheRoomOpen()
    {
        _battle = new(["1", "2", "3"], ["1", "2", "3"], null);
        Assert.Equal(1, Create("a").Code);
        _battle = null;
        Assert.Equal(1, Create("b").Code);
    }

    [Fact]
    public void ARoomIsCountedOnceAndOnlyWhileSomeoneMayBeInIt()
    {
        _battle = new([], [], 1);
        var room = Create("a").Room!;
        Assert.Equal(RoomHandler.TooManyRooms, Create("b").Code);

        _battle = new([room], [room], 2);
        Assert.Equal(1, Create("b").Code);
        _rooms.Close(_rooms.FindByOwner(Udid("b"))!.RoomId);

        Age(_rooms.Get(room)!, 600_000);
        _battle = new([room], [], 1);
        Assert.Equal(RoomHandler.TooManyRooms, Create("b").Code);

        // A client that died never closes its room
        _battle = new([], [], 1);
        Assert.Equal(1, Create("b").Code);
    }

    [Fact]
    public void AClosedRoomGivesItsPlaceBackAtOnce()
    {
        _battle = new([], [], 1);
        var room = Create("a").Room!;
        _handler.Handle("/shadowverse/open_room/close_room", "{}", Udid("a"));
        _battle = new([room], [], 1);
        Assert.Equal(1, Create("b").Code);
    }

    // Anyone can dial the battle server under any room id, and only a battle holds memory
    [Fact]
    public void ARoomOnlyTheBattleServerKnowsCountsWhileItPlays()
    {
        _battle = new(["12345", "23456"], [], 1);
        Assert.Equal(1, Create("a").Code);
        _battle = new(["12345"], ["12345"], 1);
        Assert.Equal(RoomHandler.TooManyRooms, Create("b").Code);
    }

    // The guest may still sit in the room a crashed owner left
    [Fact]
    public void TheOwnersLastRoomMakesWayForTheNext()
    {
        _battle = new([], [], 1);
        var old = Create("a").Room!;
        _battle = new([old], [], 1);
        var (rc, room) = Create("a");
        Assert.Equal(1, rc);
        Assert.Equal(room, Assert.Single(_rooms.All).RoomId);
    }

    [Fact]
    public void TwoAtOnceDoNotBothGetTheLastPlace()
    {
        _battle = new([], [], 5);
        var codes = new System.Collections.Concurrent.ConcurrentBag<int>();
        Parallel.For(0, 20, i => codes.Add(Create($"p{i}").Code));
        Assert.Equal(5, codes.Count(c => c == 1));
    }
}
