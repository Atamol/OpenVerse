using OpenVerse.Common;

namespace OpenVerse.Tests;

public class DeckUrlTests
{
    static readonly int[] Cards = [130114010, 130114010, 717111010];
    const string Hashes = "7mM7Q.7mM7Q.glZxY";

    [Fact]
    public void ADeckIsWrittenTheWayTheGameDoesIt() =>
        Assert.Equal($"https://shadowverse-portal.com/deck/1.3.{Hashes}?lang=ja", DeckUrl.Write(3, Cards, "ja"));

    [Theory]
    [InlineData($"https://shadowverse-portal.com/deck/1.3.{Hashes}?lang=ja")]
    [InlineData($"https://shadowverse-portal.com/deckbuilder/create/3?hash=3.3.{Hashes}&lang=en")]
    [InlineData($"新しいデッキです https://shadowverse-portal.com/deck/3.3.{Hashes} 使ってみて")]
    [InlineData($"3.3.{Hashes}.")]
    [InlineData($"OpenVerse 0.5.0, 5.5.2026: https://shadowverse-portal.com/deck/1.3.{Hashes}?lang=ja")]
    [InlineData($"https://shadowverse-portal.com/deck_co/6.3.5.{Hashes}?lang=ja")]
    [InlineData($"https://shadowverse-portal.com/deck_my/7.3.10015.{Hashes}?lang=ja")]
    public void TheCardsAreFoundInAnyAddress(string text)
    {
        var deck = DeckUrl.Read(text);
        Assert.Equal(3, deck?.Clan);
        Assert.Equal(Cards, deck?.CardIds);
    }

    [Theory]
    [InlineData("")]
    [InlineData("ABC234")]
    [InlineData("https://shadowverse-portal.com/deck/1.3")]
    [InlineData("https://shadowverse-portal.com/deck/1.9.7mM7Q")]
    [InlineData("https://shadowverse-portal.com/deck/1.3.7mM7Q.7mM7")]
    [InlineData("1.2.3.4")]
    [InlineData("192.168.1.20")]
    public void AnythingElseIsNoDeck(string text) => Assert.Null(DeckUrl.Read(text));
}
