using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using OpenVerse.Api;

namespace OpenVerse.Tests;

public class AssetServerTests
{
    static readonly byte[] Art = "card art"u8.ToArray();
    static readonly string ArtHash = Convert.ToHexString(MD5.HashData(Art)).ToLowerInvariant();

    static string Client(bool withFile)
    {
        var dir = Directory.CreateTempSubdirectory("ov-assets").FullName;
        Directory.CreateDirectory(Path.Combine(dir, "manifest"));
        File.WriteAllText(Path.Combine(dir, "manifest", "card_assetmanifest"), "\uFEFFcard_1.unity3d,00000000000000000000000000000000,common,1,00000000000000000000000000000000,1");
        Directory.CreateDirectory(Path.Combine(dir, "a"));
        if (withFile) File.WriteAllBytes(Path.Combine(dir, "a", "card_1.unity3d"), Art);
        return dir;
    }

    static async Task<(int Status, byte[] Body)> Get(AssetServer s, string path)
    {
        var ctx = new DefaultHttpContext();
        ctx.Request.Path = path;
        var body = new MemoryStream();
        ctx.Response.Body = body;
        await s.Handle(ctx);
        return (ctx.Response.StatusCode, body.ToArray());
    }

    [Fact]
    public async Task ThisPcsOwnManifestsAndFilesAreServed()
    {
        var s = new AssetServer(Client(withFile: true), "no-such-folder");
        var row = Encoding.UTF8.GetString((await Get(s, "/dl/Manifest/1/Jpn/Windows/card_assetmanifest")).Body);
        Assert.StartsWith($"card_1.unity3d,{ArtHash},common,", row);
        Assert.Equal(Art, (await Get(s, $"/dl/Resource/Jpn/Windows/{ArtHash}")).Body);
        Assert.Equal(404, (await Get(s, "/dl/Resource/Jpn/Windows/ffffffffffffffffffffffffffffffff")).Status);
    }

    [Fact]
    public async Task AMissingFileComesFromTheHost()
    {
        var host = new AssetServer(Client(withFile: true), "no-such-folder");
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var app = builder.Build();
        app.MapGet("/{**path}", ctx => host.Handle(ctx));
        await app.StartAsync();

        var joiner = new AssetServer(Client(withFile: false), "no-such-folder", app.Urls.Single());
        Assert.Equal(Art, (await Get(joiner, $"/dl/Resource/Jpn/Windows/{ArtHash}")).Body);
        Assert.Equal(404, (await Get(joiner, "/dl/Resource/Jpn/Windows/ffffffffffffffffffffffffffffffff")).Status);
        await app.StopAsync();
        Assert.Equal(404, (await Get(joiner, $"/dl/Resource/Jpn/Windows/{ArtHash}")).Status);
    }
}
