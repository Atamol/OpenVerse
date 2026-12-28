using System.Globalization;

namespace OpenVerse.Launcher;

static class Text
{
    static readonly bool Japanese = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ja";

    public static string L(string ja, string en) => Japanese ? ja : en;
}
