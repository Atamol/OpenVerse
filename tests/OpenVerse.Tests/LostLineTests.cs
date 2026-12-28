using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using OpenVerse.Battle;
using OpenVerse.Common;

namespace OpenVerse.Tests;

// The client gives up on a line that is quiet for five seconds and dials again in the middle of whatever it was doing
[Collection("Sqlite")]
public class LostLineTests : IClassFixture<LostLineTests.Fixture>
{
    public class Fixture : WebApplicationFactory<Program>, IDisposable
    {
        readonly string _db = Path.Combine(Path.GetTempPath(), $"ov-line-{Guid.NewGuid():N}.db");

        public Fixture() => Environment.SetEnvironmentVariable("OPENVERSE_DECK_DB", _db);

        void IDisposable.Dispose()
        {
            base.Dispose();
            SqliteConnection.ClearAllPools();
            File.Delete(_db);
        }
    }

    readonly Fixture _f;
    public LostLineTests(Fixture f)
    {
        _f = f;
        BattleHub.ReturnWindow = TimeSpan.FromSeconds(30);
        BattleHub.RoomWindow = TimeSpan.FromSeconds(180);
        BattleHub.ReportGrace = TimeSpan.FromSeconds(20);
        BattleHub.ResultScreen = TimeSpan.FromSeconds(60);
    }

    sealed class Player(WebApplicationFactory<Program> f, string room, string viewer)
    {
        readonly string _device = "device-" + viewer;
        readonly BlockingCollection<(string Event, JsonObject Body)> _heard = new();
        readonly BlockingCollection<string> _texts = new();
        WebSocket _ws = null!;
        int _pubSeq = 1, _ackId;

        public int CurrentSeq { get; private set; }

        public async Task<Player> Dial()
        {
            var client = f.Server.CreateWebSocketClient();
            client.ConfigureRequest = req => (req.Headers["BattleId"], req.Headers["viewerId"]) = (room, viewer);
            _ws = await client.ConnectAsync(new Uri(f.Server.BaseAddress, "/?EIO=4&transport=websocket"), default);
            _ = Listen(_ws);
            return this;
        }

        async Task Listen(WebSocket ws)
        {
            var buf = new byte[65536];
            var name = "";
            try
            {
                while (true)
                {
                    using var ms = new MemoryStream();
                    WebSocketReceiveResult r;
                    do
                    {
                        r = await ws.ReceiveAsync(buf, default);
                        if (r.MessageType == WebSocketMessageType.Close) return;
                        ms.Write(buf, 0, r.Count);
                    } while (!r.EndOfMessage);
                    if (r.MessageType == WebSocketMessageType.Text)
                    {
                        var text = Encoding.UTF8.GetString(ms.ToArray());
                        if (text.StartsWith("451-")) name = JsonNode.Parse(text[4..])![0]!.GetValue<string>();
                        else _texts.Add(text);
                        continue;
                    }
                    var body = JsonNode.Parse(BattleCodec.DecodeMsg(ms.ToArray()))!.AsObject();
                    CurrentSeq = Math.Max(CurrentSeq, body["playSeq"]?.GetValue<int>() ?? 0);
                    _heard.Add((name, body));
                }
            }
            catch (Exception e) when (e is IOException or WebSocketException or OperationCanceledException or ObjectDisposedException) { }
        }

        async Task<string> Emit(string name, JsonObject body)
        {
            body["uuid"] = _device;
            var number = body["pubSeq"]?.GetValue<int>();
            var id = number is null && name == "msg" ? "" : $"{++_ackId}";
            await Raw($"451-{id}[\"{name}\",{{\"_placeholder\":true,\"num\":0}}]");
            await _ws.SendAsync(BattleCodec.EncodeMsg(body.ToJsonString()), WebSocketMessageType.Binary, true, default);
            return $"43{id}[{number ?? 0}]";
        }

        public Task Raw(string text) => _ws.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, default);

        // The client gives these two no number and wants no ack
        public Task Start() => Emit("msg", new() { ["uri"] = "InitNetwork" });
        public Task Report(int log) => Emit("msg", new() { ["uri"] = "JudgeResult", ["log"] = log });

        public Task<string> Say(string uri, string more = "{}") => Repeat(uri, ++_pubSeq, more);

        public Task<string> Repeat(string uri, int pubSeq, string more = "{}")
        {
            var body = JsonNode.Parse(more)!.AsObject();
            (body["uri"], body["pubSeq"]) = (uri, pubSeq);
            return Emit("msg", body);
        }
        public Task Alive(int currentSeq) => Emit("alive", new() { ["uri"] = "Gungnir", ["currentSeq"] = currentSeq });
        public int PubSeq => _pubSeq;

        public async Task<string> AskAboutThePeer()
        {
            while (_heard.TryTake(out _)) { }
            await Alive(CurrentSeq);
            return Hear("Gungnir")["ocs"]!.GetValue<string>();
        }

        public void Cut() => _ws.Abort();

        // what BestHTTP does before it dials again
        public async Task HangUp()
        {
            await Raw("41");
            await _ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "Bye!", default);
        }

        public JsonObject Hear(string uri, int seconds = 10)
        {
            var until = DateTime.UtcNow.AddSeconds(seconds);
            while (until - DateTime.UtcNow is { Ticks: > 0 } left && _heard.TryTake(out var m, left))
                if (m.Body["uri"]!.GetValue<string>() == uri) return m.Body;
            throw new TimeoutException($"{viewer} never heard {uri}");
        }

        public string HearText(string start, int seconds = 10)
        {
            var until = DateTime.UtcNow.AddSeconds(seconds);
            while (until - DateTime.UtcNow is { Ticks: > 0 } left && _texts.TryTake(out var text, left))
                if (text.StartsWith(start)) return text;
            throw new TimeoutException($"{viewer} never got {start}");
        }

        // The echo comes once the relay is through with all this player said before
        public async Task<List<string>> HeardSoFar()
        {
            await Say("RoomNotify");
            var heard = new List<string>();
            while (_heard.TryTake(out var m, TimeSpan.FromSeconds(10)))
            {
                heard.Add(m.Body["uri"]!.GetValue<string>());
                if (heard[^1] == "RoomNotify" && m.Body["isSelf"]!.GetValue<int>() == 1) return heard;
            }
            throw new TimeoutException($"{viewer} never heard itself");
        }

        // What was missed comes before the answer to the alive
        public List<string> HeardUntil(string uri)
        {
            var heard = new List<string>();
            while (_heard.TryTake(out var m, TimeSpan.FromSeconds(10)))
            {
                if (m.Body["uri"]!.GetValue<string>() == uri) return heard;
                heard.Add(m.Body["uri"]!.GetValue<string>());
            }
            throw new TimeoutException($"{viewer} never heard {uri}");
        }

        public List<string> Rest()
        {
            var rest = new List<string>();
            while (_heard.TryTake(out var m)) rest.Add(m.Body["uri"]!.GetValue<string>());
            return rest;
        }
    }

    async Task<(Player Owner, Player Visitor)> Room(string room)
    {
        var a = await new Player(_f, room, "7001").Dial();
        await a.Start();
        await a.Say("RoomCreate");
        a.Hear("RoomCreate");
        return (a, await Visitor(room, "7002", a));
    }

    async Task<Player> Visitor(string room, string viewer, Player owner)
    {
        var b = await new Player(_f, room, viewer).Dial();
        await b.Start();
        await b.Say("RoomEntry");
        owner.Hear("RoomEntry");
        return b;
    }

    async Task<Player> Back(string room, string viewer)
    {
        var p = await new Player(_f, room, viewer).Dial();
        await p.Start();
        await p.Say("Reenter");
        p.Hear("Reenter");
        return p;
    }

    async Task<(Player A, Player B)> Match(string room)
    {
        var a = await new Player(_f, room, "7001").Dial();
        var b = await new Player(_f, room, "7002").Dial();
        foreach (var p in new[] { a, b })
        {
            await p.Start();
            p.Hear("InitNetwork");
        }
        await a.Say("InitRoomBattle");
        await b.Say("InitRoomBattle");
        a.Hear("Matched");
        b.Hear("Matched");
        return (a, b);
    }

    [Fact]
    public async Task WhatWasMissedComesWithItsOldNumber()
    {
        var (a, b) = await Match("line-1");
        var had = b.CurrentSeq;
        b.Cut();
        await a.Say("TurnStart");
        a.HearText(await a.Say("TurnEnd"));

        await b.Dial();
        await b.Alive(had);
        Assert.Equal(had + 1, b.Hear("TurnStart")["playSeq"]!.GetValue<int>());
        Assert.Equal(had + 2, b.Hear("TurnEnd")["playSeq"]!.GetValue<int>());

        await a.Say("TurnStart");
        Assert.Equal(had + 3, b.Hear("TurnStart")["playSeq"]!.GetValue<int>());
        await b.Say("TurnEnd");
        a.Hear("TurnEnd");
        Assert.DoesNotContain("BattleFinish", a.Rest().Concat(b.Rest()));
    }

    // The client confirms what it has with every alive, so only a gap is filled
    [Fact]
    public async Task WhatWasHeardDoesNotComeAgain()
    {
        var (a, b) = await Match("line-2");
        await a.Say("TurnStart");
        b.Hear("TurnStart");
        await b.HangUp();
        await b.Dial();
        await b.Alive(b.CurrentSeq);
        Assert.Empty(b.HeardUntil("Gungnir"));
    }

    // An ack that got lost leaves the client waiting for good, unless it is told how far the relay got
    [Fact]
    public async Task TheAliveSaysWhichMessageCameInLast()
    {
        var (a, b) = await Match("line-3");
        await b.Say("TurnStart");
        a.Hear("TurnStart");
        b.Cut();
        await b.Dial();
        await b.Alive(b.CurrentSeq);
        var alive = b.Hear("Gungnir");
        Assert.Equal(1, alive["reqResend"]!.GetValue<int>());
        Assert.Equal(b.PubSeq, alive["clientPubSeq"]!.GetValue<int>());

        b.HearText(await b.Repeat("TurnStart", b.PubSeq));
        await b.Say("TurnEnd");
        Assert.DoesNotContain("TurnStart", a.HeardUntil("TurnEnd"));
    }

    // Asking for a message before the client has numbered one would bring back everything it ever sent
    [Fact]
    public async Task NothingIsAskedForBeforeTheFirstNumber()
    {
        var a = await new Player(_f, "line-4", "7001").Dial();
        await a.Start();
        a.Hear("InitNetwork");
        await a.Alive(0);
        Assert.False(a.Hear("Gungnir").ContainsKey("reqResend"));
    }

    [Fact]
    public async Task RetireWorksOnTheNewLine()
    {
        var (a, b) = await Match("line-5");
        a.Cut();
        b.Cut();
        await a.Dial();
        await b.Dial();
        await b.Say("Retire");
        await a.Alive(a.CurrentSeq);
        Assert.Equal(106, b.Hear("BattleFinish")["result"]!.GetValue<int>());
        Assert.Equal(105, a.Hear("BattleFinish")["result"]!.GetValue<int>());
    }

    [Fact]
    public async Task WhoStaysWinsAndWhoComesBackTooLateIsTold()
    {
        BattleHub.ReturnWindow = TimeSpan.FromMilliseconds(300);
        var (a, b) = await Match("line-6");
        b.Cut();
        Assert.Equal(201, a.Hear("BattleFinish")["result"]!.GetValue<int>());
        await Task.Delay(300);

        await b.Dial();
        await b.Alive(b.CurrentSeq);
        Assert.Equal(202, b.Hear("BattleFinish")["result"]!.GetValue<int>());
        await b.Report(302);
        Assert.Equal(202, b.Hear("BattleFinish")["result"]!.GetValue<int>());
    }

    [Fact]
    public async Task AClientThatStartsOverGivesUpTheMatch()
    {
        var (a, b) = await Match("line-7");
        b.Cut();
        await b.Dial();
        await b.Start();
        Assert.Equal(201, a.Hear("BattleFinish")["result"]!.GetValue<int>());
        Assert.DoesNotContain("BattleFinish", b.HeardUntil("InitNetwork"));
        await b.Alive(0);
        Assert.DoesNotContain("BattleFinish", b.HeardUntil("Gungnir"));
    }

    // The client sends 700 after 95 quiet seconds and 302 when it was away for long, and both can happen in a match that goes on
    [Fact]
    public async Task OldComplaintsDoNotEndAMatchThatWentOn()
    {
        var (a, b) = await Match("line-8");
        await a.Report(700);
        await a.Say("TurnStart");
        b.Hear("TurnStart");
        await b.Report(700);
        await a.Report(302);
        await a.Say("TurnEnd");
        b.Hear("TurnEnd");
        Assert.DoesNotContain("BattleFinish", a.Rest().Concat(b.Rest()));
    }

    [Fact]
    public async Task TheRoomRemembersAPlayerWhoDialsAgain()
    {
        BattleHub.ReturnWindow = TimeSpan.FromMilliseconds(100);
        var (a, b) = await Room("line-9");
        await a.Say("SetupComplete");
        b.Hear("SetupComplete");

        a.Cut();
        await Task.Delay(500);
        await b.Say("SetupComplete");
        Assert.DoesNotContain("RoomReady", await b.HeardSoFar());
        await a.Dial();
        await a.Alive(a.CurrentSeq);
        a.Hear("RoomReady");
        b.Hear("RoomReady");
    }

    [Fact]
    public async Task WhoStaysInTheRoomIsToldAboutTheOther()
    {
        BattleHub.RoomWindow = TimeSpan.FromSeconds(5);
        var (a, b) = await Room("line-12");
        b.Cut();
        Assert.Equal("ONLINE", await a.AskAboutThePeer());
        await Task.Delay(3500);
        Assert.Equal("WAITING", await a.AskAboutThePeer());
        await b.Dial();
        await b.Alive(b.CurrentSeq);
        b.Hear("Gungnir");
        Assert.Equal("ONLINE", await a.AskAboutThePeer());

        b.Cut();
        await Task.Delay(5500);
        // The owner's client throws the other player out when it gets this
        Assert.Equal("TIMEOUT", await a.AskAboutThePeer());
        await a.Say("Kick");
        a.Hear("Kick");
        Assert.Equal("ONLINE", await a.AskAboutThePeer());
    }

    [Fact]
    public async Task WhoIsThrownOutWhileAwayHearsOfIt()
    {
        var (a, b) = await Room("line-13");
        b.Cut();
        await Task.Delay(300);
        await a.Say("Kick");
        a.Hear("Kick");
        var c = await Visitor("line-13", "7003", a);

        await b.Dial();
        await b.Alive(b.CurrentSeq);
        Assert.Equal(0, b.Hear("Kick")["isSelf"]!.GetValue<int>());
        await c.Say("SetupComplete");
        a.Hear("SetupComplete");
        await a.Say("SetupComplete");
        c.Hear("RoomReady");
        a.Hear("RoomReady");
        Assert.DoesNotContain("SetupComplete", b.Rest());
    }

    [Fact]
    public async Task ALineFromBeforeTheMatchDoesNotEndIt()
    {
        BattleHub.RoomWindow = TimeSpan.FromSeconds(1);
        var (a, b) = await Room("line-14");
        b.Cut();
        b = await Visitor("line-14", "7002", a);
        await a.Say("InitRoomBattle");
        await b.Say("InitRoomBattle");
        a.Hear("Matched");
        b.Hear("Matched");
        await Task.Delay(2000);
        Assert.DoesNotContain("BattleFinish", a.Rest().Concat(b.Rest()));
        Assert.Equal("ONLINE", await a.AskAboutThePeer());
    }

    [Fact]
    public async Task APlayerWhoIsNotBackFromTheLastMatchIsNotReady()
    {
        var (a, b) = await Room("line-15");
        foreach (var p in new[] { a, b }) await p.Say("SetupComplete");
        a.Hear("RoomReady");
        foreach (var p in new[] { a, b }) await p.Say("InitRoomBattle");
        a.Hear("Matched");
        await a.Say("Retire");
        b.Hear("BattleFinish");
        await a.HangUp();

        a = await new Player(_f, "line-15", "7001").Dial();
        await a.Start();
        await a.Say("SetupComplete");
        Assert.DoesNotContain("RoomReady", await a.HeardSoFar());

        await b.HangUp();
        b = await Back("line-15", "7002");
        await b.Say("SetupComplete");
        a.Hear("RoomReady");
        b.Hear("RoomReady");
    }

    // Back in the room, the client shows its last opponent as not ready, even when nobody is there
    [Fact]
    public async Task WhoComesBackFromAMatchLaterHearsWhatTheOtherDid()
    {
        BattleHub.ResultScreen = TimeSpan.FromSeconds(1);
        var (a, b) = await Match("line-19");
        await a.Say("Retire");
        b.Hear("BattleFinish");
        await a.HangUp();
        await b.HangUp();

        b = await Back("line-19", "7002");
        Assert.Equal("ONLINE", await b.AskAboutThePeer());
        await Task.Delay(1500);
        Assert.Equal("WAITING", await b.AskAboutThePeer());
        await b.Say("SetupComplete");
        a = await Back("line-19", "7001");
        Assert.Equal(0, a.Hear("SetupComplete")["isSelf"]!.GetValue<int>());
        Assert.Equal("ONLINE", await b.AskAboutThePeer());

        // Leaving empties the slot, so there is nobody the client could be waiting for
        await a.Say("Leave");
        b.Hear("Leave");
        await a.HangUp();
        await Task.Delay(500);
        Assert.Equal("ONLINE", await b.AskAboutThePeer());
    }

    [Fact]
    public async Task WhoComesBackToAnEmptyRoomHearsOfIt()
    {
        var (a, b) = await Match("line-20");
        await a.Say("Retire");
        b.Hear("BattleFinish");
        await a.HangUp();
        a = await Back("line-20", "7001");
        await a.Say("Leave");
        a.Hear("Leave");
        await a.HangUp();
        await b.HangUp();

        b = await Back("line-20", "7002");
        Assert.Equal("TIMEOUT", await b.AskAboutThePeer());
    }

    // An alive that was held up on the old line knows nothing of what came after it
    [Fact]
    public async Task WhatTheClientNeverConfirmedComesAgain()
    {
        var (a, b) = await Room("line-21");
        b.Hear("RoomEntry");
        var had = b.CurrentSeq;
        foreach (var p in new[] { a, b }) await p.Say("SetupComplete");
        var ready = b.Hear("RoomReady")["playSeq"]!.GetValue<int>();
        await b.Alive(had);
        b.Hear("Gungnir");
        b.Cut();
        await b.Dial();
        await b.Alive(had);
        Assert.Equal(ready, b.Hear("RoomReady")["playSeq"]!.GetValue<int>());

        foreach (var p in new[] { a, b }) await p.Say("InitRoomBattle");
        b.Hear("Matched");
        // With a playSeq the client would never get past this one in a match
        await a.Say("ChatStamp");
        Assert.Null(b.Hear("ChatStamp")["playSeq"]);
        foreach (var p in new[] { a, b }) await p.Say("Loaded");
        b.Hear("BattleStart");
        await b.Alive(b.CurrentSeq);
        b.Hear("Gungnir");
        b.Cut();
        await b.Dial();
        await b.Alive(b.CurrentSeq);
        b.Hear("BattleStart");
        // The next message from b tells the relay that BattleStart arrived
        await b.Say("Deal");
        b.Hear("Deal");
        b.Cut();
        await b.Dial();
        await b.Alive(b.CurrentSeq);
        Assert.Empty(b.HeardUntil("Gungnir"));
    }

    // The game was closed and started again while the relay still took the old line for a live one
    [Theory]
    [InlineData(20, true)]
    [InlineData(5, false)]
    public async Task AMatchThatWasGivenUpIsWonByTheOther(int silent, bool atOnce)
    {
        var sessions = new SessionManager();
        var hub = new BattleHub(sessions, new BattleDeckStore(Path.Combine(Path.GetTempPath(), $"ov-gone-{Guid.NewGuid():N}.db")), new(), new());
        Session Player(string name) => new(null!, "line-22", name) { Device = name };
        var (a, b) = (Player("7001"), Player("7002"));
        foreach (var s in new[] { a, b }) sessions.Add(s);
        foreach (var s in new[] { a, b }) await hub.Dispatch(s, "InitRoomBattle", null);
        b.LastHeard = DateTimeOffset.UtcNow.AddSeconds(-silent);
        var codes = (ConcurrentDictionary<string, int>)typeof(BattleHub).GetField("_finishCode", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(hub)!;
        var again = Player("7002");
        await hub.Joined(again);
        Assert.Equal(atOnce, codes.ContainsKey(a.Id));
        b.LastHeard = DateTimeOffset.UtcNow.AddSeconds(-40);
        b.Detach(null!);
        await hub.Dropped(b);

        Assert.Equal((201, 202), (codes[a.Id], codes[b.Id]));
        Assert.False(codes.ContainsKey(again.Id));
    }

    // With a finish code the relay would drop everything that player does in the next match
    [Fact]
    public async Task ARetireDoesNotReachWhoIsBackInTheRoom()
    {
        var sessions = new SessionManager();
        var hub = new BattleHub(sessions, new BattleDeckStore(Path.Combine(Path.GetTempPath(), $"ov-next-{Guid.NewGuid():N}.db")), new(), new());
        Session Player(string name) => new(null!, "line-26", name) { Device = name };
        var (a, b, again) = (Player("7001"), Player("7002"), Player("7002"));
        foreach (var s in new[] { a, b }) sessions.Add(s);
        foreach (var s in new[] { a, b }) await hub.Dispatch(s, "InitRoomBattle", null);
        sessions.Remove(b);
        sessions.Add(again);
        await hub.Dispatch(a, "Retire", null);

        var codes = (ConcurrentDictionary<string, int>)typeof(BattleHub).GetField("_finishCode", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(hub)!;
        Assert.Equal(106, codes[a.Id]);
        Assert.False(codes.ContainsKey(again.Id));
    }

    // The owner's client takes its Ready back by itself when the other player leaves
    [Fact]
    public async Task ReadyIsForTheOneWhoWasThere()
    {
        var (a, b) = await Room("line-23");
        await a.Say("SetupComplete");
        await b.Say("Leave");
        a.Hear("Leave");
        var c = await Visitor("line-23", "7003", a);
        await c.Say("SetupComplete");
        Assert.DoesNotContain("RoomReady", await c.HeardSoFar());
        await a.Say("SetupComplete");
        a.Hear("RoomReady");
        c.Hear("RoomReady");
    }

    [Fact]
    public async Task WhoIsThrownOutWhileLookingAtTheResultHearsOfItInTheRoom()
    {
        var (a, b) = await Room("line-24");
        foreach (var p in new[] { a, b }) await p.Say("InitRoomBattle");
        a.Hear("Matched");
        await a.Say("Retire");
        b.Hear("BattleFinish");
        await a.HangUp();
        await b.HangUp();
        a = await Back("line-24", "7001");
        await a.Say("Kick");
        a.Hear("Kick");
        var c = await Visitor("line-24", "7003", a);

        b = await Back("line-24", "7002");
        Assert.Equal(0, b.Hear("Kick")["isSelf"]!.GetValue<int>());
        await b.Say("Leave");
        b.Hear("Leave");
        await c.Say("SetupComplete");
        Assert.DoesNotContain("Leave", await c.HeardSoFar());
        var heard = await a.HeardSoFar();
        Assert.Contains("SetupComplete", heard);
        Assert.DoesNotContain("Leave", heard);
        await a.Say("SetupComplete");
        a.Hear("RoomReady");
        c.Hear("RoomReady");
    }

    // The client looks for the answer to its entry at the front of the queue
    [Fact]
    public async Task NothingTakesANumberBeforeTheEntry()
    {
        var a = await new Player(_f, "line-27", "7001").Dial();
        await a.Start();
        await a.Say("RoomCreate");
        a.Hear("RoomCreate");
        var b = await new Player(_f, "line-27", "7002").Dial();
        await b.Start();
        b.Hear("InitNetwork");
        await a.Say("TurnSelect", """{"turnSelect":2}""");
        a.Hear("TurnSelect");
        await b.Say("RoomEntry");
        Assert.Equal(1, b.Hear("RoomEntry")["playSeq"]!.GetValue<int>());
        await a.Say("DeckSelect");
        Assert.Equal(2, b.Hear("DeckSelect")["playSeq"]!.GetValue<int>());
    }

    [Fact]
    public async Task TheOwnerIsToldWhoCameDuringTheResult()
    {
        var (a, b) = await Room("line-25");
        foreach (var p in new[] { a, b }) await p.Say("InitRoomBattle");
        a.Hear("Matched");
        await a.Say("Retire");
        b.Hear("BattleFinish");
        await a.HangUp();
        await b.HangUp();
        b = await Back("line-25", "7002");
        await b.Say("Leave");
        b.Hear("Leave");
        var c = await new Player(_f, "line-25", "7003").Dial();
        await c.Start();
        await c.Say("RoomEntry");
        c.Hear("RoomEntry");

        a = await Back("line-25", "7001");
        Assert.Equal(7003, a.Hear("RoomEntry")["oppoId"]!.GetValue<int>());
        Assert.Equal("ONLINE", await a.AskAboutThePeer());
    }

    // The UDID is the key to a player's decks
    [Fact]
    public async Task ThePeerNeverHearsTheUdid()
    {
        var (a, b) = await Room("line-16");
        await a.Say("DeckConfirm", """{"viewerId":7001,"classId":3}""");
        var heard = b.Hear("DeckConfirm");
        Assert.Equal(3, heard["classId"]!.GetValue<int>());
        Assert.False(heard.ContainsKey("uuid") || heard.ContainsKey("viewerId"));
    }

    // The client reports the end once and never again
    [Fact]
    public async Task AMatchWhoseEndNobodyReportsStillGetsItsResult()
    {
        BattleHub.ReportGrace = TimeSpan.FromMilliseconds(300);
        var (a, b) = await Match("line-17");
        await a.Say("TurnEndFinal", """{"orderList":[{"deckOut":{"isSelf":0}}]}""");
        Assert.Equal(103, a.Hear("BattleFinish")["result"]!.GetValue<int>());
        Assert.Equal(104, b.Hear("BattleFinish")["result"]!.GetValue<int>());
    }

    static (int, int) Score(JsonObject m) => (m["ownerWin"]!.GetValue<int>(), m["guestWin"]!.GetValue<int>());

    const string LastHit = """{"playIdx":1,"type":60,"orderList":[{"playerParam":{"isSelf":0,"damage":20}}]}""";

    // The client goes to the result at once, whatever it still had to show
    [Fact]
    public async Task TheResultWaitsForTheLastHitToBeSeen()
    {
        var (a, b) = await Room("line-28");
        foreach (var p in new[] { a, b }) await p.Say("InitRoomBattle");
        b.Hear("Matched");
        await a.Say("PlayActions", LastHit);
        await a.Say("TurnEndFinal");
        Assert.Equal(101, a.Hear("BattleFinish")["result"]!.GetValue<int>());
        var heard = await b.HeardSoFar();
        Assert.Contains("TurnEndFinal", heard);
        Assert.DoesNotContain("BattleFinish", heard);

        await a.HangUp();
        a = await new Player(_f, "line-28", "7001").Dial();
        await a.Start();
        await a.Say("Reenter");
        Assert.Equal((1, 0), Score(a.Hear("Reenter")));
        b.Cut();
        await b.Dial();
        await b.Say("Echo");
        await b.Say("Judge");
        Assert.Equal(102, b.Hear("BattleFinish")["result"]!.GetValue<int>());
        Assert.DoesNotContain("BattleFinish", await a.HeardSoFar());
    }

    [Fact]
    public async Task ALoserThatNeverCatchesUpGetsItsResultToo()
    {
        BattleHub.ReportGrace = TimeSpan.FromMilliseconds(300);
        var (a, b) = await Match("line-29");
        await a.Say("PlayActions", LastHit);
        await a.Say("TurnEndFinal");
        Assert.Equal(101, a.Hear("BattleFinish")["result"]!.GetValue<int>());
        Assert.Equal(102, b.Hear("BattleFinish")["result"]!.GetValue<int>());
    }

    [Fact]
    public async Task WhoeverIsStillWatchingIsNotCutShort()
    {
        BattleHub.ReportGrace = TimeSpan.FromMilliseconds(300);
        var sessions = new SessionManager();
        var hub = new BattleHub(sessions, new BattleDeckStore(Path.Combine(Path.GetTempPath(), $"ov-slow-{Guid.NewGuid():N}.db")), new(), new());
        Session Player(string name) => new(null!, "line-30", name) { Device = name };
        var (a, b) = (Player("7001"), Player("7002"));
        foreach (var s in new[] { a, b }) sessions.Add(s);
        foreach (var s in new[] { a, b }) await hub.Dispatch(s, "InitRoomBattle", null);
        b.LastEcho = DateTimeOffset.MaxValue;
        await hub.Dispatch(a, "PlayActions", JsonNode.Parse(LastHit));
        await hub.Dispatch(a, "TurnEndFinal", JsonNode.Parse("{}"));
        await Task.Delay(900);
        Assert.True(b.Behind);

        b.LastEcho = default;
        for (var i = 0; b.Behind && i < 100; i++) await Task.Delay(100);
        Assert.False(b.Behind);
    }

    // The client plays whatever stamp it hears as the opponent's, its own too
    [Fact]
    public async Task AStampIsForTheOtherPlayer()
    {
        var (a, b) = await Room("line-31");
        foreach (var inMatch in new[] { false, true })
        {
            if (inMatch) foreach (var p in new[] { a, b }) await p.Say("InitRoomBattle");
            if (inMatch) a.Hear("Matched");
            await a.Say("ChatStamp", """{"stamp":3}""");
            Assert.Equal(3, b.Hear("ChatStamp")["chatStamp"]!["stamp"]!.GetValue<int>());
            Assert.DoesNotContain("ChatStamp", await a.HeardSoFar());
        }
    }

    // The clock of a turn starts after its opening effects, so a turn spent thinking outlasts the 95 seconds
    [Fact]
    public async Task TwoPlayersWhoSawNothingForAWhilePlayOn()
    {
        var (a, b) = await Match("line-18");
        for (var i = 0; i < 2; i++)
        {
            await a.Report(700);
            await b.Report(700);
        }
        var heard = await b.HeardSoFar();
        Assert.DoesNotContain("BattleFinish", heard.Concat(await a.HeardSoFar()));

        // A turn that really never ends brings another code than 700
        await a.Report(500);
        a.Hear("BattleFinish");
        b.Hear("BattleFinish");
    }

    // The client comes back from a battle on a new line and starts over there
    [Fact]
    public async Task TheRoomShowsTheScoreAfterAMatch()
    {
        var a = await new Player(_f, "line-11", "7001").Dial();
        var b = await new Player(_f, "line-11", "7002").Dial();
        await a.Start();
        await a.Say("RoomCreate");
        a.Hear("RoomCreate");
        await b.Start();
        await b.Say("RoomEntry");
        a.Hear("RoomEntry");
        await a.Say("InitRoomBattle");
        await b.Say("InitRoomBattle");
        a.Hear("Matched");
        await a.Say("Retire");
        b.Hear("BattleFinish");
        await a.HangUp();
        await b.HangUp();

        a = await new Player(_f, "line-11", "7001").Dial();
        await a.Start();
        await a.Say("Reenter");
        Assert.Equal((0, 1), Score(a.Hear("Reenter")));

        b = await new Player(_f, "line-11", "7003").Dial();
        await b.Start();
        await b.Say("RoomEntry");
        Assert.Equal((0, 0), Score(a.Hear("RoomEntry")));
        await a.Say("Reenter");
        Assert.Equal((0, 0), Score(a.Hear("Reenter")));
    }

    // The mirror can take seconds to answer, and the client drops a line whose ping goes unanswered for five
    [Fact]
    public async Task AHandlerThatWaitsDoesNotHoldTheLine()
    {
        var sessions = new SessionManager();
        var hub = new BattleHub(sessions, new BattleDeckStore(Path.Combine(Path.GetTempPath(), $"ov-held-{Guid.NewGuid():N}.db")), new(), new());
        var s = new Session(null!, "line-10", "7001");
        sessions.Add(s);
        var held = typeof(BattleHub).GetField("_finishLock", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(hub)!;
        Task work;
        lock (held)
        {
            work = hub.Dispatch(s, "JudgeResult", JsonNode.Parse("""{"log":302}"""));
            Assert.False(work.IsCompleted);
        }
        await work.WaitAsync(TimeSpan.FromSeconds(10));
    }
}
