using System.IO;
using System.IO.Compression;
using System.Linq;
using OpenVerse.Common;

namespace OpenVerse.Decker.Data;

public enum CardType
{
    Follower = 1,
    CooltimeAmulet = 2, // countdown amulet
    PermanentAmulet = 3,
    Spell = 4,
}

public static class CardTypeExtensions
{
    public static string Kind(this CardType type) => type switch
    {
        CardType.Follower => "Follower",
        CardType.Spell => "Spell",
        CardType.CooltimeAmulet or CardType.PermanentAmulet => "Amulet",
        _ => "?",
    };
}

// Clan 0 is Neutral, 1 to 8 are the classes
public sealed record CardStats(
    int Cost, int Power, int Life, CardType CardType, int Rarity, int Clan = 0, int PictureId = 0, bool IsResurgent = false);

public static class MissingStats
{
    public static readonly CardStats Value = new(Cost: 0, Power: -1, Life: -1, CardType: default, Rarity: 0);
}

public sealed class StatsLoader
{
    private const int CardIdCol = 0, CardSetIdCol = 2, CharTypeCol = 6, ClanCol = 7, TribeNameCol = 9,
        CostCol = 10, AtkCol = 11, LifeCol = 12, EvoAtkCol = 13, EvoLifeCol = 14, RarityCol = 16,
        BaseCardIdCol = 63, ResourceCardIdCol = 65, IsResurgentCol = 76;

    private const string NoTribeToken = "TN_ALL";

    public IReadOnlyDictionary<int, CardStats> Id2UnevolvedStats { get; }

    public IReadOnlyDictionary<int, CardStats> Id2EvolvedStats { get; }

    public IReadOnlyDictionary<int, CardType> Id2CardType { get; }

    public IReadOnlyDictionary<int, IReadOnlyList<string>> Id2Tribes { get; }

    public IReadOnlyDictionary<int, int> Id2CardSetId { get; }

    // the card that this one is a reprint, another art or another form of, or the card itself
    public IReadOnlyDictionary<int, int> Id2BaseCardId { get; }

    public IReadOnlyList<string> AllTribes { get; }

    public IReadOnlyList<int> NormalOrder { get; }

    // card_master has the tribes in Japanese, tribeNames maps those tokens to another language
    public StatsLoader(string cardMasterCsvGzPath, IEnumerable<int> cardIds, IReadOnlyDictionary<string, string>? tribeNames = null)
    {
        var (unevolved, evolved, types, tribes, sets, bases) = ParseCardMaster(cardMasterCsvGzPath, tribeNames);

        Id2UnevolvedStats = unevolved;
        Id2EvolvedStats = evolved;
        Id2CardType = types;
        Id2Tribes = tribes;
        Id2CardSetId = sets;
        Id2BaseCardId = bases;
        AllTribes = tribes.Values
            .SelectMany(t => t)
            .GroupBy(t => t)
            .OrderByDescending(g => g.Count())
            .Select(g => g.Key)
            .ToArray();

        var typeOrder = new Dictionary<CardType, int>
        {
            [CardType.Follower] = 0,
            [CardType.Spell] = 1,
            [CardType.CooltimeAmulet] = 2,
            [CardType.PermanentAmulet] = 2,
        };
        NormalOrder = cardIds
            .Where(unevolved.ContainsKey)
            .OrderBy(id => unevolved[id].Cost)
            .ThenBy(id => typeOrder.GetValueOrDefault(unevolved[id].CardType, 99))
            .ThenBy(id => unevolved[id].Rarity)
            .ThenBy(id => id)
            .ToArray();
    }

    public static (Dictionary<int, CardStats> Unevolved, Dictionary<int, CardStats> Evolved, Dictionary<int, IReadOnlyList<string>> Tribes)
        LoadStatsAndTribes(string cardMasterCsvGzPath, IReadOnlyDictionary<string, string>? tribeNames = null)
    {
        var parsed = ParseCardMaster(cardMasterCsvGzPath, tribeNames);
        return (parsed.Unevolved, parsed.Evolved, parsed.Tribes);
    }

    private static (Dictionary<int, CardStats> Unevolved, Dictionary<int, CardStats> Evolved,
        Dictionary<int, CardType> Types, Dictionary<int, IReadOnlyList<string>> Tribes,
        Dictionary<int, int> CardSetIds, Dictionary<int, int> BaseCardIds)
        ParseCardMaster(string cardMasterCsvGzPath, IReadOnlyDictionary<string, string>? tribeNames)
    {
        if (!File.Exists(cardMasterCsvGzPath))
        {
            throw new FileNotFoundException("card_master_full.csv.gz not found", cardMasterCsvGzPath);
        }

        var unevolved = new Dictionary<int, CardStats>();
        var evolved = new Dictionary<int, CardStats>();
        var types = new Dictionary<int, CardType>();
        var tribes = new Dictionary<int, IReadOnlyList<string>>();
        var cardSetIds = new Dictionary<int, int>();
        var baseCardIds = new Dictionary<int, int>();

        using (var fs = File.OpenRead(cardMasterCsvGzPath))
        using (var gz = new GZipStream(fs, CompressionMode.Decompress))
        using (var sr = new StreamReader(gz))
        {
            while (sr.ReadLine() is { } line)
            {
                var f = BaseCardIdMap.SplitCsv(line);
                if (f.Count <= RarityCol)
                {
                    continue;
                }
                if (!int.TryParse(f[CardIdCol], out var id))
                {
                    continue;
                }
                if (!int.TryParse(f[CharTypeCol], out var charTypeValue) || !Enum.IsDefined(typeof(CardType), charTypeValue))
                {
                    continue; // CLASS (0), EVOLUTION (5) and others are not real cards
                }

                var cardType = (CardType)charTypeValue;
                if (!int.TryParse(f[CostCol], out var cost) || cost < 0)
                {
                    continue; // Some rows, like leader abilities, have a cost of -1 or -99
                }

                int.TryParse(f[RarityCol], out var rarity);
                int.TryParse(f[ClanCol], out var clan);

                int atk, life, evoAtk, evoLife;
                if (cardType == CardType.Follower)
                {
                    int.TryParse(f[AtkCol], out atk);
                    int.TryParse(f[LifeCol], out life);
                    int.TryParse(f[EvoAtkCol], out evoAtk);
                    int.TryParse(f[EvoLifeCol], out evoLife);
                }
                else
                {
                    atk = life = evoAtk = evoLife = -1;
                }

                tribes[id] = f[TribeNameCol]
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Where(t => t != NoTribeToken)
                    .Select(t => tribeNames?.GetValueOrDefault(t) ?? (t.StartsWith("TN_", StringComparison.Ordinal) ? t[3..] : t))
                    .ToArray();

                if (int.TryParse(f[CardSetIdCol], out var cardSetId))
                {
                    cardSetIds[id] = cardSetId;
                }
                if (int.TryParse(f.ElementAtOrDefault(BaseCardIdCol), out var baseCardId))
                {
                    baseCardIds[id] = baseCardId;
                }

                // filled in only for a card that borrows the picture of another
                var pictureId = int.TryParse(f.ElementAtOrDefault(ResourceCardIdCol), out var resource) && resource > 0 ? resource : id;

                var isResurgent = f.ElementAtOrDefault(IsResurgentCol) == "1";

                unevolved[id] = new CardStats(cost, atk, life, cardType, rarity, clan, pictureId, isResurgent);
                evolved[id] = new CardStats(cost, evoAtk, evoLife, cardType, rarity, clan, pictureId, isResurgent);
                types[id] = cardType;
            }
        }

        return (unevolved, evolved, types, tribes, cardSetIds, baseCardIds);
    }
}
