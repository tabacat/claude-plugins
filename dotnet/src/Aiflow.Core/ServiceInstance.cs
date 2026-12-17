using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Aiflow.Core;

/// <summary>
/// The one aiflow service of a home: its guard (a named mutex for the whole machine, <c>Global\aiflow-service-&lt;key&gt;</c>)
/// and its channel (the named pipe <c>aiflow-&lt;key&gt;</c>; a Unix socket elsewhere). A client finds the running service
/// through them and passes it a command (<c>ping</c>, <c>show</c>, <c>stop</c>): one JSON line in, one line out. The key
/// comes from the home path, so the desktop shell computes the same names (<c>desktop/src/channel.ts</c>).
/// </summary>
public static class ServiceInstance
{
    /// <summary>The longest message line, in bytes.</summary>
    public const int MaxLine = 64 * 1024;

    /// <summary>The time a connection may take: the request, the answer and the reply.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The key of a home: the first 16 hex digits of SHA-256 (UTF-8) of its full path, in lower case on Windows (the
    /// file system ignores the case there).
    /// </summary>
    public static string Key(string home)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(home));
        return Hash(OperatingSystem.IsWindows() ? full.ToLowerInvariant() : full);
    }

    /// <summary>The key of a path that is already full and in its case: the vector the shell checks too.</summary>
    public static string Hash(string path) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(path)))[..16];

    /// <summary>The guard of the service: every logon session of the machine sees it, as it sees the files of the home.</summary>
    public static string MutexName(string home) => $@"Global\aiflow-service-{Key(home)}";

    /// <summary>The guard of a client start: two clients that find no service start one.</summary>
    public static string StartGateName(string home) => $@"Global\aiflow-start-{Key(home)}";

    /// <summary>The name of the pipe of the service (<c>\\.\pipe\…</c> on Windows).</summary>
    public static string PipeName(string home) => $"aiflow-{Key(home)}";

    /// <summary>
    /// The guard of the home is held: a service runs or starts. The mutex is taken and given back at once (a mutex
    /// that outlives its process on Unix is not "running"); a held one, or one of another account, is held.
    /// </summary>
    public static bool Held(string home)
    {
        if (Acquire(MutexName(home), TimeSpan.Zero, out _) is not { } probe)
        {
            return true;
        }

        probe.ReleaseMutex();
        probe.Dispose();
        return false;
    }

    /// <summary>
    /// Takes the guard of the service, waiting up to <paramref name="wait"/>; an abandoned guard (its process died) is
    /// taken too. → the owned mutex (release it on the same thread), or null.
    /// </summary>
    public static Mutex? Acquire(string home, TimeSpan wait) => Acquire(MutexName(home), wait, out _);

    /// <summary>
    /// Takes the start gate of the home for a client start (<see cref="StartGateName"/>), waiting up to
    /// <paramref name="wait"/>; → what gives it back, or null when it was not taken (the start goes on without it).
    /// </summary>
    public static IDisposable? StartGate(string home, TimeSpan wait) =>
        Acquire(StartGateName(home), wait, out _) is { } gate ? new Owned(gate) : null;

    /// <summary>The Windows session of this process (the screen a window opens on); 0 elsewhere.</summary>
    public static int Session()
    {
        if (!OperatingSystem.IsWindows())
        {
            return 0;
        }

        using var self = Process.GetCurrentProcess();
        return self.SessionId;
    }

    /// <summary><c>ping</c>: the answer of the running service (<c>pid</c>, <c>version</c>, <c>build</c>, <c>session</c>, <c>url</c>), or null.</summary>
    public static JsonObject? Ping(string home, TimeSpan? timeout = null) =>
        Send(home, new JsonObject { ["cmd"] = "ping" }, timeout) is { } reply && Ok(reply) ? reply : null;

    /// <summary>The reply says <c>"ok": true</c>.</summary>
    public static bool Ok(JsonObject? reply) => reply?["ok"] is JsonValue v && v.TryGetValue<bool>(out var ok) && ok;

    /// <summary>Sends one request to the service of the home; → its reply, or null (no service, no answer in time, not JSON).</summary>
    public static JsonObject? Send(string home, JsonObject request, TimeSpan? timeout = null)
    {
        try
        {
            return SendLine(home, request.ToJsonString(), timeout) is { } line ? JsonNode.Parse(line) as JsonObject : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Sends one line as it is (a test sends a broken one); → the reply line, or null.</summary>
    public static string? SendLine(string home, string line, TimeSpan? timeout = null)
    {
        using var cts = new CancellationTokenSource(timeout ?? Timeout);
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName(home), PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            pipe.ConnectAsync(cts.Token).GetAwaiter().GetResult();
            WriteLineAsync(pipe, line, cts.Token).GetAwaiter().GetResult();
            return ReadLineAsync(pipe, cts.Token).GetAwaiter().GetResult();
        }
        catch (Exception e) when (e is IOException or TimeoutException or OperationCanceledException
            or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>Writes one line (UTF-8, <c>\n</c> at the end); a longer one than <see cref="MaxLine"/> is refused.</summary>
    public static async Task WriteLineAsync(Stream stream, string line, CancellationToken token)
    {
        var bytes = Encoding.UTF8.GetBytes(line.Replace("\n", string.Empty, StringComparison.Ordinal) + "\n");
        if (bytes.Length > MaxLine)
        {
            throw new InvalidDataException("the message is longer than 64 KiB");
        }

        await stream.WriteAsync(bytes, token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);
    }

    /// <summary>Reads one line up to its <c>\n</c> (or the end of the stream); null at once at the end; longer than <see cref="MaxLine"/>: an error.</summary>
    public static async Task<string?> ReadLineAsync(Stream stream, CancellationToken token)
    {
        using var line = new MemoryStream();
        var buffer = new byte[4096];
        while (true)
        {
            var n = await stream.ReadAsync(buffer, token).ConfigureAwait(false);
            if (n == 0)
            {
                return line.Length > 0 ? Encoding.UTF8.GetString(line.ToArray()) : null;
            }

            var end = Array.IndexOf(buffer, (byte)'\n', 0, n);
            line.Write(buffer, 0, end < 0 ? n : end);
            if (line.Length > MaxLine)
            {
                throw new InvalidDataException("the message is longer than 64 KiB");
            }

            if (end >= 0)
            {
                return Encoding.UTF8.GetString(line.ToArray()).TrimEnd('\r');
            }
        }
    }

    private static Mutex? Acquire(string name, TimeSpan wait, out bool denied)
    {
        denied = false;
        Mutex mutex;
        try
        {
            mutex = new Mutex(false, name);
        }
        catch (UnauthorizedAccessException)
        {
            denied = true; // it exists, and it is not ours to take: held
            return null;
        }

        try
        {
            if (mutex.WaitOne(wait))
            {
                return mutex;
            }
        }
        catch (AbandonedMutexException)
        {
            return mutex; // its owner died holding it: now it is ours
        }

        mutex.Dispose();
        return null;
    }

    // a mutex owned by this thread: given back and closed
    private sealed class Owned(Mutex mutex) : IDisposable
    {
        public void Dispose()
        {
            mutex.ReleaseMutex();
            mutex.Dispose();
        }
    }
}
