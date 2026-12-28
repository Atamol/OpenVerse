using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using OpenVerse.Decker.Data;
using OpenVerse.Decker.Internal;

namespace OpenVerse.Decker.View;

public partial class DescUserControl : UserControl
{
    private const double MinPaneWidth = 220, MaxPaneWidth = 400, Gap = 8;

    private const double LinkHeight = 200;

    // link color in the game's texts
    private const string LinkColor = "ffcd45";

    private readonly InternalDeckBuilder _builder;
    private readonly Stack<CardLink> _trail = [];
    private bool _hasLinks;

    public DescUserControl(InternalDeckBuilder builder)
    {
        InitializeComponent();
        _builder = builder;
        // The mouse must not fall through the gap between the panes
        Background = Brushes.Transparent;
    }

    // Leaves room for both panes from the start, so opening a link never moves the text under the mouse
    public void PlaceAt(Rect card, Size window)
    {
        const double margin = 8;
        var pane = Math.Clamp((window.Width - 2 * margin - Gap) / 2, MinPaneWidth, MaxPaneWidth);
        CardBox.Width = LinkBox.Width = pane;

        var middle = card.X + card.Width / 2;
        var linksLeft = middle > window.Width / 2;
        Grid.SetColumn(LinkBox, linksLeft ? 0 : 2);
        LinkBox.Margin = linksLeft ? new(0, 0, Gap, 0) : new(Gap, 0, 0, 0);
        var side = (linksLeft ? window.Width - middle : middle) - pane / 2;
        side = Math.Clamp(side, margin, Math.Max(margin, window.Width - margin - 2 * pane - Gap));
        Canvas.SetLeft(this, linksLeft ? double.NaN : side);
        Canvas.SetRight(this, linksLeft ? side : double.NaN);

        CardBox.Measure(new(pane, double.PositiveInfinity));
        var needed = Math.Max(CardBox.DesiredSize.Height, _hasLinks ? LinkHeight : 0);
        var (above, below) = (card.Top - margin, window.Height - margin - card.Bottom);
        var isBelow = needed <= below || (needed > above && below >= above);
        CardBox.VerticalAlignment = LinkBox.VerticalAlignment = isBelow ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        Layout.MaxHeight = Math.Max(0, isBelow ? below : above);
        Canvas.SetTop(this, isBelow ? card.Bottom : double.NaN);
        Canvas.SetBottom(this, isBelow ? double.NaN : window.Height - card.Top);
    }

    public bool CanScroll => (LinkBox.IsMouseOver ? LinkScroller : CardScroller).ScrollableHeight > 0;

    public void ShowCard(int cardId)
    {
        CardPanel.Children.Clear();
        _hasLinks = false;
        AddCard(CardPanel, cardId, art: false);
        CardScroller.ScrollToTop();
        _trail.Clear();
        LinkBox.Visibility = Visibility.Collapsed;
        Layout.MinHeight = 0;
    }

    private void Follow(CardLink link, bool fromCard)
    {
        if (fromCard)
        {
            _trail.Clear();
        }
        _trail.Push(link);
        ShowLink();
    }

    private void BackButton_Click(object sender, RoutedEventArgs e)
    {
        _trail.Pop();
        ShowLink();
    }

    private void ShowLink()
    {
        // A shorter text would leave the mouse outside, which closes both panes
        Layout.MinHeight = Layout.ActualHeight;

        var link = _trail.Peek();
        LinkPanel.Children.Clear();
        if (link.CardIds.Count == 0)
        {
            var title = Title(link.Title);
            title.Margin = new(0, 0, 0, 8);
            LinkPanel.Children.Add(title);
            AddText(LinkPanel, link.Text, link.Title, cardId: 0);
        }
        foreach (var cardId in link.CardIds)
        {
            if (LinkPanel.Children.Count > 0)
            {
                LinkPanel.Children.Add(Line(14));
            }
            AddCard(LinkPanel, cardId, art: true);
        }

        BackButton.Visibility = _trail.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        BackButton.Content = "← " + _trail.Skip(1).FirstOrDefault()?.Title;
        LinkScroller.ScrollToTop();
        LinkBox.Visibility = Visibility.Visible;
    }

    private void AddCard(Panel to, int cardId, bool art)
    {
        var name = _builder.Text.Id2DisplayName.GetValueOrDefault(cardId, $"#{cardId}");
        var stats = _builder.StatsOf(cardId);

        var facts = new WrapPanel { Margin = new(0, 6, 0, 0) };
        facts.Children.Add(Badge(stats.Cost, "CostFill"));
        if (stats.Power != -1)
        {
            facts.Children.Add(Badge(stats.Power, "AttackFill"));
            facts.Children.Add(Badge(stats.Life, "LifeFill"));
        }
        var kind = new TextBlock
        {
            Text = string.Join("  ", [CardItem.TypeNameOf(stats), .. _builder.Stats.Id2Tribes.GetValueOrDefault(cardId, [])]),
            Margin = new(4, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        kind.SetResourceReference(ForegroundProperty, "SubTextBrush");
        facts.Children.Add(kind);

        var head = new DockPanel { Margin = new(0, 0, 0, 10) };
        if (art)
        {
            var picture = new ArtworkBox { Art = Artwork.Card(stats.PictureId), Width = 64, Height = 79, Margin = new(0, 0, 10, 0) };
            head.Children.Add(picture);
        }
        var title = Title(name);
        title.SetResourceReference(FontFamilyProperty, "CardNameFont");
        head.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { title, facts } });
        if (_builder.VersionOf(cardId) is { } version)
        {
            to.Children.Add(VersionLabel(version));
        }
        to.Children.Add(head);

        AddText(to, _builder.Text.Id2Desc.GetValueOrDefault(cardId, ""), name, cardId);
    }

    private static Border VersionLabel(CardVersion version)
    {
        var state = version.Date is null ? "Original" : version.IsLatest ? "Latest" : "Changed";
        return new()
        {
            CornerRadius = new(4),
            Padding = new(8, 2, 8, 3),
            Margin = new(0, 0, 0, 8),
            HorizontalAlignment = HorizontalAlignment.Left,
            Background = (Brush)Application.Current.Resources[$"Version{state}Fill"],
            Child = new TextBlock
            {
                Text = I18n.Format($"Version{state}", version.Date?.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture) ?? ""),
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.White,
            },
        };
    }

    private static TextBlock Title(string text) => new()
    {
        Text = text,
        FontSize = 17,
        FontWeight = FontWeights.Bold,
        TextWrapping = TextWrapping.Wrap,
    };

    private static Border Badge(int number, string brush) => new()
    {
        MinWidth = 24,
        Height = 24,
        CornerRadius = new(12),
        Padding = new(6, 0, 6, 0),
        Margin = new(0, 0, 4, 0),
        Background = (Brush)Application.Current.Resources[brush],
        Child = new TextBlock
        {
            Text = number.ToString(),
            FontWeight = FontWeights.Bold,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        },
    };

    private static Border Line(double space)
    {
        var line = new Border { Height = 1, Margin = new(0, space, 0, space) };
        line.SetResourceReference(BackgroundProperty, "LineBrush");
        return line;
    }

    private void AddText(Panel to, string raw, string self, int cardId)
    {
        var states = raw.Split("\n---\n");
        for (var i = 0; i < states.Length; i++)
        {
            var text = states[i];
            if (i > 0)
            {
                to.Children.Add(Line(10));
            }
            // With two states (before and after evolving) each one starts with its own header
            if (states.Length > 1 && text.IndexOf("\n\n", StringComparison.Ordinal) is > 0 and var end)
            {
                var header = new TextBlock { Text = text[..end], FontWeight = FontWeights.Bold, Margin = new(0, 0, 0, 4) };
                header.SetResourceReference(ForegroundProperty, "SubTextBrush");
                to.Children.Add(header);
                text = text[(end + 2)..];
            }
            if (text.Length > 0)
            {
                var block = new TextBlock { TextWrapping = TextWrapping.Wrap, LineHeight = 20 };
                AppendSegments(block.Inlines, text, self, cardId, fromCard: ReferenceEquals(to, CardPanel));
                to.Children.Add(block);
            }
        }
    }

    private void AppendSegments(InlineCollection inlines, string rawText, string self, int cardId, bool fromCard)
    {
        foreach (var segment in CardTextMarkup.Segmentize(rawText))
        {
            var inline = (Inline)new Run(segment.Text);
            if (segment.IsHyperlink && segment.Text != self && _builder.Links.Find(segment.Text) is { } link)
            {
                link = link with { CardIds = [.. link.CardIds.Select(named => _builder.Versions.MeantBy(cardId, named))] };
                _hasLinks = true;
                var hyperlink = new Hyperlink(inline);
                hyperlink.Click += (_, _) => Follow(link, fromCard);
                inline = hyperlink;
            }
            else if (!segment.IsHyperlink && segment.ColorHex is { } hex)
            {
                // The game's colors are for its dark windows, so the theme has its own
                inline.SetResourceReference(TextElement.ForegroundProperty, hex == LinkColor ? "LinkBrush" : "SubTextBrush");
            }

            if (segment.IsBold)
            {
                inline.FontWeight = FontWeights.Bold;
            }
            inlines.Add(inline);
        }
    }
}
