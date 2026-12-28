using System.Linq;

namespace OpenVerse.Decker.Data;

// The client gives all prize sets the same name, so they are one entry (Wizard.CardSetNameMgr)
public sealed class CardSetNames
{
    private const int BasicSetId = 10000;
    private const int MinStandardPackId = 10001, MaxStandardPackId = 14999;
    private const int MinPrizeSetId = 70000, MaxPrizeSetId = 79999;

    // The older versions of cards are in this set too
    public const int TokenSetId = 90000;

    // No card has this set id itself
    public const int PrizeBucketId = MinPrizeSetId;

    public static bool IsPrize(int cardSetId) => cardSetId is >= MinPrizeSetId and <= MaxPrizeSetId;

    public static int BucketOf(int cardSetId) => IsPrize(cardSetId) ? PrizeBucketId : cardSetId;

    public static bool IsBasicOrStandard(int cardSetId) =>
        cardSetId == BasicSetId || cardSetId is >= MinStandardPackId and <= MaxStandardPackId;

    public IReadOnlyList<int> Packs { get; }

    public CardSetNames(IEnumerable<int> cardSetIdsInUse)
    {
        var inUse = cardSetIdsInUse.ToHashSet();
        var packs = inUse.Where(IsBasicOrStandard).OrderBy(setId => setId).ToList();
        if (inUse.Any(IsPrize))
        {
            packs.Add(PrizeBucketId);
        }
        Packs = packs;
    }
}
