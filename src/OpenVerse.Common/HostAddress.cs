namespace OpenVerse.Common;

public static class HostAddress
{
    public const int DefaultPort = 3001;

    public static string? Read(string text)
    {
        var a = text.Trim();
        foreach (var scheme in new[] { "http://", "https://" })
            if (a.StartsWith(scheme, StringComparison.OrdinalIgnoreCase)) a = a[scheme.Length..];
        a = a.TrimEnd('/');
        if (a.Length == 0 || a.Any(c => char.IsWhiteSpace(c) || c is '/' or '#')) return null;
        return a.Contains(':') ? a : $"{a}:{DefaultPort}";
    }
}
