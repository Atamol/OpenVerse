# Protocol

![ja](https://flagcdn.com/20x15/jp.png) [日本語](../protocol.md)

Protocol between the Steam client (App ID 453480, Unity 2020.3.18 LTS, Mono) and its servers. "Required" means the client throws an exception if the key is missing.

## Servers

The client's servers are set in `Wizard.SetUp.InitFrameWorkSettings`. In OpenVerse, the launcher patches them ([server-design.md](server-design.md#patched-game-urls)).

| Server | URL | Scheme |
| --- | --- | --- |
| API | `utoongaize.shadowverse.jp/shadowverse/` | https |
| Assets (CDN) | `shadowverse.akamaized.net/` | https |
| Battle server (Node) | `node_server_url` in the response to room creation, room entry or matching (empty at startup) | ws:// (wss:// also works) |
| Deck codes | `shadowverse-portal.com/api/v1/game_api/` | https |

The client lists the API endpoints in `CuteNetworkDefine.ApiUrlList` (startup, auth, payments) and `ApiType.ApiList` (everything else).

## Encryption (`CryptAES`)

### API: `encrypt` / `EncryptRJ256Api`

- AES-256-CBC / PKCS7, 128-bit blocks
- key = `Cryptographer.generateKeyString()` (random 32 bytes)
- IV = the first 16 characters of `Certification.Udid` with the dashes removed (UTF-8)
- Layout: `[ciphertext][key(32 bytes plaintext)]`

### Battle server: `encryptForNode` / `DecryptRJ256ForNode`

- AES-256-CBC / PKCS7, 128-bit blocks
- key = random 32 bytes, IV = first 16 bytes of the key
- Layout: `[key(32 bytes plaintext)][base64(ciphertext)]`

## Payload format

### API (HTTP)

- Request: `PostParams` is converted to JSON, packed with MessagePack, encrypted with AES and sent as bytes
  - The body is built by `_createBodyMsgpack` (default) or `_createBodyJson`
  - With `encrypt=true` it is encrypted by `CryptAES.encrypt` (`EncryptRJ256Api`)
- Response: `{ data_headers: { result_code, servertime }, data: {...} }`
  - The body is base64 text. With `encrypt=true` it is decrypted by `CryptAES.decrypt`, then read with `MessagePackSerializer.ToJson`
  - `result_code` is `1` on success

### Battle server (Socket.IO)

- Send: `JSON -> encryptForNode -> MessagePackSerializer.Serialize(string)`
- Receive: `Deserialize<string> -> decryptForNode -> MiniJSON`
- Transport: websocket (polling is not used)
- Framing: the URL says `EIO=4`, but it behaves like Engine.IO v3 (the client sends the pings). A message is a text frame starting with `4`, and binary attachments are Socket.IO v2 (`{_placeholder,num}` plus a separate frame starting with `0x04`)
- PingInterval / PingTimeout: fixed at 2000 / 5000 ms in the client

## Auth

The client authenticates with a Steam session ticket and sends `viewer_id`, `steam_id` and `steam_session_ticket` in `PostParams`. OpenVerse doesn't validate the ticket.

A client without a `viewer_id` calls `tool/signup` and reads `viewer_id`, `short_udid` and `udid` from `data_headers` in the response. OpenVerse derives the `viewer_id` from the `UDID`, so a client gets the same one from every server.

## Request headers (`NetworkTask.PrepareHeaders`)

`UDID`, `SHORT_UDID`, `SID`, `PARAM`, `DEVICE`, `APP_VER`, `RES_VER`, `DEVICE_ID`, `DEVICE_NAME`, `GRAPHICS_DEVICE_NAME`, `IP_ADDRESS`, `PLATFORM_OS_VERSION`, `KEYCHAIN`, `IDFA`, `LOCALE`, `LANGUAGE`, `REGION_CODE`, `PLATFORM`, `WSS`, `IPV6_CONNECTION`, `CARD_MASTER_HASH`

Only some requests include `UDID`, such as `tool/signup` and `check/special_title`. Its value is encoded with `Cryptographer.encode`: the first 4 characters are the original length in hex, and after that the 3rd of every 4 characters is an original character with 10 added to its character code. The server maps each `SID` to its `UDID` and uses that to decrypt later requests. `SID` is derived from `viewer_id` and `UDID`, so it changes after `tool/signup`.

## Game startup flow

1. `SetUp.InitFrameWorkSettings`: sets URLs and schemes, calls `NetworkManager.Certification()`
2. `CheckSpecialTitleTask` (`check/special_title`): the first request (encrypt=true, useJson=false). Required: `result_code` and `servertime` in `data_headers`
3. Without a `viewer_id`, the client gets one from `tool/signup`
4. `GameStartCheckTask` (`check/game_start`): gets the state of the user agreements and so on. Required in `data`: `tos_state`, `policy_state`, `kor_authority_state`, `tos_id`, `policy_id`, `kor_authority_id`
5. `load/index`: gets the owned cards, decks and so on. If the card master needs an update, the client gets it from `immutable_data/card_master`
6. `mypage/index`: goes to the home screen

## Deck API

The values of `deck_format` are `0=All, 1=Rotation, 2=Unlimited, 3=PreRotation, 4=Crossover, 5=MyRotation, 10=TwoPick, 20=Sealed, 31=Hof, 33=Windfall, 39=Avatar`. The client's own enum uses different numbers, and `FormatConvertApi` converts between them.

`deck/info` returns the following, depending on the `deck_format` in the request. `data.maintenance_card_list` is always required.

- `0`: `data.user_deck_rotation`, `data.user_deck_unlimited`, `data.user_deck_pre_rotation`, `data.user_deck_crossover`, `data.user_deck_my_rotation`, `data.user_deck_avatar` (all optional)
- otherwise: `data.user_deck_list`

`deck/update` returns the updated deck list in `data.user_deck_list`. `data.achieved_info:{}` and `data.reward_list:[]` are required. The request has these keys, and only Crossover sends `sub_class_id`:

`deck_no, class_id, sub_class_id, leader_skin_id, is_random_leader_skin, leader_skin_id_list, sleeve_id, deck_name, is_delete(0/1), card_id_array, deck_format, rotation_id`

| Path | Request | Main response keys |
| --- | --- | --- |
| `deck/get_empty_deck_number` | `deck_format` | `data.empty_deck_num:int` (0 or less means no free slot) |
| `deck/update_name` | `deck_no, deck_name, deck_format` | `data.user_deck` (a single deck) |
| `deck/update_sleeve` | `deck_no, sleeve_id, deck_format` | `data.user_deck` |
| `deck/update_leader_skin` | `deck_no, leader_skin_id, deck_format` | `data.user_deck` |
| `deck/update_order` | `deck_order:int[], deck_format` | the updated `data.user_deck_list` |
| `deck/delete_deck_list` | `deck_no_list:int[], deck_format` | the updated `data.user_deck_list` |
| `auto_deck/create` | `deck_format, class_id, chosen_card_ids, tournament_id, rotation_id` | `data:[int...]` (card ids of the whole deck, including `chosen_card_ids`) |

- A deck's required keys are `deck_name` (string), `class_id` (int, 1 to 8) and `card_id_array` (int[]). The rest are optional
- The client checks the deckbuilding rules
- Deck sharing (`deck_code` / `deck`) isn't encrypted (`encrypt=false`)

## CPU battle API

The battle runs entirely on the client, and OpenVerse doesn't record the result.

| Path | Request | Main response keys |
| --- | --- | --- |
| `practice/info` | (none) | `data:[{practice_id, text_id, class_id, chara_id, degree_id, ai_deck_level, ai_logic_level, ai_max_life, is_campaign_practice, battle3dfield_id, is_maintenance}...]` |
| `practice/deck_list` | `deck_format` (`0`) | same format as `deck/info` |
| `practice/start` | (none) | `data:{}` (`mission_parameter` is optional) |
| `practice/finish` | `deck_no, is_win, evolve_count, total_turn, enemy_class_id, difficulty, deck_format, class_id, mission, recovery_data` | `data:{get_class_experience, class_experience, class_level, achieved_info, reward_list}` (`achieved_info` can be `{}`) |

- The client selects the AI's deck and logic from its master data (`master_practice_ai_setting`) by class and `ai_deck_level` (`ai_logic_level` is required, but its value is ignored)
- `open_battle_field_id_list` in `load/index` (an array of unlocked background ids) is required to start a battle

## Tournament Winning Decks API

| Path | Request | Main response keys |
| --- | --- | --- |
| `introduce_deck/info` | `series_id` (omitted for the latest) | `data:{series_id, display_format, display_deck_list:[deck+player_name+introduction+thumbnail_card_id], series_list:[{series_id, series_name, is_ts_rotation}]}` |

## Private Match API (HTTP)

| Path | Description | Main response keys |
| --- | --- | --- |
| `open_room/create_room` | create a room (owner) | required: `data.room_id` (5-digit numeric string), `data.node_server_url`, `data.is_invitation_user:bool`. Also returns `data.battle_id` |
| `open_room/enter_room` | enter (visitor) | required: `data.result_reason:int` (0=success). On success also: `data.oppo_info.{oppoId, battlePoint, degreeId, emblemId, country_code, rank, max_rank, userName, isOfficial}`, `data.node_server_url`, `data.is_friend:int`, `data.guild_id`, `data.oppo_guild_id`, `data.battle_type:int`, `data.deck_format:int` |
| `open_room/leave_room` | leave (visitor) | `data.result_reason`, `data.room_result:int(1=OK)` |
| `open_room/kick_room`, `open_room/force_kick_room` | remove the visitor (owner). The second is for a visitor whose connection was lost | `data.room_result:int(1=OK)` |
| `open_room/close_room` | close the room (owner) | `result_code` only |
| `open_room/force_release_room` | close a room whose owner lost the connection (visitor) | `data.room_result:int(1=OK)`. On any other value, the client retries every 10 seconds |
| `open_room/initialize_room_battle` | get the state of the room after a battle | `data.battle_id`, `data.my_battle_result:{}`, `data.opponent_battle_result:{}`, `data.used_deck:int`, `data.is_settled:int` |
| `open_room_battle/set_deck` | select a deck | `result_code` only (same for `gathering_room_battle/set_deck` and others) |
| `open_room_battle/do_matching` | matching | `data.matching_state:int` (3004=SUCCEEDED, 3007=SUCCEEDED_OWNER), `data.battle_id:string`, `data.card_master_id:int` |
| `deck/deck_entry` | select multiple decks (Bo3, etc.) | `result_code` only |
| `open_room/ban_deck` | select the deck to ban | `result_code` only |

- When creating or entering a room fails, `result_code` gives the reason ([main result codes](#main-result-codes))
- `node_server_url` is `host:port` without a scheme (for example `127.0.0.1:3001`), and the client prepends `ws://` and connects to it (`SetNodeServerURL`)

## Battle server messages (Socket.IO)

### Connecting

URL: `ws://<node_server_url>/?EIO=4&transport=websocket`

The client sends these as HTTP headers on the WebSocket upgrade request. The same values are also in the query string.

- `BattleId`: string (not encrypted). In a Private Match it holds the `room_id`
- `viewerId`: `CryptAES.encryptForNode(viewerId.ToString())` (the first 32 characters are the key and the rest is base64 ciphertext)
- `User-Agent`: `SystemInfo.operatingSystem`

Clients open a new connection for every match. The server identifies the owner and the visitor by IP address, then `viewerId`, then connection order. If both have the same `viewerId` (for example when a client was copied with its save data), 1 is added to the visitor's.

### Events

| Event | Direction | Content |
| --- | --- | --- |
| `msg` | client to server | normal messages. The payload is `MessagePack(CryptAES.encryptForNode(JSON(...)))`, and the server returns `pubSeq` (int) in the ACK |
| `hand` | client to server | hand actions (touch / select_skill / select_object / turn_end_ready / slide). The payload is `MessagePack(JSON([...]))`, not encrypted. For slide and select_skill the 4th element is `pubSeq`, and the server returns it in the ACK |
| `synchronize` | server to client | normal messages. `uri` gives the type |
| `alive` | both directions | heartbeat (Gungnir). The client sends one every 5 seconds after `InitNetwork` succeeds. The server returns the client's own state in `scs` and the opponent's in `ocs` (`ONLINE`, `WAITING`, `OFFLINE`, `TIMEOUT`) |

### Common payload keys

- `uri:string`: message type (`InitNetwork`, `TurnStart`, `Resume`, `Watch`, `Maintenance`, etc.)
- `viewerId:int`
- `uuid:string`: `Certification.Udid`
- `bid:string`: the `battle_id` after matching
- `pubSeq:int`: sequence number of client messages (starts at 2, not included if no ACK is requested)
- `playSeq:int`: [sequence number](#playseq-numbering) of server messages
- `cat:int`: category (`1=battle, 2=matching, 3=room, 11=watch, 99=general`)

### Room and match flow

1. The client sends `InitNetwork` (cat:99) and the server replies with `InitNetwork` (the payload is optional)
2. The owner sends `RoomCreate` and the visitor sends `RoomEntry` (cat:3), and the server returns `resultCode:1` in a message with the same `uri`. If it doesn't arrive within 10 seconds, the client times out
3. Once both have selected a deck and sent `SetupComplete`, the server sends `RoomReady` to both
4. Once both have called `open_room_battle/do_matching` and sent `InitRoomBattle` (cat:2), the server sends `Matched`: `{uri, bid, turnState:0|1, selfInfo, oppoInfo, selfDeck:[{idx,cardId}...], playSeq}`. `turnState` is `0` for the player who goes first and `1` for the other, and `BattleStart` carries the same value. Battle messages relayed after `Ready` have `0` for both players
5. Once both have sent `Loaded` (cat:1), the server sends `BattleStart` (no playSeq): `{uri, battleStartDate:<unix time in milliseconds>, selfInfo, oppoInfo}`
6. The client sends `Deal` and the server returns `Deal`: `{uri, cards:[{idx,cardId,isSelf,pos,to}...], idxChangeSeed, oppoIdxChangeSeed}` (the last two are random seeds for the position of cards added to the player's own deck and the opponent's. `-1` means unused). If the server sends it first, the mulligan never starts on the client
7. The client sends `Swap` and the server returns the redrawn cards in `Swap`. Once both are done, the server sends `Ready` to both. The client that goes first starts the first turn itself, so the server doesn't send it a `TurnStart`
8. During the match, the server [fills in values](desync.md#values-added-to-messages) and relays messages such as `TurnStart`, `PlayActions` and `TurnEnd` to the opponent. `Judge` isn't relayed but returned to its sender. When the match ends, the server [determines the winner](#determining-the-winner) and sends `BattleFinish` to both
9. After a battle, a client that is back in the room sends `Reenter` and the server returns both players' win counts: `{uri, resultCode:1, isSelf:1, ownerWin, guestWin}`

### Required keys in `Matched` and `BattleStart`

| Message | Parent key | Required keys |
| --- | --- | --- |
| `Matched` | `selfInfo` | `oppoId, userName, fieldId, sleeveId, emblemId, degreeId, country_code, isOfficial` |
| `Matched` | `oppoInfo` | `userName, sleeveId, emblemId, degreeId, country_code, isOfficial` |
| `Matched` | `selfDeck` | `idx, cardId` |
| `BattleStart` | `selfInfo`, `oppoInfo` | `rank, classId, charaId` |

`oppoId` is the opponent's `viewerId`. `selfInfo` in `Matched` also includes `viewerId`, `deckCount` and `seed` (the random seed, the same for both clients).

### Room messages

`uri` is a name in the `Wizard.RoomMatch.PlayerController.ROOM_URI` enum. The server sends actions such as `DeckSelect` and `SetupComplete` to both players with `resultCode:1` and `isSelf` (`1` for the sender, `0` for the other player), except for these:

- `ChatStamp`: only sent to the other player, with the received `stamp` in the form `chatStamp:{stamp}`
- `Leave`, `Release`, `ForceRelease`: no `isSelf`. The other player gets a `ForceRelease` as `Release`

OpenVerse doesn't support `GatheringEntry`, `CheckGatheringRoom`, `RecoveryRoom` or the recovery endpoints (`open_room/get_recovery_params`, `battle/get_recovery_params`).

### `playSeq` numbering

The client processes messages one at a time in `playSeq` order, and waits while a number is missing. While it loads the room or a card list, it queues numbered messages and drops unnumbered ones.

- The response to `RoomCreate`, `RoomEntry` or `Reenter` is number 1, and numbering continues during the match. If a numbered message comes before it, the client can't process that response and times out
- `InitNetwork` has none. The client processes it without counting it, so a number there would block everything after it
- `BattleStart` has none
- Room messages to a client that is in a match have none, since the client drops them without counting them

### Disconnects and reconnects

If the server doesn't respond for 5 seconds, the client closes the connection and immediately opens a new one. It doesn't resend `InitNetwork`, and its sequence numbers continue.

If the first message on a new connection isn't `InitNetwork` and the room has a player with the same `uuid`, the server treats it as a reconnect. If the first message after a disconnect is `InitNetwork`, the player forfeits the match.

Messages sent around the disconnect can be lost, so both sides use these values to resend them:

- `currentSeq` (from the client, in `alive`): the last `playSeq` it received without a gap. When the server resends everything after it with the same `playSeq`, the client drops duplicates and continues
- `clientPubSeq` and `reqResend:1` (from the server, in `alive`): the last `pubSeq` it received, and a resend request. The client resends everything after it if its last message is at least 3 seconds old

A client that doesn't get an ACK within 3 seconds stops sending and waits for a resend request. As a result, a message with the same `pubSeq` can arrive more than once.

| Disconnected in | Grace period | On timeout |
| --- | --- | --- |
| a match | 30 seconds | the opponent wins |
| a room | 180 seconds | the opponent gets `ocs:TIMEOUT` |

If the player doesn't reconnect within 3 seconds, the opponent gets `ocs:WAITING` (except during the mulligan). In a room, the client responds to `ocs` as follows:

- `WAITING`, `OFFLINE`: marks the opponent as disconnected
- `TIMEOUT`: treats the opponent as gone. The owner sends `Kick` and then calls `force_kick_room`, and the visitor sends `ForceRelease` and then calls `force_release_room`

If the server doesn't respond for 180 seconds, the client leaves the room.

### Determining the winner

The `JudgeResult` (`log:100`) that clients send at the end of a match doesn't include the winner, so the server determines it in this order and sends `BattleFinish`:

1. the result on a [mirror](desync.md#replaying-the-match-on-the-server-mirrors)
2. the leaders' life (if both are at 0 or less, the active player loses)
3. deckout (`deckOut` in `orderList`, a win if there is a `reverseDeckOut` too)
4. a special win (`specialWin` in `orderList`)

A client that receives `BattleFinish` skips the actions it hasn't played back yet and shows the result. When a match ends with a leader at 0 life, the server therefore sends it to the active player when that client's `TurnEndFinal` arrives, and to the opponent when the `Judge` their client sends after playback arrives.

If a match stalls and both clients report an error in `JudgeResult`, the same order applies, and if that is inconclusive, the player with more life wins. `log:700` (95 seconds without an action) is also sent when a player takes a long time to think, so the match continues if both send `700`.

## Main result codes

| Value | Meaning |
| --- | --- |
| `1` | success |
| `101` | service-wide maintenance |
| `204` | version error |
| `1751` | room not found (`enter_room`) |
| `1752` | room full (`enter_room`) |
| `1754` | the room limit has been reached (`create_room`) |
| `2000` to `2999` | per-feature maintenance |
| `30001`, `30213` (battle server) | back to the title screen |
| `30002` (battle server) | no contest |
