using OpenVerse.Common;

namespace OpenVerse.Tests;

public class IntroDecksTests
{
    [Fact]
    public void ThePeriodsAreReadWithTheirDecks()
    {
        var period = Assert.Single(IntroSeries.Read("""
            [{"series_id":3,"series_name":"AAA ～ BBB","display_format":1,"is_ts_rotation":1,"decks":[
              {"name":"Test Deck","clan":4,"format":1,"card_ids":[100,100,200],"thumbnail_card_id":200,"player_name":"Alice","introduction":"Test Cup"}]}]
            """));
        Assert.Equal((3, "AAA ～ BBB", 1, 1), (period.SeriesId, period.SeriesName, period.DisplayFormat, period.IsTsRotation));
        var deck = Assert.Single(period.Decks);
        Assert.Equal(("Test Deck", 4, 1, 200, "Alice", "Test Cup"), (deck.Name, deck.Clan, deck.Format, deck.ThumbnailCardId, deck.PlayerName, deck.Introduction));
        Assert.Equal([100, 100, 200], deck.CardIds);
    }
}
