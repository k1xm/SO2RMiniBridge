// Copyright (c) 2026 Paul Young, K1XM
// SPDX-License-Identifier: BSD-3-Clause
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Channels;
using System.Threading.Tasks;

internal sealed record RecordingState(bool Active, bool Stopping, string Message, bool Error);

// One bounded history and an optional, independently drained file queue.
// All file I/O is outside the gate and outside the protocol dispatcher.
internal sealed class DiagnosticLog
{
    public const int HistoryLimit = 12000;
    private readonly object gate = new();
    private readonly Queue<string> history = new();
    private Recording capture;
    private bool ended;
    private string status = "";
    private bool error;

    private sealed class Recording
    {
        public readonly Channel<string> Lines = Channel.CreateBounded<string>(new BoundedChannelOptions(16384)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false
        });
        public bool Stopping;
        public string Error;
        public Task Completion;
    }

    // Reopen recording eligibility without discarding application history.
    public void BeginSession()
    {
        lock (gate) { ended = false; }
    }

    public string[] Snapshot()
    {
        lock (gate) { return history.ToArray(); }
    }

    // Clear only the retained snapshot; the active file queue is independent.
    public void ClearHistory()
    {
        lock (gate) { history.Clear(); }
    }

    public RecordingState State
    {
        get
        {
            lock (gate) { return new(capture != null, capture?.Stopping == true, status, error); }
        }
    }

    public void Add(string line)
    {
        lock (gate)
        {
            history.Enqueue(line);
            while (history.Count > HistoryLimit) { history.Dequeue(); }
            if (capture != null && !capture.Stopping && !capture.Lines.Writer.TryWrite(line))
            {
                // Never wait for a slow disk or silently drop file records.
                capture.Error = "Recording stopped: disk writer fell behind; log is incomplete.";
                capture.Stopping = true;
                status = capture.Error;
                error = true;
                capture.Lines.Writer.TryComplete();
            }
        }
    }

    // Caller owns output on rejection; the writer owns it on success.
    // Backfill and subscription are atomic, with no lost or duplicate line
    // at the transition from the memory snapshot to live recording.
    public bool Start(Stream output, string name)
    {
        lock (gate)
        {
            if (ended || capture != null) { return false; }
            string[] initial = history.ToArray();
            Recording next = new();
            capture = next;
            status = "Recording: " + name;
            error = false;
            next.Completion = Task.Run(() => WriteAsync(next, output, name, initial));
            return true;
        }
    }

    private async Task WriteAsync(Recording current, Stream output, string name, string[] initial)
    {
        string failure = null;
        try
        {
            using (output)
            {
                using StreamWriter writer = new(output);
                foreach (string line in initial)
                {
                    await writer.WriteLineAsync(line);
                }
                // Buffered backfill is efficient even for a full history;
                // flush each subsequent live line for useful crash diagnostics.
                writer.AutoFlush = true;
                await foreach (string line in current.Lines.Reader.ReadAllAsync())
                {
                    await writer.WriteLineAsync(line);
                }
                string overflow;
                lock (gate) { overflow = current.Error; }
                if (overflow != null)
                {
                    await writer.WriteLineAsync(overflow);
                }
            }
        }
        catch (Exception ex)
        {
            failure = "Recording failed: " + ex.Message;
        }
        finally
        {
            lock (gate)
            {
                current.Lines.Writer.TryComplete();
                status = failure ?? current.Error ?? ("Saved log: " + name);
                error = failure != null || current.Error != null;
                capture = null;
            }
        }
    }

    public Task Stop(bool endSession = false)
    {
        lock (gate)
        {
            if (endSession) { ended = true; }
            if (capture == null) { return Task.CompletedTask; }
            if (!capture.Stopping)
            {
                capture.Stopping = true;
                status = "Finishing recording…";
                capture.Lines.Writer.TryComplete();
            }
            return capture.Completion;
        }
    }
}
