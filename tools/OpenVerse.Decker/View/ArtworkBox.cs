using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OpenVerse.Decker.Data;
using OpenVerse.Decker.Internal;

namespace OpenVerse.Decker.View;

public sealed class ArtworkBox : ContentControl
{
    public static readonly DependencyProperty ArtProperty = DependencyProperty.Register(
        nameof(Art), typeof(Artwork?), typeof(ArtworkBox), new((box, _) => ((ArtworkBox)box).Load()));

    public static readonly DependencyProperty RatioProperty = DependencyProperty.Register(
        nameof(Ratio), typeof(double), typeof(ArtworkBox), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public Artwork? Art
    {
        get => (Artwork?)GetValue(ArtProperty);
        set => SetValue(ArtProperty, value);
    }

    // width / height, keeps the place free while the picture loads
    public double Ratio
    {
        get => (double)GetValue(RatioProperty);
        set => SetValue(RatioProperty, value);
    }

    public ArtworkBox()
    {
        Focusable = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
    }

    protected override Size MeasureOverride(Size constraint)
    {
        if (Ratio > 0 && !double.IsInfinity(constraint.Width))
        {
            constraint.Height = constraint.Width / Ratio;
            base.MeasureOverride(constraint);
            return constraint;
        }
        return base.MeasureOverride(constraint);
    }

    private void Load()
    {
        var loader = InternalDeckBuilder.Artwork;
        if (Art is not { } art || !loader.IsAvailable)
        {
            Content = null;
        }
        else if (Content is CardArtworkView view)
        {
            loader.Rebind(view, art);
        }
        else
        {
            Content = loader.CreateView(art, Brushes.Transparent);
        }
    }
}
