// Copyright (c) 2026 Paul Young, K1XM
// SPDX-License-Identifier: BSD-3-Clause
// See LICENSE for terms.
using System;
using System.IO;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

// Only the transport knows whether a logger uses a socket, pipe or
// virtual serial port. The protocol dispatcher never depends on those APIs.
internal interface IClientListener : IDisposable
{
    Task<ClientConnection> AcceptAsync(CancellationToken token);
}

internal sealed class TcpClientListener : IClientListener
{
    private readonly TcpListener listener;
    public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

    public TcpClientListener(int port)
    {
        listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start(1);
    }

    public async Task<ClientConnection> AcceptAsync(CancellationToken token)
    {
        TcpClient client = await listener.AcceptTcpClientAsync(token);
        client.NoDelay = true;
        return new ClientConnection(client.GetStream(), client, false);
    }

    public void Dispose()
    {
        listener.Stop();
    }
}

internal sealed class WindowsPipeListener : IClientListener
{
    private readonly string name;

    public WindowsPipeListener(string name)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Legacy message-mode named pipes require Windows.");
        }
        this.name = name;
    }

    public async Task<ClientConnection> AcceptAsync(CancellationToken token)
    {
        // The constructor rejects non-Windows platforms. Linux/macOS pipes
        // are byte streams; a port must define compatible framing instead.
#pragma warning disable CA1416
        NamedPipeServerStream pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1,
            PipeTransmissionMode.Message, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 4096, 4096);
#pragma warning restore CA1416
        try
        {
            await pipe.WaitForConnectionAsync(token);
            return new ClientConnection(pipe, pipe, true);
        }
        catch
        {
            pipe.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        // The waiting/connected pipe belongs to AcceptAsync/the connection.
    }
}

internal sealed class ClientConnection : IDisposable
{
    private readonly Stream stream;
    private readonly IDisposable owner;
    private readonly bool messagePerByte;
    private readonly CancellationTokenSource closed = new CancellationTokenSource();
    private readonly Channel<byte[]> outgoing = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(256)
    {
        FullMode = BoundedChannelFullMode.Wait,
        SingleReader = true,
        SingleWriter = false
    });
    private int disposed;

    public ClientConnection(Stream stream, IDisposable owner, bool messagePerByte)
    {
        this.stream = stream;
        this.owner = owner;
        this.messagePerByte = messagePerByte;
    }

    public bool TrySend(byte[] bytes)
    {
        if (Volatile.Read(ref disposed) != 0)
        {
            return false;
        }
        return outgoing.Writer.TryWrite(bytes);
    }

    // A stalled writer cannot block the dispatcher. If either side fails,
    // close the transport to unblock the other side, then detach once.
    public async Task RunAsync(Action<byte[]> received, CancellationToken token, Action<string, string> trace = null)
    {
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(token, closed.Token);
        Task reading = ReadAsync(received, linked.Token, trace);
        Task writing = WriteAsync(linked.Token, trace);
        try
        {
            await Task.WhenAny(reading, writing);
        }
        finally
        {
            linked.Cancel();
            Dispose();
            await Task.WhenAll(reading, writing);
        }
    }

    private async Task ReadAsync(Action<byte[]> received, CancellationToken token, Action<string, string> trace)
    {
        byte[] buffer = new byte[512];
        while (!token.IsCancellationRequested)
        {
            int count;
            trace?.Invoke("WK READ WAIT", "");
            try
            {
                count = await stream.ReadAsync(buffer.AsMemory(), token);
            }
            catch (Exception ex)
            {
                trace?.Invoke("WK READ FAIL", ex.GetType().Name + ": " + ex.Message);
                throw;
            }
            if (count == 0)
            {
                trace?.Invoke("WK READ EOF", "");
                return;
            }
            byte[] data = buffer.AsSpan(0, count).ToArray();
            // Record actual transport input before handing it to the dispatcher.
            trace?.Invoke("WK READ", Convert.ToHexString(data));
            received(data);
        }
    }

    private async Task WriteAsync(CancellationToken token, Action<string, string> trace)
    {
        await foreach (byte[] bytes in outgoing.Reader.ReadAllAsync(token))
        {
            if (messagePerByte)
            {
                // The original Windows logger interface reads a single
                // byte per pipe message, for BOTH OTRSP and WinKey.
                for (int i = 0; i < bytes.Length; i++)
                {
                    if (trace == null)
                    {
                        await stream.WriteAsync(bytes.AsMemory(i, 1), token);
                    }
                    else
                    {
                        await WriteChunkAsync(bytes.AsMemory(i, 1), token, trace);
                    }
                }
            }
            else
            {
                if (trace == null)
                {
                    await stream.WriteAsync(bytes.AsMemory(), token);
                }
                else
                {
                    await WriteChunkAsync(bytes.AsMemory(), token, trace);
                }
            }
        }
    }

    // Keep the exact original write granularity and await semantics. A completed
    // write proves that the OS accepted the bytes, not that the logger read them.
    private async Task WriteChunkAsync(ReadOnlyMemory<byte> bytes, CancellationToken token, Action<string, string> trace)
    {
        string hex = Convert.ToHexString(bytes.Span);
        trace("WK WRITE START", hex);
        try
        {
            await stream.WriteAsync(bytes, token);
        }
        catch (Exception ex)
        {
            trace("WK WRITE FAIL", hex + " " + ex.GetType().Name + ": " + ex.Message);
            throw;
        }
        trace("WK WRITE DONE", hex);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }
        outgoing.Writer.TryComplete();
        closed.Cancel();
        try
        {
            owner.Dispose();
        }
        catch (IOException)
        {
            // The transport is already closed or failed.
        }
    }
}
