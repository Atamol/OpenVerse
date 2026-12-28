using System.Text.Json;
using System.Text.Json.Nodes;
using OpenVerse.Common;

namespace OpenVerse.Battle;

// Outlives its Link. Both sides number their messages, so whatever a broken line swallowed is sent again on the next one
public sealed class Session
{
    public string Id { get; } = Guid.NewGuid().ToString("N")[..12];
    public string BattleId { get; }
    public string ViewerId { get; }
    public string RemoteIp { get; init; } = "";
    // the client's UDID, since two installs can send the same viewer id
    public string Device { get; init; } = "";
    public DateTimeOffset Since { get; } = DateTimeOffset.UtcNow;
    public bool Loaded { get; set; }
    public bool MulliganDone { get; set; }
    public bool Ready { get; set; }
    public bool RoomReadySent { get; set; }
    public bool InitBattleSent { get; set; }
    public bool MatchedSent { get; set; }
    public DateTimeOffset LastHeard { get; set; } = DateTimeOffset.UtcNow;
    public bool BattleStartSent { get; set; }
    public bool DealSent { get; set; }
    public DateTimeOffset LastEcho { get; set; }
    // The battle has a result, but this client has not seen yet how it came about
    public bool Behind { get; set; }
    // Deck cards are indexed 1..40, so the opening hand is 1-3 and redraws start at 4
    public int NextDeckIdx { get; set; } = 4;
    // hand position -> replacement deck slot
    public Dictionary<int, int> Redraws { get; } = new();
    // the Swap's idxList as sent, which is the order the returned cards went back into the deck
    public List<int>? SwapOrder { get; set; }

    public bool Entered { get; set; }
    public bool Left { get; set; }
    // It came into the room while the owner was still in the last match, so the owner has yet to hear of it
    public bool Unannounced { get; set; }
    public bool PeerLost { get; set; }
    // back from a battle, where the client shows its last opponent again whether anybody is there or not
    public bool ShowsLastPeer { get; set; }
    public bool Away { get; private set; }
    public DateTimeOffset AwaySince { get; private set; }

    readonly object _gate = new();
    Link? _link;
    int _playSeq;
    int? _pubSeq;
    // Seq is 0 for a message that has no playSeq
    readonly List<(int Seq, string Json)> _unconfirmed = new();

    public event Action<Session, string, JsonNode?>? OnMsg;
    public event Action<Session>? OnAliveEmit;

    public Session(Link link, string battleId, string viewerId)
    {
        _link = link;
        BattleId = battleId;
        ViewerId = viewerId;
    }

    // The client drops the messages it already has
    public int Attach(Link link, int currentSeq)
    {
        lock (_gate)
        {
            _link?.Drop();
            (_link, Away) = (link, false);
            Confirm(currentSeq);
            foreach (var (_, json) in _unconfirmed) Push(link, "synchronize", json);
            return _unconfirmed.Count;
        }
    }

    public bool Detach(Link link)
    {
        lock (_gate)
        {
            if (_link != link) return false;
            (_link, Away, AwaySince) = (null, true, DateTimeOffset.UtcNow);
            return true;
        }
    }

    void Confirm(int currentSeq)
    {
        lock (_gate) _unconfirmed.RemoveAll(m => m.Seq > 0 && m.Seq <= currentSeq);
    }

    // A hand emit is a bare list with the UDID in third place
    public static (string Uri, string Device, int CurrentSeq) Head(SocketPacket packet, byte[][] binaries)
    {
        try
        {
            if (packet.EventName == "hand" && binaries.Length > 0)
                return ("", BattleCodec.DecodeHand(binaries[0])[2]?.ToString() ?? "", 0);
            if (packet.EventName is "msg" or "alive" && binaries.Length > 0 && JsonNode.Parse(BattleCodec.DecodeMsg(binaries[0])) is JsonObject body)
                return (body["uri"]?.ToString() ?? "", body["uuid"]?.ToString() ?? "", int.TryParse(body["currentSeq"]?.ToString(), out var seq) ? seq : 0);
        }
        catch (Exception e) { Console.WriteLine($"{packet.EventName} decode failed: {e.Message}"); }
        return ("", "", 0);
    }

    public void Receive(Link link, SocketPacket packet, byte[][] binaries)
    {
        // The Gungnir heartbeat never reaches the hub, so a live but idle peer would look silent from there
        LastHeard = DateTimeOffset.UtcNow;
        void Ack(int number) { if (packet.AckId is int id) link.Send("4" + SocketPacket.Ack(id, [number]).Serialize()); }

        switch (packet.EventName)
        {
            case "alive":
                Confirm(Head(packet, binaries).CurrentSeq);
                Ack(0);
                OnAliveEmit?.Invoke(this);
                break;
            // Only the kinds that want an ack carry a number
            case "hand" when packet.AckId is not null && binaries.Length > 0:
                try
                {
                    var number = BattleCodec.DecodeHandPubSeq(binaries[0]);
                    IsNew(number);
                    Ack(number);
                }
                catch (Exception e) { Console.WriteLine($"[{Id}] hand decode failed: {e.Message}"); }
                break;
            case "msg" when binaries.Length > 0:
                try
                {
                    var body = JsonNode.Parse(BattleCodec.DecodeMsg(binaries[0]));
                    var number = body?["pubSeq"]?.GetValue<int>() ?? 0;
                    // The client waits for this before it sends its next one, and stops listening after three seconds
                    Ack(number);
                    if (IsNew(number)) OnMsg?.Invoke(this, body?["uri"]?.GetValue<string>() ?? "", body);
                    else Console.WriteLine($"[{Id}] pubSeq {number} again, only acked");
                }
                catch (Exception e) { Console.WriteLine($"[{Id}] msg decode failed: {e.Message}"); }
                break;
        }
    }

    // A message without a number is never sent twice
    bool IsNew(int pubSeq)
    {
        if (pubSeq <= 0) return true;
        lock (_gate)
        {
            if (pubSeq <= _pubSeq) return false;
            _pubSeq = pubSeq;
            // The client sends nothing new before it has these
            _unconfirmed.RemoveAll(m => m.Seq == 0);
            return true;
        }
    }

    public Task SendMsg(string uri, object payload, bool withPlaySeq = true)
    {
        var envelope = new JsonObject { ["uri"] = uri };
        var body = JsonNode.Parse(JsonSerializer.Serialize(payload)) as JsonObject;
        if (body is not null) foreach (var (k, v) in body) if (k != "uri") envelope[k] = v?.DeepClone();
        lock (_gate)
        {
            var seq = withPlaySeq ? ++_playSeq : 0;
            if (seq > 0) envelope["playSeq"] = seq;
            var json = envelope.ToJsonString();
            Console.WriteLine($"[{Id}] {(Away ? "keep" : "send")} {uri}: {json}");
            // The client waits for these two. Whatever else has no number is worth nothing later
            if (seq > 0 || uri is "InitNetwork" or "BattleStart") _unconfirmed.Add((seq, json));
            if (_link is { } link) Push(link, "synchronize", json);
        }
        return Task.CompletedTask;
    }

    // peer is one of the client's own words: ONLINE, WAITING, OFFLINE or TIMEOUT
    public void SendAlive(string peer)
    {
        var envelope = new JsonObject
        {
            ["uri"] = "Gungnir",
            // The client reads scs first, and OFFLINE there means it is cut off itself, so it never looks at ocs
            ["scs"] = "ONLINE",
            ["ocs"] = peer,
        };
        lock (_gate)
        {
            // The client goes back to the message after this one if it has waited three seconds for an ack, and only then
            if (_pubSeq is int last) (envelope["reqResend"], envelope["clientPubSeq"]) = (1, last);
            if (_link is { } link) Push(link, "alive", envelope.ToJsonString());
        }
    }

    static void Push(Link link, string name, string json) =>
        link.Send($"451-[\"{name}\",{{\"_placeholder\":true,\"num\":0}}]", BattleCodec.EncodeMsg(json));
}
