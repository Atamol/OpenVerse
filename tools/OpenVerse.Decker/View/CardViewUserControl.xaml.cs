using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using OpenVerse.Decker.Data;
using OpenVerse.Decker.Internal;

namespace OpenVerse.Decker.View;

public sealed class CardRoutedEventArgs(
    RoutedEvent routedEvent, CardItem card, CardViewUserControl tile, Vector direction = default)
    : RoutedEventArgs(routedEvent)
{
    public CardItem Card { get; } = card;
    public CardViewUserControl Tile { get; } = tile;
    public Vector Direction { get; } = direction;
}

public delegate void CardEventHandler(object sender, CardRoutedEventArgs e);

public sealed class PositiveToVisibilityConverter : System.Windows.Data.IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) =>
        value is int count && count > 0 ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) =>
        throw new NotSupportedException();
}

public partial class CardViewUserControl : UserControl
{
    private const double ClickMovementLimit = 6;

    private const double DragMovementThreshold = 14;

    internal enum ReleaseGesture { Ignored, Click, Drag }

    internal static ReleaseGesture ClassifyRelease(bool wasDragging, Vector travel)
    {
        if (wasDragging)
        {
            return ReleaseGesture.Drag;
        }
        return travel.Length <= ClickMovementLimit ? ReleaseGesture.Click : ReleaseGesture.Ignored;
    }

    // routed events, because the grid recycles the tiles and a handler on each tile would leak or fire twice
    public static readonly RoutedEvent CardLeftClickEvent = EventManager.RegisterRoutedEvent(
        nameof(CardLeftClick), RoutingStrategy.Bubble, typeof(CardEventHandler), typeof(CardViewUserControl));

    public static readonly RoutedEvent CardRightClickEvent = EventManager.RegisterRoutedEvent(
        nameof(CardRightClick), RoutingStrategy.Bubble, typeof(CardEventHandler), typeof(CardViewUserControl));

    public static readonly RoutedEvent CardDragCompletedEvent = EventManager.RegisterRoutedEvent(
        nameof(CardDragCompleted), RoutingStrategy.Bubble, typeof(CardEventHandler), typeof(CardViewUserControl));

    public static readonly RoutedEvent CardHoverLeaveEvent = EventManager.RegisterRoutedEvent(
        nameof(CardHoverLeave), RoutingStrategy.Bubble, typeof(CardEventHandler), typeof(CardViewUserControl));

    public event CardEventHandler CardLeftClick
    {
        add => AddHandler(CardLeftClickEvent, value);
        remove => RemoveHandler(CardLeftClickEvent, value);
    }

    public event CardEventHandler CardRightClick
    {
        add => AddHandler(CardRightClickEvent, value);
        remove => RemoveHandler(CardRightClickEvent, value);
    }

    public event CardEventHandler CardDragCompleted
    {
        add => AddHandler(CardDragCompletedEvent, value);
        remove => RemoveHandler(CardDragCompletedEvent, value);
    }

    public event CardEventHandler CardHoverLeave
    {
        add => AddHandler(CardHoverLeaveEvent, value);
        remove => RemoveHandler(CardHoverLeaveEvent, value);
    }

    private CardItem? _card;
    private Point _pressPoint;
    private bool _pressed;
    private bool _dragging;

    public CardViewUserControl()
    {
        InitializeComponent();
        DataContextChanged += (_, e) => Bind(e.NewValue as CardItem);
    }

    private void Bind(CardItem? card)
    {
        _card = card;
        ResetGhost();
        if (card is null)
        {
            return;
        }

        var parts = InternalDeckBuilder.CardParts;
        FrameImage.Source = parts.Frame(card.Type, card.Rarity);
        GemImage.Source = parts.Gem(card.Clan);
        CostImage.Source = parts.Number(CardNumber.Cost, card.Cost);
        AttackImage.Source = card.HasStats ? parts.Number(CardNumber.Attack, card.Power) : null;
        LifeImage.Source = card.HasStats ? parts.Number(CardNumber.Life, card.Life) : null;
        ResurgentImage.Source = card.IsResurgent ? parts.ResurgentMark : null;

        NameText.Text = card.Name;
        ShowArtwork(card);
    }

    private void ShowArtwork(CardItem card)
    {
        var fallback = new SolidColorBrush(CardParts.RarityColor(card.Rarity));

        var loader = InternalDeckBuilder.Artwork;
        if (!loader.IsAvailable)
        {
            ArtworkHost.Content = new Rectangle { RadiusX = 2, RadiusY = 2, Fill = fallback };
            return;
        }

        if (ArtworkHost.Content is CardArtworkView existing)
        {
            loader.Rebind(existing, Data.Artwork.Card(card.PictureId));
        }
        else
        {
            ArtworkHost.Content = loader.CreateView(Data.Artwork.Card(card.PictureId), fallback);
        }
    }

    private void ItemFrame_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _pressPoint = e.GetPosition(this);
        _pressed = true;
        _dragging = false;
        ItemFrame.CaptureMouse();
    }

    private void ItemFrame_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_pressed)
        {
            return;
        }

        var travel = e.GetPosition(this) - _pressPoint;
        if (!_dragging && travel.Length >= DragMovementThreshold)
        {
            _dragging = true;
        }
        if (_dragging)
        {
            GhostTranslate.X = travel.X;
            GhostTranslate.Y = travel.Y;
        }
    }

    private void ItemFrame_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_pressed)
        {
            return;
        }
        _pressed = false;
        ItemFrame.ReleaseMouseCapture();

        var travel = e.GetPosition(this) - _pressPoint;
        var card = _card;
        var gesture = ClassifyRelease(_dragging, travel);
        _dragging = false;

        if (gesture == ReleaseGesture.Drag)
        {
            SnapGhostBack();
            if (card is not null && travel.Length > 0)
            {
                travel.Normalize();
                RaiseEvent(new CardRoutedEventArgs(CardDragCompletedEvent, card, this, travel));
            }
        }
        else if (gesture == ReleaseGesture.Click && card is not null)
        {
            PlayPressIn();
            RaiseEvent(new CardRoutedEventArgs(CardLeftClickEvent, card, this));
        }
    }

    // Scrolling can take the tile away while the button is held, and then the release never gets here
    private void ItemFrame_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_pressed)
        {
            _pressed = _dragging = false;
            ResetGhost();
        }
    }

    private void ItemFrame_MouseLeave(object sender, MouseEventArgs e)
    {
        if (_card is { } card)
        {
            RaiseEvent(new CardRoutedEventArgs(CardHoverLeaveEvent, card, this));
        }
    }

    private void ItemFrame_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_card is not { } card)
        {
            return;
        }
        PlayBlink();
        RaiseEvent(new CardRoutedEventArgs(CardRightClickEvent, card, this));
    }

    private void ResetGhost()
    {
        GhostTranslate.BeginAnimation(TranslateTransform.XProperty, null);
        GhostTranslate.BeginAnimation(TranslateTransform.YProperty, null);
        GhostScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        GhostScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        GhostIcon.BeginAnimation(OpacityProperty, null);
        GhostTranslate.X = GhostTranslate.Y = 0;
        GhostScale.ScaleX = GhostScale.ScaleY = 1;
        GhostIcon.Opacity = 1;
    }

    // A finished animation keeps holding the property, and the next drag could not set it
    private static void AnimateThenRelease(
        IAnimatable target, DependencyProperty property, AnimationTimeline animation, double restingValue)
    {
        animation.Completed += (_, _) =>
        {
            target.BeginAnimation(property, null);
            ((DependencyObject)target).SetValue(property, restingValue);
        };
        target.BeginAnimation(property, animation);
    }

    private void SnapGhostBack()
    {
        DoubleAnimation Glide() => new(0, TimeSpan.FromMilliseconds(140))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
        };
        AnimateThenRelease(GhostTranslate, TranslateTransform.XProperty, Glide(), 0);
        AnimateThenRelease(GhostTranslate, TranslateTransform.YProperty, Glide(), 0);
    }

    private void PlayPressIn()
    {
        DoubleAnimation Press() => new(1, 0.88, TimeSpan.FromMilliseconds(90))
        {
            AutoReverse = true,
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
        };
        AnimateThenRelease(GhostScale, ScaleTransform.ScaleXProperty, Press(), 1);
        AnimateThenRelease(GhostScale, ScaleTransform.ScaleYProperty, Press(), 1);
    }

    private void PlayBlink()
    {
        AnimateThenRelease(GhostIcon, OpacityProperty, new DoubleAnimation(1, 0.15, TimeSpan.FromMilliseconds(70))
        {
            AutoReverse = true,
            RepeatBehavior = new RepeatBehavior(2),
        }, 1);
    }
}
