using System.Threading.Channels;
using Aiflow.Server.Modes;
using Porta.Pty;

namespace Aiflow.Service.Terminal;

/// <summary>
/// One terminal of the panel: a program in a pseudo terminal, its scrollback and its viewers. The output is read on its
/// own thread and goes to the scrollback and to every viewer; the end of the program is sent once, as <c>exit</c> or
/// <c>elsewhere</c>, and then the channels of the viewers complete.
/// </summary>
/// <remarks>
/// Locks: <c>_resizeLock</c> (outer) orders the size changes; <c>_lock</c> (inner) guards the viewers, the owner and the
/// scrollback and is taken by the reading thread for every chunk of output. A call into the pseudo terminal that can
/// wait for its output to be read (<see cref="IPtyConnection.Resize"/>: ConPTY redraws the screen into the output pipe
/// and waits while the pipe is full) is never made under <c>_lock</c>, or the reading thread waits for the lock and the
/// pipe is never read. The state is read without a lock, so the host never waits for a terminal.
/// </remarks>
internal sealed class PtyTerminal : IDisposable
{
    // how long the output that is still in the pipe is waited for after the program ended
    private static readonly TimeSpan Drain = TimeSpan.FromSeconds(1);

    private readonly Lock _lock = new();
    private readonly Lock _resizeLock = new();
    private readonly IPtyConnection _pty;
    private readonly TerminalRequest _request;
    private readonly Scrollback _scrollback = new();
    private readonly List<Viewer> _viewers = [];
    private readonly SemaphoreSlim _input = new(1, 1);
    private readonly Task _reader;
    private readonly Action? _onEnded;
    private readonly Action<string>? _log;
    private Viewer? _owner;
    private (int Cols, int Rows)? _applied; // the size of the pseudo terminal, once a viewer set it; written under both locks
    private volatile Status _status = new(TerminalInfo.Running, null); // written under _lock, read without it
    private int _ended;
    private bool _disposed;

    /// <param name="ended">Called once when the program ended (not when the terminal is disposed).</param>
    /// <param name="log">Gets one line when the program ended: the exit code and whether the session lives on elsewhere.</param>
    public PtyTerminal(string id, TerminalRequest request, IPtyConnection pty, DateTimeOffset createdAt, Action? ended = null,
        Action<string>? log = null)
    {
        Id = id;
        _request = request;
        _pty = pty;
        _onEnded = ended;
        _log = log;
        CreatedAt = createdAt;
        _reader = Task.Factory.StartNew(Read, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        _pty.ProcessExited += (_, e) => _ = EndAfterDrainAsync(e.ExitCode);
    }

    public string Id { get; }

    public string Project => _request.Project;

    public string Sid => _request.Sid;

    public string Kind => _request.Kind;

    /// <summary>The root process of the terminal (<c>cmd.exe</c> for a batch file), 0 when unknown.</summary>
    public long Pid
    {
        get
        {
#pragma warning disable CA1031 // a disposed connection has no pid
            try
            {
                return _pty.Pid;
            }
            catch (Exception)
            {
                return 0;
            }
#pragma warning restore CA1031
        }
    }

    public DateTimeOffset CreatedAt { get; }

    public bool Running => _status.State == TerminalInfo.Running;

    public TerminalInfo Info()
    {
        var status = _status;
        return new TerminalInfo(Id, _request.Kind, _request.Task, _request.Project, _request.Sid, status.State, status.ExitCode, CreatedAt);
    }

    /// <summary>
    /// A new viewer: the scrollback first, then the size of the pseudo terminal (when a viewer already set it), or the
    /// end event when the program already ended.
    /// </summary>
    public ITerminalView View()
    {
        var channel = Channel.CreateUnbounded<TerminalEvent>(new UnboundedChannelOptions { SingleReader = true });
        var viewer = new Viewer(this, channel); // its own size comes later, with its first resize
        lock (_lock)
        {
            var kept = _scrollback.Snapshot();
            if (kept.Length > 0)
            {
                channel.Writer.TryWrite(new TerminalEvent(kept));
            }

            if (Running)
            {
                _viewers.Add(viewer);
                if (_applied is { } size)
                {
                    channel.Writer.TryWrite(SizeEvent(size, owner: false));
                }
            }
            else
            {
                channel.Writer.TryWrite(EndEvent());
                channel.Writer.TryComplete();
            }
        }

        return viewer;
    }

    public void Kill()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }
        }

#pragma warning disable CA1031 // the program may have ended already
        try
        {
            _pty.Kill();
        }
        catch (Exception)
        {
        }
#pragma warning restore CA1031
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (Running)
            {
                _status = new Status(TerminalInfo.Exited, null); // killed: a viewer that is still open writes and resizes nothing
            }

            foreach (var viewer in _viewers)
            {
                viewer.Channel.Writer.TryComplete();
            }

            _viewers.Clear();
        }

#pragma warning disable CA1031 // the program may have ended already; the connection still frees the pseudo terminal
        try
        {
            _pty.Kill();
        }
        catch (Exception)
        {
        }
#pragma warning restore CA1031
        // _input is not disposed: a viewer may still be writing, and a semaphore without a wait handle holds nothing
        _pty.Dispose();
    }

    private void Read()
    {
        var buffer = new byte[16 * 1024];
        try
        {
            while (true)
            {
                var n = _pty.ReaderStream.Read(buffer, 0, buffer.Length);
                if (n <= 0)
                {
                    break;
                }

                var chunk = buffer.AsSpan(0, n).ToArray();
                lock (_lock)
                {
                    _scrollback.Append(chunk);
                    foreach (var viewer in _viewers)
                    {
                        viewer.Channel.Writer.TryWrite(new TerminalEvent(chunk));
                    }
                }
            }
        }
#pragma warning disable CA1031 // a closed pseudo terminal ends the reading with an error on some platforms
        catch (Exception)
        {
        }
#pragma warning restore CA1031

        // the pipe closed: the program ended, or ends now
        if (_pty.WaitForExit(5000))
        {
            End(_pty.ExitCode);
        }
    }

    private async Task EndAfterDrainAsync(int code)
    {
        await Task.WhenAny(_reader, Task.Delay(Drain)).ConfigureAwait(false);
        End(code);
    }

    private void End(int code)
    {
        if (Interlocked.Exchange(ref _ended, 1) != 0)
        {
            return;
        }

        var elsewhere = false;
        if (code == 0 && _request.StillAlive is { } alive)
        {
#pragma warning disable CA1031 // a failing check of the session is not "elsewhere"
            try
            {
                elsewhere = alive();
            }
            catch (Exception)
            {
            }
#pragma warning restore CA1031
        }

        if (_log is not null && _request.Kind is "attach" or "resume")
        {
#pragma warning disable CA1031 // a failing log never stops the end of a terminal
            try
            {
                _log($"attach end: project={_request.Project} task={_request.Task ?? "-"} sid={_request.Sid} term={Id} "
                    + $"kind={_request.Kind} code={code} result={(elsewhere ? "elsewhere" : "exited")}");
            }
            catch (Exception)
            {
            }
#pragma warning restore CA1031
        }

        bool disposed;
        lock (_lock)
        {
            _status = new Status(elsewhere ? TerminalInfo.Elsewhere : TerminalInfo.Exited, code);
            var end = EndEvent();
            foreach (var viewer in _viewers)
            {
                viewer.Channel.Writer.TryWrite(end);
                viewer.Channel.Writer.TryComplete();
            }

            _viewers.Clear();
            disposed = _disposed;
        }

        if (disposed)
        {
            return; // the reader or the exit event ended a disposed terminal: the host does not hear of it any more
        }

#pragma warning disable CA1031 // the callback of the host never stops the end of the terminal
        try
        {
            _onEnded?.Invoke();
        }
        catch (Exception)
        {
        }
#pragma warning restore CA1031
    }

    private TerminalEvent EndEvent()
    {
        var status = _status;
        return status.State == TerminalInfo.Elsewhere ? new TerminalEvent(null, "elsewhere") : new TerminalEvent(null, "exit", status.ExitCode);
    }

    private async ValueTask WriteAsync(ReadOnlyMemory<byte> input, CancellationToken cancellation)
    {
        if (!Running)
        {
            return;
        }

        await _input.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            await _pty.WriterStream.WriteAsync(input, cancellation).ConfigureAwait(false);
            await _pty.WriterStream.FlushAsync(cancellation).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException)
        {
            // the program ended, or the terminal was killed, between the check and the write
        }
        finally
        {
            _input.Release();
        }
    }

    // Several viewers (the panel window, a torn-off window, a browser tab) may show one terminal, each in its own size,
    // but the program draws for one. The size belongs to the viewer that typed last (or reported a size first); the
    // sizes of the others are kept and applied when they type.
    // A focus (claim) makes the viewer the owner at once. The choice of the owner and the pty resize are one step under
    // _resizeLock, so a late resize of the former owner cannot overwrite the size of the new one; the pty resize itself
    // runs without _lock (see the remarks of the class).
    // Every viewer gets the size of the pseudo terminal and whether it owns it (the size event): the others show the
    // terminal in that size, not in the size of their window, so the text drawn for the owner does not wrap there.
    private void Resize(Viewer viewer, int cols, int rows, bool claim)
    {
        lock (_resizeLock)
        {
            lock (_lock)
            {
                viewer.Size = (cols, rows);
                if (_owner is not null && _owner != viewer && !claim)
                {
                    return;
                }

                _owner = viewer;
            }

            ApplySize(cols, rows);
        }
    }

    private void Claim(Viewer viewer)
    {
        lock (_lock)
        {
            if (_owner == viewer || viewer.Size is null)
            {
                return; // every keystroke of the owner: no wait for a resize in progress
            }
        }

        lock (_resizeLock)
        {
            (int Cols, int Rows) own;
            lock (_lock)
            {
                if (_owner == viewer || viewer.Size is not { } size)
                {
                    return;
                }

                own = size;
                _owner = viewer;
            }

            ApplySize(own.Cols, own.Rows);
        }
    }

    // called under _resizeLock, without _lock; also when only the owner changed: the viewers learn the new owner
    private void ApplySize(int cols, int rows)
    {
        var size = (Math.Clamp(cols, 2, 1000), Math.Clamp(rows, 1, 500));
        bool change;
        lock (_lock)
        {
            if (!Running)
            {
                return;
            }

            change = _applied != size;
        }

        if (change)
        {
            try
            {
                _pty.Resize(size.Item1, size.Item2); // may wait until the reading thread drains the output
                lock (_lock)
                {
                    _applied = size;
                }
            }
            catch (InvalidOperationException)
            {
                // the pseudo terminal closed or was disposed meanwhile (ObjectDisposedException is one too)
            }
        }

        lock (_lock)
        {
            SendSize();
        }
    }

    // called under _lock
    private void SendSize()
    {
        if (!Running || _applied is not { } size)
        {
            return;
        }

        foreach (var viewer in _viewers)
        {
            viewer.Channel.Writer.TryWrite(SizeEvent(size, viewer == _owner));
        }
    }

    private static TerminalEvent SizeEvent((int Cols, int Rows) size, bool owner) =>
        new(null, TerminalEvent.Size, Cols: size.Cols, Rows: size.Rows, Owner: owner);

    private void Detach(Viewer viewer)
    {
        lock (_lock)
        {
            _viewers.Remove(viewer);
            if (_owner == viewer)
            {
                _owner = null;
                SendSize(); // the others keep the size and know that nobody owns it
            }
        }

        viewer.Channel.Writer.TryComplete();
    }

    private sealed record Status(string State, int? ExitCode);

    private sealed class Viewer(PtyTerminal terminal, Channel<TerminalEvent> channel) : ITerminalView
    {
        public (int Cols, int Rows)? Size { get; set; }

        public Channel<TerminalEvent> Channel => channel;

        public ChannelReader<TerminalEvent> Events => channel.Reader;

        public ValueTask WriteAsync(ReadOnlyMemory<byte> input, CancellationToken cancellation)
        {
            terminal.Claim(this);
            return terminal.WriteAsync(input, cancellation);
        }

        public void Resize(int cols, int rows, bool claim = false) => terminal.Resize(this, cols, rows, claim);

        public void Dispose() => terminal.Detach(this);
    }
}
