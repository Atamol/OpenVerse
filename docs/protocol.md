# 通信仕様

![en](https://flagcdn.com/20x15/gb.png) [English](en/protocol.md)

対象はSteam版クライアント (App ID 453480，Unity 2020.3.18 LTS，Mono) です．「必須」は，欠けるとクライアントで例外が発生する項目を指します．

## 接続先

クライアントの接続先は，`Wizard.SetUp.InitFrameWorkSettings`で設定されます．OpenVerseでは，ランチャーが書き換えます ([server-design.md](server-design.md#ゲームの接続先の変更))．

| 用途 | URL | スキーム |
| --- | --- | --- |
| API | `utoongaize.shadowverse.jp/shadowverse/` | https |
| アセット (CDN) | `shadowverse.akamaized.net/` | https |
| バトルサーバー (Node) | ルームの作成，入室，マッチングのレスポンスに含まれる`node_server_url` (起動時は空) | ws:// (wss://も可) |
| デッキコード | `shadowverse-portal.com/api/v1/game_api/` | https |

APIのエンドポイントの一覧は，クライアントの`CuteNetworkDefine.ApiUrlList` (起動，認証，課金) と`ApiType.ApiList` (その他) にあります．

## 暗号化 (`CryptAES`)

### API用: `encrypt` / `EncryptRJ256Api`

- AES-256-CBC / PKCS7，ブロック長128 bit
- key = `Cryptographer.generateKeyString()` (ランダム32 byte)
- IV = `Certification.Udid`のハイフンを除いた先頭16文字 (UTF-8)
- 構造: `[暗号文][key(32 byte平文)]`

### バトルサーバー用: `encryptForNode` / `DecryptRJ256ForNode`

- AES-256-CBC / PKCS7，ブロック長128 bit
- key = ランダム32 byte，IV = keyの先頭16 byte
- 構造: `[key(32 byte平文)][base64(暗号文)]`

## ペイロードの形式

### API (HTTP)

- リクエスト: `PostParams`をJSON，MessagePack，AESの順に変換し，バイト列として送信する
  - ボディの作成は`_createBodyMsgpack` (デフォルト) または`_createBodyJson`
  - `encrypt=true`の場合に`CryptAES.encrypt` (`EncryptRJ256Api`) で暗号化する
- レスポンス: `{ data_headers: { result_code, servertime }, data: {...} }`
  - ボディはbase64テキスト．`encrypt=true`の場合は`CryptAES.decrypt`で復号し，`MessagePackSerializer.ToJson`でJSONに変換する
  - 成功時の`result_code`は`1`

### バトルサーバー (Socket.IO)

- 送信: `JSON -> encryptForNode -> MessagePackSerializer.Serialize(string)`
- 受信: `Deserialize<string> -> decryptForNode -> MiniJSON`
- トランスポート: websocket (pollingは使用しない)
- フレーミング: URLは`EIO=4`だが，動作はEngine.IO v3 (pingはクライアントが送信する)．メッセージは先頭が`4`のテキストフレームで，バイナリ添付はSocket.IO v2 (`{_placeholder,num}`と，先頭が`0x04`の別フレーム)
- PingInterval / PingTimeout: クライアント側で2000 / 5000 msに固定

## 認証

クライアントはSteamのセッションチケットで認証し，`PostParams`に`viewer_id`，`steam_id`，`steam_session_ticket`を含めて送信します．OpenVerseはチケットを検証しません．

`viewer_id`を持たないクライアントは`tool/signup`を呼び出し，レスポンスの`data_headers`から`viewer_id`，`short_udid`，`udid`を取得します．OpenVerseは`UDID`から`viewer_id`を算出するため，どのサーバーでも同じ値になります．

## リクエストヘッダ (`NetworkTask.PrepareHeaders`)

`UDID`，`SHORT_UDID`，`SID`，`PARAM`，`DEVICE`，`APP_VER`，`RES_VER`，`DEVICE_ID`，`DEVICE_NAME`，`GRAPHICS_DEVICE_NAME`，`IP_ADDRESS`，`PLATFORM_OS_VERSION`，`KEYCHAIN`，`IDFA`，`LOCALE`，`LANGUAGE`，`REGION_CODE`，`PLATFORM`，`WSS`，`IPV6_CONNECTION`，`CARD_MASTER_HASH`

`UDID`は，`tool/signup`や`check/special_title`など，一部のリクエストだけに含まれます．値は`Cryptographer.encode`で変換されており，先頭の4文字が元の長さ (16進数)，以降は4文字ごとの3文字目が元の文字 (文字コードに10を加算した値) です．サーバーは`SID`と`UDID`の対応を保持し，以降のリクエストの復号に使用します．`SID`は`viewer_id`と`UDID`から算出されるため，`tool/signup`の後に変わります．

## ゲームの起動フロー

1. `SetUp.InitFrameWorkSettings`: URLとスキームを設定し，`NetworkManager.Certification()`を呼び出す
2. `CheckSpecialTitleTask` (`check/special_title`): 最初のリクエスト (encrypt=true，useJson=false)．必須項目は`data_headers`の`result_code`と`servertime`
3. `viewer_id`が無い場合は，`tool/signup`で取得する
4. `GameStartCheckTask` (`check/game_start`): 規約への同意状況などを取得する．必須項目は`data`の`tos_state`，`policy_state`，`kor_authority_state`，`tos_id`，`policy_id`，`kor_authority_id`
5. `load/index`: 所持カードやデッキなどを取得する．カードマスターの更新が必要な場合は，`immutable_data/card_master`で取得する
6. `mypage/index`: ホーム画面へ遷移する

## デッキAPI

`deck_format`の値は`0=All, 1=Rotation, 2=Unlimited, 3=PreRotation, 4=Crossover, 5=MyRotation, 10=TwoPick, 20=Sealed, 31=Hof, 33=Windfall, 39=Avatar`です．クライアント内部のenumとは値が異なり，`FormatConvertApi`で変換されます．

`deck/info`は，リクエストの`deck_format`に応じて次の項目を返します．`data.maintenance_card_list`はいずれの場合も必須です．

- `0`: `data.user_deck_rotation`，`data.user_deck_unlimited`，`data.user_deck_pre_rotation`，`data.user_deck_crossover`，`data.user_deck_my_rotation`，`data.user_deck_avatar` (すべて省略可)
- それ以外: `data.user_deck_list`

`deck/update`は，更新後のデッキ一覧を`data.user_deck_list`で返します．`data.achieved_info:{}`と`data.reward_list:[]`は必須です．リクエストの項目は次のとおりで，`sub_class_id`が含まれるのはCrossoverだけです．

`deck_no, class_id, sub_class_id, leader_skin_id, is_random_leader_skin, leader_skin_id_list, sleeve_id, deck_name, is_delete(0/1), card_id_array, deck_format, rotation_id`

| パス | リクエスト | レスポンスの主な項目 |
| --- | --- | --- |
| `deck/get_empty_deck_number` | `deck_format` | `data.empty_deck_num:int` (0以下の場合は空きなし) |
| `deck/update_name` | `deck_no, deck_name, deck_format` | `data.user_deck` (1件) |
| `deck/update_sleeve` | `deck_no, sleeve_id, deck_format` | `data.user_deck` |
| `deck/update_leader_skin` | `deck_no, leader_skin_id, deck_format` | `data.user_deck` |
| `deck/update_order` | `deck_order:int[], deck_format` | 更新後の`data.user_deck_list` |
| `deck/delete_deck_list` | `deck_no_list:int[], deck_format` | 更新後の`data.user_deck_list` |
| `auto_deck/create` | `deck_format, class_id, chosen_card_ids, tournament_id, rotation_id` | `data:[int...]` (`chosen_card_ids`を含む，デッキ全体のカードID) |

- デッキの必須項目は`deck_name` (string)，`class_id` (int，1〜8)，`card_id_array` (int[]) で，他は省略可
- 構築ルールはクライアントが判定する
- デッキの共有 (`deck_code` / `deck`) の通信は暗号化されない (`encrypt=false`)

## CP戦API

対戦はクライアント側で完結し，OpenVerseは結果を記録しません．

| パス | リクエスト | レスポンスの主な項目 |
| --- | --- | --- |
| `practice/info` | (なし) | `data:[{practice_id, text_id, class_id, chara_id, degree_id, ai_deck_level, ai_logic_level, ai_max_life, is_campaign_practice, battle3dfield_id, is_maintenance}...]` |
| `practice/deck_list` | `deck_format` (`0`) | `deck/info`と同じ形式 |
| `practice/start` | (なし) | `data:{}` (`mission_parameter`は省略可) |
| `practice/finish` | `deck_no, is_win, evolve_count, total_turn, enemy_class_id, difficulty, deck_format, class_id, mission, recovery_data` | `data:{get_class_experience, class_experience, class_level, achieved_info, reward_list}` (`achieved_info`は`{}`でよい) |

- AIのデッキと思考ロジックは，クライアントがマスターデータ (`master_practice_ai_setting`) からクラスと`ai_deck_level`で選択する (`ai_logic_level`は必須だが，値は無視される)
- 対戦の開始には，`load/index`の`open_battle_field_id_list` (解放済みの背景IDの配列) が必須

## 大会上位デッキ紹介API

| パス | リクエスト | レスポンスの主な項目 |
| --- | --- | --- |
| `introduce_deck/info` | `series_id` (省略時は最新) | `data:{series_id, display_format, display_deck_list:[deck+player_name+introduction+thumbnail_card_id], series_list:[{series_id, series_name, is_ts_rotation}]}` |

## ルームマッチAPI (HTTP)

| パス | 用途 | レスポンスの主な項目 |
| --- | --- | --- |
| `open_room/create_room` | ルームの作成 (オーナー) | 必須: `data.room_id` (5桁の数字の文字列)，`data.node_server_url`，`data.is_invitation_user:bool`．`data.battle_id`も返す |
| `open_room/enter_room` | 入室 (ビジター) | 必須: `data.result_reason:int` (0=成功)．成功時は次も必須: `data.oppo_info.{oppoId, battlePoint, degreeId, emblemId, country_code, rank, max_rank, userName, isOfficial}`，`data.node_server_url`，`data.is_friend:int`，`data.guild_id`，`data.oppo_guild_id`，`data.battle_type:int`，`data.deck_format:int` |
| `open_room/leave_room` | 退室 (ビジター) | `data.result_reason`，`data.room_result:int(1=OK)` |
| `open_room/kick_room`，`open_room/force_kick_room` | ビジターの強制退室 (オーナー)．後者は，接続が切れたビジターに使用する | `data.room_result:int(1=OK)` |
| `open_room/close_room` | ルームの解散 (オーナー) | `result_code`のみ |
| `open_room/force_release_room` | オーナーの接続が切れたルームの解散 (ビジター) | `data.room_result:int(1=OK)`．`1`以外の場合，クライアントは10秒間隔で再試行する |
| `open_room/initialize_room_battle` | 対戦後のルームの状態の取得 | `data.battle_id`，`data.my_battle_result:{}`，`data.opponent_battle_result:{}`，`data.used_deck:int`，`data.is_settled:int` |
| `open_room_battle/set_deck` | デッキの選択 | `result_code`のみ (`gathering_room_battle/set_deck`なども同様) |
| `open_room_battle/do_matching` | マッチング | `data.matching_state:int` (3004=SUCCEEDED，3007=SUCCEEDED_OWNER)，`data.battle_id:string`，`data.card_master_id:int` |
| `deck/deck_entry` | 複数デッキの選択 (Bo3など) | `result_code`のみ |
| `open_room/ban_deck` | 禁止デッキの選択 | `result_code`のみ |

- ルームの作成や入室に失敗した場合は，`result_code`で理由を返す ([主な結果コード](#主な結果コード))
- `node_server_url`はスキームを除いた`host:port` (例: `127.0.0.1:3001`) で，クライアントは先頭に`ws://`を付けて接続する (`SetNodeServerURL`)

## バトルサーバーとの通信 (Socket.IO)

### 接続

接続先: `ws://<node_server_url>/?EIO=4&transport=websocket`

次の値を，WebSocketのアップグレードリクエストのHTTPヘッダとして送信します．同じ値がURLのクエリパラメータにも含まれます．

- `BattleId`: 文字列 (平文)．ルームマッチでは`room_id`を使用する
- `viewerId`: `CryptAES.encryptForNode(viewerId.ToString())` (先頭32文字が鍵，残りがbase64の暗号文)
- `User-Agent`: `SystemInfo.operatingSystem`

クライアントは対戦ごとに新しく接続します．サーバーは，接続元のIPアドレスでオーナーとビジターを判別し，判別できない場合は`viewerId`，次に接続順を使用します．両者の`viewerId`が同じ場合 (保存データごとコピーしたクライアントなど) は，ビジターの値に1を加算します．

### イベント

| イベント | 方向 | 内容 |
| --- | --- | --- |
| `msg` | クライアント→サーバー | 通常のメッセージ．ペイロードは`MessagePack(CryptAES.encryptForNode(JSON(...)))`で，サーバーは`pubSeq` (int) をACKで返す |
| `hand` | クライアント→サーバー | 手札の操作 (touch / select_skill / select_object / turn_end_ready / slide)．ペイロードは`MessagePack(JSON([...]))`で，暗号化しない．slideとselect_skillは4番目の要素が`pubSeq`で，サーバーはACKで返す |
| `synchronize` | サーバー→クライアント | 通常のメッセージ．種別は`uri`で識別する |
| `alive` | 双方向 | 死活監視 (Gungnir)．`InitNetwork`の成功後，クライアントが5秒間隔で送信する．サーバーは，送信元のクライアントの状態を`scs`，相手の状態を`ocs`で返す (`ONLINE`，`WAITING`，`OFFLINE`，`TIMEOUT`) |

### ペイロードの共通項目

- `uri:string`: メッセージの種別 (`InitNetwork`，`TurnStart`，`Resume`，`Watch`，`Maintenance`など)
- `viewerId:int`
- `uuid:string`: `Certification.Udid`
- `bid:string`: マッチング後の`battle_id`
- `pubSeq:int`: クライアントが送信するメッセージのシーケンス番号 (2から開始．ACKを要求しないメッセージには含まれない)
- `playSeq:int`: サーバーが送信するメッセージの[シーケンス番号](#playseqの採番)
- `cat:int`: 分類 (`1=battle, 2=matching, 3=room, 11=watch, 99=general`)

### ルーム作成から対戦後までの流れ

1. クライアントが`InitNetwork` (cat:99) を送信し，サーバーが`InitNetwork`を返す (ペイロードは任意)
2. オーナーが`RoomCreate`，ビジターが`RoomEntry` (cat:3) を送信し，サーバーが同じ`uri`のメッセージで`resultCode:1`を返す．10秒以内に届かない場合，クライアントはタイムアウトとして扱う
3. 両者がデッキを選択して`SetupComplete`を送信すると，サーバーが両者に`RoomReady`を送信する
4. 両者が`open_room_battle/do_matching`を呼び出して`InitRoomBattle` (cat:2) を送信すると，サーバーが`Matched`を送信する: `{uri, bid, turnState:0|1, selfInfo, oppoInfo, selfDeck:[{idx,cardId}...], playSeq}`．`turnState`は`0`が先攻，`1`が後攻で，`BattleStart`にも同じ値を設定する．`Ready`より後に転送する対戦のメッセージでは，両者とも`0`にする
5. 両者が`Loaded` (cat:1) を送信すると，サーバーが`BattleStart` (playSeqなし) を送信する: `{uri, battleStartDate:<UNIX時刻，ミリ秒>, selfInfo, oppoInfo}`
6. クライアントが`Deal`を送信すると，サーバーが`Deal`を返す: `{uri, cards:[{idx,cardId,isSelf,pos,to}...], idxChangeSeed, oppoIdxChangeSeed}` (末尾の2つは，デッキに加えたカードの位置を決める乱数シードで，順に自分のデッキ用と相手のデッキ用．`-1`は未使用)．サーバーが先に送信すると，クライアントでマリガンが開始されない
7. クライアントが`Swap`を送信すると，サーバーが引き直したカードを`Swap`で返す．両者の`Swap`が完了すると，サーバーが両者に`Ready`を送信する．最初のターンは先攻のクライアントが開始するため，サーバーは先攻に`TurnStart`を送信しない
8. 対戦中のメッセージ (`TurnStart`，`PlayActions`，`TurnEnd`など) は，サーバーが[値を補完して](desync.md#メッセージの補完)相手に転送する．`Judge`は相手に転送せず，送信者に返す．対戦が終了すると，サーバーが[勝敗を判定し](#勝敗判定)，両者に`BattleFinish`を送信する
9. 対戦後にルームへ戻ったクライアントが`Reenter`を送信すると，サーバーが両者の勝利数を返す: `{uri, resultCode:1, isSelf:1, ownerWin, guestWin}`

### `Matched`と`BattleStart`の必須項目

| メッセージ | 格納先 | 必須項目 |
| --- | --- | --- |
| `Matched` | `selfInfo` | `oppoId, userName, fieldId, sleeveId, emblemId, degreeId, country_code, isOfficial` |
| `Matched` | `oppoInfo` | `userName, sleeveId, emblemId, degreeId, country_code, isOfficial` |
| `Matched` | `selfDeck` | `idx, cardId` |
| `BattleStart` | `selfInfo`，`oppoInfo` | `rank, classId, charaId` |

`oppoId`は相手の`viewerId`です．`Matched`の`selfInfo`には，`viewerId`，`deckCount`，`seed` (乱数シード．両者に同じ値を送信する) も含めます．

### ルーム内のメッセージ

`uri`は，`Wizard.RoomMatch.PlayerController.ROOM_URI`のメンバー名です．`DeckSelect`や`SetupComplete`などの操作は，サーバーが`resultCode:1`と`isSelf` (送信者には`1`，相手には`0`) を付けて両者に送信します．次のメッセージは例外です．

- `ChatStamp`: 受信した`stamp`を`chatStamp:{stamp}`に入れ，相手だけに送信する
- `Leave`，`Release`，`ForceRelease`: `isSelf`を付けない．`ForceRelease`は，相手に`Release`として送信する

OpenVerseは`GatheringEntry`，`CheckGatheringRoom`，`RecoveryRoom`と，復帰用のエンドポイント (`open_room/get_recovery_params`，`battle/get_recovery_params`) に対応していません．

### `playSeq`の採番

クライアントはメッセージを`playSeq`の順に1つずつ処理し，欠番があると以降のメッセージを処理しません．ルーム画面やカード一覧の読み込み中は，番号付きのメッセージを保留し，番号の無いメッセージを破棄します．

- `RoomCreate`，`RoomEntry`，`Reenter`への応答を1とし，対戦の開始後もリセットしない．これより前に番号付きのメッセージを送信すると，クライアントはこれらの応答を処理できず，タイムアウトする
- `InitNetwork`には付けない．クライアントは処理してもシーケンス番号を進めないため，付けると以降のメッセージを処理できなくなる
- `BattleStart`には付けない
- 対戦中のクライアントに送信するルームのメッセージには付けない．クライアントはシーケンス番号を進めずに破棄する

### 切断と再接続

クライアントは，サーバーからの応答が5秒間無いと切断し，すぐに再接続します．`InitNetwork`は再送せず，シーケンス番号は切断前の値を引き継ぎます．

サーバーは，新しい接続の最初のメッセージが`InitNetwork`以外で，同じルームに同じ`uuid`のプレイヤーがいる場合，再接続とみなします．切断後の最初のメッセージが`InitNetwork`の場合は，対戦を放棄したとみなします．

切断の前後に送信したメッセージは失われることがあるため，次の値を使用して双方が再送します．

- `currentSeq` (クライアントが`alive`で送信): 欠番なく受信した最後の`playSeq`．サーバーがこれより後のメッセージを同じ`playSeq`で再送すると，クライアントは受信済みのものを破棄して続きを処理する
- `clientPubSeq`と`reqResend:1` (サーバーが`alive`で返す): サーバーが最後に受信した`pubSeq`と，再送の要求．クライアントは，前回の送信から3秒以上経過していれば，これより後のメッセージを再送する

クライアントは，ACKが3秒以内に届かない場合，再送を要求されるまで次のメッセージを送信しません．そのため，同じ`pubSeq`のメッセージが複数回届くことがあります．

| 切断時の状態 | 再接続の猶予時間 | タイムアウト時の処理 |
| --- | --- | --- |
| 対戦中 | 30秒 | 相手の勝利とする |
| ルーム内 | 180秒 | 相手に`ocs:TIMEOUT`を通知する |

3秒以内に再接続しない場合は，相手に`ocs:WAITING`を通知します (マリガン中を除く)．ルーム内のクライアントは，`ocs`に応じて次のように動作します．

- `WAITING`，`OFFLINE`: 相手の欄に切断マークを表示する
- `TIMEOUT`: 相手が離脱したとみなす．オーナーは`Kick`を送信してから`force_kick_room`を呼び出し，ビジターは`ForceRelease`を送信してから`force_release_room`を呼び出す

サーバーからの応答が180秒間無い場合，クライアントはルームから退室します．

### 勝敗判定

クライアントが対戦の終了時に送信する`JudgeResult` (`log:100`) には勝敗が含まれないため，サーバーが次の優先順位で判定し，`BattleFinish`で通知します．

1. [ミラー](desync.md#サーバーでの対戦の再現-ミラー)の勝敗判定
2. リーダーの体力 (両者とも0以下の場合は，ターンプレイヤーの敗北)
3. デッキ切れ (`orderList`の`deckOut`．`reverseDeckOut`もある場合は勝利)
4. 特殊勝利 (`orderList`の`specialWin`)

`BattleFinish`を受信したクライアントは，未再生のアクションをスキップして結果を表示します．そのため，体力が0になって終了した対戦では，サーバーは，ターンプレイヤーから`TurnEndFinal`を受信した時点でターンプレイヤーに，相手から`Judge` (再生完了後に送信される) を受信した時点で相手に通知します．

対戦の進行が停止し，両者が`JudgeResult`で異常を報告した場合も同じ優先順位で判定し，判定できない場合は体力の多い側の勝利とします．`log:700` (95秒間操作なし) は長考でも送信されるため，両者とも`700`の場合は対戦を続行します．

## 主な結果コード

| 値 | 意味 |
| --- | --- |
| `1` | 成功 |
| `101` | 全体メンテナンス |
| `204` | バージョンエラー |
| `1751` | 指定したルームが存在しない (`enter_room`) |
| `1752` | ルームが満員 (`enter_room`) |
| `1754` | ルーム数が上限に達している (`create_room`) |
| `2000`〜`2999` | 機能ごとのメンテナンス |
| `30001`，`30213` (バトルサーバー) | タイトルへ戻る |
| `30002` (バトルサーバー) | 無効試合 |
