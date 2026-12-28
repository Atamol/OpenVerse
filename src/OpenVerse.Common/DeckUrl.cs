using System.Text.RegularExpressions;

namespace OpenVerse.Common;

// the address that the game's QR code holds
public static partial class DeckUrl
{
    const int Crossover = 6, MyRotation = 7;

    public static string Write(int clan, IEnumerable<int> cardIds, string language) =>
        $"https://shadowverse-portal.com/deck/1.{clan}.{string.Join('.', cardIds.Select(id => CardMasterBuilder.CardHash(id)))}?lang={language}";

    public static (int Clan, int[] CardIds)? Read(string text)
    {
        foreach (Match deck in Deck().Matches(text))
        {
            // the second class or the rotation
            var extra = int.Parse(deck.Groups["format"].Value) is Crossover or MyRotation ? 1 : 0;
            var cards = deck.Groups["part"].Captures.Skip(extra).Select(part => part.Value).ToArray();
            // A version number or a date gets this far too
            if (cards.Length > 0 && cards.All(card => card.Length == 5))
                return (int.Parse(deck.Groups["clan"].Value), [.. cards.Select(card => (int)CardMasterBuilder.CardOfHash(card))]);
        }
        return null;
    }

    [GeneratedRegex(@"(?<![\w.-])(?<format>[0-9])\.(?<clan>[1-8])(?:\.(?<part>[0-9A-Za-z_-]+))+")]
    private static partial Regex Deck();
}
