using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using OpenVerse.Engine;

namespace OpenVerse.Tests;

// Two instances sharing one engine still print two plausible boards, since only the static BattleManagerBase.main is
// stolen, so these tests compare identity and not boards
[Collection("Engine")]
public class EngineContextTests
{
    const BindingFlags PubS = BindingFlags.Public | BindingFlags.Static;
    const BindingFlags NonPubS = BindingFlags.NonPublic | BindingFlags.Static;

    static string? Csv() => Fixtures.CardMasterCsv();

    static int[] Deck() =>
        Enumerable.Range(0, 40).Select(i => new[] { 100011010, 900011080, 100011020, 100011030 }[i % 4]).ToArray();

    static (EngineContext Alc, Type Host) Instance(string name, string csv)
    {
        var alc = new EngineContext(name);
        var host = alc.LoadFromAssemblyPath(Path.Combine(AppContext.BaseDirectory, "OpenVerse.EngineHost.dll"))
                      .GetType("OpenVerse.EngineHost.ShadowMatch")!;
        Assert.True((bool)host.GetMethod("Boot", PubS)!.Invoke(null, [csv])!,
                    host.GetProperty("LastError", PubS)!.GetValue(null) as string);
        return (alc, host);
    }

    static Assembly EngineOf(EngineContext alc) => alc.Assemblies.Single(a => a.GetName().Name == "Assembly-CSharp");
    static object? Live(Type bmb) => bmb.GetField("main", NonPubS)!.GetValue(null);

    [Fact]
    public void TwoInstancesDoNotShareTheEnginesBattleManager()
    {
        if (Csv() is not { } csv) return;

        var (alcA, hostA) = Instance("ENGINE-A", csv);
        var (alcB, hostB) = Instance("ENGINE-B", csv);

        var csA = EngineOf(alcA);
        var csB = EngineOf(alcB);
        Assert.NotSame(csA, csB);
        Assert.Same(alcA, AssemblyLoadContext.GetLoadContext(csA));
        Assert.NotSame(AssemblyLoadContext.Default, AssemblyLoadContext.GetLoadContext(csA));

        // AssemblyQualifiedName is the same in both, so only identity tells them apart
        var bmbA = csA.GetType("BattleManagerBase")!;
        var bmbB = csB.GetType("BattleManagerBase")!;
        Assert.NotSame(bmbA, bmbB);
        Assert.Null(Live(bmbA));
        Assert.Null(Live(bmbB));

        // BattleManagerBase's ctor does main = this on every battle it builds
        var hA = (int)hostA.GetMethod("Create", PubS)!.Invoke(null, [7, true, Deck(), Deck(), new[] { 1, 2, 3 }, new[] { 1, 2, 3 }, 0, 0, 10, 10])!;
        Assert.True(hA > 0);
        Assert.NotNull(Live(bmbA));
        Assert.Null(Live(bmbB));
        var a0 = Live(bmbA);

        var hB = (int)hostB.GetMethod("Create", PubS)!.Invoke(null, [99, false, Deck(), Deck(), new[] { 2, 3, 4 }, new[] { 2, 3, 4 }, 0, 0, 10, 10])!;
        Assert.True(hB > 0);
        Assert.Same(a0, Live(bmbA));
        Assert.NotSame(Live(bmbA), Live(bmbB));
        Assert.False(bmbB.IsInstanceOfType(Live(bmbA)));

        Assert.NotSame(csA.GetType("GameMgr")!.GetField("_instance", NonPubS)!.GetValue(null),
                       csB.GetType("GameMgr")!.GetField("_instance", NonPubS)!.GetValue(null));

        hostA.GetMethod("Close", PubS)!.Invoke(null, [hA]);
        hostB.GetMethod("Close", PubS)!.Invoke(null, [hB]);
    }

    // One callback left on the UI is enough to keep a battle and everything in it alive
    [Fact]
    public void AFinishedBattleIsNotKept()
    {
        if (Csv() is not { } csv) return;
        var (alc, host) = Instance("ENGINE-KEPT", csv);
        var bmb = EngineOf(alc).GetType("BattleManagerBase")!;

        [MethodImpl(MethodImplOptions.NoInlining)]
        WeakReference Play(int seed)
        {
            var h = (int)host.GetMethod("Create", PubS)!.Invoke(null, [seed, true, Deck(), Deck(), new[] { 1, 2, 3 }, new[] { 1, 2, 3 }, 0, 0, 10, 10])!;
            var battle = new WeakReference(Live(bmb));
            host.GetMethod("Close", PubS)!.Invoke(null, [h]);
            return battle;
        }

        var first = Play(7);
        // The engine always holds on to its last battle
        Play(8);
        for (var i = 0; i < 3; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
        Assert.False(first.IsAlive);
    }

    // A few special cards draw from these lists, and playing one without them costs the mirror its board
    [Fact]
    public void TheEngineKnowsTheCardListsOfTheGame()
    {
        if (Csv() is not { } csv || !Directory.Exists(Path.Combine(AppContext.BaseDirectory, "tables"))) return;
        var (alc, _) = Instance("ENGINE-TABLES", csv);
        var master = EngineOf(alc).GetType("Wizard.Data")!.GetProperty("Master", PubS)!.GetValue(null)!;
        foreach (var list in new[] { "GetGleamingGemList", "GetGleamingGemListV2Master", "GetRadiantCrystalList", "GetRadiantCrystalListV2Master" })
            for (var clan = 1; clan <= 8; clan++)
                Assert.NotEmpty((List<int>)master.GetType().GetMethod(list)!.Invoke(master, [clan])!);
    }

    // On a null or a FileNotFoundException the binder quietly falls back to a copy in the Default context
    [Fact]
    public void TheResolverRefusesRatherThanFallingBackToDefault()
    {
        var alc = new EngineContext("ENGINE-PROBE");
        var e = Assert.ThrowsAny<Exception>(() => alc.LoadFromAssemblyName(new AssemblyName("NotAnEngineAssembly")));
        Assert.IsNotType<FileNotFoundException>(e);
        for (var i = e; i is not null; i = i.InnerException)
            if ((i.Message ?? "").Contains("ENGINE-PROBE")) return;
        Assert.Fail($"the refusal did not name the context: {e}");
    }

    [Fact]
    public void ResolvesARealCardsDefinition()
    {
        if (Csv() is not { } csv) return;
        var (alc, _) = Instance("ENGINE-CARDS", csv);

        var cm = EngineOf(alc).GetType("Wizard.CardMaster")!;
        var master = cm.GetMethod("GetInstanceForBattle")!.Invoke(null, null);
        Assert.NotNull(master);
        var prm = cm.GetMethod("GetCardParameterFromId")!.Invoke(master, [113131030])!;
        var skill = prm.GetType().GetProperty("Skill")!.GetValue(prm) as string;

        Assert.Contains("summon_card", skill);
    }

    [Fact]
    public void BclTypesStayUnifiedAcrossContexts()
    {
        var alc = new EngineContext("ENGINE-BCL");
        var rt = alc.LoadFromAssemblyName(new AssemblyName("System.Runtime"));
        Assert.Same(AssemblyLoadContext.Default, AssemblyLoadContext.GetLoadContext(rt));
    }
}
