// Copyright (c) 2026 Paul Young, K1XM
// SPDX-License-Identifier: BSD-3-Clause
// See LICENSE for terms.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

internal static class BridgeTests
{
    private sealed class Fixture
    {
        public readonly List<string> Sent = new List<string>();
        public readonly List<string> Received = new List<string>();
        public readonly List<string> Diagnostics = new List<string>();
        public readonly BridgeCore Core;
        private double now;

        public Fixture(bool extendedPanel = false)
        {
            Core = new BridgeCore(Sent.Add, (client, line) => Received.Add(client + ":" + line), Diagnostics.Add, extendedPanel);
        }

        public void Step(double advance = 30)
        {
            now += advance;
            Core.Pump(now);
        }

        public void ExpectSent(params string[] expected)
        {
            Equal(Sent, expected, "wire output");
            Sent.Clear();
        }

        public void ExpectReceived(params string[] expected)
        {
            Equal(Received, expected, "client output");
            Received.Clear();
        }
    }

    private static void Equal(List<string> actual, string[] expected, string description)
    {
        if (string.Join("|", actual) != string.Join("|", expected))
        {
            throw new Exception(description + ": expected [" + string.Join(", ", expected) + "] got [" + string.Join(", ", actual) + "]");
        }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new Exception(message);
        }
    }

    private static void InitialSubscriptions()
    {
        InitialSubscriptionsFor("0.9-dev18");
        InitialSubscriptionsFor("1.2.3", capabilities: "VCAP80000000");
        InitialSubscriptionsFor("9.0-future", capabilities: "VCAPFFFFFFFF");
        foreach (string invalid in new[] { "?VAPI", "VAPI0", "VAPI2", "VAPI01" })
        {
            Fixture f = new Fixture();
            f.Core.Start();
            f.Step(); f.ExpectSent("?FW"); f.Core.Receive("0.9-dev18");
            f.Step(); f.ExpectSent("?KT"); f.Core.Receive("KT");
            f.Step(); f.ExpectSent("?VAPI"); f.Core.Receive(invalid);
            Assert(f.Core.Faulted && !f.Core.Ready, "unsupported API rejected");
        }
        foreach (string invalid in new[] { "?VCAP", "VCAP1", "VCAP0000000a", "VCAP000000000", "VCAP0000000G" })
        {
            Fixture f = new Fixture();
            f.Core.Start();
            f.Step(); f.ExpectSent("?FW"); f.Core.Receive("0.9-dev18");
            f.Step(); f.ExpectSent("?KT"); f.Core.Receive("KT");
            f.Step(); f.ExpectSent("?VAPI"); f.Core.Receive("VAPI1");
            f.Step(); f.ExpectSent("?VCAP"); f.Core.Receive(invalid);
            Assert(f.Core.Faulted && !f.Core.Ready, "invalid capability rejected");
        }
    }

    private static Fixture InitialSubscriptionsFor(string version, bool extendedPanel = false, string capabilities = "VCAP00000001")
    {
        Fixture f = new Fixture(extendedPanel);
        f.Core.Start();
        f.Step(); f.ExpectSent("?FW");
        f.Core.Receive(version);
        f.Step(); f.ExpectSent("?KT");
        f.Core.Receive("KT");
        f.Step(); f.ExpectSent("?VAPI");
        f.Core.Receive("VAPI1");
        f.Step(); f.ExpectSent("?VCAP");
        f.Core.Receive(capabilities);
        f.Step(); f.ExpectSent("ETX1");
        f.Core.Receive("$TX2");
        f.Step(); f.ExpectSent("ERX1");
        f.Core.Receive("$RX2");
        f.Step(); f.ExpectSent("ECR01");
        f.Core.Receive("$CR00");
        f.Step(); f.ExpectSent("EKT1");
        f.Step(); f.ExpectSent("?TX");
        f.Core.Receive("TX2");
        f.Step(); f.ExpectSent("?RX");
        f.Core.Receive("RX2");
        f.Step(); f.ExpectSent("?CR0");
        f.Core.Receive("CR00");
        f.ExpectReceived("Panel:" + version, "Panel:KT", "Panel:VAPI1", "Panel:" + capabilities, "Panel:$TX2", "Panel:$RX2", "Panel:$CR00",
            "Panel:TX2", "Panel:RX2", "Panel:CR00");
        Assert(f.Core.HasPot == ((capabilities[^1] == '1') || capabilities[^1] == 'F') && f.Core.Tx == "TX2" && f.Core.Rx == "RX2", "initial state");
        return f;
    }

    private static void SpeedReporting()
    {
        SpeedReportingFor("0.9-dev18");
        SpeedReportingFor("1.2.3");
    }

    private static void SpeedReportingFor(string version)
    {
        Fixture f = InitialSubscriptionsFor(version, true);
        Assert(f.Core.CanMaintain, "firmware keeps existing maintenance features");
        f.Core.EnableSpeedReports();
        f.Step(); f.ExpectSent("?VWPM");
        f.Core.Receive("VWPM25P");
        f.ExpectReceived("Panel:VWPM25P");
        Assert(f.Core.ActualWpm == 25 && f.Core.SpeedSource == 'P', "initial normal speed");
        f.Step(); f.ExpectSent("EVWPM1");
        f.Core.SetLoggerAttached(true);
        f.Core.Submit(Client.Otrsp, "EVWPM0");
        f.Core.Submit(Client.Otrsp, "?EVWPM");
        f.Core.Submit(Client.Otrsp, "?TX");
        f.Step(); f.ExpectSent("?TX");
        f.ExpectReceived("Otrsp:EVWPM0");
        f.Core.Receive("$VWPM32L");
        f.ExpectReceived("Panel:$VWPM32L");
        Assert(f.Core.ActualWpm == 32 && f.Core.SpeedSource == 'L', "event updates panel");
        f.Core.Receive("$VWPM00L");
        f.ExpectReceived("Panel:$VWPM00L");
        Assert(f.Core.ActualWpm == 32, "invalid event does not change speed");
        f.Core.Receive("TX2");
        f.ExpectReceived("Otrsp:TX2");
        f.Step(); f.ExpectSent();
        f.Core.SetWinkeyAttached(true);
        f.Core.Receive("$KT4B");
        f.ExpectReceived("Winkey:4B");
        
        {
            foreach (string status in new[] { "C6", "C2", "C0", "C6", "C4", "C0" })
            {
                f.Core.Receive("$KT" + status);
                f.ExpectReceived("Winkey:" + status);
            }
        }
        f.Core.Receive("$VWPM05P");
        f.ExpectReceived("Panel:$VWPM05P");
        Assert(f.Core.ActualWpm == 5 && f.Core.SpeedSource == 'P', "host may delegate to pot");
        Assert(!f.Core.Faulted, "speed event independent of WinKey and query fences");

        Fixture shutdown = InitialSubscriptionsFor(version, true);
        shutdown.Core.BeginShutdown();
        shutdown.Step(); shutdown.ExpectSent("EVWPM0");
        shutdown.Step(); shutdown.ExpectSent("X0");
        shutdown.Step(); shutdown.ExpectSent("?X");
        shutdown.Core.Receive("X0");
        Assert(shutdown.Core.IsIdle && !shutdown.Core.Faulted, "speed unsubscribe on shutdown");
    }

    private static void EventFiltering()
    {
        Fixture f = new Fixture();
        f.Core.SetLoggerAttached(true);
        f.Core.Receive("$TX2");
        f.Core.Receive("$RX1S");
        f.Core.Receive("$CR01");
        f.ExpectReceived("Panel:$TX2", "Panel:$RX1S", "Panel:$CR01");
        f.Core.Submit(Client.Otrsp, "?ETX");
        f.Core.Submit(Client.Otrsp, "ETX1");
        f.Core.Submit(Client.Otrsp, "ETX0");
        f.Core.Submit(Client.Otrsp, "?ETX");
        f.Step(); f.ExpectSent("?TX");
        f.ExpectReceived("Otrsp:ETX0");
        f.Step(); f.ExpectSent();
        f.Core.Receive("$TX1");
        f.ExpectReceived("Panel:$TX1");
        f.Core.Receive("TX2");
        f.ExpectReceived("Otrsp:$TX2");
        f.Step(); f.ExpectSent();
        f.Core.Receive("$TX1");
        f.ExpectReceived("Otrsp:ETX0", "Panel:$TX1");

        f.Core.Submit(Client.Otrsp, "ERX1");
        f.Step(); f.ExpectSent("?RX");
        f.Core.Receive("RX2R");
        f.Core.Receive("$TX2");
        f.Core.Receive("$CR01");
        f.ExpectReceived("Otrsp:$RX2R", "Panel:$TX2", "Panel:$CR01");
        f.Core.Submit(Client.Otrsp, "ECR01");
        f.Step(); f.ExpectSent("?CR0");
        f.Core.Receive("CR00");
        f.ExpectReceived("Otrsp:$CR00");
        f.Core.SetLoggerAttached(false);
        f.Core.SetLoggerAttached(true);
        f.Core.Receive("$RX1");
        f.Core.Receive("$CR01");
        f.ExpectReceived("Panel:$RX1", "Panel:$CR01");
    }

    private static void EchoControl()
    {
        Fixture f = new Fixture();
        f.Core.Submit(Client.Panel, "VECHO0");
        f.Step(); f.ExpectSent("VECHO0");
        f.Core.Submit(Client.Panel, "VSAVE");
        f.Step(); f.ExpectSent("VSAVE");
        // VECHO and VSAVE are silent setters. A separate query confirms RAM.
        f.Core.Submit(Client.Panel, "?VECHO");
        f.Step(); f.ExpectSent("?VECHO");
        f.Core.Receive("VECHO0");
        f.ExpectReceived("Panel:VECHO0");

        // Logger ownership is only for radio controls, not these settings.
        f.Core.Submit(Client.Panel, "VECHO1");
        f.Core.SetLoggerAttached(true);
        f.Core.SetWinkeyAttached(true);
        f.Step(); f.ExpectSent("VECHO1");
        f.Core.Submit(Client.Panel, "TX2");
        f.Core.Submit(Client.Panel, "VECHO0");
        f.Core.Submit(Client.Panel, "?VECHO");
        f.Core.Submit(Client.Otrsp, "?TX");
        f.Core.Submit(Client.Panel, "VSAVE");
        f.Step(); f.ExpectSent("VECHO0");
        f.Step(); f.ExpectSent("?VECHO");
        f.Core.Receive("VECHO0");
        f.ExpectReceived("Panel:VECHO0");
        f.Step(); f.ExpectSent("?TX");
        f.Core.Receive("TX1");
        f.ExpectReceived("Otrsp:TX1");
        f.Step(); f.ExpectSent("VSAVE");
        f.ExpectReceived();

        // No operator writes submitted during cleanup are accepted.
        f.Core.SetWinkeyAttached(false);
        f.Core.Submit(Client.Panel, "VECHO1");
        f.Core.Submit(Client.Panel, "VSAVE");
        f.Step(); f.ExpectSent("EKT0");
        f.Step(); f.ExpectSent("KT0A0003");
        f.Step(); f.ExpectSent("?EKT");
        f.Core.Receive("EKT0");
        f.Step(); f.ExpectSent("EKT1");
        f.Step(); f.ExpectSent("?EKT");
        f.Core.Receive("EKT1");
        f.Step(); f.ExpectSent();
        f.Core.Submit(Client.Panel, "VECHO1"); // OTRSP is still attached
        f.Step(); f.ExpectSent("VECHO1");
        f.Core.Submit(Client.Panel, "VSAVE");
        f.Core.Submit(Client.Panel, "VRESET");
        f.Core.Submit(Client.Panel, "VRESTORE");
        f.Step(); f.ExpectSent("VSAVE");
        f.Step(); f.ExpectSent();
    }

    private static void QueryRouting()
    {
        Fixture f = new Fixture();
        f.Core.SetLoggerAttached(true);
        f.Core.SetWinkeyAttached(true);
        f.Core.Submit(Client.Panel, "?TX");
        f.Core.Submit(Client.Otrsp, "?TX");
        f.Core.SubmitWinkey(new byte[] { 0, 2 });
        f.Step(); f.ExpectSent("?TX");
        f.Step(); f.ExpectSent();
        f.Core.Receive("$KT0A");
        f.Core.Receive("$RX2");
        f.Core.Receive("TX1");
        f.Step(); f.ExpectSent("?TX");
        f.Core.Receive("TX2");
        f.Step(); f.ExpectSent("KT0002");
        f.ExpectReceived("Winkey:0A", "Panel:$RX2", "Panel:TX1", "Otrsp:TX2");
        f.Core.Submit(Client.Otrsp, "?UNKNOWN");
        f.Step(); f.ExpectSent("?UNKNOWN");
        f.Core.Receive("?UNKNOWN");
        f.ExpectReceived("Otrsp:?UNKNOWN");
    }

    private static void OwnershipAndTunnel()
    {
        Fixture f = new Fixture();
        f.Core.Submit(Client.Panel, "TX1");
        f.Core.SetLoggerAttached(true);
        f.Core.Submit(Client.Panel, "RX2");
        f.Core.Submit(Client.Otrsp, "TX2");
        f.Step(); f.ExpectSent("TX2");
        f.Core.Submit(Client.Otrsp, "KT0002");
        f.Core.Submit(Client.Otrsp, "?KT");
        f.Step(); f.ExpectSent();
        f.ExpectReceived("Otrsp:?KT");
        f.Core.SetLoggerAttached(false);
        f.Core.Submit(Client.Panel, "RX2");
        f.Step(); f.ExpectSent("X0");
        f.Step(); f.ExpectSent("RX2");
        f.Core.Receive("$KT0A");
        f.ExpectReceived();
        f.Core.SetWinkeyAttached(true);
        f.Core.SubmitWinkey(new byte[] { 0, 2, 2, 30, 14, 4, 65, 66 });
        f.Step(); f.ExpectSent("KT0002021E0E04");
        f.Step(); f.ExpectSent("KT4142");
        f.Core.Receive("$KT0A");
        f.ExpectReceived("Winkey:0A");
    }

    private static void SessionBoundaryAndFaults()
    {
        Fixture f = new Fixture();
        f.Core.SetLoggerAttached(true);
        f.Core.Submit(Client.Otrsp, "?TX");
        f.Step(); f.ExpectSent("?TX");
        f.Core.SetLoggerAttached(false);
        f.Core.SetLoggerAttached(true);
        f.Core.Submit(Client.Otrsp, "?TX");
        f.Core.Receive("TX1");
        f.ExpectReceived();
        f.Step(); f.ExpectSent("X0");
        f.Step(); f.ExpectSent("?TX");
        f.Core.Receive("TX2");
        f.ExpectReceived("Otrsp:TX2");
        f.Core.Submit(Client.Panel, "?RX");
        f.Step(); f.ExpectSent("?RX");
        f.Step(2100);
        Assert(f.Core.Faulted && f.Core.Tx == null, "timeout must invalidate state");
        f.Core.Receive("RX2");
        f.Core.Submit(Client.Panel, "?TX");
        f.Step(); f.ExpectSent(); f.ExpectReceived();

        f = new Fixture();
        f.Core.Submit(Client.Panel, "?TX");
        f.Step();
        f.Core.Receive("RX2");
        Assert(f.Core.Faulted, "mismatched response must fault");

        f = new Fixture();
        f.Core.Start();
        f.Step(); f.ExpectSent("?FW");
        f.Core.Receive("0.9-dev5");
        f.Step(); f.ExpectSent("?KT"); f.Core.Receive("KT");
        f.Step(); f.ExpectSent("?VAPI"); f.Core.Receive("?VAPI");
        Assert(f.Core.Faulted, "wrong firmware must prevent startup");
        f.Step(); f.ExpectSent();
    }

    private static void Framing()
    {
        List<string> lines = new List<string>();
        List<string> faults = new List<string>();
        LineFramer framer = new LineFramer(lines.Add, faults.Add);
        foreach (byte b in System.Text.Encoding.ASCII.GetBytes("$TX2\rTX2\r$KT00\r"))
        {
            framer.Feed(b);
        }
        Equal(lines, new[] { "$TX2", "TX2", "$KT00" }, "framing");
        for (int i = 0; i < 40; i++)
        {
            framer.Feed((byte)'A');
        }
        Assert(faults.Count == 1, "overlength frame fault");
    }

    private static void DisconnectCleanup()
    {
        Fixture f = new Fixture();
        f.Core.SetWinkeyAttached(true);
        f.Core.SubmitWinkey(new byte[] { 0, 2, 65 });
        f.Step(); f.ExpectSent("KT000241");
        f.Core.SubmitWinkey(new byte[] { 66 }); // never written
        f.Core.SetWinkeyAttached(false);
        Assert(f.Core.WinkeyRecovering, "cleanup must gate reconnect");
        f.Core.SetWinkeyAttached(true);
        Assert(!f.Core.WinkeyAttached, "early reconnect must be refused");
        f.Core.Receive("$KT41");
        f.ExpectReceived();
        f.Step(); f.ExpectSent("EKT0");
        f.Step(); f.ExpectSent("KT0A0003");
        f.Step(); f.ExpectSent("?EKT");
        f.Core.Receive("EKT0");
        f.Step(); f.ExpectSent("EKT1");
        f.Step(); f.ExpectSent("?EKT");
        f.Core.Receive("EKT1");
        Assert(!f.Core.WinkeyRecovering, "cleanup end fence");
        f.Core.SetWinkeyAttached(true);
        f.Step(); f.ExpectSent();
        f.Core.SubmitWinkey(new byte[] { 0, 2 });
        f.Step(); f.ExpectSent("KT0002");

        f = new Fixture();
        f.Core.SetWinkeyAttached(true);
        f.Core.SubmitWinkey(new byte[] { 0 });
        f.Step(); f.ExpectSent("KT00");
        f.Core.SetWinkeyAttached(false);
        Assert(f.Core.Faulted, "partial command disconnect must not inject bytes");
        f.Step(); f.ExpectSent();
    }

    private static void ShutdownCleanup()
    {
        Fixture f = new Fixture();
        f.Core.SetLoggerAttached(true);
        f.Core.SetWinkeyAttached(true);
        f.Core.SubmitWinkey(new byte[] { 0, 2, 65 });
        f.Step(); f.ExpectSent("KT000241");
        f.Core.Submit(Client.Otrsp, "?TX");
        f.Step(); f.ExpectSent("?TX");
        f.Core.Submit(Client.Otrsp, "X1");
        f.Core.SubmitWinkey(new byte[] { 66 });
        f.Core.Submit(Client.Panel, "VSAVE");
        // An application exit drops unsent work while retaining the
        // outstanding query's response ownership.
        f.Core.BeginShutdown();
        Assert(!f.Core.LoggerAttached && !f.Core.WinkeyAttached && f.Core.WinkeyRecovering, "shutdown detaches both hosts");
        f.Core.SetLoggerAttached(true);
        f.Core.SetWinkeyAttached(true);
        Assert(!f.Core.LoggerAttached && !f.Core.WinkeyAttached, "no new host during shutdown");
        f.Core.Submit(Client.Panel, "TX1");
        f.Core.SubmitWinkey(new byte[] { 67 });
        f.Core.BeginShutdown(); // idempotent
        f.Step(); f.ExpectSent(); // outstanding ?TX must finish first
        f.Core.Receive("TX2");
        f.ExpectReceived(); // old session no longer owns its reply
        f.Step(); f.ExpectSent("X0");
        f.Step(); f.ExpectSent("EKT0");
        f.Step(); f.ExpectSent("KT0A0003");
        f.Step(); f.ExpectSent("?EKT");
        f.Core.Receive("EKT0");
        f.Step(); f.ExpectSent("EKT1");
        f.Step(); f.ExpectSent("?EKT");
        f.Core.Receive("EKT1");
        f.Step(); f.ExpectSent("X0");
        f.Step(); f.ExpectSent("?X");
        f.Core.Receive("X0");
        f.Step(); f.ExpectSent();
        Assert(f.Core.IsIdle && !f.Core.Faulted, "shutdown fence completed");

        // A manual session also releases explicit PTT. A failed fence
        // is not treated as confirmation.
        f = new Fixture();
        f.Core.Submit(Client.Panel, "X1");
        f.Step(); f.ExpectSent("X1");
        f.Core.BeginShutdown();
        f.Step(); f.ExpectSent("X0");
        f.Step(); f.ExpectSent("?X");
        f.Core.Receive("X1");
        Assert(f.Core.Faulted, "shutdown fence must report X0");

        // Preserve the existing partial WinKey command fail-stop rule.
        f = new Fixture();
        f.Core.SetWinkeyAttached(true);
        f.Core.SubmitWinkey(new byte[] { 0 });
        f.Step(); f.ExpectSent("KT00");
        f.Core.BeginShutdown();
        Assert(f.Core.Faulted, "no speculative KT bytes at a partial boundary");
        f.Step(); f.ExpectSent();
    }

    private static void WinkeyFraming()
    {
        WinkeyBoundary b = new WinkeyBoundary();
        b.Feed(0); b.Feed(4);
        Assert(!b.AtBoundary, "admin echo needs its payload");
        b.Feed(0);
        Assert(b.AtBoundary, "admin echo complete");
        b.Feed(22); b.Feed(3);
        Assert(!b.AtBoundary, "pointer command needs its payload");
        b.Feed(0);
        Assert(b.AtBoundary, "pointer complete");
        b.Feed(15);
        for (int i = 0; i < 14; i++) { b.Feed(0); }
        Assert(!b.AtBoundary, "load defaults length");
        b.Feed(0);
        Assert(b.AtBoundary, "load defaults complete");
        b.Feed(0); b.Feed(13);
        for (int i = 0; i < 255; i++) { b.Feed(0); }
        Assert(!b.AtBoundary, "discard length");
        b.Feed(0);
        Assert(b.AtBoundary, "discard complete");
    }

    private static void ClientFraming()
    {
        List<string> lines = new List<string>();
        OtrspInputFramer f = new OtrspInputFramer(lines.Add);
        f.Feed(System.Text.Encoding.ASCII.GetBytes("?T"));
        f.Feed(System.Text.Encoding.ASCII.GetBytes("X\r\nRX2\r"));
        f.Feed(System.Text.Encoding.ASCII.GetBytes("1234567890123456\r?RX\r"));
        Equal(lines, new[] { "?TX", "RX2", "?RX" }, "client framing");
    }

    private static void ExtendedPanelSettings()
    {
        Fixture f = new Fixture(true);
        f.Core.SetLoggerAttached(true);
        f.Core.Submit(Client.Panel, "TX2");
        f.Core.Submit(Client.Panel, "VWEIGHT91");
        f.Core.Submit(Client.Panel, "VSPEED30"); // pot capability unknown
        f.Core.Submit(Client.Panel, "VECHO2");
        f.Core.Submit(Client.Panel, "VWEIGHT55");
        f.Core.Submit(Client.Panel, "?VWEIGHT");
        f.Step(); f.ExpectSent("VWEIGHT55");
        f.Step(); f.ExpectSent("?VWEIGHT");
        f.Core.Receive("VWEIGHT55");
        f.ExpectReceived("Panel:VWEIGHT55");
        f.Core.Submit(Client.Panel, "?VCAP");
        f.Step(); f.ExpectSent("?VCAP");
        f.Core.Receive("VCAP00000000");
        f.ExpectReceived("Panel:VCAP00000000");
        f.Core.Submit(Client.Panel, "VSPEED30");
        f.Core.SetWinkeyAttached(true);
        f.Step(); f.ExpectSent(); // ownership changed while queued
        f.Core.Submit(Client.Panel, "VSPEED31");
        f.Step(); f.ExpectSent();
        f.Core.Submit(Client.Panel, "VECHO0");
        f.Step(); f.ExpectSent("VECHO0");
    }

    private static void RadioMappingOperation()
    {
        Dictionary<string, int> values = new() { ["MAP1"] = 1, ["MAP2"] = 2 };
        for (int i = 0; i < 4; i++)
        {
            var pair = RadioMapping.Pair(i);
            values["MAP1"] = pair.First;
            values["MAP2"] = pair.Second;
            Assert(RadioMapping.Index(values) == i, "mapping choice round trip");
        }
        values["MAP1"] = 1;
        values["MAP2"] = 2;
        MappingOperation op = new();
        Equal(op.Start(1).ToList(), new[] { "?MAP1", "?MAP2" }, "fresh mapping read");
        Equal(op.Service(0, values).ToList(), new[] { "MAP12", "?MAP1" }, "first write and readback");
        values["MAP1"] = 2;
        Equal(op.Service(20, values).ToList(), Array.Empty<string>(), "confirm first");
        Equal(op.Service(519, values).ToList(), Array.Empty<string>(), "settling guard");
        Equal(op.Service(520, values).ToList(), new[] { "MAP21", "?MAP2" }, "second write");
        values["MAP2"] = 1;
        op.Service(540, values);
        Equal(op.Service(1040, values).ToList(), new[] { "?MAP1", "?MAP2" }, "final pair read");
        op.Service(1060, values);
        Assert(!op.Busy && op.Message.StartsWith("Radio mapping confirmed"), "confirmed swap");

        // When a write is ignored, do not issue the second one.
        op.Start(0);
        Equal(op.Service(2000, values).ToList(), new[] { "MAP11", "?MAP1" }, "restore first");
        op.Service(2020, values);
        Equal(op.Service(2520, values).ToList(), new[] { "?MAP1", "?MAP2" }, "rejected first skips second");
        op.Service(2540, values);
        Assert(!op.Busy && op.Message.StartsWith("Mapping not fully applied"), "no optimistic success");

        // A rejected second write leaves the actual partially applied map.
        op.Start(0);
        op.Service(3000, values);
        values["MAP1"] = 1;
        op.Service(3020, values);
        Equal(op.Service(3520, values).ToList(), new[] { "MAP22", "?MAP2" }, "restore second");
        op.Service(3540, values);
        op.Service(4040, values);
        op.Service(4060, values);
        Assert(RadioMapping.Index(values) == 2 && !op.Busy && op.Message.StartsWith("Mapping not fully applied"), "partial map confirmed");
        values.Remove("MAP2");
        op.Start(0);
        Equal(op.Service(5000, values).ToList(), Array.Empty<string>(), "unknown baseline prevents writes");
        Assert(!op.Busy, "unknown map ends operation");
        Assert(!PanelSettings.IsWrite("MAP12") && !PanelSettings.IsWrite("MAP21"), "no unguarded map writes");
    }

    private static void FactoryResetProtocol()
    {
        Fixture old = new Fixture(true);
        Assert(!old.Core.TrySubmitMaintenance("VRESET"), "requires initialized connection");
        Fixture f = InitialSubscriptionsFor("0.9-dev18", true);
        f.Core.Submit(Client.Panel, "MAP12");
        f.Core.Submit(Client.Panel, "VRESET");
        f.Step(); f.ExpectSent();
        Assert(f.Core.TrySubmitMaintenance("MAP12"), "manual map permitted");
        f.Core.Submit(Client.Panel, "?MAP1");
        f.Step(); f.ExpectSent("MAP12");
        f.Step(); f.ExpectSent("?MAP1");
        f.Core.Receive("MAP12");
        f.ExpectReceived("Panel:MAP12");
        Assert(f.Core.TrySubmitMaintenance("VRESET"), "dedicated reset");
        f.Core.Submit(Client.Panel, "?MAP1");
        f.Step(); f.ExpectSent("VRESET");
        f.Step(2500); f.ExpectSent();
        Assert(!f.Core.Faulted && !f.Core.IsIdle, "waiting for durable reset reply");
        f.Core.Receive("VRESET");
        f.ExpectReceived("Panel:VRESET");
        f.Step(); f.ExpectSent("?MAP1");
        f.Core.Receive("MAP11");
        f.ExpectReceived("Panel:MAP11");
        f.Core.SetLoggerAttached(true);
        Assert(!f.Core.TrySubmitMaintenance("VRESET") && !f.Core.TrySubmitMaintenance("MAP21"), "logger ownership");
        f.Core.Submit(Client.Otrsp, "MAP12"); // existing logger passthrough
        f.Core.Submit(Client.Otrsp, "VRESET"); // never pass an unsolicited acknowledgment
        f.Step(); f.ExpectSent("MAP12");
        f.Step(); f.ExpectSent();

        Fixture missing = InitialSubscriptionsFor("0.9-dev18", true);
        Assert(missing.Core.TrySubmitMaintenance("VRESET"), "reset queued");
        missing.Step(); missing.ExpectSent("VRESET");
        missing.Step(3001); missing.ExpectSent();
        Assert(missing.Core.Faulted, "missing ack fails closed");
        missing.Core.Receive("VRESET");
        missing.ExpectReceived();

        Fixture takeover = InitialSubscriptionsFor("0.9-dev18", true);
        Assert(takeover.Core.TrySubmitMaintenance("VRESET"), "reset queued");
        takeover.Core.SetWinkeyAttached(true);
        takeover.Step(); takeover.ExpectSent();
        Assert(takeover.Core.Faulted, "ownership rechecked at dispatch");

        ProfileOperation profile = new();
        int revision = profile.Snapshot.Revision;
        profile.Invalidate();
        Assert(profile.Snapshot.Revision == revision + 1 && profile.Snapshot.Values.Count == 0 &&
            profile.Snapshot.Selected == null && profile.Snapshot.Startup == null, "reset invalidates profile cache");
    }

    private static void DeviceSettingsProgress()
    {
        DeviceOperation op = new DeviceOperation();
        Assert(op.StartRefresh() && op.Busy, "refresh starts");
        Assert(!op.StartSave(), "no overlapping device requests");
        for (int i = 0; i < PanelSettings.All.Length - 1; i++)
        {
            DeviceSetting setting = PanelSettings.All[i];
            op.SettingReply(setting, setting.Min);
            Assert(op.Busy, "refresh waits for remaining settings");
        }
        DeviceSetting last = PanelSettings.All[PanelSettings.All.Length - 1];
        op.SettingReply(last, last.Min);
        Assert(!op.Busy && op.Message == "Ready", "refresh completion");

        Assert(op.StartRefresh(), "second refresh");
        foreach (DeviceSetting setting in PanelSettings.All)
        {
            op.SettingReply(setting, setting == last ? null : setting.Min);
        }
        Assert(!op.Busy && op.Message == "Some settings could not be read.", "unsupported query completes refresh");
        Assert(op.StartApply(last, 0), "apply starts");
        op.SettingReply(last, 1);
        Assert(!op.Busy && op.Message == "Setting not confirmed by Mini.", "mismatch not reported as success");
        Assert(op.StartApply(last, 0), "second apply");
        op.SettingReply(last, 0);
        Assert(!op.Busy && op.Message == "Ready", "matching readback");

        Assert(op.StartSave(), "save starts");
        op.SaveDispatched(100);
        op.Service(1500);
        Assert(op.Busy, "save waits for fence");
        op.SaveFenceReceived();
        op.Service(1599);
        Assert(op.Busy, "save waits for settling period");
        op.Service(1600);
        Assert(!op.Busy && op.Message == "Ready", "save finishes without lingering warning");
        Assert(op.StartSave(), "second save");
        op.SaveFenceReceived();
        op.Service(2000);
        Assert(!op.Busy && op.Message == "Save was not dispatched.", "skipped save not reported as successful");

        foreach (DeviceSetting setting in PanelSettings.All)
        {
            if (setting.Choices != null)
            {
                for (int raw = setting.Min; raw <= setting.Max; raw++)
                {
                    int index = setting.ChoiceIndex(raw);
                    Assert(index >= 0 && index < setting.Choices.Length && setting.Display(raw) == setting.Choices[index],
                        "wire value has operator label: " + setting.Name);
                }
                for (int i = 0; i < setting.Choices.Length; i++)
                {
                    Assert(setting.TryChoiceValue(i, out int value), "choice maps to wire value: " + setting.Name);
                    Assert(setting.TryRead(setting.Name + value, out int decoded) && decoded == value &&
                        setting.ChoiceIndex(decoded) == i, "choice round trip: " + setting.Name);
                }
            }
        }
        DeviceSetting priority = Array.Find(PanelSettings.All, s => s.Name == "VUPRI");
        DeviceSetting profile = Array.Find(PanelSettings.All, s => s.Name == "VPROFILE");
        Assert(priority.Choices.Length == 3 && priority.Choices[1] == "Dah priority" && priority.Choices[2] == "Dit priority", "priority labels");
        Assert(priority.TryRead("VUPRI3", out int alternate) && priority.ChoiceIndex(alternate) == 1, "alternate dah readback");
        Assert(priority.TryChoiceValue(1, out int dah) && dah == 1, "canonical dah command");
        Assert(!priority.TryChoiceValue(3, out _), "no alternate dah selection");
        Assert(profile.Choices[2] == "WinKey" && profile.Choices[4] == "YCCC SO2R Box", "firmware profile labels");
    }

    private static void CombinedKeyerModes()
    {
        Assert(TransportMode.Tcp.DisplayName() == "TCP", "TCP label");
        Assert(PanelSettings.Visible.All(x => x.Name != "VUPRI" && x.Name != "VPROFILE"), "no duplicate UI choices");
        Equal(PanelSettings.Visible.Select(x => x.Name).ToList(), new[]
        {
            "VLATCH", "VECHO", "VRATIO", "VEXT", "VMODE", "VPTT", "VCOMP", "VWKCFG", "SPEEDLIMITS",
            "VBREAK", "VREVERSE", "VSPEED", "VHANG", "VLEAD", "VTAIL", "MAP", "VWEIGHT"
        }, "alphabetical Settings menu");
        int[] modes = { 1, 0, 2, 2, 2, 3 };
        int[] priorities = { 3, 3, 0, 2, 1, 3 };
        for (int i = 0; i < modes.Length; i++)
        {
            var changes = PanelSettings.KeyerModeChanges(i);
            Dictionary<string, int> values = new() { ["VMODE"] = 2, ["VUPRI"] = 3 };
            DeviceOperation op = new();
            Assert(op.StartApply(changes), "combined mode starts");
            foreach (var change in changes)
            {
                values[change.Setting.Name] = change.Value;
                op.SettingReply(change.Setting, change.Value);
            }
            Assert(!op.Busy && op.Message == "Ready" && op.Revision == 1, "both replies confirmed");
            Assert(values["VMODE"] == modes[i] && values["VUPRI"] == priorities[i], "mode and priority wire mapping");
            Assert(PanelSettings.KeyerModeIndex(values) == i, "mode round trip");
        }
        Assert(PanelSettings.KeyerModeIndex(new Dictionary<string, int> { ["VMODE"] = 2, ["VUPRI"] = 3 }) == 4, "alternate dah maps to Dah Priority");
        DeviceOperation failed = new();
        Assert(failed.StartApply(PanelSettings.KeyerModeChanges(3)), "combined failure starts");
        failed.SettingReply(PanelSettings.Priority, 1);
        Assert(failed.Busy, "wait for mode even after priority mismatch");
        failed.SettingReply(PanelSettings.Mode, 2);
        Assert(!failed.Busy && failed.Message == "Setting not confirmed by Mini.", "priority mismatch preserved");
    }

    private static void OperatorSpeedLimits()
    {
        Dictionary<string, int> raw = new() { ["VMINSPD"] = 5, ["VSPDRNG"] = 94 };
        Assert(PanelSettings.TrySpeedLimits(raw, out int min, out int max) && min == 5 && max == 99, "factory limits");
        var changes = PanelSettings.SpeedLimitChanges(raw, 20, 60);
        Assert(changes.Length == 2 && changes[0] == (PanelSettings.SpeedMinimum, 20) &&
            changes[1] == (PanelSettings.SpeedSpan, 40), "convert maximum to span");
        DeviceOperation op = new();
        Assert(op.StartApply(changes), "apply both limits");
        foreach (var change in changes)
        {
            raw[change.Setting.Name] = change.Value;
            op.SettingReply(change.Setting, change.Value);
        }
        Assert(!op.Busy && op.Message == "Ready", "both fields read back");
        Assert(PanelSettings.TrySpeedLimits(raw, out min, out max) && min == 20 && max == 60, "limits round trip");
        changes = PanelSettings.SpeedLimitChanges(raw, 10, 60);
        Assert(changes.Length == 2 && changes[0] == (PanelSettings.SpeedSpan, 50) &&
            changes[1] == (PanelSettings.SpeedMinimum, 10), "decrease minimum, preserve maximum");
        Assert(PanelSettings.SpeedLimitChanges(raw, 60, 60)[1].Value == 0, "zero span permitted");
        Assert(PanelSettings.SpeedLimitChanges(raw, 62, 60).Length == 0 &&
            PanelSettings.SpeedLimitChanges(raw, 4, 60).Length == 0 &&
            PanelSettings.SpeedLimitChanges(raw, 20, 100).Length == 0, "invalid limits rejected");
        raw["VSPDRNG"] = 94;
        Assert(PanelSettings.TrySpeedLimits(raw, out min, out max) && min == 20 && max == 99, "cap maximum at 99");
        raw.Remove("VMINSPD");
        Assert(!PanelSettings.TrySpeedLimits(raw, out _, out _) && PanelSettings.SpeedLimitChanges(raw, 20, 60).Length == 0, "no guess without readback");
        Assert(PanelSettings.SpeedSpan.TryRead("VSPDRNG40", out int span) && span == 40, "wire format remains span");
        Assert(PanelSettings.Visible.Count(s => s == PanelSettings.SpeedLimits) == 1 &&
            PanelSettings.Visible.All(s => s.Name != "VMINSPD" && s.Name != "VSPDRNG"), "single pair editor");
    }

    private static Dictionary<int, int> SampleProfile()
    {
        return ProfileFields.All.ToDictionary(f => f.Id, f => f.Id == 0 ? 50 : 0);
    }

    private static void ProfileCommands()
    {
        Equal(ProfileFields.SpeedRegions(21, 42).ToList(), new[] { "5–20 WPM", "21–41 WPM", "42–99 WPM" }, "YCCC dit speed ranges");
        Equal(ProfileFields.SpeedRegions(40, 44).ToList(), new[] { "5–39 WPM", "40–43 WPM", "44–99 WPM" }, "YCCC dah speed ranges");
        Equal(ProfileFields.SpeedRegions(0, 42).ToList(), new[] { "5–41 WPM", "Not used", "42–99 WPM" }, "first disabled");
        Equal(ProfileFields.SpeedRegions(21, 0).ToList(), new[] { "5–20 WPM", "21–99 WPM", "Not used" }, "second disabled");
        Equal(ProfileFields.SpeedRegions(0, 0).ToList(), new[] { "All speeds", "Not used", "Not used" }, "both disabled");
        Equal(ProfileFields.SpeedRegions(5, 6).ToList(), new[] { "Not used", "5 WPM", "6–99 WPM" }, "single-speed range");
        Equal(ProfileFields.SpeedRegions(42, 21).ToList(), new[] { "Invalid", "Invalid", "Invalid" }, "reversed boundaries");
        Equal(ProfileFields.SpeedRegions(1, 0).ToList(), new[] { "Invalid", "Invalid", "Invalid" }, "invalid boundary");
        Assert(ProfileFields.All.Length == 59 && ProfileFields.All.Select(f => f.Id).Distinct().Count() == 59, "59 unique parameters");
        Assert(ProfileFields.All.Select(f => f.Id).SequenceEqual(new[] { 0, 1, 2 }.Concat(Enumerable.Range(10, 56))), "firmware parameter IDs");
        foreach (ProfileField f in ProfileFields.All)
        {
            foreach (int value in new[] { f.Min, f.Max })
            {
                Assert(ProfileFields.IsWrite(f.Write(value)), "legal parameter bound " + f.Id);
            }
            Assert(!ProfileFields.IsWrite(f.Write(f.Min - 1)), "reject below min " + f.Id);
            Assert(!ProfileFields.IsWrite(f.Write(f.Max + 1)), "reject above max " + f.Id);
        }
        Assert(!ProfileFields.IsWrite("VMP101") && !ProfileFields.IsWrite("VMP1090x") && !ProfileFields.IsWrite("VMP0350"), "reject invalid speed, syntax and ID");
        Assert(ProfileFields.IsWrite("VMP15-125") && ProfileFields.IsWrite("VMP43-32768"), "signed offsets");
        Assert(ProfileFields.IsWrite("VMSAVE0") && ProfileFields.IsWrite("VMSAVE1") && !ProfileFields.IsWrite("VMSAVE2"), "custom slots only");
        Assert(ProfileFields.IsWrite("VPSAVE") && !ProfileFields.IsWrite("VPSAVE1"), "explicit startup save only");

        Dictionary<int, int> before = SampleProfile();
        before[10] = 21;
        before[11] = 42;
        Dictionary<int, int> after = new(before) { [10] = 50, [11] = 60 };
        Equal(ProfileFields.Changes(before, after).ToList(), new[] { "VMP1160", "VMP1050" }, "raising breakpoints");
        Equal(ProfileFields.Changes(after, before).ToList(), new[] { "VMP1021", "VMP1142" }, "lowering breakpoints");
        after[11] = 50;
        Assert(!ProfileFields.Validate(after, out _), "equal active breakpoints rejected");
        after[11] = 0;
        Assert(ProfileFields.Validate(after, out _), "one disabled breakpoint");
        Equal(ProfileFields.Changes(before, after).ToList(), new[] { "VMP110", "VMP1050" }, "disable second before moving first");

        Fixture f1 = new Fixture(true);
        f1.Core.Submit(Client.Panel, "VMP15-125");
        f1.Core.Submit(Client.Panel, "VMP1599999");
        f1.Core.Submit(Client.Panel, "VMSAVE0");
        f1.Core.Submit(Client.Panel, "?VMP0015");
        f1.Step(); f1.ExpectSent("VMP15-125");
        f1.Step(); f1.ExpectSent("VMSAVE0");
        f1.Step(); f1.ExpectSent("?VMP0015");
        f1.Core.Receive("VMP0015-125");
        f1.ExpectReceived("Panel:VMP0015-125");
        f1.Core.Submit(Client.Panel, "VPSAVE");
        f1.Core.Submit(Client.Panel, "?VPSTART");
        f1.Step(); f1.ExpectSent("VPSAVE");
        f1.Step(); f1.ExpectSent("?VPSTART");
        f1.Core.Receive("VPSTART4");
        f1.ExpectReceived("Panel:VPSTART4");
        Fixture original = new();
        original.Core.Submit(Client.Panel, "VMP15-125");
        original.Core.Submit(Client.Panel, "VMSAVE0");
        original.Core.Submit(Client.Panel, "VPSAVE");
        original.Step(); original.ExpectSent();
    }

    private static void ProfileProgress()
    {
        ProfileOperation op = new();
        Dictionary<int, int> values = SampleProfile();
        string[] read = op.StartRead();
        Assert(read.Length == 61 && read[0] == "?VPROFILE" && read[1] == "?VPSTART" && op.Busy, "read all active fields and startup selection");
        Assert(op.StartSave(0).Length == 0 && op.StartSaveStartup().Length == 0, "cannot overlap save");
        ReplyProfile(2, 2, values);
        op.Service(0);
        Assert(!op.Busy && op.Snapshot.Selected == 2 && op.Snapshot.Startup == 2 && op.Snapshot.Values.Count == 59, "complete active read");

        // Switch from WinKey to YCCC. Only the RAM selector is written.
        Dictionary<int, int> yccc = new(values) { [10] = 21, [11] = 42, [52] = 40, [53] = 44 };
        string[] loadYccc = op.StartRead(4);
        Assert(loadYccc.Length == 62 && loadYccc[0] == "VPROFILE4" && loadYccc.Skip(1).All(x => x.StartsWith("?")), "load RAM profile then read it");
        op.Dispatched("VPROFILE4", 10);
        ReplyProfile(4, 2, yccc);
        op.Service(11);
        Assert(!op.Busy && op.Snapshot.Selected == 4 && op.Snapshot.Startup == 2 &&
            op.Snapshot.Values[10] == 21 && op.Snapshot.Values[11] == 42 &&
            op.Snapshot.Values[52] == 40 && op.Snapshot.Values[53] == 44 &&
            op.Snapshot.Message == "Profile loaded into RAM.", "YCCC readback updates both boundaries without EEPROM delay");

        Dictionary<int, int> factoryYccc = new(yccc);
        yccc[15] = -125;
        string[] edit = op.StartRead(target: yccc);
        Assert(edit.Length == 62 && edit[0] == "VMP15-125", "apply only changed fields, then read back entire profile");
        ReplyProfile(4, 2, yccc, factoryYccc);
        op.Service(20);
        Assert(!op.Busy && op.Snapshot.Values[15] == -125 && op.Snapshot.Message == "Profile applied to RAM." && op.Snapshot.MatchesStored == false, "signed apply confirmed and differs from factory");

        string[] save = op.StartSave(0);
        Assert(save.Length == 60 && save[0] == "VMSAVE0" && save[1] == "?VMP0000", "save to slot then query stored values");
        op.Dispatched("VMSAVE0", 30);
        foreach (ProfileField f in ProfileFields.All)
        {
            op.Reply("VMP00" + f.Id.ToString("D2") + yccc[f.Id]);
        }
        op.Service(1529);
        Assert(op.Busy, "EEPROM settling");
        op.Service(1530);
        Assert(!op.Busy && op.Snapshot.Message.StartsWith("Custom slot readback matches") &&
            op.Snapshot.Selected == 4 && op.Snapshot.Startup == 2 && op.Snapshot.MatchesStored == false, "save confirmed without changing selected factory comparison");

        string[] load = op.StartRead(0);
        Assert(load.Length == 62 && load[0] == "VPROFILE0", "load selects slot in RAM");
        op.Dispatched("VPROFILE0", 2000);
        ReplyProfile(0, 2, yccc);
        op.Service(2001);
        Assert(!op.Busy && op.Snapshot.Selected == 0 && op.Snapshot.Startup == 2 && op.Snapshot.MatchesStored == true, "load readback");

        Equal(op.StartSaveStartup().ToList(), new[] { "VPSAVE", "?VPSTART" }, "save startup ID only");
        op.Dispatched("VPSAVE", 2100);
        op.Reply("VPSTART0");
        op.Service(3599);
        Assert(op.Busy, "startup settling");
        op.Service(3600);
        Assert(!op.Busy && op.Snapshot.Selected == 0 && op.Snapshot.Startup == 0 &&
            op.Snapshot.Values[15] == -125 && op.Snapshot.Message == "Startup selection saved.", "startup save preserves active timing");

        op.StartSave(1);
        op.Dispatched("VMSAVE1", 4000);
        foreach (ProfileField f in ProfileFields.All)
        {
            op.Reply("VMP01" + f.Id.ToString("D2") + (f.Id == 15 ? 0 : yccc[f.Id]));
        }
        op.Service(5500);
        Assert(!op.Busy && op.Snapshot.Message == "Profile not fully confirmed by Mini." && op.Snapshot.Values[15] == -125,
            "stored mismatch not reported as success");

        // If a load incorrectly changes startup ID, report the discrepancy.
        op.StartRead(2);
        ReplyProfile(2, 2, values);
        op.Service(5600);
        Assert(!op.Busy && op.Snapshot.Message == "Profile not fully confirmed by Mini.", "unexpected startup change detected");

        // A plain reread must not issue any writes (including VPROFILE).
        read = op.StartRead();
        Assert(read.All(x => x.StartsWith("?")), "Read from Mini is read-only");
        ReplyProfile(2, 2, values);
        op.Service(5700);
        Assert(!op.Busy && op.Snapshot.Message == "Ready", "reread complete");

        void ReplyProfile(int selected, int startup, Dictionary<int, int> fields, Dictionary<int, int> stored = null)
        {
            ReplyActiveProfile(op, selected, startup, fields);
            ReplyStoredProfile(op, selected, stored ?? fields);
        }
    }

    private static void ReplyActiveProfile(ProfileOperation op, int selected, int startup, Dictionary<int, int> fields)
    {
        op.Reply("VPROFILE" + selected);
        op.Reply("VPSTART" + startup);
        foreach (ProfileField f in ProfileFields.All)
        {
            op.Reply(f.Write(fields[f.Id]));
        }
        string[] storedQueries = op.Service(0);
        Assert(op.Busy && storedQueries.Length == 59, "wait for stored timing readback before completion");
        Equal(storedQueries.ToList(), ProfileFields.All.Select(f => "?VMP" + selected.ToString("D2") + f.Id.ToString("D2")).ToArray(),
            "compare against actual selected profile using read-only queries");
    }

    private static void ReplyStoredProfile(ProfileOperation op, int selected, Dictionary<int, int> fields)
    {
        foreach (ProfileField f in ProfileFields.All)
        {
            string name = "VMP" + selected.ToString("D2") + f.Id.ToString("D2");
            op.Reply(fields.TryGetValue(f.Id, out int value) ? name + value : "?" + name);
        }
    }

    private static void ProfileComparison()
    {
        // A fresh session can observe already-modified RAM, without ever
        // having loaded or edited that profile itself.
        ProfileOperation op = new();
        Dictionary<int, int> saved = SampleProfile();
        Dictionary<int, int> changed = new(saved) { [0] = 65 };
        Assert(op.Snapshot.MatchesStored == null, "comparison unknown until read");
        op.StartRead();
        ReplyActiveProfile(op, 3, 2, changed);
        ReplyStoredProfile(op, 3, saved);
        Assert(op.Service(10).Length == 0 && op.Snapshot.MatchesStored == false, "initial read detects pre-existing RAM changes");

        // Saving startup only must not remove the modified indication.
        Equal(op.StartSaveStartup().ToList(), new[] { "VPSAVE", "?VPSTART" }, "save ID only");
        op.Dispatched("VPSAVE", 20);
        op.Reply("VPSTART3");
        op.Service(1520);
        Assert(op.Snapshot.MatchesStored == false, "startup save preserves RAM differences");

        // Selecting the same profile reloads it, without saving EEPROM.
        string[] reload = op.StartRead(3);
        Assert(reload[0] == "VPROFILE3" && reload.Skip(1).All(x => x.StartsWith("?")), "same profile reload writes RAM only");
        ReplyActiveProfile(op, 3, 3, saved);
        ReplyStoredProfile(op, 3, saved);
        op.Service(1530);
        Assert(op.Snapshot.MatchesStored == true && op.Snapshot.Startup == 3, "reload clears differences");

        // If the first comparison is incomplete, do not assume a match.
        op.StartRead();
        ReplyActiveProfile(op, 3, 3, saved);
        Dictionary<int, int> missing = new(saved);
        missing.Remove(15);
        ReplyStoredProfile(op, 3, missing);
        op.Service(1540);
        Assert(op.Snapshot.MatchesStored == null && op.Snapshot.Message == "Profile not fully confirmed by Mini.",
            "incomplete stored read is unknown");

        // Saving over the selected custom slot updates the baseline.
        op.StartRead();
        ReplyActiveProfile(op, 0, 3, changed);
        ReplyStoredProfile(op, 0, saved);
        op.Service(1550);
        Assert(op.Snapshot.MatchesStored == false, "custom RAM changes detected");
        op.StartSave(0);
        op.Dispatched("VMSAVE0", 1560);
        ReplyStoredProfile(op, 0, changed);
        op.Service(3060);
        Assert(op.Snapshot.MatchesStored == true, "saving selected custom updates comparison");
        Assert(op.Snapshot.Selected == 0 && op.Snapshot.Startup == 3, "custom save leaves selected and startup IDs alone");

        // The comparison also clears when an edit restores the original
        // values, without needing to reload the profile.
        op.StartRead(target: saved);
        ReplyActiveProfile(op, 0, 3, saved);
        ReplyStoredProfile(op, 0, changed);
        op.Service(3070);
        Assert(op.Snapshot.MatchesStored == false, "RAM-only edit differs from custom");
        op.StartRead(target: changed);
        ReplyActiveProfile(op, 0, 3, changed);
        ReplyStoredProfile(op, 0, changed);
        op.Service(3080);
        Assert(op.Snapshot.MatchesStored == true, "restoring original timing clears modified state");
    }

    private static void ProfileLiveEdit()
    {
        ProfileOperation op = new();
        Dictionary<int, int> saved = SampleProfile();
        saved[10] = 21;
        saved[11] = 42;
        Dictionary<int, int> draft = new(saved) { [0] = 65 };
        Assert(op.StartEdit(draft).Length == 0, "no live edit before initial read");
        op.StartRead();
        ReplyActiveProfile(op, 4, 2, saved);
        ReplyStoredProfile(op, 4, saved);
        op.Service(0);

        // A single live change writes RAM and reads back only that field.
        Equal(op.StartEdit(draft).ToList(), new[] { "VMP0065", "?VMP00" }, "fast live edit");
        Assert(op.Busy && op.Snapshot.Values[0] == 50 && op.Snapshot.MatchesStored == true, "no optimistic display");
        Assert(op.StartEdit(saved).Length == 0 && op.StartSave(0).Length == 0 && op.StartSaveStartup().Length == 0,
            "serialize edits, reloads and saves");
        op.Reply("VMP0065");
        Assert(op.Service(1).Length == 0 && !op.Busy && op.Snapshot.Values[0] == 65 &&
            op.Snapshot.MatchesStored == false && op.Snapshot.Startup == 2, "readback updates RAM comparison only");
        Assert(op.StartEdit(draft).Length == 0 && !op.Busy, "unchanged input does not write");
        Equal(op.StartEdit(saved).ToList(), new[] { "VMP0050", "?VMP00" }, "restore original");
        op.Reply("VMP0050");
        op.Service(2);
        Assert(op.Snapshot.MatchesStored == true, "exact match clears asterisk");

        // Reject invalid input without changing RAM. A valid new pair is
        // ordered so the intermediate breakpoints are also valid.
        Dictionary<int, int> pair = new(saved) { [10] = 50 };
        Assert(op.StartEdit(pair).Length == 0, "invalid boundary pair never dispatched");
        pair[11] = 60;
        Equal(op.StartEdit(pair).ToList(), new[] { "VMP1160", "VMP1050", "?VMP10", "?VMP11" }, "safe pair update");
        op.Reply("VMP1050");
        op.Service(3);
        Assert(op.Busy, "wait for both readbacks");
        op.Reply("VMP1160");
        op.Service(4);
        Assert(op.Snapshot.Values[10] == 50 && op.Snapshot.Values[11] == 60 && op.Snapshot.MatchesStored == false, "both confirmed");

        // A refused write returns the actual value, not the desired one.
        pair[15] = -125;
        Equal(op.StartEdit(pair).ToList(), new[] { "VMP15-125", "?VMP15" }, "signed live offset");
        op.Reply("VMP150");
        op.Service(5);
        Assert(op.Snapshot.Values[15] == 0 && op.Snapshot.Message == "Profile not fully confirmed by Mini.", "rejected write not treated as success");

        // An unknown reply prevents subsequent edits and saves until
        // a fresh read establishes complete RAM contents.
        op.StartEdit(pair);
        op.Reply("?VMP15");
        op.Service(6);
        Assert(op.Snapshot.MatchesStored == null && !op.Snapshot.Values.ContainsKey(15), "unknown readback invalidates changed field");
        Assert(op.StartEdit(pair).Length == 0 && op.StartSave(0).Length == 0 && op.StartSaveStartup().Length == 0, "require full reread");

        op.StartRead(1);
        ReplyActiveProfile(op, 1, 2, saved);
        ReplyStoredProfile(op, 1, saved);
        op.Service(7);
        op.StartEdit(draft);
        op.Reply("VMP0065");
        op.Service(8);
        op.StartSave(1);
        op.Dispatched("VMSAVE1", 10);
        ReplyStoredProfile(op, 1, draft);
        op.Service(1510);
        Assert(op.Snapshot.MatchesStored == true, "saving selected custom refreshes cached baseline");
        op.StartEdit(saved);
        op.Reply("VMP0050");
        op.Service(1511);
        Assert(op.Snapshot.MatchesStored == false, "live edit uses new custom baseline");
        op.StartEdit(draft);
        op.Reply("VMP0065");
        op.Service(1512);
        Assert(op.Snapshot.MatchesStored == true, "restoring new custom baseline clears asterisk");
    }

    private static void IntegerInput()
    {
        Assert(IntegerText.Accepts("", false) && IntegerText.Accepts("50", false), "unsigned digits and empty draft");
        Assert(!IntegerText.Accepts("5x", false) && !IntegerText.Accepts("5.0", false) &&
            !IntegerText.Accepts("-5", false) && !IntegerText.Accepts(" 5", false), "reject non-digits");
        Assert(IntegerText.Accepts("-", true) && IntegerText.Accepts("-125", true) &&
            IntegerText.Accepts("125", true), "signed offsets and intermediate minus");
        Assert(!IntegerText.Accepts("12-5", true) && !IntegerText.Accepts("--5", true) &&
            !IntegerText.Accepts("+5", true), "minus only at beginning");
        Assert(!IntegerText.AcceptsInsertion("50", 2, 2, "x", false), "ignore letter without changing value");
        Assert(IntegerText.AcceptsInsertion("50", 0, 2, "65", false), "replace selection");
        Assert(IntegerText.AcceptsInsertion("-125", 4, 0, "80", true), "reversed selection");
        Assert(IntegerText.AcceptsInsertion("125", 0, 0, "-", true), "insert minus");
        Assert(!IntegerText.AcceptsInsertion("-125", 1, 1, "-", true), "reject second minus");
        Assert(!IntegerText.AcceptsInsertion("125", 2, 2, "-", true), "reject misplaced minus");
        Assert(IntegerText.Accepts("999", false), "range checking remains separate");
        Assert(!ProfileFields.All[0].TryRead("999", out _) && !ProfileFields.All[0].TryRead("", out _), "invalid draft never sent");
    }

    private static void TcpPortSettings()
    {
        ConnectionOptions options = new("COM40", TransportMode.Tcp, "", "");
        Assert(options.OtrspTcpPort == 17701 && options.WinkeyTcpPort == 17702, "legacy default TCP ports");
        options.Validate();
        (options with { OtrspTcpPort = 1, WinkeyTcpPort = 65535 }).Validate();
        foreach (var invalid in new[]
        {
            options with { OtrspTcpPort = 0 },
            options with { WinkeyTcpPort = 65536 },
            options with { OtrspTcpPort = -1 },
            options with { WinkeyTcpPort = options.OtrspTcpPort }
        })
        {
            bool rejected = false;
            try { invalid.Validate(); }
            catch (ArgumentException) { rejected = true; }
            Assert(rejected, "invalid TCP port pair");
        }
        (options with { Mode = TransportMode.Manual, OtrspTcpPort = 0 }).Validate();
    }

    private sealed class BlockedLogStream : MemoryStream
    {
        public readonly ManualResetEventSlim Entered = new(false);
        public readonly ManualResetEventSlim Release = new(false);

        public override void Flush()
        {
            Entered.Set();
            if (!Release.Wait(15000))
            {
                throw new IOException("Test disk timed out");
            }
            base.Flush();
        }
    }

    private static void DiagnosticRecording()
    {
        DiagnosticLog log = new();
        for (int i = 0; i < DiagnosticLog.HistoryLimit + 5; i++)
        {
            log.Add("Record " + i);
        }
        string[] initial = log.Snapshot();
        Assert(initial.Length == DiagnosticLog.HistoryLimit && initial[0] == "Record 5", "bounded log");

        using MemoryStream output = new();
        Assert(log.Start(output, "test"), "start recording");
        using MemoryStream second = new();
        Assert(!log.Start(second, "duplicate"), "cannot start a second writer");
        log.Add("live one");
        log.ClearHistory();
        Assert(log.Snapshot().Length == 0 && log.State.Active, "clear history preserves active recording");
        log.Add("live two");
        Assert(log.Snapshot().SequenceEqual(new[] { "live two" }), "history restarts after clear");
        Assert(log.Stop().Wait(10000), "recording drains");
        Assert(!log.State.Active && !log.State.Error, "writer closed normally");
        log.Add("after stop");
        string expected = string.Join(Environment.NewLine, initial.Concat(new[] { "live one", "live two" })) + Environment.NewLine;
        Assert(System.Text.Encoding.UTF8.GetString(output.ToArray()) == expected, "exact history plus live data");
        Assert(log.Snapshot().Last() == "after stop", "history continues when file recording stops");

        log.ClearHistory();
        Assert(log.Snapshot().Length == 0 && !log.State.Active, "clear while not recording");
        log.Add("new history");

        // A second capture receives new history and is closed by session end.
        Assert(log.Start(second, "second"), "restart capture");
        log.Add("disconnect");
        Assert(log.Stop(endSession: true).Wait(10000), "disconnect drains the writer");
        Assert(System.Text.Encoding.UTF8.GetString(second.ToArray()) == "new history" + Environment.NewLine + "disconnect" + Environment.NewLine, "new recording excludes cleared history");
        using MemoryStream third = new();
        Assert(!log.Start(third, "ended"), "no recording on an ended session");

        log.BeginSession();
        log.Add("next session");
        Assert(log.Snapshot().SequenceEqual(new[] { "new history", "disconnect", "next session" }), "history survives reconnect");
        Assert(log.Start(third, "reconnected"), "recording allowed after reconnect");
        Assert(log.Stop(endSession: true).Wait(10000), "reconnected recording drains");
        Assert(System.Text.Encoding.UTF8.GetString(third.ToArray()) == string.Join(Environment.NewLine, log.Snapshot()) + Environment.NewLine, "reconnect backfills retained history");

        // Simulate an unusable disk stream. Failure must be visible and
        // must never disable subsequent in-memory diagnostics.
        DiagnosticLog failed = new();
        MemoryStream closed = new();
        closed.Dispose();
        Assert(failed.Start(closed, "failed"), "failed stream accepted by worker");
        Assert(failed.Stop().Wait(10000), "failed writer exits");
        failed.Add("still logging");
        Assert(failed.State.Error && !failed.State.Active && failed.Snapshot()[0] == "still logging", "writer fault contained");

        // Hold the worker at its first flush and fill the disk queue. The
        // producer must still be able to log and report an incomplete file.
        DiagnosticLog slow = new();
        using BlockedLogStream blocked = new();
        try
        {
            Assert(slow.Start(blocked, "slow"), "slow writer starts");
            Assert(blocked.Entered.Wait(5000), "worker reaches blocked disk");
            for (int i = 0; i <= 16384; i++)
            {
                slow.Add("line " + i);
            }
            Assert(slow.State.Error && slow.State.Stopping, "overflow stops recording without blocking producer");
        }
        finally
        {
            blocked.Release.Set();
            Assert(slow.Stop().Wait(10000), "slow writer drains after release");
            blocked.Entered.Dispose();
            blocked.Release.Dispose();
        }
        Assert(slow.State.Error && !slow.State.Active, "overflow remains visible after stop");
        Assert(System.Text.Encoding.UTF8.GetString(blocked.ToArray()).Contains("log is incomplete."), "incomplete file marked");
    }

    private static int preferenceRetries;
    private static int preferenceRetried;
    private static int preferenceRecovered;
    private static int preferenceExhausted;

    private static void PreferencesPersistence()
    {
        string directory = Path.Combine(Path.GetTempPath(), "SO2RMini-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(directory, "preferences.json");
        PanelPreferencesStore store = new(path);
        try
        {
            PanelPreferences defaults = store.Load(out string error);
            Assert(error == null && defaults.Connection == null && !defaults.ConnectOnStartup && defaults.ShowTrayIcon && !defaults.MinimizeOnStartup, "first launch defaults: " + error);
            PanelPreferences expected = new()
            {
                Connection = new("COM40", TransportMode.Serial, "COM15", "COM16"),
                ConnectOnStartup = true,
                ShowTrayIcon = false,
                MinimizeOnStartup = true,
                AlwaysOnTop = true,
                Position = new(-1200, 45)
            };
            Assert(store.Save(expected, out error) && error == null, "first save: " + error);
            CheckPreferenceRoundTrip(store, expected, "all preferences round trip");
            expected.Connection.ValidateAvailablePorts(new[] { "com40", "COM15", "com16" });
            bool rejected = false;
            try { expected.Connection.ValidateAvailablePorts(new[] { "COM40", "COM15" }); }
            catch (ArgumentException) { rejected = true; }
            Assert(rejected, "missing port is not substituted");

            rejected = false;
            try { (expected.Connection with { WinkeyPort = "com15" }).Validate(); }
            catch (ArgumentException) { rejected = true; }
            Assert(rejected, "duplicate COM ports are not allowed");

            PanelPreferences updated = expected with
            {
                Connection = expected.Connection with { Mode = TransportMode.Tcp, OtrspTcpPort = 18101, WinkeyTcpPort = 18102 },
                ConnectOnStartup = false,
                ShowTrayIcon = true,
                MinimizeOnStartup = false,
                Position = new(200, 350)
            };
            Assert(store.Save(updated, out error) && error == null, "replace preferences: " + error);
            CheckPreferenceRoundTrip(store, updated, "updated preferences round trip");
            Assert(Directory.GetFiles(directory).Length == 1, "no temporary file left behind");
            Assert(!File.ReadAllText(path).Contains("VSPEED", StringComparison.Ordinal), "no device configuration saved");
            PanelPreferences pipes = updated with { Connection = updated.Connection with { Mode = TransportMode.Pipes } };
            Assert(store.Save(pipes, out error) && error == null, "pipe save: " + error);
            CheckPreferenceRoundTrip(store, pipes, "pipe preference round trip");

            // A B3C/B3D StartInTray preference migrates to ordinary taskbar
            // minimization. The tray defaults on independently.
            File.WriteAllText(path, "{\"Version\":1,\"StartInTray\":true,\"ConnectOnStartup\":true,\"Connection\":{\"Mini\":\"COM40\",\"Mode\":\"Tcp\"}}");
            PanelPreferences migrated = store.Load(out error);
            Assert(error == null && migrated.Version == 2 && migrated.MinimizeOnStartup && migrated.ShowTrayIcon &&
                migrated.ConnectOnStartup && migrated.Connection?.Mini == "COM40" && migrated.Connection.Mode == TransportMode.Tcp,
                "old start-in-tray migrates and retains connection: " + error);
            Assert(migrated.Connection.OtrspTcpPort == 17701 && migrated.Connection.WinkeyTcpPort == 17702, "old preferences default TCP ports");
            File.WriteAllText(path, "{\"Version\":2,\"Connection\":{\"Mini\":\"COM40\",\"Mode\":\"Tcp\"}}");
            PanelPreferences oldV2 = store.Load(out error);
            Assert(error == null && oldV2.Connection.OtrspTcpPort == 17701 && oldV2.Connection.WinkeyTcpPort == 17702, "version 2 preferences default TCP ports: " + error);
            Assert(store.Save(migrated, out error) && error == null, "migrated preference save: " + error);
            CheckPreferenceRoundTrip(store, migrated, "migrated preference round trip");
            Assert(!File.ReadAllText(path).Contains("StartInTray", StringComparison.Ordinal), "migrated preference uses new names");
            File.WriteAllText(path, "{\"Version\":1,\"StartInTray\":false}");
            migrated = store.Load(out error);
            Assert(error == null && !migrated.MinimizeOnStartup && migrated.ShowTrayIcon, "old visible startup remains visible: " + error);

            File.WriteAllText(path, "{ broken json");
            defaults = store.Load(out error);
            Assert(error != null && defaults.Connection == null && !defaults.ConnectOnStartup, "malformed preferences do not auto-connect");
            Assert(store.Save(expected with { Version = 99 }, out error), "future version fixture: " + error);
            defaults = store.Load(out error);
            Assert(error != null && !defaults.ConnectOnStartup, "unsupported version does not auto-connect");
            Assert(store.Save(expected with { Connection = expected.Connection with { Mode = (TransportMode)99 } }, out error), "invalid transport fixture: " + error);
            defaults = store.Load(out error);
            Assert(error != null && !defaults.ConnectOnStartup, "unknown transport does not auto-connect");
        }
        catch (Exception ex)
        {
            throw new Exception("Preference fixture: " + path + Environment.NewLine + ex, ex);
        }
        finally
        {
            preferenceRetries += store.ReplacementRetries;
            preferenceRetried += store.RetriedReplacements;
            preferenceRecovered += store.RecoveredReplacements;
            preferenceExhausted += store.ExhaustedReplacements;
            if (Directory.Exists(directory))
            {
                try
                {
                    Directory.Delete(directory, true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Console.WriteLine($"Fixture cleanup failed: {directory}; HRESULT=0x{ex.HResult:X8}; {ex}");
                }
            }
        }
    }

    private static void CheckPreferenceRoundTrip(PanelPreferencesStore store, PanelPreferences expected, string description)
    {
        PanelPreferences actual = store.Load(out string error);
        Assert(error == null, description + " load: " + error);
        Assert(actual == expected, description + ": expected " + expected + "; actual " + actual);
    }

    public static int RunPreferences(int count)
    {
        int failed = 0;
        preferenceRetries = preferenceRetried = preferenceRecovered = preferenceExhausted = 0;
        for (int i = 1; i <= count; i++)
        {
            try
            {
                PreferencesPersistence();
            }
            catch (Exception ex)
            {
                failed++;
                Console.WriteLine($"FAIL PreferencesPersistence iteration {i}: {ex}");
            }
        }
        Console.WriteLine($"{count - failed}/{count} preference tests passed");
        Console.WriteLine($"Replacement retries: {preferenceRetries}; replacements retried: {preferenceRetried}; recovered: {preferenceRecovered}; exhausted: {preferenceExhausted}");
        return failed == 0 ? 0 : 1;
    }

    private static void PreferenceReplacementFaults()
    {
        CheckReplacementFault(unchecked((int)0x80070005), 1, true, 2, new[] { 10 });
        CheckReplacementFault(unchecked((int)0x80070020), 2, true, 3, new[] { 10, 25 });
        CheckReplacementFault(unchecked((int)0x80070021), 5, true, 6, new[] { 10, 25, 50, 100, 200 });
        CheckReplacementFault(unchecked((int)0x80070005), 6, false, 6, new[] { 10, 25, 50, 100, 200 });
        CheckReplacementFault(unchecked((int)0x80070070), 6, false, 1, Array.Empty<int>());
    }

    private static void CheckReplacementFault(int hresult, int failures, bool success, int expectedAttempts, int[] expectedDelays)
    {
        string directory = Path.Combine(Path.GetTempPath(), "SO2RMini-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(directory, "preferences.json");
        PanelPreferences original = new() { AlwaysOnTop = true };
        PanelPreferences updated = original with { AlwaysOnTop = false };
        PanelPreferencesStore initial = new(path);
        try
        {
            Assert(initial.Save(original, out string error), "fault fixture initial save: " + error);
            string originalJson = File.ReadAllText(path);
            string temporary = null;
            int attempts = 0;
            List<int> delays = new();
            PanelPreferencesStore store = new(path, (source, destination) =>
            {
                attempts++;
                temporary ??= source;
                Assert(source == temporary && File.Exists(source), "retry uses same temporary file");
                Assert(destination == path && File.ReadAllText(path) == originalJson, "original preserved before replacement");
                if (attempts <= failures)
                {
                    if (hresult == unchecked((int)0x80070005))
                    {
                        throw new UnauthorizedAccessException("injected access denied");
                    }
                    throw new IOException("injected replacement error", hresult);
                }
                File.Move(source, destination, true);
            }, delays.Add);
            Assert(store.Save(updated, out error) == success, "fault save outcome: " + error);
            Assert(attempts == expectedAttempts && delays.SequenceEqual(expectedDelays), "bounded retry schedule");
            Assert(store.ReplacementRetries == expectedDelays.Length, "retry count");
            Assert(store.RetriedReplacements == (expectedDelays.Length > 0 ? 1 : 0), "retried count");
            Assert(store.RecoveredReplacements == (success ? 1 : 0), "recovered count");
            Assert(store.ExhaustedReplacements == (!success && expectedDelays.Length > 0 ? 1 : 0), "exhausted count");
            Assert(success ? error == null : error != null && error.Contains($"HRESULT=0x{hresult:X8}"), "fault diagnostics");
            CheckPreferenceRoundTrip(initial, success ? updated : original, "fault fixture final preferences");
            if (!success)
            {
                Assert(File.ReadAllText(path) == originalJson, "failed replacement preserves original bytes");
            }
            Assert(Directory.GetFiles(directory).Length == 1, "fault fixture temporary cleanup");
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, true);
            }
        }
    }

    private static ConfigurationBackup SampleConfiguration()
    {
        Dictionary<string, int> fields = PanelSettings.All.ToDictionary(s => s.Name, s => s.Min);
        fields["VPROFILE"] = 2;
        fields["VPSTART"] = 2;
        fields["VINITTX"] = 1;
        fields["VINITRX"] = 0;
        foreach (int? slot in new int?[] { null, 0, 1 })
        {
            string[] names = ConfigurationBackup.TableNames(slot);
            for (int i = 0; i < names.Length; i++)
            {
                fields[names[i]] = ProfileFields.All[i].Min;
            }
        }
        return ConfigurationBackup.FromFields(fields);
    }

    private static void ConfigurationBackupRoundTrip()
    {
        ConfigurationBackup sample = SampleConfiguration();
        sample.Fields["VINITRX"] = 3;
        sample.Fields["VMP15"] = -125;
        Assert(sample.Validate(out string error), error);
        ConfigurationBackup newer = ConfigurationBackup.FromFields(sample.Fields, "1.2.3");
        Assert(ConfigurationBackup.Parse(newer.ToJson()).Firmware == "1.2.3", "firmware identification is provenance");
        string json = sample.ToJson();
        ConfigurationBackup restored = ConfigurationBackup.Parse(json);
        Assert(restored.Fields.Count == ConfigurationBackup.Names.Length &&
            sample.Fields.All(p => restored.Fields[p.Key] == p.Value), "every backup field round trips");
        Assert(ConfigurationBackup.Write("VINITRX", 3) == "VINITRX2S" &&
            ConfigurationBackup.TryRead("VINITRX", "VINITRX2S", out int stereo) && stereo == 3, "startup stereo");
        Assert(!ConfigurationBackup.TryRead("VMP00", "?VMP00", out _) &&
            !ConfigurationBackup.TryRead("VMP00", "VMP0099", out _), "malformed and out of range replies");

        void Reject(string input)
        {
            bool failed = false;
            try { ConfigurationBackup.Parse(input); }
            catch (Exception) { failed = true; }
            Assert(failed, "invalid file must be rejected");
        }
        Reject(json.Replace("\"FormatVersion\": 1", "\"FormatVersion\": 99"));
        Reject(json.Replace("\"Firmware\": \"0.9-dev19\"", "\"Firmware\": \"\""));
        Reject(json.Replace("\"VINITRX\": 3", "\"VINITRX\": 4"));
        Reject(json.Replace("\"VINITRX\": 3", "\"VINITRX\": 3, \"VINITRX\": 0"));
        Reject(json.Replace("\"VINITRX\": 3", "\"VINITRX\": 3, \"KT41\": 1"));
        Reject(json.Replace("\"VINITRX\": 3", "\"missing\": 3"));
        Reject(json.Replace("\"VMP10\": 0", "\"VMP10\": 40").Replace("\"VMP11\": 0", "\"VMP11\": 20"));
        Reject("{" + new string(' ', ConfigurationBackup.MaxFileBytes) + "}");
        Assert(!ConfigurationBackup.IsTransferCommand("KT41") && !ConfigurationBackup.IsTransferCommand("VRESET") &&
            !ConfigurationBackup.IsTransferCommand("TX1") && !ConfigurationBackup.IsTransferCommand("?X") &&
            !ConfigurationBackup.IsTransferCommand("VMP0015125") && !ConfigurationBackup.IsTransferCommand("VSAVE") &&
            ConfigurationBackup.IsTransferCommand("VPSAVE"), "restricted maintenance whitelist");
    }

    private static void ConfigurationTransferProtocol()
    {
        ConfigurationBackup original = SampleConfiguration();
        ConfigurationBackup target = SampleConfiguration();
        target.Fields["MAP1"] = 2;
        target.Fields["MAP2"] = 2;
        target.Fields["VSPEED"] = 30;
        target.Fields["VINITTX"] = 2;
        target.Fields["VINITRX"] = 3;
        target.Fields["VPSTART"] = 0;
        target.Fields["VPROFILE"] = 4;
        target.Fields["VMP0000"] = 65;
        target.Fields["VMP0010"] = 30;
        target.Fields["VMP0011"] = 40;
        target.Fields["VMP0115"] = -125;
        target.Fields["VMP00"] = 75;
        target.Fields["VMP15"] = 125;
        Assert(target.Validate(out string error), error);

        // Model the dev9 storage rules: VPROFILE reloads the selected
        // table, VMSAVE copies RAM to a slot, VPSAVE persists only the
        // startup ID. The destination has distinct general EEPROM values
        // that were not read by the backup operation.
        Dictionary<string, int> actual = new(original.Fields);
        string[] generalNames = ConfigurationBackup.General.Where(name => name != "VPROFILE" && name != "VPSTART").ToArray();
        Dictionary<string, int> savedGeneral = generalNames.ToDictionary(name => name, name => original.Fields[name]);
        savedGeneral["VSPEED"] = 18;
        savedGeneral["VWEIGHT"] = 55;
        savedGeneral["MAP2"] = 2;
        savedGeneral["VINITTX"] = 1;
        savedGeneral["VINITRX"] = 1;
        Dictionary<string, int> originalSavedGeneral = new(savedGeneral);
        string[] activeNames = ConfigurationBackup.TableNames(null);
        List<string> trace = new();
        var transfer = new ConfigurationTransfer();
        double now = 0;
        void Execute(ConfigurationBackup backup, bool rejectMap = false)
        {
            Assert(transfer.Start(backup), "start transfer");
            for (int n = 0; transfer.Busy && n < 200; n++)
            {
                now += 1600;
                string[] commands = transfer.Service(now);
                Assert(commands.Length <= 256, "bounded dispatcher batch");
                foreach (string command in commands)
                {
                    Assert(ConfigurationBackup.IsTransferCommand(command), "only admissible commands");
                    trace.Add(command);
                    if (command[0] == '?')
                    {
                        string name = command.Substring(1);
                        transfer.Reply(ConfigurationBackup.Write(name, actual[name]));
                    }
                    else if (command == "VPSAVE")
                    {
                        actual["VPSTART"] = actual["VPROFILE"];
                    }
                    else if (command == "VSAVE")
                    {
                        // A forbidden save would persist all current
                        // general settings, not just the profile ID.
                        foreach (string name in generalNames) { savedGeneral[name] = actual[name]; }
                        actual["VPSTART"] = actual["VPROFILE"];
                    }
                    else if (command.StartsWith("VMSAVE", StringComparison.Ordinal))
                    {
                        string[] names = ConfigurationBackup.TableNames(command[6] - '0');
                        for (int k = 0; k < names.Length; k++) { actual[names[k]] = actual[activeNames[k]]; }
                    }
                    else if (command.StartsWith("VPROFILE", StringComparison.Ordinal))
                    {
                        int selected = command[8] - '0';
                        actual["VPROFILE"] = selected;
                        string[] names = selected < 2 ? ConfigurationBackup.TableNames(selected) : activeNames;
                        for (int k = 0; k < names.Length; k++)
                        {
                            actual[activeNames[k]] = selected < 2 ? actual[names[k]] : original.Fields[names[k]];
                        }
                    }
                    else
                    {
                        string name = ConfigurationBackup.General.Concat(activeNames).First(x =>
                            ConfigurationBackup.TryRead(x, command, out int v) && ConfigurationBackup.Write(x, v) == command);
                        ConfigurationBackup.TryRead(name, command, out int value);
                        if (!rejectMap || name != "MAP1") { actual[name] = value; }
                        Assert(ProfileFields.Validate(ConfigurationBackup.Table(actual, null), out _), "valid intermediate breakpoints");
                    }
                }
            }
            Assert(!transfer.Busy, "transfer completed");
        }

        Execute(null);
        Assert(transfer.Succeeded && trace.All(x => x.StartsWith("?")) &&
            transfer.Result.Fields.All(p => p.Value == original.Fields[p.Key]), "export reads without changes");
        trace.Clear();
        Execute(target, true);
        Assert(!transfer.Succeeded && !trace.Contains("VSAVE") && !trace.Contains("VPSAVE") && !trace.Contains("VMSAVE0"), "refused map stops before EEPROM writes");
        trace.Clear();
        Execute(target);
        Assert(transfer.Succeeded && target.Fields.All(p => actual[p.Key] == p.Value) &&
            target.Fields.All(p => transfer.Result.Fields[p.Key] == p.Value), "all fields restored and verified");
        Assert(!trace.Contains("VSAVE") && trace.Count(x => x == "VPSAVE") == 1 &&
            trace.Count(x => x == "VMSAVE0") == 1 && trace.Count(x => x == "VMSAVE1") == 1 &&
            trace.IndexOf("VPSAVE") < trace.LastIndexOf("VPROFILE4"), "profile-only startup save precedes RAM-only selection");
        Assert(originalSavedGeneral.All(p => savedGeneral[p.Key] == p.Value), "destination general EEPROM unchanged");
        trace.Clear();
        Execute(target);
        Assert(transfer.Succeeded && !trace.Contains("VPSAVE") && !trace.Contains("VSAVE") &&
            !trace.Any(x => x.StartsWith("VMSAVE")), "unchanged saved records not rewritten");

        // Restore a RAM-only change while the saved profiles and startup
        // ID already match. This should not dispatch any EEPROM save.
        ConfigurationBackup ramOnly = ConfigurationBackup.FromFields(target.Fields);
        ramOnly.Fields["VSPEED"] = 38;
        ramOnly.Fields["VWEIGHT"] = 60;
        ramOnly.Fields["VMP00"] = 70;
        trace.Clear();
        Execute(ramOnly);
        Assert(transfer.Succeeded && ramOnly.Fields.All(p => actual[p.Key] == p.Value) &&
            !trace.Contains("VPSAVE") && !trace.Contains("VSAVE") && !trace.Any(x => x.StartsWith("VMSAVE")),
            "RAM-only restore needs no EEPROM writes");
        Assert(originalSavedGeneral.All(p => savedGeneral[p.Key] == p.Value), "general EEPROM still unchanged");

        var malformed = new ConfigurationTransfer();
        Assert(malformed.Start(target), "start import");
        string[] initial = malformed.Service(0);
        foreach (string command in initial)
        {
            string name = command.Substring(1);
            malformed.Reply(name == "VINITRX" ? "?VINITRX" : ConfigurationBackup.Write(name, actual[name]));
        }
        Assert(malformed.Service(1).Length == 0 && !malformed.Busy && !malformed.Succeeded,
            "invalid initial readback stops before writes");

        Fixture f = InitialSubscriptionsFor("0.9-dev18", true);
        Assert(!f.Core.TrySubmitConfigurationBatch(new[] { "KT41" }), "tunnel excluded");
        Assert(!f.Core.TrySubmitConfigurationBatch(new[] { "VSAVE" }), "general EEPROM save excluded from transfer");
        Assert(f.Core.TrySubmitConfigurationBatch(new[] { "VSPEED30", "?VINITRX" }), "backup may restore preset on pot hardware");
        f.Step(); f.ExpectSent("VSPEED30");
        f.Step(); f.ExpectSent("?VINITRX");
        f.Core.Receive("VINITRX2S");
        f.ExpectReceived("Panel:VINITRX2S");
        f.Core.SetLoggerAttached(true);
        Assert(!f.Core.TrySubmitConfigurationBatch(new[] { "?VPSTART" }), "logger ownership excludes maintenance");
    }

    private static void MiniBaudPacing()
    {
        Assert(BridgeCore.MiniBaudRate == 38400, "physical Mini baud");
        Fixture f = new Fixture();
        f.Core.Submit(Client.Panel, "TX2");
        f.Core.Submit(Client.Panel, "RX2");
        f.Step(); f.ExpectSent("TX2");
        f.Step(1.0); f.ExpectSent(); // 4 bytes take 1.042 ms.
        f.Step(0.1); f.ExpectSent("RX2");
    }

    private static void ManualSpeedCoalescing()
    {
        ManualSpeedQueue queue = new();
        int confirmed = 25;
        Assert(!queue.Target.HasValue && !queue.TryTake(out _), "no initial request");
        Assert(!queue.Set(4, 5, 99) && !queue.Set(61, 20, 60) && !queue.Set(25, 60, 20), "invalid requests and limits rejected");
        Assert(queue.Adjust(1, () => confirmed, 20, 60) && queue.TryTake(out int first) && first == 26, "one wheel step");
        Assert(queue.InFlight, "write awaits readback");
        Assert(queue.Adjust(5, () => confirmed, 20, 60) && queue.Adjust(-2, () => confirmed, 20, 60), "wheel accumulates from latest target");
        Assert(queue.Target == 29 && !queue.TryTake(out _), "only one write in flight");
        confirmed = 26;
        queue.Complete(true);
        Assert(queue.TryTake(out int second) && second == 29, "only newest pending speed is sent");
        Assert(queue.Set(60, 20, 60) && !queue.Adjust(1, () => confirmed, 20, 60), "direct entry replaces pending; upper clamp");
        Assert(queue.Adjust(-1000, () => confirmed, 20, 60) && queue.Target == 20, "lower clamp");
        queue.Complete(true);
        Assert(queue.TryTake(out int third) && third == 20, "latest clamped request");
        Assert(queue.Adjust(1, () => confirmed, 20, 60), "pending while in flight");
        queue.DropPending();
        Assert(queue.InFlight && queue.Target == 20, "ownership loss drops unsent target only");
        queue.Complete(true);
        Assert(!queue.Target.HasValue && !queue.TryTake(out _), "no stale send after ownership loss");
        confirmed = 40;
        Assert(queue.Adjust(1, () => confirmed, 20, 60) && queue.TryTake(out int fourth) && fourth == 41, "new confirmed base");
        Assert(queue.Set(50, 20, 60), "another pending target");
        queue.Complete(false);
        Assert(!queue.InFlight && !queue.TryTake(out _), "unconfirmed write clears pending requests");
        Assert(queue.Set(50, 20, 60) && queue.TryTake(out _), "new direct request");
        Assert(queue.Set(50, 20, 60), "duplicate target");
        queue.Complete(true);
        Assert(!queue.TryTake(out _), "duplicate confirmed target does not generate a write");
    }

    public static int Run()
    {
        Action[] tests = { ManualSpeedCoalescing, MiniBaudPacing, InitialSubscriptions, SpeedReporting, EventFiltering, EchoControl, QueryRouting, OwnershipAndTunnel, SessionBoundaryAndFaults, Framing, DisconnectCleanup, ShutdownCleanup, WinkeyFraming, ClientFraming, ExtendedPanelSettings, RadioMappingOperation, FactoryResetProtocol, DeviceSettingsProgress, CombinedKeyerModes, OperatorSpeedLimits, ProfileCommands, ProfileProgress, ProfileComparison, ProfileLiveEdit, IntegerInput, TcpPortSettings, DiagnosticRecording, PreferencesPersistence, PreferenceReplacementFaults, ConfigurationBackupRoundTrip, ConfigurationTransferProtocol };
        int failed = 0;
        foreach (Action test in tests)
        {
            try
            {
                test();
                Console.WriteLine("PASS " + test.Method.Name);
            }
            catch (Exception ex)
            {
                failed++;
                Console.WriteLine("FAIL " + test.Method.Name + ": " + ex.Message);
            }
        }
        Console.WriteLine("{0}/{1} test groups passed", tests.Length - failed, tests.Length);
        return failed == 0 ? 0 : 1;
    }
}
