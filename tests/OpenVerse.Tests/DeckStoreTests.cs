using Microsoft.Data.Sqlite;
using OpenVerse.Common;

namespace OpenVerse.Tests;

[Collection("Sqlite")]
public class DeckStoreTests : IDisposable
{
    readonly string _dbPath;
    readonly DeckStore _store;

    public DeckStoreTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"ov-test-{Guid.NewGuid():N}.db");
        _store = new DeckStore(_dbPath);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { File.Delete(_dbPath); } catch { }
    }

    [Fact]
    public void ReservingStartsAtOne()
    {
        Assert.Equal(1, _store.Reserve("u1", 1));
    }

    [Fact]
    public void ADeckMadeElsewhereDoesNotTakeAReservedNumber()
    {
        var no = _store.Reserve("u1", 1);
        var other = new Deck { UserKey = "u1", Format = 1, ClassId = 1, DeckName = "other" };
        _store.Save(other);
        Assert.DoesNotContain(_store.List("u1"), d => d.DeckNo == no);

        _store.Save(new Deck { UserKey = "u1", DeckNo = no, Format = 1, ClassId = 1, DeckName = "reserved" });

        Assert.Equal(["reserved", "other"], _store.List("u1").Select(d => d.DeckName));
    }

    [Fact]
    public void AReservationThatWasNeverUsedLeavesNothingBehind()
    {
        for (var i = 0; i < 3; i++) Assert.Equal(1, _store.Reserve("u1", 1));
        Assert.Single(_store.All("u1"));
    }

    [Fact]
    public void SaveAndList()
    {
        var d = new Deck { UserKey = "u1", DeckNo = 1, Format = 1, ClassId = 4, DeckName = "test", CardIdArray = [100, 200, 300] };
        _store.Save(d);
        var list = _store.List("u1", 1);
        Assert.Single(list);
        Assert.Equal("test", list[0].DeckName);
        Assert.Equal([100, 200, 300], list[0].CardIdArray);
    }

    [Fact]
    public void UpdateOverwrites()
    {
        _store.Save(new Deck { UserKey = "u1", DeckNo = 1, Format = 1, ClassId = 4, DeckName = "a", CardIdArray = [1] });
        _store.Save(new Deck { UserKey = "u1", DeckNo = 1, Format = 1, ClassId = 4, DeckName = "b", CardIdArray = [1, 2] });
        var d = _store.Get("u1", 1);
        Assert.NotNull(d);
        Assert.Equal("b", d!.DeckName);
        Assert.Equal(2, d.CardIdArray.Length);
    }

    [Fact]
    public void DeleteHidesFromList()
    {
        _store.Save(new Deck { UserKey = "u1", DeckNo = 1, Format = 1, ClassId = 4, DeckName = "a" });
        _store.Delete("u1", 1);
        Assert.Empty(_store.List("u1", 1));
        Assert.Null(_store.Get("u1", 1));
    }

    [Fact]
    public void ReservingSkipsDeleted()
    {
        _store.Save(new Deck { UserKey = "u1", DeckNo = 1, Format = 1, ClassId = 4, DeckName = "a" });
        _store.Delete("u1", 1);
        Assert.Equal(2, _store.Reserve("u1", 1));
    }

    [Fact]
    public void UsersAreIsolated()
    {
        _store.Save(new Deck { UserKey = "u1", DeckNo = 1, Format = 1, ClassId = 4, DeckName = "a" });
        Assert.Empty(_store.List("u2", 1));
        Assert.Equal(1, _store.Reserve("u2", 1));
    }

    [Fact]
    public void FormatFilterRespected()
    {
        _store.Save(new Deck { UserKey = "u1", DeckNo = 1, Format = 1, ClassId = 4, DeckName = "rot" });
        _store.Save(new Deck { UserKey = "u1", DeckNo = 2, Format = 2, ClassId = 4, DeckName = "unl" });
        Assert.Equal("rot", _store.List("u1", 1).Single().DeckName);
        Assert.Equal("unl", _store.List("u1", 2).Single().DeckName);
        Assert.Equal(2, _store.List("u1", null).Count);
    }

    [Fact]
    public void UpdateOrderRewritesDisplayOrder()
    {
        _store.Save(new Deck { UserKey = "u1", DeckNo = 1, Format = 1, ClassId = 4, DeckName = "a" });
        _store.Save(new Deck { UserKey = "u1", DeckNo = 2, Format = 1, ClassId = 4, DeckName = "b" });
        _store.UpdateOrder("u1", 1, [2, 1]);
        var list = _store.List("u1", 1);
        Assert.Equal("b", list[0].DeckName);
        Assert.Equal("a", list[1].DeckName);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ANewDeckGoesBehindTheOthersAfterTheyWerePutInOrder(bool inTheGame)
    {
        foreach (var name in new[] { "a", "b", "c" }) _store.Save(new Deck { UserKey = "u1", Format = 2, ClassId = 1, DeckName = name });
        _store.UpdateOrder("u1", 2, [3, 1, 2]);

        _store.Save(new Deck { UserKey = "u1", DeckNo = inTheGame ? _store.Reserve("u1", 2) : 0, Format = 2, ClassId = 1, DeckName = "new" });

        Assert.Equal(["c", "a", "b", "new"], _store.List("u1", 2).Select(d => d.DeckName));
    }

    [Fact]
    public void ACopyIsADeckOfItsOwn()
    {
        _store.Save(new Deck { UserKey = "u1", Format = 1, ClassId = 4, DeckName = "a", SleeveId = 5, LeaderSkinId = 6, CardIdArray = [7, 7] });
        var deck = _store.List("u1").Single();

        var copy = deck.Copy("a (2)");
        copy.CardIdArray = [.. copy.CardIdArray, 8];
        _store.Save(copy);

        Assert.Equal([("a", 1, 2), ("a (2)", 2, 3)], _store.List("u1").Select(d => (d.DeckName, d.DeckNo, d.CardIdArray.Length)));
        Assert.Equal((1, 4, 5L, 6), (copy.Format, copy.ClassId, copy.SleeveId, copy.LeaderSkinId));
        // Another PC that has only the first one must not take the second for a change to it
        Assert.NotEqual(deck.CreatedAt, copy.CreatedAt);
    }

    [Fact]
    public void DecksFromTheOldPlaceAreTakenOverOnce()
    {
        var path = _dbPath + ".moved";
        try
        {
            DeckStore.TakeOver(_dbPath + ".missing", path);
            Assert.False(File.Exists(path));

            _store.Save(new Deck { UserKey = "u1", Format = 2, ClassId = 1, DeckName = "a" });
            new UnlockStore(_dbPath).Set("u1", true);
            DeckStore.TakeOver(_dbPath, path);
            var moved = new DeckStore(path);
            Assert.Equal("a", moved.List("u1").Single().DeckName);
            Assert.True(new UnlockStore(path).IsOn("u1"));
            Assert.Single(_store.List("u1"));

            moved.Save(new Deck { UserKey = "u1", Format = 2, ClassId = 1, DeckName = "b" });
            _store.Save(new Deck { UserKey = "u1", Format = 2, ClassId = 1, DeckName = "too late" });
            DeckStore.TakeOver(_dbPath, path);
            Assert.Equal(["a", "b"], moved.List("u1").Select(d => d.DeckName));
            Assert.Equal([Path.GetFileName(path)], Directory.GetFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path) + "*").Select(Path.GetFileName));
        }
        finally { SqliteConnection.ClearAllPools(); File.Delete(path); }
    }

    [Fact]
    public void AHalfWrittenOldFileIsTakenOverAsItWasBefore()
    {
        var (killed, path) = (_dbPath + ".killed", _dbPath + ".moved");
        for (var i = 0; i < 40; i++) _store.Save(new Deck { UserKey = "u1", Format = 2, ClassId = 1, DeckName = $"deck {i}", CardIdArray = [.. Enumerable.Repeat(i, 40)] });
        try
        {
            using (var c = new SqliteConnection($"Data Source={_dbPath};Pooling=False"))
            {
                c.Open();
                using var cmd = c.CreateCommand();
                // Without a cache the changes reach the file before the commit that never comes
                cmd.CommandText = "PRAGMA cache_size = 1; BEGIN; UPDATE decks SET deck_name = 'broken', card_id_array = card_id_array || card_id_array;";
                cmd.ExecuteNonQuery();
                File.Copy(_dbPath, killed);
                File.Copy(_dbPath + "-journal", killed + "-journal");
            }
            Assert.Contains("broken", File.ReadAllText(killed));

            DeckStore.TakeOver(killed, path);

            Assert.Equal(Enumerable.Range(0, 40).Select(i => $"deck {i}"), new DeckStore(path).List("u1").Select(d => d.DeckName));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            foreach (var file in new[] { killed, killed + "-journal", path }) File.Delete(file);
        }
    }

    [Fact]
    public void AFileFromBeforeRevisionsStillWorks()
    {
        var file = _dbPath + ".old";
        using (var c = new SqliteConnection($"Data Source={file};Pooling=False"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE decks (user_key TEXT NOT NULL, deck_no INTEGER NOT NULL, format INTEGER NOT NULL, class_id INTEGER NOT NULL,
                    sub_class_id INTEGER NOT NULL DEFAULT 10, deck_name TEXT NOT NULL, sleeve_id INTEGER NOT NULL DEFAULT 3000011,
                    leader_skin_id INTEGER NOT NULL DEFAULT 0, is_random_leader_skin INTEGER NOT NULL DEFAULT 0,
                    leader_skin_id_list TEXT NOT NULL DEFAULT '[]', rotation_id TEXT, card_id_array TEXT NOT NULL DEFAULT '[]',
                    display_order INTEGER NOT NULL DEFAULT 0, created_at TEXT NOT NULL, is_deleted INTEGER NOT NULL DEFAULT 0,
                    PRIMARY KEY (user_key, deck_no));
                INSERT INTO decks (user_key, deck_no, format, class_id, deck_name, card_id_array, created_at)
                VALUES ('u1', 3, 1, 2, 'old', '[5,5]', '2026-01-02T03:04:05.0000000Z');
                """;
            cmd.ExecuteNonQuery();
        }
        try
        {
            var store = new DeckStore(file);
            var deck = Assert.Single(store.List("u1"));
            Assert.Equal(("old", 0L), (deck.DeckName, deck.Revision));

            deck.DeckName = "renamed";
            store.Save(deck);

            var now = new DeckStore(file).Get("u1", 3)!;
            Assert.Equal("renamed", now.DeckName);
            Assert.True(now.Revision > 0);
            Assert.Equal(new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc), now.CreatedAt);
        }
        finally { SqliteConnection.ClearAllPools(); File.Delete(file); }
    }
}
