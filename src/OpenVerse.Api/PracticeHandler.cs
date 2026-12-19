namespace OpenVerse.Api;

// The AI and its decks live in the client, which picks them by ai_deck_level and ai_logic_level
public sealed class PracticeHandler
{
    readonly string _rosterJson;
    readonly DeckHandler _deck;

    public PracticeHandler(string rosterJson, DeckHandler deck)
    {
        _rosterJson = rosterJson;
        _deck = deck;
    }

    public static bool CanHandle(string path) => path.Contains("practice/");

    public string Handle(string path, string userKey)
    {
        if (path.Contains("practice/info")) return _rosterJson;
        if (path.Contains("practice/deck_list")) return _deck.PracticeDeckList(userKey);
        if (path.Contains("practice/start")) return "{}";
        if (path.Contains("practice/finish"))
            return """{"get_class_experience":0,"class_experience":0,"class_level":1,"achieved_info":{},"reward_list":[]}""";
        return "{}";
    }
}
