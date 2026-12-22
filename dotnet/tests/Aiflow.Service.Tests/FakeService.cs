using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Service.Tests;

/// <summary>
/// A running service of a home as a client finds it: the guard held on a thread of its own and the channel answering
/// <c>ping</c>, <c>show</c> (recorded) and <c>stop</c> (gives the guard back and closes the pipe). Linked into the tests
/// of the CLI too.
/// </summary>
public sealed class FakeService : IDisposable
{
    private readonly ManualResetEventSlim _held = new();
    private readonly ManualResetEventSlim _release = new();
    private readonly Thread _holder;
    private readonly ServiceChannel _channel;
    private readonly string _version;
    private readonly int _port;
    private readonly Action<string>? _onShow;

    public FakeService(string home, string version = "1.0.0", int port = 8765, Action<string>? onShow = null)
    {
        _version = version;
        _port = port;
        _onShow = onShow;
        _holder = new Thread(() =>
        {
            using var guard = ServiceInstance.Acquire(home, TimeSpan.FromSeconds(10));
            _held.Set();
            _release.Wait();
            guard?.ReleaseMutex();
        })
        { IsBackground = true };
        _holder.Start();
        _held.Wait(TimeSpan.FromSeconds(10));
        _channel = new ServiceChannel(ServiceInstance.PipeName(home), Answer);
        _channel.Start();
    }

    /// <summary>The commands the service got, in order.</summary>
    public List<string> Commands { get; } = [];

    private JsonObject Answer(JsonObject request)
    {
        var cmd = JsonRead.AsString(request["cmd"]) ?? string.Empty;
        lock (Commands)
        {
            Commands.Add(cmd);
        }

        switch (cmd)
        {
            case "ping":
                return new JsonObject
                {
                    ["ok"] = true,
                    ["pid"] = Environment.ProcessId,
                    ["version"] = _version,
                    ["build"] = _version,
                    ["session"] = ServiceInstance.Session(),
                    ["url"] = $"http://127.0.0.1:{_port}/",
                };
            case "show":
                _onShow?.Invoke(JsonRead.AsString(request["url"]) ?? string.Empty);
                return new JsonObject { ["ok"] = true, ["how"] = "окно aiflow" };
            case "stop":
                // as a service that ends (ServiceHost.Serve): the pipe closed after this reply, then the guard given
                // back; the next owner of the guard removes the socket file of the pipe (Unix)
                _ = Task.Delay(200).ContinueWith(
                    _ =>
                    {
                        _channel.Dispose();
                        _release.Set();
                    },
                    TaskScheduler.Default);
                return new JsonObject { ["ok"] = true };
            default:
                return ServiceChannel.Error("unknown command: " + cmd);
        }
    }

    public void Dispose()
    {
        _channel.Dispose();
        _release.Set();
        _holder.Join(TimeSpan.FromSeconds(10));
        _held.Dispose();
        _release.Dispose();
    }
}
