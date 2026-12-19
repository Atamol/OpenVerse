![](https://progress-bar.xyz/82?width=100&title=Progress:)

### [![Discord](https://img.shields.io/badge/Discord-Join-5865F2?logo=discord&logoColor=white)](https://discord.gg/VMjWKegucJ)

### ![en](https://flagcdn.com/20x15/gb.png) [English Here](README.en.md)

# OpenVerse

2026年7月1日 (水) 11:00にサービスが終了した，Shadowverse (Steam版) のエミュレーションサーバープロジェクト．  
サービスが終了した後もデッキ編成，CPとの対戦，ルームマッチのプレイを可能にします．

## 機能

ユーザーが自前でサーバーを立てることで，以下を実現します:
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

現在はルームマッチの実装がほぼ完了し対戦が行える状態ですが，一部効果でバグが確認されており，現在はその同期部分について修正・開発中です．フェーズごとの進捗は[roadmap](docs/roadmap.md)から確認できます．

![](https://progress-bar.xyz/82?width=500&title=Progress:)

- [x] プロジェクトの設計
- [x] クライアントの解析 (暗号，通信フォーマット，エンドポイント)
- [x] ホームなどのUI
- [x] 全カード，ボイス，スリーブの解放
- [x] デッキ編成
- [x] 対CP
- [x] ルームマッチ

## 仕組み

Steamクライアントで行われていた，HTTPおよびSocket.IOでサーバーと通信する仕組みを，OpenVerseで代行します:
- APIサーバー (HTTP): ログイン，カードマスター，デッキ情報，ルームマッチ
- バトルサーバー (Socket.IO): オンライン対戦
- CDN (APIサーバーの`/dl/`): ゲームアセット

APIのリクエストとレスポンスは，JSONをMessagePackで包み，AESで暗号化します．通信の仕様は[protocol.md](docs/protocol.md)，サーバーの構成は[server-design.md](docs/server-design.md)，対戦の同期は[desync.md](docs/desync.md)，アンリミテッド解放は[unlock.md](docs/unlock.md)に記載しています．  
クライアントを自前のサーバーに向けるには，hostsでホストを書き換え，自己署名のローカル証明書を使います (どちらもランチャーが行います)．

## 構成

Windows，Linuxで動作します．

- `src/OpenVerse.Common`: 共通の暗号，通信コーデック，型
- `src/OpenVerse.Api`: HTTP APIサーバー
- `src/OpenVerse.Battle`: Socket.IOバトルサーバー
- `src/OpenVerse.Engine`，`src/OpenVerse.EngineHost`，`src/OpenVerse.UnityShim`: クライアントのバトルエンジンをサーバー上で動かす部分

## 起動

Steam版クライアントを持っていること (サービス終了前にプレイしたことがあり，card_masterが手元にあること) が前提で，Windows向けです．

1. [Releases](https://github.com/Atamol/OpenVerse/releases)から`OpenVerse.zip`をダウンロードし，展開する
2. `openverse-setup.exe`を実行し，OpenVerseに接続する前にセットアップを行う (初回に行い，ホストは更新したときにもう一度行う)
3. `openverse-launcher.exe`を実行し，管理者権限を許可してサーバーを立ち上げる (毎回)
4. シャドバが自動で起動する (ゲームを閉じるとhostsは元に戻る)

ゲームデータは同梱していないため，2で各自のクライアントから用意する仕組みです．自分でビルドする場合は，[server-design.md](docs/server-design.md#配布)にあるファイルを用意して`build-release.ps1`を実行すると，`release/`に一式を出力できます．

## 法的事項

- 本プロジェクトは非公式であり，Cygamesとは無関係です
- クライアントはユーザーが正規の手段で入手してください
- OpenVerseは，当プロジェクトで用意したサーバーのソースコードと，観測した通信から取ったプロトコルメモだけを配布します．逆コンパイルコードやゲームのアセットは含みません

## ライセンス

TBD
