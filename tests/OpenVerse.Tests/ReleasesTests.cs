using System.Net;
using System.Security.Cryptography;
using OpenVerse.Common;

namespace OpenVerse.Tests;

public class ReleasesTests
{
    const string Installer = "OpenVerse-Setup.exe";

    static string Release(string tag, string file = Installer, string digest = "sha256:00ff") =>
        $$"""{"tag_name":"{{tag}}","assets":[{"name":"{{file}}","browser_download_url":"https://example.com/{{tag}}/{{file}}","digest":"{{digest}}"}]}""";

    static Update? Read(string current, params string[] releases) => Releases.Read($"[{string.Join(',', releases)}]", current, Installer);

    [Fact]
    public void TheHighestNumberWins() =>
        Assert.Equal(new Update("0.10.0-alpha", "https://example.com/v0.10.0-alpha/OpenVerse-Setup.exe", "00ff"),
            Read("0.5.0-alpha", Release("v0.6.0"), Release("v0.10.0-alpha"), Release("v0.9.1")));

    [Theory]
    [InlineData("0.5.0-alpha", "v0.5.0")]
    [InlineData("0.5.0-alpha", "v0.5.0-beta")]
    [InlineData("0.5.0-alpha", "v0.5.1-alpha")]
    [InlineData("0.5.0", "v0.6.0-alpha")]
    public void ANewerOneIsOffered(string current, string tag) => Assert.Equal(tag[1..], Read(current, Release(tag))?.Version);

    [Fact]
    public void AFinishedVersionIsNotReplacedByAnEarlierStage() => Assert.Null(Read("0.5.0", Release("v0.5.0-alpha")));

    [Theory]
    [InlineData("v0.5.0-alpha")]
    [InlineData("v0.4.0-alpha")]
    [InlineData("nightly")]
    public void AnOlderOrTheSameVersionIsNotOffered(string tag) => Assert.Null(Read("0.5.0-alpha", Release(tag)));

    [Fact]
    public void AReleaseThatCannotBeInstalledIsPassedOver() =>
        Assert.Null(Read("0.5.0-alpha", Release("v0.6.0", "OpenVerse.zip"), Release("v0.7.0", digest: "")));

    [Fact]
    public void NoReleasesMeansNoUpdate() => Assert.Null(Read("0.5.0-alpha"));

    sealed class Serves(byte[] file) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(file) });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnlyThePublishedFileIsTaken(bool published)
    {
        var file = RandomNumberGenerator.GetBytes(200_000);
        var update = new Update("0.6.0", "https://example.com/file", Convert.ToHexString(SHA256.HashData(published ? file : [1, 2, 3])).ToLowerInvariant());
        var to = Path.GetTempFileName();
        try
        {
            using var http = new HttpClient(new Serves(file));
            Assert.Equal(published, await Releases.Download(update, to, new Progress<int>(), http));
            if (published) Assert.Equal(file, File.ReadAllBytes(to));
        }
        finally { File.Delete(to); }
    }
}
