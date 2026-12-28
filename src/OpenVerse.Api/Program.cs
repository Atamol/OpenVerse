using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using MessagePack;
using OpenVerse.Api;
using OpenVerse.Battle;
using OpenVerse.Common;

var started = DateTimeOffset.UtcNow;
// The default content root is the current folder (/ for a service), and everything in it gets watched for changes
var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ContentRootPath = Layout.Program });
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);

// Tests leave the port unset, which keeps their TestServer and starts no engine
var port = int.TryParse(Environment.GetEnvironmentVariable("OPENVERSE_PORT"), out var p) ? p : 0;
var assetsOnly = Environment.GetEnvironmentVariable("OPENVERSE_ASSETS_ONLY") == "1";
if (port > 0)
    builder.WebHost.ConfigureKestrel(options =>
    {
        if (assetsOnly) options.ListenLocalhost(port);
        else options.ListenAnyIP(port);
    });

var app = builder.Build();
app.UseWebSockets(BattleServer.Sockets);

var clientData = Environment.GetEnvironmentVariable("OPENVERSE_BUNDLE_DIR") ?? GameInstall.ClientData();
var assets = new AssetServer(clientData, Path.Combine(Layout.Program, "stubs", "manifest"), Environment.GetEnvironmentVariable("OPENVERSE_ASSET_FALLBACK"));
if (assetsOnly)
{
    app.MapGet("/{**path}", context =>
    {
        Console.WriteLine($"\n{context.Request.Method} {context.Request.Path}");
        return assets.Handle(context);
    });
    app.Run();
    return 0;
}

if (port > 0 && !GameData.Usable(Path.Combine(Layout.CardMasterDir, Layout.CardMasterName))
    && !GameData.Prepare(GameInstall.Find(), clientData, Layout.Data, Console.WriteLine).CardMaster)
{
    Console.Error.WriteLine($"There is no usable card data. Host once with OpenVerse on a Windows PC that has the game, copy {Layout.CardMasterName} and the engine folder from its %LOCALAPPDATA%\\OpenVerse to {Layout.Data}, and start this again.");
    return 78;  // EX_CONFIG, which systemd is told not to retry
}

var stubs = new Dictionary<string, string>();
var stubDir = Path.Combine(Layout.Program, "stubs");
if (Directory.Exists(stubDir))
    foreach (var f in Directory.GetFiles(stubDir, "*.json"))
        stubs[Path.GetFileNameWithoutExtension(f)] = File.ReadAllText(f);

var udids = new ConcurrentDictionary<string, string>();

var dbPath = DeckStore.DefaultPath;
var deckStore = new DeckStore(dbPath);
var unlockStore = new UnlockStore(dbPath);
var guildHandler = new GuildHandler(unlockStore);
List<DefaultDeckBuilder.DefaultDeck> defaultDecks = [];
var starterSrc = Path.Combine(Layout.Program, "data", "starter_decks.json");
if (File.Exists(starterSrc))
{
    using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(starterSrc));
    defaultDecks = doc.RootElement.EnumerateArray().Select(e => new DefaultDeckBuilder.DefaultDeck(
        e.GetProperty("class_id").GetInt32(),
        [.. e.GetProperty("card_id_array").EnumerateArray().Select(c => c.GetInt32())])).ToList();
    Console.WriteLine($"DefaultDecks: loaded {defaultDecks.Count} official starter decks");
}
else
{
    var defaultDeckSrc = Path.Combine(Layout.Program, "data", "shadowverse_ja.json");
    if (File.Exists(defaultDeckSrc))
    {
        using var fs = File.OpenRead(defaultDeckSrc);
        defaultDecks = DefaultDeckBuilder.Build(fs);
        Console.WriteLine($"DefaultDecks: built {defaultDecks.Count} starter decks (generated fallback)");
    }
}
var introSeries = IntroSeries.Load();
Console.WriteLine($"IntroDecks: loaded {introSeries.Count} periods, {introSeries.Sum(x => x.Decks.Count)} decks");

var conductErrors = 0;
var deckCodeStore = new DeckCodeStore(DeckCodeStore.DefaultPath);
var purgedCodes = deckCodeStore.PurgeOlderThan(TimeSpan.FromDays(30));
if (purgedCodes > 0) Console.WriteLine($"DeckCodes: purged {purgedCodes} codes older than 30 days");
var deckCodeHandler = new DeckCodeHandler(deckCodeStore);

var users = new UserStore();
var hostName = NameResolver.Resolve();
Console.WriteLine($"Name: host = {hostName ?? "(unresolved, using generated)"}");
// by udid, or by address for a player whose game has not made one yet
var postedNames = new ConcurrentDictionary<string, string>();
var rooms = new RoomStore();
var battleDeckStore = new BattleDeckStore(dbPath);
if (port > 0)
{
    GameData.CopyTables(clientData, Layout.Engine, Console.WriteLine);
    BattleServer.StartEngine(Layout.CardMasterDir, Layout.Engine);
}
var battle = new BattleServer(battleDeckStore, Layout.CardMasterDir);
var nodeUrl = Environment.GetEnvironmentVariable("OPENVERSE_NODE_URL");

var dataDir = Path.Combine(Layout.Program, "data");
var cardDataPath = Path.Combine(dataDir, "shadowverse_ja.json");
HashSet<int> LoadIds(string p) => File.Exists(p)
    ? [.. File.ReadLines(p).Select(l => int.TryParse(l.Trim(), out var n) ? n : -1).Where(n => n >= 0)]
    : [];
Dictionary<int, string[]> LoadTextIds(string p)
{
    var d = new Dictionary<int, string[]>();
    if (!File.Exists(p)) return d;
    foreach (var line in File.ReadLines(p))
    {
        var parts = line.Split('\t');
        if (parts.Length < 2 || !int.TryParse(parts[0], out var id)) continue;
        d[id] = [.. Enumerable.Range(1, 4).Select(i => i < parts.Length ? parts[i] : "")];
    }
    return d;
}
Dictionary<int, string> LoadVoiceCues(string p)
{
    var d = new Dictionary<int, string>();
    if (!File.Exists(p)) return d;
    foreach (var line in File.ReadLines(p))
    {
        var parts = line.Split('\t');
        if (parts.Length < 2 || !int.TryParse(parts[0], out var id)) continue;
        var cues = parts[1].Trim();
        if (cues.Length > 0) d[id] = cues;
    }
    return d;
}
var textIds = LoadTextIds(Path.Combine(dataDir, "text_ids.tsv"));
var voiceCues = LoadVoiceCues(Path.Combine(dataDir, "voice_cues.tsv"));
var cvIds = LoadIds(Path.Combine(dataDir, "cv_ids.txt"));
var tnKeysPath = Path.Combine(dataDir, "tn_keys.txt");
var tnKeys = File.Exists(tnKeysPath)
    ? File.ReadLines(tnKeysPath).Select(l => l.Trim()).Where(l => l.Length > 0).ToHashSet()
    : new HashSet<string>();
// off by default, since a stock client draws no shimmer, related-card navigation breaks and the extra rows upset the
// collection sort
var premiumEnabled = Environment.GetEnvironmentVariable("OPENVERSE_PREMIUM") == "1";
// The shadowverse_ja.json reconstruction stops at set 129 and maps some voices wrong, so it is only the fallback
var realMasterGz = Path.Combine(Layout.CardMasterDir, Layout.CardMasterName);
string cardCsv;
if (File.Exists(realMasterGz))
{
    using var fz = File.OpenRead(realMasterGz);
    using var gz = new System.IO.Compression.GZipStream(fz, System.IO.Compression.CompressionMode.Decompress);
    using var sr = new StreamReader(gz);
    cardCsv = sr.ReadToEnd();
    Console.WriteLine($"CardMaster: loaded {cardCsv.Split('\n').Length} real rows from {realMasterGz}");
}
else if (File.Exists(cardDataPath))
{
    using var fs = File.OpenRead(cardDataPath);
    cardCsv = CardMasterBuilder.BuildCsv(fs, textIds, cvIds, tnKeys, premiumEnabled, voiceCues);
    Console.WriteLine($"CardMaster: built {cardCsv.Split('\n').Length - 1} rows from {cardDataPath} (reconstruction fallback)");
}
else
{
    cardCsv = "";
    Console.WriteLine("CardMaster: no source, serving empty CSV");
}
var deckHandler = new DeckHandler(deckStore, defaultDecks, introSeries,
    new AutoDeck(introSeries.SelectMany(s => s.Decks), defaultDecks, cardCsv, stubs.GetValueOrDefault("load_index")));
var roomHandler = new RoomHandler(rooms, users, deckHandler.Find, battleDeckStore, battle.Rooms, battle.HasSeat);
var practicePath = Path.Combine(Layout.Program, "data", "practice_info.json");
var practiceRoster = File.Exists(practicePath) ? File.ReadAllText(practicePath).Trim() : "[]";
var practiceHandler = new PracticeHandler(practiceRoster, deckHandler);
Console.WriteLine($"Practice: {(practiceRoster == "[]" ? "no roster" : $"loaded {System.Text.Json.JsonDocument.Parse(practiceRoster).RootElement.GetArrayLength()} opponents")}");

string Hash(string csv) => "openverse-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(csv)))[..12].ToLowerInvariant();
var cardMasterPayload = CardMasterCodec.Encode(cardCsv);
var cardMasterHash = Hash(cardCsv);

// The client caches the master under its hash, so a flip needs a different one. Every deck screen reads the first of
// the two masters, and the second stays real for the battle
var editorCsv = UnlimitedUnlock.ClearResurgent(cardCsv);
var unlockedMasterPayload = CardMasterCodec.Encode(editorCsv, cardCsv);
var unlockedMasterHash = Hash(editorCsv);
var unlockedRestrictedJson = UnlimitedUnlock.RestrictedListJson(cardCsv);
Console.WriteLine($"UnlimitedUnlock: {unlockedRestrictedJson.Split("\":").Length - 1} base cards raised to {UnlimitedUnlock.MaxCopies} copies");

string userCardListJson = "[]";
string unlockedUserCardListJson = "[]";
if (File.Exists(realMasterGz))
{
    userCardListJson = UserCardListBuilder.BuildFromCsv(cardCsv);
    unlockedUserCardListJson = UserCardListBuilder.BuildFromCsv(cardCsv, UnlimitedUnlock.MaxCopies);
    Console.WriteLine($"UserCardList: granted {userCardListJson.Split("\"card_id\"").Length - 1} cards (from real master)");
}
else if (File.Exists(cardDataPath))
{
    using var fs = File.OpenRead(cardDataPath);
    userCardListJson = UserCardListBuilder.BuildJson(fs, premium: premiumEnabled);
    Console.WriteLine($"UserCardList: granted {userCardListJson.Split("\"card_id\"").Length - 1} cards");
}

var leaderSkinListPath = Path.Combine(Layout.Program, "data", "leader_skin_list.json");
var leaderSkinListJson = File.Exists(leaderSkinListPath) ? File.ReadAllText(leaderSkinListPath).Trim() : "[]";
Console.WriteLine($"LeaderSkinList: {(leaderSkinListJson == "[]" ? "none granted" : $"granted {JsonDocument.Parse(leaderSkinListJson).RootElement.GetArrayLength()} skins")}");

var sleeveManifest = Path.Combine(stubDir, "manifest", "sleeve_assetmanifest");
var sleeveListJson = SleeveListBuilder.BuildJson(sleeveManifest);
Console.WriteLine($"SleeveList: granted {sleeveListJson.Split("\"sleeve_id\"").Length - 1} sleeves");

app.MapGet("/openverse/version", () => BuildInfo.Version);
app.MapGet("/openverse/status", (HttpContext context) =>
{
    // With a tunnel on this machine strangers come from loopback too, but with another Host header
    if (context.Connection.RemoteIpAddress is not { } from || !IPAddress.IsLoopback(from) || context.Request.Host.Host != "127.0.0.1") return Results.NotFound();
    var (present, playing, max) = battle.Rooms();
    return Results.Ok(new ServerStatus(BuildInfo.Version, started, present.Union(playing).Count(), max, BattleServer.EngineRuns, Environment.WorkingSet));
});

app.MapMethods("/{**path}", ["GET", "POST"], async context =>
{
    if (context.WebSockets.IsWebSocketRequest) { await battle.Accept(context); return; }

    var req = context.Request;
    using var ms = new MemoryStream();
    await req.Body.CopyToAsync(ms);
    var body = ms.ToArray();
    var path = req.Path.Value ?? "";

    string? Hdr(string name) { var v = req.Headers[name]; return v.Count > 0 ? v.ToString() : null; }
    var sid = Hdr("SID");
    var rawUdid = Hdr("UDID");
    string? udid = null;
    if (rawUdid is not null)
    {
        udid = HeaderCodec.Decode(rawUdid);
        if (sid is not null) udids[sid] = udid;
    }
    else if (sid is not null)
        udids.TryGetValue(sid, out udid);

    Console.WriteLine($"\n{req.Method} {path}  ({body.Length} bytes) udid={udid}");
    var address = context.Connection.RemoteIpAddress;
    if (path.Equals("/openverse/name", StringComparison.OrdinalIgnoreCase))
    {
        var posted = System.Text.Encoding.UTF8.GetString(body).Trim();
        if (posted.Length > 0) postedNames[udid ?? address?.ToString() ?? ""] = posted;
        context.Response.StatusCode = 204;
        return;
    }

    // A joining player's decks live on their own machine. Its launcher brings them in and takes the changes back
    var changes = path.Equals("/openverse/decks/changes", StringComparison.OrdinalIgnoreCase);
    if (changes || path.Equals("/openverse/decks", StringComparison.OrdinalIgnoreCase))
    {
        if (udid is null) { context.Response.StatusCode = 400; return; }
        if (req.Method == "POST")
        {
            List<Deck>? pushed = null;
            try { pushed = JsonSerializer.Deserialize<List<Deck>>(body); }
            catch (JsonException e) { Console.WriteLine($"Decks: unreadable ({e.Message})"); }
            if (pushed is not { Count: > 0 }) { context.Response.StatusCode = 400; return; }
            // The game is open by then and may have just saved a deck here
            if (changes) deckStore.Merge(udid, pushed);
            else deckStore.ReplaceAll(udid, pushed);
            Console.WriteLine($"Decks: {pushed.Count} {(changes ? "compared" : "brought in")}");
            context.Response.StatusCode = 204;
            return;
        }
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsync(JsonSerializer.Serialize(deckStore.All(udid)));
        return;
    }

    if (udid is not null)
    {
        // Through a tunnel everyone comes from loopback, so a name left under an address is only for the next new player
        if (!users.Knows(udid) && !postedNames.ContainsKey(udid) && postedNames.TryRemove(address?.ToString() ?? "", out var left))
            postedNames[udid] = left;
        var resolved = postedNames.GetValueOrDefault(udid) ?? (address is not null && IPAddress.IsLoopback(address) ? hostName : null);
        if (resolved is not null) users.GetOrCreate(udid).Name = resolved;
    }
    string? reqJson = null;
    if (udid is not null && body.Length > 32)
    {
        try
        {
            reqJson = WireCodec.DecodeRequest(body, udid);
            Console.WriteLine($"  req: {LogMask.Request(reqJson)}");
            foreach (var ce in ClientLog.Read(reqJson))
            {
                conductErrors++;
                Console.WriteLine($"  {ce}  [{conductErrors} this session]");
            }
        }
        catch (Exception e) { Console.WriteLine($"  decode failed: {e.Message}"); }
    }

    // DeckCreateMenuUI only checks that each id is in the master, so a code can bring in a mixed-class deck without the unlock
    if (path.Equals("/openverse/deckcode", StringComparison.OrdinalIgnoreCase))
    {
        var (rc, minted) = deckCodeHandler.Handle(System.Text.Encoding.UTF8.GetString(body));
        Console.WriteLine($"  -> [deckcode rc={rc}] {minted}");
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsync(minted);
        return;
    }

    if (AssetServer.CanHandle(path)) { await assets.Handle(context); return; }

    // This route is not encrypted: the request is raw msgpack, the reply base64 msgpack
    if (DeckCodeHandler.CanHandle(path))
    {
        string reqMp;
        try { reqMp = MessagePackSerializer.ConvertToJson(body); }
        catch { reqMp = "{}"; }
        Console.WriteLine($"  deck_code req: {LogMask.Request(reqMp)}");
        var (rc, data) = deckCodeHandler.Handle(reqMp);
        long dcNow = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var wrapped = $"{{\"data_headers\":{{\"result_code\":{rc},\"servertime\":{dcNow}}},\"data\":{data}}}";
        Console.WriteLine($"  -> [deck_code rc={rc}] {data}");
        await context.Response.WriteAsync(Convert.ToBase64String(MessagePackSerializer.ConvertFromJson(wrapped)));
        return;
    }

    if (udid is not null)
        await context.Response.WriteAsync(WireCodec.EncodeResponse(Response(path, reqJson, udid), udid));
    else
        await context.Response.WriteAsync("{}");

    string WithName(string stub, string userKey)
    {
        var name = users.GetOrCreate(userKey).Name;
        var quoted = JsonSerializer.Serialize(name);
        return stub.Replace("\"__OPENVERSE_NAME__\"", quoted);
    }

    string Response(string p, string? json, string userKey)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        // SignUpTask reads the ids from data_headers and not data, and aborts on a udid that is not its own
        if (p.Contains("tool/signup"))
        {
            var u = users.GetOrCreate(userKey);
            Console.WriteLine($"  -> [signup] viewer_id={u.ViewerId}");
            return $"{{\"data_headers\":{{\"result_code\":1,\"servertime\":{now},\"viewer_id\":{u.ViewerId},\"short_udid\":{u.ViewerId},\"udid\":\"{userKey}\"}},\"data\":{{}}}}";
        }
        string data;
        string handler;
        var resultCode = 1;
        if (DeckHandler.CanHandle(p) && json is not null) { handler = "deck"; data = deckHandler.Handle(p, json, userKey); }
        else if (RoomHandler.CanHandle(p) && json is not null) { handler = "room"; (resultCode, data) = roomHandler.Handle(p, json, userKey, context.Connection.RemoteIpAddress?.ToString() ?? "", nodeUrl ?? context.Request.Host.Value ?? ""); }
        else if (GuildHandler.CanHandle(p)) { handler = "guild"; (resultCode, data) = guildHandler.Handle(p, userKey); }
        else if (p.Contains("immutable_data/card_master"))
        {
            handler = "card_master";
            data = $"{{\"card_master\":\"{(unlockStore.IsOn(userKey) ? unlockedMasterPayload : cardMasterPayload)}\"}}";
        }
        else if (p.Contains("load/index"))
        {
            handler = "stub:load_index";
            var unlocked = unlockStore.IsOn(userKey);
            var raw = WithName(stubs.GetValueOrDefault("load_index", "{}"), userKey);
            raw = raw.Replace("\"user_sleeve_list\": []", "\"user_sleeve_list\": " + sleeveListJson);
            raw = raw.Replace("\"user_leader_skin_list\": []", "\"user_leader_skin_list\": " + leaderSkinListJson);
            if (unlocked)
                raw = raw.Replace("\"unlimited_restricted_base_card_id_list\": {}", "\"unlimited_restricted_base_card_id_list\": " + unlockedRestrictedJson);
            var deckGroups = deckHandler.BuildLoadIndexDeckGroups(userKey);
            var deckGroupsInner = deckGroups.Substring(1, deckGroups.Length - 2);
            // Without open_battle_field_id_list the battle scene NREs in CalculationRandomStage
            const string battleFields = "[1,2,3,4,5,6,7,10,18,30,31,41,43,51,61,71]";
            var hash = unlocked ? unlockedMasterHash : cardMasterHash;
            var cards = unlocked ? unlockedUserCardListJson : userCardListJson;
            data = raw.TrimEnd().EndsWith("}")
                ? raw.TrimEnd().TrimEnd('}') + $",\"card_master_hash\":\"{hash}\",\"user_card_list\":{cards},\"open_battle_field_id_list\":{battleFields},{deckGroupsInner}}}"
                : raw;
            unlockStore.MarkServed(userKey);
        }
        else if (p.Contains("mypage/index"))
        {
            handler = "stub:mypage_index";
            data = WithName(stubs.GetValueOrDefault("mypage_index", "{}"), userKey);
            guildHandler.ArmFromHome(userKey);
            // The login bonus prompt has a back-to-title button, the only way to send a client back through login
            if (unlockStore.ReloadPending(userKey) && data.TrimEnd().EndsWith("}"))
            {
                data = data.TrimEnd().TrimEnd('}') + ",\"can_give_daily_login_bonus\":true}";
                Console.WriteLine("  [guild] unlock change pending, asking the client to go back to the title");
            }
        }
        else if (p.Contains("mypage/refresh")) { handler = "stub:mypage_refresh"; data = stubs.GetValueOrDefault("mypage_refresh", "{}"); }
        else if (p.Contains("introduce_deck/series_list")) { handler = "introduce_deck_series"; data = deckHandler.IntroduceDeckSeriesList(); }
        else if (p.Contains("introduce_deck/info")) { handler = "introduce_deck"; data = deckHandler.IntroduceDeckInfo(json ?? "{}"); }
        else if (PracticeHandler.CanHandle(p)) { handler = "practice"; data = practiceHandler.Handle(p, userKey); }
        else if (p.Contains("game_start")) { handler = "stub:game_start"; data = stubs.GetValueOrDefault("game_start", "{}"); }
        else { handler = "UNHANDLED"; data = "{}"; }
        Console.WriteLine($"  -> [{handler} rc={resultCode}] {data.Substring(0, Math.Min(200, data.Length))}");
        return $"{{\"data_headers\":{{\"result_code\":{resultCode},\"servertime\":{now}}},\"data\":{data}}}";
    }
});

app.Run();
return 0;

public partial class Program;
