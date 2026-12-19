using System.Collections.Immutable;
using System.Reflection;
using System.Text.Json.Nodes;
using OpenVerse.Battle;
using OpenVerse.Common;
using OpenVerse.Engine;

namespace OpenVerse.Tests;

public class PeerCheckTests
{
    const int Falconer = 108131030;    // 歴戦の鷹匠, attaches to its owner's hand
    const int Jo = 800443030;          // 熱血の竜教師・ジョー crystallized, powers up its owner's deck
    const int Gambein = 128421020;     // 貫禄のドラゴニュート・ガンベイン, the same
    const int Drake = 120441020;       // 焦熱の竜翼・ドラーク, no deck powerup

    static readonly Dictionary<int, CardCost> Cards = new()
    {
        [Falconer] = new CardCost(3, 0, 2, 2, TargetsHand: true),
        [Jo] = new CardCost(1, 0, 1, 1, DeckPowerup: true),
        [Gambein] = new CardCost(6, 0, 5, 5, DeckPowerup: true),
        [Drake] = new CardCost(6, 0, 4, 4),
    };

    static string Classify(string key, string own, string seen, PeerCheck.Facts? facts = null,
                           Dictionary<string, string>? ownSide = null, Dictionary<string, string>? seenSide = null,
                           int message = 9, IReadOnlySet<int>? compared = null)
    {
        ownSide ??= new() { [key] = own };
        seenSide ??= new() { [key] = seen };
        return PeerCheck.Classify(new PeerCheck.Diff("A", key, own, seen), ownSide, seenSide, facts ?? PeerCheck.Facts.None, Cards,
                                  message, compared ?? Enumerable.Range(1, message - 1).ToHashSet());
    }

    static PeerCheck.Facts Named(int idx, int cardId, int? cost, int? was = null, int message = 5) =>
        PeerCheck.Facts.None with { Named = ImmutableDictionary<int, PeerCheck.Naming>.Empty.Add(idx, new(cardId, cost, was, message)) };

    static PeerCheck.Facts Turned(PeerCheck.Facts facts, int idx, int cardId, int message) =>
        facts with { Turned = ImmutableDictionary<int, (int, int)>.Empty.Add(idx, (cardId, message)) };

    [Fact]
    public void TheCardRuleIsTheSelfPlayOne()
    {
        var own = new Dictionary<string, string>
        {
            ["leader.0.life"] = "20", ["field.3.atk"] = "2", ["hand.5.id"] = "100111010", ["cemetery.order"] = "4 9 12",
        };
        var seen = new Dictionary<string, string> { ["leader.0.life"] = "20", ["cemetery.order"] = "4 ? 12" };
        var diffs = PeerCheck.Compare("A", own, seen, out var compared);
        // The receiver has to hold every board card, but not a hand card it never learned
        Assert.Equal(new PeerCheck.Diff("A", "field.3.atk", "2", null), Assert.Single(diffs));
        Assert.Equal(3, compared);
        Assert.Equal("A|field.3.atk|2|", diffs[0].Id);

        seen["cemetery.order"] = "4 ?";
        Assert.Contains(PeerCheck.Compare("A", own, seen, out _), d => d.Key == "cemetery.order");
    }

    [Theory]
    [InlineData("cemetery.5.buffs", "", "120441020:Skill_powerup:0", "K4 grave buffs")]
    [InlineData("banish.5.buffs", "", "120441020:Skill_powerup:0", "K4 grave buffs")]
    [InlineData("cemetery.5.buffs", "120441020:Skill_powerup:0", "", "unexplained")]
    [InlineData("hand.41.attach", "", "108131030:Skill_attach_skill/when_evolve", "K4 private attach")]
    [InlineData("hand.41.skills", "Skill_none/none", "Skill_killer/when_change_inplay@108131030,Skill_none/none", "K4 private attach")]
    [InlineData("hand.41.buffs.order", "", "108131030:Skill_attach_skill:1", "K4 private attach")]
    [InlineData("hand.41.buffs", "", "120441020:Skill_attach_skill:1", "unexplained")]
    [InlineData("field.41.attach", "", "108131030:Skill_attach_skill/when_evolve", "unexplained")]
    [InlineData("field.3.buffLifeCount", "2", "1", "K4 buffLifeCount")]
    [InlineData("field.3.buffLifeCount", "1", "2", "unexplained")]
    [InlineData("hand.26.buffs.all", "124324010:Skill_cost_change:0,124324010:Skill_cost_change:0,124324010:Skill_cost_change:0",
                "124324010:Skill_cost_change:0", "cost_change BuffInfo")]
    [InlineData("hand.26.buffs.all", "", "113224010:Skill_cost_change:0,108131030:Skill_attach_skill:1", "cost_change BuffInfo")]
    [InlineData("hand.26.buffs.all", "", "113224010:Skill_cost_change:0,120441020:Skill_attach_skill:0", "unexplained")]
    public void EachKnownKindHasItsClass(string key, string own, string seen, string expected) =>
        Assert.Equal(expected, Classify(key, own, seen));

    [Fact]
    public void AFusedCardsBuffsAreKnown()
    {
        var fused = PeerCheck.Facts.None with { Fused = [7] };
        Assert.Equal("K4 fusion", Classify("hand.7.buffs", "", "120441020:Skill_powerup:0", fused));
        Assert.Equal("K4 fusion", Classify("hand.7.buffCount", "0", "1", fused));
        Assert.Equal("unexplained", Classify("hand.7.atk", "1", "2", fused));
        Assert.Equal("unexplained", Classify("hand.8.buffCount", "0", "1", fused));
    }

    static readonly Dictionary<string, string> OwnNine = new() { ["hand.9.id"] = "111", ["hand.9.cost"] = "2" };
    static readonly Dictionary<string, string> SeenNine = new() { ["hand.9.id"] = "222", ["hand.9.cost"] = "5" };

    static string Nine(string key, PeerCheck.Facts? facts, int message = 9, IReadOnlySet<int>? compared = null) =>
        Classify(key, OwnNine[key], SeenNine[key], facts, OwnNine, SeenNine, message, compared);

    [Fact]
    public void ACardThatChangedInHandIsKnownByItsId()
    {
        Assert.Equal("N5 changed in hand", Nine("hand.9.id", Named(9, 222, null)));
        Assert.Equal("N5 changed in hand", Nine("hand.9.cost", Named(9, 222, null)));
        Assert.Equal("unexplained", Nine("hand.9.id", Named(9, 333, null)));
        Assert.Equal("unexplained", Nine("hand.9.cost", Named(9, 333, null)));
        Assert.Equal("unexplained", Nine("hand.9.id", null));
        // The comparison right after the naming did not run, so the difference may have been there all along
        Assert.Equal("unexplained", Nine("hand.9.id", Named(9, 222, null), compared: new HashSet<int> { 4, 6, 7, 8 }));
    }

    // The naming is read off the owner before its message plays, so the one change it can miss is the message's own
    [Fact]
    public void ADifferenceRightAfterTheNamingIsUnexplained()
    {
        var named = Named(9, 222, null, message: 9);
        Assert.Equal("unexplained", Nine("hand.9.id", named));
        Assert.Equal("unexplained", Nine("hand.9.cost", named));
        Assert.Equal("N5 changed in hand", Nine("hand.9.id", Turned(named, 9, 111, 9)));
        Assert.Equal("N5 changed in hand", Nine("hand.9.cost", Turned(named, 9, 111, 9)));
        Assert.Equal("unexplained", Nine("hand.9.id", Turned(named, 9, 333, 9)));
        Assert.Equal("unexplained", Nine("hand.9.id", Turned(named, 9, 111, 8)));
    }

    [Fact]
    public void ACostIsKnownByWhatTheRelayLastStated()
    {
        Assert.Equal("cost not stated", Classify("cemetery.18.cost", "26", "30"));
        Assert.Equal("cost not stated", Classify("hand.13.cost", "3", "2", Named(13, 101334020, null)));
        Assert.Equal("cost lasting", Classify("cemetery.13.cost", "3", "2", Named(13, 101334020, 2, was: 0)));
        Assert.Equal("cost pin", Classify("hand.13.cost", "3", "2", Named(13, 101334020, 2)));
        Assert.Equal("unexplained", Classify("hand.13.cost", "3", "2", Named(13, 101334020, 2), compared: new HashSet<int>()));
        Assert.Equal("unexplained", Classify("hand.13.cost", "3", "4", Named(13, 101334020, 2)));
        Assert.Equal("unexplained", Classify("cemetery.13.cost", "3", "2", Named(13, 101334020, 2)));
        Assert.Equal("unexplained", Classify("field.13.cost", "3", "2"));
    }

    // Only a lasting price may differ from the owner's when it is stated
    [Fact]
    public void APriceOffRightAfterItWasStatedIsUnexplained()
    {
        Assert.Equal("unexplained", Classify("hand.13.cost", "3", "2", Named(13, 101334020, 2, message: 9)));
        Assert.Equal("cost lasting", Classify("hand.13.cost", "0", "2", Named(13, 101334020, 2, was: 0, message: 9)));
        Assert.Equal("cost lasting", Classify("cemetery.13.cost", "0", "2", Named(13, 101334020, 2, was: 0, message: 9)));
        Assert.Equal("unexplained", Classify("hand.13.cost", "1", "2", Named(13, 101334020, 2, was: 0, message: 9)));
    }

    [Fact]
    public void ALastingPriceMovedByTheSameMessageOnBothSidesIsStillOne()
    {
        Assert.Equal("cost lasting", Classify("hand.38.cost", "0", "1", Named(38, 113131020, 2, was: 1, message: 9)));
        Assert.Equal("unexplained", Classify("hand.38.cost", "0", "2", Named(38, 113131020, 2, was: 1, message: 9)));
        Assert.Equal("unexplained", Classify("hand.38.cost", "1", "1", Named(38, 113131020, 2, was: 1, message: 9)));
        Assert.Equal("unexplained", Classify("hand.38.cost", "0", "1", Named(38, 113131020, 2, was: 1, message: 5)));
    }

    [Fact]
    public void ADeckPowerupTheOwnerNeverGaveIsKnown()
    {
        var own = new Dictionary<string, string> { ["hand.14.life"] = "1", ["hand.14.buffs.all"] = "", ["hand.14.atk"] = "1" };
        var seen = new Dictionary<string, string>
        {
            ["hand.14.life"] = "7", ["hand.14.buffs.all"] = $"{Gambein}:Skill_powerup:0,{Jo}:Skill_powerup:0", ["hand.14.atk"] = "1",
        };
        Assert.Equal("N3 deck powerup", Classify("hand.14.life", "1", "7", null, own, seen));
        Assert.Equal("N3 deck powerup", Classify("hand.14.buffs.all", own["hand.14.buffs.all"], seen["hand.14.buffs.all"], null, own, seen));
        Assert.Equal("unexplained", Classify("hand.14.clan", "1", "2", null, own, seen));

        // A grave card keeps only its stated buffs
        var gone = new Dictionary<string, string> { ["banish.12.life"] = "4", ["banish.12.buffs"] = "" };
        var gotGone = new Dictionary<string, string> { ["banish.12.life"] = "7", ["banish.12.buffs"] = $"{Jo}:Skill_powerup:0" };
        Assert.Equal("N3 deck powerup", Classify("banish.12.life", "4", "7", null, gone, gotGone));

        seen["hand.14.buffs.all"] += $",{Drake}:Skill_powerup:0";
        Assert.Equal("unexplained", Classify("hand.14.life", "1", "7", null, own, seen));
    }

    [Fact]
    public void TheMessageSaysWhatTheRelayToldThePeer()
    {
        var delivered = JsonNode.Parse("""
            {"playIdx":5,"type":40,
             "knownList":[{"idx":5,"cardId":111,"isSelf":0,"cost":3},{"idx":6,"cardId":222,"isSelf":0},{"idx":9,"cardId":333,"isSelf":1,"cost":1}],
             "uList":[{"idxList":[7],"cardId":444,"isSelf":1,"from":0,"to":30},{"idxList":[8],"cardId":555,"isSelf":0}],
             "orderList":[{"fusion":{"isSelf":1,"ingredients":[11,12]}},
                          {"metamorphose":{"idx":[13],"isSelf":1,"after":{"cardId":666}}},{"metamorphose":{"idx":[14],"isSelf":0,"after":{"cardId":777}}}]}
            """)!.AsObject();
        var facts = PeerCheck.Learn(PeerCheck.Facts.None, delivered, new Dictionary<int, (int, int)> { [5] = (3, 4) }, 2);
        Assert.Equal(new PeerCheck.Naming(111, 3, 4, 2), facts.Named[5]);
        Assert.Equal(new PeerCheck.Naming(222, null, null, 2), facts.Named[6]);
        Assert.Equal(new PeerCheck.Naming(444, null, null, 2), facts.Named[7]);
        Assert.False(facts.Named.ContainsKey(8));
        Assert.False(facts.Named.ContainsKey(9));
        Assert.Equal(new[] { 5, 6, 11, 12 }, facts.Fused.Order());
        Assert.Equal(13, Assert.Single(facts.Turned).Key);
        Assert.Equal((666, 2), facts.Turned[13]);

        var again = PeerCheck.Learn(facts, JsonNode.Parse("""{"knownList":[{"idx":5,"cardId":111,"isSelf":0}]}""")!.AsObject(),
                                    new Dictionary<int, (int, int)>(), 3);
        Assert.Equal(new PeerCheck.Naming(111, null, null, 3), again.Named[5]);
        Assert.Same(again, PeerCheck.Learn(again, JsonNode.Parse("""{"turnState":0}""")!.AsObject(), new Dictionary<int, (int, int)>(), 4));
    }

    [Fact]
    public void APrintedLastingPriceLeftOutIsStillALastingPrice()
    {
        var bare = JsonNode.Parse("""{"knownList":[{"idx":13,"cardId":101334020,"isSelf":0},{"idx":14,"cardId":222,"isSelf":0}]}""")!.AsObject();
        var facts = PeerCheck.Learn(PeerCheck.Facts.None, bare, new Dictionary<int, (int, int)> { [13] = (5, 3) }, 9);
        Assert.Equal(new PeerCheck.Naming(101334020, 5, 3, 9), facts.Named[13]);
        Assert.Equal(new PeerCheck.Naming(222, null, null, 9), facts.Named[14]);

        Assert.Equal("cost lasting", Classify("hand.13.cost", "3", "5", facts));
        Assert.Equal("cost lasting", Classify("cemetery.13.cost", "3", "5", facts));
        Assert.Equal("unexplained", Classify("hand.13.cost", "4", "5", facts));
        Assert.Equal("cost not stated", Classify("hand.14.cost", "1", "2", facts));

        // A price the entry carried is not the one the note was for
        var other = JsonNode.Parse("""{"knownList":[{"idx":13,"cardId":101334020,"isSelf":0,"cost":2}]}""")!.AsObject();
        Assert.Equal(new PeerCheck.Naming(101334020, 2, null, 9),
                     PeerCheck.Learn(PeerCheck.Facts.None, other, new Dictionary<int, (int, int)> { [13] = (5, 3) }, 9).Named[13]);
    }

    [Fact]
    public void ABuffLifeCountGoesWithTheBuffItCameWith()
    {
        const string key = "field.6.buffLifeCount";
        var own = new Dictionary<string, string> { [key] = "1", ["field.6.buffs.all"] = "117211010:Skill_powerup:0" };
        var seen = new Dictionary<string, string> { [key] = "0", ["field.6.buffs.all"] = "" };
        Assert.Equal("unexplained", Classify(key, "1", "0", null, own, seen));
        seen["field.6.buffs.all"] = own["field.6.buffs.all"];
        Assert.Equal("K4 buffLifeCount", Classify(key, "1", "0", null, own, seen));
    }

    // GiveSkill files エレノア's token_draw reminder on its owner's side only
    [Theory]
    [InlineData("103311040:Skill_shield:0,121341020:Skill_attach_skill:1,129321020:Skill_token_draw:0",
                "103311040:Skill_shield:0,121341020:Skill_attach_skill:1", "K4 individual-id reminder")]
    [InlineData("129321020:Skill_summon_token:0", "", "K4 individual-id reminder")]
    [InlineData("121341020:Skill_attach_skill:1", "121341020:Skill_attach_skill:1,129321020:Skill_token_draw:0", "unexplained")]
    [InlineData("129321020:Skill_token_draw:0,117211010:Skill_powerup:0", "", "unexplained")]
    public void AnIndividualIdReminderIsTheOwnersAlone(string own, string seen, string expected) =>
        Assert.Equal(expected, Classify("leader.0.buffs.all", own, seen));

    [Fact]
    public void AnAddNamesTheCardToo()
    {
        var added = JsonNode.Parse("""
            {"orderList":[{"add":{"idx":[44],"isSelf":1,"card":{"cardId":900312010}}},{"add":{"idx":[45],"isSelf":0,"card":{"cardId":900312010}}},
                          {"add":{"idx":[46],"isSelf":1,"card":{"cardId":900314030}}}],
             "knownList":[{"idx":46,"cardId":900314030,"isSelf":0,"cost":1}]}
            """)!.AsObject();
        var facts = PeerCheck.Learn(PeerCheck.Facts.None, added, new Dictionary<int, (int, int)>(), 3);
        Assert.Equal(new PeerCheck.Naming(900312010, null, null, 3), facts.Named[44]);
        Assert.False(facts.Named.ContainsKey(45));
        Assert.Equal(new PeerCheck.Naming(900314030, 1, null, 3), facts.Named[46]);

        var own = new Dictionary<string, string> { ["hand.44.id"] = "900314030", ["hand.44.cost"] = "2" };
        var seen = new Dictionary<string, string> { ["hand.44.id"] = "900312010", ["hand.44.cost"] = "1" };
        Assert.Equal("N5 changed in hand", Classify("hand.44.id", "900314030", "900312010", facts, own, seen));
        Assert.Equal("N5 changed in hand", Classify("hand.44.cost", "2", "1", facts, own, seen));
    }

    [Fact]
    public void ACardTheReceiverGaveIsNamedByItsAdd()
    {
        var gave = JsonNode.Parse("""
            {"orderList":[{"add":{"idx":[45],"isSelf":0,"card":{"cardId":900312010}}},{"add":{"idx":[46],"isSelf":1,"card":{"cardId":900314030}}}]}
            """)!.AsObject();
        var facts = PeerCheck.LearnGiven(PeerCheck.Facts.None, gave, 3);
        Assert.Equal(new PeerCheck.Naming(900312010, null, null, 3), Assert.Single(facts.Named).Value);
        Assert.Same(facts, PeerCheck.LearnGiven(facts, JsonNode.Parse("""{"turnState":0}""")!.AsObject(), 4));

        var own = new Dictionary<string, string> { ["hand.45.id"] = "900314030", ["hand.45.cost"] = "2" };
        var seen = new Dictionary<string, string> { ["hand.45.id"] = "900312010", ["hand.45.cost"] = "1" };
        Assert.Equal("N5 changed in hand", Classify("hand.45.id", "900314030", "900312010", facts, own, seen));
        Assert.Equal("unexplained", Classify("hand.45.id", "900314030", "900312010", null, own, seen));
    }

    [Fact]
    public void ACardTurnedBackGoesToTheBaseOfWhatItWasNamed()
    {
        var own = new Dictionary<string, string> { ["hand.6.id"] = "100414020" };
        var seen = new Dictionary<string, string> { ["hand.6.id"] = "119424010" };
        var bases = new Dictionary<int, int> { [715424010] = 119424010, [119424010] = 119424010 };
        string Of(PeerCheck.Facts facts, IReadOnlyDictionary<int, int>? b) =>
            PeerCheck.Classify(new PeerCheck.Diff("B", "hand.6.id", "100414020", "119424010"), own, seen, facts, Cards, 21,
                               Enumerable.Range(1, 20).ToHashSet(), b);
        var named = Named(6, 715424010, null, message: 21);
        Assert.Equal("N5 changed in hand", Of(Turned(named, 6, 100414020, 21), bases));
        Assert.Equal("unexplained", Of(Turned(named, 6, 100414020, 21), null));
        Assert.Equal("unexplained", Of(Named(6, 715424010, null, message: 5), bases));
    }

    [Theory]
    [InlineData("character=me&target=hand&card_type=all", true)]
    [InlineData("character=me&target=hand_other_self&card_type=unit&select_count=1", true)]
    [InlineData("character=me&target=self,character=op&target=hand&card_type=spell", true)]
    [InlineData("skill=(skill:powerup)(timing:when_play)(target:character=me&target=hand)(option:none)", true)]
    [InlineData("character=me&target=hand_self&card_type=all", false)]
    [InlineData("character=both&target=in_hand&card_type=all", false)]
    [InlineData("character=me&target=inplay_and_hand", false)]
    [InlineData("character=me&target=hand_banished_card", false)]
    [InlineData("none", false)]
    public void OnlyAZoneOfHandIsSpread(string targets, bool spread) => Assert.Equal(spread, CardCostMap.TargetsHand(targets));

    [Fact]
    public void TheRelayNeverWaitsOnAComparison()
    {
        var t = new PeerTally("A", "B");
        using var held = new ManualResetEventSlim();
        var said = new List<string>();
        t.After(() => held.Wait(30_000));
        var relay = Task.Run(() =>
        {
            t.NoteLasting("A", 5, 3, 4);
            t.Sending("A");
            t.Learn("A", JsonNode.Parse("""{"knownList":[{"idx":5,"cardId":111,"isSelf":0,"cost":3}]}""")!.AsObject());
            t.Judge(() => { });
            t.Skip("A", "a test", "", said.Add);
        });
        try
        {
            Assert.True(relay.Wait(5_000), "the relay waited on a comparison");
            Assert.Equal(0, t.Skipped);
        }
        finally { held.Set(); }
        Assert.True(t.WaitIdle());
        Assert.Equal((1, 1), (t.Skipped, t.Messages));
        Assert.Equal(new[] { "[A] peer check off: a test" }, said);

        var after = new List<int>();
        t.Skip("A", "a test", "", said.Add);
        t.After(() => after.Add(t.Skipped));
        Assert.True(t.WaitIdle());
        Assert.Equal(new[] { 2 }, after);
        Assert.Single(said);
    }

    [Fact]
    public void TheMasterNamesWhatAReceiverSpreadsOverAZone()
    {
        if (Fixtures.DataDir() is not { } dir) return;
        var map = CardCostMap.Load(dir);
        Assert.True(map[Falconer].TargetsHand);
        Assert.True(map[126031010].TargetsHand);       // セラフィックレオ・ガルエル, hand_other_self
        Assert.False(map[121741020].TargetsHand);      // 実りの参謀・ムニャール, hand_self alone
        Assert.True(map[Jo].DeckPowerup);
        Assert.True(map[Gambein].DeckPowerup);
        Assert.False(map[Drake].DeckPowerup);
        Assert.False(map[100111010].TargetsHand || map[100111010].DeckPowerup);
        Assert.InRange(map.Values.Count(c => c.DeckPowerup), 40, 200);
    }
}

[Collection("Engine")]
public class PeerCheckBoardTests
{
    const int Filler = 100111010;      // ウォーターフェアリー
    const int Drake = 120441020;       // 焦熱の竜翼・ドラーク
    const string Room = "peer-check-room";
    const BindingFlags MF = BindingFlags.NonPublic | BindingFlags.Instance;
    static readonly FieldInfo Mode = typeof(RelaySource).GetField("HandSourced", BindingFlags.NonPublic | BindingFlags.Static)!;

    // This needs the real constructor for the queue a handoff's send lands in. The null socket is never touched
    static Session Seat(SessionManager sessions, string id, string viewer)
    {
        var s = new Session(null!, Room, viewer);
        typeof(Session).GetField("<Id>k__BackingField", MF)!.SetValue(s, id);
        sessions.Add(s);
        return s;
    }

    static object? Call(BattleHub hub, string method, params object?[] args) => typeof(BattleHub).GetMethod(method, MF)!.Invoke(hub, args);

    static void InRoom(Action<BattleHub, Session, Session, MirrorPair> body, bool hand = false)
    {
        if (Fixtures.CardMasterCsv() is not { } csv || Fixtures.DataDir() is not { } dir) return;
        var wasMode = Mode.GetValue(null);
        var wasRole = ShadowBridge.Role;
        var wasEnv = Environment.GetEnvironmentVariable("OPENVERSE_ENGINE_ROLE");
        Environment.SetEnvironmentVariable("OPENVERSE_ENGINE_ROLE", "AnswerBlanks");
        Mode.SetValue(null, hand);
        try
        {
            Assert.True(ShadowBridge.Init(csv), ShadowBridge.Failure);
            var sessions = new SessionManager();
            var store = new BattleDeckStore(Path.Combine(Path.GetTempPath(), $"ov-peer-check-{Guid.NewGuid():N}.db"));
            var hub = new BattleHub(sessions, store, BaseCardIdMap.Load(dir), CardCostMap.Load(dir));
            var owner = Seat(sessions, "owner", "1");
            var guest = Seat(sessions, "guest", "2");
            foreach (var (s, isOwner) in new[] { (owner, true), (guest, false) })
            {
                store.Set(new BattleDeck { RoomId = Room, IsOwner = isOwner, ClassId = 1, CharaId = 1, CardIds = Enumerable.Repeat(Filler, 40).ToArray() });
                Call(hub, "PinSeat", s, isOwner);
            }
            Call(hub, "BeginShadow", owner, guest);
            if (ShadowBridge.For(Room) is not { } pair) return;
            Assert.True(pair.WaitIdle());
            if (!ClientImage.InUse) return;
            body(hub, owner, guest, pair);
        }
        finally
        {
            ShadowBridge.Release(Room);
            Environment.SetEnvironmentVariable("OPENVERSE_ENGINE_ROLE", wasEnv);
            ShadowBridge.Init(csv);
            typeof(ShadowBridge).GetProperty("Role")!.SetValue(null, wasRole);
            Mode.SetValue(null, wasMode);
        }
    }

    const string TurnStart = """{"orderList":[{"playerParam":{"isSelf":1,"maxPP":1}},{"trigger":{"isSelf":1,"turnStartRestore":1}},{"trigger":{"isSelf":0,"turnDamageFromUnit":0}},{"move":{"idx":[4],"isSelf":1,"from":0,"to":10}}],"turnState":0}""";
    const string Play1 = """{"playIdx":1,"orderList":[{"move":{"idx":[1],"isSelf":1,"from":10,"to":20}}],"type":30,"turnState":0}""";
    const string TurnEndActions = """{"orderList":[{"trigger":{"isSelf":1,"turnEndRestore":[1]}},{"trigger":{"isSelf":1,"maxAtk":0}}],"turnState":0}""";
    const string TurnEnd = """{"type":0,"cemetery":[0,0],"turnState":0}""";
    const string SecondTurnStart = """{"orderList":[{"playerParam":{"isSelf":1,"maxPP":1}},{"trigger":{"isSelf":1,"turnStartRestore":1}},{"trigger":{"isSelf":0,"turnDamageFromUnit":0}},{"move":{"idx":[4,5],"isSelf":1,"from":0,"to":10}}],"turnState":0}""";

    static void Named1(JsonObject delivered, string key, int value) =>
        delivered["knownList"]!.AsArray().Single(e => (int)e!["idx"]! == 1)![key] = value;

    static List<string> Relay(BattleHub hub, Session s, string uri, string json, MirrorPair pair, Action<JsonObject>? tamper = null) =>
        Said(hub, pair, () =>
        {
            var body = JsonNode.Parse(json)!.AsObject();
            var asSent = body.DeepClone().AsObject();
            var delivered = (JsonObject)Call(hub, "PrepareForPeer", s, uri, body, asSent.DeepClone().AsObject())!;
            tamper?.Invoke(delivered);
            var wire = delivered.ToJsonString();
            Call(hub, "ObserveInRoom", s, uri, body, asSent, delivered);
            Assert.True(pair.WaitIdle());
            Assert.Equal(wire, delivered.ToJsonString());
        });

    static List<string> Dispatch(BattleHub hub, Session s, string uri, string json, MirrorPair pair) =>
        Said(hub, pair, () => hub.Dispatch(s, uri, JsonNode.Parse(json), ackId: null).GetAwaiter().GetResult());

    static List<string> Said(BattleHub hub, MirrorPair pair, Action run)
    {
        var said = new StringWriter();
        var stdout = Console.Out;
        Console.SetOut(said);
        try
        {
            run();
            Assert.True(pair.WaitIdle());
            Assert.True(TallyOrNull(hub)?.WaitIdle() ?? true);
        }
        finally { Console.SetOut(stdout); }
        return said.ToString().Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Contains("PEER") || l.Contains("peer check")).ToList();
    }

    static PeerTally? TallyOrNull(BattleHub hub) =>
        ((System.Collections.Concurrent.ConcurrentDictionary<string, PeerTally>)typeof(BattleHub).GetField("_peer", MF)!.GetValue(hub)!)
        .TryGetValue(Room, out var t) ? t : null;

    static PeerTally Tally(BattleHub hub) => TallyOrNull(hub)!;

    [Fact]
    public void ADifferenceIsSaidOnceWithItsClass() => InRoom((hub, owner, _, pair) =>
    {
        Assert.Empty(Relay(hub, owner, "TurnStart", TurnStart, pair));
        Assert.Equal(1, Tally(hub).Checked);

        var told = Relay(hub, owner, "PlayActions", Play1, pair, d => Named1(d, "addAtk", 3));
        Assert.Contains("[owner] PEER unexplained: owner's field.1.atk is 1, the receiver's twin sees 4 (PlayActions #2)", told);
        Assert.All(told, l => Assert.Contains("field.1.", l));

        Assert.Empty(Relay(hub, owner, "TurnEndActions", TurnEndActions, pair));
        var t = Tally(hub);
        Assert.Equal(3, t.Checked);
        Assert.Equal(0, t.Skipped);
        Assert.Equal(told.Count, t.Unexplained);
        Assert.Contains("owner|field.1.atk|1|4", t.Differences().Keys);

        var end = new StringWriter();
        var stdout = Console.Out;
        Console.SetOut(end);
        try
        {
            Assert.Same(t, Call(hub, "EndPeerCheck", Room, pair));
            Assert.True(pair.WaitIdle());
            Assert.True(t.WaitIdle());
        }
        finally { Console.SetOut(stdout); }
        Assert.Contains($"[{Room}] peer check: 3 messages, ", end.ToString());
        Assert.Contains($", {told.Count} unexplained, 0 skipped", end.ToString());
    });

    [Fact]
    public void AHandCardNamedWrongIsUnexplained() => InRoom((hub, owner, _, pair) =>
    {
        Assert.Empty(Relay(hub, owner, "TurnStart", TurnStart, pair));
        var told = Relay(hub, owner, "PlayActions", Play1, pair,
                         d => d["knownList"]!.AsArray().Add(new JsonObject { ["idx"] = 2, ["cardId"] = Drake, ["isSelf"] = 0, ["is_open"] = 1 }));
        Assert.Contains($"[owner] PEER unexplained: owner's hand.2.id is {Filler}, the receiver's twin sees {Drake} (PlayActions #2)", told);
        Assert.DoesNotContain(told, l => l.Contains("N5"));
    });

    [Fact]
    public void HandModeReadsAndSaysNothing() => InRoom((hub, owner, _, pair) =>
    {
        Assert.Empty(Relay(hub, owner, "TurnStart", TurnStart, pair));
        Assert.Empty(Relay(hub, owner, "PlayActions", Play1, pair, d => Named1(d, "addAtk", 3)));
        Assert.Null(Call(hub, "EndPeerCheck", Room, pair));
    }, hand: true);

    [Fact]
    public void ASeatWhoseTwinIsOffIsNotCompared() => InRoom((hub, owner, guest, pair) =>
    {
        Call(hub, "TwinOff", guest, "a test turned it off");
        Assert.Equal(new[] { "[owner] peer check off: a twin is off (guest: a test turned it off)" }, Relay(hub, owner, "TurnStart", TurnStart, pair));
        Assert.Empty(Relay(hub, owner, "PlayActions", Play1, pair, d => Named1(d, "addAtk", 3)));
        var t = Tally(hub);
        Assert.Equal((0, 2), (t.Checked, t.Skipped));
        Assert.Equal(2, t.SkippedWhy["a twin is off"]);
    });

    // The taker's board starts its turn at the handoff, so read after one it is not the board the message left
    [Fact]
    public void AHandoffThatReachesABoardFirstSkipsTheCheck() => InRoom((hub, owner, _, pair) =>
    {
        var t = Tally(hub);
        t.Sending(owner.Id);
        t.Judge(() => { });
        Assert.Equal(new[] { "[owner] peer check off: a turn handoff reached a board first" }, Relay(hub, owner, "TurnStart", TurnStart, pair));

        t.Sending(owner.Id);
        Assert.Empty(Relay(hub, owner, "PlayActions", Play1, pair));
        Assert.Equal((1, 1), (t.Checked, t.Skipped));
    });

    [Fact]
    public void AHandoffThroughTheHubIsWhatTheCheckCounts() => InRoom((hub, owner, guest, pair) =>
    {
        foreach (var (uri, json) in new[] { ("TurnStart", TurnStart), ("PlayActions", Play1), ("TurnEndActions", TurnEndActions), ("TurnEnd", TurnEnd) })
            Assert.Empty(Dispatch(hub, owner, uri, json, pair));
        Assert.Empty(Dispatch(hub, guest, "Judge", "{}", pair));
        Assert.Empty(Dispatch(hub, guest, "TurnStart", SecondTurnStart, pair));
        var t = Tally(hub);
        Assert.Equal((5, 0, 0), (t.Checked, t.Skipped, t.Unexplained));

        // HandleJudge is called directly, since the turnstile only lets a handoff in between two relayed messages
        t.Sending(guest.Id);
        Said(hub, pair, () => ((Task)Call(hub, "HandleJudge", owner, JsonNode.Parse("{}"))!).GetAwaiter().GetResult());
        Assert.Equal(new[] { "[guest] peer check off: a turn handoff reached a board first" },
                     Relay(hub, guest, "TurnEndActions", TurnEndActions, pair));
        Assert.Equal((5, 1), (t.Checked, t.Skipped));
    });

    [Fact]
    public void TheBoardsDoNotWaitOnAComparison() => InRoom((hub, owner, _, pair) =>
    {
        var t = Tally(hub);
        using var held = new ManualResetEventSlim();
        t.After(() => held.Wait(30_000));
        var said = new StringWriter();
        var stdout = Console.Out;
        Console.SetOut(said);
        try
        {
            var body = JsonNode.Parse(TurnStart)!.AsObject();
            var asSent = body.DeepClone().AsObject();
            var delivered = (JsonObject)Call(hub, "PrepareForPeer", owner, "TurnStart", body, asSent.DeepClone().AsObject())!;
            Call(hub, "ObserveInRoom", owner, "TurnStart", body, asSent, delivered);
            Assert.True(pair.WaitIdle(10_000));
            Assert.True(pair.TryProject(fromA: true, 4, out var drawn) && drawn.Count > 0, "the board did not answer");
            Assert.Equal(0, t.Checked);
        }
        finally
        {
            held.Set();
            t.WaitIdle();
            Console.SetOut(stdout);
        }
        Assert.Equal((1, 0), (t.Checked, t.Skipped));
    });
}
