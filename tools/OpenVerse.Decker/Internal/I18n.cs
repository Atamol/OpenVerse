using System.Globalization;
using System.Windows;

namespace OpenVerse.Decker.Internal;

public static class I18n
{
    public static readonly IReadOnlyDictionary<string, string> Languages = new Dictionary<string, string>
    {
        ["en-us"] = "English",
        ["ja-jp"] = "日本語",
    };

    public static string Language =>
        Languages.ContainsKey(AppConfig.Instance.Language) ? AppConfig.Instance.Language
        : CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ja" ? "ja-jp"
        : "en-us";

    private static ResourceDictionary? _strings;

    public static void Apply()
    {
        // App.xaml keeps the English strings, for what a language lacks
        var all = Application.Current.Resources.MergedDictionaries;
        all.Remove(_strings);
        _strings = new() { Source = new Uri($"Resources/StringResource.{Language}.xaml", UriKind.Relative) };
        all.Add(_strings);
    }

    public static string Text(string key) => (string)Application.Current.Resources[key];

    public static string CardLanguage => Text("CardLanguage");

    public static string Format(string key, string value) => Text(key).Replace("*", value);
}
