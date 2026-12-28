using System;
using System.Linq;
using System.Reflection;

public static class Headless
{
    const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    public static Type[] Types { get; private set; }
    public static Type T(string n) => Types.FirstOrDefault(x => x != null && (x.FullName == n || x.Name == n));

    public static int Seeded;

    public static bool Booted { get; private set; }

    public static void Boot(string cardMasterCsv)
    {
        if (Booted) return;
        var asm = Assembly.Load("Assembly-CSharp");
        try { Types = asm.GetTypes(); }
        catch (ReflectionTypeLoadException ex) { Types = ex.Types.Where(t => t != null).ToArray(); }

        // Later fields reference earlier ones, so one pass is not enough
        var data = T("Wizard.Data") ?? T("Data");
        for (int i = 0; i < 3; i++) SeedStatics(data);

        BuildGameMgr();
        FillManagers();
        LoadCardMaster(cardMasterCsv);
        Booted = true;
        SeedLeaders();
        SeedPrefabs();
        SeedToolbox();
        SeedMasterText();
        SeedSystemText();
        try { LoadTables(); }
        catch (Exception e) { Console.WriteLine("  Card tables not loaded: " + e.Message); }
    }

    static void LoadTables()
    {
        var dir = System.IO.Path.Combine(AppDomain.CurrentDomain.GetData("OpenVerse.GameDir") as string ?? "", "tables");
        string[] Rows(string name)
        {
            var file = System.IO.Path.Combine(dir, name + ".csv");
            return System.IO.File.Exists(file)
                ? System.IO.File.ReadAllLines(file).Where(r => r.Length > 0).ToArray()
                : new string[0];
        }
        System.Collections.Generic.Dictionary<int, System.Collections.Generic.List<int>> Lists(string name) =>
            Rows(name).Skip(1).Select(r => r.Split(',')).ToDictionary(r => int.Parse(r[0]), r => r[1].Split(':').Select(int.Parse).ToList());

        var master = Wizard.Data.Master;
        master.GleamingGemListMaster = Lists("gleaming_gem_list");
        master.GleamingGemListV2Master = Lists("gleaming_gem_list_v2");
        master.RadiantCrystalListMaster = Lists("radiant_crystal_list");
        master.RadiantCrystalListV2Master = Lists("radiant_crystal_list_v2");
        master.WhenPlayEffectKeywordMaster = Rows("when_play_effect_keyword_master").ToList();
    }

    static void SeedSystemText()
    {
        var stT = T("Wizard.SystemText");
        var dataT = T("Wizard.Data") ?? T("Data");
        var slot = dataT.GetProperty("SystemText", Any);
        var slotF = dataT.GetField("SystemText", Any);
        if (stT == null || (slot == null && slotF == null)) return;
        if ((slot != null ? slot.GetValue(null) : slotF.GetValue(null)) != null) { Console.WriteLine("  Data.SystemText already present"); return; }

        var st = Blank(stT);
        // patternTbl is a field initializer, which a blank object never ran, and Parse indexes into it
        stT.GetField("patternTbl", Any).SetValue(st, new string[2] {
            "{(?<VALUE>[^@{}]*?(?<INDEX>-?\\d+)[^@{}]*?)}",
            "{(?<VALUE>[^@{}]*?(?<INDEX>-?\\d+)[^@{}]*?)@(?<SINGULAR>[^@{}]+?)@(?<PLURAL>[^@{}]+?)}" });
        SetBacking(st, "TextDictionary", new System.Collections.Generic.Dictionary<string, string>());
        SetBacking(st, "RegionCode", "Jpn");

        if (slot != null && slot.GetSetMethod(true) != null) slot.GetSetMethod(true).Invoke(null, new[] { st });
        else slotF?.SetValue(null, st);
        Console.WriteLine("  Data.SystemText seeded: " + ((slot != null ? slot.GetValue(null) : slotF.GetValue(null)) != null));
    }

    public static int TextDicsSeeded;

    static void SeedMasterText()
    {
        var masterT = T("Wizard.Master");
        var dataT = T("Wizard.Data") ?? T("Data");
        var ins = dataT.GetProperty("Master", Any)?.GetValue(null) ?? dataT.GetField("Master", Any)?.GetValue(null);
        if (ins == null) return;

        foreach (var m in masterT.GetMembers(Any))
        {
            Type ft; Func<object> get; Action<object> set;
            if (m is PropertyInfo p && p.CanRead && p.GetIndexParameters().Length == 0)
            {
                var setter = p.GetSetMethod(true);
                if (setter == null) continue;
                ft = p.PropertyType; get = () => p.GetValue(ins); set = v => setter.Invoke(ins, new[] { v });
            }
            else if (m is FieldInfo f && !f.IsInitOnly && !f.IsLiteral && !f.IsStatic)
            { ft = f.FieldType; get = () => f.GetValue(ins); set = v => f.SetValue(ins, v); }
            else continue;

            if (!ft.IsInterface || !ft.IsGenericType) continue;
            var def = ft.GetGenericTypeDefinition();
            if (def != typeof(System.Collections.Generic.IDictionary<,>)) continue;

            try
            {
                if (get() != null) continue;
                set(Activator.CreateInstance(typeof(System.Collections.Generic.Dictionary<,>).MakeGenericType(ft.GetGenericArguments())));
                TextDicsSeeded++;
            }
            catch { }
        }
        Console.WriteLine("  Master text dictionaries seeded: " + TextDicsSeeded);
    }

    static void SeedToolbox()
    {
        var tb = T("Cute.Toolbox");
        foreach (var f in tb.GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            try
            {
                if (f.GetValue(null) != null || f.FieldType.IsPrimitive || f.FieldType.IsAbstract || Finalizable(f.FieldType)) continue;
                var o = Blank(f.FieldType);
                f.SetValue(null, o);
                SeedInstance(o, 2);
                Seeded++;
            }
            catch { }
        }
    }

    // Resources.Load returns null here, and this is the one prefab the battle ctor reads without a null check
    static void SeedPrefabs()
    {
        var pm = T("GameMgr").GetField("_prefabMgr", Any).GetValue(GameMgrIns);
        var dict = (System.Collections.IDictionary)pm.GetType().GetField("m_PrefabData", Any).GetValue(pm);
        var goT = pm.GetType().Assembly.GetType("UnityEngine.GameObject")
                  ?? Type.GetType("UnityEngine.GameObject, UnityEngine.CoreModule");
        dict["Prefab/Game/UnityEventAgent"] = Activator.CreateInstance(goT);
    }

    // The real list comes from a CSV in a resource bundle, and its ctor reaches into localisation. chara_id N is clan N
    static void SeedLeaders()
    {
        var ccT = T("Wizard.ClassCharacterMasterData");
        var listT = typeof(System.Collections.Generic.List<>).MakeGenericType(ccT);
        var list = (System.Collections.IList)Activator.CreateInstance(listT);

        for (int i = 1; i <= 8; i++)
        {
            var o = Blank(ccT);
            SetBacking(o, "chara_id", i);
            SetBacking(o, "class_id", i);
            SetBacking(o, "skin_id", i);
            SetBacking(o, "clan", Enum.ToObject(ccT.GetProperty("clan").PropertyType, i));
            SetBacking(o, "ClassColorId", Enum.ToObject(ccT.GetProperty("clan").PropertyType, i));
            SetBacking(o, "is_usable", true);
            SetBacking(o, "IsAcquired", true);
            SetBacking(o, "chara_name", "Leader" + i);
            SetBacking(o, "_className", "Class" + i);
            SetBacking(o, "path", "");
            list.Add(o);
        }

        var master = T("Wizard.Master");
        var dataT = T("Wizard.Data") ?? T("Data");
        var masterIns = dataT.GetProperty("Master", Any)?.GetValue(null) ?? dataT.GetField("Master", Any)?.GetValue(null);
        Console.WriteLine("  Data.Master = " + (masterIns?.ToString() ?? "<null>"));
        master.GetProperty("ClassCharacterList", Any).SetValue(masterIns, list);

        // Emotion data is read by skin id with a bare indexer, so every leader needs an entry
        var emoT = master.GetProperty("_emotionDic", Any);
        var emo = (System.Collections.IDictionary)Activator.CreateInstance(emoT.PropertyType);
        var inner = emoT.PropertyType.GetGenericArguments()[1];
        for (int i = 1; i <= 8; i++) emo[i.ToString()] = Activator.CreateInstance(inner);
        emo[""] = Activator.CreateInstance(inner);
        emoT.SetValue(masterIns, emo);

        // Without a login response both sides get a PlayerPrefs leader id of 0, which matches no leader
        SetLeaders(0, 0);
        Console.WriteLine("  leaders: player chara 1, enemy chara 2, list=" + list.Count);
    }

    // Call before building a board, whose class cards read these. SetPlayerCharaId needs the unseeded MyRotationAllInfo
    public static void SetLeaders(int playerClan, int enemyClan, int playerSubClass = 10, int enemySubClass = 10)
    {
        var dm = T("GameMgr").GetField("_dataMgr", Any).GetValue(GameMgrIns);
        void Set(string field, int v) => dm.GetType().GetField(field, Any).SetValue(dm, v);
        Set("_playerCharaId", playerClan is >= 1 and <= 8 ? playerClan : 1);
        Set("_enemyCharaId", enemyClan is >= 1 and <= 8 ? enemyClan : 2);
        Set("_playerSubClassId", playerSubClass is >= 1 and <= 8 ? playerSubClass : 10);
        Set("_enemySubClassId", enemySubClass is >= 1 and <= 8 ? enemySubClass : 10);
    }

    // Some wrap native handles (CriWare audio), and a finalizer p/invoking into a missing DLL kills the process
    static object Blank(Type t)
    {
        var o = System.Runtime.Serialization.FormatterServices.GetUninitializedObject(t);
        GC.SuppressFinalize(o);
        return o;
    }

    static bool Finalizable(Type t) =>
        t.GetMethod("Finalize", BindingFlags.NonPublic | BindingFlags.Instance)?.DeclaringType != typeof(object);

    static void SetBacking(object o, string prop, object val)
    {
        var f = o.GetType().GetField("<" + prop + ">k__BackingField", Any) ?? o.GetType().GetField(prop, Any);
        f?.SetValue(o, val);
    }

    public static int CardCount;

    static void LoadCardMaster(string csv)
    {
        var cmT = T("Wizard.CardMaster");
        var idT = cmT.GetNestedType("CardMasterId", Any);
        var def = Enum.ToObject(idT, 1);
        var master = cmT.GetMethod("CreateCardMaster", Any).Invoke(null, new object[] { def, csv });

        var dictF = cmT.GetField("_dictCardMaster", Any);
        var dict = (System.Collections.IDictionary)Activator.CreateInstance(
            typeof(System.Collections.Generic.Dictionary<,>).MakeGenericType(idT, cmT));
        dict[def] = master;
        dictF.SetValue(null, dict);

        CardCount = ((System.Collections.ICollection)cmT.GetField("m_cardParameters", Any).GetValue(master)).Count;
    }

    public static object GameMgrIns;

    static void BuildGameMgr()
    {
        var gm = T("GameMgr");
        gm.GetMethod("CreateIns", Any).Invoke(null, null);
        GameMgrIns = gm.GetField("_instance", Any).GetValue(null);

        foreach (var name in new[] { "_gameObjMgr", "_prefabMgr", "_dataMgr", "_soundMgr", "_inputMgr", "_effectMgr",
                                     "_myPageTask", "_mailTopTask", "_deckUpdateTask", "_cardDestructTask",
                                     "_cardCreateTask", "_deckInfoTask", "_missionInfoTask", "_networkUserInfoData" })
        {
            var f = gm.GetField(name, Any);
            if (f == null || f.GetValue(GameMgrIns) != null) continue;
            try
            {
                var ctor = f.FieldType.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                                      .OrderBy(c => c.GetParameters().Length).First();
                var args = ctor.GetParameters().Select(p => p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null).ToArray();
                f.SetValue(GameMgrIns, ctor.Invoke(args));
                Seeded++;
            }
            catch { }
            if (f.GetValue(GameMgrIns) == null)
            {
                f.SetValue(GameMgrIns, Blank(f.FieldType));
                SeedInstance(f.GetValue(GameMgrIns), 2);
                Seeded++;
            }
        }
        SetBattleMode();
    }

    static void SetBattleMode()
    {
        var gm = T("GameMgr");
        foreach (var (name, value) in new[] { ("IsNetworkBattle", true), ("IsWatchBattle", false), ("IsAINetwork", false) })
        {
            var prop = gm.GetProperty(name, Any);
            var field = gm.GetField(name, Any) ?? gm.GetField("_is" + name.Substring(2), Any);
            if (prop is { CanWrite: true }) prop.SetValue(GameMgrIns, value);
            else if (field != null) field.SetValue(GameMgrIns, value);
            else { Console.WriteLine($"[headless] battle mode flag {name} not found"); continue; }
            Console.WriteLine($"[headless] {name} = {value}");
        }
    }

    static void FillManagers()
    {
        var gm = T("GameMgr");
        var inst = GameMgrIns;
        if (inst == null) return;
        foreach (var f in gm.GetFields(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance))
        {
            if (f.GetValue(inst) != null || f.FieldType.IsAbstract || f.FieldType.IsInterface || f.FieldType.IsPrimitive || Finalizable(f.FieldType)) continue;
            try
            {
                var o = f.FieldType.GetConstructor(Type.EmptyTypes) != null
                    ? Activator.CreateInstance(f.FieldType)
                    : Blank(f.FieldType);
                f.SetValue(inst, o);
                SeedInstance(o, 2);
                Seeded++;
            }
            catch { }
        }
    }

    static void ForceSingleton(string typeName)
    {
        var t = T(typeName);
        if (t == null) return;
        var inst = t.GetFields(BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Public)
                    .FirstOrDefault(f => t.IsAssignableFrom(f.FieldType));
        if (inst == null || inst.GetValue(null) != null) return;
        try
        {
            var obj = Blank(t);
            inst.SetValue(null, obj);
            SeedInstance(obj, 0);
            Seeded++;
        }
        catch { }
    }

    static void SeedStatics(Type t, int depth = 0)
    {
        if (t == null || depth > 3) return;
        foreach (var m in t.GetMembers(BindingFlags.Public | BindingFlags.Static))
        {
            if (!Accessor(m, null, out var ft, out var get, out var set)) continue;
            try
            {
                if (get() == null && ft.GetConstructor(Type.EmptyTypes) != null) { set(Activator.CreateInstance(ft)); Seeded++; }
                SeedInstance(get(), depth + 1);
            }
            catch { }
        }
    }

    public static void SeedInstance(object obj, int depth)
    {
        if (obj == null || depth > 4) return;
        foreach (var m in obj.GetType().GetMembers(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
        {
            if (!Accessor(m, obj, out var ft, out var get, out var set)) continue;
            try
            {
                if (get() == null && ft.GetConstructor(Type.EmptyTypes) != null)
                {
                    set(Activator.CreateInstance(ft));
                    Seeded++;
                    SeedInstance(get(), depth + 1);
                }
            }
            catch { }
        }
    }

    static bool Accessor(MemberInfo m, object target, out Type ft, out Func<object> get, out Action<object> set)
    {
        ft = null; get = null; set = null;
        if (m is PropertyInfo p && p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0)
        { ft = p.PropertyType; get = () => p.GetValue(target); set = v => p.SetValue(target, v); }
        else if (m is FieldInfo f && !f.IsInitOnly && !f.IsLiteral)
        { ft = f.FieldType; get = () => f.GetValue(target); set = v => f.SetValue(target, v); }
        else return false;
        if (Finalizable(ft)) return false;
        if (ft.IsPrimitive || ft.IsEnum || ft == typeof(string) || ft.IsArray || ft.IsAbstract || ft.IsInterface) return false;
        return true;
    }

    public static string Root(Exception e)
    {
        while (e.InnerException != null) e = e.InnerException;
        var frames = (e.StackTrace ?? "").Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0).Take(6);
        return e.GetType().Name + ": " + e.Message + "\n       " + string.Join("\n       ", frames);
    }
}

