### ![ja](https://flagcdn.com/20x15/jp.png) [日本語版](../protocol.md)

# OpenVerse protocol

How the Steam version of the Shadowverse client talks to its servers. "Required" marks a key that makes the client throw when it is missing.

## Client

- Shadowverse, Steam (App ID 453480)
- Unity 2020.3.18 LTS, Mono build
- Root namespace: `Wizard`
- API framework namespace: `Cute` (Cygames in-house)
- Networking: BestHTTP (Socket.IO client bundled), MessagePack (neuecc), LitJson / MiniJSON, Sqlite3
- Memory tamper protection: CodeStage AntiCheat (ObscuredTypes)

## Servers

These are set in `Wizard.SetUp.InitFrameWorkSettings`.

| Use | URL | Scheme |
| --- | --- | --- |
| API (PHP) | `utoongaize.shadowverse.jp/shadowverse/` | https |
| Resource CDN | `shadowverse.akamaized.net/` | https |
| Node (battle) | comes from `node_server_url` in the response to creating a room, entering one or matching (empty at startup) | ws:// (wss:// also works) |
| DeckBuilder | `shadowverse-portal.com/api/v1/game_api/` | https |

- `SetScemeMode(Https)` fixes the API to HTTPS, and `SetScemeModeCDN(Https)` the CDN
- The client passes `data.node_server_url` to `SetNodeServerURL` and connects to that address

## Crypto (`CryptAES`)

### API: `encrypt` / `EncryptRJ256Api`

- AES-256-CBC, 128-bit blocks
- key = `Cryptographer.generateKeyString()` (random 32 bytes)
- IV = the first 16 characters of `Certification.Udid` with the dashes removed (UTF-8)
- Layout: `[ciphertext][key(32 bytes plaintext)]` (key appended)
- Decryption takes the last 32 bytes as the key

### Node: `encryptForNode` / `DecryptRJ256ForNode`

- AES-256-CBC / PKCS7, 128-bit blocks
- key = random 32 bytes, IV = first 16 bytes of the key
- Layout: `[key(32 bytes plaintext)][base64(ciphertext)]` (key prepended)

## Payload

### API (HTTP)

- Request: `PostParams` is turned into JSON, then MessagePack, then AES, and sent as bytes
  - The body is made by `_createBodyMsgpack` (default) or `_createBodyJson`
  - With `encrypt=true` it is encrypted by `CryptAES.encrypt` (`EncryptRJ256Api`)
- Response: `{ data_headers: { result_code, servertime }, data: {...} }`
  - The body is base64 text. With `encrypt=true` it is decrypted by `CryptAES.decrypt`, then read with `MessagePackSerializer.ToJson`
  - `result_code` is `1` on success

### Node (Socket.IO)

- Send: `JSON -> encryptForNode -> MessagePackSerializer.Serialize(string)`
- Receive: `Deserialize<string> -> decryptForNode -> MiniJSON`
- Command type: the `uri` field (InitNetwork, TurnStart, Resume, Watch, Maintenance and so on)
- Transport: websocket (polling is not used)
- Framing: the URL says `EIO=4`, but it behaves like Engine.IO v3 (the client sends the pings). A message is a text frame starting with `4`, and binary attachments are Socket.IO v2 (`{_placeholder,num}` plus a separate frame starting with `0x04`)
- PingInterval / PingTimeout: fixed at 2000 / 5000 ms in the client

## Auth

The client authenticates with a Steam session ticket and sends `viewer_id`, `steam_id` and `steam_session_ticket` in `PostParams`. OpenVerse doesn't validate the ticket and only issues a `viewer_id`.

A client without a `viewer_id` calls `tool/signup` and reads `viewer_id`, `short_udid` and `udid` (the same value it sent) from `data_headers` in the response. OpenVerse derives a nine-digit `viewer_id` from the `UDID`, so a client gets the same one from every server.

## Request headers (`NetworkTask.PrepareHeaders`)

`UDID`, `SHORT_UDID`, `SID`, `PARAM`, `DEVICE`, `APP_VER`, `RES_VER`, `DEVICE_ID`, `DEVICE_NAME`, `GRAPHICS_DEVICE_NAME`, `IP_ADDRESS`, `PLATFORM_OS_VERSION`, `KEYCHAIN`, `IDFA`, `LOCALE`, `LANGUAGE`, `REGION_CODE`, `PLATFORM`, `WSS`, `IPV6_CONNECTION`, `CARD_MASTER_HASH`

Only some requests carry `UDID`, such as `tool/signup` and `check/special_title`. Its value is converted by `Cryptographer.encode`. The server keeps which `SID` belongs to which `UDID` and uses it to decrypt later requests. `SID` is computed from `viewer_id` and `UDID`, so it changes after `tool/signup`.

## Startup flow

1. `SetUp.InitFrameWorkSettings`: sets URLs and schemes, calls `NetworkManager.Certification()`
2. `CheckSpecialTitleTask` (`check/special_title`): the first request (encrypt=true, useJson=false). Required: `result_code` and `servertime` in `data_headers`
3. Without a `viewer_id`, the client gets one from `tool/signup`
4. `GameStartCheckTask` (`check/game_start`): startup check. Required in `data`: `tos_state`, `policy_state`, `kor_authority_state`, `tos_id`, `policy_id`, `kor_authority_id`
5. `load/index`: gets the owned cards, decks and so on. If the card master needs an update, `immutable_data/card_master` returns it
6. `mypage/index`: goes to the home screen

## API endpoints

The endpoints for startup, auth and payment are in `CuteNetworkDefine.ApiUrlList` and the rest in `ApiType.ApiList`. The first group is:

`tool/signup`, `check/special_title`, `check/game_start`, `account/*`, `payment/*`, `payment_pc/*`

## Deck API

The values of `deck_format` are `0=All, 1=Rotation, 2=Unlimited, 3=PreRotation, 4=Crossover, 5=MyRotation, 10=TwoPick, 20=Sealed, 31=Hof, 33=Windfall, 39=Avatar`. The client's own enum uses different numbers, and `FormatConvertApi` converts between them.

| Path | Request | Main response keys |
| --- | --- | --- |
| `deck/info` | `deck_format` | `deck_format=0`: `data.user_deck_rotation` / `_unlimited` / `_pre_rotation` / `_crossover` / `_my_rotation` / `_avatar` (all optional). Otherwise: `data.user_deck_list`. `data.maintenance_card_list` is always required |
| `deck/update` | `deck_no, class_id, leader_skin_id, is_random_leader_skin, leader_skin_id_list, sleeve_id, deck_name, is_delete(0/1), card_id_array, deck_format, rotation_id` (Crossover also sends `sub_class_id`) | the updated `user_deck_*`, `data.achieved_info:{}`, `data.reward_list:[]` (the last two are required) |
| `deck/get_empty_deck_number` | `deck_format` | `data.empty_deck_num:int` (0 or less means no free slot) |
| `deck/update_name` | `deck_no, deck_name, deck_format` | `data.user_deck` (a single deck) |
| `deck/update_sleeve` | `deck_no, sleeve_id, deck_format` | `data.user_deck` |
| `deck/update_leader_skin` | `deck_no, leader_skin_id, deck_format` | `data.user_deck` |
| `deck/update_order` | `deck_order:int[], deck_format` | the updated `user_deck_*` |
| `deck/delete_deck_list` | `deck_no_list:int[], deck_format` | the updated `user_deck_*` |
| `auto_deck/create` | `deck_format, class_id, chosen_card_ids, tournament_id, rotation_id` | `data:[int...]` (card ids of the whole deck, including `chosen_card_ids`) |

- A deck's required keys are `deck_name` (string), `class_id` (int, 1 to 8) and `card_id_array` (int[]). The rest are optional
- The client checks the deckbuilding rules, and the server returns `restricted_card_exists` and `maintenance_card_list`
- OpenVerse treats every card as owned, so it doesn't check ownership
- On the official service the DeckBuilder host handled deck sharing (`deck_code` / `deck`). In OpenVerse the API server does. This traffic is not encrypted (`encrypt=false`)

## Single-player API

The API for CP battles (practice) and the page that shows top tournament decks. The client handles the battle and the AI, and the server returns the lists of opponents and decks. OpenVerse doesn't record the result.

| Path | Request | Main response keys |
| --- | --- | --- |
| `practice/info` | (none) | `data:[{practice_id, text_id, class_id, chara_id, degree_id, ai_deck_level, ai_logic_level, ai_max_life, is_campaign_practice, battle3dfield_id, is_maintenance}...]` |
| `practice/deck_list` | `deck_format` (`0`) | same shape as `deck/info` |
| `practice/start` | (none) | `data:{}` (`mission_parameter` is optional) |
| `practice/finish` | `deck_no, is_win, evolve_count, total_turn, enemy_class_id, difficulty, deck_format, class_id, mission, recovery_data` | `data:{get_class_experience, class_experience, class_level, achieved_info, reward_list}` (`achieved_info` can be `{}`) |
| `introduce_deck/info` | `series_id` (not sent for the latest) | `data:{series_id, display_format, display_deck_list:[deck+player_name+introduction+thumbnail_card_id], series_list:[{series_id, series_name, is_ts_rotation}]}` |
| `introduce_deck/series_list` | (none) | `data:{series_list:[...]}` (the client never calls it) |

- The client picks the AI's deck and logic from its master data (`master_practice_ai_setting`) by class and `ai_deck_level` (`ai_logic_level` is required but its value isn't used)
- `open_battle_field_id_list` in `load/index` (an array of unlocked background ids) is required to start a battle

## Room match API (HTTP side)

| Path | Use | Main response keys |
| --- | --- | --- |
| `open_room/create_room` | create a room (owner) | `data.room_id` (5-digit numeric string), `data.node_server_url`, `data.is_invitation_user:bool` (required up to here), `data.battle_id` |
| `open_room/enter_room` | enter (visitor) | `data.result_reason:int` (0=success), `data.oppo_info.{oppoId,battlePoint,degreeId,emblemId,country_code,rank,max_rank,userName,isOfficial}`, `data.node_server_url`, `data.is_friend:int`, `data.guild_id/oppo_guild_id`, `data.battle_type:int`, `data.deck_format:int` (all required when `result_reason` is 0) |
| `open_room/leave_room` | leave (visitor) | `data.result_reason`, `data.room_result:int(1=OK)` |
| `open_room/kick_room`, `open_room/force_kick_room` | remove the visitor (owner). The second is for a visitor who lost the connection | `data.room_result:int(1=OK)` |
| `open_room/close_room` | close the room (owner) | `result_code` only |
| `open_room/force_release_room` | close a room whose owner has disconnected (visitor) | `data.room_result:int(1=OK)`. On anything but `1` the client retries every 10 seconds |
| `open_room/initialize_room_battle` | get the state when returning to the room after a battle | `data.battle_id`, `data.my_battle_result:{}`, `data.opponent_battle_result:{}`, `data.used_deck:int`, `data.is_settled:int` |
| `open_room_battle/set_deck` | pick a deck | `result_code` only (the same goes for `gathering_room_battle/set_deck` and others) |
| `deck/deck_entry` | pick several decks (Bo3 and so on) | `result_code` only |
| `open_room/ban_deck` | pick the banned deck | `result_code` only |

- The server assigns `room_id`
- `enter_room` returns result code `1751` when there is no room with that number, and `1752` when it has another visitor
- `node_server_url` is `host:port` without a scheme (for example `127.0.0.1:3001`), and the client puts `ws://` in front
- The socket message `RoomEntry` tells a player that the other one has entered
- If the result of `RoomCreate` or `RoomEntry` doesn't arrive within 10 seconds, the client treats it as a timeout

## Matching API (`do_matching`)

| Path | Use |
| --- | --- |
| `rotation_rank_battle/do_matching`, `unlimited_rank_battle/do_matching`, `crossover_rank_battle/do_matching` | ranked match |
| `open_room_battle/do_matching` | room match |

Other battle types have paths of their own. In ranked matches the client repeats the call until it gets a match, but in room matches it doesn't. The response has:

- `data.matching_state:int` (3004=SUCCEEDED, 3007=SUCCEEDED_OWNER, 3011=SUCCEEDED_AI)
- `data.timeout_period:int`, `data.retry_period:int`, `data.node_server_url:string` (used everywhere except room matches, and required even before a match is found)
- `data.battle_id:string`, `data.card_master_id:int` (on success)

## Battle (Socket.IO)

Connect to: `ws://<node_server_url>/?EIO=4&transport=websocket`

### Connection headers

Sent as HTTP headers on the WebSocket upgrade request. The same values are in the URL query too.

- `BattleId`: string (not encrypted). It holds the `room_id` in a room match and the `battle_id` in a ranked match
- `viewerId`: `CryptAES.encryptForNode(viewerId.ToString())` (the first 32 characters are the key and the rest is base64 ciphertext)
- `User-Agent`: `SystemInfo.operatingSystem`

### Event names

| Event | Direction | Content |
| --- | --- | --- |
| `msg` | client to server | normal messages. The payload is `MessagePack(CryptAES.encryptForNode(JSON(...)))`, and the server returns `pubSeq` (int) in the ACK |
| `hand` | client to server | hand actions (touch / select_skill / select_object / turn_end_ready / slide). The payload is `MessagePack(JSON([...]))`, not encrypted. For slide and select_skill the 4th element is `pubSeq`, and the server returns it in the ACK |
| `synchronize` | server to client | normal messages from the server. `uri` tells them apart |
| `alive` | both ways | heartbeat (Gungnir). Starts once `InitNetwork` succeeds, and the client sends one every 5 seconds. The server returns the client's own state in `scs` and the opponent's in `ocs` (`ONLINE`, `WAITING`, `OFFLINE`, `TIMEOUT`) |

### Common payload keys

- `uri:string`: command type
- `viewerId:int`
- `uuid:string`: `Certification.Udid`
- `bid:string`: the `battle_id` after matching
- `pubSeq:int`: sequence number of the messages the client sends (starts at 2, and messages that don't ask for an ACK have none)
- `playSeq:int`: sequence number of the messages the server sends ([message numbers](#message-numbers))
- `cat:int`: category (`1=battle, 2=matching, 3=room, 11=watch, 99=general`)

### Sequence after connect

1. The client sends `InitNetwork` (cat:99) and the server sends `InitNetwork` back (the payload is optional)
2. The owner sends `RoomCreate` and the visitor sends `RoomEntry` (cat:3), and the server returns `resultCode:1` in a message with the same `uri`
3. Once both have picked a deck and sent `SetupComplete`, the server sends `RoomReady` to both
4. Once both have called `open_room_battle/do_matching` and sent `InitRoomBattle` (cat:2), the server sends `Matched`: `{uri, bid, turnState:0|1, selfInfo, oppoInfo, selfDeck:[{idx,cardId}...], playSeq}`
5. Once both have sent `Loaded` (cat:1), the server sends `BattleStart` (no playSeq): `{uri, battleStartDate:<unix time in milliseconds>, selfInfo, oppoInfo}`
6. The client sends `Deal` and the server returns `Deal`: `{uri, cards:[{idx,cardId,isSelf,pos,to}...], idxChangeSeed, oppoIdxChangeSeed}`. If the server sends it first, the mulligan never starts on the client
7. The client sends `Swap` and the server returns the redrawn cards in `Swap`. Once both are done, the server sends `Ready` to both

### Message numbers

The client handles messages one by one in the order of `playSeq`, and waits while a number is missing. While it loads the room or a card list, it keeps numbered messages for later and drops messages without a number. Numbers are given like this:

- the answer to `RoomCreate`, `RoomEntry` or `Reenter` is 1, and the count goes on during the match. If a numbered message comes before it, the client can't process the answer and times out
- `InitNetwork` has none. The client handles it without counting it, so a number there would hold up everything after it
- `BattleStart` has none
- room messages to a client that is in a match have none, since the client drops them without counting them

### Reconnecting

When the server doesn't answer for 5 seconds, the client closes the connection and opens a new one right away. It doesn't send `InitNetwork` again and keeps counting its messages where it was. Messages sent around the disconnect are lost on both sides, and these values are used to resend them:

- `currentSeq` (from the client, in `alive`): the last `playSeq` it received without a gap. When the server sends everything after it again with the same `playSeq`, the client drops what it already has and goes on
- `clientPubSeq` and `reqResend:1` (from the server, in `alive`): the last `pubSeq` it received, and a request to send again. The client sends everything after it again if its last message is at least 3 seconds old

A client that doesn't get an ACK within 3 seconds stops sending and waits until it is asked to send again. This means that a message with the same `pubSeq` can arrive twice.

In a room, the client acts on `ocs` in `alive`:

- `WAITING`, `OFFLINE`: it marks the opponent as disconnected
- `TIMEOUT`: the opponent is gone. The owner sends `Kick` and calls `force_kick_room`, the visitor sends `ForceRelease` and calls `force_release_room`

A client that gets no response from the server for 180 seconds leaves the room.

### Required keys in `Matched` and `BattleStart`

| Message | Key | Required |
| --- | --- | --- |
| `Matched` | `selfInfo` | `oppoId, userName, fieldId, sleeveId, emblemId, degreeId, country_code, isOfficial` |
| `Matched` | `oppoInfo` | `userName, sleeveId, emblemId, degreeId, country_code, isOfficial` |
| `Matched` | `selfDeck` | `idx, cardId` |
| `BattleStart` | `selfInfo`, `oppoInfo` | `rank, classId, charaId` |

`selfInfo` in `Matched` also carries `viewerId`, `deckCount` and `seed` (the random seed). Both clients get the same `seed`.

### Player identification

Players are identified by `BattleId` and `viewerId` in the connection headers, and by `viewerId` and `uuid` in each message. The server gives the opponent's `viewerId` in `selfInfo.oppoId` of `Matched`.

### `uri` in rooms

These are the names in the `Wizard.RoomMatch.PlayerController.ROOM_URI` enum. OpenVerse doesn't support `GatheringEntry`, `CheckGatheringRoom` or `RecoveryRoom`.

## Result codes

Only the main ones are listed.

| Value | Meaning |
| --- | --- |
| `1` | success |
| `101` | maintenance of the whole service |
| `204` | version error |
| `308` | payment validation error |
| `1751` | no room with that number |
| `1752` | the room is full |
| `1754` | the room limit has been reached |
| `2000` to `2999` | maintenance of a single feature |
| `30001`, `30213` (Node) | back to the title screen |
| `30002` (Node) | no contest |

## Communication sequence

A room match as an example ([image version](diagrams/battle-sequence.svg)).

```mermaid
sequenceDiagram
    participant C as Client (Steam)
    participant A as API server
    participant N as Battle server (Node)
    C->>A: 1. check/game_start (AES + MessagePack)
    A-->>C: 2. result_code:1, {data_headers, data}
    C->>A: 3. open_room/create_room
    A-->>C: 4. room_id, node_server_url
    Note over C,N: connects to the address in node_server_url
    C->>N: 5. Socket.IO connect (viewerId)
    N-->>C: 6. InitNetwork
    loop turn progression
        C->>N: 7. emit "msg" (uri=TurnStart, encryptForNode)
        N-->>C: 8. synchronize (the opponent's message)
    end
```

Payloads are converted in this order:

- API: `object -> JSON -> MessagePack -> AES (key appended) -> HTTP body`
- Node: `object -> JSON -> AES (key prepended) -> MessagePack(string) -> socket.emit`

## Not covered

- How the official server generated `card_master_hash` in `load/index`, which the client sends back as `CARD_MASTER_HASH`, and whether it validated it (unknown)
- How the recovery endpoints (`open_room/get_recovery_params`, `battle/get_recovery_params`) work (not supported by OpenVerse)
- The keys of the messages after the mulligan (TurnStart, PlayActions, TurnEndActions, TurnEnd, Judge, BattleFinish and so on)
