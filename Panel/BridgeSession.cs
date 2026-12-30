// Copyright (c) 2026 Paul Young, K1XM
// SPDX-License-Identifier: BSD-3-Clause
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Ports;

internal sealed record PanelState(bool Running, bool Ready, bool Faulted, string Firmware, string Tx, string Rx, bool? HasPot,
    bool Logger, bool Winkey, bool Recovering, bool Endpoints, bool Transition, IReadOnlyDictionary<string, int> Settings, string Message,
    bool DeviceBusy, string DeviceMessage, int DeviceRevision, ProfileSnapshot Profile, bool MaintenanceAllowed, bool MaintenanceBusy, int? ActualWpm = null, char? SpeedSource = null, string ConnectionIssue = null)
{
    public static PanelState Empty(string message = "Disconnected") => new(false, false, false, null, null, null, null,
        false, false, false, false, false, new Dictionary<string, int>(), message, false, message, 0, ProfileSnapshot.Empty, false, false);
    public bool RadioManual => Ready && !Faulted && !Logger && !Transition && !Recovering && !MaintenanceBusy;
    public bool SpeedManual => Ready && !Faulted && !Winkey && !Transition && !Recovering && !MaintenanceBusy && HasPot == false;
}

// A session owns the physical port, one dispatcher and the real transports.
// The UI only reads published snapshots and submits work; it never touches
// a SerialPort, EndpointHost or BridgeCore directly.
internal sealed class BridgeSession
{
    private readonly BlockingCollection<Action> actions = new(2048);
    public DiagnosticLog Diagnostics { get; }
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly Dictionary<string, int> values = new();
    private readonly ConnectionOptions options;
    private readonly Action<BridgeSession> speedChanged;
    private readonly DeviceOperation deviceOperation = new();
    private readonly ManualSpeedQueue manualSpeed = new();
    private readonly ProfileOperation profileOperation = new();
    private readonly MappingOperation mappingOperation = new();
    private readonly ConfigurationTransfer configurationTransfer = new();
    private TaskCompletionSource<ConfigurationBackup> configurationCompletion;
    private bool resetting;
    private bool resetAcknowledged;
    private bool MaintenanceBusy => resetting || mappingOperation.Busy || configurationTransfer.Busy;
    private PanelState state = PanelState.Empty("Connecting…") with { Running = true, Transition = true };
    private BridgeCore core;
    private EndpointHost otrsp;
    private EndpointHost winkey;
    private Task otTask = Task.CompletedTask;
    private Task wkTask = Task.CompletedTask;
    private CancellationTokenSource endpointStop;
    private volatile bool stopping;
    private volatile bool shutdownRequested;
    private bool shutdownStarted;
    private volatile bool detailTrace;
    private string message = "Connecting…";
    private bool initialQueries;
    private bool initialized;
    private bool closing;
    private bool endpointsClosing;
    private bool endpointsStarting;
    private double lastPublish;
    private double saveUntil;
    private double shutdownDeadline;
    private string endpointFailure;
    private string protocolFailure;

    public BridgeSession(ConnectionOptions options, Action<BridgeSession> speedChanged, DiagnosticLog diagnostics)
    {
        options.Validate();
        this.options = options;
        this.speedChanged = speedChanged;
        Diagnostics = diagnostics;
        Diagnostics.BeginSession();
        detailTrace = options.Mode == TransportMode.Pipes;
        Log("BRIDGE", $"Session started {DateTimeOffset.Now:O}; Mini {options.Mini} at {BridgeCore.MiniBaudRate} baud; {options.Mode.DisplayName()}");
        new Thread(Run) { IsBackground = true, Name = "Mini dispatcher" }.Start();
    }

    public PanelState State => Volatile.Read(ref state);
    public bool ShutdownRequested => shutdownRequested;
    public bool ManualSpeedInFlight => manualSpeed.InFlight;
    public string[] Trace => Diagnostics.Snapshot();
    public bool DetailedTrace { get => detailTrace; set => detailTrace = value; }

    private void Log(string source, string line)
    {
        Diagnostics.Add($"{clock.Elapsed.TotalMilliseconds,10:F1} {source,-12} {line}");
    }

    private void Report(string line)
    {
        // Preserve the fault reason across later endpoint-close messages.
        if (line.StartsWith("FAULT:", StringComparison.Ordinal))
        {
            protocolFailure = line;
        }
        if (line == "Winkey sink attached" || line == "Winkey sink detached")
        {
            manualSpeed.DropPending();
        }
        message = line;
        Log("BRIDGE", line);
    }

    private void Post(Action action)
    {
        while (!stopping && !actions.TryAdd(action, 100)) { }
    }

    // UI must not block even if a driver has stalled.
    private void Ui(Action action)
    {
        if (!stopping && !shutdownRequested && !actions.TryAdd(action))
        {
            Log("PANEL", "Command not submitted: dispatcher busy.");
        }
    }

    public void Radio(string command) => Ui(() =>
    {
        if (!Available() || core.LoggerAttached || endpointsStarting || endpointsClosing)
        {
            Report("Manual radio control unavailable.");
            return;
        }
        core.Submit(Client.Panel, command);
        core.Submit(Client.Panel, command.StartsWith("TX") ? "?TX" : "?RX");
    });

    public void Refresh() => Ui(() =>
    {
        if (Available() && !profileOperation.Busy && deviceOperation.StartRefresh())
        {
            QuerySettings();
        }
    });

    private bool Available() => initialized && core.Ready && !core.Faulted && !closing && !shutdownRequested && !core.WinkeyRecovering && !MaintenanceBusy;

    private bool MaintenanceAllowed() => Available() && options.Mode == TransportMode.Manual &&
        core.CanMaintain && !deviceOperation.Busy && !profileOperation.Busy;

    public void ApplyMapping(int index) => Ui(() =>
    {
        if (!MaintenanceAllowed() || !core.IsIdle)
        {
            deviceOperation.Reject("Radio mapping requires an idle Manual connection.");
            return;
        }
        SubmitMaintenance(mappingOperation.Start(index));
    });

    public void ResetFactory() => Ui(() =>
    {
        if (!MaintenanceAllowed() || !core.TrySubmitMaintenance("VRESET"))
        {
            deviceOperation.Reject("Factory reset requires an idle Manual connection.");
            return;
        }
        resetting = true;
        resetAcknowledged = false;
    });

    private void SubmitMaintenance(string[] commands)
    {
        foreach (string command in commands)
        {
            if (RadioMapping.IsWrite(command))
            {
                if (!core.TrySubmitMaintenance(command))
                {
                    mappingOperation.Decline();
                    return;
                }
            }
            else
            {
                core.Submit(Client.Panel, command);
            }
        }
    }

    public Task<ConfigurationBackup> TransferConfigurationAsync(ConfigurationBackup backup = null)
    {
        var completion = new TaskCompletionSource<ConfigurationBackup>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (Interlocked.CompareExchange(ref configurationCompletion, completion, null) != null)
        {
            return Task.FromException<ConfigurationBackup>(new InvalidOperationException("A configuration transfer is already in progress."));
        }
        if (stopping || shutdownRequested || !actions.TryAdd(() =>
        {
            if (!MaintenanceAllowed() || !core.IsIdle || !configurationTransfer.Start(backup, core.Firmware))
            {
                CompleteConfiguration(completion, null, "Configuration transfer requires an idle Manual connection with compatible firmware.");
            }
        }))
        {
            CompleteConfiguration(completion, null, "Connection is closing or dispatcher is busy.");
        }
        return completion.Task;
    }

    private void CompleteConfiguration(TaskCompletionSource<ConfigurationBackup> completion, ConfigurationBackup result, string error)
    {
        if (Interlocked.CompareExchange(ref configurationCompletion, null, completion) != completion) { return; }
        if (result != null) { completion.TrySetResult(result); }
        else { completion.TrySetException(new InvalidOperationException(error)); }
    }

    private void ServiceMaintenance(double now)
    {
        if (!core.IsIdle) { return; }
        if (configurationTransfer.Busy)
        {
            string[] commands = configurationTransfer.Service(now);
            if (commands.Length != 0 && !core.TrySubmitConfigurationBatch(commands))
            {
                configurationTransfer.Fail("Configuration batch could not be submitted.");
            }
            if (!configurationTransfer.Busy)
            {
                if (configurationTransfer.Importing) { profileOperation.Invalidate(); }
                deviceOperation.CompleteMaintenance(configurationTransfer.Message);
                Log("BRIDGE", configurationTransfer.Message);
                var completion = Volatile.Read(ref configurationCompletion);
                if (completion != null)
                {
                    CompleteConfiguration(completion, configurationTransfer.Succeeded ? configurationTransfer.Result : null, configurationTransfer.Message);
                }
            }
            return;
        }
        if (mappingOperation.Busy)
        {
            SubmitMaintenance(mappingOperation.Service(now, values));
            if (!mappingOperation.Busy) { deviceOperation.CompleteMaintenance(mappingOperation.Message); }
        }
        if (resetting && resetAcknowledged && !deviceOperation.Busy)
        {
            resetting = false;
            bool complete = deviceOperation.Message == "Ready" && RadioMapping.Index(values) == 0 &&
                values.TryGetValue("VPROFILE", out int profile) && profile == 2;
            deviceOperation.CompleteMaintenance(complete ? "Factory defaults restored and saved to EEPROM." :
                "Factory reset acknowledged and saved; settings readback incomplete or unexpected.");
        }
    }

    public void Apply(DeviceSetting setting, int value) => Ui(() =>
    {
        if (!Available() || profileOperation.Busy || !PanelSettings.All.Contains(setting) || setting.Name.StartsWith("MAP", StringComparison.Ordinal) || value < setting.Min || value > setting.Max ||
            (setting.Name == "VSPEED" && (core.HasPot != false || core.WinkeyAttached || endpointsStarting || endpointsClosing)))
        {
            deviceOperation.Reject("Setting unavailable or out of range.");
            return;
        }
        if (!deviceOperation.StartApply(setting, value)) { return; }
        // A silent write is never confirmation. Only a subsequent device
        // response is published in the confirmed settings dictionary.
        core.Submit(Client.Panel, setting.Name + value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        core.Submit(Client.Panel, "?" + setting.Name);
    });

    // UI input is coalesced separately from the normal dispatcher action
    // queue. Check the published state here and the actual ownership again
    // on the dispatcher before any write reaches the Mini.
    public bool QueueManualSpeed(int value, bool relative = false)
    {
        PanelState current = State;
        if (shutdownRequested || !current.SpeedManual || (current.DeviceBusy && !manualSpeed.InFlight) ||
            !PanelSettings.TrySpeedLimits(current.Settings, out int minimum, out int maximum) ||
            !current.Settings.TryGetValue("VSPEED", out int preset))
        {
            return false;
        }
        // In local mode the confirmed VSPEED readback is the base for
        // new requests. A pending or in-flight target takes precedence.
        return relative ? manualSpeed.Adjust(value, () => State.Settings.TryGetValue("VSPEED", out int latest) ? latest : preset, minimum, maximum) : manualSpeed.Set(value, minimum, maximum);
    }

    private void ServiceManualSpeed()
    {
        // Drop unsent requests when control changes or another settings
        // operation begins. Never defer an old wheel request across ownership.
        if (!manualSpeed.Target.HasValue) { return; }
        if (!Available() || core.WinkeyAttached || core.HasPot != false || endpointsStarting || endpointsClosing ||
            profileOperation.Busy || (deviceOperation.Busy && !manualSpeed.InFlight))
        {
            manualSpeed.DropPending();
            return;
        }
        if (!manualSpeed.TryTake(out int target)) { return; }
        if (!PanelSettings.TrySpeedLimits(values, out int minimum, out int maximum) || target < minimum || target > maximum)
        {
            manualSpeed.Complete(false);
            deviceOperation.Reject("Speed outside the current operator limits.");
            return;
        }
        if (values.TryGetValue("VSPEED", out int current) && current == target)
        {
            manualSpeed.Complete(true);
            return;
        }
        if (!deviceOperation.StartApply(PanelSettings.All[0], target))
        {
            manualSpeed.Complete(false);
            return;
        }
        core.Submit(Client.Panel, "VSPEED" + target.ToString(System.Globalization.CultureInfo.InvariantCulture));
        core.Submit(Client.Panel, "?VSPEED");
    }

    public void ApplyMode(int index) => Ui(() =>
    {
        if (!Available() || profileOperation.Busy) { return; }
        ApplyFields(PanelSettings.KeyerModeChanges(index));
    });

    public void ApplySpeedLimits(int minimum, int maximum) => Ui(() =>
    {
        if (!Available() || profileOperation.Busy) { return; }
        var changes = PanelSettings.SpeedLimitChanges(values, minimum, maximum);
        if (changes.Length == 0)
        {
            deviceOperation.Reject("Enter valid speed limits (5–99 WPM, minimum no greater than maximum).");
            return;
        }
        ApplyFields(changes);
    });

    private void ApplyFields((DeviceSetting Setting, int Value)[] changes)
    {
        if (!deviceOperation.StartApply(changes)) { return; }
        foreach (var change in changes)
        {
            core.Submit(Client.Panel, change.Setting.Name + change.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        foreach (var change in changes)
        {
            core.Submit(Client.Panel, "?" + change.Setting.Name);
        }
    }

    public void ReadProfile(int? load = null) => Ui(() =>
    {
        if (Available() && !deviceOperation.Busy)
        {
            SubmitProfile(profileOperation.StartRead(load));
        }
    });

    public void EditProfile(IReadOnlyDictionary<int, int> target) => Ui(() =>
    {
        if (Available() && !deviceOperation.Busy && !profileOperation.Busy &&
            ProfileFields.Validate(profileOperation.Snapshot.Values, out _) && ProfileFields.Validate(target, out _))
        {
            SubmitProfile(profileOperation.StartEdit(target));
        }
    });

    public void SaveProfile(int slot) => Ui(() =>
    {
        if (Available() && !deviceOperation.Busy)
        {
            SubmitProfile(profileOperation.StartSave(slot));
        }
    });

    public void SaveStartupProfile() => Ui(() =>
    {
        if (Available() && !deviceOperation.Busy)
        {
            SubmitProfile(profileOperation.StartSaveStartup());
        }
    });

    private void SubmitProfile(string[] commands)
    {
        foreach (string command in commands)
        {
            core.Submit(Client.Panel, command);
        }
    }

    public void Save() => Ui(() =>
    {
        if (Available() && !profileOperation.Busy && deviceOperation.StartSave())
        {
            core.Submit(Client.Panel, "VSAVE");
            core.Submit(Client.Panel, "?FW");
        }
    });

    // Disconnect and application Exit share a priority shutdown request.
    // The dispatcher still owns endpoints and all physical-port writes.
    public void RequestShutdown()
    {
        shutdownRequested = true;
    }

    private void BeginShutdown()
    {
        if (!shutdownRequested || shutdownStarted)
        {
            return;
        }
        shutdownStarted = true;
        shutdownDeadline = clock.Elapsed.TotalMilliseconds + 5000;
        closing = true;
        StopEndpoints();
        if (core.Faulted || !core.Ready)
        {
            // No logger can have attached before the core was ready. If a
            // protocol fault occurred, do not inject speculative bytes.
            if (core.Faulted)
            {
                System.Diagnostics.Trace.WriteLine("SO2R Mini: cleanup unconfirmed; reset the Mini before reconnecting.");
            }
            stopping = true;
            return;
        }
        core.BeginShutdown();
        Report("Disconnecting; closing logger endpoints and releasing PTT…");
    }

    private void QuerySettings()
    {
        foreach (DeviceSetting setting in PanelSettings.All)
        {
            core.Submit(Client.Panel, "?" + setting.Name);
        }
    }

    private void ReceivePanel(string line)
    {
        if (resetting && !resetAcknowledged && line == "VRESET")
        {
            // Unlike VSAVE, VRESET itself is an EEPROM-complete fence.
            resetAcknowledged = true;
            profileOperation.Invalidate();
            values.Clear();
            if (!closing && !shutdownRequested)
            {
                deviceOperation.StartRefresh();
                QuerySettings();
                core.Submit(Client.Panel, "?TX");
                core.Submit(Client.Panel, "?RX");
            }
            return;
        }
        configurationTransfer.Reply(line);
        profileOperation.Reply(line);
        if (line == core.Firmware)
        {
            deviceOperation.SaveFenceReceived();
        }
        foreach (DeviceSetting setting in PanelSettings.All)
        {
            if (setting.TryRead(line, out int value))
            {
                values[setting.Name] = value;
                deviceOperation.SettingReply(setting, value);
                break;
            }
            if (line == "?" + setting.Name || line.StartsWith(setting.Name, StringComparison.Ordinal))
            {
                values.Remove(setting.Name);
                deviceOperation.SettingReply(setting, null);
                break;
            }
        }
    }

    private void StartEndpoints()
    {
        if (options.Mode == TransportMode.Manual || endpointStop != null || shutdownRequested)
        {
            return;
        }
        IClientListener first = null;
        IClientListener second = null;
        try
        {
            switch (options.Mode)
            {
                case TransportMode.Serial:
                    first = new SerialClientListener(options.OtrspPort, 9600);
                    second = new SerialClientListener(options.WinkeyPort, 1200);
                    break;
                case TransportMode.Tcp:
                    first = new TcpClientListener(options.OtrspTcpPort);
                    second = new TcpClientListener(options.WinkeyTcpPort);
                    break;
                case TransportMode.Pipes:
                    first = new WindowsPipeListener("OTRSP_DEVICE");
                    second = new WindowsPipeListener("WINKEY_DEVICE");
                    break;
            }
            endpointStop = new CancellationTokenSource();
            CancellationToken token = endpointStop.Token;
            bool serial = options.Mode == TransportMode.Serial;
            EndpointHost ot = new(Client.Otrsp, first, core, Post, s => Log("OTRSP", s), singleSession: serial);
            EndpointHost wk = new(Client.Winkey, second, core, Post, s => Log("WINKEY", s),
                (source, line) => { if (detailTrace) { Log(source, line); } }, singleSession: serial);
            otrsp = ot;
            winkey = wk;
            otTask = Task.Run(() => ot.RunAsync(token));
            wkTask = Task.Run(() => wk.RunAsync(token));
            endpointsStarting = serial;
            Report(options.Mode switch
            {
                TransportMode.Serial => "Opening serial logger endpoints…",
                TransportMode.Tcp => $"TCP listeners: {options.OtrspTcpPort} / {options.WinkeyTcpPort}.",
                _ => "Logger listeners enabled."
            });
        }
        catch (Exception ex)
        {
            first?.Dispose();
            second?.Dispose();
            endpointStop?.Dispose();
            endpointStop = null;
            endpointFailure = "Cannot open logger endpoints: " + ex.Message;
            Report(endpointFailure);
            RequestShutdown();
        }
    }

    private void StopEndpoints()
    {
        if (endpointStop == null || endpointsClosing)
        {
            return;
        }
        endpointStop.Cancel();
        otrsp?.CloseActive();
        winkey?.CloseActive();
        endpointsClosing = true;
        endpointsStarting = false;
        Report("Closing logger endpoints…");
    }

    private void ServiceEndpoints()
    {
        if (endpointStop == null)
        {
            return;
        }
        if (endpointsStarting && core.LoggerAttached && core.WinkeyAttached)
        {
            endpointsStarting = false;
            Report("Serial logger endpoints ready. Open the logger now.");
        }
        if (!endpointsClosing && (otTask.IsCompleted || wkTask.IsCompleted))
        {
            // The connection includes both logger endpoints. Do not leave
            // a half-open serial pair or a misleading manual connection.
            endpointFailure = "A logger endpoint stopped. Reconnect to the Mini.";
            Report(endpointFailure);
            RequestShutdown();
        }
        if (endpointsClosing && otTask.IsCompleted && wkTask.IsCompleted && !core.WinkeyRecovering)
        {
            endpointStop.Dispose();
            endpointStop = null;
            endpointsClosing = false;
            otrsp = null;
            winkey = null;
            Report("Logger endpoints closed.");
        }
    }

    private void Publish()
    {
        Volatile.Write(ref state, new PanelState(true, initialized && core.Ready, core.Faulted, core.Firmware, core.Tx, core.Rx,
            core.HasPot, core.LoggerAttached, core.WinkeyAttached, core.WinkeyRecovering, endpointStop != null,
            shutdownRequested || closing || endpointsStarting || endpointsClosing || !initialized, new Dictionary<string, int>(values), message,
            deviceOperation.Busy || profileOperation.Busy || MaintenanceBusy,
            !initialized ? "Reading device settings…" : resetting ? (resetAcknowledged ? "Reading factory settings…" : "Restoring factory settings…") :
                mappingOperation.Busy ? mappingOperation.Message : configurationTransfer.Busy ? configurationTransfer.Message : deviceOperation.Message,
            deviceOperation.Revision, profileOperation.Snapshot, MaintenanceAllowed(), MaintenanceBusy, core.ActualWpm, core.SpeedSource, protocolFailure ?? endpointFailure));
    }

    private void ReceiveMini(string line)
    {
        Log("MINI RX", line);
        int? previousWpm = core.ActualWpm;
        char? previousSource = core.SpeedSource;
        bool speedWrite = manualSpeed.InFlight;
        core.Receive(line);
        bool speedFinished = speedWrite && !deviceOperation.Busy &&
            (line.StartsWith("VSPEED", StringComparison.Ordinal) || line == "?VSPEED");
        // Publish the new readback before releasing the in-flight target.
        // A wheel step arriving during this handoff always has a valid base.
        // Retain B3X's immediate publication for normal speed reports.
        bool notifySpeed = !core.Faulted && !shutdownRequested &&
            (previousWpm != core.ActualWpm || previousSource != core.SpeedSource || speedFinished);
        if (notifySpeed) { Publish(); }
        if (speedFinished) { manualSpeed.Complete(deviceOperation.Message == "Ready"); }
        if (notifySpeed) { speedChanged(this); }
    }

    private void ReadMini(SerialPort port)
    {
        LineFramer framer = new(line => Post(() => ReceiveMini(line)), reason => Post(() => core.Fail(reason)));
        while (!stopping)
        {
            try
            {
                int value = port.ReadByte();
                if (value >= 0)
                {
                    framer.Feed((byte)value);
                }
            }
            catch (TimeoutException) { }
            catch (Exception ex)
            {
                if (!stopping)
                {
                    Post(() => core.Fail("Serial read failed: " + ex.Message));
                }
                return;
            }
        }
    }

    private void Run()
    {
        Thread reader = null;
        string outcome = "Disconnected";
        try
        {
            using SerialPort port = new(options.Mini, BridgeCore.MiniBaudRate, Parity.None, 8, StopBits.One)
            {
                Handshake = Handshake.None, DtrEnable = false, RtsEnable = false, ReadTimeout = 100, WriteTimeout = 500
            };
            port.Open();
            Thread.Sleep(2000);
            port.DiscardInBuffer();
            core = new BridgeCore(command =>
                {
                    Log("MINI TX", command);
                    port.Write(command + "\r");
                    if (command == "VSAVE" || command.StartsWith("VMSAVE", StringComparison.Ordinal) || command == "VPSAVE")
                    {
                        double now = clock.Elapsed.TotalMilliseconds;
                        saveUntil = now + 1500;
                        if (command == "VSAVE") { deviceOperation.SaveDispatched(now); }
                        profileOperation.Dispatched(command, now);
                    }
                },
                (client, line) =>
                {
                    Log(client.ToString().ToUpperInvariant(), line);
                    switch (client)
                    {
                        case Client.Panel: ReceivePanel(line); break;
                        case Client.Otrsp: otrsp?.Send(line); break;
                        case Client.Winkey: winkey?.Send(line); break;
                    }
                }, Report, extendedPanel: true);
            core.Start();
            reader = new Thread(() => ReadMini(port)) { IsBackground = true, Name = "Mini reader" };
            reader.Start();
            while (!stopping)
            {
                BeginShutdown();
                if (stopping) { break; }
                if (actions.TryTake(out Action action, 2))
                {
                    action();
                    for (int i = 0; i < 31 && actions.TryTake(out action); i++)
                    {
                        action();
                    }
                }
                // The request may have arrived while handling input.
                BeginShutdown();
                if (stopping) { break; }
                double now = clock.Elapsed.TotalMilliseconds;
                core.Pump(now);
                if (core.Faulted)
                {
                    outcome = message;
                    StopEndpoints();
                    stopping = true;
                    break;
                }
                if (!closing && core.Ready && !initialQueries)
                {
                    initialQueries = true;
                    core.EnableSpeedReports();
                    QuerySettings();
                }
                if (!closing && initialQueries && !initialized && core.IsIdle)
                {
                    initialized = true;
                    Report("Ready.");
                    // The chosen transport is part of the connection.
                    // In Serial mode, the operator starts the logger after
                    // both COM endpoints report ready.
                    StartEndpoints();
                }
                ServiceEndpoints();
                deviceOperation.Service(now);
                if (!closing)
                {
                    SubmitProfile(profileOperation.Service(now));
                    ServiceMaintenance(now);
                    ServiceManualSpeed();
                }
                if (closing && core.IsIdle && now >= saveUntil)
                {
                    if (endpointStop == null)
                    {
                        stopping = true;
                        break;
                    }
                    // The protocol cleanup is finished. Give cancellation
                    // time to close the endpoint workers, but report a
                    // bounded failure rather than wait forever for them.
                    if (now >= shutdownDeadline)
                    {
                        endpointFailure ??= "Logger endpoint shutdown timed out. Reset the Mini before reconnecting.";
                        Report(endpointFailure);
                        stopping = true;
                        break;
                    }
                }
                if (now - lastPublish >= 75)
                {
                    lastPublish = now;
                    Publish();
                }
            }
            if (core.Faulted)
            {
                outcome = protocolFailure ?? message;
            }
            else if (endpointFailure != null)
            {
                outcome = endpointFailure;
            }
            stopping = true;
            StopEndpoints();
            reader.Join(1000);
        }
        catch (Exception ex)
        {
            outcome = "Connection failed: " + ex.Message;
            Log("BRIDGE", outcome);
        }
        finally
        {
            stopping = true;
            manualSpeed.Complete(false);
            Interlocked.Exchange(ref configurationCompletion, null)?.TrySetException(
                new InvalidOperationException("Connection ended during configuration transfer. If importing, changes may be partial."));
            try
            {
                endpointStop?.Cancel();
                otrsp?.CloseActive();
                winkey?.CloseActive();
                try
                {
                    if (!Task.WaitAll(new[] { otTask, wkTask }, 1500))
                    {
                        if (!outcome.Contains("shutdown timed out", StringComparison.OrdinalIgnoreCase))
                        {
                            outcome += " Logger endpoint shutdown timed out. Reset the Mini before reconnecting.";
                        }
                        Log("BRIDGE", outcome);
                    }
                }
                catch (AggregateException) { }
                endpointStop?.Dispose();
            }
            catch (Exception ex)
            {
                outcome = "Endpoint shutdown failed: " + ex.Message;
                Log("BRIDGE", outcome);
            }
            finally
            {
                // Close the record after endpoint cleanup, without letting
                // an unresponsive disk keep the bridge connected or prevent Exit.
                Log("BRIDGE", $"Session ended {DateTimeOffset.Now:O}; {outcome}");
                if (!Diagnostics.Stop(endSession: true).Wait(1000))
                {
                    outcome += " Diagnostic recording still finishing.";
                }
                Volatile.Write(ref state, PanelState.Empty(outcome));
            }
        }
    }
}
