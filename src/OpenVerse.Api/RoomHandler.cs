using System.Collections.Concurrent;
using System.Text.Json;
using OpenVerse.Battle;
using OpenVerse.Common;

namespace OpenVerse.Api;

public sealed class RoomHandler
{
    readonly RoomStore _rooms;
    readonly UserStore _users;
    readonly Func<string, int, Deck?> _decks;
    readonly BattleDeckStore _battleDecks;
    readonly Func<BattleRooms?> _battleRooms;
    readonly Func<string, string, bool> _hasSeat;
    readonly object _creating = new();
    readonly ConcurrentDictionary<string, (int No, Deck? Chosen)> _deckByUdid = new();

    // The client has its own message for each
    public const int NoSuchRoom = 1751, RoomFull = 1752, TooManyRooms = 1754;
    const int DialMs = 60_000;

    public RoomHandler(RoomStore rooms, UserStore users, Func<string, int, Deck?> decks, BattleDeckStore battleDecks,
                       Func<BattleRooms?>? battleRooms = null, Func<string, string, bool>? hasSeat = null)
    {
        _battleRooms = battleRooms ?? (() => null);
        _hasSeat = hasSeat ?? ((_, _) => false);
        _rooms = rooms;
        _users = users;
        _decks = decks;
        _battleDecks = battleDecks;
    }

    public static bool CanHandle(string path) =>
        path.StartsWith("/shadowverse/open_room/", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("/shadowverse/open_room_battle/", StringComparison.OrdinalIgnoreCase);

    public (int ResultCode, string Data) Handle(string path, string reqJson, string ownerUdid, string sourceIp = "", string node = "")
    {
        if (sourceIp.Length > 0) _ipByUdid[ownerUdid] = sourceIp;
        if (path.EndsWith("/enter_room", StringComparison.Ordinal)) return Enter(ownerUdid, reqJson, node);
        if (!path.EndsWith("/create_room", StringComparison.Ordinal)) return (1, HandleCore(path, reqJson, ownerUdid, node));
        lock (_creating)
            return Full(ownerUdid) ? (TooManyRooms, "{}") : (1, HandleCore(path, reqJson, ownerUdid, node));
    }

    bool Full(string ownerUdid)
    {
        if (_battleRooms() is not { Max: { } max } battle) return false;
        // A client that died never closes its room, so the store only grows, and a socket can name any room it likes to the
        // battle server, so neither list works alone. The owner's last room goes away with this one
        var now = Environment.TickCount64;
        var open = _rooms.All.Count(r => r.OwnerUdid != ownerUdid
                                         && (battle.Present.Contains(r.RoomId) || now - r.CreatedAt < DialMs))
                   // battles still going after an API restart
                   + battle.Playing.Count(id => _rooms.Get(id) is null);
        if (open < max) return false;
        Console.WriteLine($"RoomHandler: {open} rooms open and this machine has memory for {max}, not opening another");
        return true;
    }

    // The client picks its own viewer_id and two installs can pick the same one, so the IP is what tells them apart
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _ipByUdid = new();

    // node is the address the caller reached this server on, so everyone gets one that works from where they are
    string HandleCore(string path, string reqJson, string ownerUdid, string node)
    {
        using var doc = JsonDocument.Parse(reqJson);
        var root = doc.RootElement;
        var name = path[(path.LastIndexOf('/') + 1)..];
        return name switch
        {
            "create_room" => Create(ownerUdid, root, node),
            "leave_room" => Leave(ownerUdid, root),
            "close_room" => Close(ownerUdid),
            "force_release_room" => ForceRelease(ownerUdid),
            "initialize_room_battle" => InitializeBattle(root),
            "do_matching" => DoMatching(ownerUdid, node),
            "set_deck" => SetDeck(ownerUdid, root),
            "deck_entry" or "ban_deck" or "finish_load"
                => JsonSerializer.Serialize(new { result_reason = 0 }),
            "finish" or "force_finish" => Finish(root),
            "kick_room" or "force_kick_room" => Kick(ownerUdid),
            _ => "{}",
        };
    }

    string SetDeck(string udid, JsonElement root)
    {
        var no = GetInt(root, "deck_no");
        _deckByUdid[udid] = (no, _decks(udid, no));
        return JsonSerializer.Serialize(new { result_reason = 0 });
    }

    // RoomBattleFinishTask.Parse bails on empty data, and the result screen then gives up with the 3502 title popup
    string Finish(JsonElement root) =>
        JsonSerializer.Serialize(new
        {
            battle_result = GetInt(root, "battle_result"),
            get_class_experience = 0,
            class_experience = 0,
        });

    string DoMatching(string udid, string node)
    {
        var room = _rooms.FindByUser(udid);
        if (room is null)
            return JsonSerializer.Serialize(new { matching_state = 0, retry_period = 1, timeout_period = 60 });
        WriteBattleDeck(room, udid);
        return JsonSerializer.Serialize(new
        {
            matching_state = room.OwnerUdid == udid ? 3007 : 3004,
            timeout_period = 60,
            retry_period = 1,
            battle_id = room.BattleId,
            node_server_url = node,
            // The unlock flattens the clan column of master 1 only. This is unconditional because switching off does not
            // reload the master, so that client holds the flattened one until its next login
            card_master_id = 2,
        });
    }

    void WriteBattleDeck(Room room, string udid)
    {
        if (!_deckByUdid.TryGetValue(udid, out var picked))
        {
            Console.WriteLine($"WriteBattleDeck: no set_deck for udid={udid}");
            return;
        }
        // The deck builder can delete the deck while the room waits
        var deck = _decks(udid, picked.No) ?? picked.Chosen;
        var isOwner = room.OwnerUdid == udid;
        Console.WriteLine($"WriteBattleDeck udid={udid} roomId={room.RoomId} isOwner={isOwner} deckNo={picked.No} found={deck is not null} cards={deck?.CardIdArray.Length ?? 0}");
        if (deck is null) return;
        // Counting cards is a guess, and in a mixed-class deck it picks a class the player never chose
        var classId = deck.ClassId is >= 1 and <= 8 ? deck.ClassId : ClassOf(deck.CardIdArray);
        _battleDecks.Set(new BattleDeck
        {
            RoomId = room.RoomId,
            IsOwner = isOwner,
            ClassId = classId,
            SubClassId = deck.SubClassId,
            CharaId = LeaderOf(deck, classId),
            SleeveId = deck.SleeveId,
            LeaderSkinId = deck.LeaderSkinId,
            CardIds = deck.CardIdArray,
            UserName = _users.GetOrCreate(udid).Name,
            SourceIp = _ipByUdid.GetValueOrDefault(udid, ""),
        });
    }

    // The battle reads only charaId for the leader, so a random skin is rolled here. Every usable skin id is also a chara id
    static int LeaderOf(Deck deck, int classId)
    {
        if (deck.IsRandomLeaderSkin && deck.LeaderSkinIdList.Length > 0)
            return deck.LeaderSkinIdList[Random.Shared.Next(deck.LeaderSkinIdList.Length)];
        return deck.LeaderSkinId > 0 ? deck.LeaderSkinId : classId;
    }

    // only for a deck that never recorded its class. A card's class is its 100,000s digit
    static int ClassOf(int[] cardIds)
    {
        var digits = cardIds.Select(c => c / 100000 % 10).Where(d => d is >= 1 and <= 8).ToList();
        return digits.Count > 0 ? digits.GroupBy(d => d).OrderByDescending(g => g.Count()).First().Key : 1;
    }

    string Create(string ownerUdid, JsonElement root, string node)
    {
        _users.GetOrCreate(ownerUdid);
        var room = _rooms.Create(
            ownerUdid,
            GetInt(root, "battle_type"),
            GetInt(root, "battle_rule"),
            GetInt(root, "deck_format"),
            GetInt(root, "two_pick_type"),
            GetInt(root, "can_friend_watch") == 1,
            GetInt(root, "can_guild_watch") == 1);
        return JsonSerializer.Serialize(new
        {
            room_id = room.RoomId,
            display_room_id = room.RoomId,
            is_invitation_user = false,
            is_enabled_all_card = true,
            node_server_url = node,
            battle_id = room.BattleId,
        });
    }

    // The visitor's battle connection opens a moment after Enter
    bool Taken(Room room, string udid) =>
        room.VisitorUdid is { } seated && seated != udid
        && (Environment.TickCount64 - room.EnteredAt < DialMs || _hasSeat(room.RoomId, seated));

    (int ResultCode, string Data) Enter(string visitorUdid, string reqJson, string node)
    {
        using var doc = JsonDocument.Parse(reqJson);
        if (_rooms.Get(GetString(doc.RootElement, "room_id") ?? "") is not { } room) return (NoSuchRoom, "{}");
        lock (room)
        {
            if (Taken(room, visitorUdid)) return (RoomFull, "{}");
            _rooms.Enter(visitorUdid, room.RoomId);
        }
        var owner = _users.GetOrCreate(room.OwnerUdid);
        _users.GetOrCreate(visitorUdid);
        return (1, JsonSerializer.Serialize(new
        {
            result_reason = 0,
            is_friend = 0,
            guild_id = 0,
            oppo_guild_id = 0,
            oppo_info = new
            {
                oppoId = owner.ViewerId,
                battlePoint = owner.BattlePoint,
                degreeId = owner.DegreeId,
                emblemId = owner.EmblemId,
                country_code = owner.CountryCode,
                rank = owner.Rank,
                max_rank = owner.MaxRank,
                userName = owner.Name,
                isOfficial = owner.IsOfficial,
            },
            node_server_url = node,
            battle_id = room.BattleId,
            is_invitation_user = false,
            is_enabled_all_card = true,
            battle_type = room.BattleType,
            battle_rule = room.BattleRule,
            deck_format = room.DeckFormat,
            two_pick_type = room.TwoPickType,
        }));
    }

    string Leave(string udid, JsonElement root)
    {
        _rooms.Leave(GetString(root, "room_id") ?? "", udid);
        return JsonSerializer.Serialize(new { result_reason = 0, room_result = 1 });
    }

    // The request does not say which room or whom
    string Kick(string ownerUdid)
    {
        if (_rooms.FindByOwner(ownerUdid) is { } room) room.VisitorUdid = null;
        return JsonSerializer.Serialize(new { result_reason = 0, room_result = 1 });
    }

    string Close(string ownerUdid)
    {
        var room = _rooms.FindByOwner(ownerUdid);
        if (room is not null) _rooms.Close(room.RoomId);
        return "{}";
    }

    // The visitor sends this when the owner is gone
    string ForceRelease(string visitorUdid)
    {
        if (_rooms.All.FirstOrDefault(r => r.VisitorUdid == visitorUdid) is { } room) _rooms.Close(room.RoomId);
        return JsonSerializer.Serialize(new { room_result = 1 });
    }

    string InitializeBattle(JsonElement root)
    {
        var room = _rooms.Get(GetString(root, "room_id") ?? "");
        return JsonSerializer.Serialize(new
        {
            battle_id = room?.BattleId ?? "",
            my_battle_result = new { },
            opponent_battle_result = new { },
            used_deck = 0,
            is_settled = 0,
        });
    }

    static int GetInt(JsonElement e, string k) =>
        e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;
    static string? GetString(JsonElement e, string k) =>
        e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
