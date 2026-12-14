param([string]$Destination)
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $dist = if ($Destination) { $Destination } else { 'out/SomeIPGateway-01' }
    if (Test-Path -LiteralPath $dist) { $dist += '-' + (Get-Date -Format 'yyyyMMdd-HHmmss') }
    $cfg = Get-Content -LiteralPath 'samples/Gateway/loopback.json' -Raw | ConvertFrom-Json
    if ($cfg.Count -ne 1 -or $cfg[0].ExternalLoopback -ne $true -or $cfg[0].Simulation -ne $false -or
        $cfg[0].PC.Address -ne '127.0.0.1' -or $cfg[0].ECU.Address -ne '127.0.0.1') { throw 'Invalid loopback sample' }
    $build = Join-Path 'out' ('publish-' + [guid]::NewGuid().ToString('N'))
    foreach ($item in @('src/SomeIP.Server','tests/HostSample')) {
        dotnet publish $item -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -o $build
        if ($LASTEXITCODE) { throw "Publish failed for $item" }
    }
    New-Item -ItemType Directory -Path $dist -Force | Out-Null
    Copy-Item -LiteralPath "$build/SomeIPGateway.exe","$build/HostSample.exe",'samples/Gateway/Start-Loopback.cmd','samples/Gateway/loopback.json','samples/Gateway/Demo.postman_collection.json','samples/Gateway/Start.txt','samples/API.html' -Destination $dist
    if (!$Destination) { Compress-Archive -LiteralPath $dist -DestinationPath "$dist.zip" }
    Write-Output $dist
}
finally { Pop-Location }
