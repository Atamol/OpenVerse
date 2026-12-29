# OpenVerse

[![Discord](https://img.shields.io/badge/Discord-Join-5865F2?logo=discord&logoColor=white)](https://discord.gg/VMjWKegucJ)　![en](https://flagcdn.com/20x15/gb.png) [English](README.en.md)

2026年7月1日にサービスが終了した，Shadowverse (Steam版) の非公式エミュレーションサーバーです．  
自分のPCにサーバーを立て，全カードが使えるデッキ編成，CP戦，ルームマッチができます．

![](https://progress-bar.xyz/82?width=500&title=Progress:)

ルームマッチでは，一部のカードの効果で同期がずれることがあります．パズル，ランクマッチ，ガチャ，課金には対応していません．

## インストールと起動

Steam版のShadowverseがインストール済みで，ゲームデータが残っているWindows PCが必要です．Steamでゲームの言語を変更するとデータが削除されるため，変更しないでください．

1. [Releases](https://github.com/Atamol/OpenVerse/releases)から`OpenVerse-Setup.exe`をダウンロードして実行する
2. Steamにログインした状態でOpenVerseを起動し，「ホストになる」を押す (1人でプレイする場合も同様)

ゲームをコピーして起動するため，元のゲームは変更されません．

## ルームマッチ

ホスト・参加者ともに最新版を利用してください．

1. ホストは「ホストになる」を押し，ゲームが起動したら[アドレス](#ホスティング)を参加者に伝える
2. 参加者は，「ホストのアドレス」欄にアドレスを入力し，「ホストに参加する」を押す
3. ゲーム内のルームマッチで，どちらかがルームを作成し，もう一方がルームIDを入力して入室する

## ホスティング

### Windows

「ホストになる」を押すと，OpenVerseの画面に「アドレス一覧」が表示されます．Windowsファイアウォールの確認画面が表示された場合は，アクセスを許可してください．

| 接続方法 | 参加者に伝えるアドレス |
| --- | --- |
| LAN | 「アドレス一覧」のWi-Fiまたはイーサネットのアドレス |
| VPN (Radmin VPN，Tailscaleなど) | 「アドレス一覧」のVPNのアドレス |
| ポート開放 | グローバルIPアドレス (ルーターで，TCP 3001番ポートをホストのPCに転送する) |

### Linux (Ubuntu 22.04以降，Debian 12以降)

1. Windowsで「ホストになる」を押してゲームを起動し，必要なデータを生成する
2. Linuxにパッケージをインストールする

    ```sh
    wget https://github.com/Atamol/OpenVerse/releases/latest/download/openverse_amd64.deb
    sudo apt install ./openverse_amd64.deb
    mkdir data
    ```

3. WindowsのPowerShellで，生成されたデータをLinuxにコピーする

    ```powershell
    cd $env:LOCALAPPDATA\OpenVerse
    scp -r card_master_full.csv.gz engine ユーザー名@サーバーのアドレス:data
    ```

4. Linuxでデータを取り込み，サーバーを起動する (ファイアウォールが有効な場合は，TCP 3001番ポートを許可する)

    ```sh
    sudo openverse import ./data
    sudo openverse start
    ```

5. 参加者は，Windows版のOpenVerseでサーバーのアドレスを入力し，「ホストに参加する」を押す

更新するには，`sudo openverse update`を実行します．他のコマンドは`openverse help`で確認できます．

### macOS

未対応・未検証です．

## デッキの作成と共有

デッキビルダー (OpenVerse Deck Builder) では，クラスや同名カードの枚数に制限はなく，大会の入賞デッキもコピーできます．ゲームの起動中に保存したデッキは，ゲーム内のデッキ一覧を開き直すと反映されます．

デッキを共有するには，編集画面の「デッキコード」を押し，表示されたURLを送ります．URLを「デッキコードから作成」に貼り付けると，デッキを読み込めます．

ゲーム内のデッキ編成でも，[クラスと枚数の制限を解除できます](docs/unlock.md)．

## ドキュメント

- [計画と進捗](docs/roadmap.md)
- [サーバーの設計とビルド方法](docs/server-design.md)
- [通信仕様](docs/protocol.md)
- [ルームマッチの同期ずれ](docs/desync.md)
- [デッキ編成の制限解除 (アンリミテッド解放)](docs/unlock.md)

## 法的事項

- 非公式のプロジェクトであり，Cygamesとは無関係です
- プレイには正規のクライアントが必要です
- 逆コンパイルコードやゲームのアセット (画像，音声など) は配布していません

## ライセンス

- TBD
- [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt)
