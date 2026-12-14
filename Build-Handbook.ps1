#Requires -Version 7.0
param([switch]$DocsOnly)
$ErrorActionPreference='Stop'
Push-Location $PSScriptRoot
try {
    $pages = @('Primer','Start','Design','Specification')
    $content = foreach ($page in $pages) {
        $article = (ConvertFrom-Markdown -Path "docs/$page.md").Html
        foreach ($target in $pages) {
            $article = $article.Replace('href="'+$target+'.md"','href="#'+$target+'"')
        }
        "<article id='$page'>$article</article>"
    }
    $template = Get-Content docs/Layout.html.in -Raw -Encoding utf8
    $template.Replace('@@CONTENT@@',($content -join [Environment]::NewLine)) | Set-Content docs/Guide.html -Encoding utf8
    if ($DocsOnly) { return }
    $folder = 'out/SomeIPGateway-Handbook'
    if ((Test-Path $folder) -or (Test-Path "$folder.zip")) { $folder += '-'+(Get-Date -Format 'yyyyMMdd-HHmmss') }
    New-Item -ItemType Directory -Path "$folder/Runtime","$folder/docs" | Out-Null
    Copy-Item docs/Guide.html,samples/FirstRun/* -Destination $folder
    Copy-Item docs/*.md -Destination "$folder/docs"
    dotnet publish src/SomeIP.Server -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -o "$folder/Runtime"
    if ($LASTEXITCODE) {throw 'Publish failed'}
    $stations=Get-Content "$folder/Runtime/stations.json" -Raw | ConvertFrom-Json
    if ($stations.Count -ne 3 -or ($stations | Where-Object { $_.Simulation -ne $true -or $_.PC.Address -ne '127.0.0.1' -or $_.ECU.Address -ne '127.0.0.1' })) { throw 'Only the bundled local simulation is allowed' }
    Copy-Item -LiteralPath 'tests/ApiClient/Program.cs','tests/ApiClient/ApiClient.csproj' -Destination (New-Item -ItemType Directory "$folder/ApiClient").FullName
    Copy-Item 'samples/Import','samples/CustomXml' -Destination $folder -Recurse
    Copy-Item samples/ImportGuide.txt,samples/MappingGuide.txt,samples/API.html -Destination $folder
    Compress-Archive -LiteralPath $folder -DestinationPath "$folder.zip"
    Write-Output "$folder.zip"
} finally {Pop-Location}
