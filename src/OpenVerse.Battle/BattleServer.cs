using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using OpenVerse.Common;

namespace OpenVerse.Battle;

// Present also holds a room that emptied a moment ago
public sealed record BattleRooms(string[] Present, string[] Playing, int? Max);

public sealed class BattleServer
{
    // BestHTTP answers the pings off its receive thread, and both limits have to fit inside the client's 95s BattleStop
    public static readonly WebSocketOptions Sockets = new()
    {
        KeepAliveInterval = TimeSpan.FromSeconds(15),
        KeepAliveTimeout = TimeSpan.FromSeconds(30),
    };

    readonly SessionManager _sessions = new();
    readonly BattleHub _hub;

    public BattleServer(BattleDeckStore decks, string cardMasterDir) =>
        _hub = new BattleHub(_sessions, decks, BaseCardIdMap.Load(cardMasterDir), CardCostMap.Load(cardMasterDir));

    public bool HasSeat(string roomId, string udid) => _sessions.HasSeat(roomId, udid);

    public BattleRooms Rooms() => new(_sessions.Rooms(), Engine.ShadowBridge.Pool?.Rooms ?? [], Engine.ShadowBridge.MaxRooms);

    public static bool EngineRuns => Engine.ShadowBridge.Pool is not null;

    public static void StartEngine(string cardMasterDir, string engineDir)
    {
        var gz = Path.Combine(cardMasterDir, Layout.CardMasterName);
        if (!File.Exists(gz)) { Console.WriteLine("Engine: no card master, not started"); return; }
        if (!File.Exists(Path.Combine(engineDir, "Assembly-CSharp.dll"))) { Console.WriteLine("Engine: assemblies not present, not started"); return; }
        Engine.EngineContext.GameDir = engineDir;
        try
        {
            using var fs = File.OpenRead(gz);
            using var z = new System.IO.Compression.GZipStream(fs, System.IO.Compression.CompressionMode.Decompress);
            using var sr = new StreamReader(z);
            var t0 = DateTime.UtcNow;
            var csv = sr.ReadToEnd();

            Console.WriteLine(Engine.ShadowBridge.Init(csv, Engine.ShadowBridge.EngineRole.AnswerBlanks)
                ? $"Engine: ready in {(DateTime.UtcNow - t0).TotalMilliseconds:F0}ms, role={Engine.ShadowBridge.Role}, client={Engine.ClientImage.Describe()}, memory for {Engine.ShadowBridge.MaxRooms?.ToString() ?? "any number of"} rooms"
                : $"Engine: off ({Engine.ShadowBridge.Failure})");
        }
        catch (Exception e) { Console.WriteLine($"Engine: boot threw ({e.Message})"); }
    }

    public async Task Accept(HttpContext ctx)
    {
        var battleId = ctx.Request.Headers["BattleId"].ToString();
        var viewerIdEnc = ctx.Request.Headers["viewerId"].ToString();
        var userAgent = ctx.Request.Headers["User-Agent"].ToString();
        string viewerId;
        try { viewerId = WireCrypto.DecryptNode(viewerIdEnc); }
        catch { viewerId = viewerIdEnc; }

        var link = new Link(await ctx.WebSockets.AcceptWebSocketAsync());
        Console.WriteLine($"[{link.Name}] WS connect: battleId={battleId} viewerId={viewerId} UA={userAgent}");
        var ip = ctx.Connection.RemoteIpAddress?.ToString() ?? "";
        Session? session = null;
        link.OnEvent += (packet, binaries) =>
        {
            session ??= Join(link, battleId, viewerId, ip, packet, binaries);
            if (Link.Chatty || packet.EventName is not "alive")
                Console.WriteLine($"[{session.Id}] event: {packet.EventName ?? "(none)"} ackId={packet.AckId} binaries={binaries.Length}");
            session.Receive(link, packet, binaries);
        };
        try { await link.Run(ctx.RequestAborted); }
        finally
        {
            Console.WriteLine($"[{link.Name}] disconnect ({(link.SaidGoodbye ? "closed by the client" : "line lost")})");
            if (session?.Detach(link) == true) _ = Observe(_hub.Dropped(session), session, "drop");
        }
    }

    // A client that starts over sends InitNetwork first. One that only lost its line goes on where it was
    Session Join(Link link, string battleId, string viewerId, string ip, SocketPacket packet, byte[][] binaries)
    {
        var (uri, device, currentSeq) = Session.Head(packet, binaries);
        if (uri != "InitNetwork" && _sessions.Returning(battleId, device) is { } known)
        {
            var away = known.Away ? (DateTimeOffset.UtcNow - known.AwaySince).TotalSeconds : 0;
            Console.WriteLine($"[{link.Name}] is {known.Id} again after {away:F1}s");
            link.Name = known.Id;
            var resent = known.Attach(link, currentSeq);
            Console.WriteLine($"[{known.Id}] resent {resent} messages after {currentSeq}");
            _ = Observe(_hub.Returned(known), known, "return");
            return known;
        }
        var session = new Session(link, battleId, viewerId) { RemoteIp = ip, Device = device };
        Console.WriteLine($"[{link.Name}] is {session.Id}");
        link.Name = session.Id;
        session.OnMsg += (s, u, payload) => _ = Observe(_hub.Dispatch(s, u, payload), s, u);
        session.OnAliveEmit += s => _ = Observe(_hub.Alive(s), s, "alive");
        _ = Observe(_hub.Joined(session), session, "join");
        return session;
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
