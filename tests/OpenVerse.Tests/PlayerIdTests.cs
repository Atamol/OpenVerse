using System.Text;
using OpenVerse.Common;

namespace OpenVerse.Tests;

public class PlayerIdTests
{
    static byte[] Saved(string text)
    {
        const string key = "UDIDe806f6";
        var data = Encoding.UTF8.GetBytes(text).Select((b, i) => (byte)(b ^ key[i % key.Length])).ToArray();
        return [.. Encoding.UTF8.GetBytes(Convert.ToBase64String([.. data, 15, 2, 0, 1, 2, 3, 4])), 0];
    }

    [Fact]
    public void TheSavedIdIsTheHeaderTheGameSends()
    {
        const string header = "0003xxkxxxlxxxmxxx";
        Assert.Equal(header, PlayerId.Decode(Saved(header)));
        Assert.Equal("abc", HeaderCodec.Decode(header));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not base64!")]
    [InlineData("AAAA")]
    public void AnythingElseIsNoId(string raw) => Assert.Null(PlayerId.Decode(Encoding.UTF8.GetBytes(raw)));

    [Fact]
    public void AClearedIdIsNoId() => Assert.Null(PlayerId.Decode(Saved("")));
}
