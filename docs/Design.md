# 02　設計書 ｜ 台ごとに通信を管理する

## 責務と境界

検査ホストが手順・再実行可否・合否・履歴を所有する。SomeIPGateway は設定にある通信を実行し、結果を返す。複数の REST クライアントから同じ台が見えるため、台を使用する担当はホスト側で調停する。

~~~text
検査ホスト / Postman
    │ HTTP JSON
    ▼
SomeIP.Server ── 設定読込・認証・台の検索
    └─ Lane [ST-01] ── 1 台単位の排他、接続、最新通知
        └─ Connection ── PC 側 Peer ⇄ UDP / TCP ⇄ ECU
             ├─ 周期送信・カウンター
             └─ UDP のサービス探索・購読
~~~

| 実装 | 役割と変更時の確認先 |
|---|---|
| src/SomeIP.Server/Program.cs | Kestrel、入力 JSON、HTTP 結果、台ごとの状態と操作 |
| src/SomeIP.Core/Station.cs、StationDocument.cs | アドレス、操作、型、周期、SD、重複・範囲の検証 |
| Connection.cs、Peer.cs、Wire.cs、Packet.cs | 接続の寿命、送受信、要求と応答の照合、バイト列 |
| PayloadCodec.cs、CompositeCodec.cs、Protection.cs | 倍率、エンディアン、構造体・配列、設定対象の E2E P04 |
| Cyclic.cs、SdPort.cs、Subscription.cs | 周期送信と購読の更新・終了 |
| SomeIP.Editor、SomeIP.Import、SomeIP.Desktop | 設定編集、XML 取込、直接通信の開発用ツール。サーバー起動に不要 |

## 一回の読出し

1. サーバーは起動時に stations.json を読み、設定を検証して台別の Lane を用意する。この時点で製品との通信は停止中。
2. start が Connection を開く。内蔵試験では PC 側と模擬 ECU 側をローカルに用意する。外部接続で応答がなくても内蔵試験には切り替わらない。
3. invoke は名前から送信可能な操作を引き、values または HEX をバイト列に変換する。HTTP 要求から宛先 IP やメソッド ID を自由に変更できない。
4. Request は Client、Session、Service、Method、版と応答種別を対応付ける。応答待ちはピアごとに 1 件。一方向送信では ECU の応答を待たない。
5. 正常な Response を設定に従って復号する。ホストには生の本文も返す。stop は周期・購読を終了し、接続を解放する。

## 同時実行と障害

- 台別の排他は待ち行列を作らず、競合時は 409 を返す。別の台は独立して操作できる。同じ台の stop も競合し得る。
- 周期送信は HTTP の寿命から独立する。テンプレート更新時は次回以降の送信で新しい値を使い、タイマーとカウンターを維持する。
- 最新通知は台全体と定義済みイベント単位で保持する。連続した通知は上書きされる。取りこぼしを許容できない要件ではホストの取得方式を再検討する。
- タイムアウト直前に相手で処理済みの場合がある。書込みを無条件に再送せず、読出しで結果を確認できる仕様を使う。disconnected からの復旧は stop → start。
- 実機の VLAN・NIC・相手側設定は別途確定する。内蔵試験が証明するのは設定に基づくローカル通信である。

## 開発時の検証

SomeIPGateway.sln を VS2022 で開く。ソース直下で dotnet test SomeIPGateway.sln -c Release を実行する。tests/SomeIP.Tests が通信と設定、tests/ServerTests が HTTP 境界を扱う。任意の vSomeIP 相互接続試験には native/README.md の C++ 環境と VSOMEIP_FIXTURE が必要。Handbook は内蔵試験用サーバーとクライアント例を収録する。
