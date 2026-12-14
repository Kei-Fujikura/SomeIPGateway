# 03　仕様書 ｜ REST API と通信設定

## 接続とモード

既定の台一覧は `http://127.0.0.1:5187/api/v1/stations`。以下の表はこの URL に対する相対パス。`{id}` は ST-01 などの台名に置換する。JSON は application/json を指定する。本文上限は 262144 バイト。Origin ヘッダーのある要求は拒否される。ブラウザーから直接 API を呼び出す構成は対象外。

| 用途 | 起動条件 | 通信相手 |
|---|---|---|
| 内蔵試験 | --allowSimulation true、全台 Simulation=true | 設定内の模擬応答 |
| 外部ループバック | Simulation=false、ExternalLoopback=true、API キー | 別プロセス |
| 実機 | Simulation=false、ExternalLoopback=false、API キー | 指定された製品 ECU |

設定パスは --stations、待受 IPv4 は --bind、ポートは --port で指定。SOMEIP_API_KEY があると X-Api-Key が必須。ループバック外の待受では HTTPS とキーが必須で、サーバーは SOMEIP_PFX と必要に応じて SOMEIP_PFX_PASSWORD を使用する。実運用のキーは同梱ファイルに記入しない。

## 操作一覧

| メソッド・相対パス | 要求と結果 |
|---|---|
| GET （一覧 URL） | 台の配列。name、simulation、transport、operations、events、groups |
| `GET /{id}` | state、cycles、subscription、latestEvent、sdPort、e2eRejected |
| `POST /{id}/start` | 本文なし。接続を開き、設定済み周期を開始。既存接続があれば状態を返す |
| `POST /{id}/invoke` | operation 必須。Request、NoReturn または PC 側の Notification を送信 |
| `POST /{id}/cycles/update` | operation と values または payloadHex。既存と同じバイト長が必要。revision と templateHex を返す |
| `POST /{id}/subscribe` | SD 設定が必要。任意の ?group=0001 で対象を指定。202 は受付。subscription.active で成立確認 |
| `GET /{id}/events` | 定義済みイベントの最新値配列。serviceId、eventId、version で絞り込み可能 |
| `POST /{id}/unsubscribe` | 購読解除と最新イベントのクリア |
| `POST /{id}/stop` | 周期送信と購読の終了、接続解放 |

## 本文と応答

~~~json
{"operation":"SetTarget","values":{"target":25.3,"enabled":true}}
~~~

values は RequestFields が必要。payloadHex と併用しない。送信値の指定がない invoke は設定の RequestHex を使う。空の本文を明示するなら payloadHex に空文字列を指定する。HEX は 2 桁で 1 バイト、空白可、0x は付けない。未定義の JSON プロパティは使用できない。

~~~json
{"operation":"SampleCommand","values":{"flags":176,"level":42}}
~~~

これは ST-01 の cycles/update 例。周期 500 ms、先頭バイト下位 4 bit は 0～15 の循環カウンター。テンプレート B02A の下位 4 bit は送信時に上書きされる。更新直前のカウンター値で再開する。

| 応答の項目 | 解釈 |
|---|---|
| type、returnCode | 応答の種類と ECU 側のコード。正常な読み取りは Response、0 |
| requestHex、payloadHex | アプリケーションの送受信本文 |
| values、decodeError | 型付き復号値と復号エラー。定義がない場合は生データを確認 |
| clientId、sessionId、elapsedMs | 通信の対応付けと処理時間 |
| sent、responseExpected | 一方向の場合は true、false。相手の処理完了は保証しない |

## HTTP 異常時の処置

| 状態 | 代表例 | 処置 |
|---|---|---|
| 400 | invalid_hex、invalid_payload、length_mismatch | 型、倍率、桁数、更新対象の長さを確認 |
| 401 / 403 | キー不一致、Host や Origin の制限 | 接続先とクライアントのヘッダーを確認 |
| 404 | unknown_station、unknown_operation、unknown_group | 一覧から実際の登録名を取得 |
| 409 | not_started、station_busy、unsubscribe_first | 状態取得、競合解消、必要に応じ購読解除 |
| 502 / 504 | transport_error、timeout_or_cancelled | 接続・処理済みの可能性を確認。必要に応じて停止後に再接続 |

## 設定ファイルの読み方

Runtime/stations.json は台の配列。Name は台名、PC と ECU の Address と Port は製品通信の両端、Client はクライアント番号。ServiceId と MethodId は 16 進文字列。Additional は同じ端点の追加操作。RequestFields と ResponseFields はバイト配置順。周期は Cyclic、探索と購読は Discovery、タイムアウトは TimeoutMs で指定する。変更は再起動時に反映する。

同梱設定は ST-01 が UDP・周期、ST-02 が TCP、ST-03 が UDP・SD 購読の例。PC 側の固定応答や設定済みの通知送信を扱う。SOME/IP-TP、TCP での SD、任意のイベント提供側購読管理、全 AUTOSAR 定義の自動変換は対象外。Import、CustomXml は取込用の架空データ。変換ツールは別途 SomeIP.Import を使用する。

## Excel による直接設定

PC からの Request / NoReturn は、通信モニターの「設定を開く…」とサーバーの --stations に同じ .xlsx を指定できる。読み込み時に全シートと参照を検証する。変更後は GUI で開き直すかサーバーを再起動する。台の追加・変更は全台を停止して行う。JSON エディターでは Excel を編集しない。

- 「接続先」には台名、モード、通信方式、両端の IPv4 とポート、Client ID、待ち時間を記入。
- 「通信操作」には台名、操作名、Service ID、Method ID、版、種別、要求 HEX、模擬応答 HEX、メモを記入。NoReturn 専用、通知購読専用も可。通知だけの場合、通信操作は見出しまで残す。模擬以外では模擬応答を空にする。
- 「データ項目」は台名と操作名と方向でまとめ、K 列「並び順」の昇順で固定長の本文を作る。複数項目なら各行に 1～65535 の重複しない整数が必要。旧 10 列形式は行順。整数・浮動小数・Bool・Bytes・Utf8 に対応。空欄の倍率は 1、加算値は 0。ID は 0x0010 などの 16 進 4 桁の文字列。本文も文字列で入力する。

ひな形の例は BENCH-A の ReadVoltage が 12.50 V、SetTarget の target=20.5 と enabled=true が CD0001。PC 側サービス提供、E2E、複合型は JSON を利用する。単発送信の一時操作は GUI 内だけで、REST から任意 ID は指定できない。

### 任意の 2 シート（Periodic.xlsx）

- 周期送信は台名・操作名・周期 ms を指定する。操作の要求 HEX をテンプレートにして start 時に自動開始し、stop で終了する。カウンタのバイト位置は 0 起点、ビット位置は LSB が 0。1 バイト内で幅・初期値・最大値を任意指定できる。cycles/update は実行中の本文を更新し、原本は変更しない。
- 通知購読は台名・通知名・Event ID・Group ID・Instance ID を指定する。F 列は模擬用 HEX、G 列は応答の型を使い回す操作名。G 列が空なら「データ項目」に通知名と方向「通知」で独自の形式を指定できる。両方なければ HEX 表示。K 列 Service ID と L 列の版を台ごとに 1 行以上明示する。旧 10 列形式は操作のサービスと版が 1 組のみの場合に限り推定する。UDP で 1 台 1 インスタンス、複数グループに対応。マイナー版 0、TTL 6 秒。模擬以外は H 列に SD マルチキャスト IPv4 が必要。I 列の SD ポートは既定 30490、J 列の模擬 SD ポートは既定 30491。
- subscribe で購読を開始し、unsubscribe で通知受信を終了する。周期送信は継続するため、終了時に stop を呼ぶ。変更の反映にはファイルの再読込が必要。

### 通信せずに設定を検証する

配布フォルダーで次を実行するとファイルごとの読込結果を表示する。成功は終了コード 0、1 件以上のエラーは 1、引数なしは 2。サーバー起動や通信開始は行わない。

~~~powershell
.\Server\SomeIPGateway.exe --validate .\Communication.xlsx .\Periodic.xlsx .\ListenOnly.xlsx
~~~
