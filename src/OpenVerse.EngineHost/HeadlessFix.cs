using System;
using System.Linq;
using System.Reflection;

// Do not raise BattleManagerBase.IsForecast instead, as it makes StableRandom return 0 and kills every random effect
public static class HeadlessFix
{
    const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    public static void Apply(object mgr)
    {
        // MoveToDeckVfx reads CardHolder.transform.position
        var goT = Type.GetType("UnityEngine.GameObject, UnityEngine.CoreModule");
        var bmb = Headless.T("BattleManagerBase");
        foreach (var name in new[] { "CardHolder", "ECardHolder", "ChoiceCardHolder", "EvolveCardHolder" })
        {
            var f = bmb.GetField(name, Any);
            if (f != null && f.GetValue(mgr) == null) f.SetValue(mgr, Activator.CreateInstance(goT));
        }

        // ActionProcessor.PlayCard clears the side log on every transform play, and only the battle scene assigns it
        var slcF = bmb.GetField("PSideLogControl", Any);
        if (slcF != null && slcF.GetValue(mgr) == null)
        {
            var slc = System.Runtime.Serialization.FormatterServices.GetUninitializedObject(slcF.FieldType);
            foreach (var f in slcF.FieldType.GetFields(BindingFlags.NonPublic | BindingFlags.Instance))
            {
                if (!f.FieldType.IsGenericType) continue;
                var def = f.FieldType.GetGenericTypeDefinition();
                if (def == typeof(System.Collections.Generic.IList<>) || def == typeof(System.Collections.Generic.List<>))
                    f.SetValue(slc, Activator.CreateInstance(
                        typeof(System.Collections.Generic.List<>).MakeGenericType(f.FieldType.GetGenericArguments())));
            }
            slcF.SetValue(mgr, slc);
        }

        // Skill_evolve and Skill_metamorphose log through BattleLogManager.GetInstance(), and a blank one skips the UI
        var blm = Headless.T("Wizard.Battle.UI.BattleLogManager") ?? Headless.T("BattleLogManager");
        var inst = blm?.GetField("_instance", Any);
        if (inst != null)
        {
            var log = inst.GetValue(null);
            if (log == null)
            {
                log = System.Runtime.Serialization.FormatterServices.GetUninitializedObject(blm);
                inst.SetValue(null, log);
            }
            // Only the fusion path is filled in. Most null fields here are the guards that keep the log off the scene
            SeedLogWindow(log);
        }

        // EvolveVfx toggles the log button too, whose UIButton.isEnabled throws headless
        if (inst != null)
        {
            var log2 = inst.GetValue(null);
            var lbF = log2?.GetType().GetField("_logButton", Any);
            if (lbF != null && lbF.GetValue(log2) == null)
            {
                var lb = System.Runtime.Serialization.FormatterServices.GetUninitializedObject(lbF.FieldType);
                lbF.SetValue(log2, lb);
                var innerF = lbF.FieldType.GetField("_button", Any);
                innerF?.SetValue(lb, new HeadlessMenuButton());
            }
        }

        // BattleUIContainer.DisableMenu sets isEnabled on this one
        var uiC = bmb.GetProperty("BattleUIContainer", Any)?.GetValue(mgr);
        var btn = uiC?.GetType().GetField("BattleMenuBtn", Any);
        if (btn != null) btn.SetValue(uiC, new HeadlessMenuButton());

        // Skill_evolve calls CreateNowLoadingVfx on UIManager.GetInstance(), which reads ToolboxGame.UIManager
        var ui = Headless.T("UIManager");
        var tbg = Headless.T("ToolboxGame");
        var slot = tbg?.GetProperty("UIManager", Any) ?? (MemberInfo)tbg?.GetField("UIManager", Any);
        if (ui != null && slot != null)
        {
            object cur = slot is PropertyInfo pp ? pp.GetValue(null) : ((FieldInfo)slot).GetValue(null);
            if (cur == null)
            {
                var blank = System.Runtime.Serialization.FormatterServices.GetUninitializedObject(ui);
                if (slot is PropertyInfo p2) p2.GetSetMethod(true)?.Invoke(null, new[] { blank });
                else ((FieldInfo)slot).SetValue(null, blank);
            }
        }

        Console.WriteLine("  headless fixups applied (card holders + battle log + ui)");
    }

    // Headless.SeedInstance needs a parameterless ctor, and the log window is all MonoBehaviours
    static void DeepBlank(object o, int depth)
    {
        if (o == null || depth <= 0) return;
        foreach (var f in o.GetType().GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
        {
            var t = f.FieldType;
            if (t.IsPrimitive || t.IsEnum || t.IsValueType || t == typeof(string) || t.IsArray) continue;
            if (t.IsAbstract || t.IsInterface) continue;
            if (t.GetMethod("Finalize", BindingFlags.NonPublic | BindingFlags.Instance)?.DeclaringType != typeof(object)) continue;
            try
            {
                if (f.GetValue(o) != null) { DeepBlank(f.GetValue(o), depth - 1); continue; }
                var v = t.GetConstructor(Type.EmptyTypes) != null
                    ? Activator.CreateInstance(t)
                    : System.Runtime.Serialization.FormatterServices.GetUninitializedObject(t);
                GC.SuppressFinalize(v);
                f.SetValue(o, v);
                DeepBlank(v, depth - 1);
            }
            catch { }
        }
    }

    static object _log, _window;
    static FieldInfo _windowField;

    // With a _logWindow PlayCard's logging walks into NGUI, and without one AddFusionIngredients throws
    public static void WithLogWindow(bool on)
    {
        if (_windowField == null || _log == null) return;
        _windowField.SetValue(_log, on ? _window : null);
    }

    static void SeedLogWindow(object log)
    {
        var winF = log.GetType().GetField("_logWindow", Any);
        if (winF == null) return;

        var win = winF.GetValue(log)
                  ?? System.Runtime.Serialization.FormatterServices.GetUninitializedObject(winF.FieldType);
        winF.SetValue(log, win);

        DeepBlank(win, 3);

        var tabF = win.GetType().GetField("_informationTab", Any);
        if (tabF == null) return;
        var tab = tabF.GetValue(win);
        if (tab == null)
        {
            tab = System.Runtime.Serialization.FormatterServices.GetUninitializedObject(tabF.FieldType);
            tabF.SetValue(win, tab);
        }
        foreach (var name in new[] { "_cacheFusionConditionsPlayer", "_cacheFusionConditionsEnemy" })
        {
            var f = tab.GetType().GetField(name, Any);
            if (f != null && f.GetValue(tab) == null) f.SetValue(tab, Activator.CreateInstance(f.FieldType));
        }

        // BattlePlayerBase.Fusion appends to these
        foreach (var name in new[] { "PlayerFusionCard", "EnemyFusionCard" })
        {
            var f = log.GetType().GetField(name, Any);
            if (f != null && f.GetValue(log) == null) f.SetValue(log, Activator.CreateInstance(f.FieldType));
        }

        _log = log; _window = win; _windowField = winF;
        WithLogWindow(false);
        Console.WriteLine("  battle log window built (installed only during fusion)");
    }
}
