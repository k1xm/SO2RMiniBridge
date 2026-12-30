# Bench only; disconnect radio key and PTT cables before running.
param([int]$OtrspPort = 17701, [int]$WinkeyPort = 17702)
$ErrorActionPreference = 'Stop'
function Send-Line($s, [string]$line) {
    $b = [Text.Encoding]::ASCII.GetBytes($line + "`r")
    $s.Write($b, 0, $b.Length)
}
function Read-Line($s) {
    $sb = New-Object Text.StringBuilder
    do {
        $v = $s.ReadByte()
        if ($v -lt 0) { throw 'Connection closed' }
        if ($v -ne 13) { [void]$sb.Append([char]$v) }
    } until ($v -eq 13)
    $sb.ToString()
}
function Expect-Line($s, [string]$expected) {
    $actual = Read-Line $s
    Write-Host "OTRSP $actual"
    if ($actual -ne $expected) { throw "Expected $expected, got $actual" }
}
$ot = New-Object Net.Sockets.TcpClient
$wk = New-Object Net.Sockets.TcpClient
try {
    $ot.Connect('127.0.0.1', $OtrspPort)
    $os = $ot.GetStream()
    $os.ReadTimeout = 3000
    Send-Line $os '?ETX'
    Expect-Line $os 'ETX0'
    Send-Line $os '?TX'
    $tx = Read-Line $os
    if ($tx -notin @('TX1', 'TX2')) { throw "Unexpected TX reply $tx" }
    Write-Host "OTRSP $tx"
    Send-Line $os 'ETX1'
    Expect-Line $os ('$' + $tx)
    $other = if ($tx -eq 'TX1') { 'TX2' } else { 'TX1' }
    Send-Line $os $other
    Expect-Line $os ('$' + $other)
    Send-Line $os 'ETX0'
    Send-Line $os '?TX'
    Expect-Line $os $other
    $wk.Connect('127.0.0.1', $WinkeyPort)
    $ws = $wk.GetStream()
    $ws.ReadTimeout = 3000
    $b = [byte[]](0,2)
    $ws.Write($b,0,$b.Length)
    $v = $ws.ReadByte()
    if ($v -ne 10) { throw "Expected WinKey version 0A, got $v" }
    Write-Host 'WinKey version 0A'
    $b = [byte[]](2,30,14,4,65)
    $ws.Write($b,0,$b.Length)
    Start-Sleep -Milliseconds 1200
    $b = [byte[]](0,3)
    $ws.Write($b,0,$b.Length)
    Start-Sleep -Milliseconds 200
    Write-Host 'PASS TCP bench sequence; check bridge cleanup and analyzer.'
}
finally {
    $wk.Dispose()
    $ot.Dispose()
}
