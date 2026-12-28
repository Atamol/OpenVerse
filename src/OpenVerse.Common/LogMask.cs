using System.Text.RegularExpressions;

namespace OpenVerse.Common;

// Players share their logs, and every request carries the Steam id and a login ticket
public static partial class LogMask
{
    [GeneratedRegex("""("(?:steam_id|steam_session_ticket)"\s*:\s*)("[^"]*"|\d+)""")]
    private static partial Regex Steam();

    public static string Request(string json) => Steam().Replace(json, "$1\"-\"");
}
