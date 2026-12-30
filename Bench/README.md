# Bench harness

The console harness uses the shared Bridge library. Build and run the 31 self-test groups and transport tests from the repository root as described in [Developer Guide](../Docs/DeveloperGuide.md).

With radio key/PTT disconnected and the Mini idle, substitute your actual ports:

```powershell
dotnet run --project Bench -c Release --no-build -- COM40 --console
dotnet run --project Bench -c Release --no-build -- COM40 --tcp
dotnet run --project Bench -c Release --no-build -- COM40 --pipes
dotnet run --project Bench -c Release --no-build -- COM40 --serial COM15 COM16
```

These are example COM numbers only. Use one mode at a time. The Mini link is 38400 8N1; the current baseline is firmware 0.9-dev20 (API 1). The logger-facing defaults are TCP 17701/17702 and pipes OTRSP_DEVICE/WINKEY_DEVICE. The PowerShell clients in this directory support bench exercises; inspect their parameters before use. See [Testing](../Docs/Testing.md) for the current qualification checklist. Do not run Panel and Bench simultaneously on the same Mini.

For isolated preference replacement stress testing and explicit logger-side serial tests, use:

```powershell
dotnet run --project Bench -c Release --no-build -- --preferences-test 1000
dotnet run --project Bench -c Release --no-build -- --serial-test COM15 COM5 9600
dotnet run --project Bench -c Release --no-build -- --serial-test COM16 COM6 1200
```

Each serial-test example uses the two ends of one virtual COM pair, not the physical Mini COM port.
