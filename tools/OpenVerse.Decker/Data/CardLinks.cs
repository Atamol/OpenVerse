using System.Text.RegularExpressions;

namespace OpenVerse.Decker.Data;

public sealed record CardLink(string Title, string Text, IReadOnlyList<int> CardIds);

// Follows the client's own keyword window (BattleKeywordInfoListMgr)
public sealed class CardLinks
{
    private const string TitleKey = "Battle_keyword_Title_", TextKey = "Battle_keyword_";

    // The explanation of a token is just "[card]900111010[/card]"
    private static readonly Regex CardTag = new(@"\[card\](\d+)\[/card\]", RegexOptions.Compiled);

    private readonly TextLoader _cards;
    private readonly Dictionary<string, (string Title, string Text)> _keywords = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _baseForms = [];

    public CardLinks(TextLoader cards, string keywordsJson, string baseFormsJson)
    {
        _cards = cards;

        var table = LanguageTable.Read(keywordsJson, cards.Lang);
        foreach (var (key, title) in table)
        {
            if (key.StartsWith(TitleKey, StringComparison.Ordinal) && table.TryGetValue(TextKey + key[TitleKey.Length..], out var text))
            {
                // Titles repeat, and the client keeps the first
                _keywords.TryAdd(title, (title, text));
            }
        }

        foreach (var (_, forms) in LanguageTable.Read(baseFormsJson, cards.Lang))
        {
            if (forms.Split(',') is [var form, var baseForm])
            {
                _baseForms[form] = baseForm;
            }
        }
    }

    // The texts also mark up endings like "ed" and plurals of card names, which the client explains nowhere
    public bool IsAbility(string word) => _keywords.Count == 0 || Find(word) is { CardIds.Count: 0 };

    // null for plain words, which the English texts mark up like links
    public CardLink? Find(string link)
    {
        if (_keywords.TryGetValue(_baseForms.GetValueOrDefault(link, link), out var keyword))
        {
            var cardIds = CardTag.Matches(keyword.Text).Select(tag => int.Parse(tag.Groups[1].Value)).Distinct().ToArray();
            return new(keyword.Title, cardIds.Length > 0 ? "" : keyword.Text, cardIds);
        }
        return _cards.RawName2Id.TryGetValue(link, out var cardId) ? new(link, "", [cardId]) : null;
    }
}
