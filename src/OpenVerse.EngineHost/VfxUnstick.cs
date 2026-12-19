using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Wizard.Battle.View.Vfx;

// These wait on a load or a voice that never calls back headless, and the end of the game waits behind them in the
// queue. None carries rules, so ending them skips nothing
public static class VfxUnstick
{
    const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    // PlayCRISoundVfx never ends for a view-less amulet, which has no CriAtomSource and throws in StopVoice
    static readonly HashSet<string> LoadGated = new HashSet<string>
    {
        "WaitCallbackVfx", "WaitLoadResourceVfx", "PlayCRISoundVfx"
    };

    static FieldInfo _isEnd;
    static FieldInfo IsEndField => _isEnd ??= typeof(VfxBase).GetField("<IsEnd>k__BackingField", Any);

    public static int Release(VfxMgr mgr)
    {
        int n = 0;
        foreach (var root in Roots(mgr)) n += Walk(root, 0);
        return n;
    }

    static IEnumerable<object> Roots(VfxMgr mgr)
    {
        var t = typeof(VfxMgr);
        foreach (var name in new[] { "_sequentialVfxPlayer", "vfxList", "addedVfxList" })
        {
            var f = t.GetField(name, Any);
            var v = f?.GetValue(mgr);
            if (v == null) continue;
            if (v is IEnumerable e && !(v is VfxBase)) { foreach (var x in e) if (x != null) yield return x; }
            else yield return v;
        }
    }

    // WaitLoadVoiceResourceVfx derives from WaitLoadResourceVfx and waits on the same load
    static bool IsLoadGated(Type t)
    {
        for (; t != null; t = t.BaseType)
            if (LoadGated.Contains(t.Name)) return true;
        return false;
    }

    public static readonly string[] Branches =
    {
        "_currentVfx", "_vfxQueue", "_vfxList", "_parallelLoadingVfx", "_sequentialMainVfx", "_loadingVfx", "_mainVfx",
        "<LoadingVfx>k__BackingField", "<MainVfx>k__BackingField",
    };

    static FieldInfo Find(Type t, string name)
    {
        for (; t != null; t = t.BaseType)
        {
            var f = t.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            if (f != null) return f;
        }
        return null;
    }

    static int Walk(object vfx, int depth)
    {
        if (vfx == null || depth > 24) return 0;
        int n = 0;
        var t = vfx.GetType();

        if (IsLoadGated(t))
        {
            var already = vfx is VfxBase vb && vb.IsEnd;
            if (!already) { IsEndField.SetValue(vfx, true); n++; }
            return n;
        }

        // VfxWithLoading keeps its branches under names of its own, with load waiters inside
        foreach (var name in Branches)
        {
            // WaitLoadEffectVfx derives from SequentialVfxPlayer, whose queue is private, so GetField on the runtime
            // type misses it
            var f = Find(t, name);
            if (f == null) continue;
            var v = f.GetValue(vfx);
            if (v == null) continue;
            if (v is IEnumerable e && !(v is VfxBase)) { foreach (var x in e) n += Walk(x, depth + 1); }
            else n += Walk(v, depth + 1);
        }
        return n;
    }
}
