using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace OpenVerse.Common;

public sealed class DeckStore
{
    const string Name = "openverse.db";

    readonly string _connString;

    static string? SetByHand => Environment.GetEnvironmentVariable("OPENVERSE_DECK_DB") is { Length: > 0 } path ? path : null;

    public static string FilePath => SetByHand ?? Path.Combine(Layout.Data, Name);

    // 0.3.0 to 0.4.0 kept it among the game's own files
    public static string? OldPath => SetByHand is null && OperatingSystem.IsWindows() ? Path.Combine(GameInstall.ClientData(), Name) : null;

    public static string DefaultPath
    {
        get
        {
            if (SetByHand is null) Directory.CreateDirectory(Layout.Data);
            if (OldPath is { } old) TakeOver(old, FilePath);
            return FilePath;
        }
    }

    // The old file stays where it is, for the version that made it
    public static void TakeOver(string old, string path)
    {
        if (File.Exists(path) || !File.Exists(old)) return;
        // The launcher, the server and the deck builder can all get here at once
        var part = $"{path}.{Environment.ProcessId}";
        try
        {
            Copy(old, part).Dispose();
            File.Move(part, path);
        }
        catch (IOException) when (File.Exists(path)) { }
        finally { File.Delete(part); }
    }

    // Works on a copy, since an older version may go on using the file
    public static List<Deck> ReadOld(string file)
    {
        using var c = Copy(file, ":memory:");
        Prepare(c);
        return Everyone(c);
    }

    // File.Copy would miss what a killed server left in the journal
    static SqliteConnection Copy(string file, string to)
    {
        SQLitePCL.Batteries_V2.Init();
        static SqliteConnection Connect(string source)
        {
            var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = source, Pooling = false }.ToString());
            c.Open();
            return c;
        }
        using var from = Connect(file);
        var copy = Connect(to);
        try { from.BackupDatabase(copy); }
        catch { copy.Dispose(); throw; }
        return copy;
    }

    public DeckStore(string dbPath)
    {
        _connString = new SqliteConnectionStringBuilder { DataSource = dbPath }.ToString();
        SQLitePCL.Batteries_V2.Init();
        using var c = Open();
        Prepare(c);
    }

    static void Prepare(SqliteConnection c)
    {
        using var tx = c.BeginTransaction();
        Exec(c, """
            CREATE TABLE IF NOT EXISTS decks (
                user_key TEXT NOT NULL,
                deck_no INTEGER NOT NULL,
                format INTEGER NOT NULL,
                class_id INTEGER NOT NULL,
                sub_class_id INTEGER NOT NULL DEFAULT 10,
                deck_name TEXT NOT NULL,
                sleeve_id INTEGER NOT NULL DEFAULT 3000011,
                leader_skin_id INTEGER NOT NULL DEFAULT 0,
                is_random_leader_skin INTEGER NOT NULL DEFAULT 0,
                leader_skin_id_list TEXT NOT NULL DEFAULT '[]',
                rotation_id TEXT,
                card_id_array TEXT NOT NULL DEFAULT '[]',
                display_order INTEGER NOT NULL DEFAULT 0,
                created_at TEXT NOT NULL,
                is_deleted INTEGER NOT NULL DEFAULT 0,
                revision INTEGER NOT NULL DEFAULT 0,
                order_revision INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY (user_key, deck_no)
            )
            """);
        // 0.4.0 and earlier made the table without them
        foreach (var column in new[] { "revision", "order_revision" })
            if (Number(c, $"SELECT COUNT(*) FROM pragma_table_info('decks') WHERE name = '{column}'") == 0)
                Exec(c, $"ALTER TABLE decks ADD COLUMN {column} INTEGER NOT NULL DEFAULT 0");
        tx.Commit();
    }

    public List<Deck> List(string userKey, int? format = null)
    {
        using var c = Open();
        return Rows(c, "user_key = $u AND is_deleted = 0 AND format = COALESCE($f, format) ORDER BY format, display_order, deck_no",
            ("$u", userKey), ("$f", format));
    }

    // the deleted ones too, so another PC can learn that they are gone
    public List<Deck> All(string userKey)
    {
        using var c = Open();
        return Rows(c, "user_key = $u ORDER BY deck_no", ("$u", userKey));
    }

    public List<Deck> Everyone()
    {
        using var c = Open();
        return Everyone(c);
    }

    static List<Deck> Everyone(SqliteConnection c) => Rows(c, "TRUE ORDER BY user_key, format, display_order, deck_no");

    public string State(string userKey)
    {
        using var c = Open();
        using var cmd = Command(c, "SELECT GROUP_CONCAT(revision || '-' || order_revision) FROM (SELECT * FROM decks WHERE user_key = $u ORDER BY deck_no)", [("$u", userKey)]);
        return cmd.ExecuteScalar() as string ?? "";
    }

    public Deck? Get(string userKey, int deckNo)
    {
        using var c = Open();
        return Rows(c, "user_key = $u AND deck_no = $n AND is_deleted = 0", ("$u", userKey), ("$n", deckNo)).FirstOrDefault();
    }

    // The game saves a new deck minutes after it asks for the number, and the deck builder must not take it in between
    public int Reserve(string userKey, int format)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        Exec(c, "DELETE FROM decks WHERE user_key = $u AND is_deleted = 1 AND deck_name = '' AND card_id_array = '[]'", ("$u", userKey));
        var d = new Deck { UserKey = userKey, DeckNo = NextNo(c, userKey), Format = format, DisplayOrder = LastOrder(c, userKey, format), IsDeleted = true, Revision = Now };
        Put(c, d);
        tx.Commit();
        return d.DeckNo;
    }

    public void Save(Deck d)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        if (d.DeckNo == 0) (d.DeckNo, d.DisplayOrder) = (NextNo(c, d.UserKey), LastOrder(c, d.UserKey, d.Format));
        (d.IsDeleted, d.Revision) = (false, Now);
        Insert(c, d, "INSERT", """
            ON CONFLICT(user_key, deck_no) DO UPDATE SET
                format = excluded.format,
                class_id = excluded.class_id,
                sub_class_id = excluded.sub_class_id,
                deck_name = excluded.deck_name,
                sleeve_id = excluded.sleeve_id,
                leader_skin_id = excluded.leader_skin_id,
                is_random_leader_skin = excluded.is_random_leader_skin,
                leader_skin_id_list = excluded.leader_skin_id_list,
                rotation_id = excluded.rotation_id,
                card_id_array = excluded.card_id_array,
                is_deleted = 0,
                revision = MAX(excluded.revision, revision + 1)
            """);
        tx.Commit();
    }

    public void ReplaceAll(string userKey, IEnumerable<Deck> decks)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        Exec(c, "DELETE FROM decks WHERE user_key = $u", ("$u", userKey));
        foreach (var d in decks)
        {
            d.UserKey = userKey;
            Put(c, d);
        }
        tx.Commit();
    }

    // Each PC counts on its own, so the same deck can have another number there and is matched by when it was made
    public void Merge(string userKey, IEnumerable<Deck> theirs)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        var mine = Rows(c, "user_key = $u", ("$u", userKey));
        foreach (var d in theirs)
        {
            // 0.4.0 wrote local times
            d.CreatedAt = d.CreatedAt.ToUniversalTime();
            var same = mine.Find(m => m.CreatedAt == d.CreatedAt);
            // 0.4.0 kept no revisions, so nobody can tell which of two versions is the later one, and both stay
            if (same is { Revision: 0, IsDeleted: false } && d is { Revision: 0, IsDeleted: false } && !IsAlike(d, same))
            {
                // The same two versions can meet again, and that must not add another copy
                if (mine.Exists(m => IsAlike(d, m))) continue;
                (d.CreatedAt, same) = (DateTime.UtcNow, null);
            }

            if (same is null)
            {
                if (d.IsDeleted || IsKnownStarter(d, mine)) continue;
                // 0.4.0 could give one deck two creation times
                if (d.Revision == 0 && mine.Exists(m => !m.IsDeleted && m.Format == d.Format && IsAlike(d, m))) continue;
                if (mine.Exists(m => m.DeckNo == d.DeckNo)) d.DeckNo = mine.Max(m => m.DeckNo) + 1;
                d.UserKey = userKey;
                Put(c, d);
                mine.Add(d);
                continue;
            }

            // Putting the decks in order on one PC must not undo what was changed in them on the other
            var (newer, moved) = (d.Revision > same.Revision ? d : same, d.OrderRevision > same.OrderRevision ? d : same);
            if (newer == same && moved == same) continue;
            (newer.UserKey, newer.DeckNo, newer.DisplayOrder, newer.OrderRevision) = (userKey, same.DeckNo, moved.DisplayOrder, moved.OrderRevision);
            Put(c, newer);
            mine[mine.IndexOf(same)] = newer;
        }
        tx.Commit();
    }

    static bool IsAlike(Deck a, Deck b) => a.DeckName == b.DeckName && a.CardIdArray.SequenceEqual(b.CardIdArray);

    // Every host deals its own copy of the starter decks
    static bool IsKnownStarter(Deck d, List<Deck> mine) =>
        IsStarter(d) && mine.Exists(m => IsStarter(m) && m.Format == d.Format && m.CardIdArray.SequenceEqual(d.CardIdArray));

    static bool IsStarter(Deck d) => d.DeckName is Deck.StarterName or Deck.OldStarterName;

    public void Delete(string userKey, int deckNo) => DeleteMany(userKey, [deckNo]);

    public void DeleteMany(string userKey, int[] deckNos)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        foreach (var n in deckNos)
            Exec(c, "UPDATE decks SET is_deleted = 1, revision = MAX($now, revision + 1) WHERE user_key = $u AND deck_no = $n AND is_deleted = 0",
                ("$now", Now), ("$u", userKey), ("$n", n));
        tx.Commit();
    }

    public void UpdateOrder(string userKey, int format, int[] order)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        for (var i = 0; i < order.Length; i++)
            Exec(c, "UPDATE decks SET display_order = $o, order_revision = MAX($now, order_revision + 1) WHERE user_key = $u AND deck_no = $n AND format = $f AND display_order <> $o",
                ("$now", Now), ("$o", i), ("$u", userKey), ("$n", order[i]), ("$f", format));
        tx.Commit();
    }

    // The + 1 in the queries keeps a change ahead of what it was made on, even when this PC's clock is behind
    static long Now => DateTime.UtcNow.Ticks;

    static int NextNo(SqliteConnection c, string userKey) =>
        (int)Number(c, "SELECT COALESCE(MAX(deck_no), 0) + 1 FROM decks WHERE user_key = $u", ("$u", userKey));

    // no + 1 needed, since deck_no breaks the tie and a new deck has the highest
    static int LastOrder(SqliteConnection c, string userKey, int format) =>
        (int)Number(c, "SELECT COALESCE(MAX(display_order), 0) FROM decks WHERE user_key = $u AND format = $f AND is_deleted = 0", ("$u", userKey), ("$f", format));

    static void Put(SqliteConnection c, Deck d) => Insert(c, d, "INSERT OR REPLACE");

    static void Insert(SqliteConnection c, Deck d, string verb, string conflict = "") =>
        Exec(c, $"""
            {verb} INTO decks (user_key, deck_no, format, class_id, sub_class_id, deck_name, sleeve_id, leader_skin_id, is_random_leader_skin, leader_skin_id_list, rotation_id, card_id_array, display_order, created_at, is_deleted, revision, order_revision)
            VALUES ($u, $n, $f, $c, $sc, $name, $sl, $lsk, $irs, $lskl, $rot, $cards, $ord, $created, $del, $rev, $orev)
            {conflict}
            """,
            ("$u", d.UserKey), ("$n", d.DeckNo), ("$f", d.Format),
            ("$c", d.ClassId), ("$sc", d.SubClassId), ("$name", d.DeckName),
            ("$sl", d.SleeveId), ("$lsk", d.LeaderSkinId), ("$irs", d.IsRandomLeaderSkin ? 1 : 0),
            ("$lskl", JsonSerializer.Serialize(d.LeaderSkinIdList)), ("$rot", d.RotationId),
            ("$cards", JsonSerializer.Serialize(d.CardIdArray)), ("$ord", d.DisplayOrder),
            ("$created", d.CreatedAt.ToUniversalTime().ToString("o")), ("$del", d.IsDeleted ? 1 : 0), ("$rev", d.Revision), ("$orev", d.OrderRevision));

    SqliteConnection Open()
    {
        var c = new SqliteConnection(_connString);
        c.Open();
        return c;
    }

    static SqliteCommand Command(SqliteConnection c, string sql, (string, object?)[] args)
    {
        var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (k, v) in args) cmd.Parameters.AddWithValue(k, v ?? DBNull.Value);
        return cmd;
    }

    static void Exec(SqliteConnection c, string sql, params (string, object?)[] args)
    {
        using var cmd = Command(c, sql, args);
        cmd.ExecuteNonQuery();
    }

    static long Number(SqliteConnection c, string sql, params (string, object?)[] args)
    {
        using var cmd = Command(c, sql, args);
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    static List<Deck> Rows(SqliteConnection c, string where, params (string, object?)[] args)
    {
        using var cmd = Command(c, "SELECT * FROM decks WHERE " + where, args);
        using var r = cmd.ExecuteReader();
        var list = new List<Deck>();
        while (r.Read()) list.Add(Read(r));
        return list;
    }

    static Deck Read(SqliteDataReader r) => new()
    {
        UserKey = r.GetString(r.GetOrdinal("user_key")),
        DeckNo = r.GetInt32(r.GetOrdinal("deck_no")),
        Format = r.GetInt32(r.GetOrdinal("format")),
        ClassId = r.GetInt32(r.GetOrdinal("class_id")),
        SubClassId = r.GetInt32(r.GetOrdinal("sub_class_id")),
        DeckName = r.GetString(r.GetOrdinal("deck_name")),
        SleeveId = r.GetInt64(r.GetOrdinal("sleeve_id")),
        LeaderSkinId = r.GetInt32(r.GetOrdinal("leader_skin_id")),
        IsRandomLeaderSkin = r.GetInt32(r.GetOrdinal("is_random_leader_skin")) != 0,
        LeaderSkinIdList = JsonSerializer.Deserialize<int[]>(r.GetString(r.GetOrdinal("leader_skin_id_list"))) ?? [],
        RotationId = r.IsDBNull(r.GetOrdinal("rotation_id")) ? null : r.GetString(r.GetOrdinal("rotation_id")),
        CardIdArray = JsonSerializer.Deserialize<int[]>(r.GetString(r.GetOrdinal("card_id_array"))) ?? [],
        DisplayOrder = r.GetInt32(r.GetOrdinal("display_order")),
        CreatedAt = DateTime.Parse(r.GetString(r.GetOrdinal("created_at")), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal),
        IsDeleted = r.GetInt32(r.GetOrdinal("is_deleted")) != 0,
        Revision = r.GetInt64(r.GetOrdinal("revision")),
        OrderRevision = r.GetInt64(r.GetOrdinal("order_revision")),
    };
}
