# Azure Artifact Signing

Use only an account and certificate profile authorized to publish this project. Normal IDE and unsigned packaging builds need no signing configuration.

## Local prerequisites

- Azure CLI, authenticated with `az login` using the authorized identity.
- x64 Windows SDK SignTool 10.0.22621.0 or newer.
- Official Microsoft.Trusted.Signing.Client NuGet package, extracted/restored independently into a local tools directory or the shared NuGet cache. Retain all accompanying files in the x64 client directory. Use a supported client version; no package is added to the application.

Set these variables in the PowerShell session used to build (replace placeholders):

```powershell
$env:ArtifactSigningAccount = '<account resource name>'
$env:ArtifactSigningEndpoint = '<HTTPS regional signing endpoint>'
$env:ArtifactSigningCertificateProfile = '<certificate profile>'
$env:ArtifactSigningDlibPath = '<absolute path to x64 Azure.CodeSigning.Dlib.dll>'
# Optional: $env:ArtifactSigningSignToolPath = '<absolute path to x64 signtool.exe>'
az account show
.\Installer\Sign-Artifact.ps1 -Path unused -CheckOnly
.\Installer\Build-Release.ps1 -Sign
```

The check-only command checks local prerequisites, not authorization. The signer uses Azure CLI authentication, SHA256 and Microsoft RFC3161 timestamping. It stages a copy, verifies with SignTool and Authenticode before replacing the input. An explicit signed build fails on signing or verification errors; no unsigned fallback. The build removes the incomplete distribution on failure, retaining intermediate files for investigation. Never distribute intermediate files from a failed build. Do not commit local account configuration or credentials.

The three application binaries are signed before packaging. Inno invokes the same signer for Setup and its signed uninstaller. Existing third-party signatures are not replaced. SignatureInventory.csv covers payload binaries and Setup, not the embedded uninstaller. Verify the installed uninstaller separately. Unsigned third-party binaries are permitted; other signature errors stop packaging. PDBs remain in publish, not shipping or distribution.

## Qualification

1. Build unsigned without signing variables. Confirm 31/31 tests, both transports, four distribution files and no PDBs in the portable ZIP or installed payload. Upgrade from an older installation and verify known obsolete PDBs removed and preferences retained.
2. Attempt signed build with missing configuration; expect failure and no completed distribution. Repeat with valid authorized configuration. Check SignTool output, inventory, hashes and installer size. Compare third-party hashes with unsigned build (investigate differences). Confirm valid timestamped signatures on all three application binaries and Setup.
3. Install signed Setup and verify `Get-AuthenticodeSignature` on installed unins000.exe (or actual uninstaller name), including TimeStamperCertificate. Check publisher, launch, connection, upgrade and uninstall. Test portable ZIP separately. Test Smart App Control on an appropriate test system; do not disable protection to qualify a release.

## Prior qualification

The Windows signing pipeline was exercised successfully on the 0.3.32/0.3.33 development builds. The corrected adapter omits the unsupported BrokerCredential exclusion. The recorded checks included valid timestamped project signatures, preserved third-party signatures and matching dependency hashes, successful installation and upgrade with retained preferences, and failure containment when signing configuration was missing.

Repeat the signed build and acceptance checks for the actual release. Smart App Control behavior, missing runtime and cross-user/session behavior require separate checks. Local resource names, certificate profiles, credentials and diagnostic signing output are not repository material.
