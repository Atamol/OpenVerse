using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using OpenVerse.Common;

namespace OpenVerse.Tests;

[Collection("Sqlite")]
public class DeckCodesTests : IDisposable
{
    static readonly CancellationToken None = CancellationToken.None;
    static readonly DeckCodeStore.Entry Entry = new(4, 10, 1, [100411110, 100411110, 100421310], null);

    readonly string _dir = Directory.CreateTempSubdirectory("ov-codes-").FullName;
    readonly DeckCodeStore _here;
    readonly WebApplicationFactory<Program> _app = new();

    public DeckCodesTests()
    {
        Environment.SetEnvironmentVariable("OPENVERSE_DECK_DB", Path.Combine(_dir, "host.db"));
        _here = new(Path.Combine(_dir, "here.db"));
    }

    public void Dispose()
    {
        _app.Dispose();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, true);
    }

    static DeckCodeStore Host => new(DeckCodeStore.DefaultPath);

    static HttpClient Nobody => new() { BaseAddress = new("http://127.0.0.1:1/") };

    static void Same(DeckCodeStore.Entry? deck)
    {
        Assert.NotNull(deck);
        Assert.Equal((Entry.Clan, Entry.SubClan), (deck.Clan, deck.SubClan));
        Assert.Equal(Entry.CardIds, deck.CardIds);
    }

    [Fact]
    public async Task ACodeWorksOnTheHostAndHere()
    {
        var (code, onHost) = await new DeckCodes(_here, _app.CreateClient()).Make(Entry, None);

        Assert.True(onHost);
        Same(Host.Get(code));
        Same(_here.Get(code));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WithoutAHostACodeWorksHere(bool silentHost)
    {
        var codes = new DeckCodes(_here, silentHost ? Nobody : null);
        var (code, onHost) = await codes.Make(Entry, None);

        Assert.False(onHost);
        var (deck, answered) = await codes.Find($" {code.ToLowerInvariant()} ", None);
        Same(deck);
        Assert.True(answered);
    }

    [Fact]
    public async Task ACodeFromTheHostIsFound()
    {
        var (deck, answered) = await new DeckCodes(_here, _app.CreateClient()).Find(Host.Add(Entry), None);
        Same(deck);
        Assert.True(answered);
    }

    [Fact]
    public async Task AnUnknownCodeIsNotTheSameAsASilentHost()
    {
        Assert.Equal((null, true), await new DeckCodes(_here, _app.CreateClient()).Find("ZZZZZZ", None));
        Assert.Equal((null, true), await new DeckCodes(_here, null).Find("ZZZZZZ", None));
        Assert.Equal((null, false), await new DeckCodes(_here, Nobody).Find("ZZZZZZ", None));
    }

    sealed class OddServer : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
        {
            var res = new HttpResponseMessage { Content = new StringContent("<html>") };
            res.Content.Headers.ContentType = new("text/html") { CharSet = "no-such-thing" };
            return Task.FromResult(res);
        }
    }

    [Fact]
    public async Task SomethingElseOnThatAddressCountsAsASilentHost()
    {
        var codes = new DeckCodes(_here, new(new OddServer()) { BaseAddress = new("http://127.0.0.1:1/") });
        Assert.Equal((null, false), await codes.Find("ZZZZZZ", None));
        Assert.False((await codes.Make(Entry, None)).OnHost);
    }

    [Fact]
    public void TheHostIsTheOneThatWasJoinedAndNotTheOneTypedLast()
    {
        new LauncherSettings { Host = "100.64.0.9", Joined = "100.64.0.5:3001" }.Save();
        using var codes = DeckCodes.OfThisPc();
        Assert.Equal("100.64.0.5", codes.Host);
    }

    [Theory]
    [InlineData("http://100.64.0.5:3001/", "100.64.0.5")]
    [InlineData("http://100.64.0.5:30011/", "100.64.0.5:30011")]
    [InlineData(null, null)]
    public void TheHostIsShownWithoutTheUsualPort(string? address, string? shown) =>
        Assert.Equal(shown, new DeckCodes(_here, address is null ? null : new HttpClient { BaseAddress = new(address) }).Host);

    [Theory]
    [InlineData("100.64.0.5", "100.64.0.5:3001")]
    [InlineData(" http://example.com:4000/ ", "example.com:4000")]
    [InlineData("", null)]
    [InlineData("two words", null)]
    public void AHostIsReadFromWhatAPlayerTyped(string text, string? host) => Assert.Equal(host, HostAddress.Read(text));
}
