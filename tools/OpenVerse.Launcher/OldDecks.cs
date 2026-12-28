using System.Text.Json;
using Microsoft.Data.Sqlite;
using OpenVerse.Common;
using static OpenVerse.Launcher.Text;

namespace OpenVerse.Launcher;

// 0.4.0 and earlier were folders that could be anywhere. The installer looks for the one with the decks and runs this
static class OldDecks
{
    static readonly string[] Files =
    [
        "openverse.db",                         // 0.2.0 and earlier
        Path.Combine("server", "openverse.db"), // 0.4.0 when its server was started by hand
        "decks.json",                           // what this player made on other hosts, 0.3.0 to 0.4.0
    ];

    // The installer reads the answer from this file and shows it
    public static int Move(string folder, string answer)
    {
        File.WriteAllText(answer, Move(Path.GetFullPath(folder)));
        return 0;
    }

    static string Move(string folder)
    {
        if (PlayerId.Read() is not { } me)
            return L("このPCでゲームを一度も起動していないため，デッキを移動できませんでした．一度起動してから，もう一度インストーラーを実行してください．",
                     "The decks couldn't be moved because the game has never been started on this PC. Start it once, then run the installer again.");
        try
        {
            Directory.CreateDirectory(Layout.Data);
            return Move(folder, DeckStore.OldPath, DeckStore.FilePath, me) switch
            {
                (0, 0) => L("新しく移動するデッキはありませんでした．", "There were no new decks to move."),
                (var mine, 0) => L($"デッキを{mine}個移動しました．", mine == 1 ? "Moved 1 deck." : $"Moved {mine} decks."),
                (0, var others) => L($"自分のデッキはありませんでしたが，ほかのプレイヤーのデッキを{others}個移動しました．",
                                        $"There were no decks of yours, but the ones of other players were moved ({others})."),
                var (mine, others) => L($"デッキを{mine}個移動しました．ほかのプレイヤーのデッキも{others}個移動しました．",
                                           $"Moved {(mine == 1 ? "1 deck" : $"{mine} decks")}, and also the ones of other players ({others})."),
            };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SqliteException)
        {
            return L($"デッキを移動できませんでした: {e.Message}", $"The decks couldn't be moved: {e.Message}");
        }
    }

    public static (int Mine, int Others) Move(string folder, string? client, string path, string me)
    {
        var before = File.Exists(path) ? new DeckStore(path).Everyone() : [];
        if (client is not null) DeckStore.TakeOver(client, path);
        var store = new DeckStore(path);
        // Somebody can have gone back to 0.4.0 since the decks were taken over
        var former = File.Exists(client) ? Take(client, isStale: false) : null;

        // The chosen folder can be the game's or the one of this version, and their files are still in use
        var files = Files.Select(name => Path.Combine(folder, name)).Except([client ?? path, path], StringComparer.OrdinalIgnoreCase);
        foreach (var file in files.Where(File.Exists))
        {
            // A folder that was updated in place still has openverse.db as it was before that
            Take(file, isStale: file.EndsWith(".db"));
            // When the file stays where it is, moving its decks again changes nothing
            try { File.Move(file, file + ".old", overwrite: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        var after = store.Everyone();
        int Added(Func<Deck, bool> whose) => after.Count(d => !d.IsDeleted && whose(d)) - before.Count(d => !d.IsDeleted && whose(d));
        return (Added(d => d.UserKey == me), Added(d => d.UserKey != me && d.UserKey != former));

        // A reinstalled game has a new id, so the only player in a file is taken to be this one
        string? Take(string file, bool isStale)
        {
            var players = Read(file).GroupBy(d => d.UserKey).ToList();
            var only = players.Count == 1 ? players[0].Key : null;
            foreach (var player in players) Add(store, only is null ? player.Key : me, player, isStale);
            return only;
        }
    }

    static List<Deck> Read(string file)
    {
        try { return file.EndsWith(".json") ? JsonSerializer.Deserialize<List<Deck>>(File.ReadAllText(file)) ?? [] : DeckStore.ReadOld(file); }
        catch (Exception e) when (e is JsonException or SqliteException) { throw new IOException($"{file}: {e.Message}", e); }
    }

    static void Add(DeckStore store, string player, IEnumerable<Deck> decks, bool isStale)
    {
        var here = store.All(player);
        var (known, added) = (new List<Deck>(), new List<Deck>());
        foreach (var d in decks) (here.Exists(h => h.CreatedAt == d.CreatedAt.ToUniversalTime()) ? known : added).Add(d);
        foreach (var d in added) d.DisplayOrder += here.Where(h => !h.IsDeleted && h.Format == d.Format).Max(h => (int?)h.DisplayOrder + 1) ?? 0;
        store.Merge(player, isStale ? added : [.. known, .. added]);
    }
}
