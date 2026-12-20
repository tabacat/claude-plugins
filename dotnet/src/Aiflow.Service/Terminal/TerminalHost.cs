using System.Security.Cryptography;
using Aiflow.Server.Modes;
using Aiflow.Tools;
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

    private readonly Action<string>? _log;
    private readonly string? _registry;
    private readonly Lock _registryLock = new();
    private int _hostLogged;

    /// <param name="clock">The clock.</param>
    /// <param name="log">Gets one line, at the first terminal, that says which console host the terminals use.</param>
    /// <param name="registry">
    /// The file of the running <c>attach</c> consoles (<see cref="PanelAttaches"/>), kept up to date on each open, end
    /// and kill; null: none is written.
    /// </param>
    public TerminalHost(TimeProvider clock, Action<string>? log = null, string? registry = null)
        : this(clock, options => PtyProvider.SpawnAsync(options, CancellationToken.None).GetAwaiter().GetResult(), registry, log)
    {
    }

    /// <summary>A host that starts its pseudo terminals with <paramref name="spawn"/> (the tests give a fake one).</summary>
    internal TerminalHost(TimeProvider clock, Func<PtyOptions, IPtyConnection> spawn, string? registry = null, Action<string>? log = null)
    {
        _clock = clock;
        _spawn = spawn;
        _registry = registry;
        _log = log;
    }

    /// <summary>
    /// The console host of the terminals on Windows: the out-of-band one when <c>conpty.dll</c> and <c>OpenConsole.exe</c>
    /// are files next to the program (Porta.Pty then uses them), otherwise the inbox conhost.
    /// </summary>
    internal static string ConsoleHost(string directory)
    {
        if (!OperatingSystem.IsWindows())
        {
            return "no ConPTY (not Windows)";
        }

        var arch = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.Arm64 ? "arm64" : "x64";
        return File.Exists(Path.Combine(directory, "conpty.dll")) && File.Exists(Path.Combine(directory, arch, "OpenConsole.exe"))
            ? $"out-of-band ConPTY files present ({arch}\\OpenConsole.exe); if it fails to start the inbox conhost is used"
            : "inbox conhost (conpty.dll or OpenConsole.exe is missing next to the program)";
    }

    public TerminalInfo Open(TerminalRequest request)
    {
        if (_log is not null && Interlocked.Exchange(ref _hostLogged, 1) == 0)
        {
#pragma warning disable CA1031 // a failing log never stops a terminal
            try
            {
                _log($"console host of terminals: {ConsoleHost(AppContext.BaseDirectory)}");
            }
            catch (Exception)
            {
            }
#pragma warning restore CA1031
        }

        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_terminals.Values.FirstOrDefault(t => t.Running && t.Project == request.Project && t.Sid == request.Sid) is { } open)
            {
                return open.Info();
            }
        }

        var pty = _spawn(Options(request));
        var terminal = new PtyTerminal(Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)), request, pty, _clock.GetUtcNow(),
            ended: Ended, log: _log);
        List<PtyTerminal> dropped = [];
        TerminalInfo result;
        var disposed = false;
        var opened = false;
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
                opened = true;
            }
        }

        if (opened && request.Kind is "attach" or "resume")
        {
            LogOpen($"attach open: project={request.Project} task={request.Task ?? "-"} sid={request.Sid} kind={request.Kind} "
                + $"by=panel-console term={terminal.Id}");
        }

        foreach (var t in dropped)
        {
            t.Dispose();
        }

        ObjectDisposedException.ThrowIf(disposed, this);
        WriteRegistry();
        return result;
    }

    private void LogOpen(string line)
    {
#pragma warning disable CA1031 // a failing log never stops a terminal
        try
        {
            _log?.Invoke(line);
        }
        catch (Exception)
        {
        }
#pragma warning restore CA1031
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
        WriteRegistry();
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

        WriteRegistry();
    }

    // a terminal ended by itself: it leaves the registry; a disposed host already wrote its last registry
    private void Ended()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }
        }

        WriteRegistry();
    }

    /// <summary>
    /// Rewrites the registry with the running <c>attach</c> consoles: session and root pid. The queue reads it to tell a
    /// session watched in the panel from one watched in an external terminal; a failed write only loses that.
    /// </summary>
    private void WriteRegistry()
    {
        if (_registry is null)
        {
            return;
        }

        lock (_registryLock)
        {
            List<PtyTerminal> all;
            lock (_lock)
            {
                all = [.. _terminals.Values];
            }

            var consoles = all.Where(t => t.Running && t.Kind == "attach").Select(t => (t.Sid, t.Pid)).Where(c => c.Pid > 0).ToList();
            try
            {
                PanelAttaches.Write(_registry, consoles);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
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
