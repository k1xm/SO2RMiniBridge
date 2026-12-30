# Bridge architecture

## Boundaries

`Panel` and `Bench` reference `Bridge`, a .NET class library. The core retains internal visibility with friend assemblies. Panel owns Avalonia controls, session lifetime and Windows tray presentation; Bench owns the console harness and regression tests. The Mini firmware is a separate project and is responsible for CW/PTT timing, paddle processing and device persistence.

## Communication

Physical serial: 38,400 baud, 8N1, CR-delimited extended OTRSP. The `KT` tunnel carries uppercase hexadecimal keyer bytes (up to six bytes per command); events are returned via `$KT`. Logger-facing OTRSP and binary keyer protocols remain unchanged. TCP uses IPv4 loopback; named pipes use Windows message mode, current-user restriction and single-byte keyer messages. Virtual serial endpoints are opened together and have no remote attachment detection; serial mode therefore reserves both logger interfaces even without a running logger. TCP/pipe ownership is independent for each interface. No virtual COM driver is bundled.

Connection initialization queries `?FW`, `?KT`, `?VAPI` and `?VCAP`. API 1, KT support and a valid capability mask are required; the firmware release string identifies the installed version but is not a compatibility gate. Unknown capability bits are ignored.

`BridgeCore` is the single protocol dispatcher. `LineFramer`, `OtrspInputFramer` and `WinkeyBoundary` handle framing and command boundaries. `EndpointHost`, `ClientTransport` and `SerialClientTransport` implement endpoint lifetimes and transport adapters. Panel `BridgeSession` publishes immutable snapshots; UI actions enter the same dispatcher as logger commands. The dispatcher rechecks ownership at dispatch, not merely at button press. Logger event subscriptions are filtered independently of the bridge's internal subscriptions.

The bridge subscribes to speed events (`EVWPM1`) and reads initial speed (`?VWPM`). Reports describe normal operating speed and source. Speed changes publish immediately to the UI rather than waiting for periodic refresh. No periodic serial speed polling is required. `ManualSpeedQueue` coalesces local requests into a single latest pending target while a write/readback is in flight; ownership changes and failures discard unsent requests. The firmware guards telemetry near timing boundaries (6 ms), with keyer events prioritized. The PC never schedules Morse elements or CQ timing.

## Configuration ownership

The Mini is authoritative. Settings applied for immediate use are distinct from those explicitly saved for power-up. `PanelSettings`, `DeviceOperation`, `ProfileOperation` and `RadioMapping` validate and read back changes. `PanelPreferences` stores only PC preferences in `%LOCALAPPDATA%\SO2RMiniBridge\preferences.json`. The operator's current settings and logger session overrides are distinct; the firmware restores operator settings on host close. Logger speed and session range are honored independently of timing override permission.

`ConfigurationBackup` and `ConfigurationTransfer` implement validated JSON export/import. General settings, map, startup radio selections and active profile/timing are restored to working memory only. Saved startup profile and custom slots are restored to persistent storage only if changed. Import never issues a general save (`VSAVE`); it is not atomic. `VPSAVE` saves the startup profile selection, `VMSAVE` saves a custom slot, `VSAVE` saves general settings and selected startup profile. Profile selection (`VPROFILE`) loads working timing immediately. Maintenance operations require Manual connection to exclude logger attachment.

## Shutdown and failure handling

Disconnect, Exit and window close share priority shutdown: stop accepting clients, discard unsent work, preserve in-flight response ownership, perform keyer detach cleanup and attempt a final `X0`/`?X` host PTT fence. A successful fence confirms host PTT only. A partial binary command or protocol fault is fail-stop; the bridge does not invent missing bytes. Endpoint wait and Exit are bounded where possible (approximately five and eight seconds respectively); a faulty driver can still obstruct disposal. Reset the Mini after unconfirmed cleanup. No automatic reconnect or substitution of missing COM ports is performed.

## Diagnostics and platform

`DiagnosticLog` retains a 12,000-record in-memory history and supports a separate bounded 16,384-record recording queue for continuous file output. History spans sessions with timestamped boundaries; elapsed time restarts on connection. Disk recording stops on disconnect. Clear Log clears retained history without truncating recordings. The existing record labels are preserved for analysis. Windows is the qualified development platform; Windows tray and message-mode pipes are platform-specific. Other platforms are not qualified. Windows named-pipe message boundaries are part of the current transport contract; a byte-stream implementation on another OS must explicitly handle framing rather than assume the Windows message-mode behavior. Future transports should implement the existing adapter interfaces rather than adding platform details to the dispatcher.

## Windows single-instance reservation

The Panel holds a non-inheritable global named mutex handle from before Avalonia startup until Main returns. Atomic creation rejects existing instances, including across user sessions. Authenticated users have synchronize/modify access; administrators and SYSTEM have full access. The object disappears when the last handle closes, including after a crash. Failure to establish the reservation blocks startup. Inno AppMutex uses the same name; automatic application closure is disabled. This is cooperative exclusion, not a security boundary or an installation-wide lock. Older versions and non-Windows ports do not participate.
