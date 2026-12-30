# B2F bench only. Close DXLog before running; use the non-radio prototype.
param([string]$OtrspPort = 'COM5', [string]$WinkeyPort = 'COM6')
$ErrorActionPreference = 'Stop'
function Open-Port([string]$name, [int]$baud) {
    $p = [System.IO.Ports.SerialPort]::new($name, $baud, 'None', 8, 'One')
    $p.Handshake = 'None'
    $p.DtrEnable = $true
    $p.RtsEnable = $true
    $p.DiscardNull = $false
    $p.ReadTimeout = 3000
    $p.WriteTimeout = 1000
    try { $p.Open(); $p.DiscardInBuffer(); return $p }
    catch { $p.Dispose(); throw }
}
function Send-Line($p, [string]$line) {
    $b = [Text.Encoding]::ASCII.GetBytes($line + "`r")
    $p.Write($b, 0, $b.Length)
}
function Read-Line($p) {
    $sb = New-Object Text.StringBuilder
    do {
        $v = $p.ReadByte()
        if ($v -lt 0) { throw 'Connection closed' }
        if ($v -ne 13) { [void]$sb.Append([char]$v) }
    } until ($v -eq 13)
    $sb.ToString()
}
function Expect-Line($p, [string]$expected) {
    $actual = Read-Line $p
    Write-Host "OTRSP $actual"
    if ($actual -ne $expected) { throw "Expected $expected, got $actual" }
}
function Send-Bytes($p, [byte[]]$b) {
    $p.Write($b, 0, $b.Length)
}
$ot = $null
$wk = $null
try {
    $ot = Open-Port $OtrspPort 9600
    $wk = Open-Port $WinkeyPort 1200
    Send-Line $ot '?ETX'
    Expect-Line $ot 'ETX0'
    Send-Line $ot '?TX'
    $tx = Read-Line $ot
    if ($tx -notin @('TX1', 'TX2')) { throw "Unexpected TX reply $tx" }
    Write-Host "OTRSP $tx"
    Send-Line $ot 'ETX1'
    Expect-Line $ot ('$' + $tx)
    $other = if ($tx -eq 'TX1') { 'TX2' } else { 'TX1' }
    Send-Line $ot $other
    Expect-Line $ot ('$' + $other)
    Send-Line $ot 'ETX0'
    Send-Line $ot '?TX'
    Expect-Line $ot $other
    Send-Bytes $wk ([byte[]](0,2))
    $v = $wk.ReadByte()
    if ($v -ne 10) { throw "Expected WinKey version 0A, got $v" }
    Write-Host 'WinKey 0A'
    Send-Bytes $wk ([byte[]](2,30,14,4,65))
    # The Mini may emit other valid status bytes; verify busy, A echo, idle.
    $stage = 0
    $watch = [Diagnostics.Stopwatch]::StartNew()
    while ($stage -lt 3 -and $watch.ElapsedMilliseconds -lt 5000) {
        $v = $wk.ReadByte()
        Write-Host ('WinKey {0:X2}' -f $v)
        if ($stage -eq 0 -and $v -eq 0xC4) { $stage = 1 }
        elseif ($stage -eq 1 -and $v -eq 0x41) { $stage = 2 }
        elseif ($stage -eq 2 -and $v -eq 0xC0) { $stage = 3 }
    }
    if ($stage -ne 3) { throw 'Did not receive busy, A echo and idle in order.' }
    Send-Bytes $wk ([byte[]](0,3))
    Start-Sleep -Milliseconds 300
    Write-Host 'PASS serial bench sequence. Enter serial off in bridge and wait for cleanup.'
}
finally {
    if ($null -ne $wk) { $wk.Dispose() }
    if ($null -ne $ot) { $ot.Dispose() }
}
