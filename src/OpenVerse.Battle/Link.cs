using System.Net.WebSockets;
using System.Text;
using System.Threading.Channels;

namespace OpenVerse.Battle;

public sealed class Link(WebSocket ws)
{
    public static readonly bool Chatty =
        Environment.GetEnvironmentVariable("OPENVERSE_LOG_FRAMES")?.Trim().ToLowerInvariant() is "1" or "true" or "on";

    // The client reads neither of these and keeps to 2 and 5 seconds of its own
    const int PingIntervalMs = 2000, PingTimeoutMs = 5000;

    static bool Keepalive(string text) =>
        text.StartsWith('2') || text.StartsWith('3') || text.Contains("\"alive\"", StringComparison.Ordinal);

    // A header and its attachment are one item, or two threads that send at once could mix theirs up
    readonly Channel<(string Text, byte[]? Binary)> _outgoing = Channel.CreateUnbounded<(string, byte[]?)>();

    public string Name { get; set; } = Guid.NewGuid().ToString("N")[..12];

    public bool SaidGoodbye { get; private set; }

    public event Action<SocketPacket, byte[][]>? OnEvent;

    public async Task Run(CancellationToken ct)
    {
        Send($"0{{\"sid\":\"{Name}\",\"upgrades\":[],\"pingInterval\":{PingIntervalMs},\"pingTimeout\":{PingTimeoutMs},\"maxPayload\":1000000}}");
        Send("40");

        var writer = WriteLoop(ct);
        try { await ReadLoop(ct); }
        catch (Exception e) when (e is WebSocketException or IOException or OperationCanceledException) { Console.WriteLine($"[{Name}] {e.Message}"); }
        finally { _outgoing.Writer.TryComplete(); await writer; }
    }

    public void Send(string text, byte[]? binary = null)
    {
        if (Chatty || !Keepalive(text)) Console.WriteLine($"[{Name}] >> {text}");
        _outgoing.Writer.TryWrite((text, binary));
    }

    public void Drop() => ws.Abort();

    async Task ReadLoop(CancellationToken ct)
    {
        var buf = new byte[65536];
        var pending = new List<byte[]>();
        SocketPacket? pendingPacket = null;

        while (ws.State == WebSocketState.Open)
        {
            using var ms = new MemoryStream();
            WebSocketReceiveResult r;
            do
            {
                r = await ws.ReceiveAsync(buf, ct);
                if (r.MessageType == WebSocketMessageType.Close) { SaidGoodbye = true; return; }
                ms.Write(buf, 0, r.Count);
            } while (!r.EndOfMessage);

            var frame = ms.ToArray();
            if (r.MessageType == WebSocketMessageType.Text)
            {
                var text = Encoding.UTF8.GetString(frame);
                if (Chatty || !Keepalive(text)) Console.WriteLine($"[{Name}] << {text}");
                var ep = EnginePacket.ParseText(text);
                if (ep.Type == EngineType.Ping) Send("3" + ep.Text);
                else if (ep.Type == EngineType.Message)
                {
                    var sp = SocketPacket.ParseText(ep.Text);
                    if (sp.Type == SocketType.Disconnect) SaidGoodbye = true;
                    else if (sp.Attachments == 0) OnEvent?.Invoke(sp, []);
                    else
                    {
                        pendingPacket = sp;
                        pending.Clear();
                    }
                }
            }
            else
            {
                if (Chatty) Console.WriteLine($"[{Name}] << <binary {frame.Length}B>");
                pending.Add(frame);
                if (pendingPacket is null || pending.Count < pendingPacket.Attachments) continue;
                OnEvent?.Invoke(pendingPacket, pending.ToArray());
                pendingPacket = null;
                pending.Clear();
            }
        }
    }

    async Task WriteLoop(CancellationToken ct)
    {
        try
        {
            await foreach (var (text, binary) in _outgoing.Reader.ReadAllAsync(ct))
            {
                await ws.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, ct);
                if (binary is not null) await ws.SendAsync(binary, WebSocketMessageType.Binary, true, ct);
            }
        }
        // The read loop reports a broken socket too
        catch (Exception e) when (e is WebSocketException or IOException or OperationCanceledException or ObjectDisposedException) { }
    }
}
