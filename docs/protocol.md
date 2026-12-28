### ![en](https://flagcdn.com/20x15/gb.png) [English Here](en/protocol.md)

# OpenVerseプロトコル

Steam版Shadowverseのクライアントがサーバーとやり取りする通信の仕様です．表や一覧の「必須」は，欠けるとクライアントで例外が発生する項目を指します．

## クライアント

- Steam版Shadowverse (App ID 453480)
- Unity 2020.3.18 LTS，Monoビルド
- ルートの名前空間: `Wizard`
- API基盤の名前空間: `Cute` (Cygames内製)
- 通信: BestHTTP (Socket.IOクライアント同梱)，MessagePack (neuecc版)，LitJson / MiniJSON，Sqlite3
- メモリ改ざん対策: CodeStage AntiCheat (ObscuredTypes)

## 接続先

`Wizard.SetUp.InitFrameWorkSettings`で設定される値です．

| 用途 | URL | スキーム |
| --- | --- | --- |
| API (PHP) | `utoongaize.shadowverse.jp/shadowverse/` | https |
| リソースCDN | `shadowverse.akamaized.net/` | https |
| Node (バトル) | ルームの作成，入室，マッチングの応答の`node_server_url`で決まる (起動時は空) | ws:// (wss://も可) |
| DeckBuilder | `shadowverse-portal.com/api/v1/game_api/` | https |

- APIは`SetScemeMode(Https)`，CDNは`SetScemeModeCDN(Https)`によりHTTPSに固定される
- クライアントは`data.node_server_url`を`SetNodeServerURL`に渡し，そのアドレスに接続する

## 暗号 (`CryptAES`)

### API用: `encrypt` / `EncryptRJ256Api`

- AES-256-CBC，ブロック長128 bit
- key = `Cryptographer.generateKeyString()` (ランダム32 byte)
- IV = `Certification.Udid`のハイフンを除いた先頭16文字 (UTF-8)
- 構造: `[暗号文][key(32 byte平文)]` (末尾に鍵)
- 復号では，末尾32 byteを鍵として取り出す

### Node用: `encryptForNode` / `DecryptRJ256ForNode`

- AES-256-CBC / PKCS7，ブロック長128 bit
- key = ランダム32 byte，IV = keyの先頭16 byte
- 構造: `[key(32 byte平文)][base64(暗号文)]` (先頭に鍵)

## ペイロード

### API (HTTP)

- リクエスト: `PostParams`をJSON，MessagePack，AESの順に変換し，バイト列で送る
  - ボディの作成は`_createBodyMsgpack` (既定) または`_createBodyJson`
  - `encrypt=true`の場合に`CryptAES.encrypt` (`EncryptRJ256Api`) で暗号化する
- レスポンス: `{ data_headers: { result_code, servertime }, data: {...} }`
  - ボディはbase64テキスト．`encrypt=true`の場合は`CryptAES.decrypt`で復号し，`MessagePackSerializer.ToJson`で読む
  - 成功時の`result_code`は`1`

### Node (Socket.IO)

- 送信: `JSON -> encryptForNode -> MessagePackSerializer.Serialize(string)`
- 受信: `Deserialize<string> -> decryptForNode -> MiniJSON`
- コマンドの種別: `uri`フィールド (InitNetwork，TurnStart，Resume，Watch，Maintenanceなど)
- トランスポート: websocket (pollingは使わない)
- フレーミング: URLは`EIO=4`だが，動作はEngine.IO v3 (pingはクライアントが送る)．メッセージは先頭が`4`のテキストフレームで，バイナリ添付はSocket.IO v2 (`{_placeholder,num}`と，先頭が`0x04`の別フレーム)
- PingInterval / PingTimeout: クライアント側で2000 / 5000 msに固定

## 認証

クライアントはSteamのセッションチケットで認証し，`PostParams`に`viewer_id`，`steam_id`，`steam_session_ticket`を入れて送ります．OpenVerseはチケットを検証せず，`viewer_id`を発行するだけです．

`viewer_id`を持たないクライアントは`tool/signup`を呼び，応答の`data_headers`から`viewer_id`，`short_udid`，`udid` (送った値と同じもの) を読みます．OpenVerseは`UDID`から9桁の`viewer_id`を計算するため，同じクライアントならどのサーバーでも同じ値になります．

## リクエストヘッダ (`NetworkTask.PrepareHeaders`)

`UDID`，`SHORT_UDID`，`SID`，`PARAM`，`DEVICE`，`APP_VER`，`RES_VER`，`DEVICE_ID`，`DEVICE_NAME`，`GRAPHICS_DEVICE_NAME`，`IP_ADDRESS`，`PLATFORM_OS_VERSION`，`KEYCHAIN`，`IDFA`，`LOCALE`，`LANGUAGE`，`REGION_CODE`，`PLATFORM`，`WSS`，`IPV6_CONNECTION`，`CARD_MASTER_HASH`

`UDID`は`tool/signup`と`check/special_title`など，一部のリクエストにだけ付きます．値は`Cryptographer.encode`で変換されています．サーバーは`SID`と`UDID`の対応を保持し，以降のリクエストの復号に使います．`SID`は`viewer_id`と`UDID`から計算されるため，`tool/signup`の後に変わります．

## 起動フロー

1. `SetUp.InitFrameWorkSettings`: URLとスキームを設定し，`NetworkManager.Certification()`を呼ぶ
2. `CheckSpecialTitleTask` (`check/special_title`): 最初のリクエスト (encrypt=true，useJson=false)．必須項目は`data_headers`の`result_code`と`servertime`
3. `viewer_id`が無い場合は，`tool/signup`で発行を受ける
4. `GameStartCheckTask` (`check/game_start`): 起動時の確認．必須項目は`data`の`tos_state`，`policy_state`，`kor_authority_state`，`tos_id`，`policy_id`，`kor_authority_id`
5. `load/index`: 所持カードやデッキなどを受け取る．カードマスターの更新が必要な場合は，`immutable_data/card_master`で取得する
6. `mypage/index`: ホーム画面へ遷移する

## APIエンドポイント

次に挙げる起動，認証，課金のエンドポイントは`CuteNetworkDefine.ApiUrlList`，それ以外は`ApiType.ApiList`に定義されています．

`tool/signup`，`check/special_title`，`check/game_start`，`account/*`，`payment/*`，`payment_pc/*`

## デッキAPI

`deck_format`の値は`0=All, 1=Rotation, 2=Unlimited, 3=PreRotation, 4=Crossover, 5=MyRotation, 10=TwoPick, 20=Sealed, 31=Hof, 33=Windfall, 39=Avatar`です．クライアント内部のenumとは番号が異なり，`FormatConvertApi`で変換されます．

| Path | Request | Responseの主な項目 |
| --- | --- | --- |
| `deck/info` | `deck_format` | `deck_format=0`: `data.user_deck_rotation` / `_unlimited` / `_pre_rotation` / `_crossover` / `_my_rotation` / `_avatar` (すべて省略可)．それ以外: `data.user_deck_list`．`data.maintenance_card_list`は常に必須 |
| `deck/update` | `deck_no, class_id, leader_skin_id, is_random_leader_skin, leader_skin_id_list, sleeve_id, deck_name, is_delete(0/1), card_id_array, deck_format, rotation_id` (Crossoverは`sub_class_id`も送る) | 更新後の`user_deck_*`，`data.achieved_info:{}`，`data.reward_list:[]` (後の2つは必須) |
| `deck/get_empty_deck_number` | `deck_format` | `data.empty_deck_num:int` (0以下の場合は空きがない) |
| `deck/update_name` | `deck_no, deck_name, deck_format` | `data.user_deck` (1件) |
| `deck/update_sleeve` | `deck_no, sleeve_id, deck_format` | `data.user_deck` |
| `deck/update_leader_skin` | `deck_no, leader_skin_id, deck_format` | `data.user_deck` |
| `deck/update_order` | `deck_order:int[], deck_format` | 更新後の`user_deck_*` |
| `deck/delete_deck_list` | `deck_no_list:int[], deck_format` | 更新後の`user_deck_*` |
| `auto_deck/create` | `deck_format, class_id, chosen_card_ids, tournament_id, rotation_id` | `data:[int...]` (`chosen_card_ids`を含む，デッキ全体のカードID) |

- デッキの必須項目は`deck_name` (string)，`class_id` (int，1〜8)，`card_id_array` (int[]) で，ほかは省略できる
- 構築ルールはクライアントが判定し，サーバーは`restricted_card_exists`と`maintenance_card_list`を返す
- OpenVerseは全カードを所持扱いにするため，所持しているかどうかを判定しない
- デッキの共有 (`deck_code` / `deck`) の通信先は，公式ではDeckBuilderのホスト，OpenVerseではAPIサーバーになる．この通信は暗号化されない (`encrypt=false`)

## ソリティアコンテンツAPI

CP対戦 (練習戦) と大会上位デッキ紹介のAPIです．対戦とAIはクライアントが処理し，サーバーは相手とデッキの一覧を返します．OpenVerseは対戦の結果を記録しません．

| Path | Request | Responseの主な項目 |
| --- | --- | --- |
| `practice/info` | (なし) | `data:[{practice_id, text_id, class_id, chara_id, degree_id, ai_deck_level, ai_logic_level, ai_max_life, is_campaign_practice, battle3dfield_id, is_maintenance}...]` |
| `practice/deck_list` | `deck_format` (`0`) | `deck/info`と同じ形式 |
| `practice/start` | (なし) | `data:{}` (`mission_parameter`は省略可) |
| `practice/finish` | `deck_no, is_win, evolve_count, total_turn, enemy_class_id, difficulty, deck_format, class_id, mission, recovery_data` | `data:{get_class_experience, class_experience, class_level, achieved_info, reward_list}` (`achieved_info`は`{}`でよい) |
| `introduce_deck/info` | `series_id` (最新の場合は送らない) | `data:{series_id, display_format, display_deck_list:[deck+player_name+introduction+thumbnail_card_id], series_list:[{series_id, series_name, is_ts_rotation}]}` |
| `introduce_deck/series_list` | (なし) | `data:{series_list:[...]}` (クライアントは呼び出さない) |

- AIのデッキと思考ロジックは，クライアントがマスターデータ (`master_practice_ai_setting`) からクラスと`ai_deck_level`で選ぶ (`ai_logic_level`は必須だが，値は使われない)
- 対戦の開始には，`load/index`の`open_battle_field_id_list` (解放済みの背景IDの配列) が必須

## ルームマッチAPI (HTTP側)

| Path | 用途 | Responseの主な項目 |
| --- | --- | --- |
| `open_room/create_room` | ルームの作成 (オーナー) | `data.room_id` (5桁の数字の文字列)，`data.node_server_url`，`data.is_invitation_user:bool` (ここまで必須)，`data.battle_id` |
| `open_room/enter_room` | 入室 (ビジター) | `data.result_reason:int` (0=成功)，`data.oppo_info.{oppoId,battlePoint,degreeId,emblemId,country_code,rank,max_rank,userName,isOfficial}`，`data.node_server_url`，`data.is_friend:int`，`data.guild_id/oppo_guild_id`，`data.battle_type:int`，`data.deck_format:int` (`result_reason`が0の場合はすべて必須) |
| `open_room/leave_room` | 退室 (ビジター) | `data.result_reason`，`data.room_result:int(1=OK)` |
| `open_room/kick_room`，`open_room/force_kick_room` | ビジターを退室させる (オーナー)．後者は接続が切れたビジターに使う | `data.room_result:int(1=OK)` |
| `open_room/close_room` | ルームの解散 (オーナー) | `result_code`のみ |
| `open_room/force_release_room` | オーナーとの接続が切れたルームの解散 (ビジター) | `data.room_result:int(1=OK)`．`1`以外の場合，クライアントは10秒おきに再試行する |
| `open_room/initialize_room_battle` | 対戦後にルームへ戻るときの状態の取得 | `data.battle_id`，`data.my_battle_result:{}`，`data.opponent_battle_result:{}`，`data.used_deck:int`，`data.is_settled:int` |
| `open_room_battle/set_deck` | デッキの選択 | `result_code`のみ (`gathering_room_battle/set_deck`なども同じ) |
| `deck/deck_entry` | 複数デッキの選択 (Bo3など) | `result_code`のみ |
| `open_room/ban_deck` | 禁止デッキの選択 | `result_code`のみ |

- `room_id`はサーバーが割り当てる
- `enter_room`は，その番号のルームが無い場合に結果コード`1751`，ほかのビジターがいる場合に`1752`を返す
- `node_server_url`はスキームを除いた`host:port` (例: `127.0.0.1:3001`) で，クライアントが先頭に`ws://`を付ける
- 相手の入室は，Socketの`RoomEntry`で通知される
- `RoomCreate`と`RoomEntry`の結果が10秒以内に届かない場合，クライアントはタイムアウトとして扱う

## マッチングAPI (`do_matching`)

| Path | 用途 |
| --- | --- |
| `rotation_rank_battle/do_matching`，`unlimited_rank_battle/do_matching`，`crossover_rank_battle/do_matching` | ランクマッチ |
| `open_room_battle/do_matching` | ルームマッチ |

ほかの対戦形式にも，それぞれのパスがあります．クライアントは，ランクマッチではマッチングに成功するまで繰り返し呼び出しますが，ルームマッチでは繰り返しません．Responseには次の項目があります．

- `data.matching_state:int` (3004=SUCCEEDED，3007=SUCCEEDED_OWNER，3011=SUCCEEDED_AI)
- `data.timeout_period:int`，`data.retry_period:int`，`data.node_server_url:string` (ルームマッチ以外で使い，成功前の応答でも必須)
- `data.battle_id:string`，`data.card_master_id:int` (成功時)

## バトル (Socket.IO)

接続先: `ws://<node_server_url>/?EIO=4&transport=websocket`

### 接続時のヘッダ

WebSocketのアップグレード要求のHTTPヘッダで送られます．同じ値がURLのクエリにも付きます．

- `BattleId`: 文字列 (暗号化しない)．ルームマッチでは`room_id`，ランクマッチでは`battle_id`が入る
- `viewerId`: `CryptAES.encryptForNode(viewerId.ToString())` (先頭32文字が鍵，残りがbase64の暗号文)
- `User-Agent`: `SystemInfo.operatingSystem`

### イベント名

| イベント | 方向 | 内容 |
| --- | --- | --- |
| `msg` | クライアント→サーバー | 通常のメッセージ．ペイロードは`MessagePack(CryptAES.encryptForNode(JSON(...)))`で，サーバーは`pubSeq` (int) をACKで返す |
| `hand` | クライアント→サーバー | 手札の操作 (touch / select_skill / select_object / turn_end_ready / slide)．ペイロードは`MessagePack(JSON([...]))`で，暗号化しない．slideとselect_skillは4番目の要素が`pubSeq`で，サーバーはACKで返す |
| `synchronize` | サーバー→クライアント | サーバーが送る通常のメッセージ．種別は`uri`で区別する |
| `alive` | 双方向 | 死活監視 (Gungnir)．`InitNetwork`の成功後に始まり，クライアントが5秒おきに送る．サーバーは，送信元のクライアントの状態を`scs`，相手の状態を`ocs`に入れて返す (`ONLINE`，`WAITING`，`OFFLINE`，`TIMEOUT`) |

### ペイロードの共通項目

- `uri:string`: コマンドの種別
- `viewerId:int`
- `uuid:string`: `Certification.Udid`
- `bid:string`: マッチング後の`battle_id`
- `pubSeq:int`: クライアントが送るメッセージの連番 (2から始まる．ACKを求めないメッセージには付かない)
- `playSeq:int`: サーバーが送るメッセージの連番 ([メッセージの番号](#メッセージの番号))
- `cat:int`: 分類 (`1=battle, 2=matching, 3=room, 11=watch, 99=general`)

### 接続後のシーケンス

1. クライアントが`InitNetwork` (cat:99) を送り，サーバーが`InitNetwork`を返す (ペイロードは任意)
2. オーナーが`RoomCreate`，ビジターが`RoomEntry` (cat:3) を送り，サーバーが同じ`uri`のメッセージで`resultCode:1`を返す
3. 両者がデッキを選んで`SetupComplete`を送ると，サーバーが両者に`RoomReady`を送る
4. 両者が`open_room_battle/do_matching`を呼んで`InitRoomBattle` (cat:2) を送ると，サーバーが`Matched`を送る: `{uri, bid, turnState:0|1, selfInfo, oppoInfo, selfDeck:[{idx,cardId}...], playSeq}`
5. 両者が`Loaded` (cat:1) を送ると，サーバーが`BattleStart` (playSeqなし) を送る: `{uri, battleStartDate:<UNIX時刻，ミリ秒>, selfInfo, oppoInfo}`
6. クライアントが`Deal`を送ると，サーバーが`Deal`を返す: `{uri, cards:[{idx,cardId,isSelf,pos,to}...], idxChangeSeed, oppoIdxChangeSeed}`．サーバーが先に送ると，クライアントでマリガンが始まらない
7. クライアントが`Swap`を送ると，サーバーが引き直したカードを`Swap`で返す．両者の`Swap`が済むと，サーバーが両者に`Ready`を送る

### メッセージの番号

クライアントはメッセージを`playSeq`の順に1つずつ処理し，番号が抜けていると先へ進みません．ルームの画面やカードの一覧を読み込んでいる間は，番号付きのメッセージは後回しにし，番号の無いものは捨てます．番号は次のように付けます．

- `RoomCreate`，`RoomEntry`，`Reenter`への応答を1とし，試合が始まってもそのまま数える．これより前に番号付きのメッセージがあると，クライアントは入室の応答を処理できずにタイムアウトする
- `InitNetwork`には付けない．クライアントは処理しても番号を数えないため，付けると後のメッセージがすべて止まる
- `BattleStart`には付けない
- 対戦中のクライアントへ送るルームのメッセージには付けない．クライアントは番号を数えずに捨てる

### 再接続

クライアントは，サーバーの応答が5秒間無いと接続を切り，すぐに接続し直します．`InitNetwork`は送り直さず，連番も続きから使います．切れる前後のメッセージは双方で失われるため，次の値を使って送り直します．

- `currentSeq` (クライアントが`alive`で送る): 途切れずに受信した最後の`playSeq`．サーバーがこれより後のメッセージを同じ`playSeq`で送り直すと，クライアントは受信済みのものを捨てて続きを処理する
- `clientPubSeq`と`reqResend:1` (サーバーが`alive`で返す): サーバーが最後に受信した`pubSeq`と，再送の要求．クライアントは，前の送信から3秒以上経っていれば，これより後のメッセージを送り直す

クライアントは，ACKが3秒以内に届かないと次のメッセージを送らず，再送を要求されるまで待ち続けます．そのため，同じ`pubSeq`のメッセージが2回届くことがあります．

ルームのクライアントは，`alive`の`ocs`に応じて次のように動きます．

- `WAITING`，`OFFLINE`: 相手の欄に切断の印を出す
- `TIMEOUT`: 相手がいなくなったとみなす．オーナーは`Kick`を送ってから`force_kick_room`を呼び，ビジターは`ForceRelease`を送ってから`force_release_room`を呼ぶ

サーバーの応答が180秒間無いと，クライアントはルームから退室します．

### `Matched`と`BattleStart`の必須項目

| メッセージ | 項目 | 必須項目 |
| --- | --- | --- |
| `Matched` | `selfInfo` | `oppoId, userName, fieldId, sleeveId, emblemId, degreeId, country_code, isOfficial` |
| `Matched` | `oppoInfo` | `userName, sleeveId, emblemId, degreeId, country_code, isOfficial` |
| `Matched` | `selfDeck` | `idx, cardId` |
| `BattleStart` | `selfInfo`，`oppoInfo` | `rank, classId, charaId` |

`Matched`の`selfInfo`には，`viewerId`，`deckCount`，`seed` (乱数の種) も入れます．`seed`は両者に同じ値を送ります．

### プレイヤーの識別

接続時のヘッダの`BattleId`と`viewerId`，各メッセージの`viewerId`と`uuid`で識別します．対戦相手の`viewerId`は，サーバーが`Matched`の`selfInfo.oppoId`で伝えます．

### ルームの`uri`

`Wizard.RoomMatch.PlayerController.ROOM_URI`の列挙名を使います．OpenVerseは`GatheringEntry`，`CheckGatheringRoom`，`RecoveryRoom`に対応していません．

## 結果コード

主なものだけを載せます．

| 値 | 意味 |
| --- | --- |
| `1` | 成功 |
| `101` | 全体のメンテナンス |
| `204` | バージョンエラー |
| `308` | 課金の検証エラー |
| `1751` | 入力した番号のルームが無い |
| `1752` | ルームが満員 |
| `1754` | ルーム数が上限に達している |
| `2000`〜`2999` | 機能ごとのメンテナンス |
| `30001`，`30213` (Node) | タイトルへ戻る |
| `30002` (Node) | 無効試合 |

## 通信シーケンス

ルームマッチの例です ([画像版](diagrams/battle-sequence.svg))．

```mermaid
sequenceDiagram
    participant C as クライアント (Steam)
    participant A as APIサーバー
    participant N as バトルサーバー (Node)
    C->>A: 1. check/game_start (AES + MessagePack)
    A-->>C: 2. result_code:1, {data_headers, data}
    C->>A: 3. open_room/create_room
    A-->>C: 4. room_id, node_server_url
    Note over C,N: node_server_urlのアドレスに接続する
    C->>N: 5. Socket.IO接続 (viewerId)
    N-->>C: 6. InitNetwork
    loop ターンの進行
        C->>N: 7. emit "msg" (uri=TurnStart, encryptForNode)
        N-->>C: 8. synchronize (相手のメッセージ)
    end
```

ペイロードは次の順に変換します．

- API: `object -> JSON -> MessagePack -> AES (末尾に鍵) -> HTTP body`
- Node: `object -> JSON -> AES (先頭に鍵) -> MessagePack(string) -> socket.emit`

## 記載していない項目

- 公式サーバーでの`load/index`の`card_master_hash`の生成方法と，クライアントが`CARD_MASTER_HASH`で送り返した値を検証していたかどうか (未解明)
- 復帰のエンドポイント (`open_room/get_recovery_params`，`battle/get_recovery_params`) の仕様 (OpenVerseは未対応)
- マリガンより後のメッセージ (TurnStart，PlayActions，TurnEndActions，TurnEnd，Judge，BattleFinishなど) の項目
