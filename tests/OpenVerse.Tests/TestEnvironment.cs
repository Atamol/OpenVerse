using System.Runtime.CompilerServices;

namespace OpenVerse.Tests;

static class TestEnvironment
{
    const string Prefix = "openverse-tests-";

    [ModuleInitializer]
    internal static void Init()
    {
        // Most fixtures leave their database behind, so a run keeps to a folder of its own and a later run clears it
        foreach (var old in Directory.GetDirectories(Path.GetTempPath(), Prefix + "*").Where(d => Directory.GetCreationTimeUtc(d) < DateTime.UtcNow.AddHours(-1)))
            try { Directory.Delete(old, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        var temp = Directory.CreateTempSubdirectory(Prefix).FullName;
        Environment.SetEnvironmentVariable("TMP", temp);
        Environment.SetEnvironmentVariable("TMPDIR", temp);

        // Booting the API indexes the bundle cache, so point it somewhere empty or the fixtures hash tens of GB
        Environment.SetEnvironmentVariable("OPENVERSE_BUNDLE_DIR", Directory.CreateDirectory(Path.Combine(temp, "bundles")).FullName);
        // Tests must not read or write what the launcher and the server keep on this PC
        Environment.SetEnvironmentVariable("OPENVERSE_DATA", Directory.CreateDirectory(Path.Combine(temp, "data")).FullName);
        Environment.SetEnvironmentVariable("OPENVERSE_DECK_DB", Path.Combine(temp, "openverse.db"));
    }
}
