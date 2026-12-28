using System.Windows.Controls;
using OpenVerse.Decker.Data;
using OpenVerse.Decker.Internal;

namespace OpenVerse.Decker.View;

public sealed record CostBar(string Cost, int Count, double Height);

public partial class DeckGraph : UserControl
{
    public DeckGraph()
    {
        InitializeComponent();
    }

    public void Show(IReadOnlyCollection<CardStats> cards)
    {
        // The game's graph has these columns too
        const int lastColumn = 8;
        const double height = 36;
        var counts = new int[lastColumn];
        foreach (var card in cards)
        {
            counts[Math.Clamp(card.Cost, 1, lastColumn) - 1]++;
        }
        var full = Math.Max(10, counts.Max());
        Costs.ItemsSource = counts.Select((count, i) => new CostBar(
            i == 0 ? "≦1" : i == lastColumn - 1 ? $"{lastColumn}≦" : $"{i + 1}", count, height * count / full)).ToArray();
        Kinds.ItemsSource = CardFilterCatalog.Kinds.Select(kind => KeyValuePair.Create(
            I18n.Text($"Type{kind}"), cards.Count(card => card.CardType.Kind() == kind))).ToArray();
    }
}
