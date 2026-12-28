using System.Text.Json;
using Microsoft.Data.Sqlite;
using OpenVerse.Api;
using OpenVerse.Common;

namespace OpenVerse.Tests;

public class AutoDeckTests
{
    const int InRotation = 10007, OutOfRotation = 10001;

    static string Card(int id, int set, int? baseId = null)
    {
        var row = new string[CardMasterCodec.Columns.Length];
        Array.Fill(row, "0");
        row[0] = $"{id}";
        row[Array.IndexOf(CardMasterCodec.Columns, "card_set_id")] = $"{set}";
        row[Array.IndexOf(CardMasterCodec.Columns, "base_card_id")] = $"{baseId ?? id}";
        return string.Join(',', row);
    }

    static IntroDeck Deck(int clan, int format, int firstCard) =>
        new("", clan, format, [.. Enumerable.Range(0, 13).SelectMany(i => Enumerable.Repeat(firstCard + i, 3)), firstCard + 13], firstCard, "", "");

    static AutoDeck Decks(params IntroDeck[] more) => Decks("", more);

    static AutoDeck Decks(string reprints, params IntroDeck[] more) => new(
        [Deck(1, 1, 100), Deck(1, 1, 200), Deck(1, 1, 300), Deck(1, 2, 300), Deck(2, 1, 400), .. more],
        [new(3, [.. Enumerable.Repeat(500, 40)])],
        string.Join('\n', Enumerable.Range(100, 20).Concat(Enumerable.Range(200, 20)).Concat(Enumerable.Range(400, 20)).Select(id => Card(id, InRotation))
            .Concat(Enumerable.Range(300, 20).Select(id => Card(id, OutOfRotation))).Append(Card(900, InRotation, 200))),
        $$"""{"rotation_card_set_id_list":[{"card_set_id":{{InRotation}}}],"reprinted_base_card_ids":[{{reprints}}]}""");

    [Fact]
    public void AnEmptyDeckBecomesATournamentDeckOfItsClass()
    {
        for (var i = 0; i < 20; i++)
        {
            var deck = Decks().Finish(format: 1, classId: 1, []);
            Assert.Equal(40, deck.Length);
            Assert.True(deck.All(id => id / 100 == 1) || deck.All(id => id / 100 == 2), string.Join(',', deck));
        }
    }

    [Fact]
    public void TheChosenCardsStayAndTheDeckThatPlaysThemFillsTheRest()
    {
        var deck = Decks().Finish(1, 1, [205, 205, 110, 206]);
        Assert.Equal([205, 205, 110, 206], deck.Take(4));
        Assert.Equal(40, deck.Length);
        Assert.All(deck.Skip(4), id => Assert.Equal(2, id / 100));
        Assert.All(deck.GroupBy(id => id), g => Assert.InRange(g.Count(), 1, 3));
    }

    // The client opens the editor in this format when such a deck is copied, and Rotation would reject its cards
    [Fact]
    public void ATournamentDeckThatRotatedOutIsCopiedToUnlimited()
    {
        var db = Path.Combine(Path.GetTempPath(), $"ov-intro-{Guid.NewGuid():N}.db");
        try
        {
            var decks = new List<IntroDeck> { Deck(1, 1, 100), Deck(1, 1, 300), Deck(1, 2, 300) };
            var handler = new DeckHandler(new DeckStore(db), [], [new(1, "", decks, 1, 0)], Decks());
            using var doc = JsonDocument.Parse(handler.IntroduceDeckInfo("""{"series_id":1}"""));
            var shown = doc.RootElement.GetProperty("display_deck_list").EnumerateArray().ToList();
            Assert.Equal([1, 1, 2], shown.Select(d => d.GetProperty("format").GetInt32()));
            Assert.Equal([1, 2, 2], shown.Select(d => d.GetProperty("current_format").GetInt32()));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(db);
        }
    }

    [Fact]
    public void AnotherArtCountsAsTheSameCard()
    {
        var deck = Decks().Finish(1, 1, [900, 900, 900, 201]);
        Assert.DoesNotContain(200, deck);
        Assert.Equal(3, deck.Count(id => id == 201));
        Assert.Equal(40, deck.Length);
    }

    [Fact]
    public void UnlimitedMayUseWhatRotationMayNot() =>
        Assert.All(Decks().Finish(2, 1, []), id => Assert.Equal(3, id / 100));

    [Fact]
    public void AnOldCardThatWasPrintedAgainIsAllowedInRotation()
    {
        var old = Deck(1, 1, 300).CardIds;
        Assert.False(Decks().Fits(old, 1));
        Assert.False(Decks("300,301").Fits(old, 1));
        Assert.True(Decks(string.Join(',', Enumerable.Range(300, 14))).Fits(old, 1));
    }

    [Fact]
    public void ADeckWithACardTheMasterLacksIsLeftOut() =>
        Assert.DoesNotContain(Decks(Deck(2, 1, 600)).Finish(1, 2, [600]).Skip(1), id => id / 100 == 6);

    [Fact]
    public void AClassWithoutADeckGetsItsStarter() =>
        Assert.Equal(Enumerable.Repeat(500, 40), Decks().Finish(1, 3, []));

    [Fact]
    public void TheShippedDecksFinishEveryClass()
    {
        if (Fixtures.DataDir() is not { } dir) return;
        using var f = File.OpenRead(Path.Combine(dir, "card_master_full.csv.gz"));
        using var z = new System.IO.Compression.GZipStream(f, System.IO.Compression.CompressionMode.Decompress);
        using var csv = new StreamReader(z);
        var decks = IntroSeries.Read(File.ReadAllText(Path.Combine(dir, "deck_intro.json"))).SelectMany(period => period.Decks);
        var index = File.ReadAllText(Path.Combine(dir, "..", "stubs", "load_index.json"));
        var auto = new AutoDeck(decks, [], csv.ReadToEnd(), index);
        var bases = BaseCardIdMap.Load(dir);

        foreach (var format in new[] { 1, 2 })
            for (var clan = 1; clan <= 8; clan++)
            {
                var deck = auto.Finish(format, clan, []);
                Assert.Equal(40, deck.Length);
                Assert.All(deck.GroupBy(id => bases[id]), g => Assert.InRange(g.Count(), 1, 3));
            }
    }
}
