# COVESA vSomeIP 接続確認

通常版は C# の通信処理だけで動作する。ここでは別プロセスの C++ アプリを相手にして相互運用を確認する。製品用の vSomeIP バックエンドではない。

## この開発環境での再実行

リポジトリのルートで以下を実行する。

~~~powershell
$env:VSOMEIP_FIXTURE=(Resolve-Path out/deps/fixture/Release).Path
dotnet test tests/ServerTests -c Release --filter FullyQualifiedName~VsomeipEcho
~~~

この環境変数がない場合、通常テストではこの 1 件だけをスキップする。テストは専用の API サーバと C++ 模擬 ECU を自動起動して終了する。API キーは試験中のみ生成する。HTTP から VS-01 を開始し、UDP 127.0.0.1:31504 → 127.0.0.1:32504 で Service 1234 / Instance 0001 / Method 0004 に 11223344CAFE を送り、同じ 6 バイトの応答を照合する。最後のネイティブ出力は fixture/Release/last-run.log にある。SD は無効。試験中は同じポートを使う別のアプリを停止する。

## 別の開発 PC で準備する場合

Windows x64、Visual Studio 2022 の C++ ツール v143、Windows SDK、CMake、Git、.NET 8 SDK、PowerShell 7 を使用する。以下は初回用。Boost のアーカイブは [Boost 公式配布](https://archives.boost.io/release/1.85.0/source/boost_1_85_0.tar.bz2) と [公式チェックサム](https://archives.boost.io/release/1.85.0/source/boost_1_85_0.tar.bz2.json) を使用する。

~~~powershell
New-Item -ItemType Directory -Force out/deps
git clone --depth 1 --branch 3.5.8 https://github.com/COVESA/vsomeip.git out/deps/vsomeip
curl.exe -fsSL -o out/deps/boost.tar.bz2 https://archives.boost.io/release/1.85.0/source/boost_1_85_0.tar.bz2
if ((Get-FileHash out/deps/boost.tar.bz2).Hash -ne '7009FE1FAA1697476BDC7027703A2BADB84E849B7B0BAAD5086B087B971F8617') {throw 'checksum'}
tar.exe -xf out/deps/boost.tar.bz2 -C out/deps --exclude 'boost_1_85_0/libs/wave/test'
./native/Build.ps1
~~~

対象タグのコミットは e89240c7d5d506505326987b6a2f848658230641。Windows の tar が展開できない非 ASCII 名を含む未使用の Wave テストを除外している。必要な Boost コンポーネントは filesystem、thread、system とそれらの依存関係。初回はコンパイルに数分かかる。生成物は out/deps に置き、通常の配布 ZIP には含めない。

