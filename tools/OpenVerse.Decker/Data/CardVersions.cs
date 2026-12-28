using System.Reflection;
using System.Text.Json;

namespace OpenVerse.Decker.Data;

// No date means the state before the first adjustment
public sealed record CardVersion(DateOnly? Date, bool IsLatest);

// The client has the older states of adjusted cards as cards of their own, but tells neither which they are nor their dates
public sealed class CardVersions
{
    private const string ResourceName = "OpenVerse.Decker.Resources.card_versions.json";

    private sealed record OlderCard(int Id, int Of, DateOnly? Date, bool NamesLatest);

    private sealed record Table(Dictionary<DateOnly, int[]> Latest, OlderCard[] Older);

    private readonly Dictionary<int, CardVersion> _versions = [];
    private readonly Dictionary<int, OlderCard> _older = [];
    private readonly Dictionary<int, int> _olderOf = [];

    public CardVersions()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName)!;
        var table = JsonSerializer.Deserialize<Table>(stream, JsonSerializerOptions.Web)!;
        foreach (var (date, cardIds) in table.Latest)
        {
            foreach (var cardId in cardIds)
            {
                _versions[cardId] = new(date, IsLatest: true);
            }
        }
        foreach (var older in table.Older)
        {
            _versions[older.Id] = new(older.Date, IsLatest: false);
            _older[older.Id] = older;
            // The file has the oldest state of a card first
            _olderOf.TryAdd(older.Of, older.Id);
        }
    }

    public IEnumerable<int> CardIds => _versions.Keys;

    public CardVersion? Find(int cardId) => _versions.GetValueOrDefault(cardId);

    public int LatestOf(int cardId) => _older.GetValueOrDefault(cardId)?.Of ?? cardId;

    // Texts name other cards without their version. Most older cards mean older ones, but not all do
    public int MeantBy(int cardId, int named)
    {
        var latest = LatestOf(named);
        return _older.GetValueOrDefault(cardId) is { NamesLatest: false } ? _olderOf.GetValueOrDefault(latest, latest) : latest;
    }
}
