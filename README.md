# SomeIPGateway

[SomeIPGateway.sln](SomeIPGateway.sln) を Visual Studio 2022 で開きます。REST ゲートウェイの実行ファイルは SomeIPGateway.exe、通信モニターは SomeIPGateway.Desktop.exe です。既存の Excel・JSON と API の接続先はそのまま使えます。

ホストの製品検査アプリから REST API で受け取った通信要求を製品 ECU の SOME/IP に変換し、結果をホストへ返す。検査手順、合否、履歴、DB はホストの担当。製品の状態遷移は ECU の担当。

~~~text
検査アプリ / Postman / HostSample → REST → SomeIP.Server → SOME/IP → 製品 ECU
                                                              └→ 開発時のみ外部シミュレーター
~~~

このリポジトリは Git の SHA-256 形式です。対応していない Git クライアントでは GitHub の「Code」→「Download ZIP」から取得できます。.NET 8 SDK 向けに Directory.Build.props でビルド時の Git 情報取得を無効化しています。

## デスクトップ版で温度を読む

Visual Studio 2022 で SomeIP.Desktop を起動するか、`dotnet run --project src/SomeIP.Desktop -c Release` を実行します。REST サーバーとは別に、画面から直接通信します。同じ台を使うサーバーは先に停止してください。

同梱の ST-01「模擬 ECU / UDP」で「通信開始」→「要求を送る」を押すと 25.3 °C（00FD）を確認できます。最後に「通信停止」を押します。ST-03 は「通知の受信」→「探索・購読」で温度通知を試せます。[デスクトップ版の手順](src/SomeIP.Desktop/Guide.html) を参照してください。

「通信ログ」の TX / RX 行を選択すると、ヘッダーと本文の解説が開きます。「末尾を追う」で一覧に戻ります。ST-03 の「通知の受信」では、購読中に受け取ったサービス提供情報を確認できます。追加の設定は不要です。

## 製品ごとに Excel で通信を定義する

[Excel ひな形](samples/Communication.xlsx) をコピーし、[デスクトップ版手順書](src/SomeIP.Desktop/Guide.html#excel) の順に試します。全台停止後に「設定を開く…」から xlsx を選ぶと、BENCH-A で電圧を読めます。「単発送信の準備…」の操作は一時的でファイルには反映されません。

同じ模擬ブックをサーバーで利用するには、デスクトップの通信を止めてから次を実行し、[Postman 例](samples/ExcelDemo.postman_collection.json) を順番に送ります。

~~~powershell
dotnet run --project src/SomeIP.Server -c Release -- --allowSimulation true --stations "$PWD\samples\Communication.xlsx" --port 5187
~~~

デスクトップ・サーバー・説明書・サンプルの Windows x64 版は PowerShell 7 で `./Publish-Workbook.ps1` を実行すると作成できます。

### 周期送信・通知を使う場合

[拡張例](samples/Periodic.xlsx) は「周期送信」と「通知購読」を追加した模擬用ブックです。不要なシートは個別に削除できます。BENCH-A で通信を開始すると 500 ms 周期で送信します。通知は「探索・購読」で開始します。終了時には通信停止を押してください。[操作手順](src/SomeIP.Desktop/Guide.html#periodic) と [Postman 例](samples/Periodic.postman_collection.json) もあります。

[通知専用の例](samples/ListenOnly.xlsx) は送信メソッドを持たず、通知の型を独立して定義します。通知購読 K・L 列でサービスと版、データ項目 K 列で並び順を明示します。[旧形式の扱いと検証方法](src/SomeIP.Desktop/Guide.html#validate) を参照してください。

配布 ZIP では Check.cmd にブックをドラッグすると、通信せずに内容を検証できます。開発時は `dotnet run --project src/SomeIP.Server --no-launch-profile -- --validate "$PWD/samples/Periodic.xlsx"` を使えます。

## 初めて使う方へ

[オフラインガイド](docs/Guide.html) をブラウザーで開く。動作確認の前に [SOME/IP 入門](docs/Primer.md) で開発の背景と電文の読み方を確認する。続いて [操作入門](docs/Start.md)、[設計書](docs/Design.md)、[仕様書](docs/Specification.md)。[初回通信用サンプル](samples/FirstRun/) は PowerShell クライアントと Postman コレクションを含む。サンプルの CMD は実行ファイルを同梱した Handbook ZIP 用。

配布用 ZIP を作る場合は、このフォルダーで .NET 8 SDK と PowerShell 7 を使い `./Build-Handbook.ps1` を実行する。HTML だけを更新する場合は `./Build-Handbook.ps1 -DocsOnly`。ZIP は out に生成される。展開後は Guide.html を参照する。

## 分離したプロジェクト

- **SomeIPGateway.sln** が本体。ゲートウェイは src/SomeIP.Server と src/SomeIP.Core。設定エディター、XML 取り込み、デスクトップ通信ツールは補助アプリ。tests/HostSample は REST だけを使うホスト例。検査の自動化は含まない。
- このフォルダーが開発・配布の単位。ビルドと通常のテストはこのフォルダーだけで実施できる。別プロセスの模擬 ECU との通信は任意。
- [分離構成の確認手順](samples/Gateway/Start.txt) の通り、シミュレーターを起動してからゲートウェイ配布版の Start-Loopback.cmd を開く。既存の体験版 01 / 02 はポートが重なるので同時起動しない。

## 実機向け起動

社内の手順で SOMEIP_API_KEY を設定してから、Simulation=false、ExternalLoopback=false の設定ファイルを明示する。外部シミュレーター接続では Simulation=false、ExternalLoopback=true を使う。起動直後は停止状態で、ホストが start を要求すると周期送信も始まる。

~~~powershell
dotnet run --project src/SomeIP.Server -c Release -- --stations "D:\Product\stations.json" --port 5187
~~~

## Visual Studio 2022 / .NET 8

[ビルドと配布の手順](NET8.txt) を参照。SomeIPGateway.sln または SomeIPGateway.Apps.slnf を開く。SomeIP.Server をスタートアップにして起動引数を指定する。テスト用の固定応答を使う場合だけ --allowSimulation true を指定する。製品向け設定との混在は拒否される。検証環境は VS 2022 Community 17.14 と .NET 8 SDK。Microsoft の [.NET 8 サポート期間](https://dotnet.microsoft.com/ja-jp/platform/support/policy/dotnet-core) は 2026 年 11 月 10 日に終了した。

## 通信設定を編集する

[通信設定エディターの使い方](src/SomeIP.Editor/Guide.html) を参照。SomeIP.Editor.exe または dotnet run --project src/SomeIP.Editor で起動する。Sample.json と XML 取り込み結果を含む stations.json を編集できる。サーバーへの反映は再起動時。変更前のバックアップと元データは製品ごとに社内で管理する。

## XML / ARXML を手元で確認する

[取り込みツールの使い方](samples/ImportGuide.txt) ・ [架空の定義](samples/Import/)

Windows では dotnet run --project src/SomeIP.Import で起動。複数の定義を選び、対応する SOME/IP Deployment から模擬用 stations.json を生成する。独自 XML は [マッピング設定と操作手順](samples/MappingGuide.txt) を参照。 [サンプルと Postman](samples/CustomXml/) で型付きの模擬通信を確認できる。実機の設定と既存のサーバー設定は変更しない。

## 模擬通信を開始する

1. 配布フォルダーの Server/SomeIPGateway.exe --allowSimulation true を実行する。開発環境なら dotnet run --project src/SomeIP.Server -- --allowSimulation true を使う。起動直後には製品側の通信を開始しない。
2. [Postman コレクション](samples/SomeIP.postman_collection.json) を読み込み、01 から順に送信する。クライアントの自動実行例は dotnet run --project tests/ApiClient 。自動実行前に全台を停止しておく。
3. [オフライン API 説明書](samples/API.html) の手順で周期カウンタ、イベント購読、停止を試す。

[設計書](SomeIP-Design.md) ・ [サーバ設定](src/SomeIP.Server/stations.json) ・ [WPF 通信入門](src/SomeIP.Desktop/Guide.html)

## 06 の追加機能

- Postman 28～32 で構造体の配列、可変長 UTF-8、空配列、E2E Profile 4 を試せる。既定のデモは PC 内で完結する。
- マルチキャストによる SD 広告受信、固定グループの通知受信、PC 側の周期広告、NIC 指定はオプション。設定方法と制約は [API 説明書](samples/API.html#network) を参照。
- [COVESA vSomeIP との接続試験](native/README.md) は任意の開発者用試験。配布サーバ本体は C# で動作する。

## 基本の試し方

- Postman の 15～19 で型付き JSON と周期の更新、20～27 で温度と電圧の複数グループ購読を試せる。
- POST /api/v1/stations/ST-01/invoke に {"operation":"SetTarget","values":{"target":25.3,"enabled":true}} を送ると requestHex は FD0001。周期の変更は POST /api/v1/stations/ST-01/cycles/update。
- GET /api/v1/stations/ST-03/events で定義済みのイベントごとの最新値を確認する。引数なしの subscribe は全グループ、?group=0002 は電圧のみ。
- サーバはコンソールで実行する。Windows サービスとしての登録やインストールは不要。

## ソースからの確認

~~~powershell
dotnet build SomeIPGateway.sln -c Release
dotnet test SomeIPGateway.sln -c Release
dotnet run --project tests/EditorSmoke -c Release
dotnet run --project tests/UiSmoke -c Release
dotnet run --project src/SomeIP.Server -c Release -- --allowSimulation true
# サーバを起動したまま別のターミナルで実行
dotnet run --project tests/ApiClient -c Release
~~~

同梱の模擬台は ST-01 が UDP と周期送信、ST-02 が TCP、ST-03 が UDP と SD。自動テスト、WPF、サーバは同じポートを使うため順番に動かす。サーバの既定設定と WPF の既定設定は別ファイル。WPF は既定で周期なし。外部設定を使う場合は社内の保護した場所に置き、--stations でファイルを指定する。

## 配布と分離試験

- ./Publish-Gateway.ps1 はゲートウェイ、ホスト例、外部接続用の架空設定をまとめる。ECU シミュレーターを含めない。
- ./Publish-Net8.ps1 はゲートウェイと開発補助ツール一式を生成する。Server フォルダーは従来の固定応答テスト用。
- 連携確認には未変更の Level.xlsx を読み込んだシミュレーターと、停止状態の外部接続用 DEMO ゲートウェイを起動する。テスト用キーを環境変数 SOMEIP_API_KEY に設定してから ./integration/Test-Loopback.ps1 を実行する。実機、別 PC、VLAN は自動試験の対象外。
