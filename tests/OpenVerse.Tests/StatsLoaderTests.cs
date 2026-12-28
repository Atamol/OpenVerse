using System.IO.Compression;
using OpenVerse.Decker.Data;

namespace OpenVerse.Tests;

// stats_loader_card_master.csv.gz is hand-written in the shape of card_master_full.csv.gz and holds no game data
public class StatsLoaderTests
{
    private static readonly string CardMasterCsvPath =
        Path.Combine(AppContext.BaseDirectory, "assets", "stats_loader_card_master.csv.gz");

    [Fact]
    public void ConstructorThrowsWhenCardMasterFileMissing()
    {
        Assert.Throws<FileNotFoundException>(() =>
            new StatsLoader("does-not-exist.csv.gz", [900000001]));
    }

    [Fact]
    public void Id2UnevolvedStatsReflectsRealCostAtkLifeAndType()
    {
        var loader = new StatsLoader(CardMasterCsvPath, [900000001]);

        var stats = loader.Id2UnevolvedStats[900000001];
        Assert.Equal(2, stats.Cost);
        Assert.Equal(2, stats.Power);
        Assert.Equal(2, stats.Life);
        Assert.Equal(CardType.Follower, stats.CardType);
        Assert.Equal(1, stats.Rarity);
    }

    [Fact]
    public void Id2EvolvedStatsUsesTheEvolvedAtkAndLifeColumnsButKeepsCostAndType()
    {
        var loader = new StatsLoader(CardMasterCsvPath, [900000001]);

        var stats = loader.Id2EvolvedStats[900000001];
        Assert.Equal(2, stats.Cost);
        Assert.Equal(4, stats.Power);
        Assert.Equal(4, stats.Life);
        Assert.Equal(CardType.Follower, stats.CardType);
    }

    [Theory]
    [InlineData(900000002, CardType.Spell)]
    [InlineData(900000003, CardType.CooltimeAmulet)]
    [InlineData(900000004, CardType.PermanentAmulet)]
    public void CardTypeMatchesTheRealCharTypeColumn(int cardId, CardType expected)
    {
        var loader = new StatsLoader(CardMasterCsvPath, [cardId]);

        Assert.Equal(expected, loader.Id2UnevolvedStats[cardId].CardType);
    }

    [Theory]
    [InlineData(900000002)]
    [InlineData(900000003)]
    [InlineData(900000004)]
    public void NonFollowerCardsGetPowerAndLifeForcedToMinusOne(int cardId)
    {
        // The fixture has 0 in these columns, and -1 is what makes the deck builder hide them
        var loader = new StatsLoader(CardMasterCsvPath, [cardId]);

        Assert.Equal(-1, loader.Id2UnevolvedStats[cardId].Power);
        Assert.Equal(-1, loader.Id2UnevolvedStats[cardId].Life);
        Assert.Equal(-1, loader.Id2EvolvedStats[cardId].Power);
        Assert.Equal(-1, loader.Id2EvolvedStats[cardId].Life);
    }

    [Fact]
    public void IdsNotInCardMasterAreAbsentFromBothStatsDictionaries()
    {
        var loader = new StatsLoader(CardMasterCsvPath, [900000001, 900000099]);

        Assert.False(loader.Id2UnevolvedStats.ContainsKey(900000099));
        Assert.False(loader.Id2EvolvedStats.ContainsKey(900000099));
    }

    [Fact]
    public void NormalOrderSortsByCostThenTypeThenRarity()
    {
        var loader = new StatsLoader(
            CardMasterCsvPath, [900000001, 900000002, 900000003, 900000004, 900000005]);

        // cost 1 (follower, amulet, permanent amulet of a higher rarity), cost 2, cost 3
        Assert.Equal(
            [900000005, 900000003, 900000004, 900000001, 900000002],
            loader.NormalOrder);
    }

    [Fact]
    public void NormalOrderGroupsAmuletAndPermanentAmuletInTheSameTypeTier()
    {
        var loader = new StatsLoader(CardMasterCsvPath, [900000003, 900000004]);

        Assert.Equal([900000003, 900000004], loader.NormalOrder);
    }

    [Fact]
    public void NormalOrderExcludesIdsNotFoundInCardMaster()
    {
        var loader = new StatsLoader(CardMasterCsvPath, [900000001, 900000099]);

        Assert.DoesNotContain(900000099, loader.NormalOrder);
        Assert.Contains(900000001, loader.NormalOrder);
    }

    [Fact]
    public void TribesAreNamedByTheTableAndByTheirTokenOtherwise()
    {
        WithOneCard((9, "\"TN_機械,TN_試験\""), path =>
        {
            Assert.Equal(["機械", "試験"], StatsLoader.LoadStatsAndTribes(path).Tribes[900000006]);
            Assert.Equal(["Machina", "試験"],
                StatsLoader.LoadStatsAndTribes(path, new Dictionary<string, string> { ["TN_機械"] = "Machina" }).Tribes[900000006]);
        });
    }

    [Theory]
    [InlineData("", 900000006, "card_9000000060", "9000000060")]
    [InlineData("900000001", 900000001, "card_9000000010", "9000000010")]
    [InlineData("1900000011", 1900000011, "card_1900000010", "1900000011")]
    public void ACardCanBorrowThePictureOfAnother(string resourceCardId, int pictureId, string bundle, string texture)
    {
        WithOneCard((65, resourceCardId), path =>
        {
            var stats = new StatsLoader(path, [900000006]).Id2UnevolvedStats[900000006];

            Assert.Equal(pictureId, stats.PictureId);
            Assert.Equal((bundle, texture), (Artwork.Card(stats.PictureId).Bundle, Artwork.Card(stats.PictureId).Texture));
        });
    }

    [Fact]
    public void ACardKnowsWhichOneItIsAReprintOf() =>
        WithOneCard((63, "900000001"), path =>
            Assert.Equal(900000001, new StatsLoader(path, [900000006]).Id2BaseCardId[900000006]));

    [Theory]
    [InlineData("1", true)]
    [InlineData("0", false)]
    [InlineData("", false)]
    public void ACardKnowsWhetherItIsResurgent(string flag, bool expected) =>
        WithOneCard((76, flag), path =>
            Assert.Equal(expected, new StatsLoader(path, [900000006]).Id2UnevolvedStats[900000006].IsResurgent));

    private static void WithOneCard((int Column, string Value) special, Action<string> check)
    {
        var row = Enumerable.Repeat("0", 79).ToArray();
        (row[0], row[6], row[special.Column]) = ("900000006", "1", special.Value);
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.csv.gz");
        try
        {
            using (var writer = new StreamWriter(new GZipStream(File.Create(path), CompressionMode.Compress)))
            {
                writer.WriteLine(string.Join(',', row));
            }
            check(path);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
