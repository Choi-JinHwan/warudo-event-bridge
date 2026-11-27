# Warudo Event Bridge - PowerShell 예시 (설치 필요 없음, Windows 기본 PowerShell 5.1 이상)
#
# 실행:  powershell -ExecutionPolicy Bypass -File listen.ps1
#        powershell -ExecutionPolicy Bypass -File listen.ps1 -IncludeState
#        powershell -ExecutionPolicy Bypass -File listen.ps1 -LogFile events.jsonl

param(
    [string]$Url = "ws://127.0.0.1:19830/",
    [switch]$IncludeState,
    [string]$LogFile
)

$ws = New-Object System.Net.WebSockets.ClientWebSocket
$ct = [Threading.CancellationToken]::None
$ws.ConnectAsync([Uri]$Url, $ct).Wait()
Write-Host "connected: $Url"

$hello = [Text.Encoding]::UTF8.GetBytes("get_state")
$ws.SendAsync((New-Object ArraySegment[byte] -ArgumentList (,$hello)), 'Text', $true, $ct).Wait()

$buf = New-Object byte[] 1048576
while ($ws.State -eq 'Open') {
    $sb = New-Object Text.StringBuilder
    do {
        $seg = New-Object ArraySegment[byte] -ArgumentList (,$buf)
        $r = $ws.ReceiveAsync($seg, $ct).Result
        [void]$sb.Append([Text.Encoding]::UTF8.GetString($buf, 0, $r.Count))
    } while (-not $r.EndOfMessage)

    $json = $sb.ToString()
    if ($LogFile) { Add-Content -Path $LogFile -Value $json -Encoding UTF8 }

    $msg = $json | ConvertFrom-Json
    if ($msg.type -eq 'state' -and -not $IncludeState) { continue }

    $d = $msg.data
    $summary = switch -Wildcard ($msg.type) {
        'dance_*'           { "$($d.danceName) $($d.currentTime)/$($d.duration)s" }
        'character_changed' { "$($d.name): $($d.previousModelName) -> $($d.modelName)" }
        'environment_changed' { "$($d.previousSourceName) -> $($d.sourceName)" }
        'blueprint_flow'    { "[$($d.blueprint.name)] " + (($d.executedNodes | ForEach-Object { $_.typeTitle }) -join ' -> ') }
        'custom'            { "$($d.name): $($d.data | ConvertTo-Json -Compress)" }
        default             { "$($d.name)" }
    }
    "{0,6} {1,-28} {2}" -f $msg.seq, $msg.type, $summary
}
