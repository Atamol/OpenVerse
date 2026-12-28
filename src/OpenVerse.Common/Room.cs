using System.Collections.Concurrent;

namespace OpenVerse.Common;

public sealed class Room
{
    public string RoomId { get; set; } = "";
    public string BattleId { get; set; } = "";
    public string OwnerUdid { get; set; } = "";
    public string? VisitorUdid { get; set; }
    public long EnteredAt { get; set; }
    public int BattleType { get; set; }
    public int BattleRule { get; set; }
    public int DeckFormat { get; set; }
    public int TwoPickType { get; set; }
    public bool CanFriendWatch { get; set; }
    public bool CanGuildWatch { get; set; }
    public long CreatedAt { get; } = Environment.TickCount64;
}

public sealed class RoomStore
{
    readonly ConcurrentDictionary<string, Room> _rooms = new();

    public Room Create(string ownerUdid, int battleType, int battleRule, int deckFormat, int twoPickType, bool canFriendWatch, bool canGuildWatch)
    {
        for (int attempt = 0; attempt < 32; attempt++)
        {
            var roomId = Random.Shared.Next(10000, 100000).ToString();
            var room = new Room
            {
                RoomId = roomId,
                BattleId = Guid.NewGuid().ToString("N"),
                OwnerUdid = ownerUdid,
                BattleType = battleType,
                BattleRule = battleRule,
                DeckFormat = deckFormat,
                TwoPickType = twoPickType,
                CanFriendWatch = canFriendWatch,
                CanGuildWatch = canGuildWatch,
            };
            if (_rooms.TryAdd(roomId, room))
            {
                LeaveOthers(ownerUdid, room);
                return room;
            }
        }
        throw new InvalidOperationException("failed to allocate a unique room_id");
    }

    // A crash leaves a client in its last room, and FindByOwner and FindByUser could pick that
    void LeaveOthers(string udid, Room now)
    {
        foreach (var (id, old) in _rooms)
        {
            if (old == now) continue;
            if (old.OwnerUdid == udid) _rooms.TryRemove(id, out _);
            else if (old.VisitorUdid == udid) old.VisitorUdid = null;
        }
    }

    public IEnumerable<Room> All => _rooms.Values;

    public Room? Get(string roomId) => _rooms.TryGetValue(roomId, out var r) ? r : null;

    public Room? FindByOwner(string ownerUdid) =>
        _rooms.Values.FirstOrDefault(r => r.OwnerUdid == ownerUdid);

    public Room? FindByUser(string udid) =>
        _rooms.Values.FirstOrDefault(r => r.OwnerUdid == udid || r.VisitorUdid == udid);

    public Room? Enter(string visitorUdid, string roomId)
    {
        if (!_rooms.TryGetValue(roomId, out var r)) return null;
        (r.VisitorUdid, r.EnteredAt) = (visitorUdid, Environment.TickCount64);
        LeaveOthers(visitorUdid, r);
        return r;
    }

    // A visitor who was thrown out can say so late, when the next one is already in
    public void Leave(string roomId, string visitorUdid)
    {
        if (_rooms.TryGetValue(roomId, out var r) && r.VisitorUdid == visitorUdid) r.VisitorUdid = null;
    }

    public bool Close(string roomId) => _rooms.TryRemove(roomId, out _);
}
