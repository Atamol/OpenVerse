using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using OpenVerse.Common;
using OpenVerse.Decker.Data;

namespace OpenVerse.Decker.Internal;

public sealed class InternalDeckBuilder
{
    private readonly DeckStore _store = new(DeckStore.DefaultPath);
    private readonly string _userKey;

    public static readonly IReadOnlyList<int> ValidClanIds = [1, 2, 3, 4, 5, 6, 7, 8];

    public static string BundleDirectory { get; } = Path.Combine(GameInstall.ClientData(), "a");

    public IReadOnlyList<string> Languages { get; }

    public TextLoader Text { get; }
    public StatsLoader Stats { get; }

    public CardLinks Links { get; }
    public LeaderSkins Leaders { get; }

    public CardFilterLoader Filters { get; } = new();

    public CardVersions Versions { get; } = new();

    public CardOrder Order { get; }

    public IReadOnlyList<IntroSeries> IntroDecks { get; } = IntroSeries.Load();

    public IReadOnlyList<string> Keywords { get; }

    public CardSetNames CardSets { get; }

    public FilterEngine FilterEngine { get; }

    // static, so the cache and the single decode thread survive a change of language
    public static CardArtworkLoader Artwork { get; } = new(BundleDirectory);

    private static readonly Task<CardParts> Parts = Task.Run(() => new CardParts(BundleDirectory, GameInstall.Find() ?? Layout.Client));

    public static CardParts CardParts => Parts.Result;

    private readonly Dictionary<int, int> _baseCardIds;

    public InternalDeckBuilder(string language, IReadOnlyList<string> languages, string userKey)
    {
        Languages = languages;
        var cardMaster = Path.Combine(Layout.CardMasterDir, Layout.CardMasterName);
        var tribeNames = LanguageTable.Read(GameTexts.TribeNames, language);
        Text = new TextLoader(GameTexts.CardNames, GameTexts.SkillDescs, language, cardMaster, tribeNames);
        Stats = new StatsLoader(cardMaster, Text.Id2Name.Keys, tribeNames);
        Links = new CardLinks(Text, GameTexts.Keywords, GameTexts.KeywordBaseForms);
        Keywords = Text.Keywords.Where(Links.IsAbility).ToArray();
        Leaders = new LeaderSkins(GameTexts.Leaders, GameTexts.LeaderNames, language);
        CardSets = new CardSetNames(Stats.Id2CardSetId.Values);
        FilterEngine = CardFilterCatalog.Build(Text, Stats, Filters, CardSets, Stats.NormalOrder.Where(IsToken));
        // Tokens can be based on a card as well, but they are neither a version nor another art of it
        _baseCardIds = Stats.Id2BaseCardId.Where(card => !IsToken(card.Key)).ToDictionary();
        Order = new(Stats.NormalOrder, Versions, _baseCardIds);
        _userKey = userKey;
    }

    public bool IsToken(int cardId) =>
        Stats.Id2CardSetId.GetValueOrDefault(Versions.LatestOf(cardId)) == CardSetNames.TokenSetId;

    public CardVersion? VersionOf(int cardId) =>
        Versions.Find(cardId) ?? Versions.Find(_baseCardIds.GetValueOrDefault(cardId));

    public string NameOf(int cardId) => Text.Id2DisplayName.GetValueOrDefault(cardId, $"#{cardId}");

    public CardStats StatsOf(int cardId) => Stats.Id2UnevolvedStats.GetValueOrDefault(cardId, MissingStats.Value);

    public List<Deck> ListDecks() => _store.List(_userKey);

    public Deck NewDeck(int classId) => new()
    {
        ClassId = classId,
        Format = 2, // 1 = rotation, 2 = unlimited
    };

    public Deck Copy(Deck deck) => deck.Copy(Numbered(deck.DeckName));

    public Deck Copy(IntroDeck deck)
    {
        var copy = NewDeck(deck.Clan);
        copy.DeckName = ListDecks().Any(other => other.DeckName == deck.Name) ? Numbered(deck.Name) : deck.Name;
        copy.CardIdArray = deck.CardIds;
        // Resurgent cards can only be played in Rotation, and cards that have left it since then only in Unlimited
        if (deck.Format == 1)
        {
            var rotation = new Rotation(File.ReadAllText(Path.Combine(Layout.Program, "stubs", "load_index.json")));
            copy.Format = deck.CardIds.All(id => rotation.Allows(Stats.Id2CardSetId[id], Stats.Id2BaseCardId[id])) ? 1 : 2;
        }
        return copy;
    }

    private string Numbered(string name)
    {
        var taken = ListDecks().Select(other => other.DeckName).ToHashSet();
        name = Regex.Replace(name, @" \([0-9]+\)$", "");
        return name.Length == 0 ? name : Enumerable.Range(2, taken.Count + 1).Select(n => $"{name} ({n})").First(copy => !taken.Contains(copy));
    }

    public async Task<(Deck? Deck, string ProblemKey)> FromCode(string text, CancellationToken stop)
    {
        // A Japanese keyboard can leave full-width letters
        text = text.Normalize(NormalizationForm.FormKC).Trim();
        if (DeckUrl.Read(text) is not { } found)
        {
            if (!Regex.IsMatch(text, "^[0-9A-Za-z]{4,16}$"))
            {
                return (null, "CodeInvalid");
            }
            using var codes = DeckCodes.OfThisPc();
            var (entry, answered) = await codes.Find(text, stop);
            // The server takes any class, and a code made by hand can have one that doesn't exist
            if (entry is null || !ValidClanIds.Contains(entry.Clan))
            {
                return (null, answered ? "CodeUnknown" : "CodeHostSilent");
            }
            found = (entry.Clan, entry.CardIds);
        }

        var deck = NewDeck(found.Clan);
        // Nobody owns premium cards here. Their ids are the normal ones plus 1
        deck.CardIdArray = [.. found.CardIds.Select(id => id - id % 10)];
        return deck.CardIdArray.All(Stats.Id2UnevolvedStats.ContainsKey) ? (deck, "") : (null, "CodeUnknownCards");
    }

    public Deck? Find(Deck deck) => _store.Get(_userKey, deck.DeckNo);

    // The game may have saved the deck while it was open here, so the change goes on the stored one
    public Deck Save(Deck deck, Action<Deck> change)
    {
        // The store numbers a deck before it writes, so a failed save would make the original look saved
        var now = Find(deck) ?? deck.Copy(deck.DeckName);
        change(now);
        now.UserKey = _userKey;
        _store.Save(now);
        return now;
    }

    public void Delete(Deck deck) => _store.Delete(_userKey, deck.DeckNo);
}
