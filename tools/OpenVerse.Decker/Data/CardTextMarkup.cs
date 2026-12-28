using System.Linq;
using System.Text.RegularExpressions;

namespace OpenVerse.Decker.Data;

public static class CardTextMarkup
{
    // Some texts have extra [-] or a number like [3] before the closing tags
    private static readonly Regex HyperlinkTag =
        new(@"\[u\]\[(?<color>ffcd45|524522)\](?<text>.*?)(?:\[-\]|\[\d+\])*\[-\]\[/u\]", RegexOptions.Compiled | RegexOptions.Singleline);

    private static readonly Regex BoldKeywordTag =
        new(@"\[b\](?<text>.*?)(?:\[-\]|\[\d+\])*\[/b\]", RegexOptions.Compiled | RegexOptions.Singleline);

    private static readonly Regex RubyTag =
        new(@"\[rub<(?<ruby>.*?)>\](?<text>.*?)\[/rub\]", RegexOptions.Compiled | RegexOptions.Singleline);

    private static readonly Regex ColorTag =
        new(@"\[(?<color>[0-9a-fA-F]{6}(?:[0-9a-fA-F]{2})?)\](?<text>.*?)\[-\]", RegexOptions.Compiled | RegexOptions.Singleline);

    private static readonly Regex UnderlineTag =
        new(@"\[u\](?<text>.*?)\[/u\]", RegexOptions.Compiled | RegexOptions.Singleline);

    private static readonly Regex ItalicTag =
        new(@"\[i\](?<text>.*?)\[/i\]", RegexOptions.Compiled | RegexOptions.Singleline);

    // Segmentize cuts between a tag and its partner when an underline holds a link, and some texts lack the partner
    private static readonly Regex LoneTag =
        new(@"\[/?[bui]\]|\[-\]|\[[0-9a-fA-F]{6}(?:[0-9a-fA-F]{2})?\]", RegexOptions.Compiled);

    // The client fills in "<<value>>" and "<<condition?if true?if not>>" in a match. "{<<value>>@card@cards}" also picks the word
    private static readonly Regex ValueMacro =
        new(@"\{<<(?<value>[^?]*?)>>(?:@(?<one>[^@{}]+)@(?<more>[^@{}]+))?\}|<<(?<value>[^?]*?)>>", RegexOptions.Compiled);

    private static readonly Regex ConditionMacro =
        new(@"<<(?<inMatch>\$?)[^?]*\?(?<yes>[^?]*)\?(?<no>[^?]*?)>>", RegexOptions.Compiled);

    // The color marks a value that has changed in a match, so it has to go from the starting values
    private static readonly Regex ColoredValue =
        new(@"\[[0-9a-fA-F]{6}\](?<text>[^\[]*<<[^?\[]*?>>[^\[]*)\[-\]", RegexOptions.Compiled);

    // the text as the client shows it outside of a match
    public static string FillIn(string text)
    {
        // "{<<value>>}" loses its braces only where another value picks a word
        var picksWord = text.Contains(">>@");
        text = ValueMacro.Replace(ColoredValue.Replace(text, "${text}"), macro =>
        {
            var value = StartValue(macro.Groups["value"].Value);
            return macro.Groups["one"].Success ? $"{value} {macro.Groups[value == 1 ? "one" : "more"].Value}"
                : macro.Value[0] == '{' && !picksWord ? $"{{{value}}}"
                : $"{value}";
        });
        // Conditions with a "$" only hold in a match. The others ask whether a value is still the one it started with
        return ConditionMacro.Replace(text, macro => macro.Groups[macro.Groups["inMatch"].Length > 0 ? "no" : "yes"].Value);
    }

    private static int StartValue(string expression) => expression switch
    {
        _ when expression.Contains("super_skybound_art_count") => 15,
        _ when expression.Contains("skybound_art_count") || expression.Contains("union_burst_count") => 10,
        // "CHARGE_COUNT+3", or a count without anything added
        _ => int.TryParse(expression[(expression.IndexOf('+') + 1)..], out var added) ? added : 0,
    };

    // HyperlinkTag has to come before ColorTag, which would take only the color half of a link
    private static readonly Regex[] StripOrder =
    [
        RubyTag, HyperlinkTag, BoldKeywordTag, ColorTag, UnderlineTag, ItalicTag,
    ];

    // Numbers in brackets stay, since they are part of names like "収穫祭[1]"
    public static string StripNotation(string text)
    {
        var result = text;
        string previous;
        do
        {
            previous = result;
            foreach (var pattern in StripOrder)
            {
                result = pattern.Replace(result, "${text}");
            }
        } while (result != previous);

        return LoneTag.Replace(result, "");
    }

    public static IReadOnlyList<string> ExtractHyperlinkTargets(string rawText)
    {
        var targets = new List<string>();
        foreach (Match match in HyperlinkTag.Matches(rawText))
        {
            targets.Add(StripNotation(match.Groups["text"].Value));
        }
        foreach (Match match in BoldKeywordTag.Matches(rawText))
        {
            targets.Add(StripNotation(match.Groups["text"].Value));
        }
        return targets;
    }

    public readonly record struct TextSegment(string Text, bool IsHyperlink, bool IsBold, string? ColorHex);

    public static IReadOnlyList<TextSegment> Segmentize(string rawText)
    {
        var text = rawText;

        // ColorTag also matches the color inside a link, so only the outermost match is kept
        var candidates = HyperlinkTag.Matches(text).Cast<Match>().Select(m => (Match: m, IsHyperlink: true, IsBold: false))
            .Concat(ColorTag.Matches(text).Cast<Match>().Select(m => (Match: m, IsHyperlink: false, IsBold: false)))
            .Concat(BoldKeywordTag.Matches(text).Cast<Match>().Select(m => (Match: m, IsHyperlink: true, IsBold: true)))
            .OrderBy(x => x.Match.Index)
            .ThenByDescending(x => x.Match.Length)
            .ToList();

        var kept = new List<(Match Match, bool IsHyperlink, bool IsBold)>();
        foreach (var c in candidates)
        {
            if (kept.Any(k => c.Match.Index >= k.Match.Index && c.Match.Index + c.Match.Length <= k.Match.Index + k.Match.Length))
            {
                continue;
            }
            kept.Add(c);
        }
        kept = [.. kept.OrderBy(c => c.Match.Index)];

        var segments = new List<TextSegment>();
        var cursor = 0;
        foreach (var (m, isHyperlink, isBold) in kept)
        {
            if (m.Index > cursor)
            {
                segments.Add(new TextSegment(StripNotation(text[cursor..m.Index]), false, false, null));
            }

            var colorGroup = m.Groups["color"];
            segments.Add(new TextSegment(
                StripNotation(m.Groups["text"].Value), isHyperlink, isBold, colorGroup.Success ? colorGroup.Value : null));
            cursor = m.Index + m.Length;
        }
        if (cursor < text.Length)
        {
            segments.Add(new TextSegment(StripNotation(text[cursor..]), false, false, null));
        }

        return segments;
    }
}
