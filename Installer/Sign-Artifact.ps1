# Standalone Azure Artifact Signing adapter. No project-specific account defaults.
[CmdletBinding()]
param([Parameter(Mandatory, Position=0)][string]$Path, [switch]$CheckOnly)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
try {
    foreach ($name in @('ArtifactSigningAccount','ArtifactSigningEndpoint','ArtifactSigningCertificateProfile','ArtifactSigningDlibPath')) {
        if ([string]::IsNullOrWhiteSpace([Environment]::GetEnvironmentVariable($name))) { throw "Set $name before signing." }
    }
    $endpoint = [uri]$env:ArtifactSigningEndpoint
    if (-not $endpoint.IsAbsoluteUri -or $endpoint.Scheme -ne 'https') { throw 'Signing endpoint must be HTTPS.' }
    $dlib = (Resolve-Path -LiteralPath $env:ArtifactSigningDlibPath).Path
    if (-not (Test-Path -LiteralPath $dlib -PathType Leaf)) { throw 'Signing client DLL missing.' }
    $tool = $env:ArtifactSigningSignToolPath
    if (-not $tool) {
        $sdkRoot = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
        $sdk = Get-ChildItem -LiteralPath $sdkRoot -Directory | Where-Object {
            $_.Name -match '^10\.0\.\d+\.\d+$' -and [version]$_.Name -ge [version]'10.0.22621.0' -and (Test-Path -LiteralPath (Join-Path $_.FullName 'x64\signtool.exe'))
        } | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
        if (-not $sdk) { throw 'Install x64 SignTool (SDK 10.0.22621.0 or newer).' }
        $tool = Join-Path $sdk.FullName 'x64\signtool.exe'
    }
    $tool = (Resolve-Path -LiteralPath $tool).Path
    $null = Get-Command az -ErrorAction Stop
    if ($CheckOnly) { Write-Host 'Signing configuration found; authorization is checked by actual signing.'; exit 0 }
    $file = (Resolve-Path -LiteralPath $Path).Path
    $work = Join-Path ([IO.Path]::GetTempPath()) ('mini-sign-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $work | Out-Null
    try {
        $metadata = Join-Path $work 'metadata.json'
        $json = @{
            Endpoint = $env:ArtifactSigningEndpoint
            CodeSigningAccountName = $env:ArtifactSigningAccount
            CertificateProfileName = $env:ArtifactSigningCertificateProfile
            ExcludeCredentials = @('EnvironmentCredential','WorkloadIdentityCredential','ManagedIdentityCredential','SharedTokenCacheCredential','VisualStudioCredential','VisualStudioCodeCredential','AzurePowerShellCredential','AzureDeveloperCliCredential','InteractiveBrowserCredential')
        } | ConvertTo-Json -Depth 4
        [IO.File]::WriteAllText($metadata, $json, [Text.UTF8Encoding]::new($false))
        $stage = Join-Path $work ([IO.Path]::GetFileName($file))
        Copy-Item -LiteralPath $file -Destination $stage
        & $tool sign /v /fd SHA256 /tr http://timestamp.acs.microsoft.com /td SHA256 /dlib $dlib /dmdf $metadata $stage
        if ($LASTEXITCODE -ne 0) { throw 'SignTool sign failed.' }
        & $tool verify /pa /all /tw $stage
        if ($LASTEXITCODE -ne 0) { throw 'SignTool verification failed.' }
        $sig = Get-AuthenticodeSignature -FilePath $stage
        if ($sig.Status -ne 'Valid' -or -not $sig.TimeStamperCertificate) { throw 'Valid timestamped signature required.' }
        Copy-Item -LiteralPath $stage -Destination $file -Force
    } finally {
        Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
    }
} catch {
    [Console]::Error.WriteLine($_.Exception.Message)
    exit 1
}
exit 0
