using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace OpenVerse.Common;

public sealed class UserProfile
{
    public long ViewerId { get; set; }
    public string Name { get; set; } = "";
    public long EmblemId { get; set; }
    public int DegreeId { get; set; }
    public string CountryCode { get; set; } = "";
    public int Rank { get; set; }
    public int MaxRank { get; set; }
    public int BattlePoint { get; set; }
    public int IsOfficial { get; set; }
}

public sealed class UserStore
{
    readonly ConcurrentDictionary<string, UserProfile> _byUdid = new();

    public bool Knows(string udid) => _byUdid.ContainsKey(udid);

    public UserProfile GetOrCreate(string udid) =>
        _byUdid.GetOrAdd(udid, key => new UserProfile { ViewerId = IdFor(key), Name = "player_" + key[^6..] });

    // The client keeps the first id it gets, often from a server on its own PC, so counting up would give everyone the same one
    static long IdFor(string udid) =>
        100_000_000 + BitConverter.ToUInt32(SHA256.HashData(Encoding.UTF8.GetBytes(udid))) % 900_000_000;

    public void Set(string udid, UserProfile p) => _byUdid[udid] = p;
}
