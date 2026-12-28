using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace OpenVerse.Decker.View;

public partial class FocusedScreen : UserControl
{
    private bool _pressedOnShade;
    private IInputElement? _focusBefore;

    public FocusedScreen()
    {
        InitializeComponent();
    }

    public void Show(UserControl content)
    {
        _focusBefore ??= Keyboard.FocusedElement;
        _pressedOnShade = false;
        ContentHost.Content = content;
        Visibility = Visibility.Visible;
        Focus();
    }

    public void Hide()
    {
        Visibility = Visibility.Collapsed;
        ContentHost.Content = null;
        _focusBefore?.Focus();
        _focusBefore = null;
    }

    private void Shade_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => _pressedOnShade = e.OriginalSource == Shade;

    private void Shade_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_pressedOnShade && e.OriginalSource == Shade)
        {
            Hide();
        }
    }
}
