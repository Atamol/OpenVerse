### ![en](https://flagcdn.com/20x15/gb.png) [English Here](en/server-design.md)

# OpenVerseサーバー設計

## 構成

| サーバー | 実装 | 役割 |
| --- | --- | --- |
| API | C# (ASP.NET Core / Kestrel) | ログイン，カードマスター，デッキ，ルームの管理 |
| バトル | C# (独自のSocket.IO実装) | PvPの通信 |
| CDN | APIサーバーの`/dl/` | アセットの配信 |
| DB | SQLite | デッキ，デッキコード，アンリミテッド解放の状態 |

- 3つのサーバーは1つのプロセス (`OpenVerse.Api`) で動き，1つのポートを使う
- バトルサーバーを使うのはPvPだけで，CP対戦の進行とAIはクライアントが処理する

## APIサーバー

`Program.cs`がリクエストを各ハンドラに振り分けます．

| ハンドラ | 役割 |
| --- | --- |
| `DeckHandler` | デッキ編成，大会上位デッキ紹介，スターターデッキ |
| `PracticeHandler` | CP対戦の相手とデッキの一覧，開始と終了の応答 (結果は記録しない) |
| `RoomHandler` | ルームの管理 |
| `DeckCodeHandler` | デッキコードの発行と読み込み |
| `GuildHandler` | ギルド画面の応答と，[アンリミテッド解放](unlock.md)の切り替え |

`load/index` (ログイン時に読み込むプレイヤーの情報) などの応答は，あらかじめ用意したJSONに所持カード，スリーブ，背景IDを差し込んで返します．所持カードには，通常はデッキに入れられない特殊カード (カードセット90000) も含めて全カードを入れます．特殊カードも入れるのは，所持していないと共有されたデッキから外れるためです．

カード名や能力の文章はクライアントのテキストデータにあるため，カードマスター (`card_master`，カードの基本情報を収めたデータ) には文章の代わりにテキストIDを入れます．

### ルーム数の確認

`RoomHandler`は，ルームを作成する前にバトルサーバーの空きを確認し，空きが無ければエラーを返します．上限の決め方は[desync.md](desync.md#ルーム数の上限)に記載しています．

### プレイヤーとデッキ

デッキは，クライアントがヘッダ`UDID`で送る値ごとに保存します．参加する側のデッキは参加する側のPCに保存し，ランチャーが次のエンドポイントでホストと受け渡します．

| エンドポイント | 内容 |
| --- | --- |
| `GET /openverse/version` | ホストのバージョン |
| `POST /openverse/name` | プレイヤーの名前をホストに送る |
| `POST /openverse/decks` | デッキをホストに送り，ホストにある同じプレイヤーのデッキと置き換える |
| `POST /openverse/decks/changes` | デッキをホストに送る．ホストに無いデッキと，ホストにあるものより新しいデッキだけが取り込まれる |
| `GET /openverse/decks` | ホストにあるデッキを取得する (削除したものも含む) |

デッキのエンドポイントにはヘッダ`UDID`が必要です．参加する側のランチャーは，ゲームを起動する前にホストのデッキを取り込んでから，参加する側のデッキをホストに送ります．ゲームの起動中は10秒ごとに，終了後にもう一度，ホストのデッキを取り込みます．起動中にデッキビルダーで保存したデッキは，`/openverse/decks/changes`で送ります．

デッキの番号 (`deck_no`) はPCごとに付けるため，同じデッキでも異なることがあります．同じデッキかどうかは作成日時で判定し，内容が異なる場合は後から変更したほうを残します．

### 言語

クライアントは表示言語をHTTPヘッダ`LANGUAGE`で送りますが，サーバーは参照せず，すべての言語に同じ応答を返します．サーバーが返す文章のうち，ギルド画面の状態とスターターデッキの名前は日本語と英語を併記し，大会上位デッキの名前と説明は英語で返します．

## ネットワーク

ランチャーは，Steamからインストールしたゲームを複製し，複製の`Assembly-CSharp.dll`に書かれた接続先を次のように変えて起動します．元のゲームとWindowsの設定は変更しないため，管理者権限は不要です．

| 元の接続先 | 変更後 |
| --- | --- |
| `https://utoongaize.shadowverse.jp/shadowverse/` (API) | `http://<ホスト>/shadowverse/` |
| `https://shadowverse-portal.com/api/v1/game_api/` (デッキコード) | `http://<ホスト>/api/v1/game_api/` |
| `https://shadowverse.akamaized.net/` (CDN) | `http://<アセットの配信元>/` |
| `wss://` (対戦) | `ws://` |

接続先のほかに，カード一覧の表示も変えます (`ClientPatch`)．

- デッキ編集などのカード一覧に，所持している特殊カードを表示しない
- アンリミテッド解放がオンの場合は，デッキ編集に全クラスのカードを表示する ([unlock.md](unlock.md#全クラスのカード))

バトルサーバーのアドレスには，クライアントがAPIに接続したときのアドレスを使います．APIの本文はAESで暗号化したままですが，HTTPとWebSocketの通信自体は暗号化しません．

参加する側は，ランチャーにホストのアドレスを入力します．ホストへの接続方法は次のどちらかです．

- VPN: ポートの開放は不要
- 直接接続: ホスト側でTCPの3001番を開放する

### アセットの配信元

アセット (画像，音声など) は，ゲームが各PCに保存したファイルから配信します．クライアントは，別の言語のアセットの一覧を受け取ると，保存済みのファイルを削除します．そのため，参加する側のPCにアセットの一覧があれば，そのPCでもアセット配信専用のサーバーを起動し，足りないファイルだけをホストから取得します．

## バトルエンジン

バトルサーバーは，受け取ったメッセージを相手のクライアントへ渡します．公式サーバーが書き加えていた値 (コスト，条件への回答など) はメッセージに含まれないため，クライアントのバトルエンジンをサーバー上で動かし，同じ試合を再現して値を求めます．仕様は[desync.md](desync.md)に記載しています．

エンジンの使い方は，環境変数`OPENVERSE_ENGINE_ROLE`で指定します．

| 値 | 動作 |
| --- | --- |
| `Observe` | 試合を再現してログに記録する．相手に送るメッセージには，受け取ったメッセージから特定できないカードIDだけを補う |
| `AdviseCost` | `Observe`に加えて，コスト，ステータス，スペルブースト，付与された能力などを補う |
| `AnswerBlanks` (既定) | `AdviseCost`に加えて，条件への回答を補う |

`AnswerBlanks`以外では，数を問い合わせる条件の一部に回答できず，相手のクライアントでその能力が発動しません．

## データの保存先

`%LOCALAPPDATA%\OpenVerse`に保存します．Linuxのパッケージでは`/var/lib/openverse`に保存し，`apt purge`で削除すると，このフォルダも消えます．

| 名前 | 内容 |
| --- | --- |
| `openverse.db` | デッキ，アンリミテッド解放の状態 |
| `deckcodes.db` | デッキコード |
| `card_master_full.csv.gz` | カードマスター |
| `engine` | エンジンのDLLと，効果で加わるカードの一覧 |
| `client` | ゲームの複製 |
| `decker` | デッキビルダーで使うカード名などの一覧 |
| `log` | ログ |
| `settings.json`，`decker.json` | ランチャーとデッキビルダーの設定 |

カードマスターと，`engine`と`decker`の中身は配布物に含まれず，起動するときに各PCのゲームから用意します．配信するアセットの一覧 (`openverse-bundles.csv`) だけは，ゲームのデータフォルダに保存します．

Windowsで`openverse.db`が無い場合は，0.3.0から0.4.0の保存先 (`%USERPROFILE%\AppData\LocalLow\Cygames\Shadowverse`) にあるファイルをコピーして使います．

古いバージョン (0.4.0以前) のデッキの移動をインストーラーで選ぶと，ランチャー (`OpenVerse.exe --move-decks`) がデッキを`openverse.db`に加えます．移動元のフォルダの既定は，Windowsに残る起動の記録から見つけた，デッキのある古いバージョンのフォルダで，見つからない場合はゲームのデータフォルダです．

| 移動元のファイル | 作成日時の同じデッキが既にある場合 |
| --- | --- |
| 選んだフォルダの`openverse.db`，`server\openverse.db` | 加えない |
| 選んだフォルダの`decks.json` (ホストに参加して作ったデッキ) | 内容が違えば両方を残す |
| ゲームのデータフォルダの`openverse.db` (前回の引き継ぎの後に変更されたデッキ) | 内容が違えば両方を残す |

このバージョンで変更または削除したデッキは変わりません．読み込んだファイルは名前の末尾に`.old`を付けて残しますが，ゲームのデータフォルダのファイルは名前を変えません．

## 設定

サーバーの主な環境変数です．対戦に関わるものは[desync.md](desync.md#設定)に記載しています．

| 変数 | 既定 | 内容 |
| --- | --- | --- |
| `OPENVERSE_PORT` | なし | ポート番号．ランチャーは3001番から順に空いている番号を，`openverse_amd64.deb`は3001番を設定する |
| `OPENVERSE_DATA` | `%LOCALAPPDATA%\OpenVerse` | 上記のデータの保存先 |
| `OPENVERSE_DECK_DB` | 上記の`openverse.db` | デッキの保存先 |
| `OPENVERSE_BUNDLE_DIR` | ゲームのデータフォルダ | 配信するアセットの場所 |
| `OPENVERSE_ASSETS_ONLY` | なし | `1`にすると，そのPCにだけアセットを配信し，ほかの機能は動かさない |
| `OPENVERSE_ASSET_FALLBACK` | なし | そのPCに無いアセットの取得元 (`http://host:port`) |
| `OPENVERSE_NAME` | Steamの名前 | ホストのプレイヤーの名前 |
| `OPENVERSE_NODE_URL` | なし | バトルサーバーのアドレス (`host:port`)．トンネル経由などでAPIのアドレスと違うときに指定する |

Linuxのパッケージでは，`openverse`コマンドで次の設定を変えられます．値は`/etc/default/openverse`に保存し，サーバーが動いていれば再起動して反映します．

| 設定 | 変数 | 既定 | 値 |
| --- | --- | --- | --- |
| `port` | `OPENVERSE_PORT` | `3001` | 1024から65535 |
| `rooms` | `OPENVERSE_ENGINE_PAIRS` | `auto` | 同時に使えるルームの上限 (1から1000)．空きメモリから決まる数のほうが少なければ，そちらが上限になる．`auto`では空きメモリだけで決まる |
| `battle-address` | `OPENVERSE_NODE_URL` | `none` | `host:port` |
| `log-frames` | `OPENVERSE_LOG_FRAMES` | `off` | `on`にすると，対戦のメッセージをすべてログに残す |

ほかの変数は，`/etc/default/openverse`に`変数=値`の行を書き加え，`sudo openverse restart`で反映します．サービスが書き込めるのは`/var/lib/openverse`だけなので，`OPENVERSE_DATA`と`OPENVERSE_DECK_DB`は変えられません．

`openverse status`は，`GET /openverse/status`から，起動した時刻，使用中のルームの数と上限，メモリの使用量，エンジンが動いているかを読みます．このエンドポイントは，同じマシンから`127.0.0.1`宛てに送られたリクエストにだけ応答します．

## 配布

| ファイル | 内容 |
| --- | --- |
| `OpenVerse-Setup.exe` | Windowsのインストーラー．ランチャー (`OpenVerse.exe`)，サーバー (`OpenVerse.Api.exe`)，デッキビルダー (`openverse-decker.exe`) をユーザーのフォルダにインストールする |
| `openverse_amd64.deb` | DebianとUbuntuのパッケージ．サーバーと`openverse`コマンドを`/usr/lib/openverse`にインストールし，サーバーをsystemdのサービス (`openverse.service`) として動かす |

更新するときは，Windowsでは新しい`OpenVerse-Setup.exe`を実行し，Linuxでは`sudo openverse update`を使います．このコマンドは，GitHubで公開されている最新の`openverse_amd64.deb`をダウンロードし，ハッシュを確かめてからインストールします．ファイルを指定してインストールする場合は，`sudo openverse update ./openverse_amd64.deb`を使います．Windowsでは，アンインストールしてもデッキと設定は残ります．

どちらのファイルにも，同梱しているライブラリのライセンスが`licenses`フォルダに入っています．

Linuxのサーバーには，ゲームのあるPCで用意したデータが必要です．Windowsで「ホストになる」を押して一度ゲームを起動した後，`%LOCALAPPDATA%\OpenVerse`の`card_master_full.csv.gz`と`engine`フォルダをサーバーにコピーし，`sudo openverse import コピー先のフォルダ`で`/var/lib/openverse`に取り込みます．

どちらのファイルも，Windowsで`build-release.ps1`を実行すると作成できます．.NET 10 SDK，PowerShell 7以降，クライアントのエンジンのDLLが必要です．DLLは，一度ゲームを起動したPCの`%LOCALAPPDATA%\OpenVerse\engine`から`src/OpenVerse.Engine/lib/`にコピーします (`framework`と`tables`フォルダは不要)．
