# Changelog

## Repository documentation checkpoint (no application version change)

- Consolidate user documentation into the approved combined Mini and Bridge manual (PDF and editable Word source). Ship that PDF with the installer and replace the old HTML guide shortcut.
- Refresh maintainer documentation and retain historical development records privately. No changes to application, protocol, test source or dependency versions.

## 0.3.36

- Retain bounded diagnostic history across connections; timestamp session end as well as start. Disk recording still stops on disconnect.
- Remove Curtis experimental label; document serial ownership limitation and dev19 PTT default.

## Earlier repository preparation

- Shared class library replaces linked Bench source; no operational changes.
- Reorganized solution passed Windows self-tests and transport tests.
- Consolidated maintained documentation; archived historical development notes separately.
- Added unsigned Windows packaging and an external official signing hook; original self-contained packaging build passed. Switched to shared .NET 10 runtime to permit independent security servicing; framework-dependent build, default all-users installation and reinstallation passed.

## 0.3.35

- Require VAPI1 and valid VCAP, with KT support; firmware release is identification only. Ignore unknown capability bits. Remove VPOT and release-based feature gates. Configuration backup format remains 1; firmware label is provenance, not a compatibility gate.

## 0.3.34

- Bound preference file replacement retries to five delays (10, 25, 50, 100, 200 ms) for access denied, sharing and lock violations. Preserve the existing destination and reuse the temporary file.
- Retain operation/path/HRESULT diagnostics and isolated preference stress tests with recovery counters. Add deterministic replacement fault tests (31 self-test groups).
- Diagnostic Windows baseline: 1000/1000 single-process tests passed; 91/100 separate-process tests passed, all nine failures at replacement with HRESULT 0x80070005.

## 0.3.33

- Incorporate the tested removal of unsupported BrokerCredential exclusion for signing client 1.0.95. Remove obsolete Export-Csv NoTypeInformation switch.
- Record Windows signing and packaging qualification; no application logic, dependency or protocol changes.

## 0.3.32

- Independent opt-in Azure Artifact Signing adapter; sign three application binaries, Setup and uninstaller. Preserve third-party signatures and record signature inventory. Windows signing qualification passed after local removal of BrokerCredential; correction incorporated in 0.3.33.
- Exclude PDB files from installer and portable ZIP; retain publish symbols. Remove known obsolete installed PDBs during upgrade.
- Remove misleading physical front-panel wording. No dependency or protocol changes.

## 0.3.31

- Upgrade Avalonia.Desktop and Avalonia.Themes.Fluent to 12.2.2; retain System.IO.Ports 10.0.16 and .NET 10 LTS. No direct transitive dependency overrides.
- Import clipboard extension namespace for Avalonia 12. Retain existing Fluent theme, application artwork and protocol behavior.
- Windows build, repeated 30/30 self-tests, both transports, UI, DXLog and installer upgrade passed. One initial intermittent preferences test failure did not recur. Six third-party signatures valid, including ANGLE.

## 0.3.30

- Use light-gray static application, shortcut and installer artwork; retain existing dynamic tray icons and preference. No functional changes.

## 0.3.29

- Clear Log clears retained diagnostic history without affecting active file recording. Extend recording regression tests.
- Use a static multiresolution red/green application and Setup icon, with matching wizard images. Dynamic tray icons unchanged.
- No protocol or firmware compatibility changes. Windows build, self-tests, transport tests, Clear Log tests and installer build passed; static icon appearance revised in 0.3.30.

## 0.3.28

- Compatibility-only change: accept 0.9-dev15 in the centralized firmware table.
- Add dev15 initialization, speed reports, configuration backup and transparent forwarding of C6/C2/C4/C0 status test cases. Reject unlisted dev16.
- No operational bridge, UI, packaging or installer changes.

## 0.3.27

- Centralize firmware compatibility and accept dev14 for connection, configuration and speed reporting.
- Add dev14 regression cases;

## 0.3.26

- Windows system-wide single-instance reservation, shared with Setup and uninstaller.
- Local CA1416 suppressions with porting comments.
- No firmware or communication changes.

## 0.3.25 (B3Z)

- Final interface refinements: clearer transition timing grouping, removed obsolete prototype connection text and firmware version from main window.
- 30 self-test groups passed; interface accepted.

## 0.3.24 (B3Y)

- Compact main window, clearer connection state and terminology, disabled unused profile timing rows, local mouse-wheel speed adjustment and request coalescing.

## 0.3.23 (B3X)

- Event-driven speed display; no added polling.

## 0.3.22 (B3W)

- Physical Mini link increased to 38,400 baud with dev13; logger interfaces unchanged.

## Earlier development milestones

- Operator speed limits and logger session range handling; configuration backup/import with working versus saved settings preserved.
- Live paddle profile editor, independent startup profile selection, radio mapping and factory reset.
- Continuous diagnostic recording, TCP port configuration, orderly shutdown, tray status and PC preferences.
- Avalonia panel and serial/TCP/Windows pipe transport support.
