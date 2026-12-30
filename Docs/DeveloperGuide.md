# Developer Guide

## Requirements and build

Use Windows, Visual Studio Community 2026 with .NET desktop development and the .NET 10 SDK, or the SDK command line. Open `SO2RMiniBridge.sln` and select `SO2RMiniPanel` as startup project. Press F5 in Debug to run under the debugger; neither Pandoc nor Inno Setup is needed. The Avalonia extension is optional. NuGet restores Avalonia.Desktop and Avalonia.Themes.Fluent 12.2.2 and System.IO.Ports 10.0.16.

From the repository root:

```powershell
dotnet build SO2RMiniBridge.sln -c Release
dotnet run --project Bench -c Release --no-build -- --selftest
dotnet run --project Bench -c Release --no-build -- --transport-test
dotnet run --project Panel -c Release --no-build
```

Expect 31 self-test groups and passing TCP and Windows pipe transport tests. No hardware is needed for these tests. See [Testing](Testing.md) for hardware checks. The current source baseline is 0.3.36; firmware 0.9-dev20 implements API 1, KT and the capability query. See [Testing](Testing.md) for the recorded test baseline. The .NET 10 and Avalonia package versions are pinned in the project files; do not override transitive packages without a specific reason and regression testing. The UI is constructed in code, not AXAML. Avalonia 12 uses the clipboard extension namespace `Avalonia.Input.Platform`.

## Source layout

- `Bridge/`: shared class library, protocol, transport, validation, persistence and diagnostics.
- `Panel/`: desktop application, session orchestration, dialogs and Windows tray assets.
- `Bench/`: console harness, test suites and PowerShell test clients.
- `Docs/`: maintained documentation; historical notes are archived separately.
- `Installer/`: Windows installer and packaging scripts.

Keep protocol logic in the core and real-time behavior in firmware. Avoid new polling and automatic device persistence. Preserve logger compatibility, validate readbacks and test ownership races. Use braces on control-flow bodies, one variable declaration per line, blank lines between routines and comments on nontrivial logic. Keep signatures and argument lists on one line unless genuinely long.

## Bench harness

See [Bench README](../Bench/README.md) for launch examples. For bench work, use the prototype or disconnect radio key/PTT cables. Do not run Panel and Bench on the same physical port simultaneously. For changes affecting communication, run both automated suites and relevant hardware tests. For GUI changes, check actual Windows rendering and ownership transitions. Update the changelog and documentation when behavior changes.

## Contributions and release

Keep changes focused and include reproduction steps and regression tests. Do not commit personal logs, configuration exports, build outputs or signing credentials. Review the BSD-3-Clause software license, CC BY 4.0 documentation license and third-party notices. See [Release Process](ReleaseProcess.md) for packaging instructions.
