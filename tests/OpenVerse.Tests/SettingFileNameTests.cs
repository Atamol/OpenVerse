using OpenVerse.Common;

namespace OpenVerse.Tests;

// name.txt is the older name of username.txt, and some players still have one
public class SettingFileNameTests
{
    static string Sandbox()
    {
        var d = Path.Combine(Path.GetTempPath(), "ov-name-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(d);
        return d;
    }

    [Fact]
    public void TheNewNameIsRead()
    {
        var d = Sandbox();
        File.WriteAllText(Path.Combine(d, "username.txt"), "Player");

        Assert.Equal("Player", NameResolver.FromFile(d));
    }

    [Fact]
    public void TheOldNameStillWorks()
    {
        var d = Sandbox();
        File.WriteAllText(Path.Combine(d, "name.txt"), "Player");

        Assert.Equal("Player", NameResolver.FromFile(d));
    }

    [Fact]
    public void TheNewNameWinsOverTheOld()
    {
        var d = Sandbox();
        File.WriteAllText(Path.Combine(d, "username.txt"), "current");
        File.WriteAllText(Path.Combine(d, "name.txt"), "stale");

        Assert.Equal("current", NameResolver.FromFile(d));
    }

    [Fact]
    public void ACommentOnlyFileIsUnset()
    {
        var d = Sandbox();
        File.WriteAllText(Path.Combine(d, "username.txt"), "# put your in-game name here\n");

        Assert.Null(NameResolver.FromFile(d));
    }

    [Fact]
    public void AnEmptyNewFileFallsThroughToTheOld()
    {
        var d = Sandbox();
        File.WriteAllText(Path.Combine(d, "username.txt"), "# put your in-game name here\n");
        File.WriteAllText(Path.Combine(d, "name.txt"), "Player");

        Assert.Equal("Player", NameResolver.FromFile(d));
    }

    [Fact]
    public void NeitherFileIsUnset() => Assert.Null(NameResolver.FromFile(Sandbox()));
}
