using System.Collections;
using System.Collections.Concurrent;
using System.IO.Compression;
using System.Reflection;
using System.Text.Json.Nodes;
using OpenVerse.Battle;
using OpenVerse.Common;
using OpenVerse.Engine;

namespace OpenVerse.SelfPlay;

static class Program
{
    static int Main(string[] args)
    {
        var o = Options.Parse(args);
        Directory.CreateDirectory(o.Out);
        GameData.CopyTables(GameInstall.ClientData(), EngineContext.GameDir, Console.WriteLine);
        if (o.Batch) return Batch.Run(o, args);
        var decks = DeckList.Load(o.DeckFile);
        var dataDir = File.Exists(Path.Combine(Layout.Data, Layout.CardMasterName)) ? Layout.Data : Path.Combine(o.Root, "src", "OpenVerse.Api", "data");
        var csv = ReadGz(Path.Combine(dataDir, Layout.CardMasterName));
        var costs = CardCostMap.Load(dataDir);
        var baseIds = BaseCardIdMap.Load(dataDir);
        var ai = Path.Combine(o.Root, "analysis", "selfplay", "aidata");

        var a = new Client("A");
        var b = new Client("B");
        var t = o.Twin ? new Client("T") : null;
        if (!a.Boot(csv, ai) || !b.Boot(csv, ai) || t?.Boot(csv, ai) == false)
        {
            Console.WriteLine($"boot failed: {a.Error} {b.Error} {t?.Error}");
            return 1;
        }
        // The twin only redoes what A sent, so it is never forced
        if (o.ForceFile is { } force)
        {
            var rules = File.ReadAllLines(force);
            a.SetForce(rules);
            b.SetForce(rules);
        }

        if (o.EngineRole != "Off")
        {
            Environment.SetEnvironmentVariable("OPENVERSE_ENGINE_ROLE", o.EngineRole);
            if (!OpenVerse.Engine.ShadowBridge.Init(csv)) Console.WriteLine($"relay engine off: {OpenVerse.Engine.ShadowBridge.Failure}");
            // One room needs no pool, and without one For keeps handing out the pair the match ran on
            typeof(OpenVerse.Engine.ShadowBridge).GetProperty("Pool")!.SetValue(null, null);
        }

        var summary = new Match(o, decks[o.DeckA], decks[o.DeckB], a, b, costs, baseIds, t).Run();
        summary["peakMB"] = System.Diagnostics.Process.GetCurrentProcess().PeakWorkingSet64 / (1 << 20);
        if (o.EngineRole != "Off") summary["relayClient"] = ClientImage.Describe();
        File.WriteAllText(o.Summary ?? Path.ChangeExtension((string)summary["log"]!, ".json"), summary.ToJsonString());
        Console.WriteLine(Batch.Describe(summary));
        Console.Out.Flush();
        // The AI's worker thread is a foreground thread and never ends
        Environment.Exit(0);
        return 0;
    }

    static string ReadGz(string path)
    {
        using var gz = new GZipStream(File.OpenRead(path), CompressionMode.Decompress);
        using var sr = new StreamReader(gz);
        return sr.ReadToEnd();
    }
}

sealed record Options(string Root, string Out, int DeckA, int DeckB, int Seed, double TurnSeconds, int MaxTurns,
    bool Batch, int From, int Count, int Workers, string? Summary, bool KeepGoing, string EngineRole, string DeckFile,
    bool ByPeriod, int PerPeriod, bool Twin, string? JobsFile, string Mulligan, string Deal, bool SwapReverse, string? ForceFile)
{
    public static Options Parse(string[] args)
    {
        string Get(string key, string dflt)
        {
            var i = Array.IndexOf(args, "--" + key);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : dflt;
        }
        var root = Get("root", FindRoot());
        return new Options(root, Get("out", Path.Combine(root, "analysis", "selfplay", "runs")),
            int.Parse(Get("a", "1")), int.Parse(Get("b", "2")), int.Parse(Get("seed", "7")),
            double.Parse(Get("turn-seconds", "60")), int.Parse(Get("max-turns", "60")),
            args.Contains("--batch"), int.Parse(Get("from", "1")), int.Parse(Get("count", "10")),
            int.Parse(Get("workers", "2")), args.Contains("--summary") ? Get("summary", "") : null, args.Contains("--keep-going"),
            Get("engine-role", "AnswerBlanks"),
            Get("decks", "order") switch
            {
                "all" => Path.Combine(root, "analysis", "selfplay", "out", "decks_all.tsv"),
                "order" => Path.Combine(root, "analysis", "selfplay", "out", "deck_order.tsv"),
                var file => Path.GetFullPath(file),
            },
            args.Contains("--by-period"), int.Parse(Get("per-period", "0")), args.Contains("--twin"),
            args.Contains("--jobs") ? Get("jobs", "") : null,
            One(Get("mulligan", "ai"), "ai", "curve", "none"), One(Get("deal", "shuffled"), "shuffled", "listed"),
            args.Contains("--swap-reverse"), args.Contains("--force") ? Path.GetFullPath(Get("force", "")) : null);
    }

    static string One(string value, params string[] allowed) =>
        allowed.Contains(value) ? value : throw new ArgumentException($"{value} is not one of {string.Join(", ", allowed)}");

    static string FindRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "OpenVerse.slnx"))) return d.FullName;
        return Directory.GetCurrentDirectory();
    }
}

sealed record Deck(int Rank, string Period, int Format, int Clan, string Name, int[] Cards);

static class DeckList
{
    public static Dictionary<int, Deck> Load(string tsv) =>
        File.ReadLines(tsv).Skip(1).Select(l => l.Split('\t'))
            .Select(f => new Deck(int.Parse(f[0]), f[1], int.Parse(f[2]), int.Parse(f[3]), f[4], f[7].Split(' ').Select(int.Parse).ToArray()))
            .ToDictionary(d => d.Rank);
}

sealed class Client
{
    const BindingFlags Pub = BindingFlags.Public | BindingFlags.Static;

    public string Name { get; }
    readonly EngineContext _ctx;
    readonly Type _host;

    public Client(string name)
    {
        Name = name;
        _ctx = new EngineContext("selfplay-" + name, n => n == "Assembly-CSharp" ? ClientPatch.Image.Value : null);
        _host = _ctx.LoadFromAssemblyPath(Path.Combine(AppContext.BaseDirectory, "OpenVerse.EngineHost.dll"))
            .GetType("OpenVerse.EngineHost.SelfPlayClient", throwOnError: true)!;
    }

    object? Call(string method, params object?[] args) => _host.GetMethod(method, Pub)!.Invoke(null, args);

    public string? Error => _host.GetProperty("LastError", Pub)!.GetValue(null) as string;
    public bool Boot(string csv, string ai) => Call("Boot", csv, ai) is true;
    public bool Create(int seed, bool first, int[] deck, int clan, int oppoClan, int selfIdxSeed, int oppoIdxSeed, bool mulligan) =>
        Call("Create", seed, first, deck, clan, selfIdxSeed, oppoIdxSeed, oppoClan, mulligan) is true;
    public void RequestDeal() => Call("RequestDeal");
    public int[] ChooseMulligan(string mode) => (int[])Call("ChooseMulligan", mode)!;
    public void SubmitMulligan(int[] idx) => Call("SubmitMulligan", (object)idx);
    public Dictionary<string, object> Zones() => (Dictionary<string, object>)Call("Zones")!;
    public void Start() => Call("Start");
    public bool IsMyTurn => _host.GetProperty("IsMyTurn", Pub)!.GetValue(null) is true;
    public int ExtraTurns => (int)_host.GetProperty("ExtraTurns", Pub)!.GetValue(null)!;
    public int Result() => (int)Call("Result")!;
    public int RunTurn(double seconds) => (int)Call("RunTurn", seconds)!;
    public List<object> TakeOutbox() => (List<object>)Call("TakeOutbox")!;
    public List<string> TakeNotes() => (List<string>)Call("TakeNotes")!;
    public string Receive(string uri, Dictionary<string, object?> body) => (string)Call("Receive", uri, body)!;
    public string Replay(string uri, Dictionary<string, object?> body) => (string)Call("Replay", uri, body)!;
    public Dictionary<string, object> State() => (Dictionary<string, object>)Call("State")!;
    public Dictionary<string, object> Cards() => (Dictionary<string, object>)Call("Cards")!;
    public List<string> Fired() => (List<string>)Call("Fired")!;
    public void SetForce(string[] rules) => Call("SetForceRules", (object)rules);
    public List<Dictionary<string, object>> TakeForced(bool final) =>
        ((List<object>)Call("TakeForced", final)!).Cast<Dictionary<string, object>>().ToList();
}

sealed class Match
{
    const BindingFlags MF = BindingFlags.NonPublic | BindingFlags.Instance;
    static readonly string[] Envelope = ["uri", "pubSeq", "cat", "try", "viewerId", "uuid", "bid", "playSeq", "turnState"];
    // NetworkBattleReceiver.RESULT_CODE
    const int NotFinish = 0;

    readonly Options _o;
    readonly Deck _deckA, _deckB;
    readonly Client _a, _b;
    readonly Client? _t;
    readonly List<string> _twin = new();
    readonly Queue<(string uri, string body)> _aSent = new(), _tSent = new();
    readonly BattleHub _hub;
    readonly Session _sa, _sb;
    readonly List<string> _mismatches = new();
    readonly JsonArray _forced = new();
    readonly List<string> _problems = new();
    readonly Dictionary<string, int> _sent = new();
    readonly Dictionary<string, int> _presentation = new();
    readonly List<string> _mirror = new();
    readonly List<string> _ledger = new();
    readonly Dictionary<string, int> _swallowed = new();
    readonly List<string> _cards = new();
    readonly Dictionary<string, int> _cardKeys = new();
    readonly HashSet<string> _cardSeen = new();
    readonly List<string> _cardIds = new();
    int _cardCompared;
    PeerTally? _peer;
    string? _aiStopped, _diverged;
    const long MemoryCapMB = 3000;
    int _turn;
    int[] _cardsA = [], _cardsB = [];
    int[] _swapA = [], _swapB = [];

    public Match(Options o, Deck deckA, Deck deckB, Client a, Client b, Dictionary<int, CardCost> costs, Dictionary<int, int> baseIds,
                 Client? twin = null)
    {
        (_o, _deckA, _deckB, _a, _b, _t) = (o, deckA, deckB, a, b, twin);
        var sessions = new SessionManager();
        var store = new BattleDeckStore(Path.Combine(Path.GetTempPath(), $"ov-selfplay-{Guid.NewGuid():N}.db"));
        _hub = new BattleHub(sessions, store, baseIds, costs);
        _sa = NewSession(sessions, "A", "1");
        _sb = NewSession(sessions, "B", "2");
        // BeginShadow reads the leaders off the room's battle_deck rows
        foreach (var (s, d, owner) in new[] { (_sa, deckA, true), (_sb, deckB, false) })
        {
            store.Set(new BattleDeck { RoomId = "selfplay", IsOwner = owner, ClassId = d.Clan, CharaId = d.Clan, CardIds = d.Cards });
            typeof(BattleHub).GetMethod("PinSeat", MF)!.Invoke(_hub, [s, owner]);
        }
        ((IDictionary)typeof(BattleHub).GetField("_turnOwner", MF)!.GetValue(_hub)!)["selfplay"] = _sa;
        ((IDictionary)typeof(BattleHub).GetField("_firstPlayer", MF)!.GetValue(_hub)!)["selfplay"] = _sa;
        ((IDictionary)typeof(BattleHub).GetField("_stableSeed", MF)!.GetValue(_hub)!)["selfplay"] = o.Seed;
    }

    // Without a link the session only keeps what the relay sends
    static Session NewSession(SessionManager sessions, string id, string viewer)
    {
        var s = new Session(null!, "selfplay", viewer);
        typeof(Session).GetField("<Id>k__BackingField", MF)!.SetValue(s, id);
        sessions.Add(s);
        return s;
    }

    // listed keeps the TSV order, so every seed deals the same first three
    void DealDecks()
    {
        if (_o.Deal == "listed")
        {
            var shuffled = (IDictionary)typeof(BattleHub).GetField("_shuffled", MF)!.GetValue(_hub)!;
            shuffled[_sa.Id] = _deckA.Cards;
            shuffled[_sb.Id] = _deckB.Cards;
        }
        else
        {
            var seeds = (IDictionary)typeof(BattleHub).GetField("_deckSeed", MF)!.GetValue(_hub)!;
            var roll = new Random(_o.Seed);
            foreach (var s in new[] { _sa, _sb }) seeds[(string)typeof(BattleHub).GetMethod("DeckKey", MF)!.Invoke(_hub, [s])!] = roll.Next();
        }
        _cardsA = (int[])typeof(BattleHub).GetMethod("ShuffledDeckFor", MF)!.Invoke(_hub, [_sa])!;
        _cardsB = (int[])typeof(BattleHub).GetMethod("ShuffledDeckFor", MF)!.Invoke(_hub, [_sb])!;
    }

    // The log is still open for writing here
    static IEnumerable<string> Lines(string path)
    {
        using var r = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        while (r.ReadLine() is { } l) yield return l;
    }

    Client Of(Session s) => s == _sa ? _a : _b;
    Session Of(Client c) => c == _a ? _sa : _sb;
    Client Other(Client c) => c == _a ? _b : _a;
    (Client c, Session s)[] Seats => [(_a, _sa), (_b, _sb)];

    void Mulligan()
    {
        var randomBefore = Seats.ToDictionary(x => x.c, x => (int)x.c.Zones()["random"]);
        foreach (var (c, s) in Seats)
        {
            c.RequestDeal();
            if (c == _a) _t?.RequestDeal();
            Request(c, "Deal");
            ((Task)typeof(BattleHub).GetMethod("SendDeal", MF)!.Invoke(_hub, [s])!).GetAwaiter().GetResult();
            Answer(s);
        }
        foreach (var (c, s) in Seats)
        {
            var idx = c.ChooseMulligan(_o.Mulligan);
            if (_o.SwapReverse) Array.Reverse(idx);
            if (c == _a) _swapA = idx; else _swapB = idx;
            c.SubmitMulligan(idx);
            if (c == _a) _t?.SubmitMulligan(idx);
            var swap = Request(c, "Swap");
            ((Task)typeof(BattleHub).GetMethod("HandleSwap", MF)!.Invoke(_hub, [s, swap])!).GetAwaiter().GetResult();
            Answer(_sa);
            Answer(_sb);
        }
        Notes();
        CheckMulligan(randomBefore);
    }

    // The player who is not on turn reports the end of the match, and the relay answers with the result
    void CheckResult()
    {
        var active = _b.IsMyTurn ? _b : _a;
        var reporter = Other(active);
        var (own, peer) = ((int, int))typeof(BattleHub).GetMethod("Outcome", MF)!.Invoke(_hub, [Of(reporter)])!;
        Console.WriteLine($"-- the relay answers {own}/{peer}, the clients ended with {reporter.Result()}/{active.Result()}");
        if ((reporter.Result() != NotFinish && reporter.Result() != own) || (active.Result() != NotFinish && active.Result() != peer))
            _problems.Add($"turn {_turn}: the relay would answer {own}/{peer} to {reporter.Name}/{active.Name}, which ended with {reporter.Result()}/{active.Result()}");
    }

    JsonObject Request(Client c, string uri)
    {
        JsonObject? due = null;
        foreach (var item in c.TakeOutbox().Cast<Dictionary<string, object>>())
        {
            var sent = (string)item["uri"];
            var body = JsonNode.Parse(Json.From(item["body"])!.ToJsonString())!.AsObject();
            _sent[$"{c.Name} {sent}"] = _sent.GetValueOrDefault($"{c.Name} {sent}") + 1;
            if (sent == uri && due is null) due = body;
            else if (sent != "Echo") _problems.Add($"mulligan: {c.Name} sent {sent} {Cut(body.ToJsonString())} where the relay waited for its {uri}");
        }
        if (due is null) throw new InvalidOperationException($"{c.Name} sent no {uri}");
        Console.WriteLine($"{c.Name} -> relay {uri}: {due.ToJsonString()}");
        if (c == _a && _t is not null)
        {
            var asSent = new JsonObject();
            foreach (var (k, v) in due) if (!Envelope.Contains(k)) asSent[k] = v?.DeepClone();
            asSent["turnState"] = 0;
            _aSent.Enqueue((uri, asSent.ToJsonString()));
            TwinSent();
        }
        return due;
    }

    void Answer(Session s)
    {
        var c = Of(s);
        foreach (var msg in Outgoing(s))
        {
            var uri = msg["uri"]!.GetValue<string>();
            var body = new JsonObject();
            foreach (var (k, v) in msg) if (!Envelope.Contains(k)) body[k] = v?.DeepClone();
            Console.WriteLine($"relay -> {c.Name} {uri}: {body.ToJsonString()}");
            Hand(c, uri, body);
            if (c == _a && _t is not null) Twin(uri, body, receive: true);
        }
    }

    static List<JsonObject> Outgoing(Session s)
    {
        var kept = (List<(int Seq, string Json)>)typeof(Session).GetField("_unconfirmed", MF)!.GetValue(s)!;
        var found = kept.Select(m => JsonNode.Parse(m.Json)!.AsObject()).ToList();
        kept.Clear();
        return found;
    }

    static int[] Indices(string list) =>
        list.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(e => int.Parse(e.Split(':')[0])).ToArray();

    static List<(int idx, int id)> Cards(string list) =>
        list.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(e => e.Split(':')).Select(e => (int.Parse(e[0]), int.Parse(e[1]))).ToList();

    void CheckMulligan(Dictionary<Client, int> randomBefore)
    {
        var view = new[] { _a, _b, _t }.OfType<Client>().ToDictionary(c => c, c => c.Zones());
        var opening = typeof(BattleHub).GetMethod("OpeningHandIdx", BindingFlags.NonPublic | BindingFlags.Static)!;
        var decks = (IDictionary)typeof(BattleHub).GetField("_deck", MF)!.GetValue(_hub)!;
        foreach (var (c, s) in Seats)
        {
            var v = view[c];
            var seen = view[Other(c)];
            var hand = Cards((string)v["hand"]);
            var deck = Cards((string)v["deck"]);
            var relayHand = (int[])opening.Invoke(null, [s])!;
            var relayDeck = ((ICollection)decks[s.Id]!).Count;
            var ledger = (Dictionary<int, int>)typeof(BattleHub).GetMethod("LedgerFor", MF)!.Invoke(_hub, [s])!;
            var returned = s.SwapOrder ?? [];
            Console.WriteLine($"mulligan {c.Name}: returned [{string.Join(",", returned)}], relay redraws {string.Join(",", s.Redraws.OrderBy(kv => kv.Key).Select(kv => $"pos{kv.Key}->{kv.Value}"))}");
            Console.WriteLine($"  {c.Name} holds {v["hand"]}, deck {v["deck"]}");
            Console.WriteLine($"  {Other(c).Name} sees hand {seen["enemyHand"]}, deck {seen["enemyDeck"]}");
            Console.WriteLine($"  StableRandom {randomBefore[c]} -> {v["random"]}, mulligan end {v["mulliganEnd"]}, opponent first {v["enemyFirst"]}");
            void Expect(bool ok, string what) { if (!ok) _problems.Add($"mulligan: {c.Name} {what}"); }
            Expect(hand.Select(h => h.idx).SequenceEqual(relayHand), $"holds {string.Join(",", hand.Select(h => h.idx))}, the relay has {string.Join(",", relayHand)}");
            Expect(deck.Count == 37 && relayDeck == 37, $"deck is {deck.Count} cards, the relay's {relayDeck}");
            Expect(Indices((string)seen["enemyHand"]).SequenceEqual(hand.Select(h => h.idx)), $"hand is {seen["enemyHand"]} on {Other(c).Name}");
            Expect(Indices((string)seen["enemyDeck"]).Length == 37, $"deck is {Indices((string)seen["enemyDeck"]).Length} cards on {Other(c).Name}");
            Expect((int)v["random"] == randomBefore[c], $"StableRandom moved {randomBefore[c]} -> {v["random"]}");
            Expect((bool)v["mulliganEnd"], "never ended its mulligan");
            Expect((bool)v["enemyFirst"] == (c == _b), $"takes the opponent as first: {v["enemyFirst"]}");
            foreach (var (idx, id) in hand.Concat(deck.Where(d => returned.Contains(d.idx))))
                Expect(ledger.GetValueOrDefault(idx) == id, $"holds {idx}:{id}, the relay names it {ledger.GetValueOrDefault(idx)}");
            // The owner returns cards in pick order, the peer by position, until TurnStartDraw sorts the deck
            var tail = deck.Skip(deck.Count - returned.Count).Select(d => d.idx);
            var seenTail = Indices((string)seen["enemyDeck"]).Skip(37 - returned.Count);
            if (!tail.SequenceEqual(seenTail))
                Console.WriteLine($"  {c.Name}'s deck ends {string.Join(",", tail)}, {Other(c).Name} has it end {string.Join(",", seenTail)}");
        }
        if (_t is not null)
            foreach (var (k, v) in view[_a])
                if (Convert.ToString(v) != Convert.ToString(view[_t].GetValueOrDefault(k)))
                    _twin.Add($"turn 0: twin mulligan {k} is {view[_t].GetValueOrDefault(k)}, A has {v}");
    }

    public JsonObject Run()
    {
        var log = Path.Combine(_o.Out, $"{DateTime.Now:yyyyMMdd-HHmmss}-d{_deckA.Rank}v{_deckB.Rank}-s{_o.Seed}.log");
        var stdout = Console.Out;
        using var w = new StreamWriter(log) { AutoFlush = true };
        Console.SetOut(w);
        var started = DateTime.UtcNow;
        try
        {
            Console.WriteLine($"A: {_deckA.Period} {_deckA.Name}  B: {_deckB.Period} {_deckB.Name}  seed {_o.Seed}  " +
                              $"mulligan {_o.Mulligan}{(_o.SwapReverse ? " reversed" : "")}  deal {_o.Deal}");
            DealDecks();
            // SendDeal hands these out mirror-swapped
            int sA = _o.Seed * 7919 + 11, sB = _o.Seed * 104729 + 13;
            typeof(BattleHub).GetMethod("SeedIndexStreams", MF)!.Invoke(_hub, [_sa, _sb, sA, sB]);
            var mulligan = _o.Mulligan != "none";
            if (!mulligan) typeof(BattleHub).GetMethod("EndMulligan", MF)!.Invoke(_hub, [_sa, _sb]);
            if (!_a.Create(_o.Seed, true, _cardsA, _deckA.Clan, _deckB.Clan, sA, sB, mulligan)
                || !_b.Create(_o.Seed, false, _cardsB, _deckB.Clan, _deckA.Clan, sB, sA, mulligan)
                || _t?.Create(_o.Seed, true, _cardsA, _deckA.Clan, _deckB.Clan, sA, sB, mulligan) == false)
                throw new InvalidOperationException($"create failed: {_a.Error} {_b.Error} {_t?.Error}");
            // HandleSwap starts the relay's boards, so without a mulligan they start here
            if (mulligan) Mulligan();
            else typeof(BattleHub).GetMethod("BeginShadow", MF)!.Invoke(_hub, [_sa, _sb]);
            _a.Start();
            _b.Start();
            if (_t is not null) { _t.Start(); TwinSent(); }
            Drain();

            var active = _a;
            for (_turn = 1; _turn <= _o.MaxTurns; _turn++)
            {
                if (!active.IsMyTurn) { _problems.Add($"turn {_turn}: {active.Name} was handed a turn it does not hold"); break; }
                var frames = active.RunTurn(_o.TurnSeconds);
                var extra = active.ExtraTurns;
                Console.WriteLine($"-- turn {_turn} {active.Name}: {frames} frames");
                Forced(active, false);
                Drain();
                Compare();
                // An AI that stops part way leaves a board the other was never told about, so nothing after this counts
                if (Notes()) { _aiStopped = $"turn {_turn} {active.Name}"; break; }
                // Every report past the first divergence follows from it
                if (!_o.KeepGoing && (_mismatches.Count > 0 || _problems.Any(p => p.Contains("ConductError")))) { _diverged = $"turn {_turn} {active.Name}"; break; }
                if (_a.Result() != NotFinish || _b.Result() != NotFinish) { CheckResult(); break; }
                var mb = System.Diagnostics.Process.GetCurrentProcess().WorkingSet64 >> 20;
                if (mb > MemoryCapMB) { _problems.Add($"turn {_turn}: stopped at {mb} MB"); break; }
                if (_a.IsMyTurn && _b.IsMyTurn) { _problems.Add($"turn {_turn}: both clients hold the next turn"); break; }
                var next = _b.IsMyTurn ? _b : _a.IsMyTurn ? _a : Other(active);
                // extra is the client's own count, since the relay's is the one that routed the Judge
                if (next == active && extra == 0) { _problems.Add($"turn {_turn}: {active.Name} was handed the next turn too without an extra turn"); break; }
                if (next == active) Console.WriteLine($"-- {active.Name} goes again");
                active = next;
            }
        }
        catch (Exception e) { _problems.Add("driver threw: " + (e.InnerException ?? e)); }
        finally
        {
            if (_o.ForceFile is not null)
                foreach (var c in new[] { _a, _b })
                    try { Forced(c, true); } catch (Exception e) { _problems.Add("forced log threw: " + (e.InnerException ?? e).Message); }
            // Queued comparisons have to land in the log before Console.Out is put back
            try
            {
                Settle();
                _peer = (PeerTally?)typeof(BattleHub).GetMethod("EndPeerCheck", MF)!.Invoke(_hub, ["selfplay", null]);
                _peer?.WaitIdle(60_000);
            }
            catch (Exception e) { _problems.Add("peer check threw: " + (e.InnerException ?? e).Message); }
            Console.SetOut(stdout);
        }

        var source = SourceTally(log);
        var peer = _peer?.Differences() ?? new Dictionary<string, string>();
        var peerNotCard = peer.Where(kv => !_cardSeen.Contains(kv.Key)).ToList();
        var cardNotByPeer = _cards.Where((_, i) => !peer.ContainsKey(_cardIds[i])).ToList();
        return new JsonObject
        {
            ["a"] = _deckA.Rank, ["b"] = _deckB.Rank, ["aName"] = $"{_deckA.Period} {_deckA.Name}", ["bName"] = $"{_deckB.Period} {_deckB.Name}",
            ["seed"] = _o.Seed, ["turns"] = _turn, ["seconds"] = Math.Round((DateTime.UtcNow - started).TotalSeconds),
            ["mulligan"] = _o.Mulligan + (_o.SwapReverse ? " reversed" : ""), ["deal"] = _o.Deal,
            ["swapA"] = new JsonArray(_swapA.Select(i => (JsonNode?)i).ToArray()), ["swapB"] = new JsonArray(_swapB.Select(i => (JsonNode?)i).ToArray()),
            ["resultA"] = _a.Result(), ["resultB"] = _b.Result(),
            ["sent"] = new JsonObject(_sent.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)kv.Value))),
            ["mismatches"] = new JsonArray(_mismatches.Select(m => (JsonNode?)m).ToArray()),
            ["problems"] = new JsonArray(_problems.Select(m => (JsonNode?)m).ToArray()),
            ["presentation"] = new JsonObject(_presentation.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)kv.Value))),
            ["log"] = log,
            ["mirrorAgrees"] = Lines(log).Count(l => l.Contains("mirror agrees with its client")),
            ["mirrorDrifted"] = Lines(log).Count(l => l.Contains("MIRROR DRIFTED")),
            ["mirrorRefused"] = Lines(log).Count(l => l.Contains("the peer will REFUSE")),
            ["mirrorFirst"] = _mirror.FirstOrDefault() is { } mf ? int.Parse(mf.Split(':')[0]["turn ".Length..]) : 0,
            ["mirrorDiffs"] = new JsonArray(_mirror.Take(40).Select(m => (JsonNode?)m).ToArray()),
            ["swallowed"] = new JsonObject(_swallowed.OrderByDescending(kv => kv.Value).Take(30)
                .Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)kv.Value))),
            ["twinFirst"] = _twin.FirstOrDefault() is { } tf ? int.Parse(tf.Split(':')[0]["turn ".Length..]) : 0,
            ["twinDiffs"] = new JsonArray(_twin.Take(40).Select(m => (JsonNode?)m).ToArray()),
            ["ledgerFirst"] = _ledger.FirstOrDefault() is { } lf ? int.Parse(lf.Split(':')[0]["turn ".Length..]) : 0,
            ["ledgerDiffs"] = new JsonArray(_ledger.Take(40).Select(m => (JsonNode?)m).ToArray()),
            ["aiStopped"] = _aiStopped,
            ["diverged"] = _diverged,
            ["fired"] = new JsonArray(_a.Fired().Concat(_b.Fired()).Distinct().Select(f => (JsonNode?)f).ToArray()),
            ["forced"] = _forced,
            ["sourceCompared"] = source.Sums[0], ["sourceDisagreed"] = source.Sums[1], ["sourceHandOnly"] = source.Sums[2],
            ["sourceTwinOnly"] = source.Sums[3], ["sourceFellBack"] = source.Sums[4], ["sourceTwinOff"] = source.Off,
            ["sourceBorn"] = source.Sums[5], ["sourceSeen"] = source.Sums[6],
            ["sourceDriftedTwin"] = source.Drifted, ["sourceRenamed"] = source.Renamed,
            ["sourceDiffKeys"] = Batch.Counts(source.Diffs.Select(Batch.DiffKey)),
            ["sourceDiffs"] = new JsonArray(source.Diffs.Take(40).Select(m => (JsonNode?)m).ToArray()),
            ["cardCompared"] = _cardCompared, ["cardDisagreed"] = _cards.Count,
            ["cardFirst"] = _cards.FirstOrDefault() is { } cf ? int.Parse(cf.Split(':')[0]["turn ".Length..]) : 0,
            ["cardDiffKeys"] = new JsonObject(_cardKeys.OrderByDescending(kv => kv.Value).Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)kv.Value))),
            ["cardDiffs"] = new JsonArray(_cards.Take(40).Select(m => (JsonNode?)m).ToArray()),
            ["peerChecked"] = _peer?.Checked ?? 0, ["peerSkipped"] = _peer?.Skipped ?? 0,
            ["peerSkippedWhy"] = Batch.Counts(_peer?.SkippedWhy.SelectMany(kv => Enumerable.Repeat(kv.Key, kv.Value)) ?? []),
            ["peerCompared"] = _peer?.KeysCompared ?? 0, ["peerDisagreed"] = peer.Count, ["peerUnexplained"] = _peer?.Unexplained ?? 0,
            ["peerClasses"] = Batch.Counts(peer.Values),
            ["peerDiffs"] = new JsonArray(PeerLines(log).Take(40).Select(m => (JsonNode?)m).ToArray()),
            ["cardByPeer"] = _cards.Count - cardNotByPeer.Count, ["cardNotByPeer"] = cardNotByPeer.Count,
            ["cardNotByPeerList"] = new JsonArray(cardNotByPeer.Take(20).Select(m => (JsonNode?)m).ToArray()),
            ["peerNotCard"] = peerNotCard.Count, ["peerNotCardClasses"] = Batch.Counts(peerNotCard.Select(kv => kv.Value)),
        };
    }

    static IEnumerable<string> PeerLines(string log)
    {
        var turn = 0;
        foreach (var l in Lines(log))
        {
            if (l.StartsWith("-- turn ") && int.TryParse(l["-- turn ".Length..].Split(' ')[0], out var t)) turn = t;
            else if (l.IndexOf("] PEER ", StringComparison.Ordinal) > 0) yield return $"turn {turn}: {l}";
        }
    }

    static readonly System.Text.RegularExpressions.Regex SourceLine = new(
        @"\] source (?:twin|hand-fallback) uri=\S+ compared=(\d+) disagreed=(\d+) handOnly=(\d+) twinOnly=(\d+) fellback=(\d+)(?: born=(\d+) seen=(\d+))?");

    static (int[] Sums, int Off, int Drifted, int Renamed, List<string> Diffs) SourceTally(string log)
    {
        var sums = new int[7];
        var off = 0;
        var drifted = 0;
        var renamed = 0;
        var diffs = new List<string>();
        var turn = 0;
        foreach (var l in Lines(log))
        {
            if (l.StartsWith("-- turn ") && int.TryParse(l["-- turn ".Length..].Split(' ')[0], out var t)) turn = t;
            else if (SourceLine.Match(l) is { Success: true } m)
                for (var i = 0; i < 7; i++) sums[i] += m.Groups[i + 1].Success ? int.Parse(m.Groups[i + 1].Value) : 0;
            else if (l.Contains("] TWIN OFF: ")) off++;
            else if (l.Contains("] drifted twin gave ")) drifted++;
            else if (l.Contains(" on the twin, the ledger had ")) renamed++;
            else if (l.IndexOf("] hand vs twin ", StringComparison.Ordinal) is var at and >= 0) diffs.Add($"turn {turn}: {l[(l.IndexOf('[') + 1)..at]} {l[(at + 2)..]}");
        }
        return (sums, off, drifted, renamed, diffs);
    }

    void Forced(Client c, bool final)
    {
        if (_o.ForceFile is null) return;
        foreach (var f in c.TakeForced(final))
        {
            var e = Json.From(f)!.AsObject();
            e["turn"] = final && (int)e["ownTurn"]! == 0 ? 0 : _turn;
            e["side"] = c.Name;
            Console.WriteLine($"FORCED {c.Name} {e.ToJsonString()}");
            _forced.Add(e);
        }
    }

    void Drain()
    {
        for (int i = 0; i < 100; i++)
        {
            int before = _sent.Values.Sum();
            Deliver(_a);
            Deliver(_b);
            if (_sent.Values.Sum() == before) return;
        }
        _problems.Add($"turn {_turn}: the clients kept answering each other");
    }

    void Deliver(Client from)
    {
        foreach (var item in from.TakeOutbox().Cast<Dictionary<string, object>>())
        {
            var uri = (string)item["uri"];
            // This goes through text, since the relay reads JSON ints and a boxed enum or long would not read as one
            var body = JsonNode.Parse(Json.From(item["body"])!.ToJsonString())!.AsObject();
            _sent[$"{from.Name} {uri}"] = _sent.GetValueOrDefault($"{from.Name} {uri}") + 1;
            switch (uri)
            {
                case "Echo":
                    continue;
                case "Deal":
                case "Swap":
                    _problems.Add($"turn {_turn}: {from.Name} sent a {uri} after the mulligan");
                    continue;
                case "Judge":
                    var taker = (Session?)typeof(BattleHub).GetMethod("TurnGoesTo", MF)!.Invoke(_hub, [Of(from)]);
                    if (taker is null) { Console.WriteLine($"{from.Name} Judge: already the turn owner"); continue; }
                    ((IDictionary)typeof(BattleHub).GetField("_turnOwner", MF)!.GetValue(_hub)!)["selfplay"] = taker;
                    Console.WriteLine($"{from.Name} Judge -> turn to {Of(taker).Name}");
                    var judge = new JsonObject { ["turnState"] = 0 };
                    foreach (var (k, v) in body) if (!Envelope.Contains(k)) judge[k] = v?.DeepClone();
                    Hand(Of(taker), "Judge", judge);
                    OpenVerse.Engine.ShadowBridge.For("selfplay")?.ObserveJudge(Of(taker) == _a, judge, l => Console.WriteLine($"[{Of(taker).Name}] {l}"));
                    OpenVerse.Engine.ShadowBridge.For("selfplay")?.WaitIdle(60_000);
                    if (_t is not null && Of(taker) == _a) { Twin("Judge", judge, receive: true); }
                    Deliver(Of(taker));
                    continue;
            }
            var relayed = new JsonObject();
            foreach (var (k, v) in body) if (!Envelope.Contains(k)) relayed[k] = v?.DeepClone();
            relayed["turnState"] = 0;
            var asSent = relayed.ToJsonString();
            var outgoing = (JsonObject)typeof(BattleHub).GetMethod("PrepareForPeer", MF)!.Invoke(_hub, [Of(from), uri, relayed, JsonNode.Parse(asSent)!.AsObject()])!;
            Console.WriteLine($"{from.Name} -> {Other(from).Name} {uri}: {outgoing.ToJsonString()}");
            if (outgoing.ToJsonString() != asSent) Console.WriteLine($"   as sent: {asSent}");
            Hand(Other(from), uri, outgoing);
            if (_t is not null)
            {
                if (from == _a)
                {
                    if (uri is not "TurnEnd") _aSent.Enqueue((uri, asSent));
                    Twin(uri, JsonNode.Parse(asSent)!.AsObject(), receive: false);
                }
                else Twin(uri, outgoing, receive: true);
            }
            // RelayBattle's order after the send. Settle stands in for the seconds a person takes between actions
            typeof(BattleHub).GetMethod("CheckMirror", MF)!.Invoke(_hub, [Of(from), uri, relayed]);
            typeof(BattleHub).GetMethod("ObserveInRoom", MF)!.Invoke(_hub, [Of(from), uri, relayed, JsonNode.Parse(asSent)!.AsObject(), outgoing]);
            Settle();
        }
    }

    // Comparisons run off the boards, so a PEER line lands in its own turn only if they are waited on too
    void Settle()
    {
        OpenVerse.Engine.ShadowBridge.For("selfplay")?.WaitIdle(60_000);
        var tallies = (ConcurrentDictionary<string, PeerTally>)typeof(BattleHub).GetField("_peer", MF)!.GetValue(_hub)!;
        if (tallies.TryGetValue("selfplay", out var tally)) tally.WaitIdle(60_000);
    }

    void Twin(string uri, JsonObject body, bool receive)
    {
        var err = receive ? _t!.Receive(uri, Json.Flatten(body)) : _t!.Replay(uri, Json.Flatten(body));
        if (err.Length > 0) _twin.Add($"turn {_turn}: twin {(receive ? "took" : "redid")} {uri}: {err}");
        TwinSent();
    }

    void TwinSent()
    {
        foreach (var item in _t!.TakeOutbox().Cast<Dictionary<string, object>>())
        {
            var uri = (string)item["uri"];
            if (uri is "Echo" or "Judge" or "TurnEnd") continue;
            var o = JsonNode.Parse(Json.From(item["body"])!.ToJsonString())!.AsObject();
            var b = new JsonObject();
            foreach (var (k, v) in o) if (!Envelope.Contains(k)) b[k] = v?.DeepClone();
            b["turnState"] = 0;
            _tSent.Enqueue((uri, b.ToJsonString()));
        }
        while (_aSent.Count > 0 && _tSent.Count > 0)
        {
            var (ua, ba) = _aSent.Dequeue();
            var (ut, bt) = _tSent.Dequeue();
            if (ua != ut || ba != bt) _twin.Add($"turn {_turn}: twin sent {ut} {Cut(bt)} where A sent {ua} {Cut(ba)}");
        }
    }

    static string Cut(string s) => s.Length > 600 ? s[..600] + "..." : s;

    void Hand(Client to, string uri, JsonObject body)
    {
        var err = to.Receive(uri, Json.Flatten(body));
        if (err.Length > 0) _problems.Add($"turn {_turn}: {to.Name} {uri}: {err}");
    }

    void Compare()
    {
        var sa = _a.State();
        var sb = _b.State();
        Diff("A", (Dictionary<string, object>)sa["self"], (Dictionary<string, object>)sb["enemy"]);
        Diff("B", (Dictionary<string, object>)sb["self"], (Dictionary<string, object>)sa["enemy"]);
        Diff("both", new() { ["published skill count"] = sa["published"] }, new() { ["published skill count"] = sb["published"] });
        Ledger();
        CompareCards();
        if (_t is not null)
        {
            var st = _t.State();
            foreach (var side in new[] { "self", "enemy" })
                foreach (var (k, v) in (Dictionary<string, object>)sa[side])
                    if (Convert.ToString(v) != Convert.ToString(((Dictionary<string, object>)st[side]).GetValueOrDefault(k)))
                        _twin.Add($"turn {_turn}: twin {side}.{k} is {((Dictionary<string, object>)st[side]).GetValueOrDefault(k)}, A has {v}");
            if (Convert.ToString(st["published"]) != Convert.ToString(sa["published"]))
                _twin.Add($"turn {_turn}: twin published skill count is {st["published"]}, A has {sa["published"]}");
        }
        if (OpenVerse.Engine.ShadowBridge.For("selfplay") is { } pair)
            foreach (var (name, board, state) in new[] { ("A", pair.A, sa), ("B", pair.B, sb) })
            {
                if (!board.TryBoard(out var text, 10_000)) { _mirror.Add($"turn {_turn}: relay board {name} did not answer"); continue; }
                var mine = text.Split('\n').Select(l => l.Split('=', 2)).ToDictionary(p => p[0], p => p[1]);
                foreach (var line in ((string)state["text"]).Split('\n'))
                {
                    var kv = line.Split('=', 2);
                    if (mine.GetValueOrDefault(kv[0]) is var m && m != kv[1])
                        _mirror.Add($"turn {_turn}: relay board {name} {kv[0]} is {m}, its client has {kv[1]}");
                }
            }
    }

    void Ledger()
    {
        var decks = (IDictionary)typeof(BattleHub).GetField("_deck", MF)!.GetValue(_hub)!;
        foreach (var (c, s) in Seats)
        {
            var deck = Cards((string)c.Zones()["deck"]);
            var ledger = (Dictionary<int, int>)typeof(BattleHub).GetMethod("LedgerFor", MF)!.Invoke(_hub, [s])!;
            foreach (var (idx, id) in deck)
                if (ledger.GetValueOrDefault(idx) != id)
                    _ledger.Add($"turn {_turn}: {c.Name}'s deck holds {idx}:{id}, the relay's ledger has {ledger.GetValueOrDefault(idx)}");
            if (decks[s.Id] is IEnumerable relayDeck)
            {
                var relay = relayDeck.Cast<object>().Select(d => (int)d.GetType().GetField("Index")!.GetValue(d)!).OrderBy(i => i);
                if (!relay.SequenceEqual(deck.Select(d => d.idx).OrderBy(i => i)))
                    _ledger.Add($"turn {_turn}: {c.Name}'s deck is [{string.Join(",", deck.Select(d => d.idx).OrderBy(i => i))}], the relay's is [{string.Join(",", relay)}]");
            }
        }
    }

    void CompareCards()
    {
        var ca = _a.Cards();
        var cb = _b.Cards();
        CardDiff("A", (Dictionary<string, string>)ca["self"], (Dictionary<string, string>)cb["enemy"]);
        CardDiff("B", (Dictionary<string, string>)cb["self"], (Dictionary<string, string>)ca["enemy"]);
    }

    // These stay out of the mismatches, since the stock receiver is never told part of this
    void CardDiff(string owner, Dictionary<string, string> own, Dictionary<string, string> seen)
    {
        foreach (var k in seen.Keys.Concat(own.Keys.Where(k => k.StartsWith("field.") || k.StartsWith("leader."))).Distinct())
        {
            var o = own.GetValueOrDefault(k);
            var v = seen.GetValueOrDefault(k);
            _cardCompared++;
            if (o == v || k.Count(ch => ch == '.') == 1 && k.EndsWith(".order") && SameOrder(o, v)) continue;
            if (!_cardSeen.Add($"{owner}|{k}|{o}|{v}")) continue;
            _cardIds.Add($"{owner}|{k}|{o}|{v}");
            var kind = Batch.CardKind(k);
            _cardKeys[kind] = _cardKeys.GetValueOrDefault(kind) + 1;
            var line = $"turn {_turn}: {owner}'s {k} is {o ?? "-"}, the other client sees {v ?? "-"}";
            _cards.Add(line);
            Console.WriteLine("CARD " + line);
        }
    }

    // A ? is a card the other client holds face down
    static bool SameOrder(string? own, string? seen)
    {
        if (own is null || seen is null) return false;
        var a = own.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var b = seen.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return a.Length == b.Length && a.Zip(b).All(x => x.Second == "?" || x.First == x.Second);
    }

    void Diff(string owner, Dictionary<string, object> own, Dictionary<string, object> seen)
    {
        foreach (var (k, v) in own)
        {
            if (k == "handCards") continue;
            var other = seen.GetValueOrDefault(k);
            if (Equals(Convert.ToString(v), Convert.ToString(other))) continue;
            var m = $"turn {_turn}: {owner}'s {k} is {v}, the other client sees {other}";
            _mismatches.Add(m);
            Console.WriteLine("MISMATCH " + m);
        }
    }

    bool Notes()
    {
        var stopped = false;
        foreach (var c in new[] { _a, _b })
            foreach (var n in c.TakeNotes())
            {
                Console.WriteLine($"NOTE {c.Name} {n}");
                if (n.StartsWith("coroutine threw x") && n.IndexOf(':') is var colon and > 0 && Presentation.Any(n.Contains))
                {
                    var key = n[(colon + 2)..];
                    _presentation[key] = _presentation.GetValueOrDefault(key) + int.Parse(n["coroutine threw x".Length..colon]);
                }
                else if (n.StartsWith("vfx swallowed x") && n.IndexOf(':') is var at and > 0)
                {
                    var key = n[(at + 2)..];
                    _swallowed[key] = _swallowed.GetValueOrDefault(key) + int.Parse(n["vfx swallowed x".Length..at]);
                }
                else if (!n.StartsWith("trace:")) _problems.Add($"turn {_turn}: {c.Name} {n}");
                stopped |= n.StartsWith("AI turn did not finish") || n.StartsWith("AI threw") || n.Contains("<EnemyAI_Move>");
            }
        return stopped;
    }

    // These only render, so a throw in one is the missing scene and not a rules problem
    static readonly string[] Presentation = { "<StartShowValue>", "<LoadAssetGroup>", "<WaitReturnFrame>" };
}

// one process per match, since the engine keeps a battle in statics the next match would inherit
static class Batch
{
    public static int Run(Options o, string[] args)
    {
        var exe = Environment.ProcessPath!;
        var jobs = o.JobsFile is { } jf
            ? File.ReadLines(jf).Select(l => l.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Where(f => f.Length == 3)
                .Select(f => (a: int.Parse(f[0]), b: int.Parse(f[1]), seed: int.Parse(f[2]))).ToList()
            : o.ByPeriod ? PeriodJobs(o) : Enumerable.Range(0, o.Count)
            .Select(i => (a: o.From + i, b: o.From + (i + 1) % o.Count, seed: o.Seed + i)).ToList();
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var dir = Path.Combine(o.Out, "batch-" + stamp);
        Directory.CreateDirectory(dir);
        var results = new System.Collections.Concurrent.ConcurrentBag<JsonObject>();
        var gate = new SemaphoreSlim(o.Workers);
        var tasks = jobs.Select(j => Task.Run(async () =>
        {
            await gate.WaitAsync();
            try
            {
                var summary = Path.Combine(dir, $"d{j.a}v{j.b}-s{j.seed}.json");
                var psi = new System.Diagnostics.ProcessStartInfo(exe)
                {
                    RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
                };
                foreach (var x in new[] { "--root", o.Root, "--out", dir, "--a", $"{j.a}", "--b", $"{j.b}", "--seed", $"{j.seed}",
                                          "--turn-seconds", $"{o.TurnSeconds}", "--max-turns", $"{o.MaxTurns}", "--summary", summary,
                                          "--engine-role", o.EngineRole, "--decks", o.DeckFile,
                                          "--mulligan", o.Mulligan, "--deal", o.Deal }
                                          .Concat(o.Twin ? new[] { "--twin" } : Array.Empty<string>())
                                          .Concat(o.SwapReverse ? new[] { "--swap-reverse" } : Array.Empty<string>())
                                          .Concat(o.ForceFile is { } force ? new[] { "--force", force } : Array.Empty<string>()))
                    psi.ArgumentList.Add(x);
                using var p = System.Diagnostics.Process.Start(psi)!;
                var drain = p.StandardOutput.ReadToEndAsync();
                var errs = p.StandardError.ReadToEndAsync();
                var deadline = DateTime.UtcNow.AddMinutes(15);
                string? killed = null;
                while (!p.WaitForExit(1000))
                {
                    long mb;
                    try { p.Refresh(); mb = p.WorkingSet64 >> 20; }
                    catch (InvalidOperationException) { break; }
                    if (mb > 4000) killed = $"killed at {mb} MB";
                    else if (DateTime.UtcNow > deadline) killed = "killed after 15 minutes";
                    if (killed != null) { p.Kill(true); p.WaitForExit(); break; }
                }
                await drain;
                var r = File.Exists(summary) ? JsonNode.Parse(File.ReadAllText(summary))!.AsObject()
                    : new JsonObject { ["a"] = j.a, ["b"] = j.b, ["seed"] = j.seed, ["crashed"] = killed ?? ((await errs) + (await drain)).Trim() };
                results.Add(r);
                Console.WriteLine(Describe(r).Split('\n')[0]);
            }
            finally { gate.Release(); }
        })).ToArray();
        Task.WaitAll(tasks);

        var all = results.OrderBy(r => (int)r["a"]!).ToList();
        var report = Path.Combine(dir, "report.txt");
        File.WriteAllLines(report, Report(all));
        Console.WriteLine(string.Join(Environment.NewLine, Report(all).Take(60)));
        Console.WriteLine("report: " + report);
        Environment.Exit(0);
        return 0;
    }

    static List<(int a, int b, int seed)> PeriodJobs(Options o)
    {
        var jobs = new List<(int, int, int)>();
        foreach (var g in DeckList.Load(o.DeckFile).Values.GroupBy(d => (d.Period, d.Format)).OrderBy(g => g.Min(d => d.Rank)))
        {
            var ds = g.OrderBy(d => d.Rank).ToList();
            if (o.PerPeriod > 0) ds = ds.Take(o.PerPeriod).ToList();
            if (ds.Count < 2) continue;
            for (var i = 0; i < ds.Count; i++) jobs.Add((ds[i].Rank, ds[(i + 1) % ds.Count].Rank, o.Seed + ds[i].Rank));
        }
        return jobs;
    }

    public static string Describe(JsonObject r)
    {
        if (r["crashed"] is { } c) return $"d{r["a"]} v d{r["b"]} seed {r["seed"]}: CRASHED {c}";
        var lines = new List<string>
        {
            $"d{r["a"]} {r["aName"]} v d{r["b"]} {r["bName"]}, seed {r["seed"]}: {r["turns"]} turns, {r["seconds"]}s, " +
            $"mulligan {r["mulligan"] ?? "none"}/{r["deal"] ?? "listed"}" +
            (r["swapA"] is JsonArray sa && r["swapB"] is JsonArray sb && sa.Count + sb.Count > 0 ? $" [{string.Join(",", sa)}|{string.Join(",", sb)}]" : "") + ", " +
            $"result {r["resultA"]}/{r["resultB"]}, mismatches {r["mismatches"]!.AsArray().Count}, problems {r["problems"]!.AsArray().Count}" +
            (r["aiStopped"] is { } st ? $", AI stopped at {st}" : "") +
            (r["diverged"] is { } dv ? $", diverged at {dv}" : "") +
            ((int?)r["ledgerFirst"] is > 0 and var lt ? $", relay ledger off from turn {lt}" : "") +
            ((int?)r["cardDisagreed"] is > 0 and var cd ? $", card details off {cd} from turn {r["cardFirst"]}" : "") +
            ((int?)r["peerDisagreed"] is > 0 and var pd ? $", peer check {pd} differences ({r["peerUnexplained"]} unexplained)" : "") +
            (r["forced"] is JsonArray { Count: > 0 } fo ? $", forced {fo.Count(f => (bool)f!["ok"]!)} out" +
                (fo.Count(f => !(bool)f!["ok"]! && f["idx"] is not null) is > 0 and var bad ? $" ({bad} started but not sent as asked)" : "") +
                (fo.Count(f => f!["threw"] is not null) is > 0 and var threw ? $" ({threw} threw)" : "") : "") +
            (r["peakMB"] is { } mb ? $", {mb} MB" : ""),
        };
        lines.AddRange(r["mismatches"]!.AsArray().Take(10).Select(m => "  " + m));
        lines.AddRange(r["problems"]!.AsArray().Take(10).Select(m => "  " + m));
        lines.Add("  log: " + r["log"]);
        return string.Join("\n", lines);
    }

    static IEnumerable<string> ForcedReport(List<JsonObject> all)
    {
        var forced = all.Where(r => r["crashed"] is null).SelectMany(r => (r["forced"] as JsonArray ?? new JsonArray())
            .Select(f => (match: r, f: f!.AsObject()))).ToList();
        if (forced.Count == 0) yield break;
        var ok = forced.Where(x => (bool)x.f["ok"]!).ToList();
        var clean = ok.Select(x => x.match).Distinct().Count(r => r["mismatches"]!.AsArray().Count == 0 && r["problems"]!.AsArray().Count == 0);
        yield return $"forced plays: {ok.Count} went out in {ok.Select(x => x.match).Distinct().Count()} matches ({clean} of them without a divergence), " +
                     $"{forced.Count(x => !(bool)x.f["ok"]! && (int)x.f["turn"]! > 0 && x.f["idx"] is not null)} started but not sent as asked" +
                     (forced.Count(x => x.f["threw"] is not null) is > 0 and var threw ? $", {threw} threw ({ok.Count(x => x.f["threw"] is not null)} of them after going out)" : "");
        foreach (var g in forced.GroupBy(x => $"{x.f["rule"]} {x.f["kind"]}").OrderBy(g => g.Key))
        {
            var went = g.Count(x => (bool)x.f["ok"]!);
            var less = g.Count(x => (bool)x.f["ok"]! && x.f["asked"] is not null);
            var why = g.Where(x => !(bool)x.f["ok"]!).GroupBy(x => System.Text.RegularExpressions.Regex.Replace((string?)x.f["why"] ?? "", @"\d+", "#"))
                .OrderByDescending(w => w.Count()).FirstOrDefault();
            yield return $"  {g.Key}: {went} out" + (less > 0 ? $" ({less} with fewer ingredients than named)" : "") + (why is null ? "" : $", most often not because {why.Key} ({why.Count()}x)");
        }
    }

    static readonly System.Text.RegularExpressions.Regex KeyOfDiff = new(@" key=(\S+):");
    static readonly System.Text.RegularExpressions.Regex KeyOfCard = new(@"'s (\S+) is ");

    public static string DiffKey(string text) => KeyOfDiff.Match(text) is { Success: true } m ? m.Groups[1].Value : "?";

    public static string CardKind(string key)
    {
        var parts = key.Split('.');
        return parts.Length > 2 && int.TryParse(parts[1], out _) ? parts[0] + "." + string.Join(".", parts.Skip(2)) : key;
    }

    static string CardLineKind(string text) => KeyOfCard.Match(text) is { Success: true } m ? CardKind(m.Groups[1].Value) : "?";

    static string PeerLineKind(string text) =>
        text.IndexOf("] PEER ", StringComparison.Ordinal) is var at and >= 0 && text.IndexOf(": ", at, StringComparison.Ordinal) is var end and > 0
            ? text[(at + "] PEER ".Length)..end] : "?";

    public static JsonObject Counts(IEnumerable<string> keys) =>
        new(keys.GroupBy(k => k).OrderByDescending(g => g.Count()).Select(g => KeyValuePair.Create(g.Key, (JsonNode?)g.Count())));

    static IEnumerable<string> Grouped(List<JsonObject> all, string countsKey, string listKey, Func<string, string> keyOf, string label)
    {
        var count = new Dictionary<string, int>();
        var hits = new Dictionary<string, List<string>>();
        foreach (var r in all)
        {
            var list = (r[listKey]?.AsArray() ?? new JsonArray()).Select(m => m!.ToString()).ToList();
            foreach (var text in list)
            {
                var k = keyOf(text);
                (hits.TryGetValue(k, out var l) ? l : hits[k] = new()).Add($"d{r["a"]}v{r["b"]} s{r["seed"]}: {text}");
                if (r[countsKey] is not JsonObject) count[k] = count.GetValueOrDefault(k) + 1;
            }
            if (r[countsKey] is JsonObject whole)
                foreach (var (k, v) in whole) count[k] = count.GetValueOrDefault(k) + (int)v!;
        }
        foreach (var (key, n) in count.OrderByDescending(kv => kv.Value))
        {
            yield return "";
            yield return $"{n}x {label} {key}";
            foreach (var h in hits.GetValueOrDefault(key)?.Take(5) ?? Enumerable.Empty<string>()) yield return "  " + h;
        }
    }

    static IEnumerable<string> Report(List<JsonObject> all)
    {
        var finished = all.Count(r => r["crashed"] is null && (int)r["resultA"]! != 0);
        yield return $"{all.Count} matches, {finished} finished, {all.Count(r => r["aiStopped"] is not null)} stopped by the AI, " +
                     $"{all.Count(r => r["crashed"] is not null)} crashed, " +
                     $"{all.Count(r => r["crashed"] is null && r["mismatches"]!.AsArray().Count == 0 && r["problems"]!.AsArray().Count == 0)} without a divergence";
        int agree = all.Sum(r => (int?)r["mirrorAgrees"] ?? 0), drift = all.Sum(r => (int?)r["mirrorDrifted"] ?? 0);
        if (agree + drift > 0) yield return $"relay boards agreed with their clients at {agree} of {agree + drift} TurnEnds, " +
                                             $"and predicted {all.Sum(r => (int?)r["mirrorRefused"] ?? 0)} refusals";
        if (all.Any(r => r["ledgerDiffs"] is not null))
            yield return $"the relay's deck ledger disagreed with a client's deck in {all.Count(r => r["ledgerDiffs"] is JsonArray { Count: > 0 })} matches";
        int Sum(string k) => all.Sum(r => (int?)r[k] ?? 0);
        if (all.Any(r => r["sourceCompared"] is not null))
            yield return $"relay values off the twin: {Sum("sourceCompared")} held against the hand path, {Sum("sourceDisagreed")} disagreed, " +
                         $"{Sum("sourceHandOnly")} only the hand path had, {Sum("sourceTwinOnly")} only the twin had, " +
                         $"{Sum("sourceFellBack")} fell back to the hand path ({Sum("sourceBorn")} born in the message and " +
                         $"{Sum("sourceSeen")} last seen face up went the hand path too), twin off in {Sum("sourceTwinOff")} seats, " +
                         $"{Sum("sourceDriftedTwin")} values off a twin that was off, {Sum("sourceRenamed")} copies renamed off the twin";
        if (all.Any(r => r["cardCompared"] is not null))
            yield return $"card details (not counted as mismatches): {Sum("cardCompared")} compared, {Sum("cardDisagreed")} disagreed " +
                         $"in {all.Count(r => (int?)r["cardDisagreed"] is > 0)} matches";
        if (all.Any(r => (int?)r["peerChecked"] > 0 || (int?)r["peerSkipped"] > 0))
            yield return $"peer check: {Sum("peerChecked")} messages checked, {Sum("peerSkipped")} skipped, {Sum("peerDisagreed")} differences " +
                         $"in {all.Count(r => (int?)r["peerDisagreed"] is > 0)} matches, {Sum("peerUnexplained")} unexplained; it found " +
                         $"{Sum("cardByPeer")} of the {Sum("cardByPeer") + Sum("cardNotByPeer")} card lines, and {Sum("peerNotCard")} of its " +
                         $"differences never showed between the clients";
        foreach (var line in ForcedReport(all)) yield return line;
        var kinds = new Dictionary<string, List<string>>();
        foreach (var r in all)
            foreach (var key in new[] { "mismatches", "problems" })
                foreach (var m in r[key]?.AsArray() ?? new JsonArray())
                {
                    var text = System.Text.RegularExpressions.Regex.Replace(m!.ToString(), @"^turn \d+: ", "");
                    var kind = key + ": " + System.Text.RegularExpressions.Regex.Replace(text.Split('\n')[0], @"\d+", "#");
                    (kinds.TryGetValue(kind, out var l) ? l : kinds[kind] = new()).Add($"d{r["a"]}v{r["b"]} s{r["seed"]}: {text.Split('\n')[0]}");
                }
        foreach (var (kind, hits) in kinds.OrderByDescending(k => k.Value.Count))
        {
            yield return "";
            yield return $"{hits.Count}x {kind}";
            foreach (var h in hits.Take(5)) yield return "  " + h;
        }
        foreach (var line in Grouped(all, "sourceDiffKeys", "sourceDiffs", DiffKey, "hand vs twin on")) yield return line;
        foreach (var line in Grouped(all, "cardDiffKeys", "cardDiffs", CardLineKind, "card")) yield return line;
        foreach (var line in Grouped(all, "peerClasses", "peerDiffs", PeerLineKind, "peer")) yield return line;
        yield return "";
        foreach (var r in all) yield return Describe(r).Split('\n')[0];
    }
}

static class Json
{
    public static JsonNode? From(object? o) => o switch
    {
        null => null,
        JsonNode n => n.DeepClone(),
        string s => JsonValue.Create(s),
        bool b => JsonValue.Create(b),
        IDictionary d => Obj(d),
        IEnumerable e => new JsonArray(e.Cast<object?>().Select(From).ToArray()),
        int i => JsonValue.Create(i),
        long l => JsonValue.Create(l),
        float f => JsonValue.Create(f),
        double f => JsonValue.Create(f),
        IConvertible c => JsonValue.Create(c.ToInt64(null)),
        _ => JsonValue.Create(o.ToString()),
    };

    static JsonObject Obj(IDictionary d)
    {
        var o = new JsonObject();
        foreach (DictionaryEntry e in d) o[e.Key.ToString()!] = From(e.Value);
        return o;
    }

    public static Dictionary<string, object?> Flatten(JsonObject o)
    {
        var d = new Dictionary<string, object?>(o.Count);
        foreach (var (k, v) in o) d[k] = Value(v);
        return d;
    }

    static object? Value(JsonNode? n) => n switch
    {
        JsonObject o => Flatten(o),
        JsonArray a => a.Select(Value).ToList(),
        JsonValue v => v.TryGetValue<int>(out var i) ? i
                     : v.TryGetValue<bool>(out var b) ? b
                     : v.TryGetValue<long>(out var l) ? l
                     : v.TryGetValue<double>(out var f) ? f
                     : v.ToString(),
        _ => null,
    };
}

static class ClientPatch
{
    public static readonly Lazy<byte[]> Image = new(() => ClientImage.Build(Harness));

    static void Harness(Mono.Cecil.ModuleDefinition module, Mono.Cecil.TypeReference cards)
    {
        // The AI's lookahead takes the next index off the real player, which drifts the two clients apart. It still needs
        // an index of its own, since the next clone refuses two cards that share one
        var setup = module.GetType("BattleManagerBase").Methods.Single(m => m.Name == "SetupCardIndex");
        var player = module.GetType("BattlePlayerBase");
        var getTotal = module.ImportReference(player.Properties.Single(p => p.Name == "cardTotalNum").GetMethod);
        var setTotal = module.ImportReference(player.Properties.Single(p => p.Name == "cardTotalNum").SetMethod);
        var forecast = module.ImportReference(module.GetType("BattleManagerBase").Fields.Single(f => f.Name == "IsForecast"));
        ClientImage.Empty(setup);
        var ip = setup.Body.Instructions;
        ip.Clear();
        var done = Mono.Cecil.Cil.Instruction.Create(Mono.Cecil.Cil.OpCodes.Ldarg_2);
        var forecastIndex = new Mono.Cecil.MethodReference("ForecastIndex", module.TypeSystem.Int32, cards) { HasThis = false };
        var real = Mono.Cecil.Cil.Instruction.Create(Mono.Cecil.Cil.OpCodes.Ldarg_1);
        foreach (var x in new[]
        {
            Mono.Cecil.Cil.Instruction.Create(Mono.Cecil.Cil.OpCodes.Ldarg_2),
            Mono.Cecil.Cil.Instruction.Create(Mono.Cecil.Cil.OpCodes.Ldc_I4_M1),
            Mono.Cecil.Cil.Instruction.Create(Mono.Cecil.Cil.OpCodes.Bne_Un, done),
            Mono.Cecil.Cil.Instruction.Create(Mono.Cecil.Cil.OpCodes.Ldsfld, forecast),
            Mono.Cecil.Cil.Instruction.Create(Mono.Cecil.Cil.OpCodes.Brfalse, real),
            Mono.Cecil.Cil.Instruction.Create(Mono.Cecil.Cil.OpCodes.Call, forecastIndex),
            Mono.Cecil.Cil.Instruction.Create(Mono.Cecil.Cil.OpCodes.Ret),
            real,
            Mono.Cecil.Cil.Instruction.Create(Mono.Cecil.Cil.OpCodes.Callvirt, getTotal),
            Mono.Cecil.Cil.Instruction.Create(Mono.Cecil.Cil.OpCodes.Starg_S, setup.Parameters[1]),
            Mono.Cecil.Cil.Instruction.Create(Mono.Cecil.Cil.OpCodes.Ldarg_1),
            Mono.Cecil.Cil.Instruction.Create(Mono.Cecil.Cil.OpCodes.Ldarg_2),
            Mono.Cecil.Cil.Instruction.Create(Mono.Cecil.Cil.OpCodes.Ldc_I4_1),
            Mono.Cecil.Cil.Instruction.Create(Mono.Cecil.Cil.OpCodes.Add),
            Mono.Cecil.Cil.Instruction.Create(Mono.Cecil.Cil.OpCodes.Callvirt, setTotal),
            done,
            Mono.Cecil.Cil.Instruction.Create(Mono.Cecil.Cil.OpCodes.Ret),
        }) ip.Add(x);

        // The lookahead shares the manager, so a card it returns to a deck would use up the real reshuffle stream
        var xor = module.GetType("BattleManagerBase").Methods.Single(m => m.Name == "XorShiftRandom");
        var first = xor.Body.Instructions[0];
        var xp = xor.Body.GetILProcessor();
        xp.InsertBefore(first, Mono.Cecil.Cil.Instruction.Create(Mono.Cecil.Cil.OpCodes.Ldsfld, forecast));
        xp.InsertBefore(first, Mono.Cecil.Cil.Instruction.Create(Mono.Cecil.Cil.OpCodes.Brfalse, first));
        xp.InsertBefore(first, Mono.Cecil.Cil.Instruction.Create(Mono.Cecil.Cil.OpCodes.Ldnull));
        xp.InsertBefore(first, Mono.Cecil.Cil.Instruction.Create(Mono.Cecil.Cil.OpCodes.Ret));

        // A received play runs inside a vfx, and SequentialVfxPlayer drops whatever that throws, so report it
        var seqUpdate = module.GetType("Wizard.Battle.View.Vfx.SequentialVfxPlayer").Methods.Single(m => m.Name == "Update" && m.Parameters.Count == 2);
        var caught = seqUpdate.Body.ExceptionHandlers.Single(h => h.HandlerType == Mono.Cecil.Cil.ExceptionHandlerType.Catch);
        var swallow = new Mono.Cecil.MethodReference("Swallow", module.TypeSystem.Void, cards) { HasThis = false };
        swallow.Parameters.Add(new Mono.Cecil.ParameterDefinition(caught.CatchType));
        var dup = Mono.Cecil.Cil.Instruction.Create(Mono.Cecil.Cil.OpCodes.Dup);
        var sp = seqUpdate.Body.GetILProcessor();
        var handlerStart = caught.HandlerStart;
        sp.InsertBefore(handlerStart, dup);
        sp.InsertBefore(handlerStart, Mono.Cecil.Cil.Instruction.Create(Mono.Cecil.Cil.OpCodes.Call, swallow));
        if (caught.TryEnd == handlerStart) caught.TryEnd = dup;
        caught.HandlerStart = dup;

        // The AI hands over targets off its cloned board, but the skill matches cards by reference. The check itself also
        // throws on a null list and in its swap, which ends the AI's turn
        var ai = module.GetType("Wizard.AIOperationProcessor");
        var check = ai.Methods.Single(m => m.Name == "CheckSelectTypeSkillTarget");
        var targets = check.Parameters[3];
        var cardList = targets.ParameterType;
        var cardType = module.GetType("BattleCardBase");
        var liveTargets = new Mono.Cecil.MethodReference("LiveTargets", cardList, cards) { HasThis = false };
        liveTargets.Parameters.Add(new Mono.Cecil.ParameterDefinition(cardList));
        foreach (var (name, op) in new[] { ("AIPlayCard", "PlayCard"), ("AIEvolutionCard", "EvolutionCard"), ("AIFusionCard", "FusionCard") })
        {
            var ab = ai.Methods.Single(m => m.Name == name).Body;
            Mono.Cecil.Rocks.MethodBodyRocks.SimplifyMacros(ab);
            var ins = ab.Instructions;
            var hand = ins.Single(x => x.Operand is Mono.Cecil.MethodReference r && r.Name == op && r.DeclaringType.Name == "OperateMgr");
            // The list is the third argument, and each one after it is a single constant
            var list = ins[ins.IndexOf(hand) - (((Mono.Cecil.MethodReference)hand.Operand).Parameters.Count - 2)];
            if (list.Operand is not Mono.Cecil.Cil.VariableDefinition v || v.VariableType.FullName != cardList.FullName)
                throw new InvalidOperationException($"{name} no longer hands OperateMgr its target list from a local");
            ab.GetILProcessor().InsertAfter(list, Mono.Cecil.Cil.Instruction.Create(Mono.Cecil.Cil.OpCodes.Call, liveTargets));
            Mono.Cecil.Rocks.MethodBodyRocks.OptimizeMacros(ab);
        }
        Mono.Cecil.Rocks.MethodBodyRocks.SimplifyMacros(check.Body);
        var ci = check.Body.Instructions;
        var cp = check.Body.GetILProcessor();
        var entry = ci[0];
        cp.InsertBefore(entry, Mono.Cecil.Cil.Instruction.Create(Mono.Cecil.Cil.OpCodes.Ldarg, targets));
        cp.InsertBefore(entry, Mono.Cecil.Cil.Instruction.Create(Mono.Cecil.Cil.OpCodes.Brtrue, entry));
        cp.InsertBefore(entry, Mono.Cecil.Cil.Instruction.Create(Mono.Cecil.Cil.OpCodes.Ret));
        var pick = ci.Single(x => x.Operand is Mono.Cecil.MethodReference { Name: "ElementAt" });
        var swap = ci.Single(x => x.Operand is Mono.Cecil.MethodReference { Name: "set_Item" } r && r.DeclaringType.FullName == cardList.FullName);
        var selectableAt = new Mono.Cecil.MethodReference("SelectableAt", cardType, cards) { HasThis = false };
        selectableAt.Parameters.Add(new Mono.Cecil.ParameterDefinition(
            check.Body.Variables.Single(x => x.VariableType.FullName == "System.Collections.Generic.IEnumerable`1<BattleCardBase>").VariableType));
        selectableAt.Parameters.Add(new Mono.Cecil.ParameterDefinition(module.TypeSystem.Int32));
        var setTarget = new Mono.Cecil.MethodReference("SetTarget", module.TypeSystem.Void, cards) { HasThis = false };
        setTarget.Parameters.Add(new Mono.Cecil.ParameterDefinition(cardList));
        setTarget.Parameters.Add(new Mono.Cecil.ParameterDefinition(module.TypeSystem.Int32));
        setTarget.Parameters.Add(new Mono.Cecil.ParameterDefinition(cardType));
        pick.OpCode = Mono.Cecil.Cil.OpCodes.Call;
        pick.Operand = selectableAt;
        swap.OpCode = Mono.Cecil.Cil.OpCodes.Call;
        swap.Operand = setTarget;

        // A Skill_select pick goes out unchecked, e.g. 不器用な信頼 at an amulet with no countdown, which the peer refuses
        var selectAll = ci.Single(x => x.OpCode.Code == Mono.Cecil.Cil.Code.Isinst && x.Operand is Mono.Cecil.TypeReference { Name: "SkillSelectAllFilter" });
        if (selectAll.Previous is not { Operand: Mono.Cecil.MethodReference { Name: "get_ApplySelectFilter" } } filterOf)
            throw new InvalidOperationException("CheckSelectTypeSkillTarget no longer tests the skill's own select filter");
        var takesNoPick = new Mono.Cecil.MethodReference("TakesNoPick", module.TypeSystem.Boolean, cards) { HasThis = false };
        takesNoPick.Parameters.Add(new Mono.Cecil.ParameterDefinition(module.GetType("SkillBase")));
        filterOf.OpCode = Mono.Cecil.Cil.OpCodes.Call;
        filterOf.Operand = takesNoPick;
        selectAll.OpCode = Mono.Cecil.Cil.OpCodes.Nop;
        selectAll.Operand = null;

        // Stock swaps at the place in the skill's range, not in the list, so a second skill's pick overwrites the first's
        var range = ci.Single(x => x.Operand is Mono.Cecil.MethodReference { Name: "GetRange" });
        var slot = pick.Previous.Previous.Previous;
        if (range.Previous is not { OpCode.Code: Mono.Cecil.Cil.Code.Ldloc, Operand: Mono.Cecil.Cil.VariableDefinition taken }
            || range.Previous.Previous is not { OpCode.Code: Mono.Cecil.Cil.Code.Ldloc, Operand: Mono.Cecil.Cil.VariableDefinition next }
            || slot is not { OpCode.Code: Mono.Cecil.Cil.Code.Ldloc } || slot.Previous is not { OpCode.Code: Mono.Cecil.Cil.Code.Ldarg })
            throw new InvalidOperationException("CheckSelectTypeSkillTarget no longer swaps at a place counted within the skill's range");
        var after = slot;
        foreach (var x in new[]
        {
            Mono.Cecil.Cil.Instruction.Create(Mono.Cecil.Cil.OpCodes.Ldloc, next),
            Mono.Cecil.Cil.Instruction.Create(Mono.Cecil.Cil.OpCodes.Add),
            Mono.Cecil.Cil.Instruction.Create(Mono.Cecil.Cil.OpCodes.Ldloc, taken),
            Mono.Cecil.Cil.Instruction.Create(Mono.Cecil.Cil.OpCodes.Sub),
        })
        {
            cp.InsertAfter(after, x);
            after = x;
        }
        Mono.Cecil.Rocks.MethodBodyRocks.OptimizeMacros(check.Body);
        PatchAIPicks(module, cards, cardType, cardList);
    }

    // These change only what the AI decides, so received plays resolve as stock
    static void PatchAIPicks(Mono.Cecil.ModuleDefinition module, Mono.Cecil.TypeReference cards, Mono.Cecil.TypeReference cardType, Mono.Cecil.TypeReference cardList)
    {
        var ai = module.GetType("Wizard.AIOperationProcessor");
        var playerView = module.GetType("Wizard.Battle.View.IPlayerView");
        Mono.Cecil.MethodReference Helper(string name, Mono.Cecil.TypeReference ret, params Mono.Cecil.TypeReference[] args)
        {
            var r = new Mono.Cecil.MethodReference(name, ret, cards) { HasThis = false };
            foreach (var a in args) r.Parameters.Add(new Mono.Cecil.ParameterDefinition(a));
            return r;
        }
        Mono.Cecil.Cil.Instruction Search(Mono.Cecil.MethodDefinition m) => m.Body.Instructions.Single(x =>
            x.Operand is Mono.Cecil.MethodReference { Name: "SearchBattleCardFromSituation" });

        var burial = module.GetType("BattleCardBase").Methods.Single(m => m.Name == "GetBurialRiteCount");
        var flag = burial.Body.Instructions.Single(x => x.Operand is Mono.Cecil.MethodReference { Name: "get__isEvolutionSkillSelect" });
        burial.Body.GetILProcessor().InsertBefore(flag, Mono.Cecil.Cil.Instruction.Create(Mono.Cecil.Cil.OpCodes.Ldarg_0));
        flag.OpCode = Mono.Cecil.Cil.OpCodes.Call;
        flag.Operand = Helper("EvolveSelecting", module.TypeSystem.Boolean, playerView, cardType);

        var select = module.GetType("Wizard.EnemyAI").Methods.Single(m => m.Name == "SelectSkillTarget");
        var sp = select.Body.GetILProcessor();
        var head = select.Body.Instructions[0];
        sp.InsertBefore(head, Mono.Cecil.Cil.Instruction.Create(Mono.Cecil.Cil.OpCodes.Ldarg_1));
        sp.InsertBefore(head, Mono.Cecil.Cil.Instruction.Create(Mono.Cecil.Cil.OpCodes.Ldarg_2));
        sp.InsertBefore(head, Mono.Cecil.Cil.Instruction.Create(Mono.Cecil.Cil.OpCodes.Call,
            Helper("AISelecting", module.TypeSystem.Void, select.Parameters[0].ParameterType, select.Parameters[1].ParameterType)));

        // OprLethalAction queues its evolve without SelectSkillTarget
        var evolve = ai.Methods.Single(m => m.Name == "AIEvolutionCard");
        Mono.Cecil.Rocks.MethodBodyRocks.SimplifyMacros(evolve.Body);
        var found = Search(evolve);
        if (found.Previous.Previous is not { OpCode.Code: Mono.Cecil.Cil.Code.Ldloca, Operand: Mono.Cecil.Cil.VariableDefinition actorVar })
            throw new InvalidOperationException("AIEvolutionCard no longer finds its actor into a local");
        var ep = evolve.Body.GetILProcessor();
        ep.InsertAfter(found, Mono.Cecil.Cil.Instruction.Create(Mono.Cecil.Cil.OpCodes.Call, Helper("AIEvolving", module.TypeSystem.Void, cardType)));
        ep.InsertAfter(found, Mono.Cecil.Cil.Instruction.Create(Mono.Cecil.Cil.OpCodes.Ldloc, actorVar));
        var operate = evolve.Body.Instructions.Single(x => x.Operand is Mono.Cecil.MethodReference { Name: "EvolutionCard" } r && r.DeclaringType.Name == "OperateMgr");
        ep.InsertBefore(operate, Mono.Cecil.Cil.Instruction.Create(Mono.Cecil.Cil.OpCodes.Call, Helper("AIEvolved", module.TypeSystem.Void)));
        Mono.Cecil.Rocks.MethodBodyRocks.OptimizeMacros(evolve.Body);

        var untagged = module.GetType("Wizard.AIEvaluateTagExtension").Methods.Single(m => m.Name == "GetChoiceTargets");
        Mono.Cecil.Rocks.MethodBodyRocks.SimplifyMacros(untagged.Body);
        var none = untagged.Body.Instructions.Single(x => x.OpCode.Code == Mono.Cecil.Cil.Code.Ldnull);
        var up = untagged.Body.GetILProcessor();
        none.OpCode = Mono.Cecil.Cil.OpCodes.Ldarg;
        none.Operand = untagged.Parameters[0];
        var after = none;
        foreach (var x in new[]
        {
            Mono.Cecil.Cil.Instruction.Create(Mono.Cecil.Cil.OpCodes.Ldarg, untagged.Parameters[2]),
            Mono.Cecil.Cil.Instruction.Create(Mono.Cecil.Cil.OpCodes.Ldarg, untagged.Parameters[4]),
            Mono.Cecil.Cil.Instruction.Create(Mono.Cecil.Cil.OpCodes.Call, Helper("UntaggedChoice", untagged.ReturnType,
                untagged.Parameters[0].ParameterType, untagged.Parameters[2].ParameterType, module.TypeSystem.Int32)),
        })
        {
            up.InsertAfter(after, x);
            after = x;
        }
        Mono.Cecil.Rocks.MethodBodyRocks.OptimizeMacros(untagged.Body);

        var job = module.GetType("Wizard.EnemyAI_Play").NestedTypes.SelectMany(t => t.Methods).Single(m => m.Name == "<CalcMostValuableHandPtnJob>b__0");
        var jobCatch = job.Body.ExceptionHandlers.Single(h => h.HandlerType == Mono.Cecil.Cil.ExceptionHandlerType.Catch);
        if (jobCatch.HandlerStart.OpCode != Mono.Cecil.Cil.OpCodes.Pop)
            throw new InvalidOperationException("CalcMostValuableHandPtnJob's catch no longer just drops the exception");
        jobCatch.HandlerStart.OpCode = Mono.Cecil.Cil.OpCodes.Call;
        jobCatch.HandlerStart.Operand = Helper("AIJobThrew", module.TypeSystem.Void, jobCatch.CatchType);

        var classify = module.GetType("Wizard.CardListsForReference").Methods.Single(m => m.Name == "TagClassification");
        var cl = classify.Body.GetILProcessor();
        var c0 = classify.Body.Instructions[0];
        cl.InsertBefore(c0, Mono.Cecil.Cil.Instruction.Create(Mono.Cecil.Cil.OpCodes.Ldarg_1));
        cl.InsertBefore(c0, Mono.Cecil.Cil.Instruction.Create(Mono.Cecil.Cil.OpCodes.Call,
            Helper("AICounters", module.TypeSystem.Void, classify.Parameters[0].ParameterType)));

        var play = ai.Methods.Single(m => m.Name == "AIPlayCard");
        Mono.Cecil.Rocks.MethodBodyRocks.SimplifyMacros(play.Body);
        found = Search(play);
        if (found.Previous is not { OpCode.Code: Mono.Cecil.Cil.Code.Ldloca, Operand: Mono.Cecil.Cil.VariableDefinition listVar }
            || found.Previous.Previous is not { OpCode.Code: Mono.Cecil.Cil.Code.Ldflda, Operand: Mono.Cecil.FieldReference actorField }
            || found.Previous.Previous.Previous is not { OpCode.Code: Mono.Cecil.Cil.Code.Ldloc, Operand: Mono.Cecil.Cil.VariableDefinition closure })
            throw new InvalidOperationException("AIPlayCard no longer finds its actor and targets the same way");
        var pp = play.Body.GetILProcessor();
        var at = found;
        foreach (var x in new[]
        {
            Mono.Cecil.Cil.Instruction.Create(Mono.Cecil.Cil.OpCodes.Ldloc, closure),
            Mono.Cecil.Cil.Instruction.Create(Mono.Cecil.Cil.OpCodes.Ldfld, actorField),
            Mono.Cecil.Cil.Instruction.Create(Mono.Cecil.Cil.OpCodes.Ldloc, listVar),
            Mono.Cecil.Cil.Instruction.Create(Mono.Cecil.Cil.OpCodes.Call, Helper("FillSelection", cardList, cardType, cardList)),
            Mono.Cecil.Cil.Instruction.Create(Mono.Cecil.Cil.OpCodes.Stloc, listVar),
        })
        {
            pp.InsertAfter(at, x);
            at = x;
        }
        Mono.Cecil.Rocks.MethodBodyRocks.OptimizeMacros(play.Body);
    }
}
