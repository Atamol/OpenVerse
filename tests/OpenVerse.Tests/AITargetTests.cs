using System.Collections;
using System.Reflection;
using OpenVerse.Engine;

namespace OpenVerse.Tests;

[Collection("Engine")]
public class AITargetTests
{
    const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    static int[] Deck() =>
        Enumerable.Range(0, 40).Select(i => new[] { 100011010, 900011080, 100011020, 100011030 }[i % 4]).ToArray();

    sealed record Board(Assembly Client, Type Cards, IList LiveHand, IList CloneHand);

    static void OnBoard(string name, Action<Board> test, int[]? deck = null)
    {
        if (Fixtures.CardMasterCsv() is not { } csv) return;
        var alc = new EngineContext(name);
        var host = alc.LoadFromAssemblyPath(Fixtures.CopiedEngineHost);
        var match = host.GetType("OpenVerse.EngineHost.ShadowMatch")!;
        Assert.True((bool)match.GetMethod("Boot")!.Invoke(null, [csv])!, match.GetProperty("LastError")!.GetValue(null) as string);
        var h = (int)match.GetMethod("Create")!.Invoke(null, [7, true, deck ?? Deck(), deck ?? Deck(), new[] { 1, 2, 3 }, new[] { 1, 2, 3 }, 0, 0, 10, 10])!;
        Assert.True(h > 0, match.GetProperty("LastError")!.GetValue(null) as string);
        try
        {
            var cs = alc.Assemblies.Single(a => a.GetName().Name == "Assembly-CSharp");
            var mgr = cs.GetType("BattleManagerBase")!.GetMethod("GetIns", Any)!.Invoke(null, null)!;
            object Prop(object o, string p) => o.GetType().GetProperty(p, Any)?.GetValue(o) ?? o.GetType().GetField(p, Any)!.GetValue(o)!;
            var pairType = cs.GetType("Wizard.BattlePlayerPair")!;
            var pair = Activator.CreateInstance(pairType, Prop(mgr, "BattlePlayer"), Prop(mgr, "BattleEnemy"))!;
            var clone = pairType.GetMethod("VirtualClone")!;
            var cloned = clone.Invoke(pair, [clone.GetParameters()[0].ParameterType.GetProperty("All")!.GetValue(null)])!;
            test(new Board(cs, host.GetType("HeadlessCards")!, (IList)Prop(Prop(pair, "Self"), "HandCardList"),
                           (IList)Prop(Prop(cloned, "Self"), "HandCardList")));
        }
        finally { match.GetMethod("Close")!.Invoke(null, [h]); }
    }

    static int Index(object card) => (int)card.GetType().GetProperty("Index", Any)!.GetValue(card)!;

    static object Member(object o, string name) => o.GetType().GetProperty(name, Any)!.GetValue(o)!;

    static IList Targets(Board b, params object[] cards)
    {
        var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(b.Client.GetType("BattleCardBase")!))!;
        foreach (var c in cards) list.Add(c);
        return list;
    }

    [Fact]
    public void ACardOffTheClonedBoardIsSwappedForTheLiveOne()
    {
        OnBoard("AI-TARGETS-LIVE", b =>
        {
            var live = b.LiveHand[1]!;
            var copy = b.CloneHand.Cast<object>().Single(c => Index(c) == Index(live));
            Assert.NotSame(live, copy);
            var targets = Targets(b, copy, b.LiveHand[0]!);
            var swap = b.Cards.GetMethod("LiveTargets")!;
            Assert.Same(targets, swap.Invoke(null, [targets]));
            Assert.Same(live, targets[0]);
            Assert.Same(b.LiveHand[0], targets[1]);
            Assert.Null(swap.Invoke(null, [null]));
        });
    }

    [Fact]
    public void TheBoundedSwapWritesNothingPastEitherEnd()
    {
        OnBoard("AI-TARGETS-BOUND", b =>
        {
            var at = b.Cards.GetMethod("SelectableAt")!;
            var set = b.Cards.GetMethod("SetTarget")!;
            var targets = Targets(b, b.LiveHand[0]!);
            Assert.Null(at.Invoke(null, [b.LiveHand, b.LiveHand.Count]));
            set.Invoke(null, [targets, 0, at.Invoke(null, [b.LiveHand, b.LiveHand.Count])]);
            set.Invoke(null, [targets, 1, b.LiveHand[1]]);
            Assert.Single(targets);
            Assert.Same(b.LiveHand[0], targets[0]);
            set.Invoke(null, [targets, 0, at.Invoke(null, [b.LiveHand, 2])]);
            Assert.Same(b.LiveHand[2], targets[0]);
        });
    }

    // The client reads the default select-all filter as no pick, even on a select skill
    [Fact]
    public void ASelectSkillsPickIsCheckedAndNothingElseChanges()
    {
        const int clumsyTrust = 121724010;
        OnBoard("AI-TARGETS-SELECT", b =>
        {
            var spell = b.LiveHand.Cast<object>().First(c => (int)Member(c, "CardId") == clumsyTrust);
            var skills = ((IEnumerable)Member(spell, "Skills")).Cast<object>().ToList();
            var select = skills.Single(b.Client.GetType("Skill_select")!.IsInstanceOfType);
            var takesNoPick = b.Cards.GetMethod("TakesNoPick")!;
            Assert.Equal("SkillSelectAllFilter", Member(select, "ApplySelectFilter").GetType().Name);
            Assert.False((bool)takesNoPick.Invoke(null, [select])!);
            Assert.True(skills.Count > 1);
            foreach (var s in skills.Where(s => s != select))
                Assert.Equal(Member(s, "ApplySelectFilter").GetType().Name == "SkillSelectAllFilter", (bool)takesNoPick.Invoke(null, [s])!);
        }, Enumerable.Repeat(clumsyTrust, 40).ToArray());
    }
}
