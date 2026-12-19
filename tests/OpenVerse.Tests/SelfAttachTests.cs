using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using OpenVerse.Battle;
using OpenVerse.Common;
using OpenVerse.Engine;

namespace OpenVerse.Tests;

// 実りの参謀・ムニャール attaches fanfares to itself in hand at turn end, and the actor never sends that
[Collection("Sqlite")]
public class SelfAttachTests
{
    const int Munyar = 121741020;   // 実りの参謀・ムニャール
    const int Laura = 120641010;    // クリムゾンウォー・ラウラ
    const int Filler = 100111010;

    const BindingFlags MF = BindingFlags.NonPublic | BindingFlags.Instance;

    static string? DataDir() => Fixtures.DataDir();

    static JsonObject Entry() =>
        JsonNode.Parse("""{"idx":20,"cardId":121741020,"isSelf":0,"is_open":1,"cost":1,"spellboost":1}""")!.AsObject();

    static JsonObject Projected(string attach) =>
        JsonNode.Parse($$"""{"idx":20,"cardId":121741020,"cost":1,"atk":1,"life":1,"attach":"{{attach}}"}""")!.AsObject();

    const string FiveFanfares = "121741020|1|0,121741020|2|0,121741020|3|0,121741020|4|0,121741020|5|0";

    [Fact]
    public void TheMasterNamesTheCardsThatAttachToThemselves()
    {
        if (DataDir() is not { } dir) return;
        var map = CardCostMap.Load(dir);
        Assert.True(map[Munyar].HandSelfAttach);
        Assert.True(map[Laura].HandSelfAttach);
        Assert.True(map[716641010].HandSelfAttach);   // ラウラ's alt art
        // Its when_draw attach rides the wire as an alter
        Assert.False(map[131611010].HandSelfAttach);
        Assert.False(map[Filler].HandSelfAttach);
        Assert.InRange(map.Values.Count(c => c.HandSelfAttach), 3, 20);
    }

    [Fact]
    public void TheProjectedAttachesAreStatedOnThePlay()
    {
        var e = Entry();
        Assert.Equal(FiveFanfares, BattleHub.AppendAttach(e, Projected(FiveFanfares)));
        Assert.Equal(FiveFanfares, e["attachTarget"]!.GetValue<string>());
        Assert.Equal(1, e["cost"]!.GetValue<int>());
    }

    [Fact]
    public void TheyGoAfterWhatTheWireGave()
    {
        var e = Entry();
        e["attachTarget"] = "57";
        BattleHub.AppendAttach(e, Projected("121741020|1|0,121741020|2|0"));
        Assert.Equal("57,121741020|1|0,121741020|2|0", e["attachTarget"]!.GetValue<string>());
    }

    [Fact]
    public void OneTheWireCarriedIsNotAttachedTwice()
    {
        var e = Entry();
        e["attachTarget"] = "121741020|1|0";
        Assert.Equal("121741020|2|0", BattleHub.AppendAttach(e, Projected("121741020|1|0,121741020|2|0")));
        Assert.Equal("121741020|1|0,121741020|2|0", e["attachTarget"]!.GetValue<string>());
    }

    // ラウラ cycles through its three, so the same one can come round again
    [Fact]
    public void TheSameAbilityTakenTwiceIsStatedTwice()
    {
        var e = Entry();
        BattleHub.AppendAttach(e, Projected("120641010|0|0,120641010|1|0,120641010|2|0,120641010|0|0"));
        Assert.Equal("120641010|0|0,120641010|1|0,120641010|2|0,120641010|0|0", e["attachTarget"]!.GetValue<string>());
    }

    [Fact]
    public void NothingProjectedLeavesTheEntryAlone()
    {
        var e = Entry();
        var projected = JsonNode.Parse("""{"idx":20,"cardId":121741020,"cost":1,"atk":1,"life":1}""")!.AsObject();
        Assert.Null(BattleHub.AppendAttach(e, projected));
        Assert.False(e.ContainsKey("attachTarget"));
    }

    static void SetAuto(object obj, string prop, object val) =>
        obj.GetType().GetField($"<{prop}>k__BackingField", MF)!.SetValue(obj, val);

    [Fact]
    public void NothingIsStatedBelowAdviseCost()
    {
        if (ShadowBridge.Role >= ShadowBridge.EngineRole.AdviseCost) return;
        if (DataDir() is not { } dir) return;
        var sessions = new SessionManager();
        var decks = new BattleDeckStore(Path.Combine(Path.GetTempPath(), $"ov-attach-{Guid.NewGuid():N}.db"));
        var hub = new BattleHub(sessions, decks, BaseCardIdMap.Load(dir), CardCostMap.Load(dir));
        var a = (Session)RuntimeHelpers.GetUninitializedObject(typeof(Session));
        SetAuto(a, "Id", "sessA");
        SetAuto(a, "BattleId", "battle1");
        SetAuto(a, "ViewerId", "1001");
        SetAuto(a, "Redraws", new Dictionary<int, int>());
        sessions.Add(a);
        var deck = Enumerable.Repeat(Filler, 40).ToArray();
        deck[19] = Munyar;
        ((System.Collections.IDictionary)typeof(BattleHub).GetField("_shuffled", MF)!.GetValue(hub)!)[a.Id] = deck;

        var body = JsonNode.Parse("""{"playIdx":20,"orderList":[{"move":{"idx":[20],"isSelf":1,"from":10,"to":20}},{"playerParam":{"isSelf":0,"damage":1}},{"move":{"idx":[14],"isSelf":1,"from":0,"to":10}},{"trigger":{"isSelf":1,"resonance":1}},{"trigger":{"isSelf":1,"avarice":1}},{"move":{"idx":[31],"isSelf":0,"from":20,"to":30}},{"playerParam":{"isSelf":0,"damage":1}}],"type":30,"turnState":0}""")!.AsObject();
        typeof(BattleHub).GetMethod("InjectKnownCard", MF)!.Invoke(hub, [a, "PlayActions", body]);
        var e = body["knownList"]![0]!.AsObject();
        Assert.Equal(Munyar, e["cardId"]!.GetValue<int>());
        Assert.False(e.ContainsKey("attachTarget"));
    }
}

[Collection("Engine")]
public class SelfAttachEngineTests
{
    const int Munyar = 121741020;
    const int Orrery = 106733010;   // 星導の天球儀, a 1-cost amulet
    const int Filler = 100111010;

    static MirrorPair? Pair(string csv, string name, int[] deckA)
    {
        var p = MirrorPair.Boot(csv, name);
        if (!p.Ready) { p.Dispose(); return null; }
        p.Begin(7, aFirst: true, deckA, Enumerable.Repeat(113131030, 40).ToArray(), [1, 2, 3], [1, 2, 3], _ => { });
        Observe(p, "TurnStart", """{"orderList":[{"playerParam":{"isSelf":1,"maxPP":1}},{"trigger":{"isSelf":1,"turnStartRestore":1}},{"trigger":{"isSelf":0,"turnDamageFromUnit":0}},{"move":{"idx":[4],"isSelf":1,"from":0,"to":10}}],"turnState":0}""");
        return p;
    }

    static void Observe(MirrorPair p, string uri, string json, JsonObject? delivered = null)
    {
        p.Observe(uri, JsonNode.Parse(json)!.AsObject(), fromA: true, _ => { }, delivered: delivered);
        p.WaitIdle();
    }

    static string? Line(ShadowMirror m, string key) =>
        m.TryBoard(out var text) ? text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith(key + "=")) : null;

    // One amulet on the field gives it the first fanfare at turn end
    [Fact]
    public void TheActorsBoardProjectsWhatTheCardAttachedToItself()
    {
        if (Fixtures.CardMasterCsv() is not { } csv) return;
        var deck = Enumerable.Repeat(Filler, 40).ToArray();
        deck[0] = Munyar;
        deck[1] = Orrery;
        using var p = Pair(csv, "attach-actor", deck);
        if (p is null) return;

        Assert.True(p.TryProject(fromA: true, 1, out var before), "the actor's board projected nothing");
        Assert.False(before.ContainsKey("attach"));

        Observe(p, "PlayActions", """{"playIdx":2,"orderList":[{"move":{"idx":[2],"isSelf":1,"from":10,"to":20}}],"type":30,"turnState":0,"knownList":[{"idx":2,"cardId":106733010,"isSelf":0,"is_open":1,"cost":1}]}""");
        Observe(p, "TurnEndActions", """{"orderList":[{"trigger":{"isSelf":1,"turnEndRestore":[1,3,4]}},{"trigger":{"isSelf":1,"maxAtk":0}}],"turnState":0}""");
        Observe(p, "TurnEnd", """{"type":0,"cemetery":[0,0],"turnState":0}""");

        Assert.True(p.TryProject(fromA: true, 1, out var after), "the actor's board projected nothing");
        Assert.Equal(Munyar, (int)after["cardId"]!);
        Assert.Equal("121741020|1|0", after["attach"]!.GetValue<string>());

        Assert.Equal("121741020|1|0", after["attachAll"]!.GetValue<string>());
        Assert.Equal("a", after["attachKinds"]!.GetValue<string>());
        Assert.False(after.ContainsKey("attachUnknown"));
        Assert.Equal(10, (int)after["zone"]!);
        foreach (var key in new[] { "atkAll", "maxLife", "ub", "sky", "superSky", "chantCount", "chantBase" })
            Assert.True(after[key] is JsonValue v && v.TryGetValue<int>(out _), key);
        Assert.Equal((1, 1), ((int)after["atkAll"]!, (int)after["maxLife"]!));

        Assert.True(p.TryProjectMany(fromA: true, [1, 2, 77], out var many));
        Assert.Equal(after.ToJsonString(), many[1].ToJsonString());
        Assert.Equal(20, (int)many[2]["zone"]!);
        Assert.False(many.ContainsKey(77));
    }

    // Skill 2 is the fanfare that hits the enemy leader
    [Theory]
    [InlineData(true, "self.life=19")]
    [InlineData(false, "self.life=20")]
    public void ThePeerFiresAStatedFanfare(bool stated, string peerLife)
    {
        if (Fixtures.CardMasterCsv() is not { } csv) return;
        var deck = Enumerable.Repeat(Filler, 40).ToArray();
        deck[0] = Munyar;
        using var p = Pair(csv, "attach-peer", deck);
        if (p is null) return;

        const string play = """{"playIdx":1,"orderList":[{"move":{"idx":[1],"isSelf":1,"from":10,"to":20}},{"playerParam":{"isSelf":0,"damage":1}}],"type":30,"turnState":0,"knownList":[{"idx":1,"cardId":121741020,"isSelf":0,"is_open":1,"cost":1}]}""";
        var delivered = JsonNode.Parse(play)!.AsObject();
        if (stated) delivered["knownList"]![0]!["attachTarget"] = "121741020|2|0";
        Observe(p, "PlayActions", play, delivered);

        Assert.Equal(peerLife, Line(p.B, "self.life"));
    }

    const int Cat = 122331010;       // マジカルキャット, +1/+0 on each even spellboost in hand
    const int Charge = 123324010;    // a 1 cost spell that spellboosts one more hand card once more

    // The receiver builds BuffInfo and BuffCount only off a cardId|skill|isEvol code, and the wire has addAtk alone
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AHandCardsOwnPowerupGoesOutAsACode(bool stated)
    {
        if (Fixtures.CardMasterCsv() is not { } csv) return;
        var deck = Enumerable.Repeat(Filler, 40).ToArray();
        deck[0] = Cat;
        deck[1] = Charge;
        using var p = Pair(csv, $"cat-{stated}", deck);
        if (p is null) return;

        var spell = JsonNode.Parse("""{"playIdx":2,"targetList":[{"targetIdx":1,"isSelf":1,"selectSkillIndex":[0]}],"orderList":[{"move":{"idx":[2],"isSelf":1,"from":10,"to":30}}],"type":31,"turnState":0}""")!.AsObject();
        p.ObserveActor("PlayActions", spell, fromA: true, _ => { });
        Assert.True(p.TryProject(fromA: true, 1, out var cat), "the actor's board projected nothing");
        Assert.Equal((Cat, 2, 2), ((int)cat["cardId"]!, (int)cat["spellboost"]!, (int)cat["atk"]!));
        Assert.Equal("122331010|1|0", cat["attachAll"]!.GetValue<string>());
        Assert.Equal("s", cat["attachKinds"]!.GetValue<string>());

        var shown = JsonNode.Parse("""{"orderList":[{"trigger":{"isSelf":1,"maxAtk":0}}],"turnState":0,"knownList":[{"idx":1,"cardId":122331010,"isSelf":0,"is_open":1,"from":10,"cost":3,"spellboost":2,"addAtk":1}]}""")!.AsObject();
        if (stated) shown["knownList"]![0]!["attachTarget"] = cat["attachAll"]!.DeepClone();
        p.B.Observe("TurnEndActions", shown, isPlayer: false, _ => { });
        Assert.True(p.WaitIdle());
        Assert.True(p.B.TryCards(isSelfPlayer: false, out var seen), "the receiver's board gave no cards");
        Assert.Equal(stated ? ("1", "122331010:Skill_powerup:0") : ("0", ""), (seen["hand.1.buffCount"], seen["hand.1.buffs"]));
        Assert.Equal(("2", "2"), (seen["hand.1.atk"], seen["hand.1.spellboost"]));
    }

    const int Garuel = 126031010;    // セラフィックレオ・ガルエル, -2 on a hand card until end of turn
    const int BigNeutral = 109021010; // a 6 cost neutral follower

    // A price that lapses at turn end would stay pinned on the receiver
    [Fact]
    public void TheCostOnceAChangeLapsesIsProjected()
    {
        if (Fixtures.CardMasterCsv() is not { } csv) return;
        var deck = Enumerable.Repeat(Filler, 40).ToArray();
        deck[0] = Garuel;
        deck[1] = BigNeutral;
        using var p = Pair(csv, "lapses", deck);
        if (p is null) return;

        Assert.True(p.TryProject(fromA: true, 2, out var before), "the actor's board projected nothing");
        Assert.Equal(6, (int)before["cost"]!);
        Assert.False(before.ContainsKey("costLasting"));

        var play = JsonNode.Parse("""{"playIdx":1,"targetList":[{"targetIdx":2,"isSelf":1,"selectSkillIndex":[0]}],"orderList":[{"move":{"idx":[1],"isSelf":1,"from":10,"to":20}}],"type":31,"turnState":0}""")!.AsObject();
        p.ObserveActor("PlayActions", play, fromA: true, _ => { });
        Assert.True(p.TryProject(fromA: true, 2, out var after), "the actor's board projected nothing");
        Assert.Equal((4, 6), ((int)after["cost"]!, (int)after["costLasting"]!));
    }

    const int Maiden = 100011050;     // 天剣の乙女, a 5 cost neutral follower

    static JsonObject Targeting(int play, int target) => JsonNode.Parse(
        $$$"""{"playIdx":{{{play}}},"targetList":[{"targetIdx":{{{target}}},"isSelf":1,"selectSkillIndex":[0]}],"orderList":[{"move":{"idx":[{{{play}}}],"isSelf":1,"from":10,"to":20}}],"type":31,"turnState":0}""")!.AsObject();

    // -1 because a price clipped at 0 no longer shows that the wire carried every change
    [Fact]
    public void ACostClippedAt0GivesNoPriceForOnceItLapses()
    {
        if (Fixtures.CardMasterCsv() is not { } csv) return;
        var deck = Enumerable.Repeat(Garuel, 40).ToArray();
        deck[2] = Maiden;
        using var p = Pair(csv, "clipped", deck);
        if (p is null) return;
        Assert.True(p.A.TryBoard(out var board));
        var drawn = board.Split('\n').Select(l => l.Trim()).First(l => l.StartsWith("self.handOrder="))["self.handOrder=".Length..]
            .Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).Single(ix => ix > 3);

        p.ObserveActor("PlayActions", Targeting(1, 3), fromA: true, _ => { });
        p.ObserveActor("PlayActions", Targeting(2, 3), fromA: true, _ => { });
        Assert.True(p.TryProject(fromA: true, 3, out var twice), "the actor's board projected nothing");
        Assert.Equal((1, 5), ((int)twice["cost"]!, (int)twice["costLasting"]!));

        p.ObserveActor("PlayActions", Targeting(drawn, 3), fromA: true, _ => { });
        Assert.True(p.TryProject(fromA: true, 3, out var past), "the actor's board projected nothing");
        Assert.Equal((0, -1), ((int)past["cost"]!, (int)past["costLasting"]!));
    }

    const int Garden = 101432020;     // 鳳凰の庭園, halves every hand card for good
    const int Dragoon = 101431030;    // 騎竜兵, -2 for good on a hand card
    const int Ginger = 104341010;     // 言霊遣い・ジンジャー, every unit in hand at 0 until end of turn

    static JsonObject Played(int play) => JsonNode.Parse(
        $$$"""{"playIdx":{{{play}}},"orderList":[{"move":{"idx":[{{{play}}}],"isSelf":1,"from":10,"to":20}}],"type":30,"turnState":0}""")!.AsObject();

    static (int Cost, int? Lasting) Price(MirrorPair p, int idx)
    {
        Assert.True(p.TryProject(fromA: true, idx, out var e), "the actor's board projected nothing");
        return ((int)e["cost"]!, e["costLasting"] is { } l ? (int)l : null);
    }

    // The half also covers the change that lapses, so the price without it cannot be told
    [Fact]
    public void AHalfGivesNoPriceForOnceAChangeLapses()
    {
        if (Fixtures.CardMasterCsv() is not { } csv) return;
        var deck = Enumerable.Repeat(Filler, 40).ToArray();
        deck[0] = Garuel;
        deck[1] = Garden;
        deck[2] = BigNeutral;
        using var p = Pair(csv, "half", deck);
        if (p is null) return;

        p.ObserveActor("PlayActions", Targeting(1, 3), fromA: true, _ => { });
        Assert.Equal((4, 6), Price(p, 3));
        p.ObserveActor("PlayActions", Played(2), fromA: true, _ => { });
        Assert.Equal((2, -1), Price(p, 3));
    }

    // AddCostModifier drops every change under a set except the card's own hand-resident ones
    [Fact]
    public void ASetClearsTheChangesUnderIt()
    {
        if (Fixtures.CardMasterCsv() is not { } csv) return;
        var deck = Enumerable.Repeat(Filler, 40).ToArray();
        deck[0] = Dragoon;
        deck[1] = Ginger;
        deck[2] = BigNeutral;
        using var p = Pair(csv, "set", deck);
        if (p is null) return;
        Assert.True(p.A.TryBoard(out var board));
        var drawn = board.Split('\n').Select(l => l.Trim()).First(l => l.StartsWith("self.handOrder="))["self.handOrder=".Length..]
            .Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).Single(ix => ix > 3);

        p.ObserveActor("PlayActions", Targeting(1, 3), fromA: true, _ => { });
        Assert.Equal((4, (int?)null), Price(p, 3));
        p.ObserveActor("PlayActions", Played(2), fromA: true, _ => { });
        Assert.Equal((0, 6), Price(p, 3));
        Assert.Equal((0, 1), Price(p, drawn));
    }

    const int Doomlord = 125641010;   // アビスドゥームロード, takes its own leader down to 1
    const int Drain = 101634010;      // ディアボリックドレイン, 4 cheaper in hand while its owner is at 10 or less
    const int Collector = 122521010;  // 怨恨の収集者, a spell in hand at 0 until end of turn

    // The card's own change stays under the set, and a price of 0 hides it
    [Fact]
    public void ASetOverTheCardsOwnChangeGivesNoPrice()
    {
        if (Fixtures.CardMasterCsv() is not { } csv) return;
        var deck = Enumerable.Repeat(Filler, 40).ToArray();
        deck[0] = Doomlord;
        deck[1] = Drain;
        deck[2] = Collector;
        using var p = Pair(csv, "set-own", deck);
        if (p is null) return;

        p.ObserveActor("PlayActions", Played(1), fromA: true, _ => { });
        Assert.Equal((1, (int?)null), Price(p, 2));
        p.ObserveActor("PlayActions", Targeting(3, 2), fromA: true, _ => { });
        Assert.Equal((0, -1), Price(p, 2));
    }
}
