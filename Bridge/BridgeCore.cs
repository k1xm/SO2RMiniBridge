// Copyright (c) 2026 Paul Young, K1XM
// SPDX-License-Identifier: BSD-3-Clause
// See LICENSE for terms.
// SO2R Mini PC bridge, B2 bench checkpoint.
// All methods are called by one dispatcher thread. No CW timing is performed here.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

internal enum Client
{
    Panel,
    Otrsp,
    Winkey
}

internal sealed class BridgeCore
{
    public const int MiniBaudRate = 38400;

    private sealed class Request
    {
        public Client Client;
        public string Command;
        public int Session;
        public bool Query;
        public bool Maintenance;
        public bool Snapshot;
        public bool Cleanup;
        public string Expected;
    }

    private readonly Queue<Request> cleanup = new Queue<Request>();
    private readonly WinkeyBoundary boundary = new WinkeyBoundary();
    private readonly Queue<Request> queue = new Queue<Request>();
    private readonly Action<string> write;
    private readonly Action<Client, string> output;
    private readonly Action<string> diagnostic;
    private readonly bool extendedPanel;
    private Request pending;
    private string pendingEvent;
    private double deadline;
    private double nextWrite;
    private int otrspSession;
    private int winkeySession;
    private bool loggerTx;
    private bool loggerRx;
    private bool loggerFoot;
    private bool shuttingDown;

    // The GUI additionally requires a Manual connection, so no listener
    // can attach while a maintenance sequence is in progress.
    public bool CanMaintain => extendedPanel && Ready && !Faulted && !shuttingDown &&
        !LoggerAttached && !WinkeyAttached && !WinkeyRecovering;

    public bool TrySubmitMaintenance(string command)
    {
        if (!CanMaintain || !IsIdle || (command != "VRESET" && !RadioMapping.IsWrite(command)))
        {
            return false;
        }
        queue.Enqueue(new Request { Client = Client.Panel, Command = command, Query = command == "VRESET", Maintenance = true });
        return true;
    }

    // A validated configuration snapshot is restored only from a Manual
    // session. Let this path set a stored preset speed even on a pot unit;
    // it is not the ordinary operator speed control.
    public bool TrySubmitConfigurationBatch(string[] commands)
    {
        if (!CanMaintain || !IsIdle || commands.Length > 256 || Array.Exists(commands, command => !ConfigurationBackup.IsTransferCommand(command)))
        {
            return false;
        }
        foreach (string command in commands)
        {
            queue.Enqueue(new Request { Client = Client.Panel, Command = command, Query = command[0] == '?', Maintenance = true });
        }
        return true;
    }

    public bool IsIdle => pending == null && queue.Count == 0 && cleanup.Count == 0;
    public bool Ready { get; private set; }
    public bool WinkeyRecovering { get; private set; }
    public bool LoggerAttached { get; private set; }
    public bool WinkeyAttached { get; private set; }
    public bool Faulted { get; private set; }
    public string Tx { get; private set; }
    public string Rx { get; private set; }
    public string Foot { get; private set; }
    public string Firmware { get; private set; }
    public bool? HasPot { get; private set; }
    public int? ActualWpm { get; private set; }
    public char? SpeedSource { get; private set; }
    public bool SupportsSpeedReports => Ready;

    // One initial read and an opt-in event subscription. Not WinKey
    // traffic, and never a periodic query.
    public void EnableSpeedReports()
    {
        if (extendedPanel && Ready && !Faulted && !shuttingDown && SupportsSpeedReports)
        {
            Submit(Client.Panel, "?VWPM");
            Enqueue(Client.Panel, "EVWPM1", false);
        }
    }

    private static bool TryReadSpeed(string line, out int wpm)
    {
        wpm = 0;
        return line.Length == 7 && line.StartsWith("VWPM", StringComparison.Ordinal) &&
            line[6] is 'P' or 'L' or 'M' &&
            int.TryParse(line.AsSpan(4, 2), NumberStyles.None, CultureInfo.InvariantCulture, out wpm) &&
            wpm >= 5 && wpm <= 99;
    }

    public BridgeCore(Action<string> write, Action<Client, string> output, Action<string> diagnostic, bool extendedPanel = false)
    {
        this.write = write;
        this.output = output;
        this.diagnostic = diagnostic;
        this.extendedPanel = extendedPanel;
    }

    public void Start()
    {
        // All subscriptions on the physical connection belong to the bridge.
        // Establish version/capabilities and then obtain initial live state.
        Submit(Client.Panel, "?FW");
        Submit(Client.Panel, "?KT");
        Submit(Client.Panel, "?VAPI");
        Submit(Client.Panel, "?VCAP");
        Enqueue(Client.Panel, "ETX1", false);
        Enqueue(Client.Panel, "ERX1", false);
        Enqueue(Client.Panel, "ECR01", false);
        Enqueue(Client.Panel, "EKT1", false);
        Submit(Client.Panel, "?TX");
        Submit(Client.Panel, "?RX");
        Submit(Client.Panel, "?CR0");
    }

    public void SetLoggerAttached(bool attached)
    {
        if (LoggerAttached == attached || (attached && shuttingDown))
        {
            return;
        }
        LoggerAttached = attached;
        otrspSession++;
        loggerTx = false;
        loggerRx = false;
        loggerFoot = false;
        if (!attached && !Faulted)
        {
            // Release explicit host PTT before processing new client requests.
            Cleanup("X0");
        }
        diagnostic(attached ? "OTRSP client attached" : "OTRSP client detached");
    }

    public void SetWinkeyAttached(bool attached)
    {
        if (WinkeyAttached == attached || (attached && (Faulted || WinkeyRecovering || shuttingDown)))
        {
            return;
        }
        WinkeyAttached = attached;
        winkeySession++;
        if (!attached && !Faulted)
        {
            if (!boundary.AtBoundary)
            {
                // No safe byte sequence is known from this parser state.
                Fail("WinKey disconnected mid-command; reset the Mini");
                return;
            }
            // Drop old events, abort and restore operator configuration, then
            // verify subscriptions. No new WK client until the final fence.
            WinkeyRecovering = true;
            Cleanup("EKT0");
            Cleanup("KT0A0003");
            Cleanup("?EKT", "EKT0");
            Cleanup("EKT1");
            Cleanup("?EKT", "EKT1");
        }
        diagnostic(attached ? "Winkey sink attached" : "Winkey sink detached");
    }

    // Intentional application exit, not ordinary client detach/reconnect.
    // Preserve the in-flight response and any already scheduled cleanup.
    // Drop all ordinary commands that have not reached the Mini.
    public void BeginShutdown()
    {
        if (shuttingDown || Faulted)
        {
            return;
        }
        shuttingDown = true;
        queue.Clear();
        SetLoggerAttached(false);
        SetWinkeyAttached(false);
        if (!Faulted)
        {
            // Existing detach logic has released host PTT and cleaned up
            // WinKey, if attached. Release explicit PTT again after that
            // cleanup and verify the final state with a response fence.
            if (extendedPanel && SupportsSpeedReports) { Cleanup("EVWPM0"); }
            Cleanup("X0");
            Cleanup("?X", "X0");
        }
    }

    private void Cleanup(string command, string expected = null)
    {
        cleanup.Enqueue(new Request { Client = Client.Panel, Command = command, Query = command[0] == '?', Cleanup = true, Expected = expected });
    }

    private int Session(Client client)
    {
        return client == Client.Otrsp ? otrspSession : client == Client.Winkey ? winkeySession : 0;
    }

    private bool IsCurrent(Request request)
    {
        return request.Session == Session(request.Client) &&
            (request.Client != Client.Otrsp || LoggerAttached) &&
            (request.Client != Client.Winkey || WinkeyAttached);
    }

    private static bool IsRx(string s)
    {
        return s == "RX1" || s == "RX2" || s == "RX1S" || s == "RX2S" || s == "RX1R" || s == "RX2R";
    }

    private static bool IsRadioWrite(string s)
    {
        return s == "TX1" || s == "TX2" || IsRx(s) || s == "X0" || s == "X1";
    }

    // Operator configuration is independent of logger radio ownership.
    // Keep this allowlist narrow; mapping, restore and reset have other
    // effects and need their own qualification.
    private bool IsOperatorWrite(string s)
    {
        return s == "VECHO0" || s == "VECHO1" || s == "VSAVE" || (extendedPanel && (PanelSettings.IsWrite(s) || ProfileFields.IsWrite(s)));
    }

    private bool SpeedUnavailable(string command)
    {
        return extendedPanel && command.StartsWith("VSPEED", StringComparison.Ordinal) &&
            (WinkeyAttached || WinkeyRecovering || HasPot != false);
    }

    private static bool IsManagedSubscription(string s)
    {
        return s == "ETX0" || s == "ETX1" || s == "ERX0" || s == "ERX1" ||
            s == "ECR00" || s == "ECR01" || s == "EKT0" || s == "EKT1" || s == "EVWPM0" || s == "EVWPM1";
    }

    private void Enqueue(Client client, string command, bool query)
    {
        if (queue.Count >= 256)
        {
            Fail("Dispatcher queue full. Reinitialize the bench connection.");
            return;
        }
        queue.Enqueue(new Request { Client = client, Command = command, Query = query, Session = Session(client) });
    }

    public void Submit(Client client, string command)
    {
        if (Faulted || shuttingDown || client == Client.Winkey || (client == Client.Otrsp && !LoggerAttached))
        {
            diagnostic("Command declined: client unavailable.");
            return;
        }
        if (string.IsNullOrEmpty(command) || command.Length > 15 || !Regex.IsMatch(command, @"^[\x20-\x7E]+$"))
        {
            diagnostic("Invalid command: use 1–15 printable ASCII characters.");
            return;
        }

        // Raw KT is reserved for the binary WinKey endpoint. Native KT
        // logger mode is a separate future capability, not a second owner.
        if (command.StartsWith("KT", StringComparison.Ordinal) || command == "EKT0" || command == "EKT1" ||
            (client == Client.Otrsp && (command == "?KT" || command == "?EKT")))
        {
            if (client == Client.Otrsp && command[0] == '?')
            {
                Enqueue(client, command, true);
            }
            else
            {
                diagnostic("KT tunnel is managed by the bridge.");
            }
            return;
        }

        // VRESET is not a silent setter: successful execution sends an
        // untagged reply only after EEPROM persistence. Use the dedicated
        // maintenance path, never the ordinary panel or logger path.
        if (command == "VRESET")
        {
            diagnostic("VRESET requires the panel factory-reset operation.");
            return;
        }
        if (client == Client.Panel && IsRadioWrite(command) && LoggerAttached)
        {
            diagnostic("Manual radio control declined: logger owns SO2R.");
            return;
        }
        if (client == Client.Panel && SpeedUnavailable(command))
        {
            diagnostic("Speed setting declined: the pot or WinKey owns speed.");
            return;
        }
        if (client == Client.Panel && IsManagedSubscription(command))
        {
            diagnostic("Physical event subscriptions are managed by the bridge.");
            return;
        }
        if (client == Client.Panel && IsOperatorWrite(command) && WinkeyRecovering)
        {
            diagnostic("Operator setting declined: wait for WinKey cleanup.");
            return;
        }
        if (client == Client.Panel && command[0] != '?' && !IsRadioWrite(command) && !IsOperatorWrite(command))
        {
            diagnostic("Panel command is not in the supported command set.");
            return;
        }
        Enqueue(client, command, command[0] == '?');
    }

    public void SubmitWinkey(byte[] bytes)
    {
        if (Faulted || shuttingDown || !WinkeyAttached)
        {
            diagnostic("WinKey input declined: no active sink.");
            return;
        }
        for (int offset = 0; offset < bytes.Length; offset += 6)
        {
            string command = "KT";
            int end = Math.Min(bytes.Length, offset + 6);
            for (int i = offset; i < end; i++)
            {
                command += bytes[i].ToString("X2", CultureInfo.InvariantCulture);
            }
            if (Faulted)
            {
                return;
            }
            Enqueue(Client.Winkey, command, false);
        }
    }

    private bool HandleLoggerSubscription(Request request)
    {
        // Invoked at dispatch time, not at submission time, so enable,
        // disable, query, and ordinary radio commands keep their order.
        switch (request.Command)
        {
            // Live WPM reports are reserved for the panel, not the logger.
            case "?EVWPM": output(Client.Otrsp, SupportsSpeedReports ? "EVWPM0" : "?EVWPM"); return true;
            case "EVWPM0":
            case "EVWPM1": return true;
            case "?ETX": output(Client.Otrsp, loggerTx ? "ETX1" : "ETX0"); return true;
            case "?ERX": output(Client.Otrsp, loggerRx ? "ERX1" : "ERX0"); return true;
            case "?ECR0": output(Client.Otrsp, loggerFoot ? "ECR01" : "ECR00"); return true;
            case "?KT":
            case "?EKT": output(Client.Otrsp, request.Command); return true;
            case "ETX0": loggerTx = false; return true;
            case "ERX0": loggerRx = false; return true;
            case "ECR00": loggerFoot = false; return true;
            // A real query is a response fence. A spontaneous event must
            // never accidentally satisfy the logger's subscription request.
            case "ETX1": request.Command = "?TX"; break;
            case "ERX1": request.Command = "?RX"; break;
            case "ECR01": request.Command = "?CR0"; break;
            default: return false;
        }
        request.Query = request.Snapshot = true;
        return false;
    }

    public void Pump(double now)
    {
        if (Faulted)
        {
            return;
        }
        if (pending != null)
        {
            if (now >= deadline)
            {
                Fail(pending.Command == "VRESET" ?
                    "Factory reset not confirmed; it may have completed. Release paddles/footswitch and reconnect." :
                    "Timed out waiting for " + pending.Command + "; reply ownership is no longer certain.");
            }
            return;
        }
        if (now < nextWrite)
        {
            return;
        }
        while (cleanup.Count != 0 || queue.Count != 0)
        {
            Request request = cleanup.Count != 0 ? cleanup.Dequeue() : queue.Dequeue();
            if (!IsCurrent(request))
            {
                continue;
            }
            if (request.Maintenance && !CanMaintain)
            {
                Fail("Maintenance ownership changed before dispatch.");
                return;
            }
            if (!request.Cleanup && request.Client == Client.Panel && LoggerAttached && IsRadioWrite(request.Command))
            {
                diagnostic("Queued panel command declined after logger takeover.");
                continue;
            }
            if (!request.Cleanup && request.Client == Client.Panel && IsOperatorWrite(request.Command) && WinkeyRecovering)
            {
                diagnostic("Queued operator setting declined during WinKey cleanup.");
                continue;
            }
            if (!request.Cleanup && !request.Maintenance && request.Client == Client.Panel && SpeedUnavailable(request.Command))
            {
                diagnostic("Queued speed setting declined after WinKey takeover.");
                continue;
            }
            if (request.Client == Client.Otrsp && HandleLoggerSubscription(request))
            {
                continue;
            }
            // Physical Mini UART serialization at 8N1. Do not intentionally
            // build up a large backlog in the OS serial transmit buffer.
            nextWrite = now + (request.Command.Length + 1) * 10000.0 / MiniBaudRate;
            // The enable command has an event-form response. Wait for
            // the snapshot before processing a following disable/query.
            pendingEvent = request.Command == "ETX1" ? "TX" :
                request.Command == "ERX1" ? "RX" :
                request.Command == "ECR01" ? "CR0" : null;
            if (request.Query || pendingEvent != null)
            {
                pending = request;
                deadline = now + (request.Command == "VRESET" ? 3000 : 2000);
            }
            try
            {
                write(request.Command);
                if (request.Command.StartsWith("KT", StringComparison.Ordinal))
                {
                    foreach (byte value in Convert.FromHexString(request.Command.Substring(2)))
                    {
                        boundary.Feed(value);
                    }
                }
            }
            catch (Exception ex)
            {
                Fail("Serial write failed: " + ex.Message);
            }
            return;
        }
    }

    private static bool Matches(string query, string line)
    {
        // Firmware echoes unknown queries. This is a legitimate response.
        if (query == line)
        {
            return true;
        }
        switch (query)
        {
            case "?VWPM": return TryReadSpeed(line, out _);
            case "?FW": return Regex.IsMatch(line, @"^[0-9]+\.[0-9]+[A-Za-z0-9.\-]*$");
            case "?NAME": return line == "SO2R Mini";
            case "?TX": return line == "TX1" || line == "TX2";
            case "?RX": return IsRx(line);
            case "?X": return line == "X0" || line == "X1";
            case "?KT": return line == "KT";
            case "?VAPI": return line.StartsWith("VAPI", StringComparison.Ordinal);
            case "?VCAP": return line.StartsWith("VCAP", StringComparison.Ordinal);
            case "?CR0": return line == "CR00" || line == "CR01";
            case "?ECR0": return line == "ECR00" || line == "ECR01";
            case "?ETX": return line == "ETX0" || line == "ETX1";
            case "?ERX": return line == "ERX0" || line == "ERX1";
            case "?EKT": return line == "EKT0" || line == "EKT1";
            case "VRESET": return false; // exact match handled above
            case "?MAP1": return line == "MAP11" || line == "MAP12";
            case "?MAP2": return line == "MAP21" || line == "MAP22";
            default: return query.Length > 1 && line.StartsWith(query.Substring(1), StringComparison.Ordinal);
        }
    }

    private void UpdateState(string line)
    {
        if (line == "TX1" || line == "TX2")
        {
            Tx = line;
        }
        else if (IsRx(line))
        {
            Rx = line;
        }
        else if (line == "CR00" || line == "CR01")
        {
            Foot = line;
        }
        else if (FirmwareCompatibility.TryCapabilities(line, out uint capabilities))
        {
            HasPot = (capabilities & FirmwareCompatibility.CAP_SPEED_POT) != 0;
        }
        else if (TryReadSpeed(line, out int wpm))
        {
            ActualWpm = wpm;
            SpeedSource = line[6];
        }
    }

    public void Receive(string line)
    {
        if (Faulted)
        {
            return;
        }
        if (line.StartsWith("$", StringComparison.Ordinal))
        {
            string state = line.Substring(1);
            if (state.StartsWith("KT", StringComparison.Ordinal))
            {
                if (!Regex.IsMatch(state, "^KT[0-9A-F]{2}$"))
                {
                    Fail("Malformed KT event.");
                    return;
                }
                if (WinkeyAttached)
                {
                    output(Client.Winkey, state.Substring(2));
                }
                return;
            }
            if (pending != null && pendingEvent != null &&
                ((pendingEvent == "TX" && (state == "TX1" || state == "TX2")) ||
                 (pendingEvent == "RX" && IsRx(state)) ||
                 (pendingEvent == "CR0" && (state == "CR00" || state == "CR01"))))
            {
                pending = null;
                pendingEvent = null;
            }
            UpdateState(state);
            output(Client.Panel, line);
            if (LoggerAttached &&
                ((loggerTx && (state == "TX1" || state == "TX2")) ||
                 (loggerRx && IsRx(state)) ||
                 (loggerFoot && (state == "CR00" || state == "CR01"))))
            {
                output(Client.Otrsp, line);
            }
            return;
        }
        if (pending == null || pendingEvent != null || !Matches(pending.Command, line))
        {
            Fail("Unexpected response: " + line);
            return;
        }
        Request request = pending;
        pending = null;
        if (request.Client == Client.Panel &&
            ((request.Command == "?FW" && line == "?FW") ||
             (request.Command == "?KT" && line != "KT") ||
             (request.Command == "?VAPI" && !FirmwareCompatibility.SupportsApi(line)) ||
             (request.Command == "?VCAP" && !FirmwareCompatibility.TryCapabilities(line, out _))))
        {
            Fail(FirmwareCompatibility.Requirement);
            return;
        }
        UpdateState(line);
        if (request.Command == "?FW" && line != "?FW")
        {
            Firmware = line;
        }
        if (request.Cleanup)
        {
            // The first query follows EKT0 and host close; the second
            // follows EKT1. Pending old events are discarded while detached.
            if (request.Expected != null && line != request.Expected)
            {
                Fail("Unexpected cleanup response: " + line);
            }
            else if (request.Command == "?EKT" && line == "EKT1")
            {
                WinkeyRecovering = false;
                diagnostic("WinKey cleanup complete; ready for a new host.");
            }
            else if (request.Command == "?X")
            {
                diagnostic("Shutdown host PTT release confirmed.");
            }
            return;
        }
        if (request.Snapshot)
        {
            if (line == request.Command)
            {
                Fail("Mini did not answer subscription query.");
                return;
            }
            if (IsCurrent(request))
            {
                switch (request.Command)
                {
                    case "?TX": loggerTx = true; break;
                    case "?RX": loggerRx = true; break;
                    case "?CR0": loggerFoot = true; break;
                }
                output(Client.Otrsp, "$" + line);
            }
            return;
        }
        if (!Ready && request.Client == Client.Panel && request.Command == "?CR0")
        {
            if (line != "CR00" && line != "CR01")
            {
                Fail("Initial footswitch query not supported.");
                return;
            }
            Ready = true;
            diagnostic("Mini initialized.");
        }
        if (IsCurrent(request))
        {
            output(request.Client, line);
        }
    }

    public void Fail(string message)
    {
        if (Faulted)
        {
            return;
        }
        Faulted = true;
        queue.Clear();
        cleanup.Clear();
        Ready = false;
        pending = null;
        Tx = null;
        Rx = null;
        Foot = null;
        Firmware = null;
        HasPot = null;
        ActualWpm = null;
        SpeedSource = null;
        diagnostic("FAULT: " + message + " Stop and reconnect; no further commands will be sent.");
    }
}
