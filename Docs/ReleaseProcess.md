# Release process

## Baseline and scope

The beta source baseline is Bridge 0.3.36 and Mini firmware 0.9-dev20. See [Testing](Testing.md) for the recorded qualification. The combined user manual is maintained from its approved Word source; the same PDF is included in the firmware repository, the Bridge repository and the installer payload.

This checkpoint does not change application code or its version. It changes documentation and the installer documentation payload/shortcut. Rebuild and check the actual Windows package before distribution.

## Development and packaging

Use Visual Studio with the .NET 10 SDK or the SDK command line for normal builds. Neither Pandoc nor Inno Setup is needed for ordinary debugging.

For a developer distribution install Pandoc and Inno Setup 6.3 or newer, then run from the repository root:

```powershell
.\Installer\Build-Release.ps1
```

For official signing use the opt-in adapter described in [Signing](Signing.md). Both distributions are framework-dependent Windows x64 builds requiring the shared Microsoft .NET Runtime 10.0 (x64). No virtual COM driver is bundled. The build copies the approved PDF to `Docs/SO2R-Mini-User-Manual.pdf`, includes its documentation license, and creates the HTML changelog using Pandoc.

The build runs self-tests and transport tests before publishing. Each invocation uses a new `artifacts/<version>-<kind>-<timestamp>/distribution` directory. The four output files are Setup, portable ZIP, SignatureInventory.csv and SHA256SUMS.txt. The Windows installer is the recommended end-user distribution; the portable ZIP is available for maintenance/testing or optional separate release. The adjacent `publish` directory is an intermediate build output, not a shipping package.

## Dependency and license review

Before final packaging, restore the pinned packages and review the resolved dependency inventory and security warnings:

```powershell
dotnet list Panel package --include-transitive
dotnet list SO2RMiniBridge.sln package --vulnerable --include-transitive
```

Review applicable licenses, attribution and notices for the actual managed/native dependencies in the shipping payload. The source-level third-party notice is not a complete binary redistribution manifest. Include all required notices in the payload before packaging and signing; add approved notice files to the release build input as needed, and rerun packaging rather than editing signed output. Record the resolved package versions and review any signature changes. Do not sign third-party binaries.

## Packaging acceptance

- Build the solution; verify 31 self-test groups and TCP/pipe transport tests, without source edits.
- Run unsigned packaging, verify the four output files and install on Windows 11 x64. With the shared x64 .NET 10 runtime installed, launch as an ordinary user and check the application version.
- Check all shortcuts and offline help. Verify the installed PDF matches the approved manual byte-for-byte, including the appendix connector table; it should open in the default PDF reader. Check changelog and icons. Upgrade from an older installation and verify the obsolete Docs/UserGuide.html file is removed. Verify both distribution payloads contain the manual, documentation license and applicable software/dependency notices.
- Check the missing-runtime prerequisite on a clean Windows system or Sandbox: interactive download-link/Retry/Cancel and silent failure. After runtime installation Setup must detect it.
- Test installed and portable execution, default all-users and optional current-user install, same-scope upgrade/reinstall, visible opposite-scope conflict and uninstall. Confirm preferences survive. Private installations belonging to another user cannot always be detected.
- Check single-instance exclusion from installed, portable and Debug builds, including another Windows session/account and elevated launch. Check installer/uninstaller while the application is running, then exit normally and retry. For termination/recovery tests disconnect radio CW/PTT first. Older versions without the mutex do not participate.
- Test Windows 10 x64 if available; do not claim qualification without testing.
- For official builds verify timestamped signatures of the three application binaries, Setup and installed uninstaller, and verify the SHA-256 hashes. Verify original dependency signatures are preserved and any required notices are included.

## Publication checklist

After acceptance, confirm compatible firmware/Bridge release assets and the matching manual, tag the exact reviewed source, and publish the validated distributions. Update repository links once actual GitHub locations are established. Keep private design discussions, test logs, personal configuration exports and signing data out of the public repository. Mini Plus qualification will be requested separately during beta. Packaging itself does not create a repository or GitHub release.
