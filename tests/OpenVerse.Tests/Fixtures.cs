using System.IO.Compression;
using System.Runtime.CompilerServices;
using OpenVerse.Common;

namespace OpenVerse.Tests;

// The card master and Assembly-CSharp are not in the repo, and the tests that need them pass silently without them
static class Fixtures
{
    static string Root => Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..");

    static readonly string[] DataDirs = ["src/OpenVerse.Api/data"];

    public static string? DataDir() =>
        DataDirs.Select(d => Path.Combine(Root, d.Replace('/', Path.DirectorySeparatorChar)))
                .FirstOrDefault(d => File.Exists(Path.Combine(d, "card_master_full.csv.gz")));

    public static bool EngineDlls =>
        File.Exists(Path.Combine(AppContext.BaseDirectory, "OpenVerse.EngineHost.dll"))
        && File.Exists(Path.Combine(AppContext.BaseDirectory, "Assembly-CSharp.dll"));

    // The server copies the tables when it starts, but most engine tests run without a server
    [ModuleInitializer]
    internal static void TakeTables()
    {
        if (EngineDlls) GameData.CopyTables(GameInstall.ClientData(), AppContext.BaseDirectory, _ => { });
    }

    public static string EngineHostSrc => Path.Combine(Root, "src", "OpenVerse.EngineHost");

    public static string CopiedEngineHost => Path.Combine(AppContext.BaseDirectory, "OpenVerse.EngineHost.dll");

    public static string? CardMasterCsv()
    {
        if (!EngineDlls || DataDir() is not { } dir) return null;
        using var fs = File.OpenRead(Path.Combine(dir, "card_master_full.csv.gz"));
        using var z = new GZipStream(fs, CompressionMode.Decompress);
        using var sr = new StreamReader(z);
        return sr.ReadToEnd();
    }
}

public class FixtureResolutionTests
{
    [Fact]
    public void TheFixturesResolveWhenTheEngineIsBuilt()
    {
        if (!Fixtures.EngineDlls) return;
        Assert.True(Fixtures.DataDir() is not null,
            "the engine DLLs are built but card_master_full.csv.gz resolved nowhere: the release layout moved and "
            + "every engine test is silently skipping. Add the new location to Fixtures.DataDirs");
    }

    [Fact]
    public void TheCopiedEngineHostIsNotOlderThanItsSource()
    {
        if (!Fixtures.EngineDlls || !Directory.Exists(Fixtures.EngineHostSrc)) return;
        var newest = Directory.EnumerateFiles(Fixtures.EngineHostSrc, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .Select(File.GetLastWriteTimeUtc)
            .DefaultIfEmpty()
            .Max();
        var built = File.GetLastWriteTimeUtc(Fixtures.CopiedEngineHost);

        Assert.True(built >= newest,
            $"OpenVerse.EngineHost.dll is older than its source ({built:HH:mm:ss} < {newest:HH:mm:ss}). The solution "
            + "does not build that project, so your change is not in this run. Build it explicitly:\n"
            + "  dotnet build src/OpenVerse.EngineHost/OpenVerse.EngineHost.csproj -c Release");
    }
}
