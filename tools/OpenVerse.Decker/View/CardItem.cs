using CommunityToolkit.Mvvm.ComponentModel;
using OpenVerse.Decker.Data;
using OpenVerse.Decker.Internal;

namespace OpenVerse.Decker.View;

public sealed class CardItem : ObservableObject
{
    public int CardId { get; }
    public string Name { get; }
    public CardType Type { get; }
    public int Clan { get; }
    public int Cost { get; }
    public int Power { get; }
    public int Life { get; }
    public int Rarity { get; }
    public int PictureId { get; }
    public bool IsResurgent { get; }

    // Power is -1 for everything except followers
    public bool HasStats => Power >= 0;

    public int Count
    {
        get => _count;
        set => SetProperty(ref _count, value);
    }
    private int _count;

    public CardItem(int cardId, string name, CardStats stats, int count = 0)
    {
        CardId = cardId;
        Name = name;
        Type = stats.CardType;
        Clan = stats.Clan;
        Cost = stats.Cost;
        Power = stats.Power;
        Life = stats.Life;
        Rarity = stats.Rarity;
        PictureId = stats.PictureId;
        IsResurgent = stats.IsResurgent;
        _count = count;
    }

    public static string TypeNameOf(CardStats stats) => I18n.Text($"Type{stats.CardType.Kind()}") ?? "?";
}
