### ![en](https://flagcdn.com/20x15/gb.png) [English Here](en/roadmap.md)

# OpenVerseの計画と進捗

現在はPhase 4 (ルームマッチ) です．2つのクライアント間で対戦できますが，一部の同期ずれが残っています．

## Phase 0: クライアント解析 (完了)

![](https://progress-bar.xyz/100?width=500&title=Progress:)

- [x] Assembly-CSharpの逆コンパイル
- [x] サーバー構成とドメインの特定
- [x] 暗号と通信フォーマットの解析
- [x] 認証とエンドポイントの解析
- [x] Socket.IOのフレーミングの解析

仕様は[protocol.md](protocol.md)に記載しています．

## Phase 1: 通信の土台 (完了)

![](https://progress-bar.xyz/100?width=500&title=Progress:)

- [x] プロジェクトの作成
- [x] 暗号と通信コーデックの実装
- [x] クライアントの接続先の変更
- [x] タイトル画面の通過

## Phase 2: カードマスターと画面の表示 (完了)

![](https://progress-bar.xyz/100?width=500&title=Progress:)

- [x] ホーム画面の表示
- [x] カードマスターの配信 (全カード解放)
- [x] ボイスの再生
- [x] 全スリーブ・特別イラストの解放

## Phase 3: デッキ編成 (完了)

![](https://progress-bar.xyz/100?width=500&title=Progress:)

- [x] 全フォーマットへの対応
- [x] スターターデッキ
- [x] 大会上位デッキ紹介
- [x] デッキ編成
- [x] デッキコードの発行と読み込み

## Phase 3.5: ソリティアコンテンツ (完了)

![](https://progress-bar.xyz/100?width=500&title=Progress:)

- [x] CP対戦

## Phase 4: ルームマッチ (PvP)

![](https://progress-bar.xyz/70?width=500&title=Progress:)

- [x] ルームの通信手順の解析
- [x] ルームの作成と参加
- [x] バトルサーバーへの接続
- [x] Socket.IOのフレーミングの実装
- [x] 対戦メッセージの解析
- [x] 2つのクライアント間の対戦の中継
- [x] バトルエンジンのサーバー上での実行
- [x] バトルエンジンによる値の補完 (コスト，条件への回答)
- [ ] 残る同期ずれの解消 ([制限事項](desync.md#制限事項))

## Phase 5: 配布と運用

![](https://progress-bar.xyz/40?width=500&title=Progress:)

- [x] ランチャーとインストーラー
- [x] デッキビルダー
- [x] Linuxのサーバーのパッケージ
- [x] 接続手順の文書
- [ ] インストールから対戦までの一連の動作確認
