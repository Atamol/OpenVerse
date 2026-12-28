using OpenVerse.Common;

namespace OpenVerse.Tests;

public class ClientCopyTests : IDisposable
{
    static readonly string Client = Path.Combine(AppContext.BaseDirectory, "Assembly-CSharp.dll");
    const string Dll = "Shadowverse_Data/Managed/Assembly-CSharp.dll";

    readonly string _dir = Directory.CreateTempSubdirectory("openverse-tests-copy").FullName;
    string Game => Path.Combine(_dir, "game");
    string Copy => Path.Combine(_dir, "copy");

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    void Put(string name, string text)
    {
        var file = Path.Combine(Game, name);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }

    bool MakeGame()
    {
        if (!File.Exists(Client)) return false;
        Put("Shadowverse.exe", "game");
        Put("UnityPlayer.dll", "player");
        Put("Shadowverse_Data/globalgamemanagers", "data");
        Put("Shadowverse_Data/Managed/mscorlib.dll", "library");
        File.Copy(Client, Path.Combine(Game, Dll));
        return true;
    }

    static string[] Files(string dir) =>
        [.. Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(dir, f).Replace('\\', '/')).Order(StringComparer.Ordinal)];

    [Fact]
    public void OnlyTheGamesOwnFilesAreTaken()
    {
        if (!MakeGame()) return;
        Put("SaveDataDeleter.exe", "wipes the saved ids");
        Put(Dll + ".bak", "someone's backup");
        Put("OpenVerse/OpenVerse.exe", "installed in the game's folder");

        var exe = ClientCopy.Prepare(Game, Copy, "127.0.0.1:3001", "127.0.0.1:3001");

        Assert.Equal(Path.Combine(Copy, "Shadowverse.exe"), exe);
        Assert.Equal(["Shadowverse.exe", Dll, "Shadowverse_Data/Managed/mscorlib.dll", "Shadowverse_Data/globalgamemanagers", "UnityPlayer.dll"], Files(Copy));
    }

    [Fact]
    public void AnotherHostChangesOneFileOfTheCopyAndNoneOfTheOriginal()
    {
        if (!MakeGame()) return;
        ClientCopy.Prepare(Game, Copy, "127.0.0.1:3001", "127.0.0.1:3001");
        var before = Files(Copy).ToDictionary(f => f, f => File.ReadAllBytes(Path.Combine(Copy, f)));

        ClientCopy.Prepare(Game, Copy, "10.0.0.5:3001", "127.0.0.1:3002");

        Assert.Equal([Dll], before.Where(f => !File.ReadAllBytes(Path.Combine(Copy, f.Key)).AsSpan().SequenceEqual(f.Value)).Select(f => f.Key));
        Assert.Equal(File.ReadAllBytes(Client), File.ReadAllBytes(Path.Combine(Game, Dll)));
    }

    [Fact]
    public void AChangedGameFileReachesTheCopy()
    {
        if (!MakeGame()) return;
        ClientCopy.Prepare(Game, Copy, "127.0.0.1:3001", "127.0.0.1:3001");
        Put("Shadowverse_Data/globalgamemanagers", "newer data");

        ClientCopy.Prepare(Game, Copy, "127.0.0.1:3001", "127.0.0.1:3001");

        Assert.Equal("newer data", File.ReadAllText(Path.Combine(Copy, "Shadowverse_Data/globalgamemanagers")));
    }

    [Fact]
    public void StoppingLeavesNoCopyThatCouldStart()
    {
        if (!MakeGame()) return;
        Assert.Throws<OperationCanceledException>(() => ClientCopy.Prepare(Game, Copy, "127.0.0.1:3001", "127.0.0.1:3001", new(canceled: true)));
        Assert.False(File.Exists(Path.Combine(Copy, Dll)));
    }
}
