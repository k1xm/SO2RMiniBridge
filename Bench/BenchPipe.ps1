# Copyright (c) 2026 Paul Young, K1XM
# SPDX-License-Identifier: BSD-3-Clause
# SO2R Mini Bridge B2 named-pipe bench test.
# Disconnect radio CW/PTT cables before running.
$ErrorActionPreference = 'Stop'

function Read-PipeByte($s) {
    $b = New-Object byte[] 1
    $task = $s.ReadAsync($b, 0, 1)
    if (-not $task.Wait(3000)) { throw 'Timed out waiting for pipe data.' }
    if ($task.Result -ne 1) { throw 'Pipe closed.' }
    return [int]$b[0]
}

function Send-Line($s, [string]$line) {
    $b = [Text.Encoding]::ASCII.GetBytes($line + "`r")
    $s.Write($b, 0, $b.Length)
}

function Read-Line($s) {
    $sb = New-Object Text.StringBuilder
    do {
        $v = Read-PipeByte $s
        if ($v -ne 13) { [void]$sb.Append([char]$v) }
        if ($sb.Length -gt 38) { throw 'Invalid OTRSP response length.' }
    } until ($v -eq 13)
    return $sb.ToString()
}

function Expect-Line($s, [string]$expected) {
    $actual = Read-Line $s
    Write-Host "OTRSP $actual"
    if ($actual -ne $expected) { throw "Expected $expected, got $actual" }
}

function Expect-WkByte($s, [int]$expected) {
    $v = Read-PipeByte $s
    Write-Host ("WinKey {0:X2}" -f $v)
    if ($v -ne $expected) { throw ("Expected {0:X2}, got {1:X2}" -f $expected, $v) }
}

$ot = [System.IO.Pipes.NamedPipeClientStream]::new('.', 'OTRSP_DEVICE', [System.IO.Pipes.PipeDirection]::InOut, [System.IO.Pipes.PipeOptions]::Asynchronous)
$wk = [System.IO.Pipes.NamedPipeClientStream]::new('.', 'WINKEY_DEVICE', [System.IO.Pipes.PipeDirection]::InOut, [System.IO.Pipes.PipeOptions]::Asynchronous)
try {
    $ot.Connect(3000)
    $ot.ReadMode = [System.IO.Pipes.PipeTransmissionMode]::Message
    Send-Line $ot '?ETX'
    Expect-Line $ot 'ETX0'
    Send-Line $ot '?TX'
    $tx = Read-Line $ot
    if ($tx -notin @('TX1','TX2')) { throw "Unexpected TX reply $tx" }
    Write-Host "OTRSP $tx"
    Send-Line $ot 'ETX1'
    Expect-Line $ot ('$' + $tx)
    $other = if ($tx -eq 'TX1') { 'TX2' } else { 'TX1' }
    Send-Line $ot $other
    Expect-Line $ot ('$' + $other)
    Send-Line $ot 'ETX0'
    Send-Line $ot '?TX'
    Expect-Line $ot $other

    $wk.Connect(3000)
    $wk.ReadMode = [System.IO.Pipes.PipeTransmissionMode]::Message
    $b = [byte[]](0,2)
    $wk.Write($b,0,$b.Length)
    Expect-WkByte $wk 0x0A
    $b = [byte[]](2,30,14,4,65)
    $wk.Write($b,0,$b.Length)
    # Allow optional speed-pot reports, but require the usual busy, echo,
    # idle sequence observed in the TCP bench test.
    $expected = [int[]](0xC4,0x41,0xC0)
    $index = 0
    for ($i = 0; $i -lt 32 -and $index -lt $expected.Length; $i++) {
        $v = Read-PipeByte $wk
        Write-Host ("WinKey {0:X2}" -f $v)
        if ($v -ge 0x80 -and $v -le 0xBF) { continue }
        if ($v -ne $expected[$index]) {
            throw ("Expected {0:X2}, got {1:X2}" -f $expected[$index], $v)
        }
        $index++
    }
    if ($index -ne $expected.Length) { throw 'Incomplete WinKey response sequence.' }
    $b = [byte[]](0,3)
    $wk.Write($b,0,$b.Length)
    Start-Sleep -Milliseconds 200
    Write-Host 'PASS named-pipe bench sequence; check bridge cleanup.'
}
finally {
    $wk.Dispose()
    $ot.Dispose()
}
