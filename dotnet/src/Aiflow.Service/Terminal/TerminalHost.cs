using System.Security.Cryptography;
using Aiflow.Server.Modes;
using Porta.Pty;

namespace Aiflow.Service.Terminal;

/// <summary>
/// <see cref="ITerminalHost"/> on Porta.Pty: ConPTY on Windows, forkpty elsewhere. One instance per panel process;
/// <see cref="Dispose"/> (the end of the panel) kills every program.
/// </summary>
public sealed class TerminalHost(TimeProvider clock) : ITerminalHost, IDisposable
{
    /// <summary>The size until the first viewer tells its own.</summary>
    public const int Cols = 120;

    public const int Rows = 30;

    private readonly Lock _lock = new();
    private readonly Dictionary<string, PtyTerminal> _terminals = new(StringComparer.Ordinal);
    private bool _disposed;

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

        var pty = PtyProvider.SpawnAsync(Options(request), CancellationToken.None).GetAwaiter().GetResult();
        var terminal = new PtyTerminal(Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)), request, pty, clock.GetUtcNow());
        lock (_lock)
        {
            if (_disposed)
            {
                terminal.Dispose();
                throw new ObjectDisposedException(nameof(TerminalHost));
            }

            // another open of the same session (a double click) spawned meanwhile: keep its terminal, drop this one
            if (_terminals.Values.FirstOrDefault(t => t.Running && t.Project == request.Project && t.Sid == request.Sid) is { } raced)
            {
                terminal.Dispose();
                return raced.Info();
            }

            // the exited and elsewhere terminals of this session are replaced: their tab now shows the new one
            foreach (var old in _terminals.Values.Where(t => !t.Running && t.Project == request.Project && t.Sid == request.Sid).ToList())
            {
                _terminals.Remove(old.Id);
                old.Dispose();
            }

            _terminals[terminal.Id] = terminal;
        }

        return terminal.Info();
    }

    public IReadOnlyList<TerminalInfo> List()
    {
        lock (_lock)
        {
            return [.. _terminals.Values.OrderBy(t => t.CreatedAt).Select(t => t.Info())];
        }
    }

    public TerminalInfo? Get(string id)
    {
        lock (_lock)
        {
            return _terminals.TryGetValue(id, out var t) ? t.Info() : null;
        }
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
        lock (_lock)
        {
            return _terminals.TryGetValue(id, out var t) ? t.View() : null;
        }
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
