# Windows packaging

Normal Visual Studio Debug/F5 and Release builds do not require these tools. Select SO2RMiniPanel as the startup project. Close any installed bridge before debugging or running transport tests.

Install the .NET 10 SDK, Pandoc (with `--embed-resources` support), and Inno Setup 6.3 or newer on Windows. Use Windows PowerShell 5.1 or PowerShell 7. If ISCC is not discovered, supply its full path with `-InnoCompiler`.

From the repository root:

```powershell
.\Installer\Build-Release.ps1
```

The script builds Release, runs both regression suites, publishes a framework-dependent win-x64 payload, copies the combined PDF user manual and generates the HTML changelog, compiles Setup, produces a portable ZIP with the same payload, and writes SHA256SUMS.txt. Each invocation gets a new ignored `artifacts/` directory; distribute files only from its `distribution/` directory after a successful build and validation. Close Panel and Bench sessions first; tests may need available TCP and named pipe endpoints. If local PowerShell policy blocks scripts, review and unblock the downloaded script or use your normal trusted development policy.

## Runtime prerequisite

Both packages require the shared Microsoft .NET Runtime 10.0 (x64). Setup checks the registered x64 location or the standard Program Files location for a stable 10.0 runtime. If missing, interactive Setup offers to open Microsoft's current download page; install the x64 .NET Runtime using Microsoft's installer, then select Retry. No runtime executable is bundled or executed by our installer. Silent Setup fails if the prerequisite is absent. The portable ZIP requires the same prerequisite. Use Microsoft Update to keep the installed runtime patched; uninstalling the bridge leaves it installed.

For verification, run `& "$env:ProgramFiles\dotnet\dotnet.exe" --list-runtimes` in 64-bit PowerShell and look for `Microsoft.NETCore.App 10.0.x`. An x86 runtime or .NET 11 alone is insufficient. If an experimental self-contained development build is installed, uninstall it first. Extract the portable ZIP into a new directory to avoid leftover files.

## Installation policy

Windows 11 x64 is the qualification target. Windows 10 x64 is permitted but unqualified; older Windows and 32-bit systems are excluded. The installer checks Windows major version, not runtime compatibility with every Windows 10 build. ARM64 is excluded by this installer; native ARM64 packages are not provided.

All-users is the default for a new installation; current-user installation is optional. Upgrades normally reuse the previous scope. Visible cross-scope conflicts block installation until the existing copy is uninstalled. Other users' private installs cannot reliably be detected (including when elevation uses a different account). Never remove another user's installation automatically. The permanent AppId must not change. Setup and uninstall check the global application mutex. Close the bridge normally before continuing; automatic Restart Manager closure is disabled. Older versions do not publish this mutex and must be closed manually. The mutex check is not a reservation for the entire installation; do not launch the bridge during Setup.

Preferences are outside the installation folder and are not deleted by Setup or Uninstall. No driver or Mini firmware/configuration is installed. Start menu shortcuts open the application, offline PDF user manual and HTML changelog; a desktop shortcut is optional. No automatic launch after installation.

## Official signing

See [Signing](../Docs/Signing.md) for local configuration. Run:

```powershell
.\Installer\Build-Release.ps1 -Sign
```

The default signer is repository-local. An alternative script accepting one positional binary path can be supplied with `-SigningScript`. No signing tools are required for unsigned builds. Both distribution formats exclude PDBs; the publish directory retains them. SignatureInventory.csv records payload and Setup signatures and hashes; the installed uninstaller must be verified separately.

See [Release Process](../Docs/ReleaseProcess.md) for acceptance checks.

If PowerShell blocks the downloaded script, inspect it and run `Unblock-File -Path .\Installer\Build-Release.ps1` before retrying. Group Policy may still restrict execution.

## Icon verification

Verify the executable, Start menu, taskbar, Setup executable, wizard and Installed Apps use the static light-gray identity. The wizard uses matching BMP assets. Tray icons remain dynamic; Windows icon caching may delay shortcut updates.
