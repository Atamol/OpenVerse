using System.Collections.Concurrent;
using System.Text.Json;
using OpenVerse.Common;

namespace OpenVerse.Api;

// A stock client cannot get a new button, so opening the guild screen is the switch for the Unlimited unlocks. The
// search list shows the state, as the only text there the server fills in
public sealed class GuildHandler
{
    // GuildInfo.eGUILD_STATUS.NOT_JOINING, which opens the search category. The chat one would need a chat backend
    const int NotJoining = 0;
    const int OnlyInvite = 3;  // JoinConditionType, the one with no join button
    const int Unlimited = 15;  // ActivityType

    // NetworkDefine.MAINTENANCE_TYPE.GUILD_MAINTENANCE. NetworkTask answers 2000-2999 with a popup that closes and
    // changes nothing
    public const int GuildMaintenance = 2054;

    // Browsing the screen sends these, so they must not raise a dialog. Each task parses its shape without checking
    static readonly Dictionary<string, string> EmptyReads = new()
    {
        ["invited_guild_list"] = """{"list":[]}""",
        ["join_request_list"] = """{"list":[]}""",
        ["invite_user_list"] = """{"list":[]}""",
        ["friend_list"] = "[]",
        ["emblem_list"] = """{"guild_emblem_list":[]}""",
    };

    readonly UnlockStore _unlocks;
    readonly ConcurrentDictionary<string, byte> _armed = new();

    public GuildHandler(UnlockStore unlocks) => _unlocks = unlocks;

    // guild/info is not once per visit, since the 申請中 tab runs it again, and a flip on each would undo the user's. Only
    // arriving from home counts, and that always passes through mypage
    public void ArmFromHome(string userKey) => _armed[userKey] = 0;

    public static bool CanHandle(string path) =>
        path.Contains("/guild/", StringComparison.OrdinalIgnoreCase) ||
        path.Contains("/guild_chat/", StringComparison.OrdinalIgnoreCase);

    public (int ResultCode, string Data) Handle(string path, string userKey)
    {
        var name = path[(path.LastIndexOf('/') + 1)..];
        if (name == "info") return (1, Info(userKey));
        if (name == "search_guild") return (1, Serialize(new Dictionary<string, object> { ["list"] = new[] { Row(userKey) } }));
        if (name == "others_info")
            return (1, Serialize(new Dictionary<string, object>
            {
                ["guild"] = new Dictionary<string, object> { ["detail"] = Row(userKey) },
            }));
        if (EmptyReads.TryGetValue(name, out var empty)) return (1, empty);
        // Everything left changes something: create, join, invite, leave, breakup, remove, chat
        return (GuildMaintenance, "{}");
    }

    // GuildInfo parses max_member_num, max_sub_leader_num, guild_status and usable_stamp_list without checking for them
    string Info(string userKey)
    {
        if (_armed.TryRemove(userKey, out _))
            Console.WriteLine($"  [guild] unlimited unlock -> {(_unlocks.Toggle(userKey) ? "ON" : "OFF")} for {userKey}");
        return Serialize(new Dictionary<string, object>
        {
            ["max_member_num"] = 1,
            ["max_sub_leader_num"] = 0,
            ["guild_status"] = NotJoining,
            ["usable_stamp_list"] = Array.Empty<int>(),
        });
    }

    object Row(string userKey)
    {
        var on = _unlocks.IsOn(userKey);
        var pending = _unlocks.ReloadPending(userKey);
        var state = on ? "ON" : "OFF";
        return new Dictionary<string, object>
        {
            ["guild_id"] = 1,
            // both languages, as in DeckHandler
            ["guild_name"] = pending
                ? $"アンリミテッド解放 / Unlimited unlock: {state} (未反映 / pending)"
                : $"アンリミテッド解放 / Unlimited unlock: {state}",
            ["guild_emblem_id"] = 1L,
            ["description"] = pending
                ? "ホームに戻ると確認画面が表示されます．「タイトルへ戻る」を押し，再度ログインすると反映されます．\n" +
                  "Go back home and a dialog shows up. Its back to title button logs you in again and applies it."
                : on
                    ? "リサージェントカードを使用でき，同名カードを40枚まで入れられます．もう一度ギルドを開くとオフになります．\n" +
                      "Resurgent cards are allowed and a deck can hold up to 40 copies of a card. Open guild again to turn it off."
                    : "もう一度ギルドを開くとオンになります．オンの間は，リサージェントカードを使用でき，同名カードを40枚まで入れられます．\n" +
                      "Open guild again to turn it on. While it is on, resurgent cards are allowed and a deck can hold up to 40 copies of a card.",
            ["join_condition"] = OnlyInvite,
            ["activity"] = Unlimited,
            ["member_num"] = 1,
            ["leader_name"] = "OpenVerse",
            ["leader_viewer_id"] = 0,
        };
    }

    static string Serialize(object o) => JsonSerializer.Serialize(o);
}
