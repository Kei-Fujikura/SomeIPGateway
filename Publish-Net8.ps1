$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    foreach ($path in @('src/SomeIP.Server/stations.json','src/SomeIP.Desktop/stations.json')) {
        $stations = Get-Content -LiteralPath $path -Raw -Encoding UTF8 | ConvertFrom-Json
        if (!$stations -or ($stations | Where-Object { $_.Simulation -ne $true })) {
            throw "Only simulation profiles may be packaged in $path"
        }
    }
    $dist = Join-Path $PSScriptRoot 'out/SomeIPGateway-NET8'
    if (Test-Path -LiteralPath $dist) {
        $dist += '-' + (Get-Date -Format 'yyyyMMdd-HHmmss')
    }
    New-Item -ItemType Directory -Path $dist | Out-Null
    foreach ($app in @('Server','Desktop','Import','Editor','Client')) {
        $project = if ($app -eq 'Client') { 'tests/ApiClient' } else { "src/SomeIP.$app" }
        $target = Join-Path $dist $app
        dotnet publish $project -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -o $target
        if ($LASTEXITCODE) { throw "Publish failed for $app" }
    }
    & ./Publish-Gateway.ps1 -Destination "$dist/Gateway"
    Copy-Item -LiteralPath 'samples/Import' -Destination "$dist/Import/Sample" -Recurse
    Copy-Item -LiteralPath 'samples/CustomXml' -Destination "$dist/Import/CustomXml" -Recurse
    Copy-Item -LiteralPath 'samples/ImportGuide.txt','samples/MappingGuide.txt' -Destination "$dist/Import"
    Copy-Item -LiteralPath 'samples/API.html','samples/SomeIP.postman_collection.json','NET8.txt' -Destination $dist
    Compress-Archive -LiteralPath "$dist/Editor" -DestinationPath "$dist-Editor.zip"
    Compress-Archive -LiteralPath $dist -DestinationPath "$dist.zip"
    Write-Output $dist
}
finally { Pop-Location }



