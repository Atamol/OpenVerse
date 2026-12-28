using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using OpenVerse.Common;
using OpenVerse.Decker.Data;
using OpenVerse.Decker.Internal;

namespace OpenVerse.Decker.View;

public sealed record IntroDeckEntry(IntroDeck Deck, Artwork Art)
{
    public string Kind => $"{I18n.Text($"Clan{Deck.Clan}")} / {I18n.Text(Deck.Format == 1 ? "FormatRotation" : "FormatUnlimited")}";
    public string Source => $"{Deck.PlayerName} / {Deck.Introduction}";
}

public partial class IntroDeckScreen : UserControl, INotifyPropertyChanged
{
    private readonly CoreWindow _core;
    private readonly InternalDeckBuilder _builder;

    public event PropertyChangedEventHandler? PropertyChanged;

    public double CardWidth
    {
        get => AppConfig.Instance.CardWidth;
        set
        {
            AppConfig.Instance.CardWidth = value;
            CardTextLayer.Close();
        }
    }

    public IntroDeckScreen(CoreWindow core, InternalDeckBuilder builder)
    {
        InitializeComponent();
        _core = core;
        _builder = builder;
        DataContext = this;

        CardTextLayer.Watch(builder, Cards);
        // The edit screen can have changed it meanwhile
        Loaded += (_, _) => PropertyChanged?.Invoke(this, new(nameof(CardWidth)));

        foreach (var classId in InternalDeckBuilder.ValidClanIds)
        {
            ClassPanel.Children.Add(MakeFilterButton(classId, ClassTiles.Make(classId), "FilterClass"));
        }
        FormatPanel.Children.Add(MakeFilterButton(1, I18n.Text("FormatRotation"), "FilterSegment"));
        FormatPanel.Children.Add(MakeFilterButton(2, I18n.Text("FormatUnlimited"), "FilterSegment"));

        PeriodBox.ItemsSource = builder.IntroDecks.Select(period => KeyValuePair.Create(period, NameOf(period))).ToArray();
        PeriodBox.SelectionChanged += (_, _) => ShowDecks();
        PeriodBox.SelectedIndex = 0;
    }

    private string NameOf(IntroSeries period)
    {
        var newestPack = period.Decks.SelectMany(deck => deck.CardIds)
            .Select(cardId => _builder.Stats.Id2CardSetId.GetValueOrDefault(cardId)).Where(CardSetNames.IsBasicOrStandard).Max();
        return $"{I18n.Text($"CardSet{newestPack}")} ({period.SeriesName})";
    }

    private ToggleButton MakeFilterButton(int value, object? content, string style)
    {
        var button = new ToggleButton { Content = content, Tag = value, Style = (Style)FindResource(style) };
        button.Click += (_, _) => ShowDecks();
        return button;
    }

    private void ShowDecks()
    {
        static HashSet<int> Picked(Panel panel) =>
            [.. panel.Children.OfType<ToggleButton>().Where(button => button.IsChecked == true).Select(button => (int)button.Tag)];

        ClassTiles.Light(ClassPanel);
        var (classes, formats) = (Picked(ClassPanel), Picked(FormatPanel));
        var period = ((KeyValuePair<IntroSeries, string>)PeriodBox.SelectedItem).Key;
        var entries = period.Decks
            .Where(deck => (classes.Count == 0 || classes.Contains(deck.Clan)) && (formats.Count == 0 || formats.Contains(deck.Format)))
            .OrderBy(deck => (deck.Format, deck.Clan))
            .Select(deck => new IntroDeckEntry(deck, Artwork.WideCard(_builder.StatsOf(deck.ThumbnailCardId).PictureId)))
            .ToList();

        var last = DeckList.SelectedItem;
        DeckList.ItemsSource = entries;
        DeckList.SelectedItem = entries.Contains(last) ? last : entries.FirstOrDefault();
        DeckList.ScrollIntoView(DeckList.SelectedItem);
        DeckPanel.Visibility = entries.Count > 0 ? Visibility.Visible : Visibility.Hidden;
        NoDecksText.Visibility = entries.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void DeckList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        CardTextLayer.Close();
        if (DeckList.SelectedItem is IntroDeckEntry { Deck.CardIds: var cardIds })
        {
            Graph.Show([.. cardIds.Select(_builder.StatsOf)]);
            Cards.ItemsSource = _builder.Order.Sort(cardIds).GroupBy(cardId => cardId)
                .Select(copies => new CardItem(copies.Key, _builder.NameOf(copies.Key), _builder.StatsOf(copies.Key), copies.Count())).ToArray();
        }
    }

    private void Classes_SizeChanged(object sender, SizeChangedEventArgs e) => ClassTiles.Fit(ClassPanel, e.NewSize.Width);

    private void HomeButton_Click(object sender, RoutedEventArgs e) => _core.ShowScreen(new DeckListScreen(_core, _builder));

    private void CopyButton_Click(object sender, RoutedEventArgs e) =>
        _core.ShowScreen(new DeckEditScreen(_core, _builder, _builder.Copy(((IntroDeckEntry)DeckList.SelectedItem).Deck)));

    public bool Shortcut(Key key)
    {
        if (key != Key.Escape || !CardTextLayer.IsOpen)
        {
            return false;
        }
        CardTextLayer.Close();
        return true;
    }
}
