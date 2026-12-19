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
        _handler = new RoomHandler(_rooms, new UserStore(), _decks, _battleDecks);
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
