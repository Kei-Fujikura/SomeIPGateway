$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $stations = Get-Content -LiteralPath 'src/SomeIP.Server/stations.json' -Raw | ConvertFrom-Json
    if ($stations.Count -ne 3 -or ($stations | Where-Object { $_.Simulation -ne $true })) {
        throw 'Publish only the simulation profiles.'
    }
    $stage = Join-Path $PSScriptRoot ('out/build-' + [guid]::NewGuid().ToString('N'))
    foreach ($entry in @(
        @{ Source='src/SomeIP.Server'; Target='Server' }
        @{ Source='tests/ApiClient'; Target='Client' }
    )) {
        dotnet publish $entry.Source -c Release --no-restore -o (Join-Path $stage $entry.Target)
        if ($LASTEXITCODE) { throw 'Publish failed' }
    }
    Copy-Item -LiteralPath 'samples/API.html','src/SomeIP.Desktop/Guide.html','samples/SomeIP.postman_collection.json' -Destination $stage
    Compress-Archive -Path (Join-Path $stage '*') -DestinationPath 'out/SomeIPGateway-Server-06.zip' -Force
    $dest=Join-Path $PSScriptRoot 'out/SomeIPGateway-Server-06'
    if (Test-Path -LiteralPath $dest) {
        if ((Get-FileHash "$dest/Server/stations.json").Hash -ne (Get-FileHash "$stage/Server/stations.json").Hash) {
            Write-Warning "Preserved existing configuration. New files are in $stage"
            return
        }
        Copy-Item -Path (Join-Path $stage '*') -Destination $dest -Recurse -Force
    } else {
        Rename-Item -LiteralPath $stage -NewName 'SomeIPGateway-Server-06'
    }
    Write-Output $dest
}
finally { Pop-Location }
