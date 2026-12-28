using System.Text.Json;
using Microsoft.Data.Sqlite;
using OpenVerse.Api;
using OpenVerse.Common;

namespace OpenVerse.Tests;

[Collection("Sqlite")]
public class LeaderClassTests : IDisposable
{
    const string Owner = "udid-owner";

    readonly string _dbPath;
    readonly DeckStore _decks;
    readonly BattleDeckStore _battleDecks;
    readonly RoomStore _rooms;
    readonly RoomHandler _handler;

    public LeaderClassTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"ov-leader-{Guid.NewGuid():N}.db");
        _decks = new DeckStore(_dbPath);
        _battleDecks = new BattleDeckStore(_dbPath);
        _rooms = new RoomStore();
        _handler = new RoomHandler(_rooms, new UserStore(), _decks.Get, _battleDecks);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { File.Delete(_dbPath); } catch { }
    }

    // The 100,000s digit is the class
    static int[] MixedDeck() =>
        [.. Enumerable.Repeat(100711010, 30), .. Enumerable.Repeat(100811010, 10)];

    string StartBattle(int storedClass, int[] cards, int skin = 0, int[]? randomSkins = null)
    {
        _decks.Save(new Deck
        {
            UserKey = Owner, DeckNo = 1, Format = 2, ClassId = storedClass, CardIdArray = cards,
            LeaderSkinId = skin, IsRandomLeaderSkin = randomSkins is not null, LeaderSkinIdList = randomSkins ?? [],
        });
        var room = _rooms.Create(Owner, 1, 1, 2, 0, false, false);
        _handler.Handle("/shadowverse/open_room/set_deck", """{"deck_no":1}""", Owner);
        _handler.Handle("/shadowverse/open_room_battle/do_matching", "{}", Owner);
        return room.RoomId;
    }

    [Fact]
    public void TheLeaderIsTheClassTheDeckRecorded()
    {
        var roomId = StartBattle(storedClass: 8, MixedDeck());
        var written = _battleDecks.Get(roomId, isOwner: true);
        Assert.NotNull(written);
        Assert.Equal(8, written!.ClassId);
        Assert.Equal(8, written.CharaId);
    }

    [Fact]
    public void AnOfficialStarterCanBeTakenIntoARoom()
    {
        int[] cards = [.. Enumerable.Repeat(100411010, 40)];
        var decks = new DeckHandler(_decks, [new(4, cards)]);
        var handler = new RoomHandler(_rooms, new UserStore(), decks.Find, _battleDecks);
        var room = _rooms.Create(Owner, 1, 1, 2, 0, false, false);
        using var list = JsonDocument.Parse(decks.Handle("/shadowverse/open_room/deck_list", """{"deck_format":2}""", Owner));
        var number = list.RootElement.GetProperty("default_deck_list")[0].GetProperty("deck_no").GetInt32();

        handler.Handle("/shadowverse/open_room/set_deck", $"{{\"deck_no\":{number}}}", Owner);
        handler.Handle("/shadowverse/open_room_battle/do_matching", "{}", Owner);

        var written = _battleDecks.Get(room.RoomId, isOwner: true);
        Assert.NotNull(written);
        Assert.Equal(cards, written.CardIds);
        Assert.Equal((4, 4), (written.ClassId, written.CharaId));
    }

    [Theory]
    [InlineData(false, 100411010)]
    [InlineData(true, 100711010)]
    public void ADeckThatChangesWhileTheRoomWaitsIsStillThere(bool deleted, int card)
    {
        _decks.Save(new Deck { UserKey = Owner, DeckNo = 1, Format = 2, ClassId = 7, CardIdArray = [.. Enumerable.Repeat(100711010, 40)] });
        var room = _rooms.Create(Owner, 1, 1, 2, 0, false, false);
        _handler.Handle("/shadowverse/open_room/set_deck", """{"deck_no":1}""", Owner);
        if (deleted) _decks.Delete(Owner, 1);
        else _decks.Save(new Deck { UserKey = Owner, DeckNo = 1, Format = 2, ClassId = 4, CardIdArray = [.. Enumerable.Repeat(card, 40)] });
        _handler.Handle("/shadowverse/open_room_battle/do_matching", "{}", Owner);
        Assert.Equal(Enumerable.Repeat(card, 40), _battleDecks.Get(room.RoomId, isOwner: true)?.CardIds);
    }

    // 4602 and 4102 are Royal skins in the client's class_chara_master
    [Fact]
    public void TheSkinTheDeckChoseIsTheLeader()
    {
        var written = _battleDecks.Get(StartBattle(storedClass: 2, MixedDeck(), skin: 4602), isOwner: true)!;
        Assert.Equal(2, written.ClassId);
        Assert.Equal(4602, written.CharaId);
    }

    [Fact]
    public void ARandomDeckRollsOneOfItsSkins()
    {
        int[] skins = [4102, 4602];
        var roomId = StartBattle(storedClass: 2, MixedDeck(), skin: 4102, randomSkins: skins);
        Assert.Contains(_battleDecks.Get(roomId, isOwner: true)!.CharaId, skins);
    }

    [Fact]
    public void TheCardMajorityDoesNotOverrideIt()
    {
        // 30 of the 40 cards are class 7, so a card count would return that
        var roomId = StartBattle(storedClass: 8, MixedDeck());
        Assert.NotEqual(7, _battleDecks.Get(roomId, isOwner: true)!.ClassId);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(8)]
    public void EverySingleClassDeckKeepsItsOwnLeader(int cls)
    {
        var roomId = StartBattle(cls, [.. Enumerable.Repeat(100011010 + cls * 100000, 40)]);
        Assert.Equal(cls, _battleDecks.Get(roomId, isOwner: true)!.ClassId);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(9)]
    [InlineData(-1)]
    public void AnUnrecordedClassFallsBackToTheCards(int stored)
    {
        var roomId = StartBattle(stored, MixedDeck());
        Assert.Equal(7, _battleDecks.Get(roomId, isOwner: true)!.ClassId);
    }
}
