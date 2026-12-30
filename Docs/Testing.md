# Testing and qualification

## Recorded evidence

The beta baseline is firmware 0.9-dev20 and Bridge 0.3.36. The following are recorded development and operator test results, not new tests performed during repository preparation:

| Area | Recorded evidence |
| --- | --- |
| Bridge build and regression | Release build, 31/31 self-test groups and both TCP and named-pipe transport tests passed with Bridge 0.3.35. |
| Production Mini bench integration | PM11A–E passed with dev18 / 0.3.35: firmware API/capability discovery, settings, configuration transfer and DXLog with all three transports. |
| Operational hardware | Radio connections in TEST mode: CW, PTT, receive audio selection and latch, manual sending, keyer modes, paddle profiles and settings passed; microphone relay continuity tests passed. |
| N1MM Logger+ | TCP exercised; dev19 pointer editing defect corrected in dev20. Normal messages and single/multiple callsign edits passed with dev20, including CW audio. |
| WriteLog | Named pipes exercised; normal messages, backspace replacement, deletion and insertion verified before and after the dev20 correction, including CW audio. |
| Win-Test | Serial transport, startup, character-at-a-time sending and buffered speed changes checked at several speeds with dev20. |
| DXLog | Serial, TCP and named pipes exercised; both TCP and named pipes recommended. |
| Serial | Qualified for all four loggers, per operator report. |
| Firmware distribution | AVRDUDESS old-bootloader Nano update, verification and recovery tests performed using dev20. |

The firmware repository contains the detailed firmware qualification records. The operational checks used radios in TEST mode; live RF qualification is not part of this test scope. Physical Mini Plus qualification is separate during beta. The logger traces establish the observed behavior; not all traces independently identify the Bridge executable version.

## Automated regression

From the repository root, use the Release build and test commands in [Developer Guide](DeveloperGuide.md). Self-tests use synthetic Mini responses and cover protocol framing, ownership, configuration, profile operations, preferences and manual speed coalescing. Transport tests exercise TCP byte streams and Windows pipe framing. Explicit virtual serial loopback tests are described in [Bench README](../Bench/README.md).

For the 0.3.36 source and the revised documentation package, rerun the 31 self-test groups and both transport tests on Windows before distribution. This source checkpoint does not claim a new build or test execution.

## Targeted regression checklist

Use a prototype/analyzer or disconnect radio key/PTT cables for stress, fault-insertion and shutdown tests. Back up settings before destructive tests and restore them afterward. The following is a reusable maintenance checklist; a documentation-only change does not require repeating every historical firmware test.

1. **Connection and ownership:** Connect manually; verify confirmed TX, RX, stereo, tray and speed source. Test serial, TCP and named pipes; verify independent TCP/pipe attachment, serial ownership and event filtering. Test logger restart, alternate CQ and abort. Disconnect or Exit during CW and verify CW/PTT return to idle; reset if cleanup is unconfirmed.
2. **Compatibility:** Exercise API 1 with pot and no-pot capability masks, unknown capability bits, future firmware identification, unsupported API and malformed/missing capability responses. No automatic device configuration changes on connect.
3. **Speed:** With logger limits 20–60 WPM, sweep the pot during alternate CQ; compare displays and measured CW. No periodic speed polling. With no pot, test typed speed, Enter/Set, wheel, rapid reversals, limits, confirmed readback and ownership handoff; reconnect to ensure no stale pending speed. With pot enabled, the wheel has no effect.
4. **Settings:** Apply/read back, discard unapplied input, save for power-up and restart. Check all four map choices and restrictions. Verify factory-reset defaults, including PTT lead.
5. **Profiles:** Change active profile without saving and restart; repeat after saving startup selection. Check temporary edits, changed indicator, custom save/readback. For independent timing transitions, try boundaries 0/0, 21/0, 0/42, 21/42 and 5/6; check invalid values rejected and unused rows disabled.
6. **Configuration backup:** Save weight 50, apply 55 without saving, export, apply 60, import and verify 55; restart and verify 50. Repeat with distinct active timing, saved custom slots and startup selection. Only changed saved records should be written; import must not issue a general VSAVE. Verify export round-trip.
7. **Diagnostics (0.3.36 focus):** Record a log, disconnect and reconnect; check timestamped session boundaries, elapsed time restart and history spanning both sessions. Recording stops on disconnect and can be restarted. Clear Log removes retained history but not previously written disk data. Verify copy/save, close/reopen log window, recording failure handling and complete records on orderly shutdown.
8. **Desktop:** Check placement, tray, topmost, minimize and connect startup independently; a missing saved port must report an error. Verify Curtis label and serial-to-Manual procedure. Review all dialogs at Windows display scaling used by operators.
9. **Timing stress when firmware or communications change:** At 99 WPM send 100 echo-paced dits, repeat with queries and saves during sending. Nominal mark 12 ms, character gap 36 ms, interval 48 ms. Expect complete echoes and no premature idle. Measure firmware timing separately; analyzer overflow is not evidence of correct unrecorded edges.

## Preferences regression

Diagnostic 0.3.33 results: 1000/1000 isolated iterations within one process passed; 91/100 separate-process runs passed. Nine failures were replacement access denied (0x80070005). In 0.3.34 the replacement retry is bounded; deterministic tests cover transient recovery, permanent failure, immediate non-retryable failure and preservation of the original file. For preference changes, run normal tests, `--preferences-test 1000` and 100 separate invocations of `--preferences-test 1`. Record recovered and exhausted counts. Do not infer a cause for filesystem failures from the HRESULT alone.

## Windows release checks

See [Release Process](ReleaseProcess.md) for installer, runtime prerequisite, scope, single-instance, upgrade and signing checks. The documentation packaging changed at this checkpoint: verify the Start menu User Guide opens the correct combined PDF and the old HTML guide is removed on upgrade. The application version remains 0.3.36.
