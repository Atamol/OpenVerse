using OpenVerse.Decker.Data;

namespace OpenVerse.Tests;

public class CardVersionsTests
{
    private readonly CardVersions _versions = new();

    [Fact]
    public void ACardThatWasNeverAdjustedHasNoVersion() => Assert.Null(_versions.Find(100011010));

    [Fact]
    public void TheCardOfThePackIsTheLastVersion()
    {
        Assert.Equal(new(new(2024, 2, 19), IsLatest: true), _versions.Find(126441010));
        Assert.Equal(126441010, _versions.LatestOf(126441010));
    }

    [Fact]
    public void AnOlderVersionIsTheFirstOneUnlessItHasADate()
    {
        Assert.Equal(new(null, IsLatest: false), _versions.Find(810841040));
        Assert.Equal(new(new(2022, 12, 27), IsLatest: false), _versions.Find(810441070));
        Assert.Equal(126441010, _versions.LatestOf(810441070));
    }

    [Fact]
    public void AnOlderVersionComesBeforeTheLastOne()
    {
        foreach (var cardId in _versions.CardIds)
        {
            var version = _versions.Find(cardId)!;
            var latest = _versions.Find(_versions.LatestOf(cardId));
            Assert.Equal(version.IsLatest, _versions.LatestOf(cardId) == cardId);
            Assert.True(version.IsLatest || latest is null || version.Date is null || version.Date < latest.Date, $"{cardId}");
        }
    }

    [Fact]
    public void OnlyTheTextOfAnOlderVersionMeansOlderCards()
    {
        Assert.Equal(910441050, _versions.MeantBy(810441070, 910441010));
        Assert.Equal(910441010, _versions.MeantBy(126441010, 910441010));
        Assert.Equal(126441010, _versions.MeantBy(910441010, 810441070));
        // There is an older one of this card, but the text brings the adjusted one
        Assert.Equal(108641020, _versions.MeantBy(810641040, 108641020));
        Assert.Equal(100011010, _versions.MeantBy(810441070, 100011010));
    }
}
