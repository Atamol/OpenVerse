using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using OpenVerse.Common;

namespace OpenVerse.Tests;

[Collection("Sqlite")]
public class DeckSyncTests : IDisposable
{
    static readonly CancellationToken None = CancellationToken.None;

    readonly string _dir = Directory.CreateTempSubdirectory("ov-sync-").FullName;
    readonly DeckStore _host, _here;
    readonly WebApplicationFactory<Program> _app = new();

    public DeckSyncTests()
    {
        Environment.SetEnvironmentVariable("OPENVERSE_DECK_DB", Path.Combine(_dir, "host.db"));
        _host = new(Path.Combine(_dir, "host.db"));
        _here = new(Path.Combine(_dir, "here.db"));
    }

    public void Dispose()
    {
        _app.Dispose();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, true);
    }

    DeckSync Sync(string? player) => new(_here, _app.CreateClient(), () => player);

    static Deck Deck(string player, int no, string name, params int[] cards) =>
        new() { UserKey = player, DeckNo = no, Format = 2, ClassId = 1, DeckName = name, CardIdArray = cards };

    static string[] Names(DeckStore store, string player) => [.. store.List(player).Select(d => d.DeckName).Order()];

    static void Edit(DeckStore store, string name, params int[] cards)
    {
        var deck = store.List("me").Single(d => d.DeckName == name);
        deck.CardIdArray = cards;
        store.Save(deck);
    }

    static int[] Cards(DeckStore store, string name) => store.List("me").Single(d => d.DeckName == name).CardIdArray;

    [Fact]
    public async Task APlayerBringsTheirDecksAndTakesTheChangesBack()
    {
        _here.Save(Deck("me", 1, "kept", 1));
        _here.Save(Deck("me", 2, "edited", 2));
        _here.Save(Deck("me", 3, "dropped", 3));
        var sync = Sync("me");
        await sync.Bring(None);
        Assert.Equal(["dropped", "edited", "kept"], Names(_host, "me"));

        Edit(_host, "edited", 2, 2);
        _host.Delete("me", 3);
        _host.Save(Deck("me", 4, "new", 4));
        await sync.TakeBack(None);

        Assert.Equal(["edited", "kept", "new"], Names(_here, "me"));
        Assert.Equal([2, 2], Cards(_here, "edited"));
    }

    [Fact]
    public async Task ADeckOnlyTheHostHasIsKeptAndADeletedOneStaysAway()
    {
        var old = Deck("me", 1, "from an earlier session", 1);
        var gone = Deck("me", 2, "deleted here", 2);
        _host.Save(old);
        _host.Save(gone);
        _here.Save(Deck("me", 1, "made here", 3));
        gone.DeckNo = 5;
        _here.Save(gone);
        _here.Delete("me", 5);

        await Sync("me").Bring(None);

        string[] both = ["from an earlier session", "made here"];
        Assert.Equal(both, Names(_here, "me"));
        Assert.Equal(both, Names(_host, "me"));
    }

    // 0.4.0 wrote local times into decks.json
    [Fact]
    public void ADeckWithALocalTimeIsNotDoubled()
    {
        _here.Save(Deck("me", 1, "a", 1));
        var same = _here.List("me").Single();
        same.CreatedAt = same.CreatedAt.ToLocalTime();
        _here.Merge("me", [same]);
        Assert.Equal(["a"], Names(_here, "me"));
    }

    [Theory]
    [InlineData(OpenVerse.Common.Deck.StarterName, OpenVerse.Common.Deck.StarterName, false)]
    [InlineData(OpenVerse.Common.Deck.StarterName, OpenVerse.Common.Deck.OldStarterName, false)]
    [InlineData(OpenVerse.Common.Deck.StarterName, OpenVerse.Common.Deck.StarterName, true)]
    public async Task StarterDecksFromTwoHostsAreNotDoubled(string here, string there, bool deletedHere)
    {
        _here.Save(Deck("me", 1, here, 7, 7));
        if (deletedHere) _here.Delete("me", 1);
        _host.Save(Deck("me", 9, there, 7, 7));
        await Sync("me").Bring(None);
        Assert.Equal(deletedHere ? [] : [here], Names(_here, "me"));
    }

    [Fact]
    public async Task DecksMadeOnBothSidesDuringASessionAreAllKept()
    {
        _here.Save(Deck("me", 1, "a", 1));
        var sync = Sync("me");
        await sync.Bring(None);
        _here.Save(Deck("me", 0, "made in the deck builder", 2));
        _host.Save(Deck("me", 0, "made in the game", 3));
        Edit(_here, "a", 1, 1, 1);

        await sync.TakeBack(None);

        Assert.Equal(["a", "made in the deck builder", "made in the game"], Names(_here, "me"));
        Assert.Equal([1, 1, 1], Cards(_here, "a"));
    }

    [Fact]
    public async Task WhatTheDeckBuilderSavesDuringASessionIsInTheGameToo()
    {
        foreach (var name in new[] { "edited", "dropped", "kept" }) _here.Save(Deck("me", 0, name, 1));
        var sync = Sync("me");
        await sync.Bring(None);
        // The game reserved this number for its next deck, and the deck builder takes the same one
        var no = _host.Reserve("me", 2);
        Edit(_here, "edited", 1, 1);
        _here.Delete("me", 2);
        _here.Save(Deck("me", 0, "made in the deck builder", 2));

        await sync.Exchange(None);
        _host.Save(Deck("me", no, "made in the game", 3));
        await sync.Exchange(None);

        string[] all = ["edited", "kept", "made in the deck builder", "made in the game"];
        Assert.Equal(all, Names(_host, "me"));
        Assert.Equal(all, Names(_here, "me"));
        Assert.Equal([1, 1], Cards(_host, "edited"));
        Assert.Equal([3], Cards(_here, "made in the game"));
    }

    [Fact]
    public async Task ADeckThatComesBackUnderAnotherNumberIsNotDoubled()
    {
        _here.Save(Deck("me", 0, "a", 1));
        // a new deck that was opened and never saved
        _here.Reserve("me", 2);
        await Sync("me").Bring(None);
        _host.Save(Deck("me", _host.Reserve("me", 2), "made there", 2));
        await Sync("me").TakeBack(None);
        _here.Reserve("me", 2);
        Assert.NotEqual(_host.List("me")[1].DeckNo, _here.List("me")[1].DeckNo);

        var sync = Sync("me");
        await sync.Bring(None);
        Edit(_here, "made there", 2, 2);
        await sync.Exchange(None);

        Assert.Equal(["a", "made there"], Names(_host, "me"));
        Assert.Equal([2, 2], Cards(_host, "made there"));
    }

    sealed class BeforeEachPost(Action run) : DelegatingHandler
    {
        public int Posts;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
        {
            if (request.Method == HttpMethod.Post && Posts++ >= 0) run();
            return base.SendAsync(request, stop);
        }
    }

    [Fact]
    public async Task ADeckTheGameSavesAtTheSameMomentIsKept()
    {
        _here.Save(Deck("me", 1, "a", 1));
        await Sync("me").Bring(None);

        var game = new BeforeEachPost(() => { Edit(_host, "a", 1, 1, 1); _host.Save(Deck("me", 0, "new", 2)); });
        var sync = new DeckSync(_here, _app.CreateDefaultClient(game), () => "me");
        _here.Save(Deck("me", 0, "b", 3));
        await sync.Exchange(None);
        await sync.TakeBack(None);

        Assert.Equal(["a", "b", "new"], Names(_host, "me"));
        Assert.Equal(["a", "b", "new"], Names(_here, "me"));
        Assert.Equal([1, 1, 1], Cards(_here, "a"));
    }

    [Fact]
    public async Task NothingIsSentToTheHostWhenNothingChangedHere()
    {
        var posts = new BeforeEachPost(() => { });
        var sync = new DeckSync(_here, _app.CreateDefaultClient(posts), () => "me");
        _here.Save(Deck("me", 1, "a", 1));
        await sync.Bring(None);
        await sync.Exchange(None);
        await sync.Exchange(None);
        Assert.Equal(1, posts.Posts);
    }

    [Fact]
    public async Task PuttingDecksInOrderOnOneSideKeepsTheEditsOfTheOther()
    {
        foreach (var name in new[] { "a", "b", "c" }) _here.Save(Deck("me", 0, name, 1));
        var sync = Sync("me");
        await sync.Bring(None);
        Edit(_here, "b", 1, 1, 1);
        _here.Delete("me", 3);
        _host.UpdateOrder("me", 2, [3, 2, 1]);

        await sync.TakeBack(None);

        Assert.Equal(["b", "a"], _here.List("me").Select(d => d.DeckName));
        Assert.Equal([1, 1, 1], Cards(_here, "b"));

        _here.UpdateOrder("me", 2, [1, 2]);
        Edit(_host, "a", 1, 1);
        await sync.Bring(None);

        foreach (var side in new[] { _here, _host })
        {
            Assert.Equal(["a", "b"], side.List("me").Select(d => d.DeckName));
            Assert.Equal([1, 1], Cards(side, "a"));
            Assert.Equal([1, 1, 1], Cards(side, "b"));
        }
    }

    [Fact]
    public async Task ChangesFromASessionThatWasCutOffArriveNextTime()
    {
        _here.Save(Deck("me", 1, "a", 1));
        _here.Save(Deck("me", 2, "b", 2));
        await Sync("me").Bring(None);
        Edit(_host, "a", 1, 1);
        Edit(_host, "b", 2, 2);
        Edit(_here, "b", 2, 2, 2);

        await Sync("me").Bring(None);

        foreach (var side in new[] { _here, _host })
        {
            Assert.Equal([1, 1], Cards(side, "a"));
            Assert.Equal([2, 2, 2], Cards(side, "b"));
        }
    }

    [Fact]
    public async Task DeletingEveryDeckHereDoesNotBringTheHostsCopiesBack()
    {
        _here.Save(Deck("me", 1, "a", 1));
        await Sync("me").Bring(None);
        _here.Delete("me", 1);

        await Sync("me").Bring(None);

        Assert.Empty(Names(_here, "me"));
        Assert.Empty(Names(_host, "me"));
    }

    [Fact]
    public async Task AnEditCountsEvenWhenTheClockOfThatPcIsBehind()
    {
        var deck = Deck("me", 1, "a", 1);
        deck.Revision = DateTime.UtcNow.AddYears(1).Ticks;
        _here.ReplaceAll("me", [deck]);
        var sync = Sync("me");
        await sync.Bring(None);
        Edit(_host, "a", 1, 1);
        await sync.TakeBack(None);
        Assert.Equal([1, 1], Cards(_here, "a"));
    }

    [Fact]
    public async Task TwoVersionsWithoutRevisionsAreBothKept()
    {
        var made = DateTime.UtcNow;
        Deck Old(int no, params int[] cards) => new() { DeckNo = no, Format = 2, ClassId = 1, DeckName = "a", CardIdArray = cards, CreatedAt = made };
        _here.ReplaceAll("me", [Old(1, 1)]);
        _host.ReplaceAll("me", [Old(4, 2)]);

        // The host can go away before it gets the decks of this side
        await Sync("me").TakeBack(None);
        await Sync("me").TakeBack(None);
        await Sync("me").Bring(None);
        await Sync("me").Bring(None);

        foreach (var side in new[] { _here, _host })
            Assert.Equal([[1], [2]], side.List("me").Select(d => d.CardIdArray).OrderBy(c => c[0]));
    }

    [Fact]
    public async Task TwoPlayersOnOneAddressKeepTheirOwnDecks()
    {
        _here.Save(Deck("one", 1, "first", 1));
        _here.Save(Deck("two", 1, "second", 2));
        await Sync("one").Bring(None);
        await Sync("two").Bring(None);
        Assert.Equal(["first"], Names(_host, "one"));
        Assert.Equal(["second"], Names(_host, "two"));
    }

    [Fact]
    public async Task AHostThatLostItsDecksDoesNotEmptyThisSide()
    {
        _here.Save(Deck("me", 1, "a", 1));
        var sync = Sync("me");
        await sync.Bring(None);
        _host.ReplaceAll("me", []);
        await sync.TakeBack(None);
        Assert.Equal(["a"], Names(_here, "me"));
    }

    [Fact]
    public async Task AFirstTimePlayerHasNoIdUntilTheGameStarted()
    {
        string? id = null;
        var sync = new DeckSync(_here, _app.CreateClient(), () => id);
        await sync.Bring(None);
        _host.Save(Deck("me", 1, "starter", 1));
        id = "me";
        await sync.TakeBack(None);
        Assert.Equal(["starter"], Names(_here, "me"));
    }
}
