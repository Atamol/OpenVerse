using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenVerse.Common;
using OpenVerse.Decker.Data;
using OpenVerse.Decker.Internal;

namespace OpenVerse.Decker.View;

public sealed class DeckListEntry(string deckName, Deck? deck)
{
    public string DeckName { get; } = deckName;
    public Deck? Deck { get; } = deck;
    public bool IsAddButton => Deck is null;

    public string? ClassName => I18n.Text($"Clan{Deck?.ClassId}");
    public string CountText => I18n.Format("CardCount", $"{Deck?.CardIdArray.Length}");

    public bool IsPlayable => Deck?.CardIdArray.Length == 40;

    // 0 is the leader the class starts with, whose number is the one of the class
    public Artwork? Art => Deck is { } deck ? Artwork.Deck(deck.LeaderSkinId > 0 ? deck.LeaderSkinId : deck.ClassId) : null;
}

public partial class DeckListScreen : UserControl
{
    private const double ClickPositionTolerance = 10;

    private static readonly IReadOnlyDictionary<string, string> CardLanguageNames = new Dictionary<string, string>
    {
        ["Jpn"] = "日本語",
        ["Eng"] = "English",
        ["Chs"] = "简体中文",
        ["Cht"] = "繁體中文",
        ["Kor"] = "한국어",
        ["Fre"] = "Français",
        ["Ita"] = "Italiano",
        ["Ger"] = "Deutsch",
        ["Spa"] = "Español",
    };

    private readonly CoreWindow _core;
    private readonly InternalDeckBuilder _builder;

    private DeckListEntry? _pressedEntry;
    private Border? _pressedRow;
    private Point _pressPoint;

    public ObservableCollection<DeckListEntry> Decks { get; } = [];

    public DeckListScreen(CoreWindow core, InternalDeckBuilder builder)
    {
        InitializeComponent();
        _core = core;
        _builder = builder;
        DataContext = this;

        LanguageBox.ItemsSource = I18n.Languages;
        LanguageBox.SelectedValue = I18n.Language;
        LanguageBox.SelectionChanged += (_, _) =>
        {
            AppConfig.Instance.Language = (string)LanguageBox.SelectedValue;
            I18n.Apply();
            Reload();
        };

        CardLanguageBox.ItemsSource = builder.Languages.ToDictionary(lang => lang, lang => CardLanguageNames.GetValueOrDefault(lang, lang));
        CardLanguageBox.SelectedValue = builder.Text.Lang;
        CardLanguageBox.SelectionChanged += (_, _) =>
        {
            AppConfig.Instance.CardLanguage = (string)CardLanguageBox.SelectedValue;
            Reload();
        };

        DarkThemeBox.IsChecked = Theme.IsDark;
        IntroDecksButton.Visibility = builder.IntroDecks.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        RefreshDecks();

        Loaded += (_, _) => _core.Activated += Core_Activated;
        Unloaded += (_, _) => _core.Activated -= Core_Activated;
    }

    private void Core_Activated(object? sender, EventArgs e)
    {
        var shown = Decks.Where(entry => entry.Deck is not null).Select(entry => (entry.Deck!.DeckNo, entry.Deck.Revision));
        // New rows would swallow the click that brought the window up
        if (!shown.SequenceEqual(_builder.ListDecks().Select(deck => (deck.DeckNo, deck.Revision))))
        {
            RefreshDecks();
        }
    }

    private void Reload()
    {
        AppConfig.Instance.Save();
        _core.ShowScreen(new StartScreen(_core));
    }

    private void DarkThemeBox_Click(object sender, RoutedEventArgs e)
    {
        AppConfig.Instance.Dark = DarkThemeBox.IsChecked;
        AppConfig.Instance.Save();
        Theme.Apply();
    }

    private void IntroDecksButton_Click(object sender, RoutedEventArgs e) => _core.ShowIntroDecks(_builder);

    private void RefreshDecks()
    {
        Decks.Clear();
        Decks.Add(new DeckListEntry(I18n.Text("DeckListAddButton"), null));
        foreach (var deck in _builder.ListDecks())
        {
            Decks.Add(new DeckListEntry(deck.DeckName.Length > 0 ? deck.DeckName : I18n.Text("DeckListNoName"), deck));
        }
    }

    private void OpenEntry(DeckListEntry entry) => Open(entry.IsAddButton ? _builder.NewDeck(classId: 1) : _builder.Find(entry.Deck!));

    private void Open(Deck? deck)
    {
        if (deck is null)
        {
            RefreshDecks();
            return;
        }
        _core.ShowScreen(new DeckEditScreen(_core, _builder, deck));
    }

    private void Row_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Border { DataContext: DeckListEntry entry } row)
        {
            return;
        }
        HandlePress(entry, row, e.GetPosition(row));
    }

    private void HandlePress(DeckListEntry entry, Border row, Point pressPoint)
    {
        _pressedEntry = entry;
        _pressedRow = row;
        _pressPoint = pressPoint;
        row.CaptureMouse();
    }

    private void Row_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_pressedRow is not { } row)
        {
            return;
        }
        HandleRelease(e.GetPosition(row));
    }

    private void HandleRelease(Point releasePoint)
    {
        if (_pressedRow is not { } row || _pressedEntry is not { } entry)
        {
            return;
        }

        row.ReleaseMouseCapture();

        var delta = releasePoint - _pressPoint;
        if (Math.Abs(delta.X) <= ClickPositionTolerance && Math.Abs(delta.Y) <= ClickPositionTolerance)
        {
            OpenEntry(entry);
        }

        _pressedRow = null;
        _pressedEntry = null;
    }

    private void EditButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DeckListEntry entry })
        {
            OpenEntry(entry);
        }
    }

    private void CopyButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DeckListEntry { Deck: { } deck } })
        {
            Open(_builder.Find(deck) is { } now ? _builder.Copy(now) : null);
        }
    }

    private void FromCodeButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new CodeInputDialog(_builder);
        dialog.Cancelled += _core.HideFocused;
        dialog.Found += deck =>
        {
            _core.HideFocused();
            Open(deck);
        };
        _core.ShowFocused(dialog);
    }

    private void DeleteButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: DeckListEntry entry } || entry.Deck is not { } deck)
        {
            return;
        }

        void Delete()
        {
            _builder.Delete(deck);
            RefreshDecks();
            _core.HideFocused();
        }
        var dialog = new ConfirmDialog(I18n.Format("DeckDeleteConfirmMessage", entry.DeckName), [("DeleteButton", Delete)]);
        dialog.Cancelled += _core.HideFocused;
        _core.ShowFocused(dialog);
    }
}
