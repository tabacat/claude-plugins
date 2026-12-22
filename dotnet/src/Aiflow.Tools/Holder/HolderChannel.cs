using System.IO.Pipes;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Tools.Holder;

/// <summary>
/// The client of the channel of a holder (protocol 1): a named pipe on Windows (<c>\\.\pipe\aiflow-holder-&lt;sid&gt;</c>),
/// a Unix socket elsewhere, JSON lines. The first line is <c>hello {protocol, token}</c> with the token of the record
/// (<c>holder.token</c>); then one command, one reply <c>{ok, error?}</c>.
/// </summary>
public static class HolderChannel
{
    public const int Protocol = 1;

    private const string PipePrefix = @"\\.\pipe\";

    /// <summary>Sends <paramref name="command"/> to the holder of <paramref name="record"/>; its reply, or <c>{ok: false, error}</c>.</summary>
    public static JsonObject Call(JsonObject record, JsonObject command, int timeoutMs = 15_000)
    {
        if (record["holder"] is not JsonObject holder || JsonRead.AsString(holder["channel"]) is not { Length: > 0 } channel)
        {
            return Failure(Lang.L("у сессии нет держателя", "the session has no holder"));
        }

        try
        {
            using var stream = Connect(channel, timeoutMs);
            using var reader = new StreamReader(stream, new UTF8Encoding(false), leaveOpen: true);
            var hello = Exchange(stream, reader, new JsonObject
            {
                ["cmd"] = "hello",
                ["protocol"] = Protocol,
                ["token"] = holder["token"]?.DeepClone(),
            }, timeoutMs);
            return hello["ok"]?.GetValueKind() == JsonValueKind.True ? Exchange(stream, reader, command, timeoutMs) : hello;
        }
        catch (Exception e) when (e is IOException or SocketException or TimeoutException or UnauthorizedAccessException
            or JsonException or InvalidOperationException)
        {
            return Failure(Lang.L("держатель сессии не отвечает: ", "the session holder does not answer: ") + e.Message);
        }
    }

    private static Stream Connect(string channel, int timeoutMs)
    {
        if (channel.StartsWith(PipePrefix, StringComparison.Ordinal))
        {
            var pipe = new NamedPipeClientStream(".", channel[PipePrefix.Length..], PipeDirection.InOut);
            try
            {
                pipe.Connect(timeoutMs);
                return pipe;
            }
            catch
            {
                pipe.Dispose();
                throw;
            }
        }

        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            socket.Connect(new UnixDomainSocketEndPoint(channel));
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static JsonObject Exchange(Stream stream, StreamReader reader, JsonObject command, int timeoutMs)
    {
        var bytes = Encoding.UTF8.GetBytes(command.ToJsonString() + "\n");
        stream.Write(bytes);
        stream.Flush();
        var line = reader.ReadLineAsync().WaitAsync(TimeSpan.FromMilliseconds(timeoutMs)).GetAwaiter().GetResult();
        return line is null
            ? Failure(Lang.L("держатель закрыл канал", "the holder closed the channel"))
            : JsonNode.Parse(line) as JsonObject ?? Failure(Lang.L("непонятный ответ держателя", "an unreadable reply of the holder"));
    }

    private static JsonObject Failure(string error) => new() { ["ok"] = false, ["error"] = error };
}
