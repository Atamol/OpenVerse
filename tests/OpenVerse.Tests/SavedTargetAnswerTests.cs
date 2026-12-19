using System.Text.Json.Nodes;
using OpenVerse.Engine;

namespace OpenVerse.Tests;

// 戦果のオークション draws a card, and its tribe decides which of skills 2 to 5 fire and ask for a count
[Collection("Engine")]
public class SavedTargetAnswerTests
{
    internal const int Auction = 120224010;
    internal const int Lord = 101221080;      // ルミナスナイト
    internal const int Legion = 101211120;    // ヴァンガード
    const int Neither = 100111010;

    internal const string TurnStart =
        """{"orderList":[{"playerParam":{"isSelf":1,"maxPP":1}},{"trigger":{"isSelf":1,"turnStartRestore":1}},{"trigger":{"isSelf":0,"turnDamageFromUnit":0}},{"move":{"idx":[4],"isSelf":1,"from":0,"to":10}}],"turnState":0}""";

    const string Play = """{"playIdx":1,"orderList":[{"move":{"idx":[1],"isSelf":1,"from":10,"to":30}}],"type":30,"turnState":0}""";

    static MirrorPair? Played(string csv, int drawn)
    {
        var deck = Enumerable.Repeat(drawn, 40).ToArray();
        deck[0] = Auction;
        var p = MirrorPair.Boot(csv, $"auction-{drawn}");
        if (!p.Ready) { p.Dispose(); return null; }
        p.Begin(7, aFirst: true, deck, Enumerable.Repeat(Neither, 40).ToArray(), [1, 2, 3], [1, 2, 3], _ => { });
        p.Observe("TurnStart", JsonNode.Parse(TurnStart)!.AsObject(), fromA: true, _ => { });
        p.WaitIdle();
        p.ObserveActor("PlayActions", JsonNode.Parse(Play)!.AsObject(), fromA: true, _ => { });
        return p;
    }

    // On the first card played in a match each skill's publish count equals its index
    static JsonArray Questions(params int[] skills) => new(skills.Select(i =>
        (JsonNode?)new JsonObject { ["idx"] = 1, ["skillIdx"] = i, ["skillCount"] = i, ["type"] = "count" }).ToArray());

    static string Answers(MirrorPair p, params int[] skills)
    {
        p.A.TryConditionAnswers(true, 1, Questions(skills), out var rows, fromTwin: true);
        return string.Join(" ", rows.Select(r => $"{r!["skillIdx"]}:{r["count"]}"));
    }

    // Every skill is numbered as the card is played, fired or not
    [Theory]
    [InlineData(Lord, "3:1")]
    [InlineData(Legion, "2:1")]
    [InlineData(Neither, "4:0 5:0")]
    public void OnlyASkillTheTwinFiredIsAnswered(int drawn, string answered)
    {
        if (Fixtures.CardMasterCsv() is not { } csv) return;
        using var p = Played(csv, drawn);
        if (p is null) return;
        Assert.Equal(answered, Answers(p, 2, 3, 4, 5));
    }

    [Fact]
    public void ItIsAnsweredAsOftenAsItFiredAndOnlyForThatMessage()
    {
        if (Fixtures.CardMasterCsv() is not { } csv) return;
        using var p = Played(csv, Lord);
        if (p is null) return;
        Assert.Equal("3:1", Answers(p, 3, 3));
        p.ObserveActor("PlayActions", JsonNode.Parse(Play.Replace("\"playIdx\":1", "\"playIdx\":2").Replace("[1]", "[2]"))!.AsObject(), fromA: true, _ => { });
        Assert.Equal("", Answers(p, 3));
    }

    [Theory]
    [InlineData(true, 2)]
    [InlineData(false, 1)]
    public void ThePeerDrawsAgainOnlyWhenAnswered(bool answered, int drew)
    {
        if (Fixtures.CardMasterCsv() is not { } csv) return;
        using var p = Played(csv, Lord);
        if (p is null) return;
        Assert.True(p.A.TryConditionAnswers(true, 1, Questions(3), out var rows, fromTwin: true));

        var before = PeerSeesInHand(p);
        var known = JsonNode.Parse($$"""[{"idx":1,"cardId":{{Auction}},"isSelf":0,"is_open":1,"cost":1}]""")!.AsArray();
        if (answered) foreach (var r in rows) known.Add(r!.DeepClone());
        var delivered = JsonNode.Parse("""{"playIdx":1,"orderList":[{"move":{"idx":[1],"isSelf":1,"from":10,"to":30}},{"move":{"idx":[5],"isSelf":1,"from":0,"to":10,"skillTarget":["12430"]}},{"skillConditionCheck":{"idx":1,"skillIdx":3,"skillCount":3,"type":"count","target":[{"tribe":["1"],"skillTarget":"12430"}],"isPreprocess":1}},{"move":{"idx":[6],"isSelf":1,"from":0,"to":10}}],"type":30,"turnState":0}""")!.AsObject();
        delivered["knownList"] = known;
        p.B.Observe("PlayActions", delivered, isPlayer: false, _ => { });
        Assert.True(p.WaitIdle());
        Assert.Equal(before - 1 + drew, PeerSeesInHand(p));
    }

    [Theory]
    [InlineData(true, 18)]
    [InlineData(false, 20)]
    public void ThePeerTakesTheDamageOnlyWhenAnswered(bool answered, int life)
    {
        if (Fixtures.CardMasterCsv() is not { } csv) return;
        using var p = Played(csv, Neither);
        if (p is null) return;
        var known = JsonNode.Parse($$"""[{"idx":1,"cardId":{{Auction}},"isSelf":0,"is_open":1,"cost":1}]""")!.AsArray();
        if (answered)
            foreach (var i in new[] { 4, 5 }) known.Add(new JsonObject { ["idx"] = 1, ["skillIdx"] = i, ["skillCount"] = i, ["count"] = 0 });
        var delivered = JsonNode.Parse("""{"playIdx":1,"orderList":[{"move":{"idx":[1],"isSelf":1,"from":10,"to":30}},{"move":{"idx":[5],"isSelf":1,"from":0,"to":10,"skillTarget":["10140","10150"]}},{"skillConditionCheck":{"idx":1,"skillIdx":4,"skillCount":4,"type":"count","target":[{"tribe":["2","1"],"skillTarget":"10140"}],"isPreprocess":1}},{"skillConditionCheck":{"idx":1,"skillIdx":5,"skillCount":5,"type":"count","target":[{"tribe":["2","1"],"skillTarget":"10150"}],"isPreprocess":1}},{"playerParam":{"isSelf":0,"damage":2}},{"playerParam":{"isSelf":1,"heal":2}}],"type":30,"turnState":0}""")!.AsObject();
        delivered["knownList"] = known;
        p.B.Observe("PlayActions", delivered, isPlayer: false, _ => { });
        Assert.True(p.WaitIdle());
        Assert.True(p.B.TryBoard(out var text));
        Assert.Contains($"self.life={life}", text.Split('\n').Select(l => l.Trim()));
    }

    const int Discarder = 131441010;      // discards a card, and prices the card it drew at 0 if that one was a dragon of 7 or more

    // The client asks nothing over this gate, and CreateList cannot read its second preprocess
    [Fact]
    public void AGateTheClientDoesNotAskAboutIsLeftAlone()
    {
        if (Fixtures.CardMasterCsv() is not { } csv) return;
        using var p = MirrorPair.Boot(csv, "unasked-gate");
        if (!p.Ready) return;
        p.Begin(7, aFirst: true, Enumerable.Repeat(Discarder, 40).ToArray(), Enumerable.Repeat(Neither, 40).ToArray(), [1, 2, 3], [1, 2, 3], _ => { });
        p.Observe("TurnStart", JsonNode.Parse(TurnStart)!.AsObject(), fromA: true, _ => { });
        p.WaitIdle();
        var stdout = Console.Out;
        var said = new StringWriter();
        Dictionary<string, string> cards;
        Console.SetOut(TextWriter.Synchronized(said));
        try
        {
            p.ObserveActor("PlayActions", JsonNode.Parse("""{"playIdx":1,"targetList":[{"targetIdx":2,"isSelf":1,"selectSkillIndex":[1]}],"orderList":[],"type":31,"turnState":0}""")!.AsObject(),
                           fromA: true, _ => { });
            Assert.True(p.A.TryCards(isSelfPlayer: true, out cards));
            p.WaitIdle();
        }
        finally { Console.SetOut(stdout); }
        Assert.Contains(cards, c => c.Key.StartsWith("hand.") && c.Key.EndsWith(".cost") && c.Value == "0");
        Assert.DoesNotContain("keep threw", said.ToString());
    }

    const int SpellCounter = 131341030;   // evolves: draws spells, then damage by the spells in hand
    const int Purse = 709322020;          // on the field: two spells to hand on an evolution, and it is gone
    const int Spell = 100314010;

    // The other card's spells for the same evolution land after the count, so the finished hand gives too many
    [Fact]
    public void TheNumberIsTheOneTheSkillFiredWith()
    {
        if (Fixtures.CardMasterCsv() is not { } csv) return;
        var deck = Enumerable.Repeat(Spell, 40).ToArray();
        deck[0] = SpellCounter;
        deck[1] = Purse;
        using var p = MirrorPair.Boot(csv, "late-spells");
        if (!p.Ready) return;
        p.Begin(7, aFirst: true, deck, Enumerable.Repeat(Neither, 40).ToArray(), [1, 2, 3], [1, 2, 3], _ => { });
        p.Observe("TurnStart", JsonNode.Parse(TurnStart)!.AsObject(), fromA: true, _ => { });
        p.WaitIdle();
        static JsonObject Act(int idx, int type) => JsonNode.Parse($$"""{"playIdx":{{idx}},"orderList":[],"type":{{type}},"turnState":0}""")!.AsObject();
        p.ObserveActor("PlayActions", Act(2, 30), fromA: true, _ => { });
        p.ObserveActor("PlayActions", Act(1, 30), fromA: true, _ => { });
        MayEvolve(p.A);
        Assert.True(p.A.TryCards(isSelfPlayer: true, out var before));
        p.ObserveActor("PlayActions", Act(1, 20), fromA: true, _ => { });
        Assert.True(p.A.TryCards(isSelfPlayer: true, out var after));
        static int Spells(Dictionary<string, string> cards) => cards.Count(c => c.Key.StartsWith("hand.") && c.Key.EndsWith(".id") && c.Value == $"{Spell}");
        Assert.Equal(Spells(before) + 3, Spells(after));

        var asked = new JsonArray(Enumerable.Range(0, 40).Select(n => (JsonNode?)new JsonObject { ["idx"] = 1, ["skillIdx"] = 1, ["skillCount"] = n, ["type"] = "count" }).ToArray());
        Assert.True(p.A.TryConditionAnswers(true, 1, asked, out var rows, fromTwin: true));
        Assert.Equal(Spells(before) + 1, (int)Assert.Single(rows)!["count"]!);
    }

    const int Drake = 107431020;      // 狂えるドレイク, fanfare counted over the hand
    const int Invoker = 132431020;    // sets off a follower's fanfare again
    const int Dragon = 100411010;

    // The receiver matches the first repeat of a fanfare without isInvoke, but not the second
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AFanfareSetOffTwiceMoreReachesThePeer(bool marked)
    {
        if (Fixtures.CardMasterCsv() is not { } csv) return;
        var deck = Enumerable.Repeat(Dragon, 40).ToArray();
        (deck[0], deck[1], deck[2]) = (Invoker, Invoker, Drake);
        using var p = MirrorPair.Boot(csv, $"again-{marked}");
        if (!p.Ready) return;
        p.Begin(7, aFirst: true, deck, Enumerable.Repeat(Neither, 40).ToArray(), [1, 2, 3], [1, 2, 3], _ => { });
        p.Observe("TurnStart", JsonNode.Parse(TurnStart)!.AsObject(), fromA: true, _ => { });
        p.WaitIdle();
        foreach (var (idx, target) in new[] { (3, 0), (1, 3), (2, 3) })
        {
            var play = JsonNode.Parse($$$"""{"playIdx":{{{idx}}},"orderList":[{"move":{"idx":[{{{idx}}}],"isSelf":1,"from":10,"to":20}}],"type":{{{(target > 0 ? 31 : 30)}}},"turnState":0}""")!.AsObject();
            JsonNode? aim = target > 0 ? JsonNode.Parse($$"""[{"targetIdx":{{target}},"isSelf":1,"selectSkillIndex":[0]}]""") : null;
            if (aim is not null) play["targetList"] = aim.DeepClone();
            p.ObserveActor("PlayActions", play, fromA: true, _ => { });

            var ask = new JsonObject { ["idx"] = 3, ["skillIdx"] = 0, ["skillCount"] = 0, ["type"] = "count" };
            if (target > 0 && marked) ask["isInvoke"] = 1;
            Assert.True(p.A.TryConditionAnswers(true, idx, new JsonArray(ask.DeepClone()), out var twin, fromTwin: true));
            var rows = OpenVerse.Battle.RelaySource.Answers([(ask, "count")], twin, _ => null, new(new Dictionary<int, JsonObject>(), _ => { }),
                                                            idx, _ => 0, new HashSet<string>(), out _);
            var delivered = play.DeepClone().AsObject();
            delivered.Remove("targetList");
            if (aim is not null) delivered["oppoTargetList"] = aim.DeepClone();
            delivered["knownList"] = new JsonArray([JsonNode.Parse($$"""{"idx":{{idx}},"cardId":{{deck[idx - 1]}},"isSelf":0,"is_open":1,"cost":0}"""), .. rows.Select(r => r.DeepClone())]);
            p.B.Observe("PlayActions", delivered, isPlayer: false, _ => { });
            Assert.True(p.WaitIdle());
        }
        Assert.True(p.A.TryCards(isSelfPlayer: true, out var own));
        Assert.True(p.B.TryCards(isSelfPlayer: false, out var seen));
        Assert.Equal(marked, own["field.2.life"] == seen["field.2.life"]);
    }

    // Getting here by messages would take four turns
    static void MayEvolve(ShadowMirror board)
    {
        const System.Reflection.BindingFlags any = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
                                                   | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static;
        var host = (Type)typeof(ShadowMirror).GetField("_host", any)!.GetValue(board)!;
        var live = (System.Collections.IDictionary)host.GetField("_live", any)!.GetValue(null)!;
        var battle = live.Values.Cast<object>().Single();
        var mgr = battle.GetType().GetField("Mgr", any)!.GetValue(battle)!;
        var me = mgr.GetType().GetField("BattlePlayer", any)!.GetValue(mgr)!;
        me.GetType().GetProperty("EvolveWaitTurnCount", any)!.SetValue(me, 0);
        me.GetType().GetMethod("SetCurrentEpCount", any)!.Invoke(me, [1]);
        me.GetType().GetProperty("NowTurnEvol", any)!.SetValue(me, true);
    }

    static int PeerSeesInHand(MirrorPair p)
    {
        Assert.True(p.B.TryBoard(out var text));
        return int.Parse(text.Split('\n').Select(l => l.Trim()).First(l => l.StartsWith("enemy.hand="))["enemy.hand=".Length..]);
    }
}
