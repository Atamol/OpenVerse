using System.Reflection;
using Mono.Cecil;
using Mono.Cecil.Cil;
using OpenVerse.Engine;

namespace OpenVerse.Tests;

[Collection("Engine")]
public class ClientImageTests
{
    const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    const string Log = "Wizard.Battle.UI.BattleLogManager";
    const int Fairy = 900111010;
    const int DefenseMode = 910441020;

    static int[] Deck() =>
        Enumerable.Range(0, 40).Select(i => new[] { 100011010, 900011080, 100011020, 100011030 }[i % 4]).ToArray();

    static MethodDefinition Method(ModuleDefinition m, string type, string name) => m.GetType(type).Methods.Single(x => x.Name == name);

    static IEnumerable<MethodReference> Calls(MethodDefinition m) =>
        m.HasBody ? m.Body.Instructions.Select(i => i.Operand).OfType<MethodReference>() : [];

    static int IconPairs(ModuleDefinition m) => m.GetTypes().SelectMany(t => t.Methods).Where(x => x.HasBody && x.Name != "InitializeBattleCardIcon").Sum(method =>
    {
        var ins = method.Body.Instructions;
        return ins.Select((x, i) => (x, i)).Count(p => p.x.Operand is MethodReference { Name: "Initialize" } r
            && r.DeclaringType.Name == "BattleCardIconAnimations"
            && ins.Skip(Math.Max(0, p.i - 8)).Take(Math.Min(8, p.i)).Any(g => g.Operand is MethodReference { Name: "get_BattleCardIconAnimations" }));
    });

    [Fact]
    public void TheRelayImageCarriesTheHeadlessPatchesAndNoneOfTheHarnesses()
    {
        if (!Fixtures.EngineDlls) return;
        using var stock = ModuleDefinition.ReadModule(EngineContext.FileOf(ClientImage.Client));
        using var m = ModuleDefinition.ReadModule(new MemoryStream(ClientImage.Build()));

        Assert.Contains(Calls(Method(m, "SkillBaseSummon", "CreateDummyToken")), c => c.Name == "OverflowToken");
        var overflow = m.GetType("Wizard.Battle.View.Vfx.SummonOverflowCardInPlayVfx").Methods.Single(x => x.IsConstructor && !x.IsStatic);
        Assert.DoesNotContain(Calls(overflow), c => c.Name == "Register");
        foreach (var (type, name) in new[] { ("BanishDeckCardVfx", "MoveCardAndBanish"), ("OpenCardVfx", "MoveCard") })
        {
            Assert.Contains(Calls(Method(stock, $"Wizard.Battle.View.Vfx.{type}", name)), c => c.Name == "IsVisibleHand");
            Assert.Equal(["GetInstance"], Calls(Method(m, $"Wizard.Battle.View.Vfx.{type}", name)).Select(c => c.Name));
        }
        Assert.DoesNotContain(Calls(Method(m, Log, "AddFusionIngredients")), c => c.Name == "RemoveCache");
        Assert.Contains(Calls(Method(m, "Skill_fusion_metamorphose", "Start")), c => c.Name == "SetActiveIfAny");
        Assert.DoesNotContain(Calls(Method(m, Log, "ClearDestroyedCardList")), c => c.Name == "GetEmptyTextLabel");
        Assert.True(IconPairs(stock) > 0, "the stock client has no icon getter-then-Initialize left, so the count below proves nothing");
        Assert.Equal(0, IconPairs(m));
        var wrapper = Method(m, "Wizard.Battle.View.BattleCardView", "InitializeBattleCardIcon");
        Assert.Contains(Calls(wrapper), c => c.Name == "Initialize" && c.DeclaringType.Name == "BattleCardIconAnimations");
        Assert.DoesNotContain(Calls(wrapper), c => c.Name == "InitializeBattleCardIcon");
        Assert.All(m.GetType("SkillPreprocessBase").Methods.Where(x => x.Name == "SkillIconInitialize"),
            x => Assert.Equal([Code.Ret], x.Body.Instructions.Select(i => i.OpCode.Code)));
        Assert.All(m.GetType("Wizard.Battle.View.BattleCardView").Methods.Where(x => x.Name is "StopVoice" or "PlayVoice" or "SetVoiceFileCueName"),
            x => Assert.Equal("m_criAtomSource", (x.Body.Instructions[1].Operand as FieldReference)?.Name));

        foreach (var name in new[] { "ResetChoiceEvolutionCardBuildInfo", "Banish" })
        {
            Assert.Contains(Calls(Method(stock, "BattleCardBase", name)), c => c.Name == "get_CardTemplate");
            var left = Calls(Method(m, "BattleCardBase", name)).Select(c => c.Name).ToList();
            Assert.DoesNotContain("get_CardTemplate", left);
            Assert.DoesNotContain("SetRepositionNameLabel", left);
            Assert.Contains("UpdateBuildInfoAndSkillCollection", left);
        }

        var helpers = m.GetTypes().SelectMany(t => t.Methods).SelectMany(Calls)
            .Where(c => c.DeclaringType.Name == "HeadlessCards").Select(c => c.Name).Distinct().Order();
        Assert.Equal(["OverflowToken", "SetActiveIfAny"], helpers);
        Assert.Equal(Method(stock, "BattleManagerBase", "XorShiftRandom").Body.Instructions.Count,
                     Method(m, "BattleManagerBase", "XorShiftRandom").Body.Instructions.Count);
    }

    static void OnBoard(string name, Action<Assembly> test)
    {
        if (Fixtures.CardMasterCsv() is not { } csv) return;
        var alc = new EngineContext(name);
        var match = alc.LoadFromAssemblyPath(Fixtures.CopiedEngineHost).GetType("OpenVerse.EngineHost.ShadowMatch")!;
        Assert.True((bool)match.GetMethod("Boot")!.Invoke(null, [csv])!, match.GetProperty("LastError")!.GetValue(null) as string);
        var h = (int)match.GetMethod("Create")!.Invoke(null, [7, true, Deck(), Deck(), new[] { 1, 2, 3 }, new[] { 1, 2, 3 }, 0, 0, 10, 10])!;
        Assert.True(h > 0, match.GetProperty("LastError")!.GetValue(null) as string);
        try { test(alc.Assemblies.Single(a => a.GetName().Name == ClientImage.Client)); }
        finally { match.GetMethod("Close")!.Invoke(null, [h]); }
    }

    // CreateDummyToken's patched body never reads the skill, so any summon skill will do
    static object OverflowToken(Assembly cs, int tokenId)
    {
        var summon = cs.GetType("SkillBaseSummon")!;
        var skill = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(
            cs.GetTypes().First(t => !t.IsAbstract && summon.IsAssignableFrom(t)));
        return summon.GetMethod("CreateDummyToken", Any)!.Invoke(skill, [true, tokenId])!;
    }

    static void OnLog(Assembly cs, string method, params object?[] args)
    {
        var log = cs.GetType(Log)!;
        log.GetMethod(method, Any)!.Invoke(log.GetMethod("GetInstance", Any)!.Invoke(null, null), args);
    }

    static object BanishShown(Assembly cs) =>
        Activator.CreateInstance(cs.GetType("Wizard.Battle.View.Vfx.BanishDeckCardVfx")!,
                                 OverflowToken(cs, Fairy) is var card ? card.GetType().GetProperty("BattleCardView", Any)!.GetValue(card) : null)!;

    static int BackToHand(Assembly cs)
    {
        var card = OverflowToken(cs, DefenseMode);
        Assert.Equal(DefenseMode, Prop(card, "CardId"));
        card.GetType().GetMethod("ResetChoiceEvolutionCardBuildInfo", Any)!.Invoke(card, null);
        return Prop(card, "CardId");
    }

    static int Prop(object o, string name) => (int)o.GetType().GetProperty(name, Any)!.GetValue(o)!;

    [Fact]
    public void AViewlessBoardGetsPastTheSpotsThatReachForTheScene()
    {
        OnBoard("CLIENT-PATCHED", cs =>
        {
            Assert.Equal("", cs.Location);
            var token = OverflowToken(cs, Fairy);
            Assert.Equal(Fairy, Prop(token, "CardId"));
            OnLog(cs, "AddFusionIngredients", token, false);
            OnLog(cs, "ClearDestroyedCardList", true);
            OnLog(cs, "ClearDestroyedCardList", false);
            Assert.NotNull(BanishShown(cs));
            Assert.Equal(126441010, BackToHand(cs));
        });
    }

    [Fact]
    public void TheSwitchLoadsTheFileAsItIs()
    {
        using var stock = EnvPin.Set("OPENVERSE_ENGINE_PATCH", "0");
        Assert.False(ClientImage.Patched);
        OnBoard("CLIENT-STOCK", cs =>
        {
            Assert.Equal(Path.GetFullPath(EngineContext.FileOf(ClientImage.Client)), Path.GetFullPath(cs.Location), ignoreCase: true);
            Assert.Throws<TargetInvocationException>(() => OnLog(cs, "ClearDestroyedCardList", true));
        });
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("1", true)]
    [InlineData("on", true)]
    [InlineData("0", false)]
    [InlineData("false", false)]
    [InlineData(" OFF ", false)]
    public void PatchedUnlessTurnedOff(string? value, bool patched)
    {
        using var pin = EnvPin.Set("OPENVERSE_ENGINE_PATCH", value);
        Assert.Equal(patched, ClientImage.Patched);
    }
}
