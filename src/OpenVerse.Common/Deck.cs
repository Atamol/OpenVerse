namespace OpenVerse.Common;

public sealed class Deck
{
    // The server doesn't read the client's text language, so the name carries both. 0.4.0 and earlier only had the old one
    public const string StarterName = "スターター / Starter", OldStarterName = "スターター";

    public int DeckNo { get; set; }
    public string UserKey { get; set; } = "";
    public int Format { get; set; }
    public int ClassId { get; set; }
    public int SubClassId { get; set; } = 10;
    public string DeckName { get; set; } = "";
    public long SleeveId { get; set; } = 3000011L;
    public int LeaderSkinId { get; set; }
    public bool IsRandomLeaderSkin { get; set; }
    public int[] LeaderSkinIdList { get; set; } = [];
    public string? RotationId { get; set; }
    public int[] CardIdArray { get; set; } = [];
    public int DisplayOrder { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public bool IsDeleted { get; set; }
    public long Revision { get; set; }
    public long OrderRevision { get; set; }

    // Two PCs match decks by CreatedAt, so a copy needs its own
    public Deck Copy(string name)
    {
        var copy = (Deck)MemberwiseClone();
        (copy.DeckNo, copy.DeckName, copy.CreatedAt) = (0, name, DateTime.UtcNow);
        return copy;
    }
}
