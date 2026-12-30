// Copyright (c) 2026 Paul Young, K1XM
// SPDX-License-Identifier: BSD-3-Clause
// See LICENSE for terms.
using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

// The server's connection lifecycle and sends are serialized through the same
// dispatcher as Mini input. Identity checks discard stale reader callbacks.
internal sealed class EndpointHost
{
    private readonly Client role;
    private readonly IClientListener listener;
    private readonly BridgeCore core;
    private readonly Action<Action> post;
    private readonly Action<string> diagnostic;
    private readonly Action<string, string> trace;
    private readonly bool singleSession;
    private ClientConnection active;

    public EndpointHost(Client role, IClientListener listener, BridgeCore core, Action<Action> post, Action<string> diagnostic, Action<string, string> trace = null, bool singleSession = false)
    {
        this.role = role;
        this.listener = listener;
        this.core = core;
        this.post = post;
        this.diagnostic = diagnostic;
        this.trace = trace;
        this.singleSession = singleSession;
    }

    public void Send(string line)
    {
        ClientConnection connection = active;
        if (connection == null)
        {
            return;
        }
        byte[] bytes = role == Client.Otrsp ? Encoding.ASCII.GetBytes(line + "\r") : Convert.FromHexString(line);
        if (!connection.TrySend(bytes))
        {
            diagnostic(role + " output backed up or closed; dropping the connection, not individual bytes.");
            connection.Dispose();
            Detach(connection);
        }
    }

    private void Detach(ClientConnection connection)
    {
        if (active != connection)
        {
            return;
        }
        active = null;
        if (role == Client.Otrsp)
        {
            core.SetLoggerAttached(false);
        }
        else
        {
            core.SetWinkeyAttached(false);
        }
    }

    public void CloseActive()
    {
        ClientConnection connection = active;
        if (connection != null)
        {
            connection.Dispose();
            Detach(connection);
        }
    }

    private async Task<T> DispatchAsync<T>(Func<T> action, CancellationToken token)
    {
        TaskCompletionSource<T> completed = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        post(() =>
        {
            try
            {
                completed.TrySetResult(action());
            }
            catch (Exception ex)
            {
                completed.TrySetException(ex);
            }
        });
        return await completed.Task.WaitAsync(token);
    }

    public async Task RunAsync(CancellationToken token)
    {
        using (listener)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    using ClientConnection connection = await listener.AcceptAsync(token);
                    // Hold a reconnect during the old session's cleanup, not
                    // after the new host's first bytes begin to reach the Mini.
                    bool attached = false;
                    while (!token.IsCancellationRequested)
                    {
                        int result = await DispatchAsync(() =>
                        {
                            if (token.IsCancellationRequested || core.Faulted)
                            {
                                return -1;
                            }
                            if (!core.Ready || (role == Client.Winkey && core.WinkeyRecovering))
                            {
                                return 0;
                            }
                            active = connection;
                            if (role == Client.Otrsp)
                            {
                                core.SetLoggerAttached(true);
                            }
                            else
                            {
                                core.SetWinkeyAttached(true);
                            }
                            return 1;
                        }, token);
                        if (result != 0)
                        {
                            attached = result == 1;
                            break;
                        }
                        await Task.Delay(20, token);
                    }
                    if (!attached)
                    {
                        return;
                    }

                    try
                    {
                        OtrspInputFramer framer = new OtrspInputFramer(line =>
                            post(() =>
                            {
                                if (active == connection)
                                {
                                    core.Submit(Client.Otrsp, line);
                                }
                            }));
                        await connection.RunAsync(bytes =>
                        {
                            if (role == Client.Otrsp)
                            {
                                framer.Feed(bytes);
                            }
                            else
                            {
                                post(() =>
                                {
                                    if (active == connection)
                                    {
                                        core.SubmitWinkey(bytes);
                                    }
                                });
                            }
                        }, token, trace);
                    }
                    catch (Exception ex) when (!token.IsCancellationRequested)
                    {
                        if (ex is not OperationCanceledException)
                        {
                            diagnostic(role + " disconnected: " + ex.Message);
                        }
                    }
                    finally
                    {
                        // Do not accept a new session until the dispatcher has
                        // observed the old one's detach.
                        await DispatchAsync(() => { Detach(connection); return true; }, token);
                    }
                    if (singleSession)
                    {
                        return;
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    if (!token.IsCancellationRequested)
                    {
                        diagnostic(role + " listener stopped: " + ex.Message);
                    }
                    return;
                }
            }
        }
    }
}
