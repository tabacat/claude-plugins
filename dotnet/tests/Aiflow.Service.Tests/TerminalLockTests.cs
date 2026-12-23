using System.Text;
using Aiflow.Server.Modes;
using Aiflow.Service.Terminal;
using Aiflow.Tools;
using Porta.Pty;

namespace Aiflow.Service.Tests;

/// <summary>
/// The locks of the terminals on a fake pseudo terminal: a resize that waits for its output to be read does not stop
/// the reading thread, and a terminal that is stuck in a resize does not stop the host.
/// </summary>
public sealed class TerminalLockTests : IDisposable
{
    // long enough for a busy machine; shorter than the hold of FakePty.Resize, else a blocked host would pass
    private static readonly TimeSpan Answer = TimeSpan.FromSeconds(20);

    private readonly List<FakePty> _ptys = [];
    private readonly TerminalHost _host;

    public TerminalLockTests() => _host = new TerminalHost(TimeProvider.System, _ => Spawn());

    public void Dispose() => _host.Dispose();

    private FakePty Spawn()
    {
        var pty = new FakePty();
        lock (_ptys)
        {
            _ptys.Add(pty);
        }

        return pty;
    }

    private static TerminalRequest Request(string sid) => new("attach", "proj", "a", sid, AppContext.BaseDirectory, ["fake"]);

    [Fact]
    public async Task Resize_that_waits_for_its_output_to_be_read_completes()
    {
        var info = _host.Open(Request("s1"));
        var pty = _ptys.Single();
        using var view = _host.View(info.Id)!;
        await Receive(view, "ready");

        // ConPTY redraws the screen into the output pipe and returns when the pipe is read
        var resize = OnOwnThread(() => view.Resize(90, 25));
        await resize.WaitAsync(Answer);
        await Receive(view, "redraw 90x25");

        Assert.False(pty.ResizeStuck);
        await view.WriteAsync(Encoding.UTF8.GetBytes("x"), CancellationToken.None).AsTask().WaitAsync(Answer);
    }

    [Fact]
    public async Task Terminal_stuck_in_a_resize_does_not_stop_the_host_and_its_output()
    {
        var busy = _host.Open(Request("s1"));
        var pty = _ptys.Single();
        using var view = _host.View(busy.Id)!;
        await Receive(view, "ready");
        view.Resize(80, 24); // the viewer owns the size: its typing claims nothing

        pty.Hold();
        var stuck = OnOwnThread(() => view.Resize(100, 30));
        await pty.InResize.WaitAsync(Answer);

        await OnOwnThread(() =>
        {
            Assert.Single(_host.List());
            Assert.Equal(TerminalInfo.Running, _host.Get(busy.Id)!.State);
            _host.View(busy.Id)!.Dispose();
            var other = _host.Open(Request("s2"));
            _host.View(other.Id)!.Dispose();
        }).WaitAsync(Answer);

        pty.Emit("later output");
        await Receive(view, "later output");
        await view.WriteAsync(Encoding.UTF8.GetBytes("x"), CancellationToken.None).AsTask().WaitAsync(Answer);
        Assert.False(stuck.IsCompleted);

        pty.Release();
        await stuck.WaitAsync(Answer);
    }

    [Fact]
    public void Attach_consoles_are_in_the_registry_while_they_run()
    {
        // the queue tells a panel console from an external terminal by this file: a wake opens no tab over the panel
        var dir = Directory.CreateTempSubdirectory("aiflow-terminals-");
        try
        {
            var path = Path.Combine(dir.FullName, PanelAttaches.FileName);
            using var host = new TerminalHost(TimeProvider.System, _ => Spawn(), path);
            var info = host.Open(Request("s1"));
            host.Open(Request("s2") with { Kind = "resume" }); // not an attach: it starts the session, the queue sees it
            Assert.Equal([1L], PanelAttaches.Pids(path, "s1", _ => true));
            Assert.Empty(PanelAttaches.Pids(path, "s2", _ => true));

            host.Kill(info.Id);
            Assert.Empty(PanelAttaches.Pids(path, "s1", _ => true));
        }
        finally
        {
            dir.Delete(true);
        }
    }

    [Fact]
    public async Task Attach_console_whose_program_ends_leaves_the_registry()
    {
        var dir = Directory.CreateTempSubdirectory("aiflow-terminals-");
        try
        {
            var path = Path.Combine(dir.FullName, PanelAttaches.FileName);
            using (var host = new TerminalHost(TimeProvider.System, _ => Spawn(), path))
            {
                var info = host.Open(Request("s1"));
                Assert.Equal([1L], PanelAttaches.Pids(path, "s1", _ => true));

                _ptys.Single().Exit(); // the program ended by itself: the reader sees the end of the output
                using var timeout = new CancellationTokenSource(Answer);
                while (PanelAttaches.Pids(path, "s1", _ => true).Count > 0)
                {
                    await Task.Delay(20, timeout.Token);
                }

                Assert.Equal(TerminalInfo.Exited, host.Get(info.Id)!.State);
            }
        }
        finally
        {
            dir.Delete(true);
        }
    }

    // a thread of its own: Task.Run waits for a free thread of the pool, which a busy test run may not have in time
    private static Task OnOwnThread(Action action) =>
        Task.Factory.StartNew(action, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    private static async Task Receive(ITerminalView view, string text)
    {
        using var timeout = new CancellationTokenSource(Answer);
        var seen = new StringBuilder();
        while (!seen.ToString().Contains(text, StringComparison.Ordinal))
        {
            var e = await view.Events.ReadAsync(timeout.Token);
            if (e.Output is { } output)
            {
                seen.Append(Encoding.UTF8.GetString(output));
            }
        }
    }

    /// <summary>
    /// A pseudo terminal with an output pipe: <see cref="Resize"/> writes a redraw into the pipe and, like ConPTY with a
    /// full pipe, returns only when the reader took it and came back for more (or after a timeout, as stuck).
    /// <see cref="Hold"/> makes the next resize wait until <see cref="Release"/>.
    /// </summary>
    private sealed class FakePty : IPtyConnection
    {
        private readonly object _gate = new();
        private readonly Queue<byte[]> _pending = new();
        private readonly ManualResetEventSlim _hold = new(true);
        private readonly TaskCompletionSource _inResize = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private long _written;
        private long _returned;
        private bool _readerWaiting;
        private bool _closed;

        public FakePty()
        {
            ReaderStream = new Output(this);
            Emit("ready");
        }

        public event EventHandler<PtyExitedEventArgs>? ProcessExited
        {
            add { }
            remove { }
        }

        public Stream ReaderStream { get; }

        public Stream WriterStream { get; } = Stream.Null;

        public int Pid => 1;

        public int ExitCode => 0;

        public bool ResizeStuck { get; private set; }

        public Task InResize => _inResize.Task;

        public void Hold() => _hold.Reset();

        public void Release() => _hold.Set();

        public void Emit(string text)
        {
            lock (_gate)
            {
                var bytes = Encoding.UTF8.GetBytes(text);
                _pending.Enqueue(bytes);
                _written += bytes.Length;
                Monitor.PulseAll(_gate);
            }
        }

        public void Resize(int cols, int rows)
        {
            _inResize.TrySetResult();
            _hold.Wait(TimeSpan.FromSeconds(60));
            Emit($"redraw {cols}x{rows}");
            lock (_gate)
            {
                var target = _written;
                while (!_closed && !(_returned >= target && _readerWaiting))
                {
                    if (!Monitor.Wait(_gate, TimeSpan.FromSeconds(10)))
                    {
                        ResizeStuck = true;
                        return;
                    }
                }
            }
        }

        public void Kill() => Close();

        // the program ends: the output pipe closes
        public void Exit() => Close();

        public bool WaitForExit(int milliseconds) => true;

        public void Dispose()
        {
            Close();
            _hold.Set();
        }

        private void Close()
        {
            lock (_gate)
            {
                _closed = true;
                Monitor.PulseAll(_gate);
            }
        }

        private int Read(Span<byte> buffer)
        {
            lock (_gate)
            {
                while (_pending.Count == 0 && !_closed)
                {
                    _readerWaiting = true;
                    Monitor.PulseAll(_gate);
                    Monitor.Wait(_gate);
                }

                _readerWaiting = false;
                if (_pending.Count == 0)
                {
                    return 0;
                }

                var chunk = _pending.Dequeue();
                chunk.CopyTo(buffer);
                _returned += chunk.Length;
                return chunk.Length;
            }
        }

        private sealed class Output(FakePty pty) : Stream
        {
            public override bool CanRead => true;

            public override bool CanSeek => false;

            public override bool CanWrite => false;

            public override long Length => throw new NotSupportedException();

            public override long Position
            {
                get => throw new NotSupportedException();
                set => throw new NotSupportedException();
            }

            public override int Read(byte[] buffer, int offset, int count) => pty.Read(buffer.AsSpan(offset, count));

            public override void Flush()
            {
            }

            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

            public override void SetLength(long value) => throw new NotSupportedException();

            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }
}
