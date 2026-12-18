using System.Security.Cryptography;
using Aiflow.Server.Modes;
using Porta.Pty;

namespace Aiflow.Service.Terminal;

/// <summary>
/// <see cref="ITerminalHost"/> on Porta.Pty: ConPTY on Windows, forkpty elsewhere. One instance per panel process;
/// <see cref="Dispose"/> (the end of the panel) kills every program.
/// </summary>
/// <remarks>
/// The lock of the host guards only the dictionary: no call that takes the lock of a terminal, or waits for its pseudo
/// terminal (<see cref="PtyTerminal.View"/>, <see cref="PtyTerminal.Dispose"/>), is made under it, so one stuck terminal
/// does not stop the list and the other terminals. <see cref="PtyTerminal.Info"/> and <see cref="PtyTerminal.Running"/>
/// take no lock.
/// </remarks>
public sealed class TerminalHost : ITerminalHost, IDisposable
{
    /// <summary>The size until the first viewer tells its own.</summary>
    public const int Cols = 120;

    public const int Rows = 30;

    private readonly Lock _lock = new();
    private readonly Dictionary<string, PtyTerminal> _terminals = new(StringComparer.Ordinal);
    private readonly TimeProvider _clock;
    private readonly Func<PtyOptions, IPtyConnection> _spawn;
    private bool _disposed;

    public TerminalHost(TimeProvider clock)
        : this(clock, options => PtyProvider.SpawnAsync(options, CancellationToken.None).GetAwaiter().GetResult())
    {
    }

    /// <summary>A host that starts its pseudo terminals with <paramref name="spawn"/> (the tests give a fake one).</summary>
    internal TerminalHost(TimeProvider clock, Func<PtyOptions, IPtyConnection> spawn)
    {
        _clock = clock;
        _spawn = spawn;
    }

    public TerminalInfo Open(TerminalRequest request)
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_terminals.Values.FirstOrDefault(t => t.Running && t.Project == request.Project && t.Sid == request.Sid) is { } open)
            {
                return open.Info();
            }
        }

        var pty = _spawn(Options(request));
        var terminal = new PtyTerminal(Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)), request, pty, _clock.GetUtcNow());
        List<PtyTerminal> dropped = [];
        TerminalInfo result;
        var disposed = false;
        lock (_lock)
        {
            if (_disposed)
            {
                disposed = true;
                dropped.Add(terminal);
                result = default!;
            }
            else if (_terminals.Values.FirstOrDefault(t => t.Running && t.Project == request.Project && t.Sid == request.Sid) is { } raced)
            {
                // another open of the same session (a double click) spawned meanwhile: keep its terminal, drop this one
                dropped.Add(terminal);
                result = raced.Info();
            }
            else
            {
                // the exited and elsewhere terminals of this session are replaced: their tab now shows the new one
                foreach (var old in _terminals.Values.Where(t => !t.Running && t.Project == request.Project && t.Sid == request.Sid).ToList())
                {
                    _terminals.Remove(old.Id);
                    dropped.Add(old);
                }

                _terminals[terminal.Id] = terminal;
                result = terminal.Info();
            }
        }

        foreach (var t in dropped)
        {
            t.Dispose();
        }

        ObjectDisposedException.ThrowIf(disposed, this);
        return result;
    }

    public IReadOnlyList<TerminalInfo> List()
    {
        List<PtyTerminal> all;
        lock (_lock)
        {
            all = [.. _terminals.Values];
        }

        return [.. all.OrderBy(t => t.CreatedAt).Select(t => t.Info())];
    }

    public TerminalInfo? Get(string id)
    {
        PtyTerminal? terminal;
        lock (_lock)
        {
            _terminals.TryGetValue(id, out terminal);
        }

        return terminal?.Info();
    }

    public bool Kill(string id)
    {
        PtyTerminal? terminal;
        lock (_lock)
        {
            if (!_terminals.Remove(id, out terminal))
            {
                return false;
            }
        }

        terminal.Kill();
        terminal.Dispose();
        return true;
    }

    public ITerminalView? View(string id)
    {
        PtyTerminal? terminal;
        lock (_lock)
        {
            _terminals.TryGetValue(id, out terminal);
        }

        return terminal?.View(); // a terminal killed meanwhile gives a view that ends at once
    }

    public void Dispose()
    {
        List<PtyTerminal> all;
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            all = [.. _terminals.Values];
            _terminals.Clear();
        }

        foreach (var terminal in all)
        {
            terminal.Dispose();
        }
    }

    /// <summary>
    /// The options of the pseudo terminal. A batch file on Windows (the npm shim <c>claude.cmd</c>) runs through
    /// <c>cmd /c</c>: a pseudo console starts executables only.
    /// </summary>
    public static PtyOptions Options(TerminalRequest request)
    {
        var program = request.Command[0];
        var args = request.Command.Skip(1).ToList();
        if (OperatingSystem.IsWindows() && Path.GetExtension(program).ToUpperInvariant() is ".CMD" or ".BAT")
        {
            args = ["/c", program, .. args];
            program = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        }

        var options = new PtyOptions
        {
            Name = "aiflow",
            Cols = Cols,
            Rows = Rows,
            Cwd = request.Cwd,
            App = program,
            CommandLine = [.. args],
            Environment = new Dictionary<string, string>(StringComparer.Ordinal),
        };
        foreach (var (key, value) in request.Environment ?? new Dictionary<string, string>())
        {
            options.Environment[key] = value;
        }

        // claude writes links as OSC 8 (the text with a hidden address) only when it thinks the terminal supports them;
        // without this it prints the whole address. The panel console (xterm.js) opens OSC 8 links.
        options.Environment.TryAdd("FORCE_HYPERLINK", "1");

        return options;
    }
}
