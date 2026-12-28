using System.Text.Json;

namespace OpenVerse.Common;

// Format 1 is rotation, 2 unlimited
public sealed record IntroDeck(string Name, int Clan, int Format, int[] CardIds, int ThumbnailCardId, string PlayerName, string Introduction);

public sealed record IntroSeries(int SeriesId, string SeriesName, List<IntroDeck> Decks, int DisplayFormat = 2, int IsTsRotation = 0)
{
    static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    public static List<IntroSeries> Load()
    {
        var path = Path.Combine(Layout.Program, "data", "deck_intro.json");
        return File.Exists(path) ? Read(File.ReadAllText(path)) : [];
    }

    public static List<IntroSeries> Read(string json) => JsonSerializer.Deserialize<List<IntroSeries>>(json, Json)!;
}
