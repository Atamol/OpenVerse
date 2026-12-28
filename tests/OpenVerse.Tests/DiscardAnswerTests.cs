using System.Text.Json.Nodes;
using OpenVerse.Engine;

namespace OpenVerse.Tests;

// 無私の貴族's client asks for its powerup and never answers, and a receiver with no answer skips the powerup
[Collection("Engine")]
public class DiscardAnswerTests
{
    internal const int Noble = 117211010;
    internal const int Frog = 124211010;     // 帳場ガエル, base cost 2
    const int Filler = 100111010;

    const string Question = """{"idx":1,"skillIdx":1,"skillCount":1,"type":"param","target":[{"idx":[2],"state":30}],"condition":{"baseCost":"max"},"isPreprocess":1}""";

    internal static readonly string Play =
        """{"playIdx":1,"targetList":[{"targetIdx":2,"isSelf":1,"selectSkillIndex":[0]}],"orderList":[{"move":{"idx":[1],"isSelf":1,"from":10,"to":20}},"""
        + """{"move":{"idx":[2],"isSelf":1,"from":10,"to":30}},{"skillConditionCheck":""" + Question + """},{"skillConditionCheck":""" + Question + "},"
        + """{"playerParam":{"isSelf":1,"buffUnit":1}}],"type":31,"turnState":0}""";

    static MirrorPair? Pair(string csv, string name)
    {
        var deck = Enumerable.Repeat(Filler, 40).ToArray();
        deck[0] = Noble;
        deck[1] = Frog;
        var p = MirrorPair.Boot(csv, name);
        if (!p.Ready) { p.Dispose(); return null; }
        p.Begin(7, aFirst: true, deck, Enumerable.Repeat(Filler, 40).ToArray(), [1, 2, 3], [1, 2, 3], _ => { });
        p.Observe("TurnStart", JsonNode.Parse("""{"orderList":[{"playerParam":{"isSelf":1,"maxPP":1}},{"trigger":{"isSelf":1,"turnStartRestore":1}},{"trigger":{"isSelf":0,"turnDamageFromUnit":0}},{"move":{"idx":[4],"isSelf":1,"from":0,"to":10}}],"turnState":0}""")!.AsObject(),
                  fromA: true, _ => { });
        p.WaitIdle();
        return p;
    }

    static JsonArray Questions() => new(JsonNode.Parse(Question), JsonNode.Parse(Question));

    [Theory]
    [InlineData(true, "11")]
    [InlineData(false, "9")]
    public void TheTwinAnswersOffTheCardItDiscarded(bool answered, string peerAtk)
    {
        if (Fixtures.CardMasterCsv() is not { } csv) return;
        using var p = Pair(csv, $"noble-{answered}");
        if (p is null) return;

        p.ObserveActor("PlayActions", JsonNode.Parse(Play)!.AsObject(), fromA: true, _ => { });
        Assert.True(p.A.TryCards(isSelfPlayer: true, out var own), "the actor's board gave no cards");
        Assert.Equal(("11", "9"), (own["field.1.atk"], own["field.1.life"]));

        // Without fromTwin CreateList gets no selected cards and throws, so the question is declined
        Assert.False(p.A.TryConditionAnswers(true, 1, Questions(), out _));
        Assert.True(p.A.TryConditionAnswers(true, 1, Questions(), out var rows, fromTwin: true));
        Assert.Equal(new[] { 2, 2 }, rows.Select(r => (int)r!["param"]!).ToArray());
        Assert.All(rows, r => Assert.Equal((1, 1, 1), ((int)r!["idx"]!, (int)r["skillIdx"]!, (int)r["skillCount"]!)));

        var delivered = JsonNode.Parse(Play)!.AsObject();
        delivered.Remove("targetList");
        delivered["oppoTargetList"] = JsonNode.Parse("""[{"targetIdx":2,"isSelf":1,"selectSkillIndex":[0]}]""");
        // The receiver would bill the printed 9 against the turn's 1 PP
        var known = JsonNode.Parse($$"""[{"idx":1,"cardId":{{Noble}},"isSelf":0,"is_open":1,"cost":1},{"idx":2,"cardId":{{Frog}},"isSelf":0,"is_open":1,"from":10}]""")!.AsArray();
        if (answered) foreach (var r in rows) known.Add(r!.DeepClone());
        delivered["knownList"] = known;
        p.B.Observe("PlayActions", delivered, isPlayer: false, _ => { });
        Assert.True(p.WaitIdle());
        Assert.True(p.B.TryCards(isSelfPlayer: false, out var seen), "the receiver's board gave no cards");
        Assert.Equal(peerAtk, seen["field.1.atk"]);
    }
}
