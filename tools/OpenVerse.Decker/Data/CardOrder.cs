namespace OpenVerse.Decker.Data;

// The ids don't tell which version is the oldest, and versions can differ in cost, so all go where the newest one belongs
public sealed class CardOrder(
    IReadOnlyList<int> normalOrder, CardVersions versions, IReadOnlyDictionary<int, int> baseCardIds)
{
    // Arts came out in the order of their ids, but event cards with higher ids were there before these reprints
    private static readonly int[] LateReprints = [114114010, 130114010, 130314020];

    private readonly record struct Place(int CardId, int Group, DateOnly Version, int Rank);

    private readonly Dictionary<int, int> _ranks =
        normalOrder.Select((cardId, rank) => (cardId, rank)).ToDictionary(x => x.cardId, x => x.rank);

    public IEnumerable<int> Sort(IEnumerable<int> cardIds) => cardIds
        .Select(PlaceOf)
        .GroupBy(place => place.Group)
        .OrderBy(group => group.MaxBy(place => (place.Version, -place.Rank)).Rank)
        .ThenBy(group => group.Key)
        .SelectMany(group => group
            .OrderBy(place => place.Version)
            .ThenBy(place => LateReprints.Contains(place.CardId))
            .ThenBy(place => place.Rank))
        .Select(place => place.CardId);

    private Place PlaceOf(int cardId)
    {
        var latest = versions.LatestOf(cardId);
        var version = versions.Find(cardId) is { IsLatest: false } older ? older.Date ?? DateOnly.MinValue : DateOnly.MaxValue;
        return new(cardId, baseCardIds.GetValueOrDefault(latest, latest), version, _ranks.GetValueOrDefault(cardId, int.MaxValue));
    }
}
