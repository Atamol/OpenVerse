![](https://progress-bar.xyz/82?width=100&title=Progress:)

### [![Discord](https://img.shields.io/badge/Discord-Join-5865F2?logo=discord&logoColor=white)](https://discord.gg/VMjWKegucJ)

### ![en](https://flagcdn.com/20x15/gb.png) [English Here](README.en.md)

# OpenVerse

2026年7月1日 (水) 11:00にサービスが終了した，Shadowverse (Steam版) のエミュレーションサーバープロジェクト．  
サービス終了後も，デッキ編成，CPとの対戦，ルームマッチができます．

## 機能

自分でサーバーを立てると，次の機能が使えます:
- デッキの編成
- 全カードの無償化
- CP戦
- ルームマッチ

なお，
- パズル
- ランクマッチ
- ガチャ
- 課金

などその他の機能は，現時点では視野に入れていません．

## 進捗

ルームマッチはほぼ実装済みで対戦できますが，一部の効果で同期ずれが残っているため，修正を進めています．フェーズごとの進捗は[roadmap](docs/roadmap.md)から確認できます．

![](https://progress-bar.xyz/82?width=500&title=Progress:)

- [x] プロジェクトの設計
- [x] クライアントの解析 (暗号，通信フォーマット，エンドポイント)
- [x] ホームなどのUI
- [x] 全カード，ボイス，スリーブの解放
- [x] デッキ編成
- [x] 対CP
- [x] ルームマッチ

## 仕組み

公式サーバーの代わりに，OpenVerseがSteamクライアントとHTTPおよびSocket.IOで通信します:
- APIサーバー (HTTP): ログイン，カードマスター，デッキ情報，ルームマッチ
- バトルサーバー (Socket.IO): オンライン対戦
- CDN (APIサーバーの`/dl/`): ゲームアセット

APIのリクエストとレスポンスは，JSONをMessagePackで包み，AESで暗号化します．通信の仕様は[protocol.md](docs/protocol.md)，サーバーの構成は[server-design.md](docs/server-design.md)，対戦の同期は[desync.md](docs/desync.md)，アンリミテッド解放は[unlock.md](docs/unlock.md)に記載しています．  
ランチャーは，Steamのゲームを複製し，複製の接続先を自前のサーバーに変えて起動します．元のゲームとWindowsの設定は変更しません．

## 構成

サーバーはWindowsとLinux，ランチャーとデッキビルダーはWindowsで動作します．

- `src/OpenVerse.Common`: 共通の暗号，通信コーデック，型
- `src/OpenVerse.Api`: HTTP APIサーバー
- `src/OpenVerse.Battle`: Socket.IOバトルサーバー
- `src/OpenVerse.Engine`，`src/OpenVerse.EngineHost`，`src/OpenVerse.UnityShim`: クライアントのバトルエンジンをサーバー上で動かす部分
- `tools/OpenVerse.Launcher`: ランチャー
- `tools/OpenVerse.Decker`: デッキビルダー
- `tools/OpenVerse.Command`: Linuxのサーバーを操作する`openverse`コマンド
- `installer`: Windowsのインストーラーと，Linuxのパッケージ

## 起動

サービスが終了する前にSteam版のゲームを遊び，そのデータが残っているWindowsのPCが必要です．Steamでゲームの言語を切り替えると，このデータは消えます．

1. [Releases](https://github.com/Atamol/OpenVerse/releases)から`OpenVerse-Setup.exe`をダウンロードし，実行してインストールする
2. OpenVerseを起動し，どちらかのボタンを押すとゲームが始まる
   - 「ホストになる」: デッキの編成やCP戦をする場合と，ルームマッチのホストになる場合
   - 「ホストに参加する」: ホストから聞いたアドレスを入力して，ルームマッチに参加する場合

インストールにも起動にも管理者権限は要りません．インストーラーに署名が無いため，Windowsの警告が出た場合は「詳細情報」から「実行」を選んでください．

新しいバージョンが公開されると，OpenVerseの画面に案内が出ます．「更新する」を押すか，新しい`OpenVerse-Setup.exe`を実行すると更新できます．

### ほかの人と対戦する

ホストと参加する人は，どちらも0.5.0以降を使います．VPNでつなぐか，ルーターでTCPの3001番をホストのPCに転送してください．

参加する人に伝えるアドレスは，VPNの場合はゲームの起動後にOpenVerseの画面に出る「アドレス一覧」のもの，転送する場合はルーターのグローバルIPアドレスです．

ホストのPCでは，はじめてゲームを起動したときに出るWindowsのファイアウォールの確認で，許可を選んでください (管理者権限が必要です)．キャンセルした場合は，Windowsのファイアウォールの設定から後で許可できます．

### デッキの保存

デッキは自分のPCの`%LOCALAPPDATA%\OpenVerse`に保存されます．ホストに参加している間に編集したデッキも同じです．ゲームをアンインストールすると，保存したデッキも使えなくなります．

古いバージョン (0.4.0以前) のデッキは，インストーラーの「古いバージョン (0.4.0以前) のデッキを移動する」にチェックを入れると移動できます．インストールした後でも，`OpenVerse-Setup.exe`をもう一度実行すれば移動できます．デッキのあるフォルダは自動で入りますが，移動されないデッキがあれば，`openverse-launcher.exe`のあるフォルダを選んでください．0.3.0から0.4.0でホストになって作ったデッキは，移動しなくても引き継がれます．

### デッキビルダー

スタートメニューかOpenVerseの画面の「OpenVerse Deck Builder」から開きます．クラスや同名カードの枚数に関係なくデッキを編集でき，リーダースキンも選べます．Ctrlキーを押しながらマウスホイールを回すと，カードの大きさが変わります．ゲームの起動中に保存したデッキは，ゲームのデッキ一覧やルームを開き直すと使えます．

デッキ一覧の上の「入賞デッキ」では，過去の大会で入賞したデッキを期間やクラスごとに見られます．コピーすると，自分のデッキとして編集できます．

デッキのコピーや，デッキコードの発行と読み込みもできます．デッキコードは発行したときのホストで遊ぶ間しか使えませんが，一緒に表示されるURLは，どのホストで遊んでいてもデッキビルダーで読み込めます．

### Linuxでホストする

DebianとUbuntuでは，[Releases](https://github.com/Atamol/OpenVerse/releases)にある`openverse_amd64.deb`でサーバーだけを動かせます．サーバーにゲームは不要ですが，ゲームから作ったデータが必要です．先にWindowsで「ホストになる」を押して一度ゲームを起動し，`%LOCALAPPDATA%\OpenVerse`にできた`card_master_full.csv.gz`と`engine`フォルダを，サーバーの1つのフォルダにまとめてコピーしてください．

```sh
sudo apt install ./openverse_amd64.deb
sudo openverse import コピー先のフォルダ
sudo openverse start
```

参加する人には，サーバーのアドレスを伝えます．ファイアウォールがある場合は，TCPの3001番を開けてください．

サーバーの操作には`openverse`コマンドを使います．

| コマンド | 内容 |
| --- | --- |
| `openverse status` | 動いているか，使用中のルームの数，メモリの使用量を表示する |
| `sudo openverse start`，`stop`，`restart` | 起動，停止，再起動する．`start`の後は，マシンを再起動しても自動で起動する |
| `sudo openverse update` | 最新版に更新する．`sudo openverse update ./openverse_amd64.deb`では，指定したファイルをインストールする |
| `openverse config` | 設定の一覧を表示する |
| `sudo openverse config port 3005` | 設定を変えて反映する．値を`default`にすると元に戻る |
| `sudo openverse log -f` | ログを表示し続ける |

使用中のルームがあるときは，対戦が切れる操作の前に確認が出ます．設定の項目は[server-design.md](docs/server-design.md#設定)に記載しています．

自分でビルドする場合は，[server-design.md](docs/server-design.md#配布)にあるファイルを用意して`build-release.ps1`を実行します．

## 法的事項

- 本プロジェクトは非公式であり，Cygamesとは無関係です
- クライアントはユーザーが正規の手段で入手してください
- OpenVerseが配布するのは，当プロジェクトで書いたプログラムとソースコード，通信の仕様，動作に必要な一覧のデータ (大会デッキやアセットの名前など) であり，逆コンパイルしたコードと，カードの画像や音声などのゲームのアセットは含みません

## ライセンス

TBD

同梱しているライブラリのライセンスは，[THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt)に記載しています．
