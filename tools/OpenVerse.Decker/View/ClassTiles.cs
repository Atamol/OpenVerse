using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using OpenVerse.Decker.Internal;

namespace OpenVerse.Decker.View;

public static class ClassTiles
{
    public static UIElement Make(int clanId)
    {
        var name = new TextBlock { Text = I18n.Text($"Clan{clanId}") };
        TextOptions.SetTextFormattingMode(name, TextFormattingMode.Ideal);
        var tile = new StackPanel { Children = { new Viewbox { Child = name, StretchDirection = StretchDirection.DownOnly } } };
        if (InternalDeckBuilder.CardParts.ClassButton(clanId) is { } picture)
        {
            var emblem = new Border { Width = 256, Height = 121, CornerRadius = new(12), Background = new ImageBrush(picture) };
            RenderOptions.SetBitmapScalingMode(emblem, BitmapScalingMode.HighQuality);
            tile.Children.Insert(0, new Viewbox { Child = emblem });
        }
        return tile;
    }

    public static void Light(UniformGrid panel)
    {
        var buttons = panel.Children.OfType<ToggleButton>().ToList();
        var isAnyPicked = buttons.Any(button => button.IsChecked == true);
        foreach (var button in buttons)
        {
            button.Opacity = isAnyPicked && button.IsChecked != true ? 0.4 : 1;
        }
    }

    public static void Fit(UniformGrid panel, double width)
    {
        const double widest = 800d / 9;
        var all = panel.Children.Count;
        var columns = width < 540 ? (all + 1) / 2 : all;
        panel.Columns = columns;
        // The cells get rounded up to whole pixels, which would cut off the last one
        var scale = VisualTreeHelper.GetDpi(panel).DpiScaleX;
        panel.Width = Math.Floor(Math.Min(width, all * widest) * scale / columns) * columns / scale;
    }
}
