using System.Windows;
using System.Windows.Controls.Primitives;

namespace OpenVerse.Decker.View;

// PlacementMode.Bottom opens to the left where Windows is set to that, as on some PCs with a touch screen or a pen
public static class DropDown
{
    public static CustomPopupPlacementCallback Below { get; } = (popup, target, _) =>
    [
        new(new Point(0, target.Height), PopupPrimaryAxis.Horizontal),
        new(new Point(0, -popup.Height), PopupPrimaryAxis.Horizontal),
    ];
}
