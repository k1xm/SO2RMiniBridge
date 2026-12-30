// Copyright (c) 2026 Paul Young, K1XM
// SPDX-License-Identifier: BSD-3-Clause
// See LICENSE for terms.
// B2F is a diagnostic bench harness, not the production bridge application.
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO.Ports;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

internal static class Program
{
    private static readonly Stopwatch clock = Stopwatch.StartNew();
    private static readonly BlockingCollection<Action> actions = new BlockingCollection<Action>(2048);
    // Do not block the transport threads on console output. Only diagnostic
    // records may be dropped, and the dispatcher explicitly reports that.
    private static readonly BlockingCollection<(double Time, string Source, string Text)> transportTrace =
        new BlockingCollection<(double, string, string)>(4096);
    private static int droppedTrace;
    private static volatile bool stopping;
    private static bool simulated;

    private static void Print(string source, string text)
    {
        Console.WriteLine("{0,10:F1} {1,-11} {2}", clock.Elapsed.TotalMilliseconds, source, text);
    }

    private static void TraceWinkey(string source, string text)
    {
        if (!transportTrace.TryAdd((clock.Elapsed.TotalMilliseconds, source, text)))
        {
            Interlocked.Increment(ref droppedTrace);
        }
    }

    private static void DrainTrace(int limit)
    {
        for (int i = 0; i < limit && transportTrace.TryTake(out var entry); i++)
        {
            Console.WriteLine("{0,10:F1} {1,-11} {2}", entry.Time, entry.Source, entry.Text);
        }
        int dropped = Interlocked.Exchange(ref droppedTrace, 0);
        if (dropped != 0)
        {
            Print("WK TRACE", "Dropped " + dropped + " diagnostic records (not protocol bytes).");
        }
    }

    private static void ReadSerial(SerialPort port, BridgeCore core)
    {
        LineFramer framer = new LineFramer(
            line => Post(() => { Print("MINI RX", line); core.Receive(line); }),
            reason => Post(() => core.Fail(reason)));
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
            catch (TimeoutException)
            {
                // Allows orderly thread exit when idle.
            }
            catch (Exception ex)
            {
                if (!stopping)
                {
                    Post(() => core.Fail("Serial read failed: " + ex.Message));
                }
                break;
            }
        }
    }

    private static void Post(Action action)
    {
        // The reader must never silently drop a response. B1 backpressures
        // the producer instead of permitting incorrect reply ownership.
        while (!stopping && !actions.TryAdd(action, 100))
        {
        }
    }

    private static byte[] ParseHex(string text)
    {
        text = text.Replace(" ", "").Replace("\t", "");
        if (text.Length == 0 || (text.Length & 1) != 0 || text.Length > 1536)
        {
            throw new FormatException("Enter an even number of hexadecimal digits (up to 768 bytes).");
        }
        byte[] bytes = new byte[text.Length / 2];
        for (int i = 0; i < bytes.Length; i++)
        {
            bytes[i] = byte.Parse(text.Substring(i * 2, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
        }
        return bytes;
    }

    private static void Help()
    {
        Console.WriteLine(@"Commands:
  ui ?TX                 Panel query (or a manual command, e.g. ui RX1S)
  ui VECHO0|VECHO1       Set late/early echo (stop CQ first)
  ui VSAVE              Save current Mini configuration (stop CQ first)
  logger on|off          Attach/detach simulated OTRSP client (--console only)
  otrsp ?TX              OTRSP client command (enable logger first)
  wk on|off              Attach/detach simulated binary WinKey sink (--console only)
  wk 00 02               Send binary WinKey bytes (enable wk first)
  serial on|off          Enable/disable serial logger endpoints (--serial only)
  state                  Display confirmed Mini state
  quit                   Exit (first close the WinKey host and release PTT)
  help                   Show this list");
    }

    private static void ReadConsole(BridgeCore core, Action<bool> serialMode)
    {
        while (!stopping)
        {
            string line = Console.ReadLine();
            if (line == null)
            {
                Post(() => stopping = true);
                break;
            }
            string text = line.Trim();
            if (text.Length == 0)
            {
                continue;
            }
            int split = text.IndexOf(' ');
            string verb = (split < 0 ? text : text.Substring(0, split)).ToLowerInvariant();
            string arg = split < 0 ? "" : text.Substring(split + 1).Trim();
            switch (verb)
            {
                case "logger":
                    if (!simulated) { Print("INPUT", "Real transports own client attachment."); break; }
                    if (arg == "on" || arg == "off")
                    {
                        Post(() => { if (core.Ready) { core.SetLoggerAttached(arg == "on"); } else { Print("INPUT", "Wait for initialization."); } });
                    }
                    else
                    {
                        Print("INPUT", "Use logger on or logger off");
                    }
                    break;
                case "ui":
                    Post(() => { if (core.Ready) { core.Submit(Client.Panel, arg); } else { Print("INPUT", "Wait for initialization."); } });
                    break;
                case "otrsp":
                    if (!simulated) { Print("INPUT", "Use the real OTRSP endpoint."); break; }
                    Post(() => core.Submit(Client.Otrsp, arg));
                    break;
                case "wk":
                    if (!simulated) { Print("INPUT", "Use the real WinKey endpoint."); break; }
                    if (arg == "on" || arg == "off")
                    {
                        Post(() => { if (core.Ready) { core.SetWinkeyAttached(arg == "on"); } else { Print("INPUT", "Wait for initialization."); } });
                    }
                    else
                    {
                        try
                        {
                            byte[] bytes = ParseHex(arg);
                            Post(() => core.SubmitWinkey(bytes));
                        }
                        catch (FormatException ex)
                        {
                            Print("INPUT", ex.Message);
                        }
                    }
                    break;
                case "serial":
                    if (serialMode == null || (arg != "on" && arg != "off"))
                    {
                        Print("INPUT", "Use serial on or serial off in --serial mode.");
                    }
                    else
                    {
                        Post(() => serialMode(arg == "on"));
                    }
                    break;
                case "state":
                    Post(() => Print("STATE", string.Format("FW={0}, HasPot={1}, TX={2}, RX={3}, FOOT={4}, OTRSP={5}, WK sink={6}, fault={7}, ready={8}, WK cleanup={9}",
                        core.Firmware ?? "?", core.HasPot.HasValue ? (core.HasPot.Value ? "1" : "0") : "?",
                        core.Tx ?? "?", core.Rx ?? "?", core.Foot ?? "?", core.LoggerAttached, core.WinkeyAttached, core.Faulted, core.Ready, core.WinkeyRecovering)));
                    break;
                case "help":
                    Help();
                    break;
                case "quit":
                    Post(() =>
                    {
                        if (!core.Faulted && (core.LoggerAttached || core.WinkeyAttached || core.WinkeyRecovering))
                        {
                            Print("INPUT", "Disconnect both clients and wait for WinKey cleanup before quit.");
                        }
                        else
                        {
                            stopping = true;
                        }
                    });
                    break;
                default:
                    Print("INPUT", "Unknown command; enter help.");
                    break;
            }
        }
    }

    private static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--transport-test")
        {
            return TransportTests.Run().GetAwaiter().GetResult();
        }
        if (args.Length > 0 && args[0] == "--preferences-test")
        {
            if (args.Length == 2 && int.TryParse(args[1], out int count) && count > 0)
            {
                return BridgeTests.RunPreferences(count);
            }
            Console.WriteLine("Usage: --preferences-test COUNT (positive integer)");
            return 1;
        }
        if (args.Length == 1 && args[0] == "--selftest")
        {
            return BridgeTests.Run();
        }
        if (args.Length == 4 && args[0] == "--serial-test" && int.TryParse(args[3], out int baud) && (baud == 9600 || baud == 1200))
        {
            return TransportTests.RunSerial(args[1], args[2], baud).GetAwaiter().GetResult();
        }
        bool serial = args.Length == 4 && args[1] == "--serial";
        bool other = args.Length == 1 || (args.Length == 2 && (args[1] == "--tcp" || args[1] == "--pipes" || args[1] == "--console"));
        if (!serial && !other)
        {
            Console.WriteLine("Usage: SO2RMiniBridge COM40 [--console | --tcp | --pipes | --serial COM15 COM16] | --selftest | --transport-test | --serial-test COM15 COM5 9600");
            Console.WriteLine("Ports: " + string.Join(", ", SerialPort.GetPortNames()));
            return 1;
        }
        string mode = args.Length >= 2 ? args[1] : "--console";
        if (serial)
        {
            // Two idle serial readers may occupy worker threads. Leave room
            // for writes and continuations even on a low-core bench PC.
            ThreadPool.GetMinThreads(out int workers, out int completionPorts);
            if (workers < 8)
            {
                ThreadPool.SetMinThreads(8, completionPorts);
            }
        }
        if (serial && (string.Equals(args[0], args[2], StringComparison.OrdinalIgnoreCase) ||
            string.Equals(args[0], args[3], StringComparison.OrdinalIgnoreCase) ||
            string.Equals(args[2], args[3], StringComparison.OrdinalIgnoreCase)))
        {
            Console.Error.WriteLine("The Mini, OTRSP and WinKey must use three different ports.");
            return 1;
        }
        simulated = mode == "--console";
        if (mode == "--pipes" && !OperatingSystem.IsWindows())
        {
            Console.Error.WriteLine("Windows named pipes are not supported on this OS.");
            return 1;
        }
        Console.WriteLine("B2F DIAGNOSTIC BENCH ONLY — disconnect radio CW/PTT cables before starting.");
        Console.WriteLine("Reset the Mini to an idle state before opening its port.");
        using (SerialPort port = new SerialPort(args[0], BridgeCore.MiniBaudRate, Parity.None, 8, StopBits.One))
        {
            port.Handshake = Handshake.None;
            port.DtrEnable = false;
            port.RtsEnable = false;
            port.ReadTimeout = 100;
            port.WriteTimeout = 500;
            try
            {
                port.Open();
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.Message);
                return 1;
            }
            // Some USB serial adapters can reset the board when opened.
            Thread.Sleep(2000);
            port.DiscardInBuffer();
            EndpointHost otrsp = null;
            EndpointHost winkey = null;
            using CancellationTokenSource transportStop = new CancellationTokenSource();
            BridgeCore core = new BridgeCore(
                command => { Print("MINI TX", command); port.Write(command + "\r"); },
                (client, response) =>
                {
                    Print(client.ToString().ToUpperInvariant(), response);
                    if (client == Client.Otrsp) { otrsp?.Send(response); }
                    if (client == Client.Winkey) { winkey?.Send(response); }
                },
                message => Print("BRIDGE", message));
            Task otrspTask = Task.CompletedTask;
            Task winkeyTask = Task.CompletedTask;
            CancellationTokenSource serialStop = null;

            // All session changes happen on the dispatcher (except the
            // initial startup, before the dispatcher starts).
            bool StartSerial()
            {
                if (serialStop != null)
                {
                    if (!serialStop.IsCancellationRequested || !otrspTask.IsCompleted || !winkeyTask.IsCompleted)
                    {
                        Print("INPUT", "Serial already enabled or still closing; wait before enabling.");
                        return false;
                    }
                    serialStop.Dispose();
                    serialStop = null;
                }
                if (core.Faulted || core.WinkeyRecovering)
                {
                    Print("INPUT", "Wait for cleanup; reset/restart if faulted.");
                    return false;
                }
                IClientListener first = null;
                IClientListener second = null;
                try
                {
                    first = new SerialClientListener(args[2], 9600);
                    second = new SerialClientListener(args[3], 1200);
                    serialStop = CancellationTokenSource.CreateLinkedTokenSource(transportStop.Token);
                    CancellationToken token = serialStop.Token;
                    EndpointHost ot = new EndpointHost(Client.Otrsp, first, core, Post, message => Print("OTRSP", message), singleSession: true);
                    EndpointHost wk = new EndpointHost(Client.Winkey, second, core, Post, message => Print("WINKEY", message), TraceWinkey, singleSession: true);
                    otrsp = ot;
                    winkey = wk;
                    otrspTask = Task.Run(() => ot.RunAsync(token));
                    winkeyTask = Task.Run(() => wk.RunAsync(token));
                    Print("BRIDGE", $"Serial enabled: {args[2]} OTRSP 9600 8N1; {args[3]} WinKey 1200 8N1. Explicit logger ownership.");
                    Print("BRIDGE", "Wait for both endpoint attachments before opening DXLog.");
                    return true;
                }
                catch (Exception ex)
                {
                    first?.Dispose();
                    second?.Dispose();
                    serialStop?.Dispose();
                    serialStop = null;
                    Print("BRIDGE", "Cannot open serial endpoints: " + ex.Message);
                    return false;
                }
            }

            void StopSerial()
            {
                if (serialStop == null || serialStop.IsCancellationRequested)
                {
                    return;
                }
                serialStop.Cancel();
                otrsp?.CloseActive();
                winkey?.CloseActive();
                Print("BRIDGE", "Serial disabled; wait for WinKey cleanup before manual control or re-enable.");
            }

            void SetSerialMode(bool enabled)
            {
                if (enabled)
                {
                    if (!core.Ready)
                    {
                        Print("INPUT", "Wait for initialization.");
                        return;
                    }
                    StartSerial();
                }
                else
                {
                    StopSerial();
                }
            }

            if (serial)
            {
                if (!StartSerial())
                {
                    return 1;
                }
                Print("BRIDGE", "WinKey transport trace enabled. Close DXLog before serial off; closing DXLog alone does not detach serial endpoints.");
            }
            else if (!simulated)
            {
                try
                {
                    IClientListener first = mode == "--tcp" ? new TcpClientListener(17701) : new WindowsPipeListener("OTRSP_DEVICE");
                    IClientListener second;
                    try
                    {
                        second = mode == "--tcp" ? new TcpClientListener(17702) : new WindowsPipeListener("WINKEY_DEVICE");
                    }
                    catch
                    {
                        first.Dispose();
                        throw;
                    }
                    otrsp = new EndpointHost(Client.Otrsp, first, core, Post, message => Print("OTRSP", message));
                    winkey = new EndpointHost(Client.Winkey, second, core, Post, message => Print("WINKEY", message), TraceWinkey);
                    otrspTask = Task.Run(() => otrsp.RunAsync(transportStop.Token));
                    winkeyTask = Task.Run(() => winkey.RunAsync(transportStop.Token));
                    Print("BRIDGE", mode == "--tcp" ? "Loopback TCP 17701 (OTRSP), 17702 (WinKey)" : "Pipes OTRSP_DEVICE, WINKEY_DEVICE (current Windows user only)");
                    Print("BRIDGE", "WinKey transport trace enabled: WK READ WAIT / WK READ / WK WRITE START / WK WRITE DONE.");
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine("Cannot start endpoints: " + ex.Message);
                    return 1;
                }
            }
            Console.CancelKeyPress += (sender, e) => { e.Cancel = true; stopping = true; };
            Thread reader = new Thread(() => ReadSerial(port, core)) { IsBackground = true, Name = "Mini reader" };
            Thread console = new Thread(() => ReadConsole(core, serial ? (Action<bool>)SetSerialMode : null)) { IsBackground = true, Name = "Bench input" };
            core.Start();
            reader.Start();
            Help();
            console.Start();
            while (!stopping)
            {
                Action action;
                if (actions.TryTake(out action, 2))
                {
                    action();
                    // Avoid starving dispatch while many lines arrive.
                    for (int i = 0; i < 31 && actions.TryTake(out action); i++)
                    {
                        action();
                    }
                }
                if (!stopping)
                {
                    core.Pump(clock.Elapsed.TotalMilliseconds);
                    if (serial && serialStop != null && !serialStop.IsCancellationRequested &&
                        (otrspTask.IsCompleted || winkeyTask.IsCompleted))
                    {
                        Print("BRIDGE", "Serial endpoint ended; disabling both endpoints. Close logger before re-enabling.");
                        StopSerial();
                    }
                    if (core.Faulted)
                    {
                        otrsp?.CloseActive();
                        winkey?.CloseActive();
                        transportStop.Cancel();
                    }
                }
                DrainTrace(32);
            }
            // Bench shutdown requires closing logger connections and
            // observing cleanup before quit; do not pretend this is an
            // emergency transmit interlock.
            transportStop.Cancel();
            otrsp?.CloseActive();
            winkey?.CloseActive();
            try { Task.WaitAll(new[] { otrspTask, winkeyTask }, 1000); }
            catch (AggregateException) { }
            serialStop?.Dispose();
            reader.Join(1000);
            DrainTrace(int.MaxValue);
        }
        return 0;
    }
}
