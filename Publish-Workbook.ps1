#Requires -Version 7.0
$ErrorActionPreference="Stop"
Push-Location $PSScriptRoot
try {
    $folder="out/SomeIPGateway-win-x64"
    if((Test-Path $folder) -or (Test-Path "$folder.zip")) { $folder+="-"+(Get-Date -Format yyyyMMdd-HHmmss) }
    foreach($app in "Desktop","Server"){
        $project="src/SomeIP.$app"
        $stations=Get-Content "$project/stations.json" -Raw | ConvertFrom-Json
        if(!$stations -or ($stations | Where-Object { $_.Simulation -ne $true -or $_.PC.Address -ne "127.0.0.1" -or $_.ECU.Address -ne "127.0.0.1" })) {throw "Only local defaults allowed"}
        $dest=if($app -eq "Server"){"$folder/Server"}else{$folder}
        dotnet publish $project -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -o $dest
        if($LASTEXITCODE){throw "$app publish failed"}
    }
    @('@echo off','setlocal DisableDelayedExpansion','if not "%~1"=="" goto files','"%~dp0Server\SomeIPGateway.exe" --validate "%~dp0Communication.xlsx" "%~dp0Periodic.xlsx" "%~dp0ListenOnly.xlsx"','goto done',':files','"%~dp0Server\SomeIPGateway.exe" --validate %*',':done','set "result=%errorlevel%"','pause','exit /b %result%') | Set-Content "$folder/Check.cmd" -Encoding ascii
    & "$folder/Server/SomeIPGateway.exe" --validate "$folder/Communication.xlsx" "$folder/Periodic.xlsx" "$folder/ListenOnly.xlsx"
    if($LASTEXITCODE){throw "Workbook validation failed"}
    Copy-Item docs/Guide.html "$folder/SOME-IP.html"
    Copy-Item samples/ExcelDemo.postman_collection.json,samples/Periodic.postman_collection.json $folder
    @("1. ZIP をすべて展開し、SomeIPGateway.Desktop.exe を起動します。","2. 設定を開く → Communication.xlsx → BENCH-A の模擬 ECU を確認 → 通信開始 → 要求を送る。","3. 12.50 V が出たら通信停止。Guide.html に設定方法と REST の確認手順があります。","4. 周期送信と通知を試すときだけ Periodic.xlsx を開きます。通信開始と同時に周期送信を開始します。","5. Server は REST 用です。GUI と同じ検査台の同時使用は避けてください。","6. 通知だけ受信する場合は ListenOnly.xlsx を使います。","7. Check.cmd に設定ファイルをドラッグすると通信せずに検証できます。","SOME-IP.html は通信の入門書と REST 仕様書です。") | Set-Content "$folder/はじめに.txt" -Encoding utf8BOM
    [IO.Compression.ZipFile]::CreateFromDirectory((Resolve-Path $folder).Path,"$PWD/$folder.zip",[IO.Compression.CompressionLevel]::Fastest,$true)
    Write-Output "$folder.zip"
} finally {Pop-Location}
