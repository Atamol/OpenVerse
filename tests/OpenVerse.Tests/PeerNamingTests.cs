using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using OpenVerse.Battle;
using OpenVerse.Common;

namespace OpenVerse.Tests;

[Collection("Sqlite")]
public class PeerNamingTests
{
    const BindingFlags MF = BindingFlags.NonPublic | BindingFlags.Instance;

    sealed class Rig
    {
        public BattleHub Hub = null!;
        public Session B = null!;

        public Dictionary<int, int> Ledger =>
            (Dictionary<int, int>)typeof(BattleHub).GetMethod("LedgerFor", MF)!.Invoke(Hub, [B])!;

        public JsonObject Send(string uri, string json) =>
            (JsonObject)typeof(BattleHub).GetMethod("PrepareForPeer", MF)!
                .Invoke(Hub, [B, uri, JsonNode.Parse(json)!.AsObject(), null])!;
    }

    static Rig NewRig()
    {
        var sessions = new SessionManager();
        var db = Path.Combine(Path.GetTempPath(), $"ov-naming-{Guid.NewGuid():N}.db");
        var s = (Session)RuntimeHelpers.GetUninitializedObject(typeof(Session));
        void Set(string prop, object val) => typeof(Session).GetField($"<{prop}>k__BackingField", MF)!.SetValue(s, val);
        Set("Id", "sessB");
        Set("BattleId", "battle1");
        Set("ViewerId", "1002");
        Set("RemoteIp", "");
        Set("Redraws", new Dictionary<int, int>());
        sessions.Add(s);
        return new Rig { Hub = new BattleHub(sessions, new BattleDeckStore(db), new(), new()), B = s };
    }

    static JsonObject Entry(JsonObject body, int idx) =>
        Assert.Single(body["knownList"]!.AsArray(), e => e!["idx"]!.GetValue<int>() == idx)!.AsObject();

    const string GravekeeperEvolve = """
        {"playIdx":23,"targetList":[{"targetIdx":38,"isSelf":1,"selectSkillIndex":[0]}],
         "keyAction":[{"type":6,"selectCard":{"cardIdx":[38],"open":1}}],
         "orderList":[{"evolution":{"idx":[23],"isSelf":1}},{"trigger":{"isSelf":1,"useEp":1}},
                      {"move":{"idx":[38],"isSelf":1,"from":10,"to":20}},{"move":{"idx":[38],"isSelf":1,"from":20,"to":30}},
                      {"move":{"idx":[16],"isSelf":0,"from":20,"to":30}},{"playerParam":{"isSelf":1,"heal":3}}],
         "type":21,"turnState":0}
        """;

    [Fact]
    public void AnEvolveBurialNamesTheBuriedHandCard()
    {
        var r = NewRig();
        r.Ledger[23] = 117521010;
        r.Ledger[38] = 116541020;
        var e = Entry(r.Send("PlayActions", GravekeeperEvolve), 38);
        Assert.Equal(116541020, e["cardId"]!.GetValue<int>());
        Assert.Equal((0, 1), (e["isSelf"]!.GetValue<int>(), e["is_open"]!.GetValue<int>()));
    }

    [Fact]
    public void TheEvolverItselfIsNotListed()
    {
        var r = NewRig();
        r.Ledger[23] = 117521010;
        r.Ledger[38] = 116541020;
        var kl = r.Send("PlayActions", GravekeeperEvolve)["knownList"]!.AsArray();
        Assert.Single(kl);
        Assert.Null(kl[0]!["cost"]);
    }

    const string CopyEvolve = """
        {"playIdx":24,"targetList":[{"targetIdx":21,"isSelf":1,"selectSkillIndex":[0],"skillIndex":[0]}],
         "orderList":[{"evolution":{"idx":[24],"isSelf":1}},{"trigger":{"isSelf":1,"useEp":1}},
                      {"add":{"idx":[50],"isSelf":1,"card":{"baseIdx":21,"isPremium":0}}},{"move":{"idx":[50],"isSelf":1,"from":50,"to":10}},
                      {"add":{"idx":[51],"isSelf":1,"card":{"baseIdx":21,"isPremium":0}}},{"move":{"idx":[51],"isSelf":1,"from":50,"to":0}},
                      {"trigger":{"isSelf":1,"resonance":1}}],
         "type":21,"turnState":0}
        """;

    [Fact]
    public void AnEvolveTargetInHandIsNamed()
    {
        var r = NewRig();
        r.Ledger[24] = 130841030;
        r.Ledger[21] = 132841030;
        var body = r.Send("PlayActions", CopyEvolve);
        Assert.Equal(132841030, Entry(body, 21)["cardId"]!.GetValue<int>());
        // The copies went to hand and deck, which stay hidden
        Assert.Single(body["knownList"]!.AsArray());
        Assert.Equal((132841030, 132841030), (r.Ledger[50], r.Ledger[51]));
    }

    [Fact]
    public void APlainEvolveGetsNoKnownList()
    {
        var r = NewRig();
        r.Ledger[24] = 130841030;
        var body = r.Send("PlayActions", """
            {"playIdx":24,"orderList":[{"evolution":{"idx":[24],"isSelf":1}},{"trigger":{"isSelf":1,"useEp":1}}],"type":20,"turnState":0}
            """);
        Assert.Null(body["knownList"]);
    }

    [Fact]
    public void AnEvolveSummonIsNamedInBothChannels()
    {
        var r = NewRig();
        r.Ledger[24] = 110241030;
        r.Ledger[7] = 111211030;
        r.Ledger[6] = 100211010;
        var body = r.Send("PlayActions", """
            {"playIdx":24,"orderList":[{"evolution":{"idx":[24],"isSelf":1}},{"trigger":{"isSelf":1,"useEp":1}},{"move":{"idx":[7,6],"isSelf":1,"from":0,"to":20}}],
             "uList":[{"idxList":[7,6],"from":0,"to":20,"isSelf":1,"skill":"24|30|0","randomTargetIdx":[0,1]}],"type":20,"turnState":0}
            """);
        Assert.Equal(111211030, Entry(body, 7)["cardId"]!.GetValue<int>());
        Assert.Equal(100211010, Entry(body, 6)["cardId"]!.GetValue<int>());
        var ul = body["uList"]!.AsArray();
        Assert.Equal(new[] { 111211030, 100211010 }, ul.Select(u => u!["cardId"]!.GetValue<int>()));
        Assert.Equal(new[] { "[0]", "[1]" }, ul.Select(u => u!["randomTargetIdx"]!.ToJsonString()));
    }

    [Fact]
    public void AnOpenedCardCarriesWhatItPickedUpInHand()
    {
        var r = NewRig();
        r.Ledger[31] = 132241030;
        r.Send("PlayActions", """
            {"playIdx":31,"orderList":[{"move":{"idx":[31],"isSelf":1,"from":10,"to":20}},{"add":{"idx":[53],"isSelf":1,"card":{"cardId":900244080}}},
              {"move":{"idx":[53],"isSelf":1,"from":50,"to":10}},{"alter":{"idx":[53],"isSelf":1,"type":"add","other":"o","attachTarget":"253"}}],
             "type":30,"turnState":0}
            """);
        var body = r.Send("TurnEndActions", """
            {"orderList":[{"trigger":{"isSelf":1,"turnEndRestore":[33,16,18,34,49,50,51,52,53],"canEvolve":1}},{"trigger":{"isSelf":1,"maxAtk":3}},
              {"move":{"idx":[53],"isSelf":1,"from":10,"to":30,"is_open":[0]}},{"playerParam":{"isSelf":1,"heal":2}},
              {"trigger":{"isSelf":1,"revenge":0}},{"trigger":{"isSelf":1,"avarice":0}}],"turnState":0}
            """);
        var e = Entry(body, 53);
        Assert.Equal(900244080, e["cardId"]!.GetValue<int>());
        Assert.Equal(10, e["from"]!.GetValue<int>());
        Assert.Equal("253", e["attachTarget"]!.GetValue<string>());
    }

    [Fact]
    public void AnOpenedCardWithNothingInHandStaysBare()
    {
        var r = NewRig();
        r.Ledger[6] = 125134010;
        var body = r.Send("TurnEndActions", """
            {"orderList":[{"trigger":{"isSelf":1,"maxAtk":1}},{"move":{"idx":[6],"isSelf":1,"from":0,"to":10,"is_open":[0]}}],"turnState":0}
            """);
        var e = Entry(body, 6);
        Assert.Null(e["attachTarget"]);
        Assert.Null(e["spellboost"]);
    }

    // With no from, the peer takes the zone off its own card at that index, and it has no 43
    const string BanishPastForty = """
        {"playIdx":25,"orderList":[{"move":{"idx":[25],"isSelf":1,"from":10,"to":20}},{"move":{"idx":[23],"isSelf":1,"from":0,"to":10}},
          {"trigger":{"isSelf":1,"resonance":0}},{"trigger":{"isSelf":1,"avarice":1}},{"move":{"idx":[24,43],"isSelf":1,"from":0,"to":40}},
          {"openMyCards":{"idx":[43]}},{"add":{"idx":[44],"isSelf":1,"card":{"cardId":131641020}}},{"move":{"idx":[44],"isSelf":1,"from":50,"to":20}},
          {"openMyCards":{"idx":[43]}},{"move":{"idx":[44],"isSelf":1,"from":20,"to":10}},{"trigger":{"isSelf":1,"returnCard":1}}],
         "uList":[{"idxList":[23],"from":0,"to":10,"isSelf":1,"skill":"25|49|0"}],"type":30,"turnState":0}
        """;

    [Fact]
    public void ADeckCardBanishedPastFortySaysItCameFromTheDeck()
    {
        var r = NewRig();
        r.Ledger[25] = 132631020;
        r.Ledger[24] = 131641030;
        r.Ledger[43] = 131641020;
        var body = r.Send("PlayActions", BanishPastForty);
        var e = Entry(body, 43);
        Assert.Equal((131641020, 0), (e["cardId"]!.GetValue<int>(), e["from"]!.GetValue<int>()));
        Assert.Null(e["to"]);
        Assert.Equal(0, Entry(body, 24)["from"]!.GetValue<int>());
    }

    // The peer's own 14 can sit in its hand, so an index below 40 needs from too
    [Fact]
    public void ADeckCardBanishedBelowFortySaysItCameFromTheDeck()
    {
        var r = NewRig();
        r.Ledger[24] = 120341010;
        r.Ledger[19] = 116334010;
        r.Ledger[14] = 120341030;
        var body = r.Send("PlayActions", """
            {"playIdx":24,"orderList":[{"move":{"idx":[24],"isSelf":1,"from":10,"to":20}},{"add":{"idx":[42],"isSelf":1,"card":{"cardId":900344100}}},
              {"move":{"idx":[42],"isSelf":1,"from":50,"to":10}},{"move":{"idx":[19,14],"isSelf":1,"from":0,"to":40}},
              {"add":{"idx":[43],"isSelf":1,"card":{"cardId":900331040}}},{"move":{"idx":[43],"isSelf":1,"from":50,"to":20}},
              {"openMyCards":{"idx":[14]}},{"add":{"idx":[44],"isSelf":1,"card":{"cardId":120341030}}},{"move":{"idx":[44],"isSelf":1,"from":50,"to":10}}],
             "type":30,"turnState":0}
            """);
        var e = Entry(body, 14);
        Assert.Equal((120341030, 0), (e["cardId"]!.GetValue<int>(), e["from"]!.GetValue<int>()));
        Assert.Null(e["to"]);
    }

    [Fact]
    public void AHandCardShownWithoutAMoveSaysItIsInHand()
    {
        var r = NewRig();
        r.Ledger[7] = 900131040;
        r.Send("TurnStart", """{"orderList":[{"move":{"idx":[7],"isSelf":1,"from":0,"to":10}}],"turnState":0}""");
        var body = r.Send("TurnEndActions", """
            {"orderList":[{"trigger":{"isSelf":1,"turnEndRestore":[1,2,3,7],"canEvolve":1}},{"openMyCards":{"idx":[7]}},
              {"playerParam":{"isSelf":1,"buffUnit":1}}],"turnState":0}
            """);
        Assert.Equal(10, Entry(body, 7)["from"]!.GetValue<int>());
    }

    static JsonObject UEntry(JsonObject body, int idx) =>
        Assert.Single(body["uList"]!.AsArray(), e => e!["idxList"]!.AsArray().Select(n => n!.GetValue<int>()).Contains(idx))!.AsObject();

    [Fact]
    public void ADeckSummonCarriesTheDeckBuffs()
    {
        var r = NewRig();
        r.Ledger[12] = 122414010;
        r.Ledger[5] = 120441020;
        r.Ledger[34] = 123431010;
        r.Ledger[20] = 122441030;
        r.Ledger[6] = 123421010;
        r.Send("PlayActions", """
            {"playIdx":12,"orderList":[{"move":{"idx":[12],"isSelf":1,"from":10,"to":30}},{"alter":{"idx":[1,4,5],"isSelf":1,"type":"add","spellboost":"a1","attachTarget":"0"}},
              {"alter":{"idx":[2,3,6,7,8,10,11,13,14,15,16,17,18,19,20,21,22,23,24,25,27,28,30,32,34,35,37,39],"isSelf":1,"type":"add","life":"a+1","attachTarget":"1"}}],
             "uList":[{"idxList":[2,3,6,7,8,10,11,13,14,15,16,17,18,19,20,21,22,23,24,25,27,28,30,32,34,35,37,39],"from":0,"to":0,"isSelf":1,"skill":"12|1|0"}],"type":30,"turnState":0}
            """);
        r.Send("PlayActions", """
            {"playIdx":5,"keyAction":[{"type":2,"cardId":120441020}],"orderList":[{"metamorphose":{"idx":[5],"isSelf":1,"after":{"cardId":800444080}}},
              {"move":{"idx":[5],"isSelf":1,"from":10,"to":30}},{"alter":{"idx":[1,4,24],"isSelf":1,"type":"add","spellboost":"a1","attachTarget":"13"}},
              {"add":{"idx":[41],"isSelf":1,"card":{"cardId":120441020}}},{"move":{"idx":[41],"isSelf":1,"from":50,"to":0}},{"trigger":{"isSelf":1,"resonance":0}},
              {"alter":{"idx":[2,3,6,7,8,10,11,13,14,15,16,17,18,19,20,21,22,23,25,27,28,30,32,34,35,37,39,41],"isSelf":1,"type":"add","life":"a+1","attachTarget":"15"}},
              {"add":{"idx":[42],"isSelf":1,"card":{"cardId":900444030}}},{"move":{"idx":[42],"isSelf":1,"from":50,"to":10}}],
             "uList":[{"idxList":[2,3,6,7,8,10,11,13,14,15,16,17,18,19,20,21,22,23,25,27,28,30,32,34,35,37,39,41],"from":0,"to":0,"isSelf":1,"skill":"5|15|0"}],"type":30,"turnState":0}
            """);
        var body = r.Send("PlayActions", """
            {"playIdx":34,"orderList":[{"move":{"idx":[34],"isSelf":1,"from":10,"to":20}},{"move":{"idx":[20],"isSelf":1,"from":0,"to":20}},
              {"trigger":{"isSelf":1,"resonance":1}},{"playerParam":{"isSelf":1,"addPP":2}},{"move":{"idx":[6],"isSelf":1,"from":0,"to":20}},
              {"trigger":{"isSelf":1,"resonance":0}}],
             "uList":[{"idxList":[20],"from":0,"to":20,"isSelf":1,"skill":"34|34|0","randomTargetIdx":[0]},
                      {"idxList":[6],"from":0,"to":20,"isSelf":1,"skill":"34|36|0","randomTargetIdx":[0]}],"type":30,"turnState":0}
            """);
        foreach (var e in new[] { UEntry(body, 20), UEntry(body, 6), Entry(body, 20), Entry(body, 6) })
        {
            Assert.Equal(2, e["addLife"]!.GetValue<int>());
            Assert.Equal("1,15", e["attachTarget"]!.GetValue<string>());
            Assert.Null(e["addAtk"]);
        }
        Assert.Equal(123421010, UEntry(body, 6)["cardId"]!.GetValue<int>());
    }

    [Fact]
    public void ThreeDeckBuffsRideEachSummonedSlice()
    {
        var r = NewRig();
        r.Ledger[40] = 115234010;
        r.Ledger[21] = 100211010;
        r.Ledger[29] = 115231010;
        r.Ledger[22] = 119211020;
        foreach (var (by, count, deck) in new[]
                 {
                     (1, 25, "7,9,10,11,12,15,20,21,22,27,28,29,39"),
                     (35, 41, "9,10,11,12,15,20,21,22,27,28,29"),
                     (17, 64, "9,10,11,12,15,20,21,22,28,29"),
                 })
        {
            r.Ledger[by] = 118241030;
            r.Send("PlayActions", $$$"""
                {"playIdx":{{{by}}},"orderList":[{"evolution":{"idx":[{{{by}}}],"isSelf":1}},
                  {"skillConditionCheck":{"idx":{{{by}}},"skillIdx":0,"skillCount":{{{count}}},"type":"count_check","target":[{"tribe":["ne2"],"state":0,"charType":[1],"excludeList":[118241030]}],"condition":"gt0"}},
                  {"alter":{"idx":[{{{deck}}}],"isSelf":1,"type":"add","atk":"a+2","life":"a+2","attachTarget":"{{{count}}}"}}],
                 "uList":[{"idxList":[{{{deck}}}],"from":0,"to":0,"isSelf":1,"skill":"{{{by}}}|{{{count}}}|0"}],"type":20,"turnState":0}
                """);
        }
        var body = r.Send("PlayActions", """
            {"playIdx":40,"orderList":[{"move":{"idx":[40],"isSelf":1,"from":10,"to":30}},{"alter":{"idx":[4,18,25],"isSelf":1,"type":"add","spellboost":"a1","attachTarget":"97"}},
              {"move":{"idx":[21,29],"isSelf":1,"from":0,"to":20}},{"move":{"idx":[22],"isSelf":1,"from":0,"to":20}},{"trigger":{"isSelf":1,"resonance":0}},
              {"evolution":{"idx":[21,29,22],"isSelf":1}}],
             "uList":[{"idxList":[21,29],"from":0,"to":20,"isSelf":1,"skill":"40|98|0","randomTargetIdx":[0,1]},
                      {"idxList":[22],"from":0,"to":20,"isSelf":1,"skill":"40|100|0","randomTargetIdx":[0]}],"type":30,"turnState":0}
            """);
        Assert.Equal(3, body["uList"]!.AsArray().Count);
        foreach (var ix in new[] { 21, 29, 22 })
            foreach (var e in new[] { UEntry(body, ix), Entry(body, ix) })
            {
                Assert.Equal((6, 6), (e["addAtk"]!.GetValue<int>(), e["addLife"]!.GetValue<int>()));
                Assert.Equal("25,41,64", e["attachTarget"]!.GetValue<string>());
            }
    }

    [Fact]
    public void AReanimatedCardCarriesNothingFromTheDeck()
    {
        var r = NewRig();
        r.Ledger[1] = 118241030;
        r.Ledger[21] = 100211010;
        r.Send("PlayActions", """
            {"playIdx":1,"orderList":[{"evolution":{"idx":[1],"isSelf":1}},{"alter":{"idx":[21],"isSelf":1,"type":"add","atk":"a+2","life":"a+2","attachTarget":"25"}}],"type":20,"turnState":0}
            """);
        r.Send("PlayActions", """
            {"playIdx":40,"orderList":[{"move":{"idx":[21],"isSelf":1,"from":0,"to":20}}],
             "uList":[{"idxList":[21],"from":0,"to":20,"isSelf":1,"skill":"40|98|0"}],"type":30,"turnState":0}
            """);
        r.Send("PlayActions", """{"playIdx":21,"orderList":[{"move":{"idx":[21],"isSelf":1,"from":20,"to":30}}],"type":10,"turnState":0}""");
        var body = r.Send("PlayActions", """
            {"playIdx":40,"orderList":[{"move":{"idx":[21],"isSelf":1,"from":30,"to":20}}],
             "uList":[{"idxList":[21],"from":30,"to":20,"isSelf":1,"skill":"40|99|0"}],"type":30,"turnState":0}
            """);
        Assert.Null(UEntry(body, 21)["addAtk"]);
        Assert.Null(Entry(body, 21)["addAtk"]);
        Assert.Equal(30, Entry(body, 21)["from"]!.GetValue<int>());
    }
}
