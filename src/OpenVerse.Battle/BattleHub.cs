using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using OpenVerse.Common;

namespace OpenVerse.Battle;

public sealed class BattleHub
{
    readonly SessionManager _sessions;
    readonly BattleDeckStore _decks;
    readonly ConcurrentDictionary<string, Session> _turnOwner = new();
    // who goes first (turnState 0), rolled once per battle. Matched and BattleStart must agree on it
    readonly ConcurrentDictionary<string, Session> _firstPlayer = new();
    readonly ConcurrentDictionary<string, int> _fieldId = new();
    readonly ConcurrentDictionary<string, int[]> _shuffled = new();
    // index -> cardId per session. Token idx restarts at 41 for each player, so each side keeps its own map
    readonly ConcurrentDictionary<string, Dictionary<int, int>> _ledger = new();
    // indices the ledger only knows as a copy of another card, which the client can state wrong
    readonly ConcurrentDictionary<string, HashSet<int>> _copied = new();
    // The client moves a returned card to another deck slot off an XorShift seeded by idxChangeSeed and never sends the new
    // index, so the relay runs the same stream to keep _ledger right
    readonly ConcurrentDictionary<string, XorShift> _rng = new();
    readonly ConcurrentDictionary<string, int> _idxSeed = new();
    readonly ConcurrentDictionary<string, List<DeckCard>> _deck = new();
    readonly ConcurrentDictionary<string, List<DeckCard>> _addQueue = new();
    readonly ConcurrentDictionary<string, bool> _mulliganEnd = new();
    readonly ConcurrentDictionary<string, bool> _turnEndFlushed = new();
    readonly ConcurrentDictionary<string, bool> _finished = new();
    readonly ConcurrentDictionary<string, int> _finishCode = new();
    readonly ConcurrentDictionary<string, (int Owner, int Guest)> _roomWins = new();
    // who sat where, by BattleId = the room. The client tears the battle socket down between games, so from game 2 on
    // the reconnect order is a race between two remote players and the seat cannot be read off it. RoomCreate's sender
    // is the owner by definition and RoomEntry's is the visitor, so pin it there and keep it for the room's lifetime
    readonly ConcurrentDictionary<string, string> _ownerViewer = new();
    readonly ConcurrentDictionary<string, string> _visitorViewer = new();
    // the same by UDID, with an empty visitor after a kick
    readonly ConcurrentDictionary<string, (string Owner, string Visitor)> _seats = new();
    readonly ConcurrentDictionary<string, (string, string)> _lastMatch = new();
    readonly ConsistencyWatch _watch = new();
    // HoldVerdict's timer ends a battle outside its turn
    readonly object _finishLock = new();

    readonly Dictionary<int, int> _baseCardIds;
    readonly Dictionary<int, CardCost> _cardCosts;
    // only for a group alter that comes before the deck mirror exists. Otherwise blindness is per card (Unpriced)
    readonly ConcurrentDictionary<string, byte> _costBlind = new();
    readonly ConcurrentDictionary<string, HiddenCards> _hidden = new();

    public BattleHub(SessionManager sessions, BattleDeckStore decks, Dictionary<int, int>? baseCardIds = null,
        Dictionary<int, CardCost>? cardCosts = null)
    {
        _sessions = sessions;
        _decks = decks;
        _baseCardIds = baseCardIds ?? new Dictionary<int, int>();
        _cardCosts = cardCosts ?? new Dictionary<int, CardCost>();
    }

    long VidOf(Session s)
    {
        var claimed = long.TryParse(s.ViewerId, out var v) && v > 0 ? v : 1;
        var peer = _sessions.Peer(s);
        if (peer is null || peer.ViewerId != s.ViewerId) return claimed;
        // Both sockets claim one id, so keep the owner's and move the visitor off it
        return IsOwner(s) ? claimed : claimed + 1;
    }

    // The WS "BattleId" header is the room_id (Room.RoomId). The pinned seat only has to be stable and distinct between
    // the two sockets, so the header viewer_id works here even though it is unusable as a BattleDeckStore key
    bool IsOwner(Session s)
    {
        // The API is the only side that sees where each player connected from, and it writes that alongside the deck.
        // The socket's own address settles the seat without trusting anything the client chose for itself
        if (!string.IsNullOrEmpty(s.RemoteIp))
        {
            var ownerIp = _decks.Get(s.BattleId, isOwner: true)?.SourceIp ?? "";
            var guestIp = _decks.Get(s.BattleId, isOwner: false)?.SourceIp ?? "";
            if (ownerIp.Length > 0 && guestIp.Length > 0 && ownerIp != guestIp)
            {
                if (s.RemoteIp == ownerIp) return true;
                if (s.RemoteIp == guestIp) return false;
            }
        }
        // The client sends a cached viewer_id, and two installs can send the same one. With one id for both, every session
        // matches the owner and both players get the owner's class, deck and name
        var peer = _sessions.Peer(s);
        var usable = peer is null || peer.ViewerId != s.ViewerId;
        if (usable && _ownerViewer.TryGetValue(s.BattleId, out var o)) return s.ViewerId == o;
        if (usable && _visitorViewer.TryGetValue(s.BattleId, out var v)) return s.ViewerId != v;
        var first = _sessions.ByBattle(s.BattleId).FirstOrDefault() == s;
        Console.WriteLine(usable
            ? $"[{s.Id}] seat not pinned for room {s.BattleId}, falling back to connect order -> isOwner={first}"
            : $"[{s.Id}] both sockets in room {s.BattleId} report viewer {s.ViewerId} and no source IP settled it; using connect order -> isOwner={first}");
        return first;
    }

    void PinSeat(Session s, bool isOwner)
    {
        var map = isOwner ? _ownerViewer : _visitorViewer;
        if (map.TryGetValue(s.BattleId, out var had) && had != s.ViewerId)
            Console.WriteLine($"[{s.Id}] seat {(isOwner ? "owner" : "visitor")} of room {s.BattleId} moved {had} -> {s.ViewerId}");
        map[s.BattleId] = s.ViewerId;
        var device = s.Device ?? "";
        _seats.AddOrUpdate(s.BattleId, isOwner ? (device, "") : ("", device),
            (_, had) => isOwner ? (device, "") : had with { Visitor = device });
        s.Entered = true;
    }

    // A player who is still on the result screen can be thrown out or replaced meanwhile
    bool LostSeat(Session s) =>
        s.Device is { Length: > 0 } && _seats.TryGetValue(s.BattleId, out var seats)
        && seats.Owner.Length > 0 && s.Device != seats.Owner && s.Device != seats.Visitor;

    bool LastPeerLeft(Session s) =>
        _lastMatch.TryGetValue(s.BattleId, out var m) && _sessions.HasLeft(s.BattleId, m.Item1 == s.Device ? m.Item2 : m.Item1);

    BattleDeck? DeckFor(Session s)
    {
        var isOwner = IsOwner(s);
        var d = _decks.Get(s.BattleId, isOwner);
        Console.WriteLine($"DeckFor roomId={s.BattleId} viewer={s.ViewerId} isOwner={isOwner} found={d is not null} class={d?.ClassId ?? -1}");
        return d;
    }

    // Handlers are fire-and-forget, so without this two of them interleave at their first await. Both sides share the
    // ledger, the boost table and the peer's playSeq counter, and the peer stocks by playSeq
    readonly ConcurrentDictionary<string, SemaphoreSlim> _turnstile = new();

    public Task Dispatch(Session s, string uri, JsonNode? payload) => InTurn(s, () => DispatchInOrder(s, uri, payload));

    async Task InTurn(Session s, Func<Task> work)
    {
        var gate = _turnstile.GetOrAdd(s.BattleId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        // The mirror can take seconds, and the pool has to answer pings. A client that hears nothing for five drops its line
        try { await Task.Factory.StartNew(work, default, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap(); }
        finally { gate.Release(); }
    }

    async Task DispatchInOrder(Session s, string uri, JsonNode? payload)
    {
        s.LastHeard = DateTimeOffset.UtcNow;
        var pubSeq = payload?["pubSeq"]?.GetValue<int>() ?? 0;
        // Name the card on every action, or a later complaint about "idx 43" cannot be tied to anything
        var what = uri == "PlayActions" && payload is JsonObject pj && AsInt(pj["playIdx"]) is int px
            ? $" type={AsInt(pj["type"])} idx={px} card={LedgerFor(s).GetValueOrDefault(px)}"
            : "";
        Console.WriteLine($"[{s.Id}] recv {uri} (pubSeq={pubSeq}){what}");
        if (uri == "Echo") s.LastEcho = s.LastHeard;
        switch (uri)
        {
            case "InitNetwork":
                // The client does not count this one, so a number here would leave it waiting for that number for good
                await s.SendMsg("InitNetwork", new { }, withPlaySeq: false);
                break;
            case "RoomCreate":
                // The ack alone is not enough: PlayerControllerForOpponent.OnReceiveFast only sets ConnectRoomResult off a msg
                PinSeat(s, isOwner: true);
                await SendRoom(s, "RoomCreate", new { resultCode = 1 });
                break;
            case "RoomEntry":
                PinSeat(s, isOwner: false);
                _roomWins.TryRemove(s.BattleId, out _);
                // ownerWin/guestWin make the visitor's ParseWinCount flip both slots from the -1 default to 0.
                // userName is left out, or the client treats this self-echo as an opponent-enter and rebuilds the oppo card
                await SendRoom(s, "RoomEntry", new { resultCode = 1, isSelf = 1, battleNum = 1, ownerWin = 0, guestWin = 0 });
                var peerEntry = _sessions.Peer(s);
                Console.WriteLine($"  RoomEntry from {s.ViewerId} (battle {s.BattleId}), peer={(peerEntry?.ViewerId ?? "(none)")}");
                s.Unannounced = peerEntry is null or { MatchedSent: true };
                if (peerEntry is not null)
                {
                    // When its opponent leaves, the client takes back its own Ready without telling the relay
                    peerEntry.Ready = peerEntry.RoomReadySent = peerEntry.PeerLost = false;
                    await SendRoom(peerEntry, "RoomEntry", OpponentEnterPayload(s));
                }
                // Matched fires the battle-load flow, so it must not come until both sides have picked a deck and pressed Ready
                break;
            case "Loaded":
                s.Loaded = true;
                await MaybeBattleStart(s);
                break;
            case "Deal":
                await SendDeal(s);
                break;
            case "Swap":
                await HandleSwap(s, payload);
                break;
            case "TurnStart":
            case "PlayActions":
            case "TurnEndActions":
            case "TurnEnd":
            case "TurnEndFinal":
            case "SelectSkill":
            case "SelectObject":
                if (Over(s)) break;
                _reported.TryRemove(s.BattleId, out _);
                NoteTurnClock(s, uri);
                _watch.NoteRelayed(s.BattleId, $"{s.Id} {uri}{what}");
                if (uri is "TurnEnd" or "TurnEndFinal") _watch.NoteTurnEnd(s.BattleId, s.Id, payload);
                await RelayBattle(s, uri, payload);
                break;
            case "Judge":
                if (Over(s))
                {
                    if (s.Behind) await Finalize(s, 1, 1);
                    break;
                }
                // Echo it back so the sender's ControlTurnStartPlayer runs. Relaying it would restart the peer's turn
                if (_watch.NoteJudge(s.BattleId, s.Id, payload) is { } div)
                {
                    Console.WriteLine($"[{s.BattleId}] {div}");
                    foreach (var line in div.Window) Console.WriteLine($"[{s.BattleId}]   since last agreement: {line}");
                    if (await StopOnDivergence(s, div)) break;
                }
                await HandleJudge(s, payload);
                break;
            case "JudgeResult":
                // The client reports its outcome here with no ack/pubSeq (payload["log"] = JUDGE_RESULT_STATUS). Only a
                // BattleFinish with a definitive result code sets _isJudgeResultReceive and lets it leave the win/lose VFX.
                // Relaying to the peer would bounce forever
                await FinalizeFromReport(s, AsInt(payload?["log"]) ?? 100);
                break;
            case "SetupComplete":
                // isSelf=1 tells the sender's UI to mark their own slot ready. Peer gets isSelf=0 so their opponent slot flips
                await SendRoom(s, "SetupComplete", new { resultCode = 1, isSelf = 1 });
                (s.Ready, s.RoomReadySent) = (true, false);
                var peerSc = _sessions.Peer(s);
                if (peerSc is not null) await SendRoom(peerSc, "SetupComplete", new { resultCode = 1, isSelf = 0 });
                await MaybeRoomReady(s);
                break;
            case "InitBattle":
            case "InitRoomBattle":
                s.InitBattleSent = true;
                await MaybeMatched(s);
                break;
            case "SetupCancel":
                s.Ready = false;
                await SendRoom(s, "SetupCancel", new { resultCode = 1, isSelf = 1 });
                var peerScx = _sessions.Peer(s);
                if (peerScx is not null) await SendRoom(peerScx, "SetupCancel", new { resultCode = 1, isSelf = 0 });
                break;
            case "DeckSelect":
            case "DeckConfirm":
            case "BeginCreateDeck":
            case "SelectClass":
            case "SelectCardSet":
            case "DeckEntry":
            case "DeckBan":
            case "Rematch":
            case "TurnSelect":
            case "DeckNotify":
            case "RoomNotify":
            case "ChatStamp":
                if (uri == "TurnSelect" && IsOwner(s) && AsInt(payload?["turnSelect"]) is int turn) _turnSelect[s.BattleId] = turn;
                await RelayRoomEvent(s, uri, payload);
                break;
            case "Kick":
                s.PeerLost = s.ShowsLastPeer = false;
                if (_seats.TryGetValue(s.BattleId, out var seats)) _seats[s.BattleId] = seats with { Visitor = "" };
                await SendRoom(s, uri, new { resultCode = 1, isSelf = 1 });
                var peerK = _sessions.Peer(s);
                if (peerK is null) break;
                await SendRoom(peerK, uri, new { resultCode = 1, isSelf = 0 });
                ThrowOut(peerK);
                break;
            case "Reenter":
                s.Entered = true;
                var (ownerWin, guestWin) = _roomWins.GetValueOrDefault(s.BattleId);
                await SendRoom(s, "Reenter", new { resultCode = 1, isSelf = 1, ownerWin, guestWin });
                if (LostSeat(s))
                {
                    s.Left = true;
                    await SendRoom(s, "Kick", new { resultCode = 1, isSelf = 0 });
                    break;
                }
                (s.ShowsLastPeer, s.PeerLost) = (true, LastPeerLeft(s));
                if (_sessions.Peer(s) is not { MatchedSent: false } peerRe) break;
                if (peerRe.Unannounced) await SendRoom(s, "RoomEntry", OpponentEnterPayload(peerRe));
                peerRe.Unannounced = false;
                if (peerRe.Ready) await SendRoom(s, "SetupComplete", new { resultCode = 1, isSelf = 0 });
                break;
            case "Retire":
                // Codes are self-relative: the retiree loses, the peer wins
                await Finalize(s, reporterCode: 106, peerCode: 105);
                break;
            case "Leave":
                await SendRoom(s, "Leave", new { resultCode = 1 });
                // Its place can be somebody else's by now
                if (s.Left) break;
                s.Left = true;
                var peerLv = _sessions.Peer(s);
                if (peerLv is null) break;
                await SendRoom(peerLv, "Leave", new { resultCode = 1 });
                peerLv.ShowsLastPeer = false;
                break;
            case "Release":
            case "ForceRelease":
                await SendRoom(s, uri, new { resultCode = 1 });
                if (s.Left) break;
                s.Left = true;
                var pRel = _sessions.Peer(s);
                if (pRel is null) break;
                await SendRoom(pRel, "Release", new { resultCode = 1 });
                ThrowOut(pRel);
                break;
        }
    }

    // In a room the client holds a numbered message until it can take it, and drops one without a number. A number does harm
    // outside: before the entry the client waits for the answer to that first, and a match throws room messages away uncounted
    static Task SendRoom(Session s, string uri, object payload) => s.SendMsg(uri, payload, withPlaySeq: s.Entered && !s.MatchedSent);

    void ThrowOut(Session s)
    {
        s.Left = true;
        // A client that is away hears of it when it dials again
        if (s.Away) Gone(s);
    }

    // Never relay these to the peer. The API treats whoever sends a UDID as its owner
    static bool Own(string key) => key is "uri" or "pubSeq" or "cat" or "try" or "viewerId" or "uuid" or "bid" or "playSeq" or "turnState";

    async Task RelayRoomEvent(Session s, string uri, JsonNode? payload)
    {
        var self = new JsonObject { ["resultCode"] = 1, ["isSelf"] = 1 };
        var peerObj = new JsonObject { ["resultCode"] = 1, ["isSelf"] = 0 };
        if (payload is JsonObject po)
            foreach (var (k, v) in po)
                if (!Own(k) && k is not ("resultCode" or "isSelf"))
                {
                    self[k] = v?.DeepClone();
                    peerObj[k] = v?.DeepClone();
                }
        // The client sends a flat "stamp" but only ever reads the emote back out of a nested chatStamp:{stamp:N},
        // so without wrapping it the receiver leaves oppoChatStamp at 0 and no emote plays
        if (uri == "ChatStamp" && payload?["stamp"] is JsonNode stamp)
            peerObj["chatStamp"] = new JsonObject { ["stamp"] = stamp.DeepClone() };
        // A client shows its own stamp by itself, and takes any that comes in for the opponent's
        if (uri != "ChatStamp") await SendRoom(s, uri, self);
        var peer = _sessions.Peer(s);
        if (peer is not null) await SendRoom(peer, uri, peerObj);
    }

    // A peer silent for this long is gone. The client's own BattleStop is 95s, so this has to fire well inside that
    public static readonly TimeSpan PeerSilence = TimeSpan.FromSeconds(45);

    // off unless asked for: a real drop is obvious to both players, and ending a live battle on a miscounted heartbeat is worse
    static readonly bool DropOnSilence =
        Environment.GetEnvironmentVariable("OPENVERSE_PEER_TIMEOUT")?.Trim().ToLowerInvariant() is "1" or "true" or "on";

    // ocs=WAITING makes the client show "connection unstable" and disable touch (mulligan can't be submitted), so a
    // transient lookup miss still reports ONLINE. Only a measured silence is worth telling the survivor about
    public static bool PeerIsOnline(Session? peer, DateTimeOffset now) =>
        peer is null || now - peer.LastHeard < PeerSilence;

    public static TimeSpan ResultScreen { get; set; } = TimeSpan.FromSeconds(60);

    public async Task Alive(Session s)
    {
        var peer = _sessions.Peer(s);
        var silence = peer is null ? TimeSpan.Zero : DateTimeOffset.UtcNow - peer.LastHeard;
        var online = PeerIsOnline(peer, DateTimeOffset.UtcNow);
        Console.WriteLine($"[{s.Id}] alive (battle={s.BattleId}, peer={(peer?.Id ?? "null")}, roster={_sessions.ByBattle(s.BattleId).Count}, peerSilent={silence.TotalSeconds:F0}s)");
        // WAITING blocks the screen during the mulligan
        var waiting = peer is { Away: true } && DateTimeOffset.UtcNow - peer.AwaySince > TimeSpan.FromSeconds(3)
                      && (peer.MatchedSent ? s.MulliganDone && Playing(peer) : !s.MatchedSent);
        // The last opponent can still be looking at the result, where a client has no line
        var back = s.ShowsLastPeer ? DateTimeOffset.UtcNow - s.Since : TimeSpan.Zero;
        waiting |= peer is null && back > ResultScreen;
        s.SendAlive(s.PeerLost && peer is null ? "TIMEOUT" : waiting || !online && DropOnSilence ? "WAITING" : "ONLINE");
        if (!online && peer is not null)
        {
            Console.WriteLine($"[{s.Id}] peer {peer.Id} has been silent {silence.TotalSeconds:F0}s"
                            + (DropOnSilence ? " -> ending the battle" : " (not acting on it; set OPENVERSE_PEER_TIMEOUT to)"));
            if (DropOnSilence) await PeerClosed(peer);
        }
    }

    // Puts the client into the RoomReady flow, which triggers DoMatching HTTP then emits
    // InitRoomBattle back here
    async Task MaybeRoomReady(Session s)
    {
        var peer = _sessions.Peer(s);
        // A line still open from the last match says Ready too, and a client that waits for somebody who is away gives up
        if (peer is null || !peer.Ready || peer.MatchedSent || peer.Away) return;
        s.RoomReadySent = peer.RoomReadySent = true;
        await SendRoom(s, "RoomReady", new { resultCode = 1 });
        await SendRoom(peer, "RoomReady", new { resultCode = 1 });
    }

    // RoomConnectController.FirstTurn, the owner's button. The client only sends it on a click, so it holds for rematches too
    readonly ConcurrentDictionary<string, int> _turnSelect = new();
    const int OwnerFirst = 2, OwnerSecond = 3;

    Session FirstPlayer(Session s, Session peer)
    {
        var owner = IsOwner(s) ? s : peer;
        return _turnSelect.GetValueOrDefault(s.BattleId) switch
        {
            OwnerFirst => owner,
            OwnerSecond => owner == s ? peer : s,
            _ => Random.Shared.Next(2) == 0 ? s : peer,
        };
    }

    async Task MaybeMatched(Session s)
    {
        var peer = _sessions.Peer(s);
        if (peer is null || !peer.InitBattleSent) return;
        // Both sides reach here, and a second pass would re-roll every seed on a battle already running
        if (s.MatchedSent || peer.MatchedSent) return;
        s.MatchedSent = peer.MatchedSent = true;
        _lastMatch[s.BattleId] = (s.Device ?? "", peer.Device ?? "");
        var first = FirstPlayer(s, peer);
        var second = first == s ? peer : s;
        _firstPlayer[s.BattleId] = first;
        _turnOwner[s.BattleId] = first;
        _fieldId[s.BattleId] = Random.Shared.Next(1, 8);
        _finished[s.BattleId] = false;
        _watch.Reset(s.BattleId);
        SeedIndexStreams(first, second, RollSeed(), RollSeed());
        // Matched is the one point per battle where a rematch can be told from a reconnect, so roll the draw order here
        foreach (var p in new[] { first, second })
        {
            _deckSeed[DeckKey(p)] = RollSeed();
            _shuffled.TryRemove(p.Id, out _);
        }
        // shared between the pair, unlike the deck seeds: it drives the StableRandom stream both clients draw from
        _stableSeed[s.BattleId] = Random.Shared.Next();
        // The client sets isEnemyFirstTurn from turnState at Ready, so it has to be 0/1 until then
        await first.SendMsg("Matched", MatchedPayload(first, second, s.BattleId, turnState: 0));
        await second.SendMsg("Matched", MatchedPayload(second, first, s.BattleId, turnState: 1));
    }

    // "warn" only reports. "stop" ends a match the two clients have stopped agreeing about, rather than letting it run on
    // a board neither of them can trust. warn is the default because a false alarm would end a healthy match
    static readonly string DesyncMode = Environment.GetEnvironmentVariable("OPENVERSE_DESYNC")?.Trim().ToLowerInvariant() ?? "warn";
    // One diverged boundary can be a straggler, two in a row means it is not repairing itself
    const int StopAfterConsecutive = 2;

    // End + endType=VALIDATE lands on DataInconsistencyBattleEndOperation -> JudgeEndTypeToLose -> ReceiveInvalidLose, and
    // the client then reports 900/901, which DecideResult already reads as a mutual no-contest
    async Task<bool> StopOnDivergence(Session s, Divergence div)
    {
        if (DesyncMode != "stop" || div.Consecutive < StopAfterConsecutive) return false;
        lock (_finishLock)
        {
            if (_finished.GetValueOrDefault(s.BattleId)) return false;
            _finished[s.BattleId] = true;
            foreach (var p in _sessions.ByBattle(s.BattleId)) _finishCode[p.Id] = 1;
        }
        Console.WriteLine($"[{s.BattleId}] no-contest: {div.Consecutive} diverged boundaries in a row");
        try
        {
            foreach (var p in _sessions.ByBattle(s.BattleId))
                await p.SendMsg("End", new { endType = 2 });
        }
        finally { EndShadow(s, 900); }
        return true;
    }

    // XorShift.IsActive requires seed != -1. Any other int (incl 0) is a valid seed
    static int RollSeed() { int s; do s = Random.Shared.Next(int.MinValue, int.MaxValue); while (s == -1); return s; }

    // one id for every "I cannot name this card": the wire placeholder, unresolved deck padding, and the value the
    // naming passes refuse to state. It must be the engine's dummy or the shadow and the client hold different cards
    const int Placeholder = Engine.MirrorPair.Dummy;
    const int HandState = 10;  // NetworkCardPlaceState.Hand

    // BattleStart is the only matching-phase msg that flips status to Prepared and stops the 25s loadedTimeout.
    // Send it with no playSeq so it plays immediately (IsNoStockData).
    // selfInfo+oppoInfo each need rank/classId/charaId or SetParameter throws and IsReady never latches
    async Task MaybeBattleStart(Session s)
    {
        var peer = _sessions.Peer(s);
        if (peer is null || !peer.Loaded || s.BattleStartSent) return;
        // MicroTimeToFromUnixTime divides by 1000 then AddSeconds, so it wants milliseconds. Passing microseconds
        // overflows DateTime and throws inside ReactionReceiveUri before it can reach Prepared, causing the timeout
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var first = _firstPlayer.TryGetValue(s.BattleId, out var f) ? f : s;
        var second = first == s ? peer : s;
        await first.SendMsg("BattleStart", BattleStartPayload(first, second, now, turnState: 0), withPlaySeq: false);
        await second.SendMsg("BattleStart", BattleStartPayload(second, first, now, turnState: 1), withPlaySeq: false);
        s.BattleStartSent = true;
        peer.BattleStartSent = true;
        // Deal only answers each client's own Deal request (MulliganStartDraw). Pushed early it lands before the mulligan
        // receiver is bound and gets consumed without opening the mulligan
    }

    async Task SendDeal(Session s)
    {
        if (s.DealSent) return;
        s.DealSent = true;
        // The client sets its own stream from idxChangeSeed and its opponent's from oppoIdxChangeSeed, so each deck reshuffles
        // from one seed on both clients. Do not re-send them, that would re-seed mid-stream. It must be the Deal, since the
        // matching-phase parser (SetNetworkInfo) drops these keys
        var peer = _sessions.Peer(s);
        await s.SendMsg("Deal", new
        {
            cards = DealCards(s),
            idxChangeSeed = _idxSeed.GetValueOrDefault(s.Id, -1),
            oppoIdxChangeSeed = peer is null ? -1 : _idxSeed.GetValueOrDefault(peer.Id, -1),
        });
    }

    async Task HandleSwap(Session s, JsonNode? payload)
    {
        // a resent Swap. The client keeps the first answer, so new redraws would give the peer a hand this client does not hold
        if (s.MulliganDone)
        {
            await s.SendMsg("Swap", new { cards = RedrawCards(s, isSelf: 1) });
            return;
        }
        s.Redraws.Clear();
        s.SwapOrder = new List<int>();
        if (payload?["idxList"] is JsonArray idxList)
            foreach (var n in idxList)
            {
                // idxList holds 1-based deck indices, and the opening hand put deck slot k at position k-1
                int abandoned = n?.GetValue<int>() ?? 0;
                s.Redraws[abandoned - 1] = s.NextDeckIdx++;
                s.SwapOrder.Add(abandoned);
            }
        await s.SendMsg("Swap", new { cards = RedrawCards(s, isSelf: 1) });
        s.MulliganDone = true;
        var peer = _sessions.Peer(s);
        if (peer is null || !peer.MulliganDone) return;
        // Cards returned in the mulligan keep their Index, so the reshuffle only starts here
        EndMulligan(s, peer);
        // No server TurnStart follows Ready: the first player starts turn 1 on its own (StartBattle, IsFirst) and emits one.
        // A received TurnStart always runs ControlTurnStartOpponent, so sent one, the first player would run its own
        // turn as the opponent's and stall until the 95s BattleStop
        await s.SendMsg("Ready", new { cards = RedrawCards(peer, isSelf: 0) });
        await peer.SendMsg("Ready", new { cards = RedrawCards(s, isSelf: 0) });
        BeginShadow(s, peer);
    }

    void SeedIndexStreams(Session first, Session second, int sA, int sB)
    {
        _idxSeed[first.Id] = sA;
        _idxSeed[second.Id] = sB;
        _rng[first.Id] = new XorShift(sA);
        _rng[second.Id] = new XorShift(sB);
    }

    void EndMulligan(Session s, Session peer)
    {
        _mulliganEnd[s.BattleId] = true;
        foreach (var x in new[] { s, peer })
        {
            var hand = new HashSet<int>();
            for (int pos = 0; pos < 3; pos++) hand.Add(x.Redraws.TryGetValue(pos, out var r) ? r : pos + 1);
            _deck[x.Id] = LedgerFor(x).Keys.Where(k => !hand.Contains(k))
                .OrderBy(k => k).Select(k => new DeckCard { Index = k }).ToList();
            _addQueue[x.Id] = new List<DeckCard>();
        }
    }

    object[] RedrawCards(Session owner, int isSelf) =>
        owner.Redraws.Select(kv => (object)new { idx = kv.Value, cardId = isSelf == 1 ? ShuffledDeckFor(owner)[kv.Value - 1] : Placeholder, isSelf, pos = kv.Key, to = HandState }).ToArray();

    object[] DealCards(Session s)
    {
        var deck = ShuffledDeckFor(s);
        var cards = new List<object>();
        for (int isSelf = 1; isSelf >= 0; isSelf--)
            for (int i = 0; i < 3; i++)
                cards.Add(new { idx = i + 1, cardId = isSelf == 1 ? deck[i] : Placeholder, isSelf, pos = i, to = HandState });
        return cards.ToArray();
    }

    // The peer re-simulates the play from playIdx (orderList/battleCode are dropped on receive) and resolves isSelf against
    // the shared index namespace, where isSelf=1 already means the emitter = the peer's BattleEnemy. Flipping isSelf sends
    // board-interfering effects to the wrong side, and no index needs remapping since both clients share the deck seeds.
    // This is not a pure passthrough though: wherever the client's send format differs from its receive format the real
    // server converted it, so this side has to as well
    async Task RelayBattle(Session s, string uri, JsonNode? payload)
    {
        var peer = _sessions.Peer(s);
        if (peer is null) return;
        var body = new JsonObject();
        if (payload is JsonObject po)
            foreach (var (k, v) in po)
                if (!Own(k))
                    body[k] = v?.DeepClone();
        // After Ready both players sit at turnState 0: the receiver needs it 0 so a relayed TurnStart runs
        // ControlTurnStartOpponent once isEnemyFirstTurn clears, and the active player needs it 0 to end its turn
        body["turnState"] = 0;
        // PrepareForPeer reshapes body, and the actor's twin has to play what the actor sent
        var asSent = body.DeepClone().AsObject();
        var delivered = PrepareForPeer(s, uri, body, asSent);
        TallyFor(s)?.Sending(s.Id);
        await peer.SendMsg(uri, delivered);
        await MaybeFinalizeNaturalFinish(s);
        if (uri is "TurnEndFinal")
        {
            await FlushVerdict(s.BattleId, "action closed", ReportGrace);
            if (!Over(s)) _ = CloseWithoutReport(peer, ReportGrace);
        }
        RecordShape(uri, body);
        // before the mirror takes this message in, since the client folded its board as it sent it
        CheckMirror(s, uri, body);
        // after the send, since the peer should not wait on the shadow
        ObserveInRoom(s, uri, body, asSent, delivered);
    }

    JsonObject PrepareForPeer(Session s, string uri, JsonObject body, JsonObject? asSent = null)
    {
        NormalizeKeyAction(body);
        NormalizeTargetList(body);
        LearnAddedCards(s, body);
        // read before the twin plays the message, or what happens to a card after it goes hidden again would leak
        var source = RelaySource.HandSourced ? null : Snapshot(s, uri, body);
        if (source is not null) _source[s.Id] = source;
        if (source is { Usable: true }) CorrectLedger(s, source);
        try
        {
            InjectKnownCard(s, uri, body);
            // The twin plays the message between the two questions: the played card's price is read off the hand it left, and a
            // count only once this play's own cards are where the actor counted them
            var twinActor = asSent is not null && TwinDrivenFor(s) ? PairFor(s) : null;
            Dictionary<int, JsonObject>? shownBefore = null;
            if (twinActor is not null)
            {
                // The peer burns spin before it re-simulates, so this is the gap before the play
                InjectSpin(s, body);
                // before this message's own buffs land on the shown cards
                shownBefore = source is { Usable: true } ? source.Pre
                    : source is { NoStandIn: true } ? new Dictionary<int, JsonObject>()
                    : ProjectShown(s, body);
                twinActor.ObserveActor(uri, asSent!, IsShadowPlayer(s), l => Console.WriteLine($"[{s.Id}] {l}"),
                                       wait: source is not { Unanswered: true });
            }
            InjectConditionAnswers(s, uri, body);
            AddOpenedCards(s, body, shownBefore);
            AddOpenMyCards(s, body, shownBefore);
            InjectSummonedCardIds(s, body);
            if (twinActor is null) InjectSpin(s, body);
            if (source is { Touched: true }) source.Report(uri);
        }
        finally
        {
            if (source is not null) _source.TryRemove(s.Id, out _);
        }
        UpdateLedger(s, body);
        TrackHidden(s, body);
        TrackVitals(s, body);
        ApplyDeckMoves(s, body);
        NoteExtraTurn(s, body);
        MaybeFlush(s, uri);
        return VouchForFusion(AccelerateForPeer(s, body),
            id => _cardCosts.TryGetValue(id, out var cc) ? cc.FusionSkill : -1);
    }

    // A skill that copies two cards into the deck at once (131641010) states the first as the base of both, so the second is
    // misnamed until the twin shows it. Where the client named the card itself, the twin is the one that drifted
    void CorrectLedger(Session s, RelaySource.Ctx source)
    {
        var ledger = LedgerFor(s);
        var copied = CopiedFor(s);
        foreach (var ix in source.Pre.Keys)
        {
            if (!copied.Contains(ix) || source.ZoneOf(ix) is not (0 or HandState)
                || source.CardIdOf(ix) is not (int id and > 0 and not Placeholder)) continue;
            if (!ledger.TryGetValue(ix, out var had) || had == id) continue;
            ledger[ix] = id;
            copied.Remove(ix);
            Console.WriteLine($"[{s.Id}] idx={ix} is {id} on the twin, the ledger had {had}");
        }
    }

    readonly ConcurrentDictionary<string, RelaySource.Ctx> _source = new();

    RelaySource.Ctx? Source(Session s) => !RelaySource.HandSourced && _source.TryGetValue(s.Id, out var c) ? c : null;

    // null where the twin was never the source. A Ctx without a board is a twin that should have answered and could not
    RelaySource.Ctx? Snapshot(Session s, string uri, JsonObject body)
    {
        if (!_shadowOf.TryGetValue(s.BattleId, out var o) || o.Pair is not { } pair || !o.Twin) return null;
        if (Engine.ShadowBridge.Role < Engine.ShadowBridge.EngineRole.AdviseCost || !Engine.ClientImage.InUse) return null;
        if (s.Id != o.PlayerId && s.Id != o.OtherId) return null;
        void Say(string l) => Console.WriteLine($"[{s.Id}] {l}");
        // An off twin started this turn at the Judge too, so it can't stand in for a TurnStart
        if (!TwinUsable(s, pair, out var why)) return new RelaySource.Ctx(null, Say, why, noStandIn: uri == "TurnStart");
        var want = RelaySource.Gather(body);
        if (want.Count == 0) return new RelaySource.Ctx(new Dictionary<int, JsonObject>(), Say, born: RelaySource.Added(body));
        Dictionary<int, JsonObject>? pre;
        bool answered;
        // The twin started this turn back at the Judge. Read now, a drawn card would carry its own when_draw and the peer
        // would run it twice
        if (uri == "TurnStart") answered = pair.TryProjectBeforeTurn(IsShadowPlayer(s), want, out pre);
        else
        {
            answered = pair.TryProjectMany(IsShadowPlayer(s), want, out var now);
            pre = now;
        }
        if (!answered)
        {
            TwinOff(s, $"snapshot of {want.Count} cards unanswered");
            return new RelaySource.Ctx(null, Say, $"snapshot of {want.Count} cards unanswered", unanswered: true,
                                       timeouts: pair.Actor(IsShadowPlayer(s)).Timeouts);
        }
        return pre is null
            ? new RelaySource.Ctx(null, Say, "no board from before the turn", noStandIn: true)
            : new RelaySource.Ctx(pre, Say, born: RelaySource.Added(body));
    }

    // off for the rest of the match, since whatever put a twin off has left it short of its client
    readonly ConcurrentDictionary<string, string> _twinOff = new();
    // Wait only once, or a board stuck behind an earlier job holds up every message of the seat by the whole budget
    readonly ConcurrentDictionary<string, bool> _waitedBegin = new();

    bool TwinUsable(Session s, Engine.MirrorPair pair, out string why)
    {
        why = "";
        if (_twinOff.TryGetValue(s.Id, out var off)) { why = $"off: {off}"; return false; }
        if (!pair.Ready || pair.Failure is not null) { why = $"pair not ready{(pair.Failure is { } f ? $" ({f})" : "")}"; return false; }
        var board = pair.Actor(IsShadowPlayer(s));
        if (!board.Live && _waitedBegin.TryAdd(s.Id, true)) board.WaitBegun(Engine.ShadowMirror.AnswerBudgetMs);
        if (!board.Live) { why = "board not live"; return false; }
        if (board.Dropped > 0 || board.ReplayFailures > 0 || board.Timeouts > 0)
        {
            TwinOff(s, $"{board.Dropped} dropped jobs, {board.ReplayFailures} of its client's messages not played out, " +
                       $"{board.Timeouts} questions unanswered");
            why = $"off: {_twinOff.GetValueOrDefault(s.Id)}";
            return false;
        }
        return true;
    }

    void TwinOff(Session s, string why)
    {
        if (_twinOff.TryAdd(s.Id, why)) Console.WriteLine($"[{s.Id}] TWIN OFF: {why}");
    }

    // The hand path still asks the board of a twin that is off, so log what came from it
    void OffTwinGave(Session s, string what)
    {
        if (!RelaySource.HandSourced && _twinOff.ContainsKey(s.Id)) Console.WriteLine($"[{s.Id}] drifted twin gave {what}");
    }

    // Client and mirror fold their board into the same six numbers on TurnEnd and Judge
    void CheckMirror(Session s, string uri, JsonObject body)
    {
        if (uri is not ("TurnEnd" or "Judge") || PairFor(s) is not {} pair) return;
        if (BoardCode.From(body) is not {} client) return;
        if (!pair.TryConsistency(IsShadowPlayer(s), out var code)) return;
        var mine = code.Split('/');
        if (mine.Length != 6) return;
        var parts = new List<string>();
        for (var i = 0; i < 3; i++)
        {
            if (mine[i] != client.Self[i]) parts.Add($"{(CodePart)i} self mirror={mine[i]} client={client.Self[i]}");
            if (mine[i + 3] != client.Oppo[i]) parts.Add($"{(CodePart)i} oppo mirror={mine[i + 3]} client={client.Oppo[i]}");
        }
        var at = $"{uri} after boundary {_watch.Boundaries(s.BattleId)}";
        Console.WriteLine(parts.Count == 0
            ? $"[{s.Id}] mirror agrees with its client at {at}"
            : $"[{s.Id}] MIRROR DRIFTED at {at}: {string.Join("; ", parts)}");
        if (parts.Count > 0 && !RelaySource.HandSourced) TwinOff(s, $"mirror drifted at {at}");
    }

    // PlayerId is the session the room's A board holds. Twin is read once, so a match never changes its mind halfway
    readonly ConcurrentDictionary<string, (string PlayerId, string OtherId, Engine.MirrorPair? Pair, bool Twin)> _shadowOf = new();

    string? ShadowPlayerId(Session s) => _shadowOf.TryGetValue(s.BattleId, out var o) ? o.PlayerId : null;
    Engine.MirrorPair? PairFor(Session s) => _shadowOf.TryGetValue(s.BattleId, out var o) ? o.Pair : null;
    bool TwinDrivenFor(Session s) => _shadowOf.TryGetValue(s.BattleId, out var o) && o.Twin;
    bool IsShadowPlayer(Session s) => s.Id == ShadowPlayerId(s);

    // the board that holds this session's cards as real ones and not as dummies, so it is always asked as isSelfPlayer: true
    Engine.ShadowMirror? Board(Session s) => AskPair(s)?.Actor(IsShadowPlayer(s));

    // null for the rest of a message whose snapshot went unanswered, so display reads don't wait again
    Engine.MirrorPair? AskPair(Session s) => Source(s) is { Unanswered: true } ? null : PairFor(s);

    // What the peer can't go on without (a name, the played card's price, a count) is still asked after an unanswered
    // snapshot, all of it inside one budget
    Engine.ShadowMirror? Needed(Session s, string what, out int timeoutMs)
    {
        timeoutMs = Engine.ShadowMirror.AnswerBudgetMs;
        if (Source(s) is not { Unanswered: true } source) return Board(s);
        var board = PairFor(s)?.Actor(IsShadowPlayer(s));
        if (board is not null && (timeoutMs = source.AskBudget(board.Timeouts)) > 0) return board;
        source.Say($"{what} not asked: the one budget after the unanswered snapshot is spent");
        return null;
    }

    // The live board is past this message already, so it only stands in for a seat with no snapshot at all
    bool LiveStandsIn(Session s) => Source(s) is not { } c || !c.Usable && !c.NoStandIn;

    // The receiving board runs the stock client's own check, the one that writes ConductError
    void ObserveInRoom(Session s, string uri, JsonObject body, JsonObject? asSent = null, JsonObject? delivered = null)
    {
        if (PairFor(s) is not { } pair)
        {
            CheckPeer(s, uri, delivered ?? body, null);
            return;
        }
        var fromA = IsShadowPlayer(s);
        pair.Observe(uri, body, fromA, l => Console.WriteLine($"[{s.Id}] {l}"), asSent, delivered);
        // Wait for the verdict before CheckPeer queues its reads, or it would sit behind them
        if (Engine.ShadowBridge.Role >= Engine.ShadowBridge.EngineRole.AnswerBlanks && pair.PeerRefusedLast(fromA, out var verdict))
            Console.WriteLine($"[{s.Id}] the peer will REFUSE this {uri}: {verdict}");
        CheckPeer(s, uri, delivered ?? body, pair);
    }

    readonly ConcurrentDictionary<string, PeerTally> _peer = new();

    PeerTally? TallyFor(Session s) => !RelaySource.HandSourced && _peer.TryGetValue(s.BattleId, out var t) ? t : null;

    // log only, and the relay never waits on it
    void CheckPeer(Session s, string uri, JsonObject delivered, Engine.MirrorPair? pair)
    {
        if (TallyFor(s) is not { } tally) return;
        var n = tally.Learn(s.Id, delivered);
        if (PeerCheckOff(s, pair) is { } off) tally.Skip(s.Id, off.Why, off.Detail, Console.WriteLine);
        else tally.Check(s.Id, uri, n, pair!, _cardCosts, Console.WriteLine, _baseCardIds);
    }

    // TwinUsable's conditions on both seats, without turning either off
    (string Why, string Detail)? PeerCheckOff(Session s, Engine.MirrorPair? pair)
    {
        if (pair is null || !_shadowOf.TryGetValue(s.BattleId, out var o)) return ("no engine for this room", "");
        if (!o.Twin) return ("the boards are not twins", "");
        if (Engine.ShadowBridge.Role < Engine.ShadowBridge.EngineRole.AdviseCost || !Engine.ClientImage.InUse)
            return ("the boards are not the stock client", $"engine {Engine.ShadowBridge.Role}");
        if (!pair.Ready || pair.Failure is not null) return ("pair not ready", pair.Failure ?? "");
        foreach (var (seat, board) in new[] { (o.PlayerId, pair.A), (o.OtherId, pair.B) })
        {
            if (_twinOff.TryGetValue(seat, out var why)) return ("a twin is off", $"{seat}: {why}");
            if (!board.Live) return ("a board is not live", seat);
            if (board.Dropped > 0 || board.ReplayFailures > 0 || board.Timeouts > 0)
                return ("a board has holes", $"{seat}: {board.Dropped} dropped jobs, {board.ReplayFailures} of its client's " +
                                             $"messages not played out, {board.Timeouts} questions unanswered");
        }
        return null;
    }

    // The summary queues behind the reads so the last message's comparison is in it
    PeerTally? EndPeerCheck(string battleId, Engine.MirrorPair? pair)
    {
        if (!_peer.TryRemove(battleId, out var tally)) return null;
        void Say() => tally.After(() => Console.WriteLine($"[{battleId}] {tally.Summary()}"));
        if (pair is null) Say();
        else pair.ReadCardsLater(_ => Say());
        return tally;
    }

    void BeginShadow(Session a, Session b)
    {
        var first = _firstPlayer.TryGetValue(a.BattleId, out var f) ? f : a;
        var second = first == a ? b : a;
        var pair = Engine.ShadowBridge.For(a.BattleId);
        var twin = Engine.MirrorPair.TwinDriven;
        _shadowOf[a.BattleId] = (first.Id, second.Id, pair, twin);
        if (!RelaySource.HandSourced) _peer[a.BattleId] = new PeerTally(first.Id, second.Id);
        if (pair is null)
        {
            Console.WriteLine(Engine.ShadowBridge.Pool is null
                ? $"[{a.BattleId}] engine not started; relaying without one"
                : $"[{a.BattleId}] no memory left for this room's engine; relaying without one");
            return;
        }
        // _stableSeed and not a deck seed, since both clients draw every random effect from it. The classes must match
        // BattleStartInfo, since every both_clan condition and class token reads them.
        // Only a twin gets the Deal's reshuffle seeds, any other board prices worse with them
        var (fd, sd) = (DeckFor(first), DeckFor(second));
        pair.Begin(_stableSeed.GetValueOrDefault(a.BattleId, 12345), aFirst: true,
            ShuffledDeckFor(first), ShuffledDeckFor(second),
            OpeningHandIdx(first), OpeningHandIdx(second),
            l => Console.WriteLine($"[{first.Id}] {l}"),
            twin ? _idxSeed.GetValueOrDefault(first.Id, -1) : -1, twin ? _idxSeed.GetValueOrDefault(second.Id, -1) : -1,
            fd?.ClassId ?? 1, sd?.ClassId ?? 1, fd?.SubClassId ?? 10, sd?.SubClassId ?? 10,
            first.SwapOrder?.ToArray(), second.SwapOrder?.ToArray());
        // Both sides may have left while the pair was booting
        SessionGone(a);
    }

    static int[] OpeningHandIdx(Session s)
    {
        var hand = new int[3];
        for (int pos = 0; pos < 3; pos++) hand[pos] = s.Redraws is { } rd && rd.TryGetValue(pos, out var r) ? r : pos + 1;
        return hand;
    }

    readonly ConcurrentDictionary<string, byte> _seenShapes = new();

    void RecordShape(string uri, JsonObject body)
    {
        var shape = uri + " {" + string.Join(",", body.Select(kv => kv.Key).OrderBy(k => k)) + "}";
        if (body["keyAction"] is JsonArray { Count: > 0 } ka && ka[0] is JsonObject e0)
            shape += " keyAction[0]{" + string.Join(",", e0.Select(kv => kv.Key).OrderBy(k => k)) + "}";
        if (_seenShapes.TryAdd(shape, 0)) Console.WriteLine($"shape {shape}");
    }

    // MaybeFinalizeNaturalFinish decides matches off Life, so a wrong value here loses someone a game
    public sealed class Vitals
    {
        public int Life = 20, Pp, MaxPp, Cemetery;
        public bool DeckedOut, SpecialWin, WinsWhenDeckedOut;
        public override string ToString() => $"life={Life} pp={Pp}/{MaxPp} grave={Cemetery}";
    }

    readonly ConcurrentDictionary<string, Vitals> _vitals = new();

    public Vitals VitalsFor(Session s) => _vitals.TryGetValue(s.Id, out var v) ? v : _vitals[s.Id] = new Vitals();

    // damage/heal/addPP arrive as magnitudes (the sender takes Math.Abs), so the key carries the sign
    void TrackVitals(Session s, JsonObject body)
    {
        if (body["orderList"] is not JsonArray ol) return;
        var peer = _sessions.Peer(s);
        foreach (var el in ol)
        {
            if (el is not JsonObject eo) continue;
            foreach (var end in new[] { "deckOut", "specialWin", "reverseDeckOut" })
                if (eo[end] is JsonObject o && ((AsInt(o["isSelf"]) ?? 1) == 0 ? peer : s) is { } whose)
                {
                    if (end == "deckOut") VitalsFor(whose).DeckedOut = true;
                    else if (end == "specialWin") VitalsFor(whose).SpecialWin = true;
                    else VitalsFor(whose).WinsWhenDeckedOut = true;
                    Console.WriteLine($"[{whose.Id}] {end}");
                }
            if (eo["playerParam"] is not JsonObject e) continue;
            var owner = (AsInt(e["isSelf"]) ?? 1) == 0 ? peer : s;
            if (owner is null) continue;
            var v = VitalsFor(owner);
            foreach (var (k, node) in e)
            {
                if (AsInt(node) is not int n) continue;
                switch (k)
                {
                    case "damage": v.Life -= n; break;
                    case "heal": v.Life += n; break;
                    case "set": v.Life = n; break;
                    // log only, and must stay that way: addPP arrives through Math.Abs with its sign gone, and maxPP
                    // is a delta (OnChangePP carries PpTotal - ppTotal), so neither adds up to a PP total
                    case "addPP": v.Pp += n; break;
                    case "maxPP": v.MaxPp += n; break;
                    case "cemetery": v.Cemetery = n; break;
                }
            }
            Console.WriteLine($"[{owner.Id}] vitals {v}");
        }
    }

    // Enrollment has this one channel. The reveals in UpdateLedger set cardIds and never enroll
    void ApplyDeckMoves(Session s, JsonObject body)
    {
        if (body["orderList"] is not JsonArray ol) return;
        var peer = _sessions.Peer(s);
        foreach (var el in ol)
            if (el is JsonObject eo && eo["move"] is JsonObject e)
            {
                var owner = (AsInt(e["isSelf"]) ?? 1) == 0 ? peer : s;
                if (owner is null || _deck.GetValueOrDefault(owner.Id) is not { } deck) continue;
                int from = AsInt(e["from"]) ?? -1, to = AsInt(e["to"]) ?? -1;
                foreach (var ix in ReadIdxList(e["idx"]))
                {
                    if (ix == -99) continue;  // deck-shortage sentinel, not a real card
                    if (to == 0)
                    {
                        var dc = new DeckCard { Index = ix };
                        int at = deck.FindIndex(d => d.Index > ix);
                        if (at < 0) deck.Add(dc); else deck.Insert(at, dc);
                        if (_mulliganEnd.GetValueOrDefault(owner.BattleId)) _addQueue[owner.Id].Add(dc);
                    }
                    else if (from == 0) deck.RemoveAll(d => d.Index == ix);
                }
            }
    }

    // Flush the reshuffle queues at exactly the client's 6 completion events: every PlayActions (play/evolve/attack/fusion
    // complete), TurnStart, and once per turn end (TurnEndActions if present, else TurnEnd). The sender owns the trigger
    void MaybeFlush(Session s, string uri)
    {
        var battle = s.BattleId;
        if (uri == "TurnStart") _turnEndFlushed[battle] = false;
        bool flush = uri switch
        {
            "PlayActions" or "TurnStart" or "TurnEndActions" => true,
            "TurnEnd" => !_turnEndFlushed.GetValueOrDefault(battle),
            _ => false,
        };
        if (uri == "TurnEndActions") _turnEndFlushed[battle] = true;
        if (!flush) return;
        FlushQueue(s);
        if (_sessions.Peer(s) is { } peer) FlushQueue(peer);
    }

    // Mirrors AddToDeckCardIndexChange: each in-deck card draws one Next(), so the order within a queue matters
    void FlushQueue(Session owner)
    {
        if (_addQueue.GetValueOrDefault(owner.Id) is not { Count: > 0 } q) return;
        var rng = _rng.GetValueOrDefault(owner.Id);
        var deck = _deck.GetValueOrDefault(owner.Id);
        if (rng is null || !rng.IsActive || deck is null || !_mulliganEnd.GetValueOrDefault(owner.BattleId)) { q.Clear(); return; }
        var ledger = LedgerFor(owner);
        var copied = CopiedFor(owner);
        foreach (var dc in q)
        {
            if (!deck.Contains(dc)) continue;  // IsInDeck: a card drawn/removed before flush is skipped, consumes no RNG
            int ci = rng.GetChangeInt(deck.Count);  // count includes the just-added card, and the stream advances on a skip
            if (ci < 0 || ci >= deck.Count) continue;  // The client would throw here. Skip the one swap rather than crash the relay
            var tgt = deck[ci];
            int a = dc.Index, t = tgt.Index;
            (ledger[a], ledger[t]) = (ledger.GetValueOrDefault(t), ledger.GetValueOrDefault(a));
            if (copied.Contains(a) != copied.Contains(t))
            {
                if (!copied.Remove(a)) { copied.Remove(t); copied.Add(a); }
                else copied.Add(t);
            }
            Hidden(owner).Swap(a, t);
            dc.Index = t; tgt.Index = a;
            deck.Sort((p, q2) => p.Index - q2.Index);
        }
        q.Clear();
    }

    // PlayActionType. The first three play a card from hand, so the peer resolves it via GetPlayCard and needs the
    // knownList reveal
    const int PlayHand = 30;
    const int PlayHandSelect = 31;
    const int Fusion = 40;
    const int Evolution = 20;
    const int EvolutionSelect = 21;

    // The sender only emits targetList, but the receiver's targetList case hardcodes isWatch:true and that branch reads
    // vid, which no client writes, so every sender-owned target resolves against the receiver's own board. Only
    // oppoTargetList reaches the parse that reads isSelf. Rename rather than copy, or dictionary order decides which
    // parse wins. Never inject vid instead, its handler is null in live play and would throw
    public static void NormalizeTargetList(JsonObject body)
    {
        if (body["targetList"] is not JsonArray tl) return;
        body["oppoTargetList"] = tl.DeepClone();
        body.Remove("targetList");
    }

    // The sender nests the selection as selectCard:{cardId|cardIdx:[...], open:N}, but the receiver wants selectCard to be
    // the array and BurialRate's cardIdx hoisted onto the entry. The nested form NREs the peer's ConvertToListInt, which
    // drops the play and freezes its receive sequence, so every later message strands behind the gap
    public static void NormalizeKeyAction(JsonObject body)
    {
        if (body["keyAction"] is not JsonArray ka) return;
        foreach (var el in ka)
        {
            if (el is not JsonObject e || e["selectCard"] is not JsonObject sc) continue;
            if (sc["cardIdx"] is JsonArray idx) { e["cardIdx"] = idx.DeepClone(); e.Remove("selectCard"); }
            else if (sc["cardId"] is JsonArray ids) e["selectCard"] = ids.DeepClone();
        }
    }

    const int KeyChoice = 1, KeyAccelerated = 2, KeyCrystallize = 3;

    JsonObject AccelerateForPeer(Session s, JsonObject body) =>
        AccelerateForPeer(body, id => _cardCosts.TryGetValue(id, out var cc) ? cc.MutationAfterId : 0,
            l => Console.WriteLine($"[{s.Id}] {l}"));

    // The receiver latches the first card it parses after keyAction and expects the id the played card turns into there.
    // With the hand id some cards (スピネ) throw and the play is dropped with a bare ConductError.
    // uList has to go behind knownList, or its first card is latched and becomes the accelerate card.
    // The change goes into a copy, since body is still read for the actor's side
    public static JsonObject AccelerateForPeer(JsonObject body, Func<int, int> resultOf, Action<string>? say = null)
    {
        if (!IsMutationPlay(body, out var before) || PlayEntryAt(body) is not int at) return body;
        var after = before > 0 ? resultOf(before) : 0;
        if (after <= 0 && body["uList"] is null)
        {
            say?.Invoke($"accelerate of {before}: the master has no result id for it, the peer may refuse the play");
            return body;
        }
        var wire = body.DeepClone().AsObject();
        if (after > 0) wire["knownList"]![at]!["cardId"] = after;
        if (wire["uList"] is { } ul)
        {
            var moved = ul.DeepClone();
            wire.Remove("uList");
            wire["uList"] = moved;
        }
        say?.Invoke(after > 0
            ? $"accelerate of {before}: stated {after} to the peer"
            : $"accelerate of {before}: the master has no result id for it, the peer may refuse the play");
        return wire;
    }

    // The receiver skips every check on the rest of the hand while the card's fusion skill is not listed as validated, and
    // the actor only lists it when it fuses. PlayHand never reads its targets, so an entry without one changes nothing else
    public static JsonObject VouchForFusion(JsonObject body, Func<int, int> fusionSkillOf)
    {
        if (AsInt(body["type"]) != PlayHand || body["oppoTargetList"] is not null || PlayEntryAt(body) is not int at) return body;
        if (AsInt(body["knownList"]![at]!["cardId"]) is not int id || fusionSkillOf(id) is not (>= 0 and var skill)) return body;
        var wire = body.DeepClone().AsObject();
        wire["oppoTargetList"] = new JsonArray(new JsonObject { ["skillIndex"] = new JsonArray(skill) });
        return wire;
    }

    static bool IsMutationPlay(JsonObject body, out int before)
    {
        before = 0;
        if (body["keyAction"] is not JsonArray ka) return false;
        bool mutation = false, accelerated = false;
        foreach (var el in ka)
        {
            if (el is not JsonObject e || AsInt(e["type"]) is not int type) continue;
            // the receiver's own pick of transformBeforeCardId: the last cardId, but never a Choice after an Accelerated
            if (AsInt(e["cardId"]) is int id && (!accelerated || type != KeyChoice))
            {
                before = id;
                if (type == KeyAccelerated) accelerated = true;
            }
            if (type is KeyAccelerated or KeyCrystallize) mutation = true;
        }
        return mutation;
    }

    // The receiver keeps condition rows in a list of their own, so its latch takes the first entry with a cardId
    static int? PlayEntryAt(JsonObject body)
    {
        if (body["knownList"] is not JsonArray kl) return null;
        for (var i = 0; i < kl.Count; i++)
            if (kl[i] is JsonObject e && AsInt(e["cardId"]) is > 0)
                return AsInt(e["idx"]) == AsInt(body["playIdx"]) ? i : null;
        return null;
    }

    // move.is_open lists positions in move.idx and not indices. The peer runs an opened card's when_draw and discard skills
    // only when knownList opens it too, and orderList never reaches it
    void AddOpenedCards(Session s, JsonObject body, Dictionary<int, JsonObject>? projected = null)
    {
        var ledger = LedgerFor(s);
        var offBoard = new Dictionary<int, int>();
        AddOpenedCards(body, ix =>
        {
            if (ledger.TryGetValue(ix, out var known) && known != Placeholder) return known;
            return EngineCardId(s, ix, offBoard);
        }, l => Console.WriteLine($"[{s.Id}] {l}"), (ix, id, entry) =>
        {
            NamedOffBoard(s, offBoard, ix, id);
            if (Source(s) is { } source && source.Twin(ix, id) is { } twin)
            {
                StateFromTwin(s, source, ix, id, entry, twin, played: false, keepsCost: true);
                return;
            }
            // The peer rebuilds the card from the master, so whatever it picked up in hand is lost without this
            if (ChargeKnown(s, ix) && ChargesAt(s, ix) is var charges && charges > 0) entry["spellboost"] = charges;
            if (!StateHandMods(s, ix, id, entry))
                StateHandBuff(s, ix, id, entry, projected?.GetValueOrDefault(ix), live: LiveStandsIn(s));
        });
    }

    public static void AddOpenedCards(JsonObject body, Func<int, int> resolve, Action<string>? say = null,
                                      Action<int, int, JsonObject>? state = null)
    {
        if (body["orderList"] is not JsonArray ol) return;
        var known = body["knownList"] as JsonArray;
        var named = new HashSet<int>();
        if (known is not null)
            foreach (var e in known)
                if (AsInt(e?["cardId"]) is > 0 && AsInt(e?["idx"]) is int have) named.Add(have);
        // With the accelerated card unnamed, the receiver would latch an opened card in its place
        var latched = IsMutationPlay(body, out _) && PlayEntryAt(body) is null;
        foreach (var o in ol)
        {
            if (o is not JsonObject oo || oo["move"] is not JsonObject mv || mv["is_open"] is not JsonArray open) continue;
            if ((AsInt(mv["isSelf"]) ?? 1) != 1 || mv["idx"] is not JsonArray idxs) continue;
            var from = AsInt(mv["from"]);
            if (from is not (0 or HandState)) continue;
            foreach (var p in open)
            {
                if (AsInt(p) is not int pos || pos < 0 || pos >= idxs.Count || AsInt(idxs[pos]) is not int ix || ix <= 0) continue;
                if (!named.Add(ix)) continue;
                if (latched)
                {
                    say?.Invoke($"NOT NAMED idx={ix} opened from {Zone(from)}: the accelerated card is unnamed too");
                    continue;
                }
                var id = resolve(ix);
                if (id is 0 or Placeholder)
                {
                    say?.Invoke($"NOT NAMED idx={ix} opened from {Zone(from)}: the peer keeps a dummy with no skills");
                    continue;
                }
                if (known is null) { known = new JsonArray(); body["knownList"] = known; }
                // no "to": a when_draw card that banishes itself is rebuilt as a dummy when the entry says Banish
                var entry = new JsonObject { ["idx"] = ix, ["cardId"] = id, ["isSelf"] = 0, ["is_open"] = 1, ["from"] = from };
                state?.Invoke(ix, id, entry);
                known.Add(entry);
                say?.Invoke($"named idx={ix} ({id}) opened from {Zone(from)}");
            }
        }
    }

    Dictionary<int, JsonObject> ProjectShown(Session s, JsonObject body)
    {
        var r = new Dictionary<int, JsonObject>();
        if (body["orderList"] is not JsonArray ol || AskPair(s) is not {} pair) return r;
        void Take(JsonNode? n)
        {
            if (AsInt(n) is int ix && !r.ContainsKey(ix) && pair.TryProject(IsShadowPlayer(s), ix, out var e)) r[ix] = e;
        }
        foreach (var o in ol)
        {
            if (o is not JsonObject oo) continue;
            if (oo["openMyCards"] is JsonObject om && om["idx"] is JsonArray idxs)
                foreach (var n in idxs) Take(n);
            if (oo["move"] is JsonObject mv && mv["is_open"] is JsonArray open && mv["idx"] is JsonArray moved
                && (AsInt(mv["isSelf"]) ?? 1) == 1 && AsInt(mv["from"]) is 0 or HandState)
                foreach (var p in open)
                    if (AsInt(p) is int pos && pos >= 0 && pos < moved.Count) Take(moved[pos]);
        }
        return r;
    }

    // A card that shows itself to act (an open_card preprocess or a deck_self skill) goes out as openMyCards. The receiver
    // holds it as a dummy with no skills until knownList names it, so 若き自由猫 would never buff
    void AddOpenMyCards(Session s, JsonObject body, Dictionary<int, JsonObject>? projected = null)
    {
        var ledger = LedgerFor(s);
        var mirrored = new Dictionary<int, int?>();
        var offBoard = new Dictionary<int, int>();
        AddOpenMyCards(body, ix =>
        {
            if (ledger.TryGetValue(ix, out var known) && known != Placeholder) return known;
            return EngineCardId(s, ix, offBoard);
        }, (ix, id, entry) =>
        {
            NamedOffBoard(s, offBoard, ix, id);
            if (Source(s) is { } source)
            {
                if (mirrored.TryGetValue(ix, out var was)) source.Compare(ix, id, "from", was?.ToString(), RelaySource.Text(entry["from"]));
                if (source.Twin(ix, id) is { } twin)
                {
                    StateFromTwin(s, source, ix, id, entry, twin, played: false, keepsCost: true);
                    return;
                }
            }
            if (ChargeKnown(s, ix) && ChargesAt(s, ix) is var charges && charges > 0) entry["spellboost"] = charges;
            if (!StateHandMods(s, ix, id, entry))
                StateHandBuff(s, ix, id, entry, projected?.GetValueOrDefault(ix), live: LiveStandsIn(s));
        }, l => Console.WriteLine($"[{s.Id}] {l}"), ix =>
        {
            // ApplyDeckMoves and TrackHidden have not taken this message in yet, so both still hold the zone before it
            int? mirror = _deck.GetValueOrDefault(s.Id) is { } deck && deck.Any(d => d.Index == ix) ? 0
                : _hidden.TryGetValue(s.Id, out var h) && h.InHand(ix) ? HandState
                : null;
            if (Source(s)?.ZoneOf(ix) is not int zone) return mirror;
            mirrored[ix] = mirror;
            return zone;
        });
    }

    /// <param name="zone">where the actor's card sat before this message, for a card no move in it names</param>
    public static void AddOpenMyCards(JsonObject body, Func<int, int> resolve, Action<int, int, JsonObject>? state = null,
                                      Action<string>? say = null, Func<int, int?>? zone = null)
    {
        if (body["orderList"] is not JsonArray ol) return;
        var known = body["knownList"] as JsonArray;
        var named = new HashSet<int>();
        if (known is not null)
            foreach (var e in known)
                if (AsInt(e?["cardId"]) is > 0 && AsInt(e?["idx"]) is int have) named.Add(have);
        var latched = IsMutationPlay(body, out _) && PlayEntryAt(body) is null;
        var startedIn = new Dictionary<int, int>();
        foreach (var o in ol)
            if (o is JsonObject mo && mo["move"] is JsonObject mv && (AsInt(mv["isSelf"]) ?? 1) == 1 && AsInt(mv["from"]) is int mf)
                foreach (var ix in ReadIdxList(mv["idx"] ?? mv["idxList"])) startedIn.TryAdd(ix, mf);
        foreach (var o in ol)
        {
            if (o is not JsonObject oo || oo["openMyCards"] is not JsonObject om || om["idx"] is not JsonArray idxs) continue;
            foreach (var n in idxs)
            {
                if (AsInt(n) is not int ix || ix <= 0 || !named.Add(ix)) continue;
                if (latched)
                {
                    say?.Invoke($"NOT NAMED idx={ix} shown from hand: the accelerated card is unnamed too");
                    continue;
                }
                var id = resolve(ix);
                if (id is 0 or Placeholder)
                {
                    say?.Invoke($"NOT NAMED idx={ix} shown from hand: the peer keeps a dummy with no skills");
                    continue;
                }
                // Without from the receiver takes the zone off its own side, and a deck_self skill survives only from the deck
                var entry = new JsonObject { ["idx"] = ix, ["cardId"] = id, ["isSelf"] = 0, ["is_open"] = 1 };
                int? from = startedIn.TryGetValue(ix, out var first) ? first : zone?.Invoke(ix);
                if (from is int f) entry["from"] = f;
                state?.Invoke(ix, id, entry);
                if (known is null) { known = new JsonArray(); body["knownList"] = known; }
                known.Add(entry);
                say?.Invoke($"named idx={ix} ({id}) shown from {Zone(from)}");
            }
        }
    }

    const int FieldState = 20;     // NetworkCardPlaceState.Field
    const int CemeteryState = 30;
    const int BanishState = 40;
    const int RidingState = 70;
    const int UniteState = 90;

    // A card that lands where both players can see it has to be named, or the peer builds the entry off its own dummies and
    // shows a Goblin. None(50), FusionIngredient(60) and BlackHole(999) are undecided, so they are declined and logged
    static bool PublicDestination(int? to) =>
        to is FieldState or CemeteryState or BanishState or RidingState or UniteState;

    void InjectSummonedCardIds(Session s, JsonObject body)
    {
        var ledger = LedgerFor(s);
        var offBoard = new Dictionary<int, int>();
        InjectSummonedCardIds(body, ix =>
        {
            if (ledger.TryGetValue(ix, out var known) && known != Placeholder) return known;
            var fromEngine = EngineCardId(s, ix, offBoard);
            if (fromEngine == 0) return 0;
            Console.WriteLine($"[{s.Id}] engine resolved idx={ix} -> {fromEngine} (ledger had nothing)");
            return fromEngine;
        }, (from, to, idx, why) =>
            Console.WriteLine($"[{s.Id}] NOT NAMED idx={idx} moving {Zone(from)}->{Zone(to)}: {why}. "
                            + "the peer will show whatever its own deck has at that slot"),
            (ix, id, to, entry) => StateHidden(s, ix, id, entry, keepsCost: to is CemeteryState or BanishState),
            (ix, id) => NamedOffBoard(s, offBoard, ix, id),
            Source(s) is { Usable: true } source ? (ix, id, to, row, entry) => StateClientNamed(s, source, ix, id, to, row, entry) : null);
    }

    // A row the client named carries no state, and the receiver rebuilds the card from it after the knownList row
    void StateClientNamed(Session s, RelaySource.Ctx source, int ix, int id, int? to, JsonObject row, JsonObject entry)
    {
        if (source.CardIdOf(ix) != id || source.ZoneOf(ix) is not (0 or HandState) || source.Twin(ix, id) is not { } twin) return;
        StateFromTwin(s, source, ix, id, entry, twin, played: false, keepsCost: to is CemeteryState or BanishState);
        foreach (var (k, v) in entry)
            if (row[k] is { } said && said.ToJsonString() != v?.ToJsonString())
                source.Say($"client row idx={ix} card={id} keeps {k} {RelaySource.Text(said)}, twin {RelaySource.Text(v)}");
    }

    static string Zone(int? z) => z switch
    {
        0 => "deck", 10 => "hand", FieldState => "field", CemeteryState => "cemetery", BanishState => "banish",
        50 => "none", 60 => "fusion", RidingState => "riding", 80 => "reservation", UniteState => "unite",
        999 => "blackhole", null => "(unstated)", _ => z.ToString()!,
    };

    // The sender merges adjacent records whose fields all match, and its gate compares CardId, which is 0 on all of these,
    // so two different cards collapse into one entry. The receiver explodes idxList and copies every other key to each
    // card, so splitting is the exact inverse. randomTargetIdx alone is positional, so each slice keeps its own element.
    // Splice in place, since the receiver runs and dedups deck skills in the order of this list
    public static void InjectSummonedCardIds(JsonObject body, Dictionary<int, int> ledger)
        => InjectSummonedCardIds(body, ix => ledger.TryGetValue(ix, out var c) ? c : 0);

    /// <param name="resolve">idx -> cardId, or 0 when the card cannot be named</param>
    /// <param name="state">writes what a card coming out of its owner's deck or hand picked up there, given where it goes</param>
    /// <param name="restate">the same for a row the client named, given the row. Only keys the row lacks are added</param>
    public static void InjectSummonedCardIds(JsonObject body, Func<int, int> resolve,
                                             Action<int?, int?, int, string>? declined = null,
                                             Action<int, int, int?, JsonObject>? state = null,
                                             Action<int, int>? named = null,
                                             Action<int, int, int?, JsonObject, JsonObject>? restate = null)
    {
        if (body["uList"] is not JsonArray ul) return;
        var playIdx = AsInt(body["playIdx"]);
        var next = new JsonArray();
        var split = false;
        void Report(int? from, int? to, int idx, string why) => declined?.Invoke(from, to, idx, why);
        foreach (var uo in ul)
        {
            var keep = uo?.DeepClone();
            if (uo is JsonObject cu && AsInt(cu["cardId"]) is int given && (AsInt(cu["isSelf"]) ?? 1) == 1)
            {
                var cIdxs = ReadIdxList(cu["idxList"] ?? cu["idx"]).ToList();
                if (restate is null || given <= 0 || AsInt(cu["from"]) is not (0 or HandState) || cIdxs.Count == 0)
                { next.Add(keep); continue; }
                var cTo = AsInt(cu["to"]);
                var cStates = cIdxs.Select(ix =>
                {
                    var st = new JsonObject();
                    restate(ix, given, cTo, cu, st);
                    foreach (var k in st.Select(kv => kv.Key).Where(cu.ContainsKey).ToList()) st.Remove(k);
                    return st;
                }).ToList();
                split |= Emit(cu, cIdxs, cIdxs.Select(_ => given).ToList(), cStates, next);
                continue;
            }
            if (uo is not JsonObject u
                || AsInt(u["cardId"]) is not null
                || (AsInt(u["isSelf"]) ?? 1) != 1)
            { next.Add(keep); continue; }

            var to = AsInt(u["to"]);
            var from = AsInt(u["from"]);
            var why = !PublicDestination(to) ? "that destination is not public"
                    : from is null ? "the actor did not say where it came from"
                    : null;
            if (why is not null)
            {
                if (PublicDestination(to) || to is not (0 or HandState or 80))
                    Report(from, to, ReadIdxList(u["idxList"] ?? u["idx"]).FirstOrDefault(), why);
                next.Add(keep); continue;
            }

            var idxs = ReadIdxList(u["idxList"] ?? u["idx"]).ToList();
            // The played card is InjectKnownCard's. Naming it here too would rebuild it a second time with no cost
            if (from == HandState && to == FieldState && playIdx is int p && idxs.Contains(p)) { next.Add(keep); continue; }
            // once per index, since the resolver may ask the engine
            var ids = idxs.Select(resolve).ToList();
            // all or nothing, the -99 shortage sentinel included
            if (idxs.Count == 0 || ids.Any(c => c == 0))
            {
                Report(from, to, idxs.FirstOrDefault(), "neither the ledger nor the engine could name it");
                next.Add(keep); continue;
            }

            // The receiver rebuilds a uList card from the master after its knownList row, so only this row's stats stick
            var states = idxs.Select((ix, i) =>
            {
                var st = new JsonObject();
                if (from is 0 or HandState) state?.Invoke(ix, ids[i], to, st);
                return st;
            }).ToList();
            for (int i = 0; i < idxs.Count; i++) named?.Invoke(idxs[i], ids[i]);
            split |= Emit(u, idxs, ids, states, next);
        }
        if (split) body["uList"] = next;
    }

    static bool Emit(JsonObject u, List<int> idxs, List<int> ids, List<JsonObject> states, JsonArray next)
    {
        var cardId = ids[0];
        if (ids.All(c => c == cardId) && states.All(st => st.ToJsonString() == states[0].ToJsonString()))
        {
            u["cardId"] = cardId;
            foreach (var (k, v) in states[0]) u[k] = v?.DeepClone();
            next.Add(u.DeepClone());
            return false;
        }

        var rti = u["randomTargetIdx"] as JsonArray;
        for (int i = 0; i < idxs.Count; i++)
        {
            var one = u.DeepClone()!.AsObject();
            one.Remove("idx");
            one.Remove("randomTargetIdx");
            one["idxList"] = new JsonArray(idxs[i]);
            one["cardId"] = ids[i];
            // Past the end the receiver reads -1, which is what a missing key gives too
            if (rti is not null && i < rti.Count && AsInt(rti[i]) is int r) one["randomTargetIdx"] = new JsonArray(r);
            foreach (var (k, v) in states[i]) one[k] = v?.DeepClone();
            next.Add(one);
        }
        return true;
    }

    // The client never emits knownList, the real server injects it. The peer resolves a hand play via GetPlayCard() =
    // knownCardList.First(c => c.Index == playIdx), so without one it NREs and the play is silently dropped
    void InjectKnownCard(Session s, string uri, JsonObject body)
    {
        if (uri != "PlayActions") return;
        var type = body["type"]?.GetValue<int>();
        // The evolver is on the board already, so only the cards its effect moves or targets need an entry
        if (type is Evolution or EvolutionSelect && body["playIdx"]?.GetValue<int>() is int evolver)
        {
            var shown = new JsonArray();
            AddMovedCards(s, body, evolver, shown);
            AddResolvedCards(s, body, evolver, shown);
            if (shown.Count > 0) body["knownList"] = shown;
            return;
        }
        if (type is not (PlayHand or PlayHandSelect or Fusion)) return;
        if (body["playIdx"]?.GetValue<int>() is not int pIdx) return;
        if (!LedgerFor(s).TryGetValue(pIdx, out var cardId))
        {
            // The ledger may miss a card that entered hand mid-match, and declining here drops the whole play on the peer
            var offBoard = new Dictionary<int, int>();
            if ((cardId = EngineCardId(s, pIdx, offBoard)) == 0) return;
            Console.WriteLine($"[{s.Id}] play idx={pIdx}: engine named {cardId} (ledger had nothing)");
            NamedOffBoard(s, offBoard, pIdx, cardId);
        }
        var entry = new JsonObject { ["idx"] = pIdx, ["cardId"] = cardId, ["isSelf"] = 0, ["is_open"] = 1 };
        if (Source(s) is { } source && source.Twin(pIdx, cardId) is { } twin)
            StateFromTwin(s, source, pIdx, cardId, entry, twin, played: true);
        else StatePlayedByHand(s, pIdx, cardId, entry);
        var reveal = new JsonArray { entry };
        AddMovedCards(s, body, pIdx, reveal);
        AddResolvedCards(s, body, pIdx, reveal);
        body["knownList"] = reveal;
    }

    // offBoard collects names read off the live board, for NamedOffBoard to log once they are written
    int EngineCardId(Session s, int ix, Dictionary<int, int> offBoard)
    {
        if (Source(s)?.CardIdOf(ix) is int snap && snap != 0) return snap;
        if (Needed(s, $"cardId idx={ix}", out var ms) is not { } bd || !bd.TryCardIdOf(true, ix, out var e, ms)) return 0;
        offBoard[ix] = e;
        return e;
    }

    void NamedOffBoard(Session s, Dictionary<int, int> offBoard, int ix, int cardId)
    {
        if (offBoard.TryGetValue(ix, out var e) && e == cardId) OffTwinGave(s, $"cardId idx={ix}: {e}");
    }

    void StatePlayedByHand(Session s, int pIdx, int cardId, JsonObject entry)
    {
        // State the actor's post-modifier Cost, but not the fixed-use/accelerate price: the receive check gates
        // accelerate on CalcFixedUseCost >= Cost, so pinning that would reject every accelerate play
        int? relayCost = TryFinalCost(s, pIdx, cardId, out var finalCost) ? finalCost : null;
        int? folded = relayCost is null && TryFoldCost(s, pIdx, cardId, out var fold) ? fold : null;
        if (TryEngineCostAdvice(s, pIdx, cardId, relayCost, out var advised)) relayCost = advised;
        else
            Board(s)?.CompareCost(true, pIdx, relayCost ?? folded,
                l => Console.WriteLine($"[{s.Id}] {l} (card {cardId})"));
        // An absent cost is not "no opinion": ReplaceReceivedCard only adds a CostSetModifier when one is stated, so the
        // peer bills the printed cost, drains the actor's Pp and starts refusing plays
        if (relayCost is null && Project(s, pIdx, cardId) is int projected) relayCost = projected;
        // It misses the card's own change in hand, but the printed price the peer bills on silence is further off
        if (relayCost is null && folded is int wire)
        {
            Console.WriteLine($"[{s.Id}] cost idx={pIdx} card={cardId}: {wire} off the wire alone, its own change in hand is not in it");
            relayCost = wire;
        }
        if (relayCost is int c) entry["cost"] = c;
        else if (_cardCosts.TryGetValue(cardId, out var known) && known.BaseCost > 0)
            Console.WriteLine($"[{s.Id}] cost idx={pIdx} card={cardId}: NOT STATED{UnpricedNote(s, pIdx)}, the peer will charge {known.BaseCost}");
        if (!StateHandMods(s, pIdx, cardId, entry)) StateHandBuff(s, pIdx, cardId, entry);
        StateSelfAttach(s, pIdx, cardId, entry);
        // The peer rebuilds the card from cardId at charge 0, and every skill reading the count then differs between the two
        if (ChargeKnown(s, pIdx) && ChargesAt(s, pIdx) is var charges && charges > 0)
            entry["spellboost"] = charges;
    }

    // keepsCost is for a card that ends up where the receiver keeps its price: hand, deck, cemetery, banish
    void StateFromTwin(Session s, RelaySource.Ctx source, int ix, int cardId, JsonObject entry, JsonObject twin, bool played,
                       bool keepsCost = false)
    {
        CardCost? cc = _cardCosts.TryGetValue(cardId, out var known) ? known : null;
        var kept = !played && keepsCost ? KeptCost(s, source, ix, cardId, twin, cc) : null;
        var withCost = played || kept is not null;
        var hand = HandOnlyState(s, ix, cardId, withCost);
        var (fromHand, spoke) = RelaySource.State(entry, twin, cc, withCost);
        // The hand path holds the price as it is now, so the lasting one is not compared with it
        if (kept is int lasting && lasting != AsInt(twin["cost"]))
        {
            entry["cost"] = lasting;
            spoke.Remove("cost");
        }
        foreach (var k in fromHand)
            if (hand[k] is { } v)
            {
                entry[k] = v.DeepClone();
                source.Say($"hand stands in idx={ix} card={cardId} key={k}: {RelaySource.Text(v)}");
            }
        if (played && fromHand.Contains("attachTarget") && cc is { HandSelfAttach: true } && AppendAttach(entry, twin) is { } added)
            source.Say($"self attach idx={ix} card={cardId}: {added} off the engine's board");
        // only logged, since a right price can fall outside the window
        if (played && AsInt(entry["cost"]) is int price && !InCostWindow(s, ix, cardId, price))
            source.Say($"cost idx={ix} card={cardId}: {price} off the twin is outside window");
        source.CompareEntry(ix, cardId, hand, entry, spoke, RelaySource.Text(twin["attachKinds"]));
        if (AsInt(twin["chantCount"]) is int chant && AsInt(twin["chantBase"]) is int printed && chant != printed)
            source.Say($"twin-only setChantCount idx={ix} card={cardId}: {chant}, printed {printed}");
    }

    // A price on a card named for anything but its play could show what a hidden source did to it, so it goes only where the
    // wire vouches for it. The receiver pins it and would keep it past a change that ends later (想像の具現化's cost 0 until
    // end of turn), so it is the price once those are gone
    int? KeptCost(Session s, RelaySource.Ctx source, int ix, int cardId, JsonObject twin, CardCost? cc)
    {
        if (cc is not { } k || AsInt(twin["cost"]) is not int c || c < 0) return null;
        var lasting = AsInt(twin["costLasting"]) ?? c;
        if (c == k.BaseCost && lasting == c) return null;
        var wire = HandCost(s, ix, cardId);
        if (wire != c)
        {
            source.Say($"cost idx={ix} card={cardId}: twin {c}, printed {k.BaseCost}, wire {wire?.ToString() ?? "-"}: not stated");
            return null;
        }
        if (lasting == c) return c;
        int? stated = lasting < 0 || lasting == k.BaseCost ? null : lasting;
        source.Say($"cost idx={ix} card={cardId}: twin {c}, printed {k.BaseCost}, lasting {(lasting < 0 ? "?" : lasting)}: "
                   + (stated is int v ? $"stated {v}" : "not stated"));
        if (lasting >= 0) TallyFor(s)?.NoteLasting(s.Id, ix, lasting, c);
        return stated;
    }

    JsonObject HandOnlyState(Session s, int idx, int cardId, bool withCost)
    {
        var h = new JsonObject();
        if (withCost && HandCost(s, idx, cardId) is int c) h["cost"] = c;
        if (ChargeKnown(s, idx) && ChargesAt(s, idx) is var charges && charges > 0) h["spellboost"] = charges;
        StateHandMods(s, idx, cardId, h, quiet: true);
        return h;
    }

    // the printed price when nothing touched the card, since that is what silence bills
    int? HandCost(Session s, int idx, int cardId)
    {
        if (TryFinalCost(s, idx, cardId, out var c) || TryFoldCost(s, idx, cardId, out c)) return c;
        if (!_cardCosts.TryGetValue(cardId, out var cc) || cc.HandSelfCostChange || IsUnpriced(s, idx)) return null;
        if (ChargesAt(s, idx) > 0 && cc.SpellboostStep == CardCostMap.UnreadableStep) return null;
        return StateAt(s, idx)?.Cost is { Count: > 0 } ? null : cc.BaseCost;
    }

    // A token minted mid-match has no deck slot, and the actor only names it in orderList, which no client reads:
    // {"add":{"idx":[41],"card":{"cardId":N}}}. Learn it before every naming pass
    void LearnAddedCards(Session s, JsonObject body)
    {
        if (body["orderList"] is not JsonArray ol) return;
        foreach (var o in ol)
        {
            if (o is not JsonObject oo || oo["add"] is not JsonObject add) continue;
            if ((AsInt(add["isSelf"]) ?? 1) != 1) continue;
            if (AsInt(add["card"]?["cardId"]) is not int cardId || cardId <= 0) continue;
            foreach (var ix in ReadIdxList(add["idx"] ?? add["idxList"]))
            {
                CopiedFor(s).Remove(ix);
                var ledger = LedgerFor(s);
                if (ledger.TryGetValue(ix, out var had) && had == cardId) continue;
                ledger[ix] = cardId;
                Console.WriteLine($"[{s.Id}] learned idx={ix} is {cardId} from its add record");
            }
        }
    }

    // Names every actor-side index this message makes the peer look up. Going by destination is not enough: a fusion consumes
    // its ingredients into FusionIngredient(60) and emits no move at all. Left unnamed, the peer reads a placeholder's
    // properties instead: the fusion of 119241030 wants {tribe=lord}, a placeholder is TribeType.ALL, so IsFusionable is
    // false there. OperateReceiveChecker has no FUSION case, so the two boards drift apart without a complaint
    void AddResolvedCards(Session s, JsonObject body, int playIdx, JsonArray known)
    {
        var named = new HashSet<int> { playIdx };
        foreach (var e in known) if (AsInt(e?["idx"]) is int have) named.Add(have);

        var want = new List<int>();
        // isSelf is sender-relative, so 1 is the actor's own card, which the peer holds as a placeholder
        if (body["oppoTargetList"] is JsonArray tl)
            foreach (var t in tl)
                if (t is JsonObject to && (AsInt(to["isSelf"]) ?? 0) == 1 && AsInt(to["targetIdx"]) is int i) want.Add(i);
        if (body["orderList"] is JsonArray ol)
            foreach (var o in ol)
                if (o is JsonObject oo && oo["fusion"] is JsonObject fu && (AsInt(fu["isSelf"]) ?? 1) == 1)
                    want.AddRange(ReadIdxList(fu["ingredients"]));

        var offBoard = new Dictionary<int, int>();
        foreach (var ix in want)
        {
            if (!named.Add(ix)) continue;
            var id = LedgerFor(s).TryGetValue(ix, out var c) ? c : EngineCardId(s, ix, offBoard);
            if (id == Placeholder) id = 0;
            if (id == 0)
            {
                Console.WriteLine($"[{s.Id}] NOT NAMED idx={ix}, which play {playIdx} makes the peer resolve: "
                                + "it will look the index up against its own placeholders and may take a different branch");
                continue;
            }
            Console.WriteLine($"[{s.Id}] named idx={ix} ({id}) for the peer to resolve against, alongside play {playIdx}");
            NamedOffBoard(s, offBoard, ix, id);
            var entry = new JsonObject { ["idx"] = ix, ["cardId"] = id, ["isSelf"] = 0, ["is_open"] = 1 };
            StateResolved(s, ix, id, entry);
            known.Add(entry);
        }
    }

    // The receiver rebuilds a named card from the master, so a bare name drops its charges, price and buffs
    void StateResolved(Session s, int ix, int id, JsonObject entry)
    {
        if (Source(s) is not { } source) return;
        // A target on the board is looked up there and never rebuilt
        var zone = source.ZoneOf(ix)
                   ?? (_deck.GetValueOrDefault(s.Id) is { } deck && deck.Any(d => d.Index == ix) ? 0
                       : _hidden.TryGetValue(s.Id, out var h) && h.InHand(ix) ? HandState : null);
        if (zone is not (0 or HandState)) return;
        if (source.Twin(ix, id) is { } twin)
        {
            StateFromTwin(s, source, ix, id, entry, twin, played: false, keepsCost: true);
            return;
        }
        if (ChargeKnown(s, ix) && ChargesAt(s, ix) is var charges && charges > 0) entry["spellboost"] = charges;
        StateHandMods(s, ix, id, entry);
    }

    // A play can also move another card somewhere public (葬送 entombs a follower from hand). The moves ride orderList, which
    // no client reads, so knownList is the only channel that can name it
    void AddMovedCards(Session s, JsonObject body, int playIdx, JsonArray known)
    {
        if (body["orderList"] is not JsonArray orders) return;
        var named = new HashSet<int> { playIdx };
        var offBoard = new Dictionary<int, int>();
        foreach (var o in orders)
        {
            if (o is not JsonObject oo || oo["move"] is not JsonObject mv) continue;
            if ((AsInt(mv["isSelf"]) ?? 1) != 1) continue;
            var to = AsInt(mv["to"]);
            var from = AsInt(mv["from"]);
            if (!PublicDestination(to)) continue;
            foreach (var ix in ReadIdxList(mv["idx"] ?? mv["idxList"]))
            {
                if (!named.Add(ix)) continue;
                var id = LedgerFor(s).TryGetValue(ix, out var c) ? c : EngineCardId(s, ix, offBoard);
                // The filler is the card the peer would show anyway, so stating it only hides that the name is unknown
                if (id == Placeholder) id = 0;
                if (id == 0)
                {
                    Console.WriteLine($"[{s.Id}] NOT NAMED idx={ix} moving {Zone(from)}->{Zone(to)} alongside play {playIdx}: "
                                    + "neither the ledger nor the engine could name it. the peer will show a placeholder");
                    continue;
                }
                Console.WriteLine($"[{s.Id}] named idx={ix} ({id}) moving {Zone(from)}->{Zone(to)} alongside play {playIdx}");
                NamedOffBoard(s, offBoard, ix, id);
                // from is stated and "to" is not, for the same reasons as in AddOpenMyCards and AddOpenedCards
                var entry = new JsonObject { ["idx"] = ix, ["cardId"] = id, ["isSelf"] = 0, ["is_open"] = 1 };
                if (from is int f) entry["from"] = f;
                if (from is 0 or HandState) StateHidden(s, ix, id, entry, keepsCost: to is CemeteryState or BanishState);
                known.Add(entry);
            }
        }
    }

    // no engine fallback: the uList pass runs after the twin played the message, so its board already has this play's buffs
    void StateHidden(Session s, int idx, int cardId, JsonObject entry, bool keepsCost = false)
    {
        if (Source(s) is { } source && source.Twin(idx, cardId) is { } twin)
        {
            StateFromTwin(s, source, idx, cardId, entry, twin, played: false, keepsCost);
            return;
        }
        if (ChargeKnown(s, idx) && ChargesAt(s, idx) is var charges && charges > 0) entry["spellboost"] = charges;
        StateHandMods(s, idx, cardId, entry);
    }

    // The receiver re-simulates against dummies, so its StableRandom cursor lands short of the actor's. spin is how far, and
    // OperateReceive burns exactly that many draws.
    // It is off because a wrong count wrecks the hand it should line up, and only legacy boards were measured sending it
    static readonly bool SpinEnabled = Environment.GetEnvironmentVariable("OPENVERSE_SPIN") == "1";

    void InjectSpin(Session s, JsonObject body)
    {
        if (Engine.ShadowBridge.Role < Engine.ShadowBridge.EngineRole.AnswerBlanks) return;
        if (body.ContainsKey("spin")) return;
        if (AskPair(s) is not {} sp || !sp.TrySpin(IsShadowPlayer(s), out var spin) || spin <= 0) return;
        if (!SpinEnabled)
        {
            Console.WriteLine($"[{s.Id}] spin={spin} withheld{(spin > 6 ? " (and this one is far too big to be a real lag)" : "")}");
            return;
        }
        body["spin"] = spin;
        Console.WriteLine($"[{s.Id}] spin={spin} (the receiver is that many draws behind)");
        OffTwinGave(s, $"spin {spin}");
    }

    // the price off the actor's own board. NetworkSkill_cost_change.IsSend is false for a change whose owner card is in hand,
    // so a discount that came from another card is invisible to every other route
    int? Project(Session s, int idx, int cardId)
    {
        if (Engine.ShadowBridge.Role < Engine.ShadowBridge.EngineRole.AdviseCost) return null;
        if (Needed(s, $"cost idx={idx}", out var ms) is not {} pj || !pj.TryProject(true, idx, out var e, ms)) return null;
        if (e["cardId"]?.GetValue<int>() != cardId) return null;   // A different card there means the board drifted
        if (e["cost"]?.GetValue<int>() is not int cost || !InCostWindow(s, idx, cardId, cost)) return null;
        Console.WriteLine($"[{s.Id}] cost idx={idx} card={cardId}: projected {cost} off the engine's board");
        OffTwinGave(s, $"cost idx={idx} card={cardId}: {cost}");
        return cost;
    }

    // false when no stat was stated, so the engine can still try one
    bool StateHandMods(Session s, int idx, int cardId, JsonObject entry, bool quiet = false)
    {
        var m = _hidden.TryGetValue(s.Id, out var hidden) ? hidden.At(idx) : null;
        var evenAtk = _cardCosts.TryGetValue(cardId, out var cc) && cc.EvenChargeAtk > 0 && ChargeKnown(s, idx)
            ? ChargesAt(s, idx) / 2 * cc.EvenChargeAtk : 0;
        if (m is null && evenAtk == 0) return false;
        var said = new List<string>();
        void Put(string key, int value) { entry[key] = value; said.Add($"{key} {value}"); }
        if (m is not null)
        {
            if (m.UnionBurst > 0) Put("unionburst", m.UnionBurst);
            if (m.Skybound > 0) Put("skyboundArt", m.Skybound);
            if (m.SetAtk is int sa) Put("setAtk", sa);
            if (m.SetLife is int sl) Put("setLife", sl);
            if (m.AddLife != 0) Put("addLife", m.AddLife);
            if (m.Attach.Count > 0) { entry["attachTarget"] = string.Join(",", m.Attach); said.Add($"attachTarget {entry["attachTarget"]}"); }
            // The receiver applies it as a CHANGE on the rebuilt card, so state the whole list
            if (m.Tribe.Count > 0 && _cardCosts.TryGetValue(cardId, out var printed))
            {
                entry["tribe"] = string.Join(",", m.TribesOver(printed.Tribes));
                said.Add($"tribe {entry["tribe"]}");
            }
            if (m.Clan.Count > 0) Put("clan", m.Clan[^1].Id);
        }
        if ((m?.AddAtk ?? 0) + evenAtk is var atk && atk != 0) Put("addAtk", atk);
        if (!quiet) Console.WriteLine($"[{s.Id}] hand state idx={idx} card={cardId}: {string.Join(", ", said)}");
        return entry.ContainsKey("addAtk") || entry.ContainsKey("addLife") || entry.ContainsKey("setAtk") || entry.ContainsKey("setLife");
    }

    // A buff a card gives itself in hand never hits the wire. ReplaceReceivedCard adds these as OffenseAdd/LifeAdd on the
    // printed stats, so state the gap against the master and not the total
    void StateHandBuff(Session s, int idx, int cardId, JsonObject entry, JsonObject? projected = null, bool live = true)
    {
        if (Engine.ShadowBridge.Role < Engine.ShadowBridge.EngineRole.AdviseCost) return;
        if (!_cardCosts.TryGetValue(cardId, out var cc) || cc.BaseAtk < 0 || cc.BaseLife < 0) return;
        JsonObject? e = projected;
        if (e is null && (!live || AskPair(s) is not {} pair || !pair.TryProject(IsShadowPlayer(s), idx, out e))) return;
        if (e["cardId"]?.GetValue<int>() != cardId) return;
        var atk = (e["atk"]?.GetValue<int>() - cc.BaseAtk) ?? 0;
        var life = (e["life"]?.GetValue<int>() - cc.BaseLife) ?? 0;
        // Zero life in hand is the board disagreeing with the master, not a buff
        if ((atk == 0 && life == 0) || cc.BaseLife + life <= 0) return;
        if (atk != 0) entry["addAtk"] = atk;
        if (life != 0) entry["addLife"] = life;
        Console.WriteLine($"[{s.Id}] hand buff idx={idx} card={cardId}: atk {atk:+0;-0;0}, life {life:+0;-0;0}");
        OffTwinGave(s, $"hand buff idx={idx} card={cardId}: atk {atk:+0;-0;0}, life {life:+0;-0;0}");
    }

    // 実りの参謀・ムニャール gives itself its fanfares in hand at turn end, and only the actor's board knows which ones
    void StateSelfAttach(Session s, int idx, int cardId, JsonObject entry)
    {
        if (Engine.ShadowBridge.Role < Engine.ShadowBridge.EngineRole.AdviseCost) return;
        if (!_cardCosts.TryGetValue(cardId, out var cc) || !cc.HandSelfAttach) return;
        if (AskPair(s) is not {} pair || !pair.TryProject(IsShadowPlayer(s), idx, out var e) || e["cardId"]?.GetValue<int>() != cardId)
        {
            Console.WriteLine($"[{s.Id}] self attach idx={idx} card={cardId}: NOT STATED, the engine could not answer for it");
            return;
        }
        if (AppendAttach(entry, e) is { } added)
        {
            Console.WriteLine($"[{s.Id}] self attach idx={idx} card={cardId}: {added} off the engine's board");
            OffTwinGave(s, $"self attach idx={idx} card={cardId}: {added}");
        }
    }

    // The receiver attaches in list order, so these go after what the wire gave
    public static string? AppendAttach(JsonObject entry, JsonObject projected)
    {
        if (projected["attach"] is not JsonValue pv || !pv.TryGetValue<string>(out var attach) || attach.Length == 0) return null;
        var had = entry["attachTarget"] is JsonValue wv && wv.TryGetValue<string>(out var wire) && wire.Length > 0
            ? wire.Split(',').ToList() : new List<string>();
        var spare = new List<string>(had);
        var added = attach.Split(',').Where(code => !spare.Remove(code)).ToList();
        if (added.Count == 0) return null;
        entry["attachTarget"] = string.Join(",", had.Concat(added));
        return string.Join(",", added);
    }

    // Running out of turn time forces the turn closed mid-action, and the client only uploads its timer trace when
    // some other error fires, so a play that landed on the buzzer leaves no trace of having been one
    readonly ConcurrentDictionary<string, DateTime> _turnOpened = new();

    void NoteTurnClock(Session s, string uri)
    {
        if (uri == "TurnStart") { _turnOpened[s.Id] = DateTime.UtcNow; return; }
        if (!_turnOpened.TryGetValue(s.Id, out var opened)) return;
        var into = (DateTime.UtcNow - opened).TotalSeconds;
        if (uri is "PlayActions" or "TurnEndActions" or "TurnEnd" && into >= 60)
            Console.WriteLine($"[{s.Id}] {uri} at {into:F1}s into the turn{(into >= 85 ? " - ON THE BUZZER" : "")}");
    }

    // The actor asks a condition question on the wire and never answers it. The peer's CheckCondition discards its own
    // reading and returns the (absent) injected value, so the skill silently does not fire.
    // The actor only registers the question once the skill has passed its conditions, so a yes/no question always means yes.
    // Without a twin the engine's board is still before the play, so a count over cards the same play made comes out short
    static readonly HashSet<string> YesNoChecks =
        new() { "count_check", "count_compare", "add_deck_count_check", "check_highlander", "moved_to_hand_count" };

    void InjectConditionAnswers(Session s, string uri, JsonObject body)
    {
        if (body["orderList"] is not JsonArray ol) return;
        if (Engine.ShadowBridge.Role >= Engine.ShadowBridge.EngineRole.AnswerBlanks && Source(s) is { Usable: true } source)
        {
            InjectTwinConditionAnswers(s, uri, body, ol, source);
            return;
        }

        var useful = new List<JsonNode?>();
        var numbers = new JsonArray();
        foreach (var el in ol)
        {
            if (el is not JsonObject eo || eo["skillConditionCheck"] is not JsonObject sc) continue;
            var type = AsStr(sc["type"]) ?? "";
            int? value = YesNoChecks.Contains(type) ? 1 : CountTaggedCards(s, ol, sc) ?? MaxDiscardedCost(body, sc);
            if (value is not int v) { numbers.Add(sc.DeepClone()); continue; }
            var row = RelaySource.Row(sc);
            row[YesNoChecks.Contains(type) ? "activate" : type] = v;
            useful.Add(row);
        }
        if (useful.Count == 0 && numbers.Count == 0) return;
        var said = useful.Count > 0 ? $"relay answered {useful.Count}: {string.Join(" ", useful.Select(r => r!.ToJsonString()))}" : "";

        // An unanswered question behind a PP delta leaves the peer a point low, and it refuses plays a card or two later
        var movesPp = ol.OfType<JsonObject>().Any(e => e["playerParam"] is JsonObject p
                                                    && (p.ContainsKey("addPP") || p.ContainsKey("maxPP")));
        var tail = movesPp ? " [this play moves PP]" : "";

        var pIdx = AsInt(body["playIdx"]) ?? -1;
        var muted = 0;
        if (numbers.Count > 0)
        {
            if (Engine.ShadowBridge.Role < Engine.ShadowBridge.EngineRole.AnswerBlanks)
                Console.WriteLine($"[{s.Id}] {uri}: {numbers.Count} counted skill conditions UNANSWERED, engine is {Engine.ShadowBridge.Role}{tail}");
            else if (Needed(s, $"{numbers.Count} counted conditions (idx {pIdx})", out var ms) is not {} bd2
                     || !bd2.TryConditionAnswers(true, pIdx, numbers, out var answers, ms))
                Console.WriteLine($"[{s.Id}] {uri}: engine answered NONE of {numbers.Count} counted skill conditions (idx {pIdx}){tail}");
            else
            {
                // The peer reads no answer as "do not activate", so sending it only adds a cardId-less entry
                var kept = answers.Where(a => AsInt(a?["activate"]) != 0).ToList();
                muted = answers.Count - kept.Count;
                useful.AddRange(kept);
                if (kept.Count > 0) OffTwinGave(s, $"{kept.Count} condition answers (idx {pIdx})");
                said += (said.Length > 0 ? ", " : "") + $"engine answered {answers.Count} of {numbers.Count} counted ones";
            }
        }
        if (useful.Count == 0) return;

        var list = body["knownList"] as JsonArray;
        if (list is null) { list = new JsonArray(); body["knownList"] = list; }
        // Each answer is its own entry: folded into the card-state entry, the activate/count key would reroute that
        // entry out of knownCardList and the cardId/cost it carries would be lost
        foreach (var a in useful) list.Add(a!.DeepClone());

        var mutedNote = muted > 0 ? $", {muted} said do-not-activate and were left out" : "";
        Console.WriteLine($"[{s.Id}] {uri}: {said} (idx {pIdx}){mutedNote}{tail}");
    }

    // Rows keep the order of the questions, since the receiver tells two slots of one skill apart by it
    void InjectTwinConditionAnswers(Session s, string uri, JsonObject body, JsonArray ol, RelaySource.Ctx source)
    {
        var specs = new List<(JsonObject Spec, string Type)>();
        foreach (var el in ol)
            if (el is JsonObject eo && eo["skillConditionCheck"] is JsonObject sc) specs.Add((sc, AsStr(sc["type"]) ?? ""));
        if (specs.Count == 0) return;
        var pIdx = AsInt(body["playIdx"]) ?? -1;
        var asked = specs.Where(x => !YesNoChecks.Contains(x.Type)).Select(x => (JsonNode?)x.Spec.DeepClone()).ToArray();
        JsonArray? answers = null;
        if (asked.Length > 0 && Board(s) is { } bd && bd.TryConditionAnswers(true, pIdx, new JsonArray(asked), out var a, fromTwin: true))
            answers = a;
        var ledger = LedgerFor(s);
        var rows = RelaySource.Answers(specs, answers, sc => CountTaggedCards(s, ol, sc) ?? MaxDiscardedCost(body, sc), source, pIdx,
                                       ix => ledger.GetValueOrDefault(ix), YesNoChecks, out var t);

        var movesPp = ol.OfType<JsonObject>().Any(e => e["playerParam"] is JsonObject p
                                                    && (p.ContainsKey("addPP") || p.ContainsKey("maxPP")));
        var tail = movesPp ? " [this play moves PP]" : "";
        if (t.Unanswered > 0)
            Console.WriteLine($"[{s.Id}] {uri}: {t.Unanswered} counted skill conditions UNANSWERED{(answers is null && asked.Length > 0 ? ", the twin answered none" : "")} (idx {pIdx}){tail}");
        if (rows.Count == 0) return;
        var list = body["knownList"] as JsonArray;
        if (list is null) { list = new JsonArray(); body["knownList"] = list; }
        foreach (var r in rows) list.Add(r.DeepClone());
        var mutedNote = t.Muted > 0 ? $", {t.Muted} said do-not-activate and were left out" : "";
        Console.WriteLine($"[{s.Id}] {uri}: twin answered {t.Twin}, relay counted {t.Hand}, yes/no {t.YesNo}: " +
                          $"{string.Join(" ", rows.Select(r => r.ToJsonString()))} (idx {pIdx}){mutedNote}{tail}");
    }

    // a count over the cards the skill moved. The sender tags their moves with the question's skillTarget
    // (SettingStateChangeCardToSkillTarget). null for anything this can't read, which leaves it to the engine
    int? CountTaggedCards(Session s, JsonArray ol, JsonObject spec)
    {
        if (AsStr(spec["type"]) is not ("count" or "callCount")) return null;
        if (spec["target"] is not JsonArray { Count: 1 } tg || tg[0] is not JsonObject t) return null;
        if (t.Any(kv => kv.Key is not ("charType" or "tribe" or "clan" or "skillTarget"))) return null;
        if ((AsStr(t["skillTarget"]) ?? AsInt(t["skillTarget"])?.ToString()) is not { } tag) return null;
        if (IdFilter(t, "charType") is not { } kinds || IdFilter(t, "clan") is not { } clans) return null;
        // clan=self and its kin come out as ClanType.NONE (10), which names no card
        if (clans.In.Concat(clans.Out).Any(c => c is < 0 or > 8)) return null;
        if (IdFilter(t, "tribe") is not { } wanted) return null;
        var tagged = new Dictionary<int, int?>();
        foreach (var el in ol)
            if (el is JsonObject eo && eo["move"] is JsonObject mv && (AsInt(mv["isSelf"]) ?? 1) == 1
                && mv["skillTarget"] is JsonArray st && st.Any(x => (AsStr(x) ?? AsInt(x)?.ToString()) == tag))
                foreach (var ix in ReadIdxList(mv["idx"])) tagged.TryAdd(ix, AsInt(mv["from"]));
        // Nothing tagged is also what a skill that moved nothing looks like, so it proves no count
        if (tagged.Count == 0) return null;
        var n = 0;
        foreach (var (ix, from) in tagged)
        {
            if (!LedgerFor(s).TryGetValue(ix, out var id) || id == Placeholder || !_cardCosts.TryGetValue(id, out var cc)) return null;
            if (!Admits(kinds, cc.CharType)) continue;
            if (t.ContainsKey("clan") && cc.Clan < 0) return null;
            // TrackHidden has not taken this message in yet, so this is still the state from hand or deck
            var hidden = from is 0 or HandState ? StateAt(s, ix) : null;
            if (!Admits(clans, hidden is { Clan.Count: > 0 } hc ? hc.Clan[^1].Id : cc.Clan)) continue;
            IReadOnlyCollection<int> tribes = hidden is { Tribe.Count: > 0 } ht ? ht.TribesOver(cc.Tribes) : cc.Tribes ?? Array.Empty<int>();
            if ((wanted.In.Count > 0 && !tribes.Any(wanted.In.Contains)) || tribes.Any(wanted.Out.Contains)) continue;
            n++;
        }
        return n;
    }

    // 無私の貴族's +X/+X by the base cost of what it discarded. It reads only names this message shows the peer, so nothing leaks
    int? MaxDiscardedCost(JsonObject body, JsonObject spec)
    {
        if (AsStr(spec["type"]) is not "param") return null;
        if (spec["condition"] is not JsonObject { Count: 1 } cond || AsStr(cond["baseCost"]) is not "max") return null;
        if (spec["target"] is not JsonArray { Count: 1 } tg || tg[0] is not JsonObject { Count: 2 } t) return null;
        if (AsInt(t["state"]) is not CemeteryState || t["idx"] is not JsonArray { Count: > 0 } asked) return null;
        int? max = null;
        foreach (var n in asked)
        {
            if (AsInt(n) is not int ix) return null;
            var shown = (body["knownList"] as JsonArray)?.OfType<JsonObject>()
                .FirstOrDefault(e => AsInt(e["idx"]) == ix && AsInt(e["isSelf"]) == 0 && e.ContainsKey("cardId"));
            if (shown is null || AsInt(shown["cardId"]) is not int id || !_cardCosts.TryGetValue(id, out var cc)) return null;
            max = Math.Max(max ?? 0, cc.BaseCost);
        }
        return max;
    }

    // The sender writes a negated id as "ne<N>" (RegisterFromOptionValue), so spell_and_field is ["ne1"]
    static (HashSet<int> In, HashSet<int> Out)? IdFilter(JsonObject t, string key)
    {
        var f = (In: new HashSet<int>(), Out: new HashSet<int>());
        if (!t.TryGetPropertyValue(key, out var node)) return f;
        var els = node is JsonArray a ? a.ToList() : new List<JsonNode?> { node };
        if (els.Count == 0) return null;
        foreach (var e in els)
        {
            if (AsInt(e) is int i) { f.In.Add(i); continue; }
            if (AsStr(e) is not { } sx) return null;
            var not = sx.StartsWith("ne");
            if (!int.TryParse(not ? sx[2..] : sx, out var id)) return null;
            (not ? f.Out : f.In).Add(id);
        }
        return f;
    }

    static bool Admits((HashSet<int> In, HashSet<int> Out) f, int v) => (f.In.Count == 0 || f.In.Contains(v)) && !f.Out.Contains(v);

    HiddenCards Hidden(Session s) => _hidden.TryGetValue(s.Id, out var h) ? h : _hidden[s.Id] = new HiddenCards(OpeningHandIdx(s));

    CardState? StateAt(Session s, int idx) => _hidden.TryGetValue(s.Id, out var h) ? h.Peek(idx) : null;

    int ChargesAt(Session s, int idx) => StateAt(s, idx)?.Charges ?? 0;

    // opcode char plus a value, e.g. "a3" / "s2" / "d2"
    static (char Op, int Val)? ParseDelta(string? v) => v is { Length: > 1 } && int.TryParse(v[1..], out var n) ? (v[0], n) : null;

    void GoCostBlind(Session s, string why)
    {
        if (_costBlind.TryAdd(s.Id, 0)) Console.WriteLine($"[{s.Id}] cost: blind for the rest of the match ({why})");
    }

    bool IsUnpriced(Session s, int idx) => _costBlind.ContainsKey(s.Id) || StateAt(s, idx) is { Unpriced.Count: > 0 };

    bool ChargeKnown(Session s, int idx) => !_costBlind.ContainsKey(s.Id) && StateAt(s, idx) is not { ChargesUnknown: true };

    string UnpricedNote(Session s, int idx) =>
        _costBlind.ContainsKey(s.Id) ? " (relay blind)"
        : StateAt(s, idx) is { Unpriced.Count: > 0 } st ? $" (unpriced: {string.Join(", ", st.Unpriced.Distinct())})"
        : "";

    const string UnknownOpcode = "unknown opcode";

    // in orderList order: a card drawn after an evolution was not in hand for it, and an alter after a move hits the new card
    void TrackHidden(Session s, JsonObject body)
    {
        if (body["orderList"] is not JsonArray ol) return;
        var peer = _sessions.Peer(s);
        // The deck mirror is still before this message, but a later alter in it has seen the earlier moves
        var moved = new List<(Session Owner, int From, int To, int Idx)>();
        foreach (var el in ol)
        {
            if (el is not JsonObject eo) continue;
            foreach (var (k, v) in eo)
            {
                if (v is not JsonObject e) continue;
                var mine = (AsInt(e["isSelf"]) ?? 1) == 1;
                if ((mine ? s : peer) is not { } owner) continue;
                switch (k)
                {
                    case "move":
                        foreach (var ix in ReadIdxList(e["idx"] ?? e["idxList"]))
                        {
                            int from = AsInt(e["from"]) ?? -1, to = AsInt(e["to"]) ?? -1;
                            moved.Add((owner, from, to, ix));
                            Hidden(owner).Move(ix, from, to);
                        }
                        break;
                    // Every count skill asks for turn=self, and the sender's message is its own turn
                    case "evolution" when mine:
                        Hidden(s).Evolved(ReadIdxList(e["idx"]).Count(), ix =>
                            LedgerFor(s).TryGetValue(ix, out var id) && _cardCosts.TryGetValue(id, out var cc) ? cc.CountOnEvolve : CountOnEvolve.None);
                        break;
                    case "metamorphose":
                        foreach (var ix in ReadIdxList(e["idx"])) Hidden(owner).Forget(ix);
                        break;
                    case "alter":
                        Price(owner, e, moved);
                        // "gN" is a group and names no card
                        if (AsStr(e["idx"]) is null) Hidden(owner).Alter(ReadIdxList(e["idx"]), e);
                        break;
                }
            }
        }
    }

    void Price(Session owner, JsonObject e, List<(Session Owner, int From, int To, int Idx)> moved)
    {
        var costText = AsStr(e["cost"]);
        var cd = ParseDelta(costText);
        var bd = ParseDelta(AsStr(e["spellboost"]));
        if (cd is null && bd is null) return;
        if (AsStr(e["idx"]) is { } group) { GroupAlter(owner, group, e, cd is null ? null : costText, bd is not null, moved); return; }
        foreach (var ix in ReadIdxList(e["idx"]))
        {
            var st = Hidden(owner).Of(ix);
            if (bd is { } b)
            {
                // "a"+addCount, or "s"+target for diff_charge which raises to N and skips when already there
                var cur = st.Charges;
                var add = b.Op == 's' ? Math.Max(0, b.Val - cur) : b.Val;
                if (add <= 0) continue;
                st.Charges = cur + add;
                if (!LedgerFor(owner).TryGetValue(ix, out var bcid) || !_cardCosts.TryGetValue(bcid, out var bcc))
                { st.Unpriced.Add("charged with no known card"); continue; }
                if (bcc.SpellboostStep > 0) st.Cost.Add(new CostMod(CostOp.Add, -add * bcc.SpellboostStep));
                else if (bcc.OddChargeStep > 0 && ((cur + add + 1) / 2 - (cur + 1) / 2) is var odd && odd > 0)
                    st.Cost.Add(new CostMod(CostOp.Add, -odd * bcc.OddChargeStep));
            }
            if (cd is { } c)
            {
                var op = c.Op switch
                {
                    'a' => CostOp.Add, 's' => CostOp.Set, 'd' => CostOp.HalfUp, 'D' => CostOp.HalfDown,
                    _ => (CostOp?)null,
                };
                if (op is null) { st.Unpriced.Add(UnknownOpcode); continue; }
                var mod = new CostMod(op.Value, c.Val);
                if (AsStr(e["type"]) == "del") st.Cost.Remove(mod);
                else
                {
                    // CostSetModifier clears everything non-resident ahead of it, and residency never reaches the wire, so a
                    // replayed set is treated as clearing. An unreadable opcode may be resident, so it stays
                    if (op == CostOp.Set)
                    {
                        st.Cost.Clear();
                        st.Unpriced.RemoveAll(r => r != UnknownOpcode);
                    }
                    st.Cost.Add(mod);
                }
            }
        }
    }

    // A group idx ("gN") is a filter the real server ran against the board, so the relay can't tell which cards it hit.
    // Skill_cost_change applies it once and never to a later draw, so every card outside the deck right now goes unpriced
    // until a set overrides it or a matching del takes it off. "gN" restarts every message, so it can't be the key
    void GroupAlter(Session owner, string group, JsonObject e, string? cost, bool charges,
                    List<(Session Owner, int From, int To, int Idx)> moved)
    {
        if (_deck.GetValueOrDefault(owner.Id) is not { } deck)
        {
            GoCostBlind(owner, $"group idx {group} before the deck mirror exists");
            return;
        }
        var key = $"group {AsStr(e["attachTarget"]) ?? AsInt(e["attachTarget"])?.ToString() ?? "?"}/{cost ?? "-"}";
        var hidden = Hidden(owner);
        var isDel = AsStr(e["type"]) == "del";
        var op = cost?[0];
        // A group set also cleared modifiers the relay still holds, so its del can't make those cards priceable again
        if (isDel && op == 's' && hidden.States.Any(st => st.Unpriced.Contains(key))) return;
        if (isDel && op is 'a' or 'd' or 'D')
        {
            var cleared = 0;
            foreach (var st in hidden.States) if (st.Unpriced.Remove(key)) cleared++;
            if (cleared > 0)
            {
                Console.WriteLine($"[{owner.Id}] cost: {key} taken off {cleared} cards");
                return;
            }
            // A del for an add the relay never saw means an untracked modifier, so fall through and mark
        }
        var inDeck = deck.Select(d => d.Index).ToHashSet();
        foreach (var m in moved)
        {
            if (m.Owner != owner) continue;
            if (m.From == 0) inDeck.Remove(m.Idx);
            if (m.To == 0) inDeck.Add(m.Idx);
        }
        var hit = LedgerFor(owner).Keys.Concat(hidden.Indices).Where(ix => ix > 0 && !inDeck.Contains(ix)).ToHashSet();
        var why = op is not (null or 'a' or 's' or 'd' or 'D') ? UnknownOpcode : isDel ? $"unmatched del {key}" : key;
        foreach (var ix in hit)
        {
            var st = hidden.Of(ix);
            if (cost is not null) st.Unpriced.Add(why);
            if (charges)
            {
                st.ChargesUnknown = true;
                st.Unpriced.Add("group charge");
            }
        }
        Console.WriteLine($"[{owner.Id}] cost: {hit.Count} cards outside the deck unpriced ({why}{(charges ? ", charges unknown" : "")})");
    }

    bool TryEngineCostAdvice(Session s, int idx, int cardId, int? relayCost, out int cost)
    {
        cost = 0;
        if (relayCost is not null) return false;
        if (Engine.ShadowBridge.Role < Engine.ShadowBridge.EngineRole.AdviseCost) return false;
        if (Needed(s, $"cost idx={idx}", out var ms) is not {} bd3 || !bd3.TryCostOf(true, idx, out var live, ms)) return false;
        if (!InCostWindow(s, idx, cardId, live) || !_cardCosts.TryGetValue(cardId, out var cc)) return false;
        if (live != cc.BaseCost)
            Console.WriteLine($"[{s.Id}] cost idx={idx} card={cardId}: engine says {live}, base {cc.BaseCost}{UnpricedNote(s, idx)}");
        OffTwinGave(s, $"cost idx={idx} card={cardId}: {live}");
        cost = live;
        return true;
    }

    // A price above every raise the relay saw is taken for board drift
    bool InCostWindow(Session s, int idx, int cardId, int cost) =>
        _cardCosts.TryGetValue(cardId, out var cc) && cost >= 0 && cost <= cc.BaseCost + PossibleRaise(s, idx, cc.BaseCost);

    // A group raise (招来の大天使) is kept nowhere but in its GroupAlter key in Unpriced
    int PossibleRaise(Session s, int idx, int baseCost)
    {
        if (StateAt(s, idx) is not { } st) return 0;
        var n = st.Cost.Where(m => m.Op == CostOp.Set).Select(m => m.Val - baseCost).Append(0).Max();
        n += st.Cost.Where(m => m.Op == CostOp.Add && m.Val > 0).Sum(m => m.Val);
        foreach (var why in st.Unpriced)
            if (why.StartsWith("group ") && why[(why.LastIndexOf('/') + 1)..] is ['a', .. var v] && int.TryParse(v, out var a) && a > 0)
                n += a;
        return n;
    }

    // The card's own change in hand never reaches the wire, so the fold may be stale and the engine's board goes first
    bool TryFinalCost(Session s, int idx, int cardId, out int cost)
    {
        cost = 0;
        return !(_cardCosts.TryGetValue(cardId, out var cc) && cc.HandSelfCostChange) && TryFoldCost(s, idx, cardId, out cost);
    }

    // Mirrors BattleCardBase.Cost: the non-half modifiers, then the halves, then a clamp at 0
    bool TryFoldCost(Session s, int idx, int cardId, out int cost)
    {
        cost = 0;
        if (_cardCosts.Count == 0 || IsUnpriced(s, idx)) return false;
        if (!_cardCosts.TryGetValue(cardId, out var cc)) return false;
        // a discount rule the relay can't read. Step 0 is not one, since a charge lands on every targeted card, discount or not
        if (ChargesAt(s, idx) > 0 && cc.SpellboostStep == CardCostMap.UnreadableStep) return false;
        var mods = StateAt(s, idx)?.Cost;
        if (mods is null || mods.Count == 0) return false;  // Nothing touched it, so the base cost is already right
        var n = cc.BaseCost;
        foreach (var m in mods) { if (m.Op == CostOp.Add) n += m.Val; else if (m.Op == CostOp.Set) n = m.Val; }
        foreach (var m in mods)
        {
            if (m.Op == CostOp.HalfUp) n = (int)Math.Ceiling(n / 2f);
            else if (m.Op == CostOp.HalfDown) n = (int)Math.Floor(n / 2f);
        }
        cost = Math.Max(0, n);
        return true;
    }

    Dictionary<int, int> LedgerFor(Session s)
    {
        if (_ledger.TryGetValue(s.Id, out var m)) return m;
        m = new Dictionary<int, int>();
        var deck = ShuffledDeckFor(s);
        for (int i = 0; i < deck.Length; i++) m[i + 1] = deck[i];
        _ledger[s.Id] = m;
        return m;
    }

    // Call it after knownList is injected, since the played card's identity is as of prior messages
    void UpdateLedger(Session s, JsonObject body)
    {
        var peer = _sessions.Peer(s);
        Session? Target(JsonObject e) => (AsInt(e["isSelf"]) ?? 1) == 0 ? peer : s;
        if (body["orderList"] is JsonArray ol)
            foreach (var el in ol)
                if (el is JsonObject eo)
                    foreach (var (k, v) in eo)
                        if (v is JsonObject e && Target(e) is { } t)
                        {
                            if (k == "add") ApplyAdd(t, e["idx"], e["card"] as JsonObject);
                            else if (k == "metamorphose" && AsInt((e["after"] as JsonObject)?["cardId"]) is int after)
                                foreach (var ix in ReadIdxList(e["idx"])) Named(t, ix, after);
                        }
        if (body["uList"] is JsonArray ul)
            foreach (var uo in ul)
                if (uo is JsonObject u && AsInt(u["cardId"]) is int cid && cid != 0 && Target(u) is { } t)
                    foreach (var ix in ReadIdxList(u["idxList"] ?? u["idx"])) Named(t, ix, cid);
    }

    HashSet<int> CopiedFor(Session s) => _copied.TryGetValue(s.Id, out var c) ? c : _copied[s.Id] = new();

    void Named(Session s, int ix, int cardId)
    {
        LedgerFor(s)[ix] = cardId;
        CopiedFor(s).Remove(ix);
    }

    // {baseIdx} is a copy, and array order guarantees its base landed first. {candidates} has no id yet and resolves later
    // via a metamorphose
    void ApplyAdd(Session t, JsonNode? idx, JsonObject? card)
    {
        if (card is null) return;
        if (AsInt(card["cardId"]) is int cid)
            foreach (var ix in ReadIdxList(idx)) Named(t, ix, cid);
        else if (AsInt(card["baseIdx"]) is int baseIdx && LedgerFor(t).TryGetValue(baseIdx, out var baseCid))
            foreach (var ix in ReadIdxList(idx))
            {
                LedgerFor(t)[ix] = baseCid;
                CopiedFor(t).Add(ix);
            }
    }

    static IEnumerable<int> ReadIdxList(JsonNode? node)
    {
        if (node is JsonArray arr)
            foreach (var e in arr) { if (AsInt(e) is int i) yield return i; }
        else if (AsInt(node) is int one) yield return one;
    }

    static int? AsInt(JsonNode? n) => n is JsonValue v && v.TryGetValue<int>(out var i) ? i : null;

    static string? AsStr(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    readonly ConcurrentDictionary<string, int> _extraTurns = new();

    void NoteExtraTurn(Session s, JsonObject body)
    {
        if (body["orderList"] is not JsonArray ol) return;
        foreach (var el in ol)
        {
            if (el is not JsonObject eo || eo["exTurn"] is not JsonObject ex) continue;
            if (AsInt(ex["count"]) is not int n || n <= 0) continue;
            // isSelf is actor-relative, so 1 means the player who cast it takes the turn
            var owner = (AsInt(ex["isSelf"]) ?? 1) == 1 ? s : _sessions.Peer(s);
            if (owner is null) continue;
            _extraTurns[owner.Id] = _extraTurns.GetValueOrDefault(owner.Id) + n;
            Console.WriteLine($"[{owner.Id}] extra turn granted (x{n})");
        }
    }

    // normally the sender, since a client only emits Judge when it is not its turn. With an extra turn the opponent emits it
    // and the turn has to go back to the caster, who is otherwise left with a greyed-out end-turn button.
    // null = a duplicate to drop
    Session? TurnGoesTo(Session s)
    {
        var peer = _sessions.Peer(s);
        if (peer is not null && _extraTurns.GetValueOrDefault(peer.Id) is var owed && owed > 0)
        {
            _extraTurns[peer.Id] = owed - 1;
            Console.WriteLine($"[{peer.Id}] extra turn taken ({owed - 1} left)");
            return peer;
        }
        if (!_turnOwner.TryGetValue(s.BattleId, out var owner) || owner != s) return s;
        // The client emits Judge for both the peer's TurnEnd and its TurnEndFinal, so the second one is a duplicate
        var mine = _extraTurns.GetValueOrDefault(s.Id);
        if (mine <= 0) return null;
        _extraTurns[s.Id] = mine - 1;
        Console.WriteLine($"[{s.Id}] extra turn taken ({mine - 1} left)");
        return s;
    }

    async Task HandleJudge(Session s, JsonNode? payload)
    {
        if (TurnGoesTo(s) is not { } taker)
        {
            Console.WriteLine($"[{s.Id}] Judge ignored (already turn owner)");
            return;
        }
        Console.WriteLine($"[{s.Id}] turn handoff -> {taker.Id} (battle {s.BattleId})");
        _turnOwner[s.BattleId] = taker;
        var body = new JsonObject { ["turnState"] = 0 };
        if (payload is JsonObject po)
            foreach (var (k, v) in po)
                if (!Own(k))
                    body[k] = v?.DeepClone();
        await taker.SendMsg("Judge", body);
        void Observe() => PairFor(taker)?.ObserveJudge(IsShadowPlayer(taker), body, l => Console.WriteLine($"[{taker.Id}] {l}"));
        if (TallyFor(taker) is { } tally) tally.Judge(Observe);
        else Observe();
    }

    object OpponentEnterPayload(Session visitor) => new
    {
        resultCode = 1,
        userName = "player_" + visitor.ViewerId,
        emblemId = 0L,
        degreeId = 0,
        countryCode = "JP",
        rank = 1,
        maxRank = 1,
        // The client parses guild flags with ConvertValue.ToBool -> bool.Parse, which only accepts "True"/"False"
        isGuildMember = false,
        isGuildJoined = false,
        oppoId = VidOf(visitor),
        isOfficial = 0,
        isFriend = 0,
        // player.WinCount defaults to -1 (NO_GET_WIN). The visitor's EnterRoomServer doesn't reset it, so send battleNum
        // to make the switch call ReceiveWinCount and flip both slots to 0
        battleNum = 1,
        ownerWin = 0,
        guestWin = 0,
    };

    // room -> session id -> the code it reported since the last battle message
    readonly ConcurrentDictionary<string, Dictionary<string, int>> _reported = new();

    bool Over(Session s) { lock (_finishLock) return _finishCode.ContainsKey(s.Id); }

    bool Playing(Session s) => s.MatchedSent && !Over(s);

    async Task FinalizeFromReport(Session s, int log)
    {
        if (Over(s) || _finished.GetValueOrDefault(s.BattleId)) { await Finalize(s, 1, 1); return; }
        var (rep, pr) = log is 100 or 110 ? Outcome(s) ?? (102, 101) : DecideResult(log);
        if (rep != 0) { await Finalize(s, rep, pr); return; }
        // A client back from a long drop asks whether it lost meanwhile. It plays on if nobody answers
        if (log == 302) return;

        // The client repeats this until a BattleFinish answers, so dropping an unknown code would hang both. Once both have
        // reported, answer from the life the relay tracked
        var reported = _reported.GetOrAdd(s.BattleId, _ => new());
        reported[s.Id] = log;
        var peer = _sessions.Peer(s);
        // 700 means 95 seconds without a play, which a long turn reaches too. A match that is stuck sends other codes after it
        var both = peer is not null && reported.TryGetValue(peer.Id, out var other) && (log != 700 || other != 700);
        Console.WriteLine($"[{s.Id}] JudgeResult log={log} is not a result the relay maps{(both ? ", both sides have reported" : "")}");
        if (peer is null || !both) return;
        if (Outcome(s) is { } known) { await Finalize(s, known.reporter, known.peer); return; }

        var (mine, theirs) = (VitalsFor(s).Life, VitalsFor(peer).Life);
        Console.WriteLine($"[{s.Id}] deciding it from life {mine} vs {theirs}");
        var owner = _turnOwner.GetValueOrDefault(s.BattleId);
        if (mine != theirs) await Finalize(s, mine < theirs ? 102 : 101, mine < theirs ? 101 : 102);
        else await Finalize(s, owner == s ? 102 : 101, owner == s ? 101 : 102);
    }

    // Only the player who is not on turn reports the end, once and without a number, so a broken line can swallow it
    public static TimeSpan ReportGrace { get; set; } = TimeSpan.FromSeconds(20);

    async Task CloseWithoutReport(Session reporter, TimeSpan grace)
    {
        // A turn full of long effects can outlast any fixed time, but the client echoes each action as it gets to it
        for (var from = DateTimeOffset.UtcNow; DateTimeOffset.UtcNow - (reporter.LastEcho > from ? reporter.LastEcho : from) < grace; await Task.Delay(100))
        {
            if (!_sessions.Has(reporter)) return;
            if (reporter.Away) from = DateTimeOffset.UtcNow;
        }
        await InTurn(reporter, async () =>
        {
            if (Over(reporter) && !reporter.Behind) return;
            Console.WriteLine($"[{reporter.Id}] never reported the end");
            await FinalizeFromReport(reporter, 100);
        });
    }

    // A report of 100 only says that the battle is over. An empty deck or a card that wins on the spot can end it either way
    (int reporter, int peer)? Outcome(Session s)
    {
        static (int, int) Both(int code) => (code, Engine.MirrorPair.Reverse(code));
        var peer = _sessions.Peer(s);
        if (AskPair(s) is { } pair)
        {
            var fromA = IsShadowPlayer(s);
            if (!_twinOff.ContainsKey(s.Id) && pair.Actor(fromA).TryResult(out var seen)) return Both(seen);
            if ((peer is null || !_twinOff.ContainsKey(peer.Id)) && pair.Receiver(fromA).TryResult(out seen)) return Both(Engine.MirrorPair.Reverse(seen));
        }

        // JudgeCurrentFinishStatus goes in this order too, and a tie is lost by whoever's turn it is
        var (mine, theirs) = (VitalsFor(s), peer is null ? new Vitals() : VitalsFor(peer));
        var myTurn = _turnOwner.GetValueOrDefault(s.BattleId) == s;
        if (mine.Life <= 0 || theirs.Life <= 0)
            return Both((mine.Life <= 0 == theirs.Life <= 0 ? myTurn : mine.Life <= 0) ? 102 : 101);
        var (iLose, theyLose) = (mine.DeckedOut && !mine.WinsWhenDeckedOut, theirs.DeckedOut && !theirs.WinsWhenDeckedOut);
        if (iLose != theyLose) return Both(iLose ? 104 : 103);
        if (mine.DeckedOut || theirs.DeckedOut)
            return Both((mine.DeckedOut == theirs.DeckedOut ? myTurn : theirs.DeckedOut) ? 104 : 103);
        if (mine.SpecialWin != theirs.SpecialWin) return Both(mine.SpecialWin ? 107 : 108);
        return null;
    }

    // (reporterCode, peerCode), (0,0) = not adjudicable. Disconnect checks (302) and one-sided timeout/offline claims
    // (300/301/400/...) stay there so a relay stall can't end a live game
    static (int reporter, int peer) DecideResult(int log) => log switch
    {
        800 => (105, 106),         // ReceiveRetire: reporter (the winner) saw the opponent retire
        900 or 901 => (1, 1),      // data-inconsistency / invalid: both no-contest
        _ => (0, 0),
    };

    // BattleFinish makes a client drop the actions it has not played yet, so peerPlaysOn is how long to wait for its Judge first
    async Task Finalize(Session reporter, int reporterCode, int peerCode, TimeSpan? peerPlaysOn = null)
    {
        var peer = _sessions.Peer(reporter);
        // A client that is back in the room already would carry the result into its next match
        if (peer?.MatchedSent != reporter.MatchedSent) peer = null;
        int? decided = null;
        lock (_finishLock)
        {
            // Reports can repeat, and a player can come back to a room that plays its next battle
            if (_finishCode.TryGetValue(reporter.Id, out var code)) decided = code;
            else if (_finished.GetValueOrDefault(reporter.BattleId)) decided = reporterCode;
            else
            {
                _finished[reporter.BattleId] = true;
                _finishCode[reporter.Id] = reporterCode;
                if (peer is not null) (_finishCode[peer.Id], peer.Behind) = (peerCode, peerPlaysOn is not null);
            }
            reporter.Behind = false;
        }
        if (decided is int c)
        {
            await reporter.SendMsg("BattleFinish", new { result = c });
            return;
        }
        // A match left open would answer the next battle's questions off this one's board
        try
        {
            await reporter.SendMsg("BattleFinish", new { result = reporterCode });
            if (peer is not null && peerPlaysOn is TimeSpan grace) _ = CloseWithoutReport(peer, grace);
            else if (peer is not null) await peer.SendMsg("BattleFinish", new { result = peerCode });
            RecordWin(reporter, reporterCode);
        }
        finally { EndShadow(reporter, reporterCode); }
    }

    // After TurnEndFinal the winner's client soon blocks in the disconnect dialog, so a lethal can't wait for the loser's report
    async Task MaybeFinalizeNaturalFinish(Session s)
    {
        if (_finished.GetValueOrDefault(s.BattleId)) return;
        var peer = _sessions.Peer(s);
        if (peer is null) return;
        bool sDead = VitalsFor(s).Life <= 0;
        bool pDead = VitalsFor(peer).Life <= 0;
        if (!sDead && !pDead) return;
        // 102 = LifeLose, 101 = LifeWin
        if (sDead && !pDead) HoldVerdict(s, 102, 101);
        else if (pDead && !sDead) HoldVerdict(s, 101, 102);
        else
        {
            // both dead in one action: the turn owner loses, as in JudgeCurrentFinishStatus
            var owner = _turnOwner.GetValueOrDefault(s.BattleId);
            HoldVerdict(s, owner == s ? 102 : 101, owner == s ? 101 : 102);
        }
        await Task.CompletedTask;
    }

    readonly ConcurrentDictionary<string, (Session Reporter, int ReporterCode, int PeerCode)> _pendingFinish = new();
    static readonly TimeSpan LethalGrace = TimeSpan.FromSeconds(6);

    // Let the killing blow play out: a BattleFinish from the handler that relayed it cuts straight to the result screen.
    // The timer covers a winner that never sends TurnEndFinal
    void HoldVerdict(Session s, int reporterCode, int peerCode)
    {
        if (_pendingFinish.ContainsKey(s.BattleId)) return;
        _pendingFinish[s.BattleId] = (s, reporterCode, peerCode);
        Console.WriteLine($"[{s.Id}] lethal seen, holding the result until the action closes");
        var battleId = s.BattleId;
        _ = Task.Run(async () =>
        {
            await Task.Delay(LethalGrace);
            await FlushVerdict(battleId, "grace elapsed", LethalGrace);
        });
    }

    async Task FlushVerdict(string battleId, string why, TimeSpan peerPlaysOn)
    {
        (Session Reporter, int ReporterCode, int PeerCode) v;
        lock (_finishLock)
        {
            if (!_pendingFinish.TryGetValue(battleId, out v)) return;
            _pendingFinish.TryRemove(battleId, out _);
        }
        Console.WriteLine($"[{v.Reporter.Id}] result decided ({why})");
        try { await Finalize(v.Reporter, v.ReporterCode, v.PeerCode, peerPlaysOn); }
        catch (Exception e) { Console.WriteLine($"[{v.Reporter.Id}] finalize failed: {e.Message}"); }
    }

    // Codes are self-relative, so compare against the session the engine held as its BattlePlayer
    void EndShadow(Session reporter, int reporterCode)
    {
        int relayCode = IsShadowPlayer(reporter)
            ? reporterCode
            : _finishCode.GetValueOrDefault(ShadowPlayerId(reporter) ?? "", 0);
        // A finish and the last socket closing can both land here, and the second could close another room's pair
        if (!_shadowOf.TryRemove(reporter.BattleId, out var seats)) return;
        var pair = seats.Pair;
        EndPeerCheck(reporter.BattleId, pair);
        _twinOff.TryRemove(seats.PlayerId, out _);
        _twinOff.TryRemove(seats.OtherId, out _);
        _waitedBegin.TryRemove(seats.PlayerId, out _);
        _waitedBegin.TryRemove(seats.OtherId, out _);
        pair?.End((name, engineCode, state) => Console.WriteLine(
            engineCode == relayCode
                ? $"[{name}] agrees, result {engineCode} | {state}"
                : $"[{name}] DISAGREES, relay {relayCode} vs engine {engineCode} | {state}"));
        // back to the pool warm, so the next battle in this room does not pay an engine boot
        Engine.ShadowBridge.Release(reporter.BattleId);
    }

    // RESULT_CODE is the recipient's own outcome: odd = *Win, even = *Lose. 1/2 are no-contest and must not move the score
    public static bool? WonBy(int code) => code switch
    {
        101 or 103 or 105 or 107 or 201 or 203 or 205 or 207 => true,
        102 or 104 or 106 or 108 or 202 or 204 or 206 or 208 => false,
        _ => null,
    };

    // The client only displays what it is handed, and its room is gone during a match, so the score goes out with Reenter
    void RecordWin(Session reporter, int reporterCode)
    {
        if (WonBy(reporterCode) is not bool reporterWon) return;
        var peer = _sessions.Peer(reporter);
        var winner = reporterWon ? reporter : peer;
        if (winner is null) return;
        lock (_finishLock)
        {
            var (owner, guest) = _roomWins.GetValueOrDefault(reporter.BattleId);
            // the same seat DeckFor reads, so the scoreboard cannot credit the other player's slot
            if (IsOwner(winner)) owner++; else guest++;
            _roomWins[reporter.BattleId] = (owner, guest);
            Console.WriteLine($"[{reporter.BattleId}] score now owner={owner} guest={guest}");
        }
    }

    // The client dials again by itself. A game that was closed never does
    public static TimeSpan ReturnWindow { get; set; } = TimeSpan.FromSeconds(30);
    // In a room the client keeps dialing for this long before it gives up
    public static TimeSpan RoomWindow { get; set; } = TimeSpan.FromSeconds(180);

    public async Task Dropped(Session s)
    {
        var since = s.AwaySince;
        bool Missing() => s.Away && s.AwaySince == since && _sessions.Has(s);
        await InTurn(s, async () =>
        {
            // After a battle the client starts over instead of coming back
            if (!s.Left && (!Over(s) || s.Behind) && !_sessions.Abandoned(s))
            {
                Console.WriteLine($"[{s.Id}] away, its seat is kept");
                return;
            }
            await PeerClosed(s);
            Gone(s);
        });
        // A match can start while the line is down, which changes the window
        while (Missing() && DateTimeOffset.UtcNow - since < (s.MatchedSent ? ReturnWindow : RoomWindow)) await Task.Delay(200);
        await InTurn(s, async () =>
        {
            if (!Missing()) return;
            await PeerClosed(s);
            Gone(s);
            if (!s.MatchedSent && _sessions.Peer(s) is { MatchedSent: false } other) other.PeerLost = true;
        });
    }

    // The other one can have pressed Ready while the line was down
    public Task Returned(Session s) =>
        InTurn(s, () => s is { Ready: true, RoomReadySent: false, MatchedSent: false, Left: false } ? MaybeRoomReady(s) : Task.CompletedTask);

    public Task Joined(Session s) => InTurn(s, async () =>
    {
        try
        {
            foreach (var old in _sessions.ByBattle(s.BattleId))
            {
                if (old.Device.Length == 0 || old.Device != s.Device || !old.Away && !SessionManager.Silent(old)) continue;
                await PeerClosed(old);
                Gone(old);
            }
        }
        finally
        {
            _sessions.Forget(s.BattleId, s.Device);
            if (!LostSeat(s)) foreach (var other in _sessions.ByBattle(s.BattleId)) other.PeerLost = false;
            _sessions.Add(s);
        }
    });

    void Gone(Session s)
    {
        if (!_sessions.Remove(s)) return;
        SessionGone(s);
        Console.WriteLine($"[{s.Id}] gone");
    }

    // A line that stays down is the only disconnect signal the relay can trust, see DecideResult for a client's own claims
    public async Task PeerClosed(Session closed)
    {
        // The room can be in a battle that this one has no part in
        if (!closed.MatchedSent) return;
        Session? survivor;
        lock (_finishLock)
        {
            // no key = never reached Matched (lobby close), already true = finished normally
            if (!_finished.TryGetValue(closed.BattleId, out var fin) || fin || _finishCode.ContainsKey(closed.Id)) return;
            survivor = _sessions.Peer(closed);
            if (survivor is not { MatchedSent: true }) return;
            _finished[closed.BattleId] = true;
            _finishCode[survivor.Id] = 201;
            _finishCode[closed.Id] = 202;
        }
        Console.WriteLine($"[{closed.Id}] peer closed -> {survivor.Id} wins by disconnect");
        try
        {
            // self-relative: DisconnectWin is "you win, they dropped"
            survivor.SendAlive("OFFLINE");
            await survivor.SendMsg("BattleFinish", new { result = 201 });
            // kept for the case that it comes back after all
            await closed.SendMsg("BattleFinish", new { result = 202 });
            RecordWin(survivor, 201);
        }
        finally { EndShadow(survivor, 201); }
    }

    // PeerClosed ends nothing once both sides are gone, and the mirror would stay rented to an empty room
    public void SessionGone(Session s)
    {
        if (_shadowOf.ContainsKey(s.BattleId) && _sessions.ByBattle(s.BattleId).Count == 0) EndShadow(s, 900);
    }

    object MatchedPayload(Session self, Session oppo, string bid, int turnState) => new
    {
        // selfDeck has to be dispatched after "uri", which nulls _selfDeck via InitializeSelfInfo
        selfDeck = DeckCards(self),
        selfInfo = UserInfo(self, oppo),
        oppoInfo = UserInfo(oppo, self),
        bid,
        turnState,
    };

    object[] DeckCards(Session s) =>
        ShuffledDeckFor(s).Select((c, i) => (object)new { idx = i + 1, cardId = c }).ToArray();

    // The client draws by StableRandom over the deck in index order, so the relay decides which card sits at which idx
    int[] ShuffledDeckFor(Session s)
    {
        if (_shuffled.TryGetValue(s.Id, out var cached)) return cached;
        var ids = (DeckFor(s)?.CardIds is { Length: > 0 } a ? a : Enumerable.Repeat(Placeholder, 40).ToArray()).ToArray();
        var rng = new Random(DeckSeed(s));
        for (int i = ids.Length - 1; i > 0; i--)
        {
            int j = rng.Next(i + 1);
            (ids[i], ids[j]) = (ids[j], ids[i]);
        }
        _shuffled[s.Id] = ids;
        return ids;
    }

    readonly ConcurrentDictionary<string, int> _deckSeed = new();
    readonly ConcurrentDictionary<string, int> _stableSeed = new(); // room -> the StableRandom stream both players share

    // the seat and not the header viewer_id: a copied install sends one value for both, and both players would be dealt the
    // same shuffle. It also survives a mid-battle reconnect, so the player keeps the deck it was dealt
    string DeckKey(Session s) => s.BattleId + (IsOwner(s) ? " owner" : " guest");

    // Matched rolls this. The fallback only covers a deck asked for before Matched, and folds the chars by hand because
    // string.GetHashCode is randomized per run and the two players must not disagree about a deck
    int DeckSeed(Session s)
    {
        if (_deckSeed.TryGetValue(DeckKey(s), out var rolled)) return rolled;
        int h = 17;
        foreach (var ch in DeckKey(s)) h = h * 31 + ch;
        return h;
    }

    // BattleStart only feeds SetParameter (rank/classId/charaId + optionals). Display fields already came in Matched
    object BattleStartPayload(Session self, Session oppo, long date, int turnState) => new
    {
        battleStartDate = date,
        turnState,
        selfInfo = BattleStartInfo(self),
        oppoInfo = BattleStartInfo(oppo),
    };

    object BattleStartInfo(Session s)
    {
        var d = DeckFor(s);
        return new
        {
            rank = 1,
            classId = d?.ClassId ?? 1,
            charaId = d?.CharaId ?? 1,
            isMasterRank = 0,
            battlePoint = 0,
            masterPoint = 0,
            subclassId = d?.SubClassId ?? 10,
            rotationId = "0",
        };
    }

    // LoadOpponentAssets reads country_code, degreeId and emblemId unguarded: a missing key throws, IsReady never latches and
    // the client is stuck in LoadingPhase. "NONE" and -1 are what the AI practice battle sends, since emblem 0 / degree 0
    // have no asset and DegreeMgr.Get(0) NREs
    object UserInfo(Session s, Session peer)
    {
        var d = DeckFor(s);
        return new
        {
            rank = 1,
            classId = d?.ClassId ?? 1,
            charaId = d?.CharaId ?? 1,
            viewerId = VidOf(s),
            userName = string.IsNullOrEmpty(d?.UserName) ? "player_" + s.ViewerId : d.UserName,
            // background only (NetworkBattleManagerBase.CreateBackgroundId). Sharing one roll is a choice, sync doesn't need it
            fieldId = _fieldId.TryGetValue(s.BattleId, out var fid) ? fid : 1,
            // Both clients seed the System.Random behind every random effect from this, so the pair needs the same number. Keep
            // it non-negative, since the client's runtime takes Math.Abs of it
            seed = _stableSeed.TryGetValue(s.BattleId, out var rs) ? rs : 12345,
            deckCount = d?.CardIds.Length ?? 40,
            oppoDeckCount = DeckFor(peer)?.CardIds.Length ?? 40,
            // GetOpponentSleeveId does Convert.ToInt64(_oppoInfo["sleeveId"]) so a missing field kills the battle-load coroutine
            sleeveId = d?.SleeveId ?? 3000011L,
            emblemId = -1L,
            degreeId = -1,
            country_code = "NONE",
            isOfficial = 0,
            oppoId = VidOf(peer),
        };
    }

    // followed by reference, since an earlier swap in the same flush can move a still-queued card. cardId is read fresh from
    // _ledger at swap time, so a card transformed while in the deck stays correct
    sealed class DeckCard { public int Index; }

    // bit-identical to the client's BattleManagerBase.XorShift. Do not change the arithmetic or GetChangeInt would drift
    sealed class XorShift
    {
        int w, x = 123456789, y = 987654321, z = 555555555;
        public bool IsActive { get; }
        public XorShift(int seed) { IsActive = seed != -1; w = seed; }
        public int GetChangeInt(double val)
        {
            double num = Math.Floor((double)Next() / 2147483647.0 * 10000000000.0) / 10000000000.0;
            return (int)Math.Floor(val * num);
        }
        int Next()
        {
            int n = x ^ (x << 11);
            x = y; y = z; z = w;
            return w = w ^ (w >> 19) ^ (n ^ (n >> 8));
        }
    }
}
