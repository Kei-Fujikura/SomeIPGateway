# 01　操作入門 ｜ 模擬 ECU の温度を読む

**ゴール**　自分の PC で、通信開始 → 温度の読出し → 値の送信 → 周期送信の確認 → 停止を一周する。Windows x64 用 Handbook ZIP があれば、車両、外部シミュレーター、Visual Studio は不要。

## 温度を読み出す前に

通信の全体像や温度が 25.3 ℃ になる理由は [00 SOME/IP 入門](Primer.md) で確認できます。

CAN で ID とデータを決める作業に加えて、相手の IP アドレスとポートを決める。サービスは機能のまとまり、メソッドは操作、イベントは相手からの通知。本文のバイト列がペイロード。検査アプリからは設定済みの操作名を指定する。アドレスやバイトの並びはゲートウェイの設定にまとめる。

| この例の言葉 | 意味 |
|---|---|
| ST-01 | 1 台分の接続設定。ECU のサービス ID とは別の名前 |
| ReadTemperature | 温度を問い合わせる操作。サービス 1234、メソッド 0002、メジャー版 1 |
| 00 FD | 応答の 2 バイト。上位バイトから読むと 253。倍率 0.1 を掛けて 25.3 °C |

## 最初の 5 分

1. ZIP を展開し、**01-Start.cmd** を開く。別のゲートウェイとデスクトップ通信ツールは終了しておく。黒い画面に「SELF-TEST」と「5187」が出たらそのまま待つ。GATEWAY と表示された環境ではこの練習を行わない。
2. 同じフォルダーの **02-Try.cmd** を実行する。Windows PowerShell の Client.ps1 がローカルの模擬設定であることを確認してから ST-01 を操作する。他のクライアントは操作しない。
3. 下の出力と照合する。周期の送信回数と末尾の表示は実行時間で変わる。最後が stopped なら次の練習に進める。
4. 終了時はサーバーの画面で Ctrl+C を押す。クライアントだけを閉じても、開始した台の通信は自動停止しない。

~~~text
ST-01 started
ReadTemperature  00FD  25.3 deg C
SetTarget  FD0001
Cycle  template=B02A  sent=2  last=B12A
ST-01 stopped
~~~

SetTarget の 25.3 は 253 に換算し、送信設定に従って下位バイトから FD 00、続く 01 が enabled。模擬 ECU は固定応答なので、目標値を変更しても読出し温度は変わらない。

## Postman で 1 件ずつ実行する

サーバーだけを起動し、FirstRun.postman_collection.json をインポートする。01 の応答で simulation が true、state が stopped であることを確認。02 から順に Send し、05 の後は 1 秒ほど待って 06 の cycles を確認する。最後に必ず 07 を送る。途中で中断した場合も自分で開始した台だけを停止する。

~~~http
POST http://127.0.0.1:5187/api/v1/stations/ST-01/invoke
Content-Type: application/json

{"operation":"ReadTemperature","payloadHex":""}
~~~

開始前にこの要求を送ると 409 not_started が返る。開始後は HTTP 200 に加えて type、returnCode、decodeError、values.temperature を確認する。

## 困ったとき

| 状況 | 最初に確認すること |
|---|---|
| 接続できない | 01 の画面、5187 の重複、localhost へのプロキシ設定 |
| 401 | サーバー起動時に SOMEIP_API_KEY が設定されていれば Postman の X-Api-Key に同じ値を設定する。キーをコレクションへ保存しない |
| 409 station_busy | 他の操作が進行中。完了後に台の状態を再取得する |
| スクリプトが実行できない | 会社の実行ポリシーは変更せず、上記 Postman 手順を使用する |
| 02 が途中で止まった | ST-01 の状態を確認する。停止要求の失敗時には周期送信が継続する場合がある |

## ソースから起動する場合

VS2022 と .NET 8 SDK を用意し、SomeIPGateway 直下で次を実行する。別の端末で samples/FirstRun/Client.ps1 を実行する。配布版の CMD は Runtime 同梱用。

~~~powershell
dotnet run --project src/SomeIP.Server -c Release -- --allowSimulation true --port 5187
~~~

次は ApiClient/Program.cs の ST-03 購読例を読む。ソースツリーでは tests/ApiClient にある。
