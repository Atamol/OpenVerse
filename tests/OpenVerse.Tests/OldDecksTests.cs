using System.Text.Json;
using Microsoft.Data.Sqlite;
using OpenVerse.Common;
using OpenVerse.Launcher;

namespace OpenVerse.Tests;

[Collection("Sqlite")]
public class OldDecksTests : IDisposable
{
    static readonly DateTime Made = new(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);

    readonly string _dir = Directory.CreateTempSubdirectory("ov-old-").FullName;

    string Folder => Path.Combine(_dir, "old version");
    string Client => Path.Combine(_dir, "client.db");
    string Here => Path.Combine(_dir, "here.db");
    DeckStore Store => new(Here);

    public OldDecksTests() => Directory.CreateDirectory(Path.Combine(Folder, "server"));

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, true);
    }

    static Deck Deck(string player, int no, string name, params int[] cards) =>
        new() { UserKey = player, DeckNo = no, Format = 2, ClassId = 1, DeckName = name, CardIdArray = cards, CreatedAt = Made.AddDays(no) };

    // 0.1.0 to 0.4.0 made their files like this
    static void Write(string file, params Deck[] decks)
    {
        using var c = new SqliteConnection($"Data Source={file};Pooling=False");
        c.Open();
        void Run(string sql, params (string, object)[] args)
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = sql;
            foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value);
            cmd.ExecuteNonQuery();
        }
        Run("""
            CREATE TABLE IF NOT EXISTS decks (user_key TEXT NOT NULL, deck_no INTEGER NOT NULL, format INTEGER NOT NULL, class_id INTEGER NOT NULL,
                sub_class_id INTEGER NOT NULL DEFAULT 10, deck_name TEXT NOT NULL, sleeve_id INTEGER NOT NULL DEFAULT 3000011,
                leader_skin_id INTEGER NOT NULL DEFAULT 0, is_random_leader_skin INTEGER NOT NULL DEFAULT 0,
                leader_skin_id_list TEXT NOT NULL DEFAULT '[]', rotation_id TEXT, card_id_array TEXT NOT NULL DEFAULT '[]',
                display_order INTEGER NOT NULL DEFAULT 0, created_at TEXT NOT NULL, is_deleted INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY (user_key, deck_no));
            """);
        foreach (var d in decks)
            Run("""
                INSERT OR REPLACE INTO decks (user_key, deck_no, format, class_id, deck_name, card_id_array, display_order, created_at, is_deleted)
                VALUES ($u, $n, $f, $c, $name, $cards, $o, $made, $del)
                """, ("$u", d.UserKey), ("$n", d.DeckNo), ("$f", d.Format), ("$c", d.ClassId), ("$name", d.DeckName), ("$cards", JsonSerializer.Serialize(d.CardIdArray)),
                ("$o", d.DisplayOrder), ("$made", d.CreatedAt.ToLocalTime().ToString("o")), ("$del", d.IsDeleted ? 1 : 0));
    }

    (int Mine, int Others) Move() => OldDecks.Move(Folder, Client, Here, "me");

    string[] Names(string player = "me") => [.. Store.List(player).Select(d => d.DeckName)];

    string[] Files() => [.. Directory.GetFiles(Folder, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(Folder, f)).Order()];

    [Theory]
    [InlineData("openverse.db")]
    [InlineData(@"server\openverse.db")]
    public void TheDecksOfEverybodyWhoPlayedOnThisPcAreMoved(string file)
    {
        file = file.Replace('\\', Path.DirectorySeparatorChar);
        var dropped = Deck("me", 2, "dropped", 2);
        dropped.IsDeleted = true;
        Write(Path.Combine(Folder, file), Deck("me", 1, "a", 1, 1), dropped, Deck("friend", 1, "b", 3), Deck("friend", 2, "c", 4));

        Assert.Equal((1, 2), Move());

        Assert.Equal(["a"], Names());
        Assert.Equal([1, 1], Store.Get("me", 1)!.CardIdArray);
        Assert.Equal(["b", "c"], Names("friend"));
        Assert.Equal([file + ".old"], Files());
        Assert.Equal((0, 0), Move());
    }

    // 0.3.0 copied the file to the game's folder and left it where it was
    [Fact]
    public void DecksThatWereChangedSinceStayAsTheyAre()
    {
        Deck[] old = [Deck("me", 1, "edited", 1), Deck("me", 2, "dropped", 2), Deck("me", 3, "kept", 3)];
        Write(Path.Combine(Folder, "openverse.db"), old);
        Write(Client, old);
        Write(Client, Deck("me", 1, "edited", 1, 1), Deck("me", 4, "new", 4));
        Store.ReplaceAll("me", DeckStore.ReadOld(Client));
        Store.Delete("me", 2);

        Assert.Equal((0, 0), Move());

        Assert.Equal(["edited", "kept", "new"], Names());
        Assert.Equal([1, 1], Store.Get("me", 1)!.CardIdArray);
    }

    [Fact]
    public void DecksMadeOnOtherHostsGoBehindTheOnesHere()
    {
        foreach (var name in new[] { "a", "b" }) Store.Save(new Deck { UserKey = "me", Format = 2, ClassId = 1, DeckName = name });
        Store.UpdateOrder("me", 2, [2, 1]);
        Deck[] theirs = [Deck("me", 1, "c", 1), Deck("me", 2, "d", 2)];
        foreach (var d in theirs) d.CreatedAt = d.CreatedAt.ToLocalTime();
        File.WriteAllText(Path.Combine(Folder, "decks.json"), JsonSerializer.Serialize(theirs));

        Assert.Equal((2, 0), Move());

        Assert.Equal(["b", "a", "c", "d"], Names());
        Assert.Equal(["decks.json.old"], Files());
    }

    [Fact]
    public void TheOnlyPlayerInAFileIsThisOneEvenWithAnotherId()
    {
        Write(Path.Combine(Folder, "openverse.db"), Deck("before the game was installed again", 1, "a", 1));
        Assert.Equal((1, 0), Move());
        Assert.Equal(["a"], Names());
    }

    [Fact]
    public void TheOnlyPlayerInTheGamesFolderIsThisOneToo()
    {
        Write(Client, Deck("before", 1, "a", 1), Deck("before", 2, "b", 2));

        Assert.Equal((2, 0), Move());
        Assert.Equal(["a", "b"], Names());
        Assert.Equal((0, 0), Move());
    }

    [Fact]
    public void ADeckThatWasChangedInTheOldVersionAfterwardsComesAlong()
    {
        var guest = Path.Combine(Folder, "decks.json");
        File.WriteAllText(guest, JsonSerializer.Serialize(new[] { Deck("me", 1, "a", 1) }));
        Assert.Equal((1, 0), Move());

        File.WriteAllText(guest, JsonSerializer.Serialize(new[] { Deck("me", 1, "a", 1, 2) }));
        Assert.Equal((1, 0), Move());
        Assert.Equal([[1], [1, 2]], Store.List("me").Select(d => d.CardIdArray).OrderBy(c => c.Length));
    }

    [Fact]
    public void TheSameDeckFromTwoPlacesIsThereOnce()
    {
        Write(Client, Deck("me", 1, "a", 1, 2));
        File.WriteAllText(Path.Combine(Folder, "decks.json"), JsonSerializer.Serialize(new[] { Deck("me", 5, "a", 1, 2), Deck("me", 6, "a", 3) }));

        Assert.Equal((2, 0), Move());
        Assert.Equal(["a", "a"], Names());
    }

    [Fact]
    public void DecksInTheGamesFolderCountToo()
    {
        Write(Client, Deck("me", 1, "a", 1), Deck("me", 2, "b", 2), Deck("friend", 1, "c", 3));
        Assert.Equal((2, 1), Move());

        // back on the old version for a while
        Write(Client, Deck("me", 2, "b", 2, 2), Deck("me", 3, "d", 4));
        Assert.Equal((2, 0), Move());

        Assert.Equal(["a", "b", "b", "d"], Names().Order());
        Assert.Equal((0, 0), Move());
        Assert.True(File.Exists(Client));
    }

    [Fact]
    public void TheGamesFolderCanBeTheChosenOne()
    {
        var file = Path.Combine(Folder, "openverse.db");
        Write(file, Deck("me", 1, "a", 1), Deck("me", 2, "b", 2), Deck("friend", 1, "c", 3));

        Assert.Equal((2, 1), OldDecks.Move(Folder.ToUpperInvariant(), file, Here, "me"));
        Assert.Equal((0, 0), OldDecks.Move(Folder, file, Here, "me"));

        Assert.Equal(["a", "b"], Names());
        Assert.Equal(["openverse.db"], Files());
    }

    [Fact]
    public void TheFolderOfThisVersionKeepsItsDecks()
    {
        Store.Save(new Deck { UserKey = "me", Format = 2, ClassId = 1, DeckName = "a" });
        SqliteConnection.ClearAllPools();
        var here = Path.Combine(Folder, "openverse.db");
        File.Move(Here, here);

        Assert.Equal((0, 0), OldDecks.Move(Folder, Client, here, "me"));

        SqliteConnection.ClearAllPools();
        Assert.Equal(["openverse.db"], Files());
    }

    [Fact]
    public void AFileThatCannotBeRenamedIsNotMovedTwice()
    {
        var file = Path.Combine(Folder, "decks.json");
        File.WriteAllText(file, JsonSerializer.Serialize(new[] { Deck("me", 1, "a", 1) }));
        using var held = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

        Assert.Equal((1, 0), Move());
        Assert.Equal((0, 0), Move());

        Assert.Equal(["a"], Names());
    }

    [Theory]
    [InlineData("openverse.db")]
    [InlineData("decks.json")]
    public void ABrokenFileIsNamed(string file)
    {
        File.WriteAllText(Path.Combine(Folder, file), "This is neither a database nor a list of decks, and it is long enough to be taken for one");
        Assert.Contains(file, Assert.Throws<IOException>(() => Move()).Message);
        Assert.Equal([file], Files());
    }

    [Fact]
    public void AFolderWithoutDecksChangesNothing()
    {
        Store.Save(new Deck { UserKey = "me", Format = 2, ClassId = 1, DeckName = "a" });
        Assert.Equal((0, 0), Move());
        Assert.Equal(["a"], Names());
    }
}
