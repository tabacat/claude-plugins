using System.IO.Pipes;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Service;

/// <summary>
/// The pipe server of the service (<see cref="ServiceInstance.PipeName"/>): several listeners, the current user only. A
/// connection is one request line and one reply line (<see cref="ServiceInstance.MaxLine"/>, <see cref="ServiceInstance.Timeout"/>
/// for the request and for the reply); the answer comes from <c>answer</c>. A broken request gets
/// <c>{"ok":false,"error"}</c> and the server goes on.
/// </summary>
public sealed class ServiceChannel(string pipeName, Func<JsonObject, JsonObject> answer, int listeners = 4) : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly List<Task> _tasks = [];
    private int _disposed;

    /// <summary>The error reply.</summary>
    public static JsonObject Error(string text) => new() { ["ok"] = false, ["error"] = text };

    /// <summary>Starts listening. The owner of the guard calls it: a socket file left by a dead service is removed first (Unix).</summary>
    public void Start()
    {
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                File.Delete(Path.Combine(Path.GetTempPath(), "CoreFxPipe_" + pipeName));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // the server reports it when it cannot listen
            }
        }

        for (var i = 0; i < listeners; i++)
        {
            _tasks.Add(Task.Run(Listen));
        }
    }

    /// <summary>The answer to one request line (the dispatch without the pipe).</summary>
    public JsonObject Handle(string? line)
    {
        JsonObject? request = null;
        try
        {
            request = line is null ? null : JsonNode.Parse(line) as JsonObject;
        }
        catch (JsonException)
        {
        }

        if (request is null)
        {
            return Error("bad request: one JSON object per line");
        }

        try
        {
            return answer(request);
        }
#pragma warning disable CA1031 // a failed command is the error reply of this request; the server goes on
        catch (Exception e)
#pragma warning restore CA1031
        {
            return Error(e.Message);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _stop.Cancel();
        try
        {
            Task.WaitAll([.. _tasks], TimeSpan.FromSeconds(3));
        }
        catch (AggregateException)
        {
            // a listener that ended with an error: nothing to wait for
        }

        _stop.Dispose();
    }

    private async Task Listen()
    {
        var token = _stop.Token;
        while (!token.IsCancellationRequested)
        {
            NamedPipeServerStream server;
            try
            {
                server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // the name is taken for a moment (a listener of a service that is ending): later
                if (!await Pause(token).ConfigureAwait(false))
                {
                    return;
                }

                continue;
            }

            await using (server.ConfigureAwait(false))
            {
                try
                {
                    await server.WaitForConnectionAsync(token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (IOException)
                {
                    continue;
                }

                await Serve(server, token).ConfigureAwait(false);
            }
        }
    }

    private async Task Serve(Stream pipe, CancellationToken stop)
    {
        JsonObject reply;
        using (var read = CancellationTokenSource.CreateLinkedTokenSource(stop))
        {
            read.CancelAfter(ServiceInstance.Timeout);
            try
            {
                var line = await ServiceInstance.ReadLineAsync(pipe, read.Token).ConfigureAwait(false);
                // a command may take a while (the window starts through WMI): not on the listener
                reply = await Task.Run(() => Handle(line), CancellationToken.None).ConfigureAwait(false);
            }
            catch (InvalidDataException e)
            {
                reply = Error(e.Message);
            }
            catch (Exception e) when (e is OperationCanceledException or IOException)
            {
                return; // the client is gone or silent
            }
        }

        // not with the stop of the server: the reply to stop is written while the service ends (Dispose waits for it)
        using var write = new CancellationTokenSource(ServiceInstance.Timeout);
        try
        {
            await ServiceInstance.WriteLineAsync(pipe, reply.ToJsonString(), write.Token).ConfigureAwait(false);
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or InvalidDataException)
        {
            // the client did not wait for the reply
        }
    }

    private static async Task<bool> Pause(CancellationToken token)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(500), token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
}
