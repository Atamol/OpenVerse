using System.Collections.Concurrent;

namespace OpenVerse.Battle;

public sealed class SessionManager
{
    readonly ConcurrentDictionary<string, Session> _byId = new();
    readonly ConcurrentDictionary<string, List<Session>> _byBattle = new();
    readonly ConcurrentDictionary<string, long> _leftAt = new();
    const int ReturnMs = 60_000;

    public void Add(Session s)
    {
        _byId[s.Id] = s;
        _byBattle.AddOrUpdate(s.BattleId, [s], (_, list) => { lock (list) { list.Add(s); return list; } });
    }

    public void Remove(Session s)
    {
        _byId.TryRemove(s.Id, out _);
        if (_byBattle.TryGetValue(s.BattleId, out var list))
            lock (list)
            {
                list.Remove(s);
                if (list.Count > 0) return;
                _byBattle.TryRemove(s.BattleId, out _);
                _leftAt[s.BattleId] = Environment.TickCount64;
            }
    }

    // Both clients drop their socket after a battle and dial again, so an empty room may only be changing scenes
    public string[] Rooms()
    {
        var now = Environment.TickCount64;
        foreach (var (id, at) in _leftAt)
            if (now - at > ReturnMs) _leftAt.TryRemove(id, out _);
        return _byBattle.Keys.Union(_leftAt.Keys).ToArray();
    }

    // Callers iterate this while Add and Remove change the list
    public IReadOnlyList<Session> ByBattle(string battleId)
    {
        if (!_byBattle.TryGetValue(battleId, out var list)) return Array.Empty<Session>();
        lock (list) return list.ToArray();
    }

    public Session? Peer(Session self) =>
        ByBattle(self.BattleId).FirstOrDefault(s => s.Id != self.Id);
}
