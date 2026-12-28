using System.Collections.Concurrent;

namespace OpenVerse.Engine;

// Booting a pair costs an engine's startup, so they are pooled and reused, and free memory limits how many there can be
public sealed class MirrorPool : IDisposable
{
    // A pair late in its match holds 150 to 190 MB, and more until the GC gets to it
    public const long PairBytes = 250L << 20;
    // before its first match
    const long BootBytes = 130L << 20;
    // kept free for the game and the rest of the machine
    public const long SpareBytes = 1024L << 20;

    readonly string _csv;
    readonly int? _cap;
    readonly Func<long?> _available;
    readonly Func<long> _held;
    readonly long _base;
    readonly ConcurrentBag<MirrorPair> _idle = new();
    readonly ConcurrentDictionary<string, MirrorPair> _out = new();
    readonly object _build = new();
    int _built;

    public MirrorPool(string cardMasterCsv, int? cap = null, MirrorPair? warm = null,
                      Func<long?>? available = null, Func<long>? held = null)
    {
        _csv = cardMasterCsv;
        _cap = cap is { } c ? Math.Max(1, c) : null;
        _available = available ?? HostMemory.Available;
        _held = held ?? (() => Environment.WorkingSet);
        _base = _held();
        if (warm is null) return;
        _base -= BootBytes;
        _idle.Add(warm);
        _built = 1;
    }

    public int Built => Volatile.Read(ref _built);
    public int Rented => _out.Count;
    public string[] Rooms => _out.Keys.ToArray();

    // the rooms already playing included, null for no limit
    public int? MaxRooms => Max(SpareBytes);

    int? Max(long spare)
    {
        if (_available() is not { } free) return _cap;
        var built = Built;
        // A pair early in its match has yet to grow into the memory that still looks free
        var toGrow = Math.Max(0, built * PairBytes - Math.Max(0, _held() - _base));
        var byMemory = built + (int)Math.Max(0, (free - spare - toGrow) / PairBytes);
        return _cap is { } cap ? Math.Min(cap, byMemory) : byMemory;
    }

    // null makes the caller relay with no engine, so do not turn it into a throw. A room already open may take the spare too
    public MirrorPair? Rent(string battleId)
    {
        if (_out.TryGetValue(battleId, out var already)) return already;
        if (!_idle.TryTake(out var pair))
        {
            lock (_build)
            {
                if (Max(0) is { } max && Built >= max) return null;
                Interlocked.Increment(ref _built);
            }
            pair = MirrorPair.Boot(_csv, $"engine{Built}");
            if (!pair.Ready)
            {
                Interlocked.Decrement(ref _built);
                pair.Dispose();
                return null;
            }
        }
        return _out.TryAdd(battleId, pair) ? pair : Give(pair, battleId);
    }

    MirrorPair Give(MirrorPair spare, string battleId)
    {
        _idle.Add(spare);
        return _out[battleId];
    }

    public void Release(string battleId)
    {
        if (!_out.TryRemove(battleId, out var pair)) return;
        pair.End((_, _, _) => { });
        if (!pair.Stuck) { _idle.Add(pair); return; }
        _ = Task.Run(() =>
        {
            if (pair.WaitIdle()) { _idle.Add(pair); return; }
            Interlocked.Decrement(ref _built);
            Console.WriteLine($"MirrorPool: a pair of room {battleId} hangs and is not used again");
        });
    }

    public void Dispose()
    {
        foreach (var id in _out.Keys.ToArray()) Release(id);
        while (_idle.TryTake(out var p)) p.Dispose();
    }
}
