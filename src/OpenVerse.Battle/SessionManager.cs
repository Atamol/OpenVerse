using System.Collections.Concurrent;

namespace OpenVerse.Battle;

public sealed class SessionManager
{
    readonly ConcurrentDictionary<string, Session> _byId = new();
    readonly ConcurrentDictionary<string, List<Session>> _byBattle = new();
    readonly ConcurrentDictionary<string, long> _leftAt = new();
    const int ReturnMs = 60_000;
    // players whose battle was decided or whose seat was given away meanwhile. The client gives up after 180 seconds at the latest
    readonly ConcurrentDictionary<(string Battle, string Device), (Session Player, long At)> _late = new();
    const int LateMs = 180_000;

    public void Add(Session s)
    {
        _byId[s.Id] = s;
        _byBattle.AddOrUpdate(s.BattleId, [s], (_, list) => { lock (list) { list.Add(s); return list; } });
    }

    public Session? Returning(string battleId, string device)
    {
        if (device.Length == 0) return null;
        // Two copies on one PC share a UDID, so the one that is missing comes first
        var known = ByBattle(battleId).Where(s => s.Device == device && !Abandoned(s))
            .OrderByDescending(s => s.Away).ThenBy(s => s.LastHeard).FirstOrDefault();
        return known ?? (_late.TryGetValue((battleId, device), out var late) ? late.Player : null);
    }

    public bool Has(Session s) => _byId.ContainsKey(s.Id);

    // A client that is there says something every five seconds
    public static bool Silent(Session s) => DateTimeOffset.UtcNow - s.LastHeard > TimeSpan.FromSeconds(10);

    // A client can start over before the relay notices that its last line is dead, and nobody comes back to that one
    public bool Abandoned(Session s) =>
        s.Device is { Length: > 0 } && Silent(s) && ByBattle(s.BattleId).Any(o => o != s && o.Device == s.Device && o.Since > s.LastHeard);

    public void Forget(string battleId, string device) => _late.TryRemove((battleId, device), out _);

    // Between a battle and the room a client has no line, and it is still that player's seat
    public bool HasSeat(string battleId, string device) =>
        ByBattle(battleId).Any(s => s.Device == device && !s.Left)
        || _late.TryGetValue((battleId, device), out var late) && !late.Player.Left && Environment.TickCount64 - late.At < LateMs;

    public bool Remove(Session s)
    {
        if (!_byId.TryRemove(s.Id, out _)) return false;
        var now = Environment.TickCount64;
        foreach (var (key, late) in _late)
            if (now - late.At > LateMs) _late.TryRemove(key, out _);
        if ((s.MatchedSent || s.Left) && s.Device.Length > 0) _late[(s.BattleId, s.Device)] = (s, now);
        if (_byBattle.TryGetValue(s.BattleId, out var list))
            lock (list)
            {
                list.Remove(s);
                if (list.Count > 0) return true;
                _byBattle.TryRemove(s.BattleId, out _);
                _leftAt[s.BattleId] = now - AwayMs(s);
            }
        return true;
    }

    static long AwayMs(Session s) => s.Away ? (long)(DateTimeOffset.UtcNow - s.AwaySince).TotalMilliseconds : 0;

    // Both clients drop their socket after a battle and dial again, so an empty room may only be changing scenes
    public string[] Rooms()
    {
        var now = Environment.TickCount64;
        foreach (var (id, at) in _leftAt)
            if (now - at > ReturnMs) _leftAt.TryRemove(id, out _);
        return _byBattle.Keys.Where(id => ByBattle(id).Any(s => AwayMs(s) <= ReturnMs)).Union(_leftAt.Keys).ToArray();
    }

    // Callers iterate this while Add and Remove change the list
    public IReadOnlyList<Session> ByBattle(string battleId)
    {
        if (!_byBattle.TryGetValue(battleId, out var list)) return Array.Empty<Session>();
        lock (list) return list.ToArray();
    }

    public bool HasLeft(string battleId, string device) =>
        ByBattle(battleId).Concat(_late.Values.Select(l => l.Player))
            .Where(s => s.BattleId == battleId && s.Device == device)
            .MaxBy(s => s.Since) is { Left: true };

    // The room can also hold broken lines, players still in the last battle, and somebody whose seat was given away
    public Session? Peer(Session self) =>
        ByBattle(self.BattleId).Reverse().Where(s => s.Id != self.Id && !s.Left)
            .OrderBy(s => s.Device is { Length: > 0 } && s.Device == self.Device)
            .ThenBy(s => s.MatchedSent != self.MatchedSent)
            .ThenBy(s => !s.Entered)
            .ThenBy(s => s.Away)
            .FirstOrDefault();
}
