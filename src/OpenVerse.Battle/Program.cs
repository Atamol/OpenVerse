using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using OpenVerse.Common;

namespace OpenVerse.Battle;

public partial class BattleServer
{
    public static event Action<Session>? SessionCreated;

    public static void Main(string[] args) => CreateApp(args).Run();

    // A host that never ran openverse-setup has no engine assemblies and still has to relay
    static void StartEngine(string dataDir)
    {
        var gz = Path.Combine(dataDir, "card_master_full.csv.gz");
        if (!File.Exists(gz)) { Console.WriteLine("Engine: no card master, not started"); return; }
        if (!File.Exists(Path.Combine(AppContext.BaseDirectory, "Assembly-CSharp.dll")))
        { Console.WriteLine("Engine: assemblies not present, not started"); return; }
        try
        {
            using var fs = File.OpenRead(gz);
            using var z = new System.IO.Compression.GZipStream(fs, System.IO.Compression.CompressionMode.Decompress);
            using var sr = new StreamReader(z);
            var t0 = DateTime.UtcNow;
            var csv = sr.ReadToEnd();

            // Printed so an env var that failed to parse, or a client the patch no longer fits, does not go unnoticed
            Console.WriteLine(Engine.ShadowBridge.Init(csv)
                ? $"Engine: ready in {(DateTime.UtcNow - t0).TotalMilliseconds:F0}ms, role={Engine.ShadowBridge.Role} (engine.txt), client={Engine.ClientImage.Describe()}, memory for {Engine.ShadowBridge.MaxRooms?.ToString() ?? "any number of"} rooms"
                : $"Engine: off ({Engine.ShadowBridge.Failure})");
        }
        catch (Exception e) { Console.WriteLine($"Engine: boot threw ({e.Message})"); }
    }

    public static WebApplication CreateApp(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        var app = builder.Build();
        // A pulled cable sends no FIN, so without pings ReceiveAsync blocks forever and the peer never hears of it.
        // BestHTTP answers them off its receive thread, and both limits fit inside the client's 95s BattleStop
        app.UseWebSockets(new WebSocketOptions
        {
            KeepAliveInterval = TimeSpan.FromSeconds(15),
            KeepAliveTimeout = TimeSpan.FromSeconds(30),
        });

        var sessions = new SessionManager();
        // The API writes the resolved decks into the same db
        var dbPath = Environment.GetEnvironmentVariable("OPENVERSE_DECK_DB")
            ?? Path.Combine(AppContext.BaseDirectory, "openverse.db");
        var dataDir = Path.Combine(AppContext.BaseDirectory, "data");
        var hub = new BattleHub(sessions, new BattleDeckStore(dbPath), BaseCardIdMap.Load(dataDir), CardCostMap.Load(dataDir));

        StartEngine(dataDir);

        // A room id is all it takes to walk into a room, so the list takes the launcher's key. Coming from this machine
        // proves nothing behind a tunnel
        var key = Environment.GetEnvironmentVariable("OPENVERSE_ROOMS_KEY");
        app.MapGet("/rooms", (HttpContext ctx) =>
            string.IsNullOrEmpty(key) || ctx.Request.Headers["X-Rooms-Key"] != key
                ? Results.NotFound()
                : Results.Json(new { present = sessions.Rooms(), playing = Engine.ShadowBridge.Pool?.Rooms ?? [], max = Engine.ShadowBridge.MaxRooms }));

        app.Map("/{**_}", async (HttpContext ctx) =>
        {
            if (!ctx.WebSockets.IsWebSocketRequest) { ctx.Response.StatusCode = 400; return; }

            var battleId = ctx.Request.Headers["BattleId"].ToString();
            var viewerIdEnc = ctx.Request.Headers["viewerId"].ToString();
            var userAgent = ctx.Request.Headers["User-Agent"].ToString();
            string viewerId;
            try { viewerId = WireCrypto.DecryptNode(viewerIdEnc); }
            catch { viewerId = viewerIdEnc; }

            Console.WriteLine($"WS connect: battleId={battleId} viewerId={viewerId} UA={userAgent}");
            var ws = await ctx.WebSockets.AcceptWebSocketAsync();
            var session = new Session(ws, battleId, viewerId) { RemoteIp = ctx.Connection.RemoteIpAddress?.ToString() ?? "" };
            session.OnEvent += (s, pkt, bin) =>
            {
                if (Session.Chatty || pkt.EventName is not "alive")
                    Console.WriteLine($"[{s.Id}] event: {pkt.EventName ?? "(none)"} ackId={pkt.AckId} binaries={bin.Length}");
            };
            // Nothing else observes these tasks, and a message lost to a throw leaves the peer waiting on its playSeq
            session.OnMsg += (s, uri, payload, ackId) => _ = Observe(hub.Dispatch(s, uri, payload, ackId), s, uri);
            session.OnAliveEmit += s => _ = Observe(hub.Alive(s), s, "alive");
            sessions.Add(session);
            SessionCreated?.Invoke(session);
            try { await session.Run(ctx.RequestAborted); }
            finally
            {
                // Notify before Remove so the peer lookup still resolves the survivor. A throw here must not skip Remove
                try { await hub.PeerClosed(session); }
                catch (Exception e) { Console.WriteLine($"[{session.Id}] peer-closed notify failed: {e.Message}"); }
                sessions.Remove(session);
                hub.SessionGone(session);
                Console.WriteLine($"[{session.Id}] disconnect");
            }
        });

        return app;
    }

    static async Task Observe(Task work, Session s, string what)
    {
        try { await work; }
        catch (Exception e)
        {
            Console.WriteLine($"[{s.Id}] {what} HANDLER THREW, the peer never got this message: {e}");
        }
    }
}
