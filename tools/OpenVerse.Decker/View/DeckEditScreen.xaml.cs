using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using OpenVerse.Common;
using OpenVerse.Decker.Data;
using OpenVerse.Decker.Internal;

namespace OpenVerse.Decker.View;

public partial class DeckEditScreen : UserControl, INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private const double HorizontalDragToleranceDegrees = 30;

    private const int RandomLeader = -1;

    private sealed record DeckState(string Name, int ClassId, int LeaderId, string Cards);

    private readonly CoreWindow _core;
    private readonly InternalDeckBuilder _builder;
    private readonly List<int> _cardIds = [];

    // 0 is the leader the class starts with
    private int _leaderId;

    private Deck _deck;
    private DeckState _saved;

    private readonly HashSet<FilterChild> _activeFilters = [];
    private readonly List<int> _withoutTokens;
    private readonly List<ToggleButton> _filterButtons = [];
    private readonly List<(ToggleButton Opener, string Label, FilterChild[] Children)> _expandableGroups = [];

    private readonly DispatcherTimer _searchDebounce = new() { Interval = TimeSpan.FromMilliseconds(200) };

    public ObservableCollection<CardItem> DeckCards { get; } = [];

    // not an ObservableCollection, since adding 5000 cards one by one is much slower than swapping the list
    public IReadOnlyList<CardItem> CandidateCards { get; private set; } = [];

    private readonly Dictionary<int, CardItem> _candidateItems = [];

    public int TotalCardCount => DeckCards.Sum(e => e.Count);

    public double CardWidth
    {
        get => AppConfig.Instance.CardWidth;
        set
        {
            AppConfig.Instance.CardWidth = value;
            OnPropertyChanged(nameof(CardWidth));
            CardTextLayer.Close();
        }
    }

    public DeckEditScreen(CoreWindow core, InternalDeckBuilder builder, Deck deck)
    {
        InitializeComponent();
        _core = core;
        _builder = builder;
        _withoutTokens = [.. _builder.Stats.NormalOrder.Where(cardId => !_builder.IsToken(cardId))];
        DataContext = this;

        ClassIdComboBox.ItemsSource = InternalDeckBuilder.ValidClanIds.ToDictionary(id => id, id => I18n.Text($"Clan{id}"));

        _searchDebounce.Tick += (_, _) => ApplyFiltersNow();

        CardTextLayer.Watch(builder, DeckGrid, CandidateGrid);
        Loaded += (_, _) => _core.Activated += Core_Activated;
        Unloaded += (_, _) => _core.Activated -= Core_Activated;

        DeckGrid.AddHandler(CardViewUserControl.CardRightClickEvent, new CardEventHandler(DeckCard_RightClick));
        DeckGrid.AddHandler(CardViewUserControl.CardDragCompletedEvent, new CardEventHandler(Card_DragCompleted));
        CandidateGrid.AddHandler(CardViewUserControl.CardRightClickEvent, new CardEventHandler(CandidateCard_RightClick));
        CandidateGrid.AddHandler(CardViewUserControl.CardDragCompletedEvent, new CardEventHandler(Card_DragCompleted));

        BuildFilterButtons();
        Show(deck);
        ClassIdComboBox.SelectionChanged += ClassIdComboBox_SelectionChanged;
        LeaderBox.SelectionChanged += LeaderBox_SelectionChanged;
        ApplyFilters();
    }

    [MemberNotNull(nameof(_deck), nameof(_saved))]
    private void Show(Deck deck)
    {
        _deck = deck;
        DeckNameBox.Text = deck.DeckName;
        ClassIdComboBox.SelectedValue = InternalDeckBuilder.ValidClanIds.Contains(deck.ClassId)
            ? deck.ClassId
            : InternalDeckBuilder.ValidClanIds[0];
        _leaderId = deck is { IsRandomLeaderSkin: true, LeaderSkinIdList.Length: > 0 } ? RandomLeader : deck.LeaderSkinId;
        _cardIds.Clear();
        _cardIds.AddRange(_builder.Order.Sort(deck.CardIdArray));
        _saved = CurrentState();
        ShowLeaders();
        RefreshDeckCards();
    }

    private void Core_Activated(object? sender, EventArgs e)
    {
        // The game may have saved it meanwhile
        if (!HasUnsavedChanges && _builder.Find(_deck) is { } now && now.Revision != _deck.Revision)
        {
            Show(now);
        }
    }

    private int ClassId => (int)ClassIdComboBox.SelectedValue;

    private DeckState CurrentState() =>
        new(DeckNameBox.Text, ClassId, _leaderId == 0 ? ClassId : _leaderId, string.Join(',', _cardIds));

    private bool IsEdited => CurrentState() != _saved;

    // A copy or a deck from a code is not saved yet, even without an edit
    public bool HasUnsavedChanges => IsEdited || _deck is { DeckNo: 0, CardIdArray.Length: > 0 };

    private void RefreshSaved()
    {
        HomeText.SetResourceReference(TextBlock.TextProperty, HasUnsavedChanges ? "HomeButtonUnsaved" : "HomeButton");
        SaveDeckButton.IsEnabled = HasUnsavedChanges || _deck.DeckNo == 0;
        UndoButton.IsEnabled = IsEdited;
    }

    private void Save()
    {
        var now = CurrentState();
        Show(_builder.Save(_deck, deck =>
        {
            if (now.Name != _saved.Name)
            {
                deck.DeckName = now.Name;
            }
            if (now.Cards != _saved.Cards)
            {
                deck.CardIdArray = WithCardsOf(deck);
            }
            if (now.ClassId != _saved.ClassId)
            {
                (deck.ClassId, deck.LeaderSkinIdList) = (now.ClassId, []);
            }
            if ((now.ClassId, now.LeaderId) != (_saved.ClassId, _saved.LeaderId))
            {
                (deck.LeaderSkinId, deck.IsRandomLeaderSkin) = (_leaderId, false);
            }
        }));
    }

    // The game may have changed the deck since it was read, so this adds its changes to the cards on the screen
    private int[] WithCardsOf(Deck deck)
    {
        var cards = _cardIds.ToList();
        var before = _deck.CardIdArray.ToList();
        cards.AddRange(deck.CardIdArray.Where(id => !before.Remove(id)));
        foreach (var id in before)
        {
            cards.Remove(id);
        }
        return [.. cards];
    }

    public void AskToLeave(string messageKey, string saveKey, string discardKey, Action leave)
    {
        void SaveAndLeave()
        {
            Save();
            leave();
        }
        Ask(new(I18n.Text(messageKey), [(saveKey, SaveAndLeave), (discardKey, leave)], firstIsMain: true));
    }

    private void Ask(ConfirmDialog dialog)
    {
        CardTextLayer.Close();
        dialog.Cancelled += _core.HideFocused;
        _core.ShowFocused(dialog);
    }

    private void GoHome()
    {
        _core.HideFocused();
        _core.ShowScreen(new DeckListScreen(_core, _builder));
    }

    private void HomeButton_Click(object sender, RoutedEventArgs e)
    {
        if (HasUnsavedChanges)
        {
            AskToLeave("LeaveMessage", "LeaveSave", "LeaveDiscard", GoHome);
        }
        else
        {
            GoHome();
        }
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e) => Save();

    private void UndoButton_Click(object sender, RoutedEventArgs e)
    {
        void Undo()
        {
            _core.HideFocused();
            Show(_builder.Find(_deck) ?? _deck);
        }
        Ask(new(I18n.Text("UndoMessage"), [("UndoAll", Undo)], cancelKey: "KeepEditing"));
    }

    public bool Shortcut(Key key, ModifierKeys modifiers)
    {
        switch (key, modifiers)
        {
            case (Key.S, ModifierKeys.Control):
                if (SaveDeckButton.IsEnabled)
                {
                    Save();
                }
                return true;
            case (Key.F, ModifierKeys.Control):
                SearchBox.Focus();
                return true;
            case (Key.Escape, ModifierKeys.None) when CardTextLayer.IsOpen:
                CardTextLayer.Close();
                return true;
            default:
                return false;
        }
    }

    private void DeckNameBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        // TextChanged already fires for the first name, before _saved is set
        if (_saved is not null)
        {
            RefreshSaved();
        }
    }

    private void ShowLeaders()
    {
        var leaders = _builder.Leaders.OfClass(ClassId).ToList();
        LeaderBox.Visibility = leaders.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        // The leaders of a random pick are chosen in the game, so it is only offered for a deck that already has it
        if (ClassId == _saved.ClassId && _saved.LeaderId == RandomLeader)
        {
            leaders.Insert(0, new(RandomLeader, ClassId, I18n.Text("RandomLeader")));
        }
        var leaderId = CurrentState().LeaderId;
        if (leaders.All(leader => leader.Id != leaderId))
        {
            leaders.Add(new(leaderId, ClassId, $"#{leaderId}"));
        }
        LeaderBox.ItemsSource = leaders;
        LeaderBox.SelectedValue = leaderId;
    }

    private void ClassIdComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _leaderId = ClassId == _saved.ClassId ? _saved.LeaderId : 0;
        ShowLeaders();
        RefreshSaved();
    }

    private void LeaderBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LeaderBox.SelectedValue is int leaderId && leaderId != CurrentState().LeaderId)
        {
            _leaderId = leaderId;
            RefreshSaved();
        }
    }

    private void RefreshDeckCards()
    {
        var sorted = _builder.Order.Sort(_cardIds).ToList();
        _cardIds.Clear();
        _cardIds.AddRange(sorted);

        var copies = _cardIds.GroupBy(id => id).ToDictionary(g => g.Key, g => g.Count());

        for (var i = DeckCards.Count - 1; i >= 0; i--)
        {
            if (!copies.ContainsKey(DeckCards[i].CardId))
            {
                DeckCards.RemoveAt(i);
                CardTextLayer.Close();
            }
        }

        var row = 0;
        foreach (var cardId in _cardIds.Distinct())
        {
            if (row < DeckCards.Count && DeckCards[row].CardId == cardId)
            {
                DeckCards[row].Count = copies[cardId];
            }
            else
            {
                DeckCards.Insert(row, MakeCardItem(cardId, copies[cardId]));
            }
            row++;
        }

        // Adding or removing one version of a card can reorder the others, which leaves their old rows at the end
        while (DeckCards.Count > row)
        {
            DeckCards.RemoveAt(row);
        }

        SyncCandidateCounts();
        OnPropertyChanged(nameof(TotalCardCount));
        RefreshGraph();
        RefreshSaved();
    }

    private void RefreshGraph()
    {
        Graph.Show([.. _cardIds.Select(_builder.StatsOf)]);
        DeckCodeButton.IsEnabled = _cardIds.Count > 0;
    }

    private void DeckCodeButton_Click(object sender, RoutedEventArgs e)
    {
        CardTextLayer.Close();
        var dialog = new DeckCodeDialog(ClassId, [.. _cardIds]);
        dialog.Closed += _core.HideFocused;
        _core.ShowFocused(dialog);
    }

    private void BuildFilterButtons()
    {
        foreach (var clanId in CardFilterCatalog.ClanIds)
        {
            ClassFilterPanel.Children.Add(MakeFilterButton(FilterChild.Clan(clanId), ClassTiles.Make(clanId), "FilterClass"));
        }
        foreach (var (label, _) in CardFilterCatalog.Costs)
        {
            CostFilterPanel.Children.Add(MakeFilterButton(FilterChild.Cost(label), label, "FilterCost"));
        }
        foreach (var rarity in CardFilterCatalog.Rarities)
        {
            var dot = new Ellipse { Width = 9, Height = 9, Margin = new(0, 1, 5, 0) };
            dot.SetResourceReference(Shape.FillProperty, $"Rarity{rarity}Fill");
            var label = new StackPanel { Orientation = Orientation.Horizontal, Children = { dot, new TextBlock { Text = I18n.Text($"Rarity{rarity}") } } };
            RarityFilterPanel.Children.Add(MakeFilterButton(FilterChild.Rarity(rarity), label, "FilterSegment"));
        }
        foreach (var kind in CardFilterCatalog.Kinds)
        {
            TypeFilterPanel.Children.Add(MakeFilterButton(FilterChild.Kind(kind), I18n.Text($"Type{kind}"), "FilterSegment"));
        }
        foreach (var token in new[] { CardFilterCatalog.UnlimitedLabel, CardFilterCatalog.ResurgentLabel })
        {
            SpecialFilterPanel.Children.Add(
                MakeFilterButton(FilterChild.Format(token), I18n.Text($"Format{token}") ?? token, "FilterSegment"));
        }

        AddExpandableGroup(I18n.Text("KeywordFilterButton"),
            _builder.Keywords.Select(keyword => (FilterChild.Keyword(keyword), keyword)));
        AddExpandableGroup(I18n.Text("TribeFilterButton"),
            _builder.Stats.AllTribes.Select(tribe => (FilterChild.Tribe(tribe), tribe)));
        AddExpandableGroup(I18n.Text("CardSetFilterButton"),
            _builder.CardSets.Packs.Select(setId =>
                (FilterChild.CardSet(setId), I18n.Text($"CardSet{setId}") ?? setId.ToString())));
    }

    private void AddExpandableGroup(string label, IEnumerable<(FilterChild Child, string Label)> children)
    {
        var list = new WrapPanel();
        var childFilters = new List<FilterChild>();
        foreach (var (child, childLabel) in children)
        {
            list.Children.Add(MakeFilterButton(child, childLabel, "FilterListItem"));
            childFilters.Add(child);
        }

        var opener = new ToggleButton
        {
            Height = 28,
            Margin = new Thickness(0, 2, 6, 2),
            Padding = new Thickness(10, 0, 10, 0),
        };
        var closer = new Button
        {
            Content = "▲ " + label,
            Padding = new Thickness(0, 4, 0, 4),
            Margin = new Thickness(0, 0, 0, 8),
        };

        var body = new DockPanel();
        DockPanel.SetDock(closer, Dock.Top);
        body.Children.Add(closer);
        body.Children.Add(new ScrollViewer
        {
            Content = list,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        });

        var box = new Border
        {
            Style = (Style)FindResource("PopupBox"),
            Padding = new Thickness(8),
            Child = body,
        };
        var popup = new Popup
        {
            PlacementTarget = FilterButtonPanel,
            Placement = PlacementMode.Custom,
            CustomPopupPlacementCallback = DropDown.Below,
            StaysOpen = false,
            AllowsTransparency = true,
            Child = box,
        };

        var lastDismissed = DateTime.MinValue;
        opener.Checked += (_, _) =>
        {
            if ((DateTime.UtcNow - lastDismissed).TotalMilliseconds < 250)
            {
                opener.IsChecked = false;
                return;
            }
            box.Width = CandidateGrid.ActualWidth;
            box.MaxHeight = Math.Max(200, CandidateGrid.ActualHeight - 16);
            popup.IsOpen = true;
        };
        // The buttons have no DesiredSize until the popup is open
        popup.Opened += (_, _) => list.ItemWidth = list.Children.OfType<ToggleButton>().Max(button => button.DesiredSize.Width);
        opener.Unchecked += (_, _) => popup.IsOpen = false;
        popup.Closed += (_, _) =>
        {
            lastDismissed = DateTime.UtcNow;
            opener.IsChecked = false;
        };
        closer.Click += (_, _) => opener.IsChecked = false;

        ExpandableFilterPanel.Children.Add(opener);
        // A popup outside the tree would not inherit the font and the colors of the screen
        ExpandableFilterPanel.Children.Add(popup);
        _expandableGroups.Add((opener, label, [.. childFilters]));
    }

    private void RefreshExpandableOpeners()
    {
        foreach (var (opener, label, children) in _expandableGroups)
        {
            var active = children.Count(_activeFilters.Contains);
            opener.Content = active > 0 ? $"{label} ({active}) ▼" : $"{label} ▼";
            if (active > 0)
            {
                opener.SetResourceReference(BackgroundProperty, "SelectedBrush");
                opener.SetResourceReference(BorderBrushProperty, "SelectedLineBrush");
            }
            else
            {
                opener.ClearValue(BackgroundProperty);
                opener.ClearValue(BorderBrushProperty);
            }
        }
    }

    private void ClassFilters_SizeChanged(object sender, SizeChangedEventArgs e) => ClassTiles.Fit(ClassFilterPanel, e.NewSize.Width);

    private ToggleButton MakeFilterButton(FilterChild child, object content, string style)
    {
        var button = new ToggleButton { Content = content, Tag = child, Style = (Style)FindResource(style) };
        button.Click += FilterButton_Click;
        _filterButtons.Add(button);
        return button;
    }

    private void FilterButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton { Tag: FilterChild child } button)
        {
            return;
        }
        if (button.IsChecked == true)
        {
            _activeFilters.Add(child);
        }
        else
        {
            _activeFilters.Remove(child);
        }
        ApplyFiltersNow();
    }

    private void TokenButton_Click(object sender, RoutedEventArgs e) => ApplyFiltersNow();

    private void ClearFilters_Click(object sender, RoutedEventArgs e)
    {
        _activeFilters.Clear();
        foreach (var button in _filterButtons)
        {
            button.IsChecked = false;
        }
        SearchBox.Text = string.Empty;
        ApplyFiltersNow();
    }

    private void ApplyFilters()
    {
        var active = new HashSet<FilterChild>(_activeFilters);
        if (SearchBox.Text.Length > 0)
        {
            active.Add(FilterChild.SearchText);
        }

        RefreshExpandableOpeners();
        ClassTiles.Light(ClassFilterPanel);
        ClearFiltersButton.IsEnabled = active.Count > 0;

        var withTokens = TokenButton.IsChecked == true;
        // Tokens belong to no format, so a format filter would hide them all
        if (withTokens && active.Any(child => child.Group == FilterGroup.Format))
        {
            active.Add(FilterChild.Format(CardFilterCatalog.TokenLabel));
        }
        var arguments = new Dictionary<FilterChild, object?> { [FilterChild.SearchText] = SearchBox.Text };
        var filteredIds = _builder.FilterEngine.Apply(
            withTokens ? _builder.Stats.NormalOrder : _withoutTokens, active, arguments);
        CardTextLayer.Close();

        CandidateCards = [.. _builder.Order.Sort(filteredIds).Select(CandidateItem)];
        OnPropertyChanged(nameof(CandidateCards));
        FoundText.Text = I18n.Format("CardCount", $"{CandidateCards.Count}");
        NoCardsText.Visibility = CandidateCards.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        SearchClearButton.Visibility = SearchBox.Text.Length > 0 ? Visibility.Visible : Visibility.Hidden;
        _searchDebounce.Stop();
        _searchDebounce.Start();
    }

    private void SearchClear_Click(object sender, RoutedEventArgs e)
    {
        SearchBox.Clear();
        SearchBox.Focus();
        ApplyFiltersNow();
    }

    private void SearchBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => SearchBox.SelectAll();

    // The first click would place the caret and drop the selection made on focus, so it only takes the focus
    private void SearchBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!SearchBox.IsKeyboardFocusWithin)
        {
            e.Handled = true;
            SearchBox.Focus();
        }
    }

    private void ApplyFiltersNow()
    {
        _searchDebounce.Stop();
        ApplyFilters();
    }

    private CardItem MakeCardItem(int cardId, int count) => new(cardId, _builder.NameOf(cardId), _builder.StatsOf(cardId), count);

    private CardItem CandidateItem(int cardId)
    {
        if (!_candidateItems.TryGetValue(cardId, out var item))
        {
            item = MakeCardItem(cardId, CopiesOf(cardId));
            _candidateItems[cardId] = item;
        }
        return item;
    }

    private int CopiesOf(int cardId) => _cardIds.Count(id => id == cardId);

    private void SyncCandidateCounts()
    {
        foreach (var (cardId, item) in _candidateItems)
        {
            item.Count = CopiesOf(cardId);
        }
    }

    private void DeckCard_RightClick(object sender, CardRoutedEventArgs e) => RemoveCopy(e.Card.CardId);

    private void CandidateCard_RightClick(object sender, CardRoutedEventArgs e) => AddCopy(e.Card.CardId);

    private void Card_DragCompleted(object sender, CardRoutedEventArgs e)
    {
        var degrees = Math.Abs(Math.Atan2(e.Direction.Y, e.Direction.X) * 180 / Math.PI);
        var pointsRight = degrees <= HorizontalDragToleranceDegrees;
        var pointsLeft = degrees >= 180 - HorizontalDragToleranceDegrees;

        if (pointsLeft)
        {
            AddCopy(e.Card.CardId);
        }
        else if (pointsRight)
        {
            RemoveCopy(e.Card.CardId);
        }
    }

    private void AddCopy(int cardId)
    {
        _cardIds.Add(cardId);
        RefreshDeckCards();
    }

    private void RemoveCopy(int cardId)
    {
        _cardIds.Remove(cardId);
        RefreshDeckCards();
    }
}
