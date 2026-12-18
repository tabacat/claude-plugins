using System.Text.Json.Nodes;
using System.Threading.Channels;
using Aiflow.Core;

namespace Aiflow.Server.Modes;

/// <summary>
/// What a terminal of the panel runs: <paramref name="Command"/> (the program and its arguments) in
/// <paramref name="Cwd"/>, for the session <paramref name="Sid"/> of the task <paramref name="Task"/> (null: the
/// coordinator chat) of the project <paramref name="Project"/> (its panel key). <paramref name="Kind"/>: <c>attach</c>,
/// <c>resume</c>, <c>reviewer</c> (<c>opencode -s</c>), <c>coordinator</c> or <c>trust</c> (an interactive <c>claude</c> where the user answers the trust prompt of a folder).
/// </summary>
public sealed record TerminalRequest(string Kind, string Project, string? Task, string Sid, string Cwd, IReadOnlyList<string> Command)
{
    /// <summary>The environment of the program; null: the one of the panel process.</summary>
    public IReadOnlyDictionary<string, string>? Environment { get; init; }

    /// <summary>
    /// Whether the session still runs, asked when the program ends with code 0: <c>claude attach</c> ends so when the
    /// session was opened in another window, and the terminal is then <c>elsewhere</c>, not <c>exited</c>. Null: never.
    /// </summary>
    public Func<bool>? StillAlive { get; init; }
}

/// <summary>
/// A terminal of the panel. <paramref name="Id"/>: random and unguessable; <paramref name="State"/>: <c>running</c>,
/// <c>exited</c> or <c>elsewhere</c>; <paramref name="ExitCode"/>: once the program ended.
/// </summary>
public sealed record TerminalInfo(string Id, string Kind, string? Task, string Project, string Sid, string State, int? ExitCode,
    DateTimeOffset CreatedAt)
{
    public const string Running = "running";

    public const string Exited = "exited";

    public const string Elsewhere = "elsewhere";

    /// <summary>The terminal in the answers of the panel.</summary>
    public JsonObject ToJson() => new()
    {
        ["id"] = Id,
        ["kind"] = Kind,
        ["task"] = Task,
        ["project"] = Project,
        ["sid"] = Sid,
        ["state"] = State,
        ["exitCode"] = ExitCode,
        ["createdAt"] = Time.Iso(CreatedAt),
    };
}

/// <summary>
/// What a viewer of a terminal receives: <paramref name="Output"/> (the scrollback first, then what the program
/// prints), the event <c>size</c> (the size of the pseudo terminal, <paramref name="Cols"/> and <paramref name="Rows"/>,
/// and <paramref name="Owner"/>: whether this viewer owns it; after the scrollback and on every change of the size or of
/// the owner) or, once at the end, the event <paramref name="Type"/> (<c>exit</c> with <paramref name="Code"/>, or
/// <c>elsewhere</c>). Only <c>exit</c> and <c>elsewhere</c> end the stream.
/// </summary>
public readonly record struct TerminalEvent(byte[]? Output, string? Type = null, int? Code = null, int? Cols = null, int? Rows = null,
    bool Owner = false)
{
    public const string Size = "size";
}

/// <summary>
/// One viewer of a terminal (a WebSocket of the panel): the events until the program ended (then the channel
/// completes), the input and the size. Dispose detaches the viewer; the terminal keeps running.
/// </summary>
public interface ITerminalView : IDisposable
{
    ChannelReader<TerminalEvent> Events { get; }

    /// <summary>Bytes typed into the terminal; ignored once the program ended.</summary>
    ValueTask WriteAsync(ReadOnlyMemory<byte> input, CancellationToken cancellation);

    /// <summary>
    /// The size of this viewer. The terminal has one size, owned by one viewer: the first to report a size, then the
    /// one that types or reports with <paramref name="claim"/> (it got the focus). The size of another viewer is kept
    /// and applied when it becomes the owner.
    /// </summary>
    void Resize(int cols, int rows, bool claim = false);
}

/// <summary>
/// The terminals of the local panel: programs in pseudo terminals owned by the panel process. A terminal lives until
/// <see cref="Kill"/> or the end of the panel, also after its program ended (the tab shows «завершена»). Without one
/// the terminal routes answer 404.
/// </summary>
public interface ITerminalHost
{
    /// <summary>
    /// Starts <paramref name="request"/>, or returns the running terminal of the same project and session (any kind).
    /// </summary>
    TerminalInfo Open(TerminalRequest request);

    IReadOnlyList<TerminalInfo> List();

    TerminalInfo? Get(string id);

    /// <summary>Kills the program (with its children) and forgets the terminal; false for an unknown id.</summary>
    bool Kill(string id);

    /// <summary>A new viewer of the terminal, or null for an unknown id.</summary>
    ITerminalView? View(string id);
}
