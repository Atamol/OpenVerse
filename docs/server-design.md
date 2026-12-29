# サーバーの設計とビルド方法

![en](https://flagcdn.com/20x15/gb.png) [English](en/server-design.md)

`OpenVerse.Api`が，API，バトル (Socket.IO)，アセット配信 (`/dl/`) を，1つのプロセスと1つのポートで処理します．

| フォルダ | 内容 |
| --- | --- |
| `src/OpenVerse.Common` | 共通のコード (暗号，デッキ，カードマスター，ゲームへのパッチなど) |
| `src/OpenVerse.Api` | APIサーバー |
| `src/OpenVerse.Battle` | バトルサーバー |
| `src/OpenVerse.Engine` | バトルエンジンの読み込みと管理 |
| `src/OpenVerse.EngineHost` | クライアントのバトルエンジンを呼び出すコード (.NET Framework 4.8) |
| `src/OpenVerse.UnityShim` | `UnityEngine.CoreModule.dll`の代替実装 |
| `tools/OpenVerse.Launcher` | ランチャー (Windows) |
| `tools/OpenVerse.Decker` | デッキビルダー (Windows) |
| `tools/OpenVerse.Command` | `openverse`コマンド (Linux) |

## ゲームの接続先の変更

ランチャーは，Steam版のゲームをコピーし，コピーした`Assembly-CSharp.dll`の接続先を書き換えて起動します．

| 変更前 | 変更後 |
| --- | --- |
| `https://utoongaize.shadowverse.jp/shadowverse/` (API) | `http://<ホスト>/shadowverse/` |
| `https://shadowverse-portal.com/api/v1/game_api/` (デッキコード) | `http://<ホスト>/api/v1/game_api/` |
| `https://shadowverse.akamaized.net/` (CDN) | `http://<アセットの配信元>/` |
| `wss://` (バトル) | `ws://` |

## アセットの配信

クライアントは，受信したアセット一覧の言語が保存済みのアセットと異なる場合，保存済みのアセットを削除します．そのため，ランチャーは参加者のPCでもアセット配信専用のサーバーを起動し，不足しているファイルだけをホストから取得します (アセット一覧が無いPCでは，すべてホストから取得する)．

## デッキの同期

参加者のデッキは各自のPCに保存され，ランチャーがホストと同期します (`DeckSync`)．プレイヤーは`UDID`ヘッダの値で識別します．

- ゲームの起動前: ホスト側の変更をローカルにマージし，その結果でホスト側のデッキを置き換える (前回，接続が切れてマージできなかった変更を失わないため)
- ゲームの起動中: 10秒ごと，およびデッキビルダーでの保存直後に，双方の変更をマージする
- ゲームの終了後: ホスト側の変更をローカルにマージする

`deck_no`はPCごとに異なるため，デッキは作成日時で識別します．内容と並び順は，それぞれ更新日時の新しいほうを採用します (`DeckStore.Merge`)．

## デッキコードと共有用URL

発行から30日が経過したデッキコードは，サーバーの起動時に削除されます．デッキビルダーは，発行したデッキコードを，最後に参加したホストとローカルに登録します．

共有用URLはゲーム内で生成されるQRコードと同じ形式で，デッキの内容が含まれるため，どのホストでも読み込めます．

```
https://shadowverse-portal.com/deck/1.<クラス>.<カード>.<カード>...?lang=ja
```

クラスは1〜8 (エルフ，ロイヤル，ウィッチ，ドラゴン，ネクロマンサー，ヴァンパイア，ビショップ，ネメシスの順) です．カードは，カードIDを64進数で表した5文字です (`0`〜`9`，`A`〜`Z`，`a`〜`z`，`-`，`_`の順)．

## OpenVerse独自のエンドポイント

| エンドポイント | 内容 |
| --- | --- |
| `GET /openverse/version` | バージョンを返す |
| `GET /openverse/status` | ルーム数，メモリ使用量などを返す．`127.0.0.1`へのリクエストにだけ応答する |
| `POST /openverse/name` | プレイヤー名を設定する |
| `GET /openverse/decks` | プレイヤーのデッキを返す (削除済みのものを含む) |
| `POST /openverse/decks` | プレイヤーのデッキを，送信されたデッキで置き換える |
| `POST /openverse/decks/changes` | 送信されたデッキのうち，新しい変更だけをマージする |
| `POST /openverse/deckcode` | `clan`，`deck_format`，`cardID`を送信するとデッキコードを発行し，`deck_code`を送信するとデッキを返す |

デッキのエンドポイントには`UDID`ヘッダが必要です．

`POST /openverse/deckcode`の`clan`は，[共有用URL](#デッキコードと共有用url)のクラスと同じ番号です．`deck_format`には`1`を指定します ([デッキAPI](protocol.md#デッキapi)の`deck_format`とは番号が異なり，読み込み時には使用されない)．

## データの保存先

Windowsでは`%LOCALAPPDATA%\OpenVerse`，Linuxのパッケージでは`/var/lib/openverse`です．アンインストールしてもデッキと設定は残りますが，Linuxの`apt purge`ではすべて削除されます．

| 名前 | 内容 |
| --- | --- |
| `openverse.db` | デッキ，アンリミテッド解放の状態 |
| `deckcodes.db` | デッキコード |
| `card_master_full.csv.gz` | カードマスター (ゲームデータから生成) |
| `engine` | バトルエンジンのDLL (ゲームからコピー) |
| `client` | ゲームのコピー |
| `decker` | デッキビルダーで使用するカード名など |

## 設定

環境変数で指定します．Linuxのパッケージでは，設定名がある変数は`sudo openverse config 設定名 値`で変更できます (`default`を指定するとデフォルト値に戻る)．他の変数は`/etc/default/openverse`に記述し，`sudo openverse restart`で反映します．

| 変数 | 設定名 | デフォルト値 | 内容 |
| --- | --- | --- | --- |
| `OPENVERSE_PORT` | `port` | `3001` | ポート番号 |
| `OPENVERSE_ENGINE_PAIRS` | `rooms` | `auto` | [ルーム数の上限](#ルーム数の上限)．`auto`では空きメモリだけで決まる |
| `OPENVERSE_NODE_URL` | `battle-address` | `none` | バトルサーバーのアドレス (`host:port`)．トンネル経由など，APIと異なるときに指定する |
| `OPENVERSE_LOG_FRAMES` | `log-frames` | `off` | 対戦のメッセージをすべてログに出力する (`on`または`off`) |
| `OPENVERSE_DATA` | | 上記の保存先 | データの保存先 (Linuxのパッケージでは変更不可) |
| `OPENVERSE_BUNDLE_DIR` | | ゲームのデータフォルダ | 配信するアセットのフォルダ |
| `OPENVERSE_ASSET_FALLBACK` | | | ローカルに無いアセットの取得元 (`http://host:port`) |
| `OPENVERSE_ENGINE_ROLE` | | `AnswerBlanks` | [ミラー](desync.md#サーバーでの対戦の再現-ミラー)で補完する範囲．`Observe`はカードIDのみ，`AdviseCost`はコストやステータスなども，`AnswerBlanks`は能力の発動条件も補完する |
| `OPENVERSE_SPIN` | | `0` | `1`にすると，[`spin`](desync.md#乱数の消費回数)を送信する |
| `OPENVERSE_DESYNC` | | `warn` | `stop`にすると，盤面が2回連続で一致しなかった対戦を無効試合にする |
| `OPENVERSE_PEER_TIMEOUT` | | `0` | 45秒間応答が無いクライアントを切断とみなし，対戦を終了する (`1`で有効) |

### ルーム数の上限

上限は，1ルームあたり250 MB ([ミラー](desync.md#サーバーでの対戦の再現-ミラー)の実行に使用する) として，空きメモリから算出します (1 GBは他の用途に確保する)．上限に達している場合，ルームの作成リクエストには結果コード`1754`を返します．

確保したメモリは次の対戦で再利用し，サーバーを終了するまで解放しません．

## ビルド方法

Windowsで`build-release.ps1`を実行すると，`OpenVerse-Setup.exe`と`openverse_amd64.deb`が生成されます．

必要なもの:

- .NET 10 SDK
- PowerShell 7以降
- バトルエンジンのDLL: 「ホストになる」でゲームを起動し，`%LOCALAPPDATA%\OpenVerse\engine`のDLLを`src/OpenVerse.Engine/lib/`にコピーする

`OpenVerse.Api`を直接起動する場合は，`OPENVERSE_PORT`を設定してください．設定しない場合，カードマスターの生成とバトルエンジンの起動は行われません．
