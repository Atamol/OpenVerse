using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using AssetsTools.NET.Extra;

namespace OpenVerse.Common;

public static class GameData
{
    // content hash of the final card_master. A cache that hashes differently synced earlier and holds pre-patch cards
    const string LatestHash = "0b82bbcc494650f0079f5142636b6d3fc8770e8cae5a52f08d2aaeea057d912f";

    static readonly string[] Framework = ["mscorlib", "System", "System.Core"];

    static readonly string[] Tables =
        ["gleaming_gem_list", "gleaming_gem_list_v2", "radiant_crystal_list", "radiant_crystal_list_v2", "when_play_effect_keyword_master"];

    public sealed record Result(bool CardMaster, bool Latest, bool Engine);

    public static Result Prepare(string? game, string clientData, string data, Action<string> log)
    {
        var csv = CardMaster(clientData, data, log);
        return new(csv is not null, csv is not null && ContentHash(csv) == LatestHash, CopyEngine(game, Path.Combine(data, "engine"), log));
    }

    public static bool Usable(string cardMaster) => Kept(cardMaster) is not null;

    public static string? CardMaster(string clientData, string data, Action<string> log)
    {
        var outPath = Path.Combine(Directory.CreateDirectory(data).FullName, Layout.CardMasterName);
        var kept = Kept(outPath);
        if (kept is not null && ContentHash(kept) == LatestHash) return kept;

        var dir = Path.Combine(clientData, "cardmaster");
        // With Unlimited unlock on, only the last master in the cache is the real one
        var found = (Directory.Exists(dir) ? Directory.GetFiles(dir, "card_master_*").Order() : Enumerable.Empty<string>())
            .Select(DecodeCache).OfType<string>().Where(HasClasses).ToList();
        var csv = found.FirstOrDefault(c => ContentHash(c) == LatestHash) ?? found.LastOrDefault();
        if (csv is null)
        {
            log($"card_master: nothing usable in {dir}");
            return kept;
        }

        using (var fs = File.Create(outPath + ".tmp"))
        using (var gz = new GZipStream(fs, CompressionLevel.Optimal))
            gz.Write(Encoding.UTF8.GetBytes(csv));
        File.Move(outPath + ".tmp", outPath, overwrite: true);
        log($"card_master: {csv.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length} rows from {dir}");
        return csv;
    }

    // These go into the engine folder, so a host without the game gets them along with the engine
    public static void CopyTables(string clientData, string engineDir, Action<string> log)
    {
        var dir = Path.Combine(engineDir, "tables");
        foreach (var name in Tables)
        {
            var bundle = new FileInfo(Path.Combine(clientData, "a", $"master_{name}.unity3d"));
            var csv = Path.Combine(dir, name + ".csv");
            if (!bundle.Exists || (File.Exists(csv) && File.GetLastWriteTimeUtc(csv) >= bundle.LastWriteTimeUtc)) continue;
            try
            {
                Directory.CreateDirectory(dir);
                File.WriteAllText(csv + ".tmp", TextOf(bundle.FullName));
                File.Move(csv + ".tmp", csv, overwrite: true);
            }
            catch (Exception e) { log($"engine: could not read {bundle.Name} ({e.Message})"); }
        }
        if (Tables.Count(name => !File.Exists(Path.Combine(dir, name + ".csv"))) is > 0 and var missing)
            log($"engine: {missing} card tables are missing, so a few cards cannot be followed");
    }

    public static string TextOf(string bundle)
    {
        var manager = new AssetsManager();
        try
        {
            var assets = manager.LoadAssetsFileFromBundle(manager.LoadBundleFile(bundle, true), 0, false);
            var text = assets.file.GetAssetsOfType(AssetClassID.TextAsset).First();
            return manager.GetBaseField(assets, text)["m_Script"].AsString.TrimStart('\uFEFF');
        }
        finally { manager.UnloadAll(); }
    }

    public static bool EngineUsable(string engineDir)
    {
        try
        {
            using var pe = new PEReader(File.OpenRead(Path.Combine(engineDir, "Assembly-CSharp.dll")));
            var metadata = pe.GetMetadataReader();
            return metadata.AssemblyReferences.Select(r => metadata.GetString(metadata.GetAssemblyReference(r).Name))
                       .Where(n => n != "UnityEngine.CoreModule" && IsEngineAssembly(n)).All(n => File.Exists(Path.Combine(engineDir, n + ".dll")))
                   && Framework.All(n => File.Exists(Path.Combine(engineDir, "framework", n + ".dll")));
        }
        catch (Exception e) when (e is IOException or BadImageFormatException or InvalidOperationException) { return false; }
    }

    // UnityEngine.CoreModule stays the shipped stand-in, since the real one only fronts native calls that exist inside Unity
    static bool CopyEngine(string? game, string engineDir, Action<string> log)
    {
        var target = Path.Combine(engineDir, "Assembly-CSharp.dll");
        if (!GameInstall.IsGame(game))
        {
            if (!File.Exists(target)) log("engine: the game was not found");
            return File.Exists(target);
        }

        var managed = GameInstall.Managed(game!);
        Directory.CreateDirectory(Path.Combine(engineDir, "framework"));
        var copied = 0;
        foreach (var src in new DirectoryInfo(managed).EnumerateFiles("*.dll"))
        {
            var name = Path.GetFileNameWithoutExtension(src.Name);
            var dst = Framework.Contains(name) ? Path.Combine(engineDir, "framework", src.Name)
                : name != "UnityEngine.CoreModule" && IsEngineAssembly(name) ? Path.Combine(engineDir, src.Name) : null;
            if (dst is null || (new FileInfo(dst) is { Exists: true } had && had.Length == src.Length && had.LastWriteTimeUtc == src.LastWriteTimeUtc)) continue;
            try { src.CopyTo(dst, overwrite: true); copied++; }
            catch (IOException e) { log($"engine: could not copy {name} ({e.Message})"); }
        }
        if (copied > 0) log($"engine: {copied} assemblies from {managed}");
        return File.Exists(target);
    }

    // Keep in step with EngineContext's allow-list, the only thing that loads these
    static bool IsEngineAssembly(string n) =>
        n.StartsWith("UnityEngine", StringComparison.Ordinal) || n.StartsWith("Unity.", StringComparison.Ordinal)
        || n is "Assembly-CSharp" or "Assembly-CSharp-firstpass"
             or "CriMw.CriWare.Runtime" or "com.rlabrecque.steamworks.net" or "spine-unity" or "zxing.unity"
             or "Facebook.Unity" or "Facebook.Unity.Settings" or "P31RestKit" or "RedShellSDK" or "Ookii.Dialogs";

    // The line layout differs across cache slots, so take the one that decrypts to the CSV
    static string? DecodeCache(string path)
    {
        foreach (var line in File.ReadAllLines(path).Where(l => l.Length > 0))
        {
            try
            {
                var d = WireCrypto.DecryptNode(line);
                if (d.Split('\n').Length > 100) return d;
            }
            catch { }
        }
        return null;
    }

    static bool HasClasses(string csv) =>
        csv.Split('\n').Any(l => l.Split(',', 9) is { Length: 9 } f && int.TryParse(f[7], out var clan) && clan > 0);

    static string? Kept(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            using var gz = new GZipStream(File.OpenRead(path), CompressionMode.Decompress);
            using var sr = new StreamReader(gz);
            return sr.ReadToEnd() is var csv && HasClasses(csv) ? csv : null;
        }
        catch (InvalidDataException) { return null; }
    }

    static string ContentHash(string csv)
    {
        var rows = csv.Replace("\r", "").Split('\n').Where(l => l.Length > 0).OrderBy(l => l, StringComparer.Ordinal);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', rows)))).ToLowerInvariant();
    }
}
