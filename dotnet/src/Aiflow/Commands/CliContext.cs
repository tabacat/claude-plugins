using System.Globalization;
using System.Text;
using Aiflow.Args;
using Aiflow.Core;

namespace Aiflow.Commands;

/// <summary>
/// One run of a command: its arguments, the repository root, the streams and the seams. A rootless command
/// (<see cref="Cli.Rootless"/>) may run outside a repository: its root is null.
/// </summary>
public sealed class CliContext(ParsedArgs args, string? root, Stream stdin, TextWriter stdout, TextWriter stderr, CliSeams seams)
{
    public ParsedArgs Args { get; } = args;

    /// <summary>The root of the repository, or null outside one (only rootless commands get null).</summary>
    public string? RepositoryRoot { get; } = root;

    /// <summary>The root of the repository the command runs in; a command that needs one is never run without it.</summary>
    public string Root => RepositoryRoot ?? throw new InvalidOperationException("the command runs outside a repository");

    public Stream Stdin { get; } = stdin;

    public TextWriter Stdout { get; } = stdout;

    public TextWriter Stderr { get; } = stderr;

    public CliSeams Seams { get; } = seams;

    public TimeProvider Clock => Seams.Time;

    /// <summary><c>print</c>: one line with <c>\n</c>.</summary>
    public void Print(string line) => Stdout.Write(line + "\n");

    public Store Store(string root) => new(root, Clock);

    /// <summary>A file argument: relative to the current folder.</summary>
    public string FilePath(string path) => Path.Combine(Seams.CurrentDirectory(), path);

    /// <summary><c>Path(p).read_text(encoding="utf-8")</c>: the text with <c>\n</c> line ends.</summary>
    public string ReadText(string path) => Newlines(File.ReadAllText(FilePath(path), new UTF8Encoding(false)));

    /// <summary><c>sys.stdin.read()</c>: the whole input as UTF-8 text with <c>\n</c> line ends.</summary>
    public string ReadStdin()
    {
        using var reader = new StreamReader(Stdin, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        return Newlines(reader.ReadToEnd());
    }

    /// <summary><c>["--pr", N]</c> of <c>review</c> and <c>review-plan</c>.</summary>
    public List<string> PrArgs() => ["--pr", Args.Int("pr")!.Value.ToString(CultureInfo.InvariantCulture)];

    /// <summary>The folder name of a root (<c>Path.name</c>).</summary>
    public static string Name(string root) => Path.GetFileName(root.TrimEnd('/', '\\'));

    /// <summary>The owner of <c>monitor.lock</c> of a project is alive: the service runs its passes.</summary>
    public static bool MonitorRuns(Store store) => new FileLock(Path.Combine(store.Runs, "monitor.lock")).Owner() != 0;

    /// <summary>
    /// A local change in the queue of the project that owns the task: when its service runs the passes, it passes the
    /// project now instead of in its turn. Silent when nothing runs.
    /// </summary>
    public void PokeOwner(Store owner)
    {
        if (MonitorRuns(owner))
        {
            Seams.Service.Poke(owner.Root);
        }
    }

    /// <summary>Universal newlines of Python's text reading: <c>\r\n</c> and <c>\r</c> become <c>\n</c>.</summary>
    internal static string Newlines(string s) => s.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
}
