using System.Text;

namespace OpenVerse.Decker.Data;

public static class CardTextComposer
{
    public static string BuildDesc(string? baseDesc, string? evoDesc, (string Unevolved, string Evolved) headers)
    {
        if (evoDesc is null)
        {
            return baseDesc ?? string.Empty;
        }
        if (baseDesc is null)
        {
            return $"{headers.Evolved}\n\n{evoDesc}";
        }
        return $"{headers.Unevolved}\n\n{baseDesc}\n---\n{headers.Evolved}\n\n{evoDesc}";
    }

    // TODO: add the effect texts through resolveEffect
    public static string BuildRawFullDesc(
        string ownRawName,
        string ownRawDesc,
        Func<string, (string Name, string Desc)?> resolveCard,
        Func<string, (string Name, string Desc)?>? resolveEffect = null)
    {
        var sb = new StringBuilder();
        var visited = new HashSet<string> { CardTextMarkup.StripNotation(ownRawName) };
        sb.Append(CardTextMarkup.StripNotation(ownRawName));
        sb.Append(' ');
        sb.Append(CardTextMarkup.StripNotation(ownRawDesc));
        AppendReferencesFlat(ownRawDesc, sb, visited, resolveCard, resolveEffect);
        return sb.ToString();
    }

    private static void AppendReferencesFlat(
        string rawDesc,
        StringBuilder sb,
        HashSet<string> visited,
        Func<string, (string Name, string Desc)?> resolveCard,
        Func<string, (string Name, string Desc)?>? resolveEffect)
    {
        foreach (var target in CardTextMarkup.ExtractHyperlinkTargets(rawDesc))
        {
            if (!visited.Add(target))
            {
                continue;
            }

            var resolved = resolveCard(target) ?? resolveEffect?.Invoke(target);
            if (resolved is not { } entry)
            {
                continue;
            }

            sb.Append(' ').Append(CardTextMarkup.StripNotation(entry.Name));
            sb.Append(' ').Append(CardTextMarkup.StripNotation(entry.Desc));
            AppendReferencesFlat(entry.Desc, sb, visited, resolveCard, resolveEffect);
        }
    }
}
