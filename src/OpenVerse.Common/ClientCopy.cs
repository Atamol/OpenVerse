namespace OpenVerse.Common;

public static class ClientCopy
{
    static readonly string Dll = Path.Combine("Shadowverse_Data", "Managed", "Assembly-CSharp.dll");

    // OpenVerse may sit in the same folder, and SaveDataDeleter.exe wipes the player's saved ids, so both stay out
    static readonly string[] Parts =
        ["Shadowverse.exe", "Shadowverse_Data", "MonoBleedingEdge", "UnityPlayer.dll", "UnityCrashHandler32.exe", "steam_api.dll", "steam_api64.dll"];

    public static string Prepare(string game, string dest, string api, string cdn, CancellationToken stop = default)
    {
        foreach (var src in Parts.SelectMany(p => FilesOf(Path.Combine(game, p))).Where(f => f.Extension != ".bak"))
        {
            stop.ThrowIfCancellationRequested();
            var rel = Path.GetRelativePath(game, src.FullName);
            var dst = new FileInfo(Path.Combine(dest, rel));
            if (rel == Dll || (dst.Exists && dst.Length == src.Length && dst.LastWriteTimeUtc == src.LastWriteTimeUtc)) continue;
            Directory.CreateDirectory(dst.DirectoryName!);
            src.CopyTo(dst.FullName, overwrite: true);
        }

        var dll = Path.Combine(dest, Dll);
        var patched = ClientPatch.Apply(File.ReadAllBytes(Path.Combine(game, Dll)), api, cdn);
        if (!File.Exists(dll) || !File.ReadAllBytes(dll).AsSpan().SequenceEqual(patched)) File.WriteAllBytes(dll, patched);
        return Path.Combine(dest, "Shadowverse.exe");
    }

    static IEnumerable<FileInfo> FilesOf(string part) =>
        Directory.Exists(part) ? new DirectoryInfo(part).EnumerateFiles("*", SearchOption.AllDirectories)
        : File.Exists(part) ? [new(part)] : [];
}
