using System.Reflection;
using System.Text.Json;

namespace OpenVerse.Decker.Data;

public sealed class CardFilterLoader
{
    private const string UnlimitedResourceName = "OpenVerse.Decker.Resources.unlimited_cards.json";
    private const string ResurgentResourceName = "OpenVerse.Decker.Resources.resurgent_cards.json";

    // every card of card_master_full.csv except tokens and Resurgent ones, which matches the client's Unlimited pool
    public IReadOnlySet<int> UnlimitedCardIds { get; }

    // every card of card_master_full.csv with 1 in column 76 (IsResurgentCard), except tokens
    public IReadOnlySet<int> Resurgent { get; }

    public CardFilterLoader()
    {
        var resurgent = LoadIdSet(ResurgentResourceName);
        var unlimited = LoadIdSet(UnlimitedResourceName);
        unlimited.ExceptWith(resurgent);

        UnlimitedCardIds = unlimited;
        Resurgent = resurgent;
    }

    private static HashSet<int> LoadIdSet(string resourceName)
    {
        var assembly = Assembly.GetExecutingAssembly();
        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"embedded resource '{resourceName}' not found in {assembly.FullName}");

        var ids = JsonSerializer.Deserialize<int[]>(stream) ?? [];
        return [.. ids];
    }
}
