namespace OpenVerse.Decker.Data;

// The files squeeze every picture into a power of two, so the sizes here come from where the client shows it
public readonly record struct Artwork(string Bundle, string Texture, int Width, int Height)
{
    // An id with a tenth digit names one of a card's pictures, such as the evolved one. An id without it means the first
    public static Artwork Card(int pictureId)
    {
        var picture = pictureId > 999_999_999 ? pictureId : pictureId * 10L;
        return new($"card_{picture / 10}0", $"{picture}", 256, 315);
    }

    public static Artwork WideCard(int pictureId) => new($"card_{pictureId}0", $"log_{pictureId}0", 512, 89);

    public static Artwork Leader(int skinId) => new($"ui_class_select_thumbnail_{skinId:D2}", $"class_select_thumbnail_{skinId:D2}", 96, 96);

    public static Artwork Deck(int skinId) => new($"ui_btn_deck_{skinId:D2}", $"btn_deck_{skinId:D2}", 733, 256);
}
