using System.Reflection;
using OpenVerse.Common;

namespace OpenVerse.Tests;

public class LayoutTests
{
    // Layout resolves once in its static ctor, so this calls the resolver itself
    static string Server(string from) =>
        (string)typeof(Layout).GetMethod("FindServer", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [from])!;

    static string Sandbox()
    {
        var d = Path.Combine(Path.GetTempPath(), "ov-layout-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(d);
        return d;
    }

    static void PlaceServer(string dir)
    {
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "OpenVerse.Api.exe"), "");
    }

    [Fact]
    public void TheReleasedZipFindsItsServerFolder()
    {
        var root = Sandbox();
        PlaceServer(Path.Combine(root, "server"));

        Assert.Equal(Path.Combine(root, "server"), Server(root));
    }

    [Fact]
    public void TheRepoRootReachesThroughRelease()
    {
        var root = Sandbox();
        PlaceServer(Path.Combine(root, "release", "server"));

        Assert.Equal(Path.Combine(root, "release", "server"), Server(root));
    }

    [Fact]
    public void TheStagingCopyFindsItsOwnServerFolder()
    {
        var rel = Path.Combine(Sandbox(), "release");
        PlaceServer(Path.Combine(rel, "server"));

        Assert.Equal(Path.Combine(rel, "server"), Server(rel));
    }

    [Fact]
    public void AFlatFolderIsItsOwnServer()
    {
        var flat = Sandbox();
        PlaceServer(flat);

        Assert.Equal(flat, Server(flat));
    }

    [Fact]
    public void WithNothingBuiltItStillNamesAPlace()
    {
        var empty = Sandbox();

        Assert.Equal(Path.Combine(empty, "server"), Server(empty));
    }

    [Fact]
    public void AnAdjacentServerWinsOverOneUnderRelease()
    {
        var root = Sandbox();
        PlaceServer(Path.Combine(root, "server"));
        PlaceServer(Path.Combine(root, "release", "server"));

        Assert.Equal(Path.Combine(root, "server"), Server(root));
    }
}
