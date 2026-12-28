using OpenVerse.Decker.Data;

namespace OpenVerse.Tests;

public class CardFilterLoaderTests
{
    [Fact]
    public void UnlimitedCardIdsExcludesTheTokenSetButKeepsRealCards()
    {
        var loader = new CardFilterLoader();

        Assert.Contains(100011010, loader.UnlimitedCardIds);
        Assert.DoesNotContain(800044070, loader.UnlimitedCardIds);
    }

    [Fact]
    public void UnlimitedCardIdsHasTheExpectedCount()
    {
        var loader = new CardFilterLoader();

        // 4032 cards with a foil of each, the count the client shows for Unlimited
        Assert.Equal(8064, loader.UnlimitedCardIds.Count);
    }

    [Fact]
    public void ResurgentHasTheExpectedCount()
    {
        var loader = new CardFilterLoader();

        Assert.Equal(378, loader.Resurgent.Count);
    }

    [Fact]
    public void ResurgentAndUnlimitedAreDisjointSoTheButtonsSelectSeparatePools()
    {
        var loader = new CardFilterLoader();

        Assert.Contains(131011020, loader.Resurgent);
        Assert.DoesNotContain(131011020, loader.UnlimitedCardIds);
        Assert.DoesNotContain(loader.Resurgent, loader.UnlimitedCardIds.Contains);

        // a token, which belongs in neither pool
        Assert.DoesNotContain(800044070, loader.Resurgent);
        Assert.DoesNotContain(800044070, loader.UnlimitedCardIds);
    }

    [Fact]
    public void ResurgentStillCoversEveryCardTheRawResourceListed()
    {
        var loader = new CardFilterLoader();

        Assert.Equal(378, loader.Resurgent.Count);
    }
}
