using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using OpenVerse.Common;
using OpenVerse.Decker.Data;
using OpenVerse.Decker.Internal;

namespace OpenVerse.Decker.View;

public partial class StartScreen : UserControl
{
    public StartScreen(CoreWindow core)
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            try
            {
                var (builder, missing) = await Task.Run(Load);
                if (builder is not null)
                {
                    // The same Chinese character is drawn differently in each of these languages
                    core.Language = XmlLanguage.GetLanguage(builder.Text.Lang switch
                    {
                        "Chs" => "zh-CN",
                        "Cht" => "zh-TW",
                        "Kor" => "ko-KR",
                        _ => "en-US",
                    });
                    Application.Current.Resources["CardNameFont"] = CardNameFont(builder.Text.Lang) ?? core.FontFamily;
                    core.ShowScreen(new DeckListScreen(core, builder));
                }
                else
                {
                    Message.Text = I18n.Text(missing);
                }
            }
            catch (Exception e)
            {
                App.LogError(e);
                Message.Text = I18n.Format("StartFailed", e.Message);
            }
        };
    }

    // the client's own font, without Korean letters and without some of the Chinese ones
    private static FontFamily? CardNameFont(string language)
    {
        var file = Path.Combine(GameInstall.ClientData(), "f", "A-OTF-KaiminTuStd-Bold.otf");
        return File.Exists(file) && language is not ("Kor" or "Chs" or "Cht") ? Fonts.GetFontFamilies(file).FirstOrDefault() : null;
    }

    private static (InternalDeckBuilder? Builder, string Missing) Load()
    {
        if (PlayerId.Read() is not { } player)
        {
            return (null, "StartNoPlayer");
        }

        var languages = GameTexts.Prepare(InternalDeckBuilder.BundleDirectory);
        if (languages.Length == 0 || GameData.CardMaster(GameInstall.ClientData(), Layout.Data, _ => { }) is null)
        {
            return (null, "StartNoCards");
        }

        var language = new[] { AppConfig.Instance.CardLanguage, I18n.CardLanguage }.FirstOrDefault(languages.Contains) ?? languages[0];
        return (new InternalDeckBuilder(language, languages, player), "");
    }
}
