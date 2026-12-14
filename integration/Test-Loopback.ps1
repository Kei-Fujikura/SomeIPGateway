$ErrorActionPreference = 'Stop'
if (!$env:SOMEIP_API_KEY) { throw 'Set the local example API key first.' }
$url = 'http://127.0.0.1:5189/api/v1/stations/DEMO'
$headers = @{ 'X-Api-Key' = $env:SOMEIP_API_KEY }
function Invoke-LevelRequest([int]$Value, [int]$Expected, [int]$Code = 0) {
    $body = if ($Value -lt 0) { @{operation='ReadLevel'} } else { @{operation='SetLevel';values=@{level=$Value}} }
    $reply = Invoke-RestMethod "$url/invoke" -Headers $headers -Method Post -ContentType 'application/json' -Body ($body | ConvertTo-Json)
    if ($reply.returnCode -ne $Code -or ($Code -eq 0 -and $reply.values.level -ne $Expected)) { throw 'Unexpected response' }
    $reply | Select-Object operation,returnCode,payloadHex
}
$state = Invoke-RestMethod $url -Headers $headers
if ($state.simulation -ne $false -or $state.state -ne 'stopped') { throw 'Expected a stopped external DEMO profile.' }
try {
    Invoke-RestMethod "$url/start" -Headers $headers -Method Post | Out-Null
    Invoke-LevelRequest -1 20
    Invoke-LevelRequest 75 75
    Invoke-LevelRequest -1 75
    Invoke-LevelRequest 90 90
    Invoke-LevelRequest 75 90 1
    Invoke-LevelRequest -1 90
    Invoke-LevelRequest 0 0
    Start-Sleep -Milliseconds 700
    $status = Invoke-RestMethod $url -Headers $headers
    if ($status.cycles[0].sent -lt 1) { throw 'Missing heartbeat' }
    Write-Output 'External ECU test OK'
}
finally { Invoke-RestMethod "$url/stop" -Headers $headers -Method Post | Out-Null }
