using OpenVerse.Decker.Data;

namespace OpenVerse.Tests;

// 117041010 was adjusted twice, and the version between costs more than the others
public class CardOrderTests
{
    private const int First = 810041030, Second = 810041050, Last = 117041010, OtherArt = 717041010;
    private const int Cheaper = 100011010, Dearer = 100011020;

    private readonly CardOrder _order = new(
        [Cheaper, Last, OtherArt, First, Dearer, Second], new(), new Dictionary<int, int> { [OtherArt] = Last });

    [Fact]
    public void VersionsStandTogetherFromOldToNewWhereTheNewestBelongs() =>
        Assert.Equal([Cheaper, First, Second, Last, OtherArt, Dearer], _order.Sort([Cheaper, Last, OtherArt, First, Dearer, Second]));

    [Fact]
    public void AnOlderVersionAloneStandsWhereItsOwnCostPutsIt() =>
        Assert.Equal([Cheaper, Dearer, Second], _order.Sort([Second, Dearer, Cheaper]));

    [Fact]
    public void ArtsStandInTheOrderTheyCameOut()
    {
        // first card, reprint of 2019, event card of 2019 and reprint of 2023
        const int card = 101114010, reprint = 112114010, fromEvent = 709114010, lateReprint = 130114010;
        var order = new CardOrder([card, reprint, lateReprint, Cheaper, fromEvent], new(),
            new Dictionary<int, int> { [reprint] = card, [fromEvent] = card, [lateReprint] = card });

        Assert.Equal([card, reprint, fromEvent, lateReprint, Cheaper], order.Sort([fromEvent, Cheaper, lateReprint, reprint, card]));
    }

    [Fact]
    public void CopiesStayTogether() =>
        Assert.Equal([Second, Second, Last, Last, Dearer], _order.Sort([Last, Second, Dearer, Last, Second]));

    [Fact]
    public void CardsWithoutDataComeLast() =>
        Assert.Equal([Cheaper, 5, 7], _order.Sort([7, 5, Cheaper]));
}
