using Mono.Cecil;
using Mono.Cecil.Cil;

namespace OpenVerse.Engine;

// Points the few client methods that reach for a scene at stand-ins in EngineHost's HeadlessCards. Only the loaded copy
// changes, never the file
public static class ClientImage
{
    public const string Client = "Assembly-CSharp";

    public static bool Patched =>
        Environment.GetEnvironmentVariable("OPENVERSE_ENGINE_PATCH")?.Trim().ToLowerInvariant() is not ("0" or "false" or "off");

    static readonly Lazy<byte[]?> Relay = new(() =>
    {
        try { return Build(); }
        catch (Exception e) { Failure = e.Message; return null; }
        // Cecil's model of the whole client would stay committed long after boot
        finally { GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true); }
    });

    public static string? Failure { get; private set; }

    public static bool InUse => Patched && Relay.IsValueCreated && Relay.Value is not null;

    public static byte[]? ForRelay(string name) => name == Client && Patched ? Relay.Value : null;

    public static string Describe() =>
        !Patched ? $"stock (OPENVERSE_ENGINE_PATCH={Environment.GetEnvironmentVariable("OPENVERSE_ENGINE_PATCH")?.Trim()})"
        : Relay.Value is null ? $"stock (patch failed: {Failure})" : "patched";

    public static byte[] Build(Action<ModuleDefinition, TypeReference>? more = null)
    {
        var file = EngineContext.FileOf(Client);
        using var resolver = new DefaultAssemblyResolver();
        resolver.AddSearchDirectory(Path.GetDirectoryName(file)!);
        resolver.AddSearchDirectory(AppContext.BaseDirectory);
        // Writing re-encodes default values typed as BCL enums, so Cecil needs their definitions, and the single-file server
        // has no BCL files on disk
        resolver.ResolveFailure += (_, name) =>
        {
            var bcl = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Microsoft.NET", "Framework64", "v4.0.30319", name.Name + ".dll");
            if (!File.Exists(bcl)) bcl = Path.Combine(EngineContext.GameDir, "framework", name.Name + ".dll");
            return File.Exists(bcl) ? AssemblyDefinition.ReadAssembly(bcl, new ReaderParameters { AssemblyResolver = resolver }) : null;
        };
        using var asm = AssemblyDefinition.ReadAssembly(file, new ReaderParameters { AssemblyResolver = resolver });
        var module = asm.MainModule;
        var host = System.Reflection.AssemblyName.GetAssemblyName(EngineContext.FileOf("OpenVerse.EngineHost"));
        var hostRef = new AssemblyNameReference(host.Name, host.Version);
        module.AssemblyReferences.Add(hostRef);
        var cards = new TypeReference("", "HeadlessCards", module, hostRef);

        OverflowToken(module, cards);
        ShownCards(module);
        FusionLog(module);
        FusionWrap(module, cards);
        DestroyedLog(module);
        Icons(module);
        Voice(module);
        NameLabels(module);
        more?.Invoke(module, cards);

        using var ms = new MemoryStream();
        asm.Write(ms);
        return ms.ToArray();
    }

    static void OverflowToken(ModuleDefinition module, TypeReference cards)
    {
        var call = new MethodReference("OverflowToken", module.GetType("BattleCardBase"), cards) { HasThis = false };
        call.Parameters.Add(new ParameterDefinition(module.TypeSystem.Boolean));
        call.Parameters.Add(new ParameterDefinition(module.TypeSystem.Int32));
        var target = module.GetType("SkillBaseSummon").Methods.Single(m => m.Name == "CreateDummyToken");
        Empty(target);
        target.Body.Instructions.Clear();
        var il = target.Body.GetILProcessor();
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Call, call);
        il.Emit(OpCodes.Ret);

        // all view work, and it reads scene objects a null view lacks
        var ctor = module.GetType("Wizard.Battle.View.Vfx.SummonOverflowCardInPlayVfx").Methods.Single(m => m.IsConstructor && !m.IsStatic);
        var ins = ctor.Body.Instructions;
        var at = ins.Select((x, i) => (x, i)).First(p => p.x.OpCode == OpCodes.Call && p.x.Operand is MethodReference { Name: ".ctor" }).i;
        while (ins.Count > at + 1) ins.RemoveAt(ins.Count - 1);
        ctor.Body.ExceptionHandlers.Clear();
        ctor.Body.GetILProcessor().Emit(OpCodes.Ret);
    }

    // With no hand on screen, both get the vfx the client gives for a hand out of view
    static void ShownCards(ModuleDefinition module)
    {
        var none = module.GetType("Wizard.Battle.View.Vfx.NullVfx").Methods.Single(m => m.Name == "GetInstance" && m.IsStatic);
        foreach (var (type, name) in new[] { ("BanishDeckCardVfx", "MoveCardAndBanish"), ("OpenCardVfx", "MoveCard") })
        {
            var move = module.GetType($"Wizard.Battle.View.Vfx.{type}").Methods.Single(m => m.Name == name);
            Empty(move);
            move.Body.GetILProcessor().InsertBefore(move.Body.Instructions[0], Instruction.Create(OpCodes.Call, none));
        }
    }

    // The ingredients feed later effects, so only the last statement goes, a cache drop on the log window
    static void FusionLog(ModuleDefinition module)
    {
        var fi = module.GetType("Wizard.Battle.UI.BattleLogManager").Methods.Single(m => m.Name == "AddFusionIngredients").Body.Instructions;
        var window = fi.Select((x, i) => (x, i)).First(p => p.x.OpCode == OpCodes.Ldfld && ((FieldReference)p.x.Operand).Name == "_logWindow").i - 1;
        var drop = fi.Select((x, i) => (x, i)).First(p => p.x.Operand is MethodReference { Name: "RemoveCache" }).i;
        for (var i = drop; i >= window; i--) fi.RemoveAt(i);
    }

    // Skill_fusion_metamorphose.Start hides the new card's wrap object, which a view-less card lacks. Seeding one on the
    // shared dummy would also let CardTemplate's material callbacks run on transform plays
    static void FusionWrap(ModuleDefinition module, TypeReference cards)
    {
        var fusion = module.GetType("Skill_fusion_metamorphose").Methods.Single(m => m.Name == "Start").Body.Instructions;
        var hide = fusion.Single(x => x.Operand is MethodReference { Name: "SetActive" }
            && x.Previous?.Previous?.Operand is MethodReference { Name: "get_CardWrapObject" });
        var ifAny = new MethodReference("SetActiveIfAny", module.TypeSystem.Void, cards) { HasThis = false };
        ifAny.Parameters.Add(new ParameterDefinition(((MethodReference)hide.Operand).DeclaringType));
        ifAny.Parameters.Add(new ParameterDefinition(module.TypeSystem.Boolean));
        hide.OpCode = OpCodes.Call;
        hide.Operand = ifAny;
    }

    // blanked and not removed, because the isPlayer branch jumps to it
    static void DestroyedLog(ModuleDefinition module)
    {
        var clear = module.GetType("Wizard.Battle.UI.BattleLogManager").Methods.Single(m => m.Name == "ClearDestroyedCardList").Body.Instructions;
        var label = clear.IndexOf(clear.Single(x => x.Operand is MethodReference { Name: "GetEmptyTextLabel" }));
        if (clear[label + 3].Operand is not MethodReference { Name: "SetActive" } || clear[label + 4].OpCode != OpCodes.Ret)
            throw new InvalidOperationException("ClearDestroyedCardList no longer ends in the empty label");
        for (var i = label - 3; i <= label + 3; i++)
        {
            clear[i].OpCode = OpCodes.Nop;
            clear[i].Operand = null;
        }
    }

    // The view's own null-safe wrapper takes the same arguments, so every getter-then-Initialize pair becomes a call to it
    static void Icons(ModuleDefinition module)
    {
        var iconInit = module.ImportReference(module.GetType("Wizard.Battle.View.IBattleCardView").Methods.Single(m => m.Name == "InitializeBattleCardIcon"));
        // The wrapper keeps its own pair, or it calls itself until the stack runs out
        foreach (var type in module.GetTypes())
            foreach (var m in type.Methods.Where(m => m.HasBody && m.Name != "InitializeBattleCardIcon"))
            {
                var ins = m.Body.Instructions;
                for (var i = 0; i < ins.Count; i++)
                {
                    if (ins[i].Operand is not MethodReference { Name: "Initialize" } init || init.DeclaringType.Name != "BattleCardIconAnimations") continue;
                    var g = i - 1;
                    while (g >= 0 && i - g <= 8 && ins[g].Operand is not MethodReference { Name: "get_BattleCardIconAnimations" }) g--;
                    if (g < 0 || i - g > 8) continue;
                    ins[g].OpCode = OpCodes.Nop;
                    ins[g].Operand = null;
                    ins[i].OpCode = OpCodes.Callvirt;
                    ins[i].Operand = iconInit;
                }
            }

        foreach (var m in module.GetType("SkillPreprocessBase").Methods.Where(m => m.Name == "SkillIconInitialize")) Empty(m);
    }

    // A view-less card has no CriAtomSource, and a throw in a parallel play drops the vfx beside it too
    static void Voice(ModuleDefinition module)
    {
        var cardView = module.GetType("Wizard.Battle.View.BattleCardView");
        var source = cardView.Fields.Single(f => f.Name == "m_criAtomSource");
        foreach (var m in cardView.Methods.Where(m => m.Name is "StopVoice" or "PlayVoice" or "SetVoiceFileCueName"))
        {
            var start = m.Body.Instructions[0];
            var vp = m.Body.GetILProcessor();
            vp.InsertBefore(start, Instruction.Create(OpCodes.Ldarg_0));
            vp.InsertBefore(start, Instruction.Create(OpCodes.Ldfld, source));
            vp.InsertBefore(start, Instruction.Create(OpCodes.Brtrue, start));
            vp.InsertBefore(start, Instruction.Create(OpCodes.Ret));
        }
    }

    // blanked and not removed, because the recovery check jumps into it
    static void NameLabels(ModuleDefinition module)
    {
        foreach (var name in new[] { "ResetChoiceEvolutionCardBuildInfo", "Banish" })
        {
            var ins = module.GetType("BattleCardBase").Methods.Single(m => m.Name == name).Body.Instructions;
            var from = ins.IndexOf(ins.First(x => x.Operand is MethodReference { Name: "get_CardTemplate" })) - 2;
            var to = ins.IndexOf(ins.Single(x => x.Operand is MethodReference { Name: "SetRepositionNameLabel" }));
            if (from < 0 || ins[from].OpCode != OpCodes.Ldarg_0 || to - from != 16)
                throw new InvalidOperationException($"{name} no longer sets the name label the way it did");
            for (var i = from; i <= to; i++)
            {
                ins[i].OpCode = OpCodes.Nop;
                ins[i].Operand = null;
            }
        }
    }

    public static void Empty(MethodDefinition m)
    {
        m.Body.Instructions.Clear();
        m.Body.ExceptionHandlers.Clear();
        m.Body.Variables.Clear();
        m.Body.GetILProcessor().Emit(OpCodes.Ret);
    }
}
