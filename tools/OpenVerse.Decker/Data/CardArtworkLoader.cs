using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ShapePath = System.Windows.Shapes.Path;

namespace OpenVerse.Decker.Data;

public sealed class CardArtworkView : UserControl
{
    private const string ReloadGlyph =
        "M2 12C2 16.97 6.03 21 11 21C13.39 21 15.68 20.06 17.4 18.4L15.9 16.9C14.63 18.25 12.86 19 11 " +
        "19C4.76 19 1.64 11.46 6.05 7.05C10.46 2.64 18 5.77 18 12H15L19 16H19.1L23 12H20C20 7.03 15.97 " +
        "3 11 3C6.03 3 2 7.03 2 12Z";

    private readonly Image _image = new() { Stretch = Stretch.UniformToFill };
    private readonly Viewbox _placeholder;

    public Artwork Art { get; internal set; }

    public CardArtworkView(Artwork art, Brush fallbackFill)
    {
        Art = art;
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);
        _placeholder = new Viewbox
        {
            Width = 20,
            Height = 20,
            Child = new ShapePath
            {
                Data = Geometry.Parse(ReloadGlyph),
                Fill = new SolidColorBrush(Color.FromRgb(0x6A, 0x6A, 0x72)),
            },
        };

        Content = new Grid
        {
            Background = fallbackFill,
            Children = { _placeholder, _image },
        };
    }

    internal void Show(BitmapSource bitmap)
    {
        _image.Source = bitmap;
        _placeholder.Visibility = Visibility.Collapsed;
    }

    internal void ResetToPlaceholder()
    {
        _image.Source = null;
        _placeholder.Visibility = Visibility.Visible;
    }

    internal void ShowFallbackOnly()
    {
        _image.Source = null;
        _placeholder.Visibility = Visibility.Collapsed;
    }
}

// one thread on purpose, since several would only fight over the disk
public sealed class CardArtworkLoader : IDisposable
{
    private const int CacheLimit = 500;

    private readonly string _bundleDirectory;
    // The worker takes from the end, so a fast scroll loads what is on screen first
    private readonly List<CardArtworkView> _pending = [];
    private readonly HashSet<CardArtworkView> _queued = [];
    private readonly Dictionary<Artwork, BitmapSource> _cache = [];
    private readonly Queue<Artwork> _cacheOrder = new();
    private readonly object _gate = new();
    private readonly FrameBudgetApplier _applier = new();
    private readonly Thread _worker;
    private bool _disposed;

    public CardArtworkLoader(string bundleDirectory)
    {
        _bundleDirectory = bundleDirectory;
        _worker = new Thread(Work)
        {
            IsBackground = true,
            Name = "card-artwork",
            Priority = ThreadPriority.BelowNormal,
        };
        _worker.Start();
    }

    public bool IsAvailable => Directory.Exists(_bundleDirectory);

    public CardArtworkView CreateView(Artwork art, Brush fallbackFill)
    {
        var view = new CardArtworkView(art, fallbackFill);
        Request(view);
        return view;
    }

    public void Rebind(CardArtworkView view, Artwork art)
    {
        view.Art = art;
        Request(view);
    }

    // Showing the glyph first or going through the dispatcher would flash the placeholder even for a cached picture
    private void Request(CardArtworkView view)
    {
        if (!IsAvailable)
        {
            return;
        }

        BitmapSource? cached;
        lock (_gate)
        {
            if (!_cache.TryGetValue(view.Art, out cached))
            {
                if (_queued.Add(view))
                {
                    _pending.Add(view);
                }
                Monitor.Pulse(_gate);
            }
        }

        if (cached is not null)
        {
            view.Show(cached);
        }
        else
        {
            view.ResetToPlaceholder();
        }
    }

    private void Publish(CardArtworkView view, Artwork art, BitmapSource? bitmap) =>
        view.Dispatcher.BeginInvoke(DispatcherPriority.Background, () => _applier.Enqueue(view, art, bitmap));

    // WPF does part of the work when a bitmap is assigned, so a whole burst in one frame would stutter
    private sealed class FrameBudgetApplier
    {
        private const double BudgetMilliseconds = 3;

        private readonly Queue<(CardArtworkView View, Artwork Art, BitmapSource? Bitmap)> _ready = new();
        private bool _hooked;

        public void Enqueue(CardArtworkView view, Artwork art, BitmapSource? bitmap)
        {
            _ready.Enqueue((view, art, bitmap));
            if (!_hooked)
            {
                _hooked = true;
                CompositionTarget.Rendering += Drain;
            }
        }

        private void Drain(object? sender, EventArgs e)
        {
            var clock = Stopwatch.StartNew();
            while (_ready.Count > 0 && clock.Elapsed.TotalMilliseconds < BudgetMilliseconds)
            {
                var (view, art, bitmap) = _ready.Dequeue();
                if (view.Art != art)
                {
                    continue;
                }
                if (bitmap is null)
                {
                    view.ShowFallbackOnly();
                }
                else
                {
                    view.Show(bitmap);
                }
            }

            if (_ready.Count == 0)
            {
                _hooked = false;
                CompositionTarget.Rendering -= Drain;
            }
        }
    }

    private void Work()
    {
        while (true)
        {
            CardArtworkView view;
            lock (_gate)
            {
                while (_pending.Count == 0 && !_disposed)
                {
                    Monitor.Wait(_gate);
                }
                if (_disposed)
                {
                    return;
                }
                var newest = _pending.Count - 1;
                view = _pending[newest];
                _pending.RemoveAt(newest);
                _queued.Remove(view);
            }

            var art = view.Art;
            BitmapSource? bitmap;
            lock (_gate)
            {
                _cache.TryGetValue(art, out bitmap);
            }
            bitmap ??= Decode(art);
            if (bitmap is null)
            {
                Publish(view, art, null);
                continue;
            }

            lock (_gate)
            {
                if (_cache.TryAdd(art, bitmap))
                {
                    _cacheOrder.Enqueue(art);
                    while (_cacheOrder.Count > CacheLimit)
                    {
                        _cache.Remove(_cacheOrder.Dequeue());
                    }
                }
            }

            Publish(view, art, bitmap);
        }
    }

    private BitmapSource? Decode(Artwork art)
    {
        var path = Path.Combine(_bundleDirectory, art.Bundle + ".unity3d");
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            using var bundle = new ClientBundle(path);
            // A bundle also holds textures for effects and the battle log, so only the name tells which one is the art
            if (bundle.Texture(art.Texture) is { } texture)
            {
                var shrunk = ToTileSize(BitmapSource.Create(
                    texture.Width, texture.Height, 96, 96, PixelFormats.Bgra32, null, texture.Pixels, texture.Width * 4), art);
                shrunk.Freeze();
                return shrunk;
            }
        }
        catch (Exception)
        {
            // a corrupt or half downloaded bundle
        }
        return null;
    }

    // Unity stores the rows bottom up, hence the negative scale
    private static BitmapSource ToTileSize(BitmapSource source, Artwork art)
    {
        var scaled = new TransformedBitmap(source, new ScaleTransform(
            art.Width / (double)source.PixelWidth, -art.Height / (double)source.PixelHeight));
        var stride = scaled.PixelWidth * 4;
        var pixels = new byte[stride * scaled.PixelHeight];
        scaled.CopyPixels(pixels, stride, 0);
        return BitmapSource.Create(
            scaled.PixelWidth, scaled.PixelHeight, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            Monitor.PulseAll(_gate);
        }
    }
}
