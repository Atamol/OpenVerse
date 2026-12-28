using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AssetsTools.NET.Extra;

namespace OpenVerse.Decker.Data;

public enum CardNumber { Cost, Attack, Life }

public sealed class CardParts
{
    // for the label of a number, in pixels of the digit texture
    private const int LabelSize = 129, Advance = 41, EdgeWidth = 2;

    // places in the client's digit texture, fixed because the game no longer changes
    private static readonly (int X, int Y, int Width, int Height, int Left, int Top)[] Digits =
    [
        (195, 332, 41, 59, 0, 38), (281, 327, 35, 59, 4, 38), (105, 334, 43, 59, -2, 38), (318, 74, 42, 63, -3, 38),
        (273, 75, 43, 63, -2, 34), (436, 0, 40, 66, -1, 36), (0, 84, 41, 65, 0, 33), (391, 0, 43, 66, 0, 38),
        (238, 330, 41, 59, 0, 38), (43, 80, 40, 65, 0, 38),
    ];

    // places in the client's texture of common parts, Neutral first
    private static readonly (int X, int Y)[] ClassButtons =
    [
        (3330, 1698), (2010, 1182), (1725, 1204), (2010, 795), (2010, 537), (2010, 279), (2010, 21), (2538, 1698), (3066, 1698),
    ];

    private static readonly Color Ink = Color.FromRgb(255, 253, 235);

    private static readonly IReadOnlyDictionary<CardNumber, Color> Edges = new Dictionary<CardNumber, Color>
    {
        [CardNumber.Cost] = Color.FromRgb(0, 51, 0),
        [CardNumber.Attack] = Color.FromRgb(51, 51, 102),
        [CardNumber.Life] = Color.FromRgb(102, 51, 51),
    };

    private readonly Dictionary<string, ImageSource> _frames = [];
    private readonly Dictionary<int, ImageSource> _gems = [];
    private readonly Dictionary<int, ImageSource> _classButtons = [];
    private readonly Dictionary<(CardNumber, int), ImageSource> _numbers = [];
    private ClientTexture? _digits;

    public CardParts(string bundleDirectory, string game)
    {
        void Read(string name, Action<ClientBundle> read)
        {
            try
            {
                using var bundle = new ClientBundle(Path.Combine(bundleDirectory, name + ".unity3d"));
                read(bundle);
            }
            catch (Exception)
            {
                // A plain one stands in for what is missing or broken
            }
        }

        Read("ui_cardframe", ReadFrames);
        for (var clan = 0; clan <= 8; clan++)
        {
            var name = $"class_card_{clan:D2}";
            Read("card_" + name, bundle =>
            {
                if (bundle.Texture(name) is { } gem)
                {
                    var all = new Int32Rect(0, 0, gem.Width, gem.Height);
                    _gems[clan] = Cut(gem, null, all, all);
                }
            });
        }
        Read("card_class_card_00", bundle =>
        {
            var assets = Path.Combine(game, "Shadowverse_Data", "resources.assets");
            _digits = bundle.TextureOf(assets, "FOT-TsukuAOldMinPr6-E_0");
            if (bundle.TextureOf(assets, "Common") is { } common)
            {
                for (var clan = 0; clan < ClassButtons.Length; clan++)
                {
                    var (x, y) = ClassButtons[clan];
                    _classButtons[clan] = Cut(common, null, new(x, y, 256, 121), new(0, 0, 256, 121));
                }
                if (bundle.TextureOf(assets, "Common_A") is { } alphas)
                {
                    ResurgentMark = Cut(common, alphas, new(512, 1446, 250, 240), new(0, 7, 250, 250));
                }
            }
        });
    }

    public ImageSource Frame(CardType type, int rarity)
    {
        var shape = type switch { CardType.Follower => "unit", CardType.Spell => "spell", _ => "field" };
        var name = $"frame_card_{shape}_{Math.Max(rarity, 1) - 1:D2}";
        if (!_frames.TryGetValue(name, out var frame))
        {
            _frames[name] = frame = PlainFrame(type, rarity);
        }
        return frame;
    }

    public ImageSource? Gem(int clan) => _gems.GetValueOrDefault(clan);

    public ImageSource? ResurgentMark { get; private set; }

    public ImageSource? ClassButton(int clan) => _classButtons.GetValueOrDefault(clan);

    public ImageSource Number(CardNumber kind, int number)
    {
        if (!_numbers.TryGetValue((kind, number), out var label))
        {
            var text = number.ToString(CultureInfo.InvariantCulture);
            _numbers[(kind, number)] = label = _digits is { } digits && number is >= 0 and <= 999
                ? Write(digits, text, Edges[kind])
                : PlainNumber(text);
        }
        return label;
    }

    public static Color RarityColor(int rarity) => rarity switch
    {
        1 => Color.FromRgb(0x7A, 0x5C, 0x3E),
        2 => Color.FromRgb(0x8A, 0x91, 0x99),
        3 => Color.FromRgb(0xB3, 0x92, 0x37),
        4 => Color.FromRgb(0x9C, 0x5A, 0x34),
        _ => Color.FromRgb(0x44, 0x44, 0x4A),
    };

    private void ReadFrames(ClientBundle bundle)
    {
        if (bundle.Texture("CardFrame") is not { } colors || bundle.Texture("CardFrame_A") is not { } alphas)
        {
            return;
        }
        foreach (var sprite in bundle.Assets(AssetClassID.MonoBehaviour).Single()["mSprites.Array"].Children)
        {
            int Of(string field) => sprite[field].AsInt;
            _frames[sprite["name"].AsString] = Cut(colors, alphas, new(Of("x"), Of("y"), Of("width"), Of("height")), new(
                Of("paddingLeft"),
                Of("paddingTop"),
                Of("paddingLeft") + Of("width") + Of("paddingRight"),
                Of("paddingTop") + Of("height") + Of("paddingBottom")));
        }
    }

    // "to" has the size of the whole picture, not of the piece. Some textures keep their transparency in a separate grey one
    private static BitmapSource Cut(ClientTexture colors, ClientTexture? greys, Int32Rect from, Int32Rect to)
    {
        var pixels = new byte[to.Width * to.Height * 4];
        var (alphas, alpha) = greys is { } grey ? (grey.Pixels, 1) : (colors.Pixels, 3);
        for (var row = 0; row < from.Height; row++)
        {
            var source = ((colors.Height - 1 - from.Y - row) * colors.Width + from.X) * 4;
            var target = ((to.Y + row) * to.Width + to.X) * 4;
            for (var i = 0; i < from.Width * 4; i += 4)
            {
                colors.Pixels.AsSpan(source + i, 3).CopyTo(pixels.AsSpan(target + i));
                pixels[target + i + 3] = alphas[source + i + alpha];
            }
        }
        return Picture(to.Width, to.Height, PixelFormats.Bgra32, pixels);
    }

    // like the client's labels, which draw the number four more times behind itself as the edge
    private static BitmapSource Write(ClientTexture digits, string number, Color edge)
    {
        var ink = new double[LabelSize * LabelSize];
        var left = (LabelSize - number.Length * Advance) / 2;
        foreach (var digit in number)
        {
            var from = Digits[digit - '0'];
            for (var i = 0; i < from.Width * from.Height; i++)
            {
                var (x, y) = (i % from.Width, i / from.Width);
                var alpha = digits.Pixels[((digits.Height - 1 - from.Y - y) * digits.Width + from.X + x) * 4 + 3] / 255d;
                var to = (from.Top + y) * LabelSize + left + from.Left + x;
                ink[to] = Math.Max(ink[to], alpha);
            }
            left += Advance;
        }

        double Clear(int x, int y) => x is < 0 or >= LabelSize || y is < 0 or >= LabelSize ? 1 : 1 - ink[y * LabelSize + x];
        var pixels = new byte[LabelSize * LabelSize * 4];
        for (var i = 0; i < ink.Length; i++)
        {
            var (x, y) = (i % LabelSize, i / LabelSize);
            var behind = (1 - ink[i]) * (1 - Clear(x - EdgeWidth, y - EdgeWidth) * Clear(x + EdgeWidth, y - EdgeWidth)
                * Clear(x - EdgeWidth, y + EdgeWidth) * Clear(x + EdgeWidth, y + EdgeWidth));
            pixels[i * 4] = (byte)(Ink.B * ink[i] + edge.B * behind);
            pixels[i * 4 + 1] = (byte)(Ink.G * ink[i] + edge.G * behind);
            pixels[i * 4 + 2] = (byte)(Ink.R * ink[i] + edge.R * behind);
            pixels[i * 4 + 3] = (byte)(255 * (ink[i] + behind));
        }
        return Picture(LabelSize, LabelSize, PixelFormats.Pbgra32, pixels);
    }

    private static ImageSource PlainFrame(CardType type, int rarity) => Draw(256, 316, dc =>
    {
        var edge = new Pen(new SolidColorBrush(RarityColor(rarity)), 8);
        dc.DrawRectangle(null, edge, new(31, 42, 184, 238));
        dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x2A, 0x2A, 0x32)), edge, new(31, 36, 184, 27));
        void Plate(CardNumber kind, double x, double y) => dc.DrawEllipse(new SolidColorBrush(Edges[kind]), null, new(x, y), 25, 25);
        Plate(CardNumber.Cost, 40, 45);
        if (type == CardType.Follower)
        {
            Plate(CardNumber.Attack, 50, 257);
            Plate(CardNumber.Life, 198, 257);
        }
    });

    private static ImageSource PlainNumber(string number) => Draw(LabelSize, LabelSize, dc =>
    {
        var text = new FormattedText(number, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(new("Georgia"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), 64, new SolidColorBrush(Ink), 1);
        dc.DrawText(text, new((LabelSize - text.Width) / 2, (LabelSize - text.Height) / 2));
    });

    private static ImageSource Draw(double width, double height, Action<DrawingContext> draw)
    {
        var drawing = new DrawingGroup();
        using (var dc = drawing.Open())
        {
            // Without this the image shrinks to what is drawn on it
            dc.DrawRectangle(Brushes.Transparent, null, new(0, 0, width, height));
            draw(dc);
        }
        var image = new DrawingImage(drawing);
        image.Freeze();
        return image;
    }

    private static BitmapSource Picture(int width, int height, PixelFormat format, byte[] pixels)
    {
        var picture = BitmapSource.Create(width, height, 96, 96, format, null, pixels, width * 4);
        picture.Freeze();
        return picture;
    }
}
