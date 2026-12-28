using System.IO;
using System.Linq;
using System.Text.Json;

namespace OpenVerse.Decker.Data;

public class TextLoader
{
    private const string CardNamePrefix = "CN_";
    private const string SkillDescPrefix = "SD_";

    // The evolved text is often only this filler, which is kept out of the search. Ita, Ger and Spa have none
    private static readonly IReadOnlyDictionary<string, string[]> EvolutionFillers = new Dictionary<string, string[]>
    {
        ["Jpn"] = ["進化前と同じ能力。", "進化前と同じ能力。（[u][ffcd45]ファンファーレ[-][/u] 能力を除く）"],
        ["Eng"] = ["(Same as the unevolved form.)", "(Same as the unevolved form, excluding [b]Fanfare[/b].)"],
        ["Chs"] = ["能力与进化前相同。", "能力与进化前相同。（[u][ffcd45]入场曲[-][/u]能力除外）"],
        ["Kor"] = ["진화 전과 동일.", "진화 전과 동일. ([u][ffcd45]출격[-][/u] 능력 제외)"],
        ["Cht"] = ["與進化前能力相同。", "與進化前能力相同。（[u][ffcd45]入場曲[-][/u] 能力除外）"],
        ["Fre"] = ["(Agit de la même façon qu'avant l'évolution.)", "Agit de la même façon qu'avant l'évolution (hormis la [b]Fanfare[/b])."],
    };

    private static readonly IReadOnlyDictionary<string, (string Unevolved, string Evolved)> EvolutionHeaders =
        new Dictionary<string, (string, string)>
        {
            ["Jpn"] = ("進化前", "進化後"),
            ["Chs"] = ("进化前", "进化后"),
            ["Cht"] = ("進化前", "進化後"),
            ["Kor"] = ("진화 전", "진화 후"),
            ["Fre"] = ("Avant l'évolution", "Après l'évolution"),
        };

    private static (string Unevolved, string Evolved) HeadersFor(string lang) =>
        EvolutionHeaders.TryGetValue(lang, out var headers) ? headers : ("Unevolved", "Evolved");

    public string Lang { get; }

    public IReadOnlyDictionary<int, string> Id2Name { get; }

    public IReadOnlyDictionary<string, int> RawName2Id { get; }

    public IReadOnlyDictionary<int, string> Id2Desc { get; }

    public IReadOnlyDictionary<int, string> Id2RawFullDesc { get; }

    public IReadOnlyDictionary<int, string> Id2DisplayName { get; }

    public IReadOnlyList<string> Keywords { get; }

    // lowercase, so the search can use Ordinal. OrdinalIgnoreCase is much slower on this much text
    public IReadOnlyDictionary<int, string> Id2SearchText { get; }

    // Keywords have the same markup as card names. This minimum drops rare links that are neither, like コキュートスカード
    private const int MinKeywordOccurrences = 5;

    // English marks up the cost like a keyword, "[b]Enhance[/b] [b](8)[/b]", so each cost would become a keyword of its own
    private static bool IsAbilityCost(string target) =>
        target.StartsWith('(') && target.EndsWith(')');

    private static string[] ExtractKeywords(IEnumerable<string> rawDescriptions, IEnumerable<string> cardNames)
    {
        var names = cardNames.ToHashSet();
        var counts = new Dictionary<string, int>();
        foreach (var raw in rawDescriptions)
        {
            foreach (var target in CardTextMarkup.ExtractHyperlinkTargets(raw))
            {
                // Length 1 is a ":" or "s" that the English [b] markup leaves behind
                if (target.Length > 1 && !IsAbilityCost(target) && !names.Contains(target))
                {
                    counts[target] = counts.GetValueOrDefault(target) + 1;
                }
            }
        }
        return counts
            .Where(pair => pair.Value >= MinKeywordOccurrences)
            .OrderByDescending(pair => pair.Value)
            .Select(pair => pair.Key)
            .ToArray();
    }

    public TextLoader(string cardNameTextJsonPath, string skillDescTextJsonPath, string lang, string? cardMasterCsvGzPath = null,
        IReadOnlyDictionary<string, string>? tribeNames = null)
    {
        if (!File.Exists(cardNameTextJsonPath))
        {
            throw new FileNotFoundException("master_cardnametext.json not found", cardNameTextJsonPath);
        }
        if (!File.Exists(skillDescTextJsonPath))
        {
            throw new FileNotFoundException("master_skilldesctext.json not found", skillDescTextJsonPath);
        }

        using var cardNameDoc = JsonDocument.Parse(File.ReadAllText(cardNameTextJsonPath));
        using var skillDescDoc = JsonDocument.Parse(File.ReadAllText(skillDescTextJsonPath));

        var cardNameRoot = cardNameDoc.RootElement.EnumerateObject().First().Value;
        var skillDescRoot = skillDescDoc.RootElement.EnumerateObject().First().Value;

        if (!cardNameRoot.TryGetProperty(lang, out var cardNameLangObj))
        {
            throw new InvalidOperationException(
                $"language key '{lang}' not found in {Path.GetFileName(cardNameTextJsonPath)}");
        }
        if (!skillDescRoot.TryGetProperty(lang, out var skillDescLangObj))
        {
            throw new InvalidOperationException(
                $"language key '{lang}' not found in {Path.GetFileName(skillDescTextJsonPath)}");
        }

        Lang = lang;

        // longest first, because the short filler can be the start of the long one
        var evolutionFillers = (EvolutionFillers.TryGetValue(lang, out var fillers) ? fillers : [])
            .OrderByDescending(f => f.Length)
            .ToArray();

        var id2Name = new Dictionary<int, string>();
        var rawName2Id = new Dictionary<string, int>();
        foreach (var prop in cardNameLangObj.EnumerateObject())
        {
            if (!prop.Name.StartsWith(CardNamePrefix, StringComparison.Ordinal))
            {
                continue;
            }
            if (!int.TryParse(prop.Name.AsSpan(CardNamePrefix.Length), out var cardId))
            {
                continue;
            }

            var name = prop.Value.GetString() ?? string.Empty;
            id2Name[cardId] = name;
            // Different cards can share a name, the last one wins
            rawName2Id[CardTextMarkup.StripNotation(name)] = cardId;
        }

        // "<cardId>" for a card with one state, "<cardId>_01" and "<cardId>_02" for unevolved and evolved
        var baseDescByCard = new Dictionary<int, string>();
        var evoDescByCard = new Dictionary<int, string>();
        foreach (var prop in skillDescLangObj.EnumerateObject())
        {
            if (!prop.Name.StartsWith(SkillDescPrefix, StringComparison.Ordinal))
            {
                continue;
            }
            var key = prop.Name[SkillDescPrefix.Length..];
            var text = CardTextMarkup.FillIn(prop.Value.GetString() ?? string.Empty);

            var underscoreIdx = key.IndexOf('_');
            var idPart = underscoreIdx >= 0 ? key[..underscoreIdx] : key;
            if (!int.TryParse(idPart, out var cardId))
            {
                continue;
            }

            var slot = underscoreIdx >= 0 ? key[(underscoreIdx + 1)..] : null;
            if (slot == "02")
            {
                evoDescByCard[cardId] = text;
            }
            else
            {
                baseDescByCard[cardId] = text;
            }
        }

        var id2Stats = new Dictionary<int, CardStats>();
        var id2EvolvedStats = new Dictionary<int, CardStats>();
        var id2Tribes = new Dictionary<int, IReadOnlyList<string>>();
        if (cardMasterCsvGzPath is not null)
        {
            (id2Stats, id2EvolvedStats, id2Tribes) = StatsLoader.LoadStatsAndTribes(cardMasterCsvGzPath, tribeNames);
        }

        string StatsTextOf(int cardId)
        {
            if (!id2Stats.TryGetValue(cardId, out var s))
            {
                return string.Empty;
            }
            var kind = s.CardType.Kind();
            return s.Power == -1 ? $"{kind} {s.Cost}" : $"{kind} {s.Cost} {s.Power}/{s.Life}";
        }

        string TribeTextOf(int cardId) =>
            id2Tribes.TryGetValue(cardId, out var t) ? string.Join(' ', t) : string.Empty;

        string FactsOf(int cardId) => $"{StatsTextOf(cardId)} {TribeTextOf(cardId)}".Trim();

        var evolutionHeaders = HeadersFor(lang);
        (string, string) HeadersOf(int cardId)
        {
            string With(string header, Dictionary<int, CardStats> stats) =>
                stats.TryGetValue(cardId, out var s) && s.Power != -1 ? $"{header}  {s.Power}/{s.Life}" : header;
            return (With(evolutionHeaders.Unevolved, id2Stats), With(evolutionHeaders.Evolved, id2EvolvedStats));
        }

        var id2Desc = new Dictionary<int, string>();
        foreach (var (cardId, baseDesc) in baseDescByCard)
        {
            id2Desc[cardId] = CardTextComposer.BuildDesc(baseDesc, evoDescByCard.GetValueOrDefault(cardId), HeadersOf(cardId));
        }
        foreach (var (cardId, evoDesc) in evoDescByCard)
        {
            if (!id2Desc.ContainsKey(cardId))
            {
                id2Desc[cardId] = CardTextComposer.BuildDesc(null, evoDesc, HeadersOf(cardId));
            }
        }

        Id2Name = id2Name;
        RawName2Id = rawName2Id;
        Id2Desc = id2Desc;

        // Some texts go on after the filler, for example with a "treated as X" note
        string StripEvolutionFiller(string text)
        {
            var trimmed = text.Trim();
            foreach (var filler in evolutionFillers)
            {
                if (trimmed.StartsWith(filler, StringComparison.Ordinal))
                {
                    return trimmed[filler.Length..].Trim();
                }
            }
            return trimmed;
        }

        string RawDescOf(int id) =>
            string.Join(' ', new[] { baseDescByCard.GetValueOrDefault(id), evoDescByCard.GetValueOrDefault(id) }
                .OfType<string>()
                .Select(StripEvolutionFiller)
                .Where(d => d.Length > 0));

        (string Name, string Desc)? ResolveCardRaw(string rawName) =>
            rawName2Id.TryGetValue(rawName, out var refId) && id2Name.TryGetValue(refId, out var refName)
                ? (refName, $"{RawDescOf(refId)} {FactsOf(refId)}".Trim())
                : null;

        var id2RawFullDesc = new Dictionary<int, string>();
        foreach (var (cardId, name) in id2Name)
        {
            var full = CardTextComposer.BuildRawFullDesc(name, RawDescOf(cardId), ResolveCardRaw);
            var ownFacts = FactsOf(cardId);
            id2RawFullDesc[cardId] = ownFacts.Length == 0 ? full : $"{full} {ownFacts}";
        }

        Id2RawFullDesc = id2RawFullDesc;

        Id2DisplayName = id2Name.ToDictionary(
            pair => pair.Key,
            pair => CardTextMarkup.StripNotation(pair.Value));
        Id2SearchText = id2Name.ToDictionary(
            pair => pair.Key,
            pair => $"{pair.Value} {id2RawFullDesc.GetValueOrDefault(pair.Key, string.Empty)}".ToLowerInvariant());

        Keywords = ExtractKeywords(baseDescByCard.Values.Concat(evoDescByCard.Values), rawName2Id.Keys);
    }
}
