using System.Reflection;
using System.Runtime.Loader;

namespace OpenVerse.Engine;

// The engine keeps the live battle in statics (BattleManagerBase.main, GameMgr._instance), so two instances in one
// context silently share a board
public sealed class EngineContext : AssemblyLoadContext
{
    static bool Shared(string n) =>
        n is "mscorlib" or "System" or "System.Core" or "System.Xml" or "System.Data" or "netstandard"
        || n.StartsWith("System.", StringComparison.Ordinal)
        || n.StartsWith("Microsoft.", StringComparison.Ordinal);

    // The output dir also holds the server's own net10 packages, so this is an allow-list and not a File.Exists probe
    static bool Engine(string n) =>
        n.StartsWith("UnityEngine", StringComparison.Ordinal) || n.StartsWith("Unity.", StringComparison.Ordinal)
        || n is "Assembly-CSharp" or "Assembly-CSharp-firstpass" or "OpenVerse.EngineHost"
             or "CriMw.CriWare.Runtime" or "com.rlabrecque.steamworks.net" or "spine-unity" or "zxing.unity"
             or "Facebook.Unity" or "Facebook.Unity.Settings" or "P31RestKit" or "RedShellSDK" or "Ookii.Dialogs";

    readonly Func<string, byte[]?> _image;

    public EngineContext(string name, Func<string, byte[]?>? image = null) : base(name, isCollectible: true)
    {
        _image = image ?? ClientImage.ForRelay;
        // The host is built for .NET Framework and cannot reach this class
        AppDomain.CurrentDomain.SetData("OpenVerse.GameDir", GameDir);
    }

    public static string GameDir { get; set; } = AppContext.BaseDirectory;

    // The engine host and the CoreModule stand-in ship with the server, the rest is the client's
    public static string FileOf(string name)
    {
        var shipped = Path.Combine(AppContext.BaseDirectory, name + ".dll");
        return File.Exists(shipped) ? shipped : Path.Combine(GameDir, name + ".dll");
    }

    protected override Assembly? Load(AssemblyName an)
    {
        var n = an.Name ?? "";
        if (Shared(n)) return null;
        if (Engine(n))
        {
            if (_image(n) is { } bytes) return LoadFromStream(new MemoryStream(bytes));
            var path = FileOf(n);
            if (File.Exists(path)) return LoadFromAssemblyPath(path);
        }
        // not FileNotFoundException, which the binder swallows before it falls through to AppDomain.AssemblyResolve
        throw new InvalidOperationException(
            $"{Name}: refusing to bind '{n}'. it is not in the engine closure, and binding it outside this context " +
            "would share it with every other engine instance");
    }
}
