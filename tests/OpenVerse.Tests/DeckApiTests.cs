using System.Security.Cryptography;
using System.Text.Json;
using MessagePack;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using OpenVerse.Common;

namespace OpenVerse.Tests;

[Collection("Sqlite")]
public class DeckApiTests : IClassFixture<DeckApiTests.Fixture>
{
    public class Fixture : WebApplicationFactory<Program>, IDisposable
    {
        public readonly string DbPath = Path.Combine(Path.GetTempPath(), $"ov-api-{Guid.NewGuid():N}.db");

        public Fixture()
        {
            Environment.SetEnvironmentVariable("OPENVERSE_DECK_DB", DbPath);
        }

        void IDisposable.Dispose()
        {
            base.Dispose();
            SqliteConnection.ClearAllPools();
            try { File.Delete(DbPath); } catch { }
        }
    }

    readonly Fixture _f;
    readonly HttpClient _c;
    readonly string _udid;

    public DeckApiTests(Fixture f)
    {
        _f = f;
        _c = _f.CreateClient();
        _udid = $"{Guid.NewGuid():N}";
    }

    async Task<JsonElement> Call(string path, object req, string? udid = null)
    {
        udid ??= _udid;
        var reqJson = JsonSerializer.Serialize(req);
        var body = WireCrypto.EncryptApi(MessagePackSerializer.ConvertFromJson(reqJson), udid, RandomNumberGenerator.GetBytes(32));
        var msg = new HttpRequestMessage(HttpMethod.Post, path);
        msg.Headers.Add("udid", udid);
        msg.Content = new ByteArrayContent(body);
        var res = await _c.SendAsync(msg);
        res.EnsureSuccessStatusCode();
        var text = await res.Content.ReadAsStringAsync();
        var backJson = MessagePackSerializer.ConvertToJson(WireCrypto.DecryptApi(Convert.FromBase64String(text), udid));
        return JsonDocument.Parse(backJson).RootElement.GetProperty("data");
    }

    // load/index is spliced together as strings, so this also proves the result is valid JSON
    [Fact]
    public async Task LoadIndexGrantsSleevesAndAlt()
    {
        var data = await Call("/shadowverse/load/index", new { });

        var sleeves = data.GetProperty("user_sleeve_list");
        Assert.True(sleeves.GetArrayLength() > 100);
        Assert.True(sleeves[0].TryGetProperty("sleeve_id", out _));

        var ids = new HashSet<long>();
        foreach (var c in data.GetProperty("user_card_list").EnumerateArray())
            ids.Add(c.GetProperty("card_id").GetInt64());
        Assert.Contains(705114010L, ids);        // alt art of 100114010
        Assert.DoesNotContain(1001140100L, ids); // a foil, off by default
    }

    [Fact]
    public async Task SignupReturnsViewerIdAndEchoesUdid()
    {
        var reqJson = JsonSerializer.Serialize(new
        {
            device_name = "pc", client_type = "3", os_version = "Windows",
            app_version = "4.7.0", resource_version = "00000000", carrier = "",
        });
        var body = WireCrypto.EncryptApi(MessagePackSerializer.ConvertFromJson(reqJson), _udid, RandomNumberGenerator.GetBytes(32));
        var msg = new HttpRequestMessage(HttpMethod.Post, "/shadowverse/tool/signup");
        msg.Headers.Add("udid", _udid);
        msg.Content = new ByteArrayContent(body);
        var res = await _c.SendAsync(msg);
        res.EnsureSuccessStatusCode();
        var back = MessagePackSerializer.ConvertToJson(WireCrypto.DecryptApi(Convert.FromBase64String(await res.Content.ReadAsStringAsync()), _udid));
        // SignUpTask reads these from data_headers and rejects a mismatched udid
        var h = JsonDocument.Parse(back).RootElement.GetProperty("data_headers");
        Assert.Equal(1, h.GetProperty("result_code").GetInt32());
        Assert.True(h.GetProperty("viewer_id").GetInt64() > 0);
        Assert.True(h.GetProperty("short_udid").GetInt64() > 0);
        Assert.Equal(_udid, h.GetProperty("udid").GetString());
    }

    async Task<string?> NameOf(string udid) =>
        (await Call("/shadowverse/mypage/index", new { }, udid)).GetProperty("user_info").GetProperty("name").GetString();

    async Task PostName(string name, string? udid = null)
    {
        using var msg = new HttpRequestMessage(HttpMethod.Post, "/openverse/name") { Content = new StringContent(name) };
        if (udid is not null) msg.Headers.Add("udid", udid);
        (await _c.SendAsync(msg)).EnsureSuccessStatusCode();
    }

    // The test client has no address, so everyone here shares one, as they do through a tunnel
    [Fact]
    public async Task ANameReachesTheNewPlayerItWasPostedForAndNobodyElse()
    {
        string known = _udid + "1", returning = _udid + "2", fresh = _udid + "3", other = _udid + "4";
        await PostName("Known", known);
        await NameOf(known);
        await PostName("Returning", returning);
        await PostName("Fresh");

        Assert.Equal("Known", await NameOf(known));
        Assert.Equal("Returning", await NameOf(returning));
        Assert.Equal("Fresh", await NameOf(fresh));
        Assert.Equal("Fresh", await NameOf(fresh));
        Assert.NotEqual("Fresh", await NameOf(other));
    }

    [Fact]
    public void APlayerGetsTheSameNumberFromEveryServerAndNobodyElseDoes()
    {
        var ids = Enumerable.Range(0, 100).Select(i => new UserStore().GetOrCreate($"player-{i:D6}").ViewerId).ToList();
        Assert.Equal(ids[0], new UserStore().GetOrCreate("player-000000").ViewerId);
        Assert.Equal(100, ids.Distinct().Count());
        Assert.All(ids, id => Assert.InRange(id, 100_000_000, 999_999_999));
    }

    [Fact]
    public void IntroduceDeckInfoServesRealDecks()
    {
        var dbp = Path.Combine(Path.GetTempPath(), $"ov-intro-{Guid.NewGuid():N}.db");
        try
        {
            var store = new DeckStore(dbp);
            List<IntroDeck> d =
                [new("Fairy Forestcraft", 3, 1, [.. Enumerable.Repeat(100311010, 40)], 100311010, "テスト", "Cup Champion")];
            IntroSeries[] series = [new(1, "Tempest–Dawnbreak", d), new(2, "Wonderland–Brigade", d)];
            var handler = new OpenVerse.Api.DeckHandler(store, null, series);
            using var doc = JsonDocument.Parse(handler.IntroduceDeckInfo("""{"series_id":1}"""));
            var root = doc.RootElement;
            Assert.Equal(1, root.GetProperty("series_id").GetInt32());
            Assert.Equal(2, root.GetProperty("series_list").GetArrayLength());
            var decks = root.GetProperty("display_deck_list");
            Assert.Equal(1, decks.GetArrayLength());
            Assert.Equal("Fairy Forestcraft", decks[0].GetProperty("deck_name").GetString());
            Assert.Equal(3, decks[0].GetProperty("class_id").GetInt32());
            Assert.Equal(40, decks[0].GetProperty("card_id_array").GetArrayLength());
            Assert.Equal("テスト", decks[0].GetProperty("player_name").GetString());
            Assert.Equal("Cup Champion", decks[0].GetProperty("introduction").GetString());
            Assert.Equal(100311010, decks[0].GetProperty("thumbnail_card_id").GetInt32());
        }
        finally { SqliteConnection.ClearAllPools(); try { File.Delete(dbp); } catch { } }
    }

    [Fact]
    public void LoadIndexRenamesOldStartersAndLeavesTheCardsAlone()
    {
        var dbp = Path.Combine(Path.GetTempPath(), $"ov-mig-{Guid.NewGuid():N}.db");
        try
        {
            var store = new DeckStore(dbp);
            int[] official = [100411010, 100411010, 100411020];
            store.Save(new Deck { UserKey = "u", DeckNo = 1, Format = 1, ClassId = 4, DeckName = Deck.OldStarterName, CardIdArray = official });
            store.Save(new Deck { UserKey = "u", DeckNo = 2, Format = 1, ClassId = 4, DeckName = Deck.OldStarterName, CardIdArray = [7, 8] });
            store.Save(new Deck { UserKey = "u", DeckNo = 3, Format = 1, ClassId = 4, DeckName = Deck.StarterName, CardIdArray = [9] });
            List<OpenVerse.Common.DefaultDeckBuilder.DefaultDeck> starters = [new(4, official)];
            var handler = new OpenVerse.Api.DeckHandler(store, starters);

            handler.BuildLoadIndexDeckGroups("u");

            Assert.Equal([(Deck.StarterName, "100411010,100411010,100411020"), (Deck.OldStarterName, "7,8"), (Deck.StarterName, "9")],
                store.List("u", 1).Select(d => (d.DeckName, string.Join(',', d.CardIdArray))));
        }
        finally { SqliteConnection.ClearAllPools(); try { File.Delete(dbp); } catch { } }
    }

    [Fact]
    public void PracticeEndpointsServeRosterDecksAndResult()
    {
        var dbp = Path.Combine(Path.GetTempPath(), $"ov-prac-{Guid.NewGuid():N}.db");
        try
        {
            var store = new DeckStore(dbp);
            var deck = new OpenVerse.Api.DeckHandler(store);
            var roster = """[{"practice_id":1,"class_id":1,"ai_deck_level":106,"ai_logic_level":2,"ai_max_life":20}]""";
            var h = new OpenVerse.Api.PracticeHandler(roster, deck);

            using var info = JsonDocument.Parse(h.Handle("practice/info", "u"));
            Assert.Equal(106, info.RootElement[0].GetProperty("ai_deck_level").GetInt32());

            using var dl = JsonDocument.Parse(h.Handle("practice/deck_list", "u"));
            Assert.True(dl.RootElement.TryGetProperty("user_deck_rotation", out _));
            Assert.True(dl.RootElement.TryGetProperty("maintenance_card_list", out _));

            Assert.Equal("{}", h.Handle("practice/start", "u"));
            using var fin = JsonDocument.Parse(h.Handle("practice/finish", "u"));
            Assert.True(fin.RootElement.TryGetProperty("reward_list", out _));
            Assert.True(fin.RootElement.TryGetProperty("class_level", out _));
        }
        finally { SqliteConnection.ClearAllPools(); try { File.Delete(dbp); } catch { } }
    }

    [Fact]
    public async Task InfoOnEmptyReturnsGroups()
    {
        var data = await Call("/shadowverse/deck/info", new { deck_format = 0 });
        // Each group carries the trailing empty "create new" slot even with no stored decks
        var rot = data.GetProperty("user_deck_rotation");
        Assert.Equal(1, rot.GetArrayLength());
        Assert.Equal(1, data.GetProperty("user_deck_unlimited").GetArrayLength());
        Assert.Empty(rot[0].GetProperty("card_id_array").EnumerateArray());
    }

    [Fact]
    public async Task GetEmptyDeckNumberStartsAtOne()
    {
        var data = await Call("/shadowverse/deck/get_empty_deck_number", new { deck_format = 1 });
        Assert.Equal(1, data.GetProperty("empty_deck_num").GetInt32());
    }

    [Fact]
    public async Task UpdateCreatesDeckThenInfoShowsIt()
    {
        await Call("/shadowverse/deck/update", new
        {
            deck_no = 0,
            class_id = 4,
            deck_format = 1,
            deck_name = "dragon",
            card_id_array = new[] { 100, 101, 102 },
            leader_skin_id = 0,
            is_random_leader_skin = false,
            leader_skin_id_list = Array.Empty<int>(),
            sleeve_id = 3000011L,
            is_delete = 0,
            rotation_id = "",
        });
        var data = await Call("/shadowverse/deck/info", new { deck_format = 1 });
        var list = data.GetProperty("user_deck_list");
        Assert.Equal(2, list.GetArrayLength());   // with the trailing create-new slot
        Assert.Equal("dragon", list[0].GetProperty("deck_name").GetString());
        Assert.Equal(4, list[0].GetProperty("class_id").GetInt32());
        Assert.Equal(3, list[0].GetProperty("card_id_array").GetArrayLength());
    }

    [Fact]
    public async Task UpdateWithIsDeleteRemoves()
    {
        await Call("/shadowverse/deck/update", new
        {
            deck_no = 0,
            class_id = 2,
            deck_format = 1,
            deck_name = "gone",
            card_id_array = new[] { 1, 2 },
            leader_skin_id = 0,
            is_random_leader_skin = false,
            leader_skin_id_list = Array.Empty<int>(),
            sleeve_id = 3000011L,
            is_delete = 0,
            rotation_id = "",
        });
        var before = await Call("/shadowverse/deck/info", new { deck_format = 1 });
        var deckNo = before.GetProperty("user_deck_list")[0].GetProperty("deck_no").GetInt32();
        await Call("/shadowverse/deck/update", new
        {
            deck_no = deckNo,
            class_id = 2,
            deck_format = 1,
            deck_name = "gone",
            card_id_array = Array.Empty<int>(),
            leader_skin_id = 0,
            is_random_leader_skin = false,
            leader_skin_id_list = Array.Empty<int>(),
            sleeve_id = 3000011L,
            is_delete = 1,
            rotation_id = "",
        });
        var after = await Call("/shadowverse/deck/info", new { deck_format = 1 });
        // Only the trailing create-new slot is left
        Assert.Equal(1, after.GetProperty("user_deck_list").GetArrayLength());
    }

    [Fact]
    public async Task UpdateNameChangesName()
    {
        await Call("/shadowverse/deck/update", new
        {
            deck_no = 0,
            class_id = 3,
            deck_format = 2,
            deck_name = "old",
            card_id_array = new[] { 10 },
            leader_skin_id = 0,
            is_random_leader_skin = false,
            leader_skin_id_list = Array.Empty<int>(),
            sleeve_id = 3000011L,
            is_delete = 0,
            rotation_id = "",
        });
        var info = await Call("/shadowverse/deck/info", new { deck_format = 2 });
        var deckNo = info.GetProperty("user_deck_list")[0].GetProperty("deck_no").GetInt32();
        var data = await Call("/shadowverse/deck/update_name", new { deck_no = deckNo, deck_format = 2, deck_name = "new" });
        Assert.Equal("new", data.GetProperty("user_deck").GetProperty("deck_name").GetString());
    }

    [Fact]
    public async Task UpdateSleeveChangesSleeve()
    {
        await Call("/shadowverse/deck/update", new
        {
            deck_no = 0,
            class_id = 5,
            deck_format = 1,
            deck_name = "s",
            card_id_array = new[] { 1 },
            leader_skin_id = 0,
            is_random_leader_skin = false,
            leader_skin_id_list = Array.Empty<int>(),
            sleeve_id = 3000011L,
            is_delete = 0,
            rotation_id = "",
        });
        var info = await Call("/shadowverse/deck/info", new { deck_format = 1 });
        var deckNo = info.GetProperty("user_deck_list")[0].GetProperty("deck_no").GetInt32();
        var data = await Call("/shadowverse/deck/update_sleeve", new { deck_no = deckNo, deck_format = 1, sleeve_id = 3000042L });
        Assert.Equal(3000042L, data.GetProperty("user_deck").GetProperty("sleeve_id").GetInt64());
    }

    [Fact]
    public async Task AutoCreateReturnsFortyCards()
    {
        var reqJson = JsonSerializer.Serialize(new
        {
            deck_format = 1,
            class_id = 4,
            chosen_card_ids = Array.Empty<int>(),
            tournament_id = 0,
            rotation_id = "",
        });
        var body = WireCrypto.EncryptApi(MessagePackSerializer.ConvertFromJson(reqJson), _udid, RandomNumberGenerator.GetBytes(32));
        var msg = new HttpRequestMessage(HttpMethod.Post, "/shadowverse/auto_deck/create");
        msg.Headers.Add("udid", _udid);
        msg.Content = new ByteArrayContent(body);
        var res = await _c.SendAsync(msg);
        res.EnsureSuccessStatusCode();
        var text = await res.Content.ReadAsStringAsync();
        var backJson = MessagePackSerializer.ConvertToJson(WireCrypto.DecryptApi(Convert.FromBase64String(text), _udid));
        var data = JsonDocument.Parse(backJson).RootElement.GetProperty("data");
        Assert.Equal(40, data.GetArrayLength());
    }
}
