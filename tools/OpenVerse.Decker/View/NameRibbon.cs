using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace OpenVerse.Decker.View;

public sealed class NameRibbon : Decorator
{
    private const double NarrowestLetters = 0.8;

    // The client has a short name in the middle of the card, and a long one further away from the cost
    private const double ShortName = 100, ToMiddleOfCard = 14;

    protected override Size MeasureOverride(Size constraint)
    {
        Child.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
        return default;
    }

    protected override Size ArrangeOverride(Size room)
    {
        var text = Child.DesiredSize;
        var narrower = Math.Min(1, room.Width / text.Width);
        Child.RenderTransform = new ScaleTransform(narrower, Math.Min(1, narrower / NarrowestLetters));
        Child.RenderTransformOrigin = new(0.5, 0.5);
        var middle = room.Width / 2 - (text.Width < ShortName ? ToMiddleOfCard : 0);
        Child.Arrange(new(new(middle - text.Width / 2, (room.Height - text.Height) / 2), text));
        return room;
    }
}
