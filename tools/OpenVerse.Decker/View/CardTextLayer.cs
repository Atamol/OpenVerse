using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using OpenVerse.Decker.Internal;

namespace OpenVerse.Decker.View;

public sealed class CardTextLayer : Canvas
{
    private DescUserControl _text = null!;
    private (CardViewUserControl Tile, int CardId)? _textOf, _closedByPress;

    // The mouse needs time to cross the corner of another card on its way into the text
    private readonly DispatcherTimer _leaveDelay = new() { Interval = TimeSpan.FromMilliseconds(300) };

    public bool IsOpen => _textOf is not null;

    public void Watch(InternalDeckBuilder builder, params ItemsControl[] grids)
    {
        _text = new DescUserControl(builder) { Visibility = Visibility.Collapsed };
        Children.Add(_text);
        _leaveDelay.Tick += (_, _) => CloseIfLeft();
        _text.MouseLeave += (_, _) => WaitForMouse();
        _text.PreviewMouseWheel += Text_PreviewMouseWheel;
        SizeChanged += (_, _) => Close();
        Unloaded += (_, _) => Close();
        foreach (var grid in grids)
        {
            grid.AddHandler(CardViewUserControl.CardLeftClickEvent, new CardEventHandler(Card_LeftClick));
            grid.AddHandler(CardViewUserControl.CardHoverLeaveEvent, new CardEventHandler((_, _) => WaitForMouse()));
            grid.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(Grid_ScrollChanged));
            grid.PreviewMouseLeftButtonDown += (_, _) =>
            {
                _closedByPress = _textOf;
                Close();
            };
        }
    }

    public void Close()
    {
        _textOf = null;
        _leaveDelay.Stop();
        _text.Visibility = Visibility.Collapsed;
    }

    private void Grid_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.VerticalChange != 0)
        {
            Close();
        }
    }

    private void Card_LeftClick(object sender, CardRoutedEventArgs e)
    {
        var clicked = (e.Tile, e.Card.CardId);
        // The press has already closed the text, so a second click on the same card must not open it again
        if (clicked != _closedByPress)
        {
            Open(clicked);
        }
    }

    private void Open((CardViewUserControl Tile, int CardId) card)
    {
        _textOf = card;
        _text.Visibility = Visibility.Visible;
        _text.ShowCard(card.CardId);
        _text.PlaceAt(card.Tile.TransformToVisual(this).TransformBounds(new(card.Tile.RenderSize)), RenderSize);
        // The mouse can be outside already, and then nothing else would close it
        WaitForMouse();
    }

    private void WaitForMouse()
    {
        _leaveDelay.Stop();
        _leaveDelay.Start();
    }

    private void CloseIfLeft()
    {
        _leaveDelay.Stop();
        if (_textOf is { Tile.IsMouseOver: false } && !_text.IsMouseOver)
        {
            Close();
        }
    }

    private void Text_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!_text.CanScroll && _textOf is { } card)
        {
            e.Handled = true;
            card.Tile.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent });
        }
    }
}
