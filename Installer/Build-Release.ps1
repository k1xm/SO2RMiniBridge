# Windows PowerShell 5.1 or PowerShell 7. Normal IDE builds do not use this script.
[CmdletBinding()]
param(
    [switch]$Sign,
    [string]$SigningScript,
    [string]$InnoCompiler
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Invoke-Checked {
    param([string]$Executable, [string[]]$Arguments)
    & $Executable @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "$Executable failed with exit code $LASTEXITCODE"
    }
}

function Assert-Signature {
    param([string]$Path)
    $signature = Get-AuthenticodeSignature -FilePath $Path
    if ($signature.Status -ne 'Valid' -or -not $signature.TimeStamperCertificate) {
        throw "Valid timestamped signature required: $Path ($($signature.Status))"
    }
}

if ($env:OS -ne 'Windows_NT') { throw 'Run packaging on Windows.' }
$root = Split-Path -Parent $PSScriptRoot
$dotnet = (Get-Command dotnet.exe -ErrorAction Stop).Source
$pandoc = (Get-Command pandoc.exe -ErrorAction Stop).Source
if (-not $InnoCompiler) {
    $command = Get-Command ISCC.exe -ErrorAction SilentlyContinue
    if ($command) { $InnoCompiler = $command.Source }
    else {
        foreach ($base in @(${env:ProgramFiles(x86)}, $env:ProgramFiles, $env:LOCALAPPDATA)) {
            if (-not $base) { continue }
            foreach ($sub in @('Inno Setup 6','Programs\Inno Setup 6','Inno Setup 7','Programs\Inno Setup 7')) {
                $candidate = Join-Path $base "$sub\ISCC.exe"
                if (Test-Path -LiteralPath $candidate) { $InnoCompiler = $candidate; break }
            }
            if ($InnoCompiler) { break }
        }
    }
}
if (-not $InnoCompiler) { throw 'Install Inno Setup or specify -InnoCompiler.' }
$InnoCompiler = (Resolve-Path -LiteralPath $InnoCompiler).Path
if ($Sign) {
    if (-not $SigningScript) { $SigningScript = Join-Path $PSScriptRoot 'Sign-Artifact.ps1' }
    $SigningScript = (Resolve-Path -LiteralPath $SigningScript).Path
}

Push-Location $root
try {
    [xml]$project = Get-Content -LiteralPath 'Panel/SO2RMiniPanel.csproj' -Raw
    $version = [string]$project.Project.PropertyGroup.Version
    if ($version -notmatch '^\d+\.\d+\.\d+$') { throw "Unexpected Panel version: $version" }
    $kind = if ($Sign) { 'official' } else { 'developer' }
    # Unique directory prevents stale binaries and mixing signed and unsigned builds.
    $stamp = (Get-Date).ToUniversalTime().ToString('yyyyMMdd-HHmmssfff')
    $output = Join-Path $root "artifacts/$version-$kind-$stamp"
    $payload = Join-Path $output 'publish'
    $dist = Join-Path $output 'distribution'
    New-Item -ItemType Directory -Path $payload,$dist | Out-Null

    Invoke-Checked $dotnet @('build','SO2RMiniBridge.sln','-c','Release')
    Invoke-Checked $dotnet @('run','--project','Bench','-c','Release','--no-build','--','--selftest')
    Invoke-Checked $dotnet @('run','--project','Bench','-c','Release','--no-build','--','--transport-test')
    Invoke-Checked $dotnet @('publish','Panel/SO2RMiniPanel.csproj','-c','Release','-r','win-x64','--self-contained','false','-p:PublishSingleFile=false','-p:PublishTrimmed=false','-o',$payload)
    $exe = Join-Path $payload 'SO2RMiniPanel.exe'
    if (-not (Test-Path -LiteralPath $exe)) { throw 'Published executable missing.' }
    # Refuse an unexpected runtime dependency or accidental private runtime.
    $config = Get-Content -LiteralPath (Join-Path $payload 'SO2RMiniPanel.runtimeconfig.json') -Raw | ConvertFrom-Json
    $framework = $config.runtimeOptions.PSObject.Properties['framework']
    if (-not $framework -or $framework.Value.name -ne 'Microsoft.NETCore.App' -or $framework.Value.version -ne '10.0.0') {
        throw 'Unexpected runtime requirement: review the installer prerequisite check.'
    }
    foreach ($runtimeFile in @('coreclr.dll','hostfxr.dll','hostpolicy.dll','System.Private.CoreLib.dll')) {
        if (Test-Path -LiteralPath (Join-Path $payload $runtimeFile)) { throw "Unexpected bundled .NET runtime: $runtimeFile" }
    }
    New-Item -ItemType Directory -Path (Join-Path $payload 'Docs') | Out-Null
    $css = Join-Path $PSScriptRoot 'Documentation.css'
    # Ship the approved combined manual, not a separately generated Bridge guide.
    Copy-Item -LiteralPath 'Docs/SO2R-Mini-User-Manual-0.9.pdf' -Destination (Join-Path $payload 'Docs/SO2R-Mini-User-Manual.pdf')
    Copy-Item -LiteralPath 'Docs/LICENSE.md' -Destination (Join-Path $payload 'Docs/LICENSE.md')
    Invoke-Checked $pandoc @('CHANGELOG.md','--standalone','--embed-resources','--css',$css,'--metadata','title=SO2R Mini Bridge Changelog','-o',(Join-Path $payload 'Docs/Changelog.html'))
    Copy-Item -LiteralPath 'LICENSE','THIRD-PARTY-NOTICES.txt' -Destination $payload
    $ownFiles = @('SO2RMiniPanel.exe','SO2RMiniPanel.dll','SO2RMiniBridge.Core.dll')
    if ($Sign) {
        # Run the external script in the current PowerShell engine, in a child process.
        $engine = (Get-Process -Id $PID).Path
        foreach ($name in $ownFiles) {
            $file = Join-Path $payload $name
            Invoke-Checked $engine @('-NoProfile','-NonInteractive','-File',$SigningScript,$file)
            Assert-Signature $file
        }
    }
    # Keep symbols in publish; distribute only the runtime payload.
    $shipping = Join-Path $output 'shipping'
    Copy-Item -LiteralPath $payload -Destination $shipping -Recurse
    Get-ChildItem -LiteralPath $shipping -Recurse -File -Filter *.pdb | Remove-Item -Force
    $inventory = foreach ($file in Get-ChildItem -LiteralPath $shipping -Recurse -File | Where-Object { $_.Extension -in '.dll','.exe' }) {
        $sig = Get-AuthenticodeSignature -FilePath $file.FullName
        if ($sig.Status -notin 'Valid','NotSigned') { throw "Unexpected signature status: $($file.FullName): $($sig.Status)" }
        [pscustomobject]@{
            File = $file.FullName.Substring($shipping.Length + 1)
            SHA256 = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
            Status = [string]$sig.Status
            Publisher = if ($sig.SignerCertificate) { $sig.SignerCertificate.Subject } else { '' }
            Timestamped = [bool]$sig.TimeStamperCertificate
        }
    }
    $setupName = "SO2RMiniBridge-$version-Setup-x64"
    $zipName = "SO2RMiniBridge-$version-Portable-x64.zip"
    $arguments = @("/DAppVersion=$version", "/DPayloadDir=$shipping", "/O$dist", "/F$setupName")
    if ($Sign) {
        # Inno calls the same external signer for Setup and Uninstall, including temporary copies.
        $signCommand = '/SSO2RMiniOfficial=$q' + $engine + '$q -NoProfile -NonInteractive -File $q' + $SigningScript + '$q $f'
        $arguments += @('/DOfficialSigning=1', $signCommand)
    }
    $arguments += (Join-Path $PSScriptRoot 'SO2RMiniBridge.iss')
    Invoke-Checked $InnoCompiler $arguments
    $setup = Join-Path $dist "$setupName.exe"
    if (-not (Test-Path -LiteralPath $setup)) { throw 'Installer output missing.' }
    if ($Sign) { Assert-Signature $setup }
    # Zip the entire published payload, including application dependencies and icon assets.
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::CreateFromDirectory($shipping, (Join-Path $dist $zipName))
    $sig = Get-AuthenticodeSignature -FilePath $setup
    $inventory += [pscustomobject]@{
        File = "$setupName.exe"
        SHA256 = (Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash
        Status = [string]$sig.Status
        Publisher = if ($sig.SignerCertificate) { $sig.SignerCertificate.Subject } else { '' }
        Timestamped = [bool]$sig.TimeStamperCertificate
    }
    $inventoryPath = Join-Path $dist 'SignatureInventory.csv'
    $inventory | Export-Csv -LiteralPath $inventoryPath -Encoding UTF8
    $hashes = foreach ($file in @($setup,(Join-Path $dist $zipName),$inventoryPath)) {
        $hash = Get-FileHash -LiteralPath $file -Algorithm SHA256
        '{0}  {1}' -f $hash.Hash.ToLowerInvariant(), (Split-Path -Leaf $file)
    }
    $hashes | Set-Content -LiteralPath (Join-Path $dist 'SHA256SUMS.txt') -Encoding ASCII
    Write-Host "Distribution complete: $dist"
}
catch {
    if (Get-Variable dist -ErrorAction SilentlyContinue) {
        if (Test-Path -LiteralPath $dist) { Remove-Item -LiteralPath $dist -Recurse -Force }
    }
    throw
}
finally {
    Pop-Location
}
