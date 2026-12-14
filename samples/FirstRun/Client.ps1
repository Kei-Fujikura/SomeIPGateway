# Windows PowerShell 5.1 or PowerShell 7. Only for the bundled simulation.
$ErrorActionPreference = 'Stop'
$base = 'http://127.0.0.1:5187/api/v1/stations/ST-01'
$headers = @{}
if ($env:SOMEIP_API_KEY) { $headers['X-Api-Key'] = $env:SOMEIP_API_KEY }
function Send-ExampleRequest([string]$Path, [object]$Data = $null) {
    $request = @{ Uri = "$base/$Path"; Method = 'Post'; Headers = $headers; TimeoutSec = 6; MaximumRedirection = 0 }
    if ($null -ne $Data) {
        $request.ContentType = 'application/json'
        $request.Body = $Data | ConvertTo-Json -Depth 6 -Compress
    }
    Invoke-RestMethod @request
}
function Get-ExampleStatus {
    Invoke-RestMethod -Uri $base -Headers $headers -TimeoutSec 5 -MaximumRedirection 0
}
$initial = Get-ExampleStatus
if ($initial.simulation -ne $true -or $initial.state -ne 'stopped') {
    throw 'Requires the bundled ST-01 simulation, stopped.'
}
$started = $false
try {
    $status = Send-ExampleRequest 'start'
    $started = $true
    Write-Output "ST-01 $($status.state)"
    $read = Send-ExampleRequest 'invoke' @{operation='ReadTemperature'; payloadHex=''}
    if ($read.type -ne 'Response' -or $read.returnCode -ne 0 -or $read.decodeError -or $read.payloadHex -ne '00FD') {
        throw 'Unexpected temperature response.'
    }
    Write-Output "ReadTemperature  $($read.payloadHex)  $($read.values.temperature) deg C"
    $set = Send-ExampleRequest 'invoke' @{operation='SetTarget'; values=@{target=25.3;enabled=$true}}
    if ($set.returnCode -ne 0 -or $set.type -ne 'Response' -or $set.requestHex -ne 'FD0001') { throw 'Unexpected SetTarget result.' }
    Write-Output "SetTarget  $($set.requestHex)"
    $update = Send-ExampleRequest 'cycles/update' @{operation='SampleCommand'; values=@{flags=176;level=42}}
    Start-Sleep -Milliseconds 1200
    $cycle = (Get-ExampleStatus).cycles[0]
    Write-Output "Cycle  template=$($update.templateHex)  sent=$($cycle.sent)  last=$($cycle.lastPayloadHex)"
    if ($cycle.sent -lt 1 -or $cycle.lastPayloadHex -notmatch '^B[0-9A-F]2A$') { throw 'No updated cyclic frame.' }
}
finally {
    if ($started) { $status = Send-ExampleRequest 'stop'; Write-Output "ST-01 $($status.state)" }
}
