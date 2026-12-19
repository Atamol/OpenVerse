using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using OpenVerse.Battle;
using OpenVerse.Common;

namespace OpenVerse.Tests;

[Collection("Sqlite")]
public class ConditionAnswerTests
{
    const BindingFlags MF = BindingFlags.NonPublic | BindingFlags.Instance;

    static void SetAuto(object obj, string prop, object val) =>
        obj.GetType().GetField($"<{prop}>k__BackingField", MF)!.SetValue(obj, val);

    static object? Call(BattleHub hub, string name, params object[] args) =>
        (typeof(BattleHub).GetMethod(name, MF) ?? throw new MissingMethodException("BattleHub", name)).Invoke(hub, args);

    static (BattleHub Hub, SessionManager Sessions) NewHub()
    {
        var sessions = new SessionManager();
        var decks = new BattleDeckStore(Path.Combine(Path.GetTempPath(), $"ov-cond-{Guid.NewGuid():N}.db"));
        return (new BattleHub(sessions, decks), sessions);
    }

    static Session Join(SessionManager sessions, string id, string viewerId)
    {
        var s = (Session)RuntimeHelpers.GetUninitializedObject(typeof(Session));
        SetAuto(s, "Id", id);
        SetAuto(s, "BattleId", "room1");
        SetAuto(s, "ViewerId", viewerId);
        SetAuto(s, "RemoteIp", "");
        sessions.Add(s);
        return s;
    }

    const string DeckCheck = """
        {"type":30,"playIdx":16,"orderList":[{"playerParam":{"isSelf":1,"addPP":1}},
          {"skillConditionCheck":{"idx":16,"skillIdx":2,"skillCount":51,"type":"count_check","target":[{"charType":[1],"state":0}],"condition":"eq0"}}],
         "knownList":[{"idx":16,"cardId":705314010,"isSelf":0,"is_open":1}]}
        """;

    [Fact]
    public void AYesNoQuestionIsAnsweredYes()
    {
        var (hub, sessions) = NewHub();
        var a = Join(sessions, "a", "1");
        var body = JsonNode.Parse(DeckCheck)!.AsObject();
        Call(hub, "InjectConditionAnswers", a, "PlayActions", body);
        var kl = body["knownList"]!.AsArray();
        Assert.Equal(2, kl.Count);
        var row = kl[1]!.AsObject();
        Assert.Equal((16, 2, 51, 1), (row["idx"]!.GetValue<int>(), row["skillIdx"]!.GetValue<int>(), row["skillCount"]!.GetValue<int>(), row["activate"]!.GetValue<int>()));
    }

    [Fact]
    public void AQuestionOverTheCardsMovedToHandIsAYesNoOneToo()
    {
        var (hub, sessions) = NewHub();
        var a = Join(sessions, "a", "1");
        var body = JsonNode.Parse("""
            {"playIdx":2,"orderList":[{"move":{"idx":[2],"isSelf":1,"from":10,"to":20}},{"add":{"idx":[43],"isSelf":1,"card":{"cardId":900214050}}},
              {"move":{"idx":[43],"isSelf":1,"from":50,"to":10}},
              {"skillConditionCheck":{"idx":2,"skillIdx":3,"skillCount":11,"type":"moved_to_hand_count","target":[{"baseCardId":[900214050]}],"condition":"ge3","isPreprocess":1}}],
             "type":30,"turnState":0}
            """)!.AsObject();
        Call(hub, "InjectConditionAnswers", a, "PlayActions", body);
        Assert.Equal("""{"idx":2,"skillIdx":3,"skillCount":11,"activate":1}""", Assert.Single(body["knownList"]!.AsArray())!.ToJsonString());
    }

    [Fact]
    public void WithNoMirrorTheAnswerSaysItWasSetOffAgainToo()
    {
        var (hub, sessions) = NewHub();
        var a = Join(sessions, "a", "1");
        var body = JsonNode.Parse(DeckCheck.Replace("\"skillCount\":51", "\"skillCount\":51,\"isInvoke\":1"))!.AsObject();
        Call(hub, "InjectConditionAnswers", a, "PlayActions", body);
        Assert.Equal(1, (int)body["knownList"]!.AsArray()[1]!["isInvoke"]!);
    }

    [Fact]
    public void ATurnEndQuestionIsAnsweredToo()
    {
        var (hub, sessions) = NewHub();
        var a = Join(sessions, "a", "1");
        var body = JsonNode.Parse("""
            {"orderList":[{"skillConditionCheck":{"idx":44,"skillIdx":0,"skillCount":90,"type":"count_check","target":[{"charType":[1],"state":10}],"condition":"le3"}}]}
            """)!.AsObject();
        Call(hub, "InjectConditionAnswers", a, "TurnEndActions", body);
        Assert.Equal(1, body["knownList"]![0]!["activate"]!.GetValue<int>());
    }

    [Fact]
    public void ACountedQuestionIsLeftToTheEngine()
    {
        var (hub, sessions) = NewHub();
        var a = Join(sessions, "a", "1");
        var body = JsonNode.Parse("""
            {"type":30,"playIdx":16,"orderList":[{"skillConditionCheck":{"idx":16,"skillIdx":2,"skillCount":26,"type":"count","target":[{"charType":[1],"tribe":["ne7"],"skillTarget":"11620"}],"isPreprocess":1}}]}
            """)!.AsObject();
        Call(hub, "InjectConditionAnswers", a, "PlayActions", body);
        Assert.Null(body["knownList"]);
    }

    // tribe 7 is machine, and neither card drawn here is one
    const string Nightmare = """
        {"type":30,"playIdx":16,"orderList":[{"move":{"idx":[16],"isSelf":1,"from":10,"to":30}},
          {"move":{"idx":[24,33],"isSelf":1,"from":0,"to":10,"is_open":[0,1],"skillTarget":["11620","11630"]}},
          {"skillConditionCheck":{"idx":16,"skillIdx":2,"skillCount":26,"type":"count","target":[{"charType":[1],"tribe":["ne7"],"skillTarget":"11620"}],"isPreprocess":1}},
          {"skillConditionCheck":{"idx":16,"skillIdx":3,"skillCount":27,"type":"count","target":[{"charType":[1],"tribe":["7"],"skillTarget":"11630"}],"isPreprocess":1}},
          {"add":{"idx":[41,42],"isSelf":1,"card":{"cardId":900611010}}},
          {"move":{"idx":[24],"isSelf":1,"from":10,"to":40,"is_open":[0]}},{"move":{"idx":[33],"isSelf":1,"from":10,"to":40,"is_open":[0]}}]}
        """;

    [Fact]
    public void ACountOverTheDrawnCardsIsReadOffTheirMoves()
    {
        if (Fixtures.DataDir() is not { } dir) return;
        var sessions = new SessionManager();
        var hub = new BattleHub(sessions, new BattleDeckStore(Path.Combine(Path.GetTempPath(), $"ov-cond-{Guid.NewGuid():N}.db")),
            BaseCardIdMap.Load(dir), CardCostMap.Load(dir));
        var a = Join(sessions, "a", "1");
        var deck = Enumerable.Repeat(100111010, 40).ToArray();
        deck[16 - 1] = 112634010;
        deck[24 - 1] = deck[33 - 1] = 113641010;
        ((System.Collections.IDictionary)typeof(BattleHub).GetField("_shuffled", MF)!.GetValue(hub)!)[a.Id] = deck;
        var body = JsonNode.Parse(Nightmare)!.AsObject();
        Call(hub, "InjectConditionAnswers", a, "PlayActions", body);
        var rows = body["knownList"]!.AsArray().Select(r => (r!["skillIdx"]!.GetValue<int>(), r["count"]!.GetValue<int>())).ToList();
        Assert.Equal(new[] { (2, 2), (3, 0) }, rows);
    }

    static (BattleHub Hub, Session A)? HubWithDeck(params (int Idx, int CardId)[] slots)
    {
        if (Fixtures.DataDir() is not { } dir) return null;
        var sessions = new SessionManager();
        var hub = new BattleHub(sessions, new BattleDeckStore(Path.Combine(Path.GetTempPath(), $"ov-cond-{Guid.NewGuid():N}.db")),
            BaseCardIdMap.Load(dir), CardCostMap.Load(dir));
        var a = Join(sessions, "a", "1");
        var deck = Enumerable.Repeat(100111010, 40).ToArray();
        foreach (var (idx, id) in slots) deck[idx - 1] = id;
        ((System.Collections.IDictionary)typeof(BattleHub).GetField("_shuffled", MF)!.GetValue(hub)!)[a.Id] = deck;
        return (hub, a);
    }

    static List<(int SkillIdx, string Key, int Value)> Answered(JsonObject body) =>
        (body["knownList"] as JsonArray ?? new JsonArray()).Select(r => r!.AsObject())
            .Select(r => (r["skillIdx"]!.GetValue<int>(), r.First(kv => kv.Key is "count" or "callCount").Key,
                          r.First(kv => kv.Key is "count" or "callCount").Value!.GetValue<int>())).ToList();

    // The client writes spell_and_field as charType ["ne1"]
    const string Stumble = """
        {"playIdx":25,"orderList":[{"move":{"idx":[25],"isSelf":1,"from":10,"to":30}},
          {"move":{"idx":[11],"isSelf":1,"from":0,"to":10,"skillTarget":["12540","12550"]}},
          {"skillConditionCheck":{"idx":25,"skillIdx":4,"skillCount":13,"type":"count","target":[{"charType":[1],"skillTarget":"12540"}],"isPreprocess":1}},
          {"skillConditionCheck":{"idx":25,"skillIdx":5,"skillCount":14,"type":"callCount","target":[{"charType":["ne1"],"skillTarget":"12550"}],"isPreprocess":1}},
          {"move":{"idx":[10],"isSelf":0,"from":20,"to":30}}],"type":30,"turnState":0}
        """;

    [Fact]
    public void ANotFollowerCountReadsTheNePrefix()
    {
        if (HubWithDeck((25, 114234010), (11, 113224010)) is not var (hub, a)) return;
        var body = JsonNode.Parse(Stumble)!.AsObject();
        Call(hub, "InjectConditionAnswers", a, "PlayActions", body);
        Assert.Equal(new[] { (4, "count", 0), (5, "callCount", 1) }, Answered(body));
    }

    [Fact]
    public void ANotFollowerCountSkipsTheFollowersDrawnWithIt()
    {
        if (HubWithDeck((18, 114234010), (35, 106214010), (34, 118021010), (30, 105241010)) is not var (hub, a)) return;
        var body = JsonNode.Parse("""
            {"playIdx":18,"orderList":[{"move":{"idx":[18],"isSelf":1,"from":10,"to":30}},
              {"move":{"idx":[35,34,30],"isSelf":1,"from":0,"to":10,"skillTarget":["11840","11850"]}},
              {"skillConditionCheck":{"idx":18,"skillIdx":4,"skillCount":66,"type":"count","target":[{"charType":[1],"skillTarget":"11840"}],"isPreprocess":1}},
              {"skillConditionCheck":{"idx":18,"skillIdx":5,"skillCount":67,"type":"callCount","target":[{"charType":["ne1"],"skillTarget":"11850"}],"isPreprocess":1}},
              {"add":{"idx":[44,45],"isSelf":1,"card":{"cardId":900211020}}},{"move":{"idx":[44,45],"isSelf":1,"from":50,"to":20}}],"type":30,"turnState":0}
            """)!.AsObject();
        Call(hub, "InjectConditionAnswers", a, "PlayActions", body);
        Assert.Equal(new[] { (4, "count", 2), (5, "callCount", 1) }, Answered(body));
    }

    // The client writes a negated field as both amulet kinds (RegisterFromOptionValue)
    [Fact]
    public void ANotAmuletCountExcludesBothAmuletKinds()
    {
        if (HubWithDeck((25, 114234010), (35, 106214010), (34, 113242010), (30, 105241010)) is not var (hub, a)) return;
        var body = JsonNode.Parse(Stumble.Replace("[11]", "[35,34,30]").Replace("[\"ne1\"]", "[\"ne2\",\"ne3\"]"))!.AsObject();
        Call(hub, "InjectConditionAnswers", a, "PlayActions", body);
        Assert.Equal(new[] { (4, "count", 1), (5, "callCount", 2) }, Answered(body));
    }

    [Fact]
    public void AClanCountReadsTheMasterClan()
    {
        if (HubWithDeck((33, 105631020), (27, 107611020), (8, 108031020)) is not var (hub, a)) return;
        var body = JsonNode.Parse("""
            {"playIdx":33,"orderList":[{"move":{"idx":[33],"isSelf":1,"from":10,"to":20}},
              {"move":{"idx":[27,8],"isSelf":1,"from":0,"to":10,"skillTarget":["13310"]}},{"trigger":{"isSelf":1,"avarice":1}},
              {"skillConditionCheck":{"idx":33,"skillIdx":1,"skillCount":23,"type":"count","target":[{"clan":[0],"skillTarget":"13310"}],"isPreprocess":1}},
              {"playerParam":{"isSelf":0,"damage":2}}],"type":30,"turnState":0}
            """)!.AsObject();
        Call(hub, "InjectConditionAnswers", a, "PlayActions", body);
        Assert.Equal(new[] { (1, "count", 1) }, Answered(body));
    }

    [Fact]
    public void ATribeCountReadsWhatTheDeckCardWasGiven()
    {
        if (HubWithDeck((3, 125341020), (2, 125014010), (30, 100314010)) is not var (hub, a)) return;
        Call(hub, "TrackHidden", a, JsonNode.Parse("""
            {"playIdx":3,"orderList":[{"move":{"idx":[3],"isSelf":1,"from":10,"to":20}},
              {"alter":{"idx":[1,8,10,11,12,13,14,15,17,18,21,22,23,24,25,26,27,28,29,30,32,33,34,36,37,38,39,40],"isSelf":1,"type":"add","tribe":"a4","attachTarget":"18"}}],"type":30}
            """)!.AsObject());
        var body = JsonNode.Parse("""
            {"playIdx":2,"orderList":[{"move":{"idx":[2],"isSelf":1,"from":10,"to":30}},
              {"move":{"idx":[30],"isSelf":1,"from":0,"to":10,"skillTarget":["10230"]}},{"trigger":{"isSelf":1,"resonance":0}},
              {"skillConditionCheck":{"idx":2,"skillIdx":3,"skillCount":80,"type":"count","target":[{"charType":[4],"tribe":["4"],"skillTarget":"10230"}],"isPreprocess":1}},
              {"playerParam":{"isSelf":1,"heal":2}}],"type":30,"turnState":0}
            """)!.AsObject();
        Call(hub, "InjectConditionAnswers", a, "PlayActions", body);
        Assert.Equal(new[] { (3, "count", 1) }, Answered(body));
    }

    [Theory]
    [InlineData("\"charType\":[\"x1\"]")]
    [InlineData("\"charType\":[null]")]
    [InlineData("\"charType\":[]")]
    [InlineData("\"charType\":null")]
    [InlineData("\"clan\":[10]")]
    public void AnUnreadableFilterIsDeclined(string filter)
    {
        if (HubWithDeck((25, 114234010), (11, 113224010)) is not var (hub, a)) return;
        var body = JsonNode.Parse(Stumble.Replace("\"charType\":[\"ne1\"]", filter))!.AsObject();
        Call(hub, "InjectConditionAnswers", a, "PlayActions", body);
        Assert.Equal(new[] { (4, "count", 0) }, Answered(body));
    }

    [Theory]
    [InlineData(2, true)]
    [InlineData(3, false)]
    public void TheOwnersFirstTurnSettingDecidesWhoStarts(int setting, bool ownerFirst)
    {
        var (hub, sessions) = NewHub();
        var owner = Join(sessions, "o", "100");
        var guest = Join(sessions, "g", "200");
        Call(hub, "PinSeat", owner, true);
        Call(hub, "PinSeat", guest, false);
        ((System.Collections.Concurrent.ConcurrentDictionary<string, int>)typeof(BattleHub).GetField("_turnSelect", MF)!.GetValue(hub)!)["room1"] = setting;
        // Either side can reach Matched last
        Assert.Same(ownerFirst ? owner : guest, Call(hub, "FirstPlayer", owner, guest));
        Assert.Same(ownerFirst ? owner : guest, Call(hub, "FirstPlayer", guest, owner));
    }

    [Fact]
    public void TheNoblesDiscardIsAnsweredInARoomWithNoMirror()
    {
        if (HubWithDeck((1, DiscardAnswerTests.Noble), (2, DiscardAnswerTests.Frog)) is not { } r) return;
        // the state BeginShadow leaves when there is no pair
        ((System.Collections.IDictionary)typeof(BattleHub).GetField("_shadowOf", MF)!.GetValue(r.Hub)!)["room1"] =
            (PlayerId: "a", OtherId: "b", Pair: (Engine.MirrorPair?)null, Twin: true);
        var body = JsonNode.Parse(DiscardAnswerTests.Play)!.AsObject();
        var sent = (JsonObject)Call(r.Hub, "PrepareForPeer", r.A, "PlayActions", body, body.DeepClone().AsObject())!;
        var known = sent["knownList"]!.AsArray().Select(e => e!.AsObject()).ToList();
        Assert.Equal(new[] { (1, 1, 1, 2), (1, 1, 1, 2) }, known.Where(e => e.ContainsKey("param"))
            .Select(e => ((int)e["idx"]!, (int)e["skillIdx"]!, (int)e["skillCount"]!, (int)e["param"]!)).ToArray());
        Assert.Contains(known, e => (int)e["idx"]! == 2 && (int?)e["cardId"] == DiscardAnswerTests.Frog);
    }

    // A count of 0 still needs an answer, or the peer skips the damage and the heal
    const string Auction = """
        {"playIdx":4,"orderList":[{"move":{"idx":[4],"isSelf":1,"from":10,"to":30}},
          {"move":{"idx":[1],"isSelf":1,"from":0,"to":10,"skillTarget":["10440","10450"]}},
          {"skillConditionCheck":{"idx":4,"skillIdx":4,"skillCount":115,"type":"count","target":[{"tribe":["2","1"],"skillTarget":"10440"}],"isPreprocess":1}},
          {"skillConditionCheck":{"idx":4,"skillIdx":5,"skillCount":116,"type":"count","target":[{"tribe":["2","1"],"skillTarget":"10450"}],"isPreprocess":1}},
          {"playerParam":{"isSelf":0,"damage":2}},{"playerParam":{"isSelf":1,"heal":2}}],"type":30,"turnState":0}
        """;

    [Fact]
    public void TheAuctionIsAnsweredInARoomWithNoMirror()
    {
        if (HubWithDeck((4, SavedTargetAnswerTests.Auction)) is not { } r) return;
        ((System.Collections.IDictionary)typeof(BattleHub).GetField("_shadowOf", MF)!.GetValue(r.Hub)!)["room1"] =
            (PlayerId: "a", OtherId: "b", Pair: (Engine.MirrorPair?)null, Twin: true);
        var body = JsonNode.Parse(Auction)!.AsObject();
        var sent = (JsonObject)Call(r.Hub, "PrepareForPeer", r.A, "PlayActions", body, body.DeepClone().AsObject())!;
        Assert.Equal(new[] { (4, 115, 0), (5, 116, 0) }, sent["knownList"]!.AsArray().Select(e => e!.AsObject())
            .Where(e => e.ContainsKey("count")).Select(e => ((int)e["skillIdx"]!, (int)e["skillCount"]!, (int)e["count"]!)).ToArray());
    }

    [Theory]
    [InlineData("[\"2\",\"1\"]", 2)]
    [InlineData("[\"2\"]", 1)]
    [InlineData("[\"ne2\",\"ne1\"]", 1)]
    [InlineData("[\"ne2\"]", 2)]
    [InlineData("[\"2\",\"x1\"]", null)]
    [InlineData("[]", null)]
    public void ACountOverTwoTribesTakesACardOfEither(string tribe, int? count)
    {
        if (HubWithDeck((4, SavedTargetAnswerTests.Auction), (1, SavedTargetAnswerTests.Lord), (2, SavedTargetAnswerTests.Legion)) is not var (hub, a)) return;
        var body = JsonNode.Parse(Auction.Replace("\"idx\":[1]", "\"idx\":[1,2,3]").Replace("[\"2\",\"1\"]", tribe))!.AsObject();
        Call(hub, "InjectConditionAnswers", a, "PlayActions", body);
        Assert.Equal(count is { } n ? new[] { (4, "count", n), (5, "count", n) } : [], Answered(body));
    }

    const string Discarded = """
        {"type":31,"playIdx":1,"orderList":[{"skillConditionCheck":{"idx":1,"skillIdx":1,"skillCount":5,"type":"param","target":[{"idx":[2,3],"state":30}],"condition":{"baseCost":"max"},"isPreprocess":1}}],
         "knownList":[{"idx":1,"cardId":117211010,"isSelf":0,"is_open":1},{"idx":2,"cardId":124211010,"isSelf":0,"is_open":1,"from":10},{"idx":3,"cardId":101221060,"isSelf":0,"is_open":1,"from":10}]}
        """;

    // The ledger knows every card here, so a null shows the answer is not read off it
    [Theory]
    [InlineData("", "", 5)]
    [InlineData("\"type\":\"param\"", "\"type\":\"count\"", null)]
    [InlineData("\"max\"}", "\"max\",\"atk\":\"max\"}", null)]
    [InlineData("\"max\"", "\"min\"", null)]
    [InlineData("\"state\":30", "\"state\":20", null)]
    [InlineData("\"state\":30", "\"state\":30,\"charType\":[1]", null)]
    [InlineData("\"state\":30}]", "\"state\":30},{\"idx\":[2],\"state\":30}]", null)]
    [InlineData("[2,3]", "[]", null)]
    [InlineData(",{\"idx\":3,\"cardId\":101221060,\"isSelf\":0,\"is_open\":1,\"from\":10}", "", null)]
    [InlineData("\"idx\":3,\"cardId\":101221060,", "\"idx\":3,", null)]
    [InlineData("\"cardId\":101221060,\"isSelf\":0", "\"cardId\":101221060,\"isSelf\":1", null)]
    public void ADiscardIsReadOnlyOffWhatTheMessageShows(string from, string to, int? param)
    {
        if (HubWithDeck((1, DiscardAnswerTests.Noble), (2, DiscardAnswerTests.Frog), (3, 101221060)) is not { } r) return;
        Assert.True(from == "" || Discarded.Contains(from));
        var body = JsonNode.Parse(from == "" ? Discarded : Discarded.Replace(from, to))!.AsObject();
        var before = body["knownList"]!.AsArray().Count;
        Call(r.Hub, "InjectConditionAnswers", r.A, "PlayActions", body);
        var rows = body["knownList"]!.AsArray().Skip(before).ToList();
        if (param is null) Assert.Empty(rows);
        else Assert.Equal(param, (int?)Assert.Single(rows)!["param"]);
    }
}
