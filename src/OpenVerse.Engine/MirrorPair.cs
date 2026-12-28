using System.Text.Json.Nodes;

namespace OpenVerse.Engine;

// one engine per client, since _stableRandomOnlySelf is per client, a receiver's spin needs its own draw count, and
// OperateReceiveChecker hardcodes BattleEnemy
public sealed class MirrorPair : IDisposable
{
    // NetworkUserInfoData.DUMMY_CARD_ID, what the client makes up for a deck it was never told. A card with a Last
    // Word, like 100111010, would fire it here and never on the client
    public const int Dummy = 100011010;
    public const int DeckSize = 40;

    public ShadowMirror A { get; }
    public ShadowMirror B { get; }

    public bool Ready => A.Ready && B.Ready;
    public bool Stuck => A.Stuck || B.Stuck;
    public string? Failure => A.Failure ?? B.Failure;

    MirrorPair(ShadowMirror a, ShadowMirror b) { A = a; B = b; }

    public static MirrorPair Boot(string cardMasterCsv, string name = "pair")
    {
        var a = new ShadowMirror($"{name}-A");
        var b = new ShadowMirror($"{name}-B");
        var second = Task.Run(() => b.Init(cardMasterCsv));
        a.Init(cardMasterCsv);
        second.Wait();
        return new MirrorPair(a, b);
    }

    static int[] Dummies() => Enumerable.Repeat(Dummy, DeckSize).ToArray();

    public void Begin(int seed, bool aFirst, int[] aDeck, int[] bDeck, int[] aHand, int[] bHand, Action<string> log,
                      int aIdxSeed = -1, int bIdxSeed = -1,
                      int aClan = 0, int bClan = 0, int aSubClass = 10, int bSubClass = 10,
                      int[]? aSwap = null, int[]? bSwap = null)
    {
        // dummies because that is all its client knows, except the leader from oppoInfo. playerFirst is viewpoint-relative
        A.Begin(seed, aFirst, aDeck, Dummies(), aHand, bHand, log, aIdxSeed, bIdxSeed, aClan, bClan, aSubClass, bSubClass, aSwap);
        B.Begin(seed, !aFirst, bDeck, Dummies(), bHand, aHand, log, bIdxSeed, aIdxSeed, bClan, aClan, bSubClass, aSubClass, bSwap);
    }

    // opt-in until measured
    public static bool IntentDriven =>
        Environment.GetEnvironmentVariable("OPENVERSE_ENGINE_INTENT")?.Trim().ToLowerInvariant() is "1" or "true" or "on";

    // Each board plays its own client's messages as sent, and takes the peer's as that client was handed them
    public static bool TwinDriven =>
        Environment.GetEnvironmentVariable("OPENVERSE_ENGINE_TWIN")?.Trim().ToLowerInvariant() is not ("0" or "false" or "off");

    public void Observe(string uri, JsonObject body, bool fromA, Action<string> log, JsonObject? asSent = null, JsonObject? delivered = null)
    {
        var actor = Actor(fromA);
        // A twin actor already played it in ObserveActor
        if (TwinDriven) { if (asSent is null) actor.Observe(uri, body, isPlayer: true, log); }
        else if (!IntentDriven || !DroveOwnPlay(actor, uri, body, log))
            actor.Observe(uri, body, isPlayer: true, log);
        // The peer board runs the stock receiver, so it needs the exact shape its client was handed
        Receiver(fromA).Observe(uri, delivered ?? body, isPlayer: false, log);
    }

    // waited on so the next question sees the play done. After an unanswered snapshot the questions queue behind it anyway
    public void ObserveActor(string uri, JsonObject asSent, bool fromA, Action<string> log, bool wait = true)
    {
        Actor(fromA).Observe(uri, asSent, isPlayer: true, log);
        if (wait) Actor(fromA).CatchUp(10_000);
    }

    // The turn handoff reaches only the client taking the turn and is never relayed
    public void ObserveJudge(bool takerIsA, JsonObject body, Action<string> log)
    {
        if (TwinDriven) (takerIsA ? A : B).Observe("Judge", body, isPlayer: false, log);
    }

    static bool DroveOwnPlay(ShadowMirror actor, string uri, JsonObject body, Action<string> log)
    {
        if (uri != "PlayActions") return false;
        if (body["playIdx"]?.GetValue<int>() is not int idx || idx <= 0) return false;

        var targets = Idxs(body["targetList"]).Concat(Idxs(body["oppoTargetList"])).Cast<object>().ToList();
        var choices = Idxs(body["choiceIdList"]).Cast<object>().ToList();
        if (actor.TryPlayByIntent(idx, targets, choices, out var why)) return true;
        log($"[{actor.Name}] could not play idx={idx} by intent ({why}); falling back to the receive path");
        return false;
    }

    static List<int> Idxs(JsonNode? n) => n is not JsonArray a ? [] :
        [.. a.Select(e => e is JsonObject o ? o["idx"]?.GetValue<int>() ?? -1 : e?.GetValue<int>() ?? -1).Where(i => i > 0)];

    public ShadowMirror Actor(bool fromA) => fromA ? A : B;
    public ShadowMirror Receiver(bool fromA) => fromA ? B : A;

    // Do not withhold a refused message. The actor has already committed, so the peer would lack the card for good
    public bool PeerRefusedLast(bool fromA, out string verdict)
    {
        verdict = "";
        return Ready && Receiver(fromA).TryLastVerdict(out verdict, out var passed) && !passed;
    }

    // The client's spin only goes forward, so a negative delta cannot be sent
    public bool TrySpin(bool fromA, out int spin)
    {
        spin = 0;
        if (!Ready) return false;
        if (!Actor(fromA).TryRandomCursor(out var actor) || !Receiver(fromA).TryRandomCursor(out var receiver))
            return false;
        spin = actor - receiver;
        return spin >= 0;
    }

    public bool TryConsistency(bool fromA, out string code) => Actor(fromA).TryConsistency(out code);

    // Codes come in pairs, a win on an odd number and the matching loss right behind it
    public static int Reverse(int code) => code % 2 == 1 ? code + 1 : code - 1;

    public bool TryProject(bool fromA, int idx, out JsonObject entry) =>
        Actor(fromA).TryProject(isSelfPlayer: true, idx, out entry);

    public bool TryProjectMany(bool fromA, IEnumerable<int> idxs, out Dictionary<int, JsonObject> entries) =>
        Actor(fromA).TryProjectMany(isSelfPlayer: true, idxs, out entries);

    public bool TryProjectBeforeTurn(bool fromA, IEnumerable<int> idxs, out Dictionary<int, JsonObject>? entries) =>
        Actor(fromA).TryProjectBeforeTurn(isSelfPlayer: true, idxs, out entries);

    // then runs on whichever board's worker gets there last. A side that could not be read is null
    public void ReadCardsLater(Action<PeerCards> then)
    {
        var got = new Dictionary<string, string>?[4];
        var left = 2;
        void One(int at, Dictionary<string, string>? self, Dictionary<string, string>? enemy)
        {
            (got[at], got[at + 1]) = (self, enemy);
            if (Interlocked.Decrement(ref left) == 0) then(new PeerCards(got[0], got[1], got[2], got[3]));
        }
        if (!A.ReadCardsLater((s, e) => One(0, s, e))) One(0, null, null);
        if (!B.ReadCardsLater((s, e) => One(2, s, e))) One(2, null, null);
    }

    public void End(Action<string, int, string> report)
    {
        A.End((code, state) => report(A.Name, code, state));
        B.End((code, state) => report(B.Name, code, state));
    }

    public bool WaitIdle(int timeoutMs = 120_000) => A.WaitIdle(timeoutMs) && B.WaitIdle(timeoutMs);

    public void Dispose() { A.Dispose(); B.Dispose(); }
}

public sealed record PeerCards(Dictionary<string, string>? ASelf, Dictionary<string, string>? AEnemy,
                               Dictionary<string, string>? BSelf, Dictionary<string, string>? BEnemy);
