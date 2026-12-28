using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json.Nodes;

namespace OpenVerse.Engine;

public sealed class ShadowMirror : IDisposable
{
    const BindingFlags Pub = BindingFlags.Public | BindingFlags.Static;

    // The first call in a fresh context JITs the whole receive path, and running out prices the card off its printed
    // cost. The client waits 95s, so this is cheap
    public const int AnswerBudgetMs = 5_000;

    public string Name { get; }

    // The context is collectible, so without this reference the GC would unload the engine under a live match
    EngineContext? _ctx;
    Type? _host;
    MethodInfo? _boot, _create, _ingest, _verdict, _state, _close, _costOf, _cardIdOf, _answerConditions, _setDeckMirror;
    MethodInfo? _project, _projectMany, _cursor, _lastVerdict, _playByIntent, _consistency, _board, _createAfterMulligan;
    MethodInfo? _projectBeforeTurn, _cards, _answerConditionsFromTwin;
    // A dropped job is a hole in the board that every later answer is read off, so this has no cap
    readonly BlockingCollection<Action> _work = new();
    Thread? _worker;
    int _posted, _finished;
    int _stuckAt;
    bool _late;
    int _handle = -1;
    int _replayFailures;
    int _match;
    readonly ManualResetEventSlim _begun = new(true);

    public bool Ready { get; private set; }
    public string? Failure { get; private set; }
    public int Dropped { get; private set; }
    public int Timeouts { get; private set; }
    public int ReplayFailures => Volatile.Read(ref _replayFailures);
    public bool Live => _handle > 0;

    // A first TurnStart can come in right behind the Ready that queued Begin, before the board is live
    public bool WaitBegun(int timeoutMs) => _begun.Wait(timeoutMs);

    public ShadowMirror(string name) => Name = name;

    public bool Init(string cardMasterCsv)
    {
        if (Ready) return true;
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "OpenVerse.EngineHost.dll");
            if (!File.Exists(path)) { Failure = "OpenVerse.EngineHost.dll not present"; return false; }

            _ctx = new EngineContext(Name);
            _host = _ctx.LoadFromAssemblyPath(path).GetType("OpenVerse.EngineHost.ShadowMatch");
            if (_host is null) { Failure = "ShadowMatch not found in the host"; return false; }

            _boot = _host.GetMethod("Boot", Pub);
            _create = _host.GetMethod("Create", Pub);
            _ingest = _host.GetMethod("Ingest", Pub);
            _verdict = _host.GetMethod("Verdict", Pub);
            _state = _host.GetMethod("State", Pub);
            _close = _host.GetMethod("Close", Pub);
            // These are null-checked at each call site, so an older host DLL loses one answer and not the whole mirror
            _costOf = _host.GetMethod("CostOf", Pub);
            _cardIdOf = _host.GetMethod("CardIdOf", Pub);
            _answerConditions = _host.GetMethod("AnswerConditions", Pub);
            _answerConditionsFromTwin = _host.GetMethod("AnswerConditionsFromTwin", Pub);
            _setDeckMirror = _host.GetMethod("SetDeckMirror", Pub);
            _project = _host.GetMethod("Project", Pub);
            _projectMany = _host.GetMethod("ProjectMany", Pub);
            _projectBeforeTurn = _host.GetMethod("ProjectBeforeTurn", Pub);
            _cursor = _host.GetMethod("RandomCursor", Pub);
            _lastVerdict = _host.GetMethod("LastVerdict", Pub);
            _playByIntent = _host.GetMethod("PlayByIntent", Pub);
            _consistency = _host.GetMethod("Consistency", Pub);
            _board = _host.GetMethod("Board", Pub);
            _cards = _host.GetMethod("Cards", Pub);
            _createAfterMulligan = _host.GetMethod("CreateAfterMulligan", Pub);
            if (_boot is null || _create is null || _ingest is null || _verdict is null || _state is null || _close is null)
            {
                Failure = "the host is missing part of its surface";
                return false;
            }

            if (_boot.Invoke(null, [cardMasterCsv]) is not true) { Failure = HostError() ?? "boot failed"; return false; }

            _worker = new Thread(Drain) { IsBackground = true, Name = $"engine-{Name}" };
            _worker.Start();
            Ready = true;
            return true;
        }
        catch (Exception e) { Failure = e.InnerException?.Message ?? e.Message; return false; }
    }

    string? HostError() => _host?.GetProperty("LastError", Pub)?.GetValue(null) as string;

    void Drain()
    {
        foreach (var job in _work.GetConsumingEnumerable())
        {
            try { job(); } catch { /* A throw here would take the server down */ }
            finally { Interlocked.Increment(ref _finished); }
        }
    }

    // One slow answer can happen. After two, nobody waits again until the board is past what it hangs on
    public bool Stuck => Volatile.Read(ref _finished) < Volatile.Read(ref _stuckAt);

    void Missed()
    {
        if (_late) Volatile.Write(ref _stuckAt, Volatile.Read(ref _posted));
        _late = true;
    }

    bool Post(Action job)
    {
        if (!Ready) return false;
        Interlocked.Increment(ref _posted);
        if (_work.IsAddingCompleted is false && _work.TryAdd(job)) return true;
        Interlocked.Decrement(ref _posted);
        // unreachable while the queue is unbounded and open
        Dropped++;
        Console.WriteLine($"[{Name}] DROPPED a job ({Dropped} so far) - the board is now incomplete");
        return false;
    }

    public bool WaitIdle(int timeoutMs = 120_000)
    {
        var until = Environment.TickCount64 + timeoutMs;
        while (Volatile.Read(ref _finished) < Volatile.Read(ref _posted))
        {
            if (Environment.TickCount64 > until) return false;
            Thread.Sleep(10);
        }
        return true;
    }

    public void CatchUp(int timeoutMs)
    {
        if (!Stuck && !WaitIdle(timeoutMs)) Missed();
    }

    // playerHand and enemyHand are post-mulligan indices in position order. playerSwap is the idxList the client sent
    public void Begin(int seed, bool playerFirst, int[] playerDeck, int[] enemyDeck,
                      int[] playerHand, int[] enemyHand, Action<string> log,
                      int selfIdxSeed = -1, int oppoIdxSeed = -1,
                      int playerClan = 0, int enemyClan = 0, int playerSubClass = 10, int enemySubClass = 10,
                      int[]? playerSwap = null)
    {
        var afterMulligan = playerSwap is not null && _createAfterMulligan is not null;
        // An older host takes no leaders and keeps its boot pair
        object?[] args = afterMulligan
            ? [seed, playerFirst, playerDeck, enemyDeck, playerHand, playerSwap, enemyHand, playerClan, enemyClan, playerSubClass, enemySubClass, selfIdxSeed, oppoIdxSeed]
            : _create?.GetParameters().Length >= 10
            ? [seed, playerFirst, playerDeck, enemyDeck, playerHand, enemyHand, playerClan, enemyClan, playerSubClass, enemySubClass]
            : [seed, playerFirst, playerDeck, enemyDeck, playerHand, enemyHand];
        // cleared here and not in the job, so the relay never reads the last match's counts while this one is queued
        Interlocked.Increment(ref _match);
        Interlocked.Exchange(ref _replayFailures, 0);
        Dropped = 0;
        Timeouts = 0;
        _begun.Reset();
        Post(() =>
        {
            // Returning here instead would leave the previous match answering this one's questions
            if (_handle > 0)
            {
                log($"[{Name}] match {_handle} was never closed, evicting it");
                _close!.Invoke(null, [_handle]);
                _handle = -1;
            }
            _handle = (int)(afterMulligan ? _createAfterMulligan : _create)!.Invoke(null, args)!;
            log(_handle > 0
                ? $"[{Name}] observing, {(playerFirst ? "player" : "peer")} first{(args.Length > 6 ? $", leaders {playerClan} vs {enemyClan}" : "")}" +
                  (afterMulligan ? $", hand {string.Join(",", playerHand)} after returning [{string.Join(",", playerSwap!)}], opponent {string.Join(",", enemyHand)}" : "")
                : $"[{Name}] not started ({HostError()})");
            // CreateAfterMulligan already took the seeds, before StartBattle
            if (_handle > 0 && !afterMulligan && _setDeckMirror is not null && selfIdxSeed != -1
                && _setDeckMirror.Invoke(null, [_handle, selfIdxSeed, oppoIdxSeed]) is not true)
                log($"[{Name}] deck mirror not installed ({HostError()})");
        });
        if (!Post(_begun.Set)) _begun.Set();
    }

    // knownList under a key the client never reads, for ShadowMatch to build the cards no board holds yet
    public const string ShadowKnown = "shadowKnown";

    public void Observe(string uri, JsonObject body, bool isPlayer, Action<string> log)
    {
        if (!Ready) return;
        // Flatten on the relay thread, as it does not keep the node alive for the worker
        var flat = Flatten(body);
        // The actor's client never gets these back, and the stock receiver would apply them to the enemy side
        if (isPlayer)
        {
            if (flat.Remove("knownList", out var known)) flat[ShadowKnown] = known;
            if (flat.TryGetValue("uList", out var ul) && ul is List<object?> entries)
                foreach (var e in entries)
                    if (e is Dictionary<string, object?> d) d.Remove("cardId");
        }
        else if (flat.TryGetValue("knownList", out var known)) flat[ShadowKnown] = known;
        // so a failure queued by the last match is not counted on this one
        var match = Volatile.Read(ref _match);
        Post(() =>
        {
            if (_handle <= 0) return;
            var why = (string)_ingest!.Invoke(null, [_handle, uri, flat, isPlayer])!;
            if (why.Length > 0 && isPlayer && match == Volatile.Read(ref _match)) Interlocked.Increment(ref _replayFailures);
            if (why.Length > 0) log($"[{Name}] {uri} not applied - {why}");
        });
    }

    public bool TryPlayByIntent(int idx, List<object> targets, List<object> choices, out string why,
                                int timeoutMs = AnswerBudgetMs)
    {
        why = "no engine";
        if (!Ready || _handle <= 0 || _playByIntent is null) return false;
        var ok = Ask(_playByIntent, [_handle, idx, targets, choices], o => o as string ?? "", out why!, "",
                     timeoutMs, "intent play unanswered");
        why ??= "";
        return ok && why.Length == 0;
    }

    bool Ask<T>(MethodInfo? m, object?[] args, Func<object?, T> read, out T value, T missing, int timeoutMs, string what)
    {
        value = missing;
        if (!Ready || _handle <= 0 || m is null || Stuck) return false;
        var answer = missing;
        using var done = new ManualResetEventSlim(false);
        if (!Post(() =>
        {
            try { answer = read(m.Invoke(null, args)); }
            finally { done.Set(); }
        })) return false;
        if (!done.Wait(timeoutMs))
        {
            Timeouts++;
            Missed();
            Console.WriteLine($"[{Name}] TIMED OUT after {timeoutMs}ms ({Timeouts} so far) - {what}");
            return false;
        }
        _late = false;
        value = answer;
        return true;
    }

    public bool TryCostOf(bool isSelfPlayer, int idx, out int cost, int timeoutMs = AnswerBudgetMs) =>
        Ask(_costOf, [_handle, isSelfPlayer, idx], o => (int)o!, out cost, -1, timeoutMs,
            "falling back to a value the engine did not supply") && cost >= 0;

    public bool TryCardIdOf(bool isSelfPlayer, int idx, out int cardId, int timeoutMs = AnswerBudgetMs) =>
        Ask(_cardIdOf, [_handle, isSelfPlayer, idx], o => (int)o!, out cardId, 0, timeoutMs,
            "falling back to a value the engine did not supply") && cardId != 0;

    // six numbers separated by slashes
    public bool TryConsistency(out string code, int timeoutMs = AnswerBudgetMs) =>
        Ask(_consistency, [_handle], o => o as string ?? "", out code, "", timeoutMs, "consistency unanswered")
        && code.Length > 0;

    // RESULT_CODE as this board's own player sees it
    public bool TryResult(out int code, int timeoutMs = AnswerBudgetMs) =>
        Ask(_verdict, [_handle], o => (int)o!, out code, 0, timeoutMs, "result unanswered") && code != 0;

    // "self.life=20" lines
    public bool TryBoard(out string text, int timeoutMs = AnswerBudgetMs) =>
        Ask(_board, [_handle], o => o as string ?? "", out text, "", timeoutMs, "board unanswered") && text.Length > 0;

    // keyed "zone.idx.key"
    public bool TryCards(bool isSelfPlayer, out Dictionary<string, string> cards, int timeoutMs = AnswerBudgetMs) =>
        Ask(_cards, [_handle, isSelfPlayer], o => o is System.Collections.IDictionary d
                ? d.Keys.Cast<object>().ToDictionary(k => (string)k, k => d[k] as string ?? "") : new Dictionary<string, string>(),
            out cards, new Dictionary<string, string>(), timeoutMs, "cards unanswered") && cards.Count > 0;

    // Runs then on the worker, so nothing waits on it. A side is null once the board holds another match or cannot answer
    public bool ReadCardsLater(Action<Dictionary<string, string>?, Dictionary<string, string>?> then)
    {
        if (!Ready || _cards is not { } cards) return false;
        var match = Volatile.Read(ref _match);
        return Post(() =>
        {
            Dictionary<string, string>? Read(bool isSelf) =>
                _handle > 0 && match == Volatile.Read(ref _match) && cards.Invoke(null, [_handle, isSelf]) is System.Collections.IDictionary { Count: > 0 } d
                    ? d.Keys.Cast<object>().ToDictionary(k => (string)k, k => d[k] as string ?? "") : null;
            then(Read(true), Read(false));
        });
    }

    // A spec it cannot evaluate has no row. fromTwin needs a board that has already played the message
    public bool TryConditionAnswers(bool isSelfPlayer, int cardIdx, JsonArray specs, out JsonArray entries,
                                    int timeoutMs = AnswerBudgetMs, bool fromTwin = false)
    {
        entries = new JsonArray();
        var answer = fromTwin ? _answerConditionsFromTwin ?? _answerConditions : _answerConditions;
        if (!Ready || _handle <= 0 || answer is null || specs.Count == 0) return false;
        // Flatten here, as the worker must not touch nodes the relay still owns
        var flat = specs.Select(n => (object?)(n is JsonObject o ? Flatten(o) : null)).Where(x => x is not null).ToList();
        if (flat.Count == 0) return false;

        if (!Ask(answer, [_handle, isSelfPlayer, cardIdx, flat], o => o as List<object>,
                 out var rows, null, timeoutMs, "conditions unanswered") || rows is null)
            return false;

        foreach (var r in rows)
            if (r is Dictionary<string, object?> d)
                entries.Add(Unflatten(d));
        return entries.Count > 0;
    }

    public bool TryProject(bool isSelfPlayer, int idx, out JsonObject entry, int timeoutMs = AnswerBudgetMs)
    {
        entry = new JsonObject();
        if (!Ask(_project, [_handle, isSelfPlayer, idx], o => o as System.Collections.IDictionary,
                 out var d, null, timeoutMs, "card not projected") || d is null || d.Count == 0)
            return false;
        entry = ToJson(d);
        return true;
    }

    public bool TryProjectMany(bool isSelfPlayer, IEnumerable<int> idxs, out Dictionary<int, JsonObject> entries,
                               int timeoutMs = AnswerBudgetMs)
    {
        entries = new Dictionary<int, JsonObject>();
        var want = idxs.Distinct().ToList();
        if (want.Count == 0) return true;
        if (_projectMany is null)
        {
            foreach (var ix in want)
                if (TryProject(isSelfPlayer, ix, out var one, timeoutMs)) entries[ix] = one;
            return entries.Count > 0;
        }
        if (!Ask(_projectMany, [_handle, isSelfPlayer, want.Cast<object>().ToList()], o => o as System.Collections.IDictionary,
                 out var all, null, timeoutMs, "cards not projected") || all is null)
            return false;
        foreach (System.Collections.DictionaryEntry kv in all)
            if (kv.Value is System.Collections.IDictionary d && d.Count > 0) entries[Convert.ToInt32(kv.Key)] = ToJson(d);
        return true;
    }

    // true with null entries where the host kept no board from before the turn, which is no reason to turn the twin off
    public bool TryProjectBeforeTurn(bool isSelfPlayer, IEnumerable<int> idxs, out Dictionary<int, JsonObject>? entries,
                                     int timeoutMs = AnswerBudgetMs)
    {
        entries = null;
        if (_projectBeforeTurn is null) return Ready;
        var want = idxs.Distinct().Cast<object>().ToList();
        if (!Ask(_projectBeforeTurn, [_handle, isSelfPlayer, want], o => o as System.Collections.IDictionary,
                 out var all, null, timeoutMs, "cards before the turn not projected"))
            return false;
        if (all is null) return true;
        entries = new Dictionary<int, JsonObject>();
        foreach (System.Collections.DictionaryEntry kv in all)
            if (kv.Value is System.Collections.IDictionary d && d.Count > 0) entries[Convert.ToInt32(kv.Key)] = ToJson(d);
        return true;
    }

    static JsonObject ToJson(System.Collections.IDictionary d)
    {
        var entry = new JsonObject();
        foreach (System.Collections.DictionaryEntry kv in d)
            entry[(string)kv.Key] = kv.Value switch
            {
                null => null,
                string text => JsonValue.Create(text),
                var v => JsonValue.Create(Convert.ToInt32(v)),
            };
        return entry;
    }

    // the check that writes ConductError on a real client
    public bool TryLastVerdict(out string verdict, out bool passed, int timeoutMs = AnswerBudgetMs)
    {
        passed = true;
        var ok = Ask(_lastVerdict, [_handle], o => o as string ?? "", out verdict!, "", timeoutMs, "verdict unread");
        verdict ??= "";
        passed = !verdict.StartsWith("FAIL", StringComparison.Ordinal);
        return ok && verdict.Length > 0;
    }

    // the shared StableRandom cursor, or -1. A receiver's spin is the actor's delta minus its own
    public bool TryRandomCursor(out int cursor, int timeoutMs = AnswerBudgetMs) =>
        Ask(_cursor, [_handle], o => (int)o!, out cursor, -1, timeoutMs, "cursor unread") && cursor >= 0;

    static JsonObject Unflatten(Dictionary<string, object?> d)
    {
        var o = new JsonObject();
        foreach (var (k, v) in d) o[k] = v is null ? null : JsonValue.Create(v);
        return o;
    }

    public void CompareCost(bool isSelfPlayer, int idx, int? relayCost, Action<string> log)
    {
        if (!Ready || _handle <= 0 || _costOf is null) return;
        Post(() =>
        {
            if (_handle <= 0) return;
            var live = (int)_costOf.Invoke(null, [_handle, isSelfPlayer, idx])!;
            if (live < 0) return;
            if (relayCost is null) log($"cost idx={idx}: relay said nothing, engine says {live}");
            else if (relayCost != live) log($"cost idx={idx}: relay {relayCost} vs engine {live}  DISAGREE");
        });
    }

    public void End(Action<int, string> report)
    {
        Post(() =>
        {
            if (_handle <= 0) return;
            try { report((int)_verdict!.Invoke(null, [_handle])!, (string)_state!.Invoke(null, [_handle])!); }
            finally { _close!.Invoke(null, [_handle]); _handle = -1; }
        });
    }

    public void Dispose()
    {
        if (!Ready) return;
        End((_, _) => { });
        WaitIdle(5_000);
        _work.CompleteAdding();
        _worker?.Join(5_000);
        Ready = false;
        // The context is not unloaded on purpose. Every cached MethodInfo would have to go first, and a half-unloaded
        // one dies mid-answer with no exception
    }

    // BCL collections cross the net10/net48 line unchanged, JSON nodes do not
    internal static Dictionary<string, object?> Flatten(JsonObject o)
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
