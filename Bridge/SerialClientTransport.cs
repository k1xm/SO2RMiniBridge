// Copyright (c) 2026 Paul Young, K1XM
// SPDX-License-Identifier: BSD-3-Clause
// See LICENSE for terms.
using System;
using System.IO;
using System.IO.Ports;
using System.Threading;
using System.Threading.Tasks;

// A serial endpoint has no reliable peer-connect or peer-disconnect event.
// Each explicit enable opens a fresh port and creates exactly one session.
// The caller, not modem-control inputs, decides when that session ends.
internal sealed class SerialClientListener : IClientListener
{
    private SerialClientStream waiting;

    public SerialClientListener(string name, int baud)
    {
        waiting = new SerialClientStream(name, baud);
    }

    public Task<ClientConnection> AcceptAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        SerialClientStream stream = Interlocked.Exchange(ref waiting, null);
        if (stream == null)
        {
            throw new InvalidOperationException("Serial endpoint must be explicitly reopened.");
        }
        return Task.FromResult(new ClientConnection(stream, stream, false));
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref waiting, null)?.Dispose();
    }
}

// Use the SerialPort synchronous byte API with finite timeouts on workers.
// An idle read timeout is not EOF. Never apply line or text encoding to the
// WinKey stream. Avoid depending on cancellation of SerialPort.BaseStream
// asynchronous reads; cancellation is checked at least at each read timeout.
internal sealed class SerialClientStream : Stream
{
    private readonly SerialPort port;
    private int disposed;

    public SerialClientStream(string name, int baud)
    {
        port = new SerialPort(name, baud, Parity.None, 8, StopBits.One)
        {
            Handshake = Handshake.None,
            DtrEnable = true,
            RtsEnable = true,
            DiscardNull = false,
            ParityReplace = 0,
            ReadTimeout = 100,
            WriteTimeout = 500
        };
        try
        {
            port.Open();
            // Enable only while the logger is closed. Do not carry bytes from
            // an old session into the new WinKey parser or OTRSP line framer.
            port.DiscardInBuffer();
            port.DiscardOutBuffer();
        }
        catch
        {
            port.Dispose();
            throw;
        }
    }

    public override bool CanRead => Volatile.Read(ref disposed) == 0;
    public override bool CanWrite => CanRead;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count) => port.Read(buffer, offset, count);
    public override void Write(byte[] buffer, int offset, int count) => port.Write(buffer, offset, count);
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
    {
        if (buffer.Length == 0)
        {
            return ValueTask.FromResult(0);
        }
        return new ValueTask<int>(Task.Run(() =>
        {
            byte[] bytes = new byte[buffer.Length];
            while (true)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    // Wait for just one byte, then drain only data already
                    // available. Do not wait to fill an arbitrary 512-byte
                    // block before forwarding a single WinKey character.
                    int first = port.ReadByte();
                    token.ThrowIfCancellationRequested();
                    if (first < 0)
                    {
                        continue;
                    }
                    bytes[0] = (byte)first;
                    int available = Math.Min(buffer.Length - 1, port.BytesToRead);
                    int count = 1;
                    if (available > 0)
                    {
                        try
                        {
                            count += port.Read(bytes, 1, available);
                        }
                        catch (TimeoutException)
                        {
                            // Preserve the first byte if the driver reports
                            // available data but its follow-up read times out.
                        }
                    }
                    bytes.AsMemory(0, count).CopyTo(buffer);
                    return count;
                }
                catch (TimeoutException)
                {
                    // No data yet; the remote end may simply be idle.
                }
            }
        }, token));
    }

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default)
    {
        return new ValueTask(Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            byte[] bytes = buffer.ToArray();
            port.Write(bytes, 0, bytes.Length);
        }, token));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && Interlocked.Exchange(ref disposed, 1) == 0)
        {
            port.Dispose();
        }
        base.Dispose(disposing);
    }
}
