// Copyright (c) 2026 Paul Young, K1XM
// SPDX-License-Identifier: BSD-3-Clause
// See LICENSE for terms.
using System;
using System.Collections.Concurrent;
using System.Linq;
using System.IO;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

internal static class TransportTests
{
    // Exercise actual transports and output queue using a simulated peer.
    // The dispatcher and command ownership are covered separately by --selftest.
    private static async Task Exercise(IClientListener listener, Func<CancellationToken, Task<Stream>> connect, bool pipe)
    {
        using (listener)
        using (CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8)))
        {
            CancellationToken token = timeout.Token;
            Task<ClientConnection> accepting = listener.AcceptAsync(token);
            using Stream peer = await connect(token);
            using ClientConnection accepted = await accepting;
            TaskCompletionSource<bool> all = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            OtrspInputFramer framer = new OtrspInputFramer(line =>
            {
                if (line != "?TX")
                {
                    all.TrySetException(new Exception("Unexpected client command " + line));
                }
                else if (!accepted.TrySend(Encoding.ASCII.GetBytes("TX2\r")))
                {
                    all.TrySetException(new Exception("Output queue refused response"));
                }
                else
                {
                    all.TrySetResult(true);
                }
            });
            ConcurrentQueue<(string Kind, string Hex)> trace = new();
            TaskCompletionSource<bool> finalWrite = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Task server = accepted.RunAsync(framer.Feed, token, (kind, hex) =>
            {
                trace.Enqueue((kind, hex));
                if (kind == "WK WRITE DONE" && hex == (pipe ? "FF" : "000AC4FF"))
                {
                    finalWrite.TrySetResult(true);
                }
            });
            try
            {
                await peer.WriteAsync(Encoding.ASCII.GetBytes("?T").AsMemory(), token);
                await peer.WriteAsync(Encoding.ASCII.GetBytes("X\r").AsMemory(), token);
                await all.Task.WaitAsync(token);
                byte[] response = new byte[4];
                for (int read = 0; read < response.Length;)
                {
                    int n = await peer.ReadAsync(response.AsMemory(read), token);
                    if (n == 0 || (pipe && n != 1))
                    {
                        throw new Exception("Invalid output stream or message framing");
                    }
                    read += n;
                }
                if (Encoding.ASCII.GetString(response) != "TX2\r")
                {
                    throw new Exception("Wrong OTRSP reply");
                }
                byte[] binary = { 0x00, 0x0A, 0xC4, 0xFF };
                if (!accepted.TrySend(binary))
                {
                    throw new Exception("Binary response queue refused data");
                }
                for (int read = 0; read < response.Length;)
                {
                    int n = await peer.ReadAsync(response.AsMemory(read), token);
                    if (n == 0 || (pipe && n != 1))
                    {
                        throw new Exception("Invalid binary stream");
                    }
                    read += n;
                }
                if (!response.AsSpan().SequenceEqual(binary))
                {
                    throw new Exception("Binary bytes changed in transport");
                }
                // Wait for the actual final write completion record before closing
                // the peer; a read by the peer can precede the writer continuation.
                await finalWrite.Task.WaitAsync(token);
                var records = trace.ToArray();
                string[] expectedWrites = pipe
                    ? new[] { "54", "58", "32", "0D", "00", "0A", "C4", "FF" }
                    : new[] { "5458320D", "000AC4FF" };
                if (string.Concat(records.Where(r => r.Kind == "WK READ").Select(r => r.Hex)) != "3F54580D" ||
                    !records.Where(r => r.Kind == "WK WRITE START").Select(r => r.Hex).SequenceEqual(expectedWrites) ||
                    !records.Where(r => r.Kind == "WK WRITE DONE").Select(r => r.Hex).SequenceEqual(expectedWrites) ||
                    records.Any(r => r.Kind == "WK WRITE FAIL"))
                {
                    throw new Exception("Unexpected transport trace");
                }
                peer.Dispose();
                try { await server.WaitAsync(token); }
                catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
                catch (IOException) when (!token.IsCancellationRequested) { }
            }
            finally
            {
                accepted.Dispose();
                try { await server.WaitAsync(token); }
                catch (OperationCanceledException) { }
                catch (IOException) { }
            }
        }
    }

    // Physical/virtual null-modem test; no Mini or logger is required.
    public static async Task<int> RunSerial(string bridgePort, string peerPort, int baud)
    {
        try
        {
            if (string.Equals(bridgePort, peerPort, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("Use two ends of a virtual serial pair.");
            }
            using SerialClientListener listener = new SerialClientListener(bridgePort, baud);
            using SerialClientStream peer = new SerialClientStream(peerPort, baud);
            using CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            CancellationToken token = timeout.Token;
            using CancellationTokenSource serverStop = CancellationTokenSource.CreateLinkedTokenSource(token);
            using ClientConnection connection = await listener.AcceptAsync(token);
            byte[] expected = { 0x00, 0x02, 0x0A, 0x0D, 0x11, 0x13, 0x41, 0x80, 0xC4, 0xFF };
            ConcurrentQueue<byte> input = new ConcurrentQueue<byte>();
            TaskCompletionSource<bool> wrote = new(TaskCreationOptions.RunContinuationsAsynchronously);
            int sent = 0;
            Task server = connection.RunAsync(bytes =>
            {
                foreach (byte value in bytes)
                {
                    input.Enqueue(value);
                }
                if (!connection.TrySend(bytes))
                {
                    throw new IOException("Serial output queue refused data.");
                }
            }, serverStop.Token, (kind, hex) =>
            {
                if (kind == "WK WRITE DONE")
                {
                    sent += hex.Length / 2;
                    if (sent == expected.Length)
                    {
                        wrote.TrySetResult(true);
                    }
                }
            });
            try
            {
                // Idle across several read timeouts. Idle is not disconnect.
                await Task.Delay(350, token);
                if (server.IsCompleted)
                {
                    throw new IOException("Serial server ended while idle.");
                }
                await peer.WriteAsync(expected.AsMemory(0, 3), token);
                await Task.Delay(20, token);
                await peer.WriteAsync(expected.AsMemory(3), token);
                byte[] reply = new byte[expected.Length];
                for (int read = 0; read < reply.Length;)
                {
                    int n = await peer.ReadAsync(reply.AsMemory(read), token);
                    if (n == 0)
                    {
                        throw new IOException("Unexpected serial EOF.");
                    }
                    read += n;
                }
                await wrote.Task.WaitAsync(token);
                if (!reply.AsSpan().SequenceEqual(expected) || !input.ToArray().AsSpan().SequenceEqual(expected))
                {
                    throw new IOException("Raw serial bytes changed.");
                }
            }
            finally
            {
                serverStop.Cancel();
                try
                {
                    await server.WaitAsync(token);
                }
                catch (Exception ex) when (!token.IsCancellationRequested &&
                    (ex is OperationCanceledException || ex is IOException || ex is ObjectDisposedException || ex is InvalidOperationException))
                {
                    // Closing the local port can interrupt an outstanding read.
                }
            }
            Console.WriteLine($"PASS serial binary round trip and idle/shutdown: {bridgePort} <-> {peerPort} at {baud}");
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine("FAIL serial test: " + ex);
            return 1;
        }
    }

    public static async Task<int> Run()
    {
        try
        {
            TcpClientListener tcp = new TcpClientListener(0);
            await Exercise(tcp, async token =>
            {
                TcpClient client = new TcpClient();
                await client.ConnectAsync(IPAddress.Loopback, tcp.Port, token);
                return client.GetStream();
            }, false);
            Console.WriteLine("PASS TCP byte stream");
            if (OperatingSystem.IsWindows())
            {
                string name = "SO2RMiniBridgeTest-" + Guid.NewGuid().ToString("N");
                await Exercise(new WindowsPipeListener(name), async token =>
                {
                    NamedPipeClientStream client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
                    await client.ConnectAsync(token);
                    // Windows-only test (guarded above); Linux/macOS ports
                    // require byte-stream framing and corresponding tests.
#pragma warning disable CA1416
                    client.ReadMode = PipeTransmissionMode.Message;
#pragma warning restore CA1416
                    return client;
                }, true);
                Console.WriteLine("PASS Windows pipe message framing");
            }
            else
            {
                Console.WriteLine("SKIP Windows pipe test (Windows only)");
            }
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine("FAIL transport test: " + ex);
            return 1;
        }
    }
}
