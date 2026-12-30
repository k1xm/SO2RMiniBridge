# YCCC SO2R Mini Bridge

The SO2R Mini Bridge connects the YCCC SO2R Mini and Mini Plus to contest logging software on Windows. It also provides a control panel for manual operation, keyer settings, paddle timing profiles, configuration backup and diagnostic logging. CW and PTT timing remain in the Mini firmware.

The Bridge requires the replacement firmware with protocol API 1 and KT support. The original Mini firmware is not compatible.

**Beta source baseline:** Bridge 0.3.36 and firmware 0.9-dev20. The firmware and Bridge are separate projects; the combined user manual covers both.

## Getting started

- [Download the beta release](https://github.com/k1xm/SO2RMiniBridge/releases/tag/0.3.36).
- Companion repository: [SO2R Mini firmware](https://github.com/k1xm/SO2RMini) ([beta download](https://github.com/k1xm/SO2RMini/releases/tag/0.9-dev20)).

Read the [SO2R Mini User Manual (PDF)](Docs/SO2R-Mini-User-Manual-0.9.pdf). It covers station cabling, firmware installation, Bridge installation, manual operation, logger configuration and all operating settings. Use the Windows installer for normal installation. The application requires the shared Microsoft .NET Runtime 10.0 (x64); Setup checks for it.

Windows 11 x64 is the qualification target. Windows 10 x64 is permitted but not separately qualified. Older Windows and 32-bit Windows are unsupported.

The Bridge supports TCP, Windows named pipes and virtual serial ports. Manual operation does not require a logger or virtual COM ports. The following logger transports have been exercised with the Mini:

| Logger | Recommended transport | Other tested transports |
| --- | --- | --- |
| DXLog | Named pipes or TCP | Serial |
| N1MM Logger+ | TCP | Serial |
| WriteLog | Named pipes | Serial |
| Win-Test | Serial | — |

Other loggers may use whichever supported transports they implement. Virtual COM drivers are not included. See the manual for configuration details.

## Build from source

Install the .NET 10 SDK, or Visual Studio Community with the .NET 10 SDK and desktop development tools. Open `SO2RMiniBridge.sln` and select `SO2RMiniPanel` as startup project. No Avalonia extension is required.

```powershell
dotnet build SO2RMiniBridge.sln -c Release
dotnet run --project Bench -c Release --no-build -- --selftest
dotnet run --project Bench -c Release --no-build -- --transport-test
dotnet run --project Panel -c Release --no-build
```

See the [Developer Guide](Docs/DeveloperGuide.md) for build and test details and the [Release Process](Docs/ReleaseProcess.md) for packaging. The source archive contains no installer or firmware binary.

## Source layout

- `Bridge/`: shared protocol, transport, settings and diagnostic library.
- `Panel/`: Avalonia desktop application and Windows tray integration.
- `Bench/`: console harness, regression tests and hardware test scripts.
- `Docs/`: combined user manual and maintained developer documentation.
- `Installer/`: Windows installer and release build tooling.

## Documentation

- [Documentation index](Docs/DocumentationIndex.md)
- [Changelog](CHANGELOG.md)

## License

Software: BSD-3-Clause, copyright 2026 Paul Young, K1XM. See [LICENSE](LICENSE) and [third-party notices](THIRD-PARTY-NOTICES.txt).

Original documentation: [CC BY 4.0](Docs/LICENSE.md). Third-party material retains its applicable license.
