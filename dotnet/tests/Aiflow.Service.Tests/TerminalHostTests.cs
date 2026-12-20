using System.Text;
using System.Text.RegularExpressions;
using Aiflow.Server.Modes;
using Aiflow.Service.Terminal;
using Aiflow.Testing;

namespace Aiflow.Service.Tests;

/// <summary>
/// The terminals of the panel on a real pseudo terminal (ConPTY on Windows, forkpty elsewhere); the program is the fake
/// of the tests in its pty mode, standing in for <c>claude attach</c>.
/// </summary>
public sealed partial class TerminalHostTests : IDisposable
{
    private readonly TerminalHost _host = new(TimeProvider.System);

    public void Dispose() => _host.Dispose();

    // the control sequences a pseudo terminal adds around the text (colours, cursor moves, titles)
    [GeneratedRegex(@"\x1b(\[[0-9;?]*[ -/]*[@-~]|\][^\x07\x1b]*(\x07|\x1b\\)|[()][0-9A-Za-z]|[=>])")]
    private static partial Regex Escape();

    private static TerminalRequest Fake(string sid = "s1", string kind = "attach", Func<bool>? alive = null) =>
        new(kind, "proj", "a", sid, AppContext.BaseDirectory, [FakeServer.Exe, "--pty"]) { StillAlive = alive };

    private static byte[] Typed(string line) => Encoding.UTF8.GetBytes(line + "\r");

    [Fact]
    public async Task Open_runs_the_program_and_a_late_viewer_gets_the_scrollback()
    {
        var info = _host.Open(Fake());
        Assert.Equal(("attach", "a", "proj", "s1", TerminalInfo.Running, (int?)null),
            (info.Kind, info.Task, info.Project, info.Sid, info.State, info.ExitCode));
        Assert.Equal(32, info.Id.Length);

        using var first = new Watch(_host.View(info.Id)!);
        await first.Until("ready");
        await first.View.WriteAsync(Typed("hello"), CancellationToken.None);
        await first.Until("echo:hello");

        using var late = new Watch(_host.View(info.Id)!);
        await late.Until("echo:hello");
        Assert.Equal([info.Id], _host.List().Select(t => t.Id));
        Assert.Equal(TerminalInfo.Running, _host.Get(info.Id)!.State);
    }

    [Fact]
    public void Running_terminal_of_the_same_session_is_reused()
    {
        var first = _host.Open(Fake("s1"));

        Assert.Equal(first.Id, _host.Open(Fake("s1", kind: "resume")).Id);
        Assert.NotEqual(first.Id, _host.Open(Fake("s2")).Id);
        Assert.Equal(2, _host.List().Count);
    }

    [Fact]
    public async Task Concurrent_opens_of_one_session_give_one_terminal()
    {
        var opened = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => _host.Open(Fake("s1")))));

        var only = Assert.Single(_host.List());
        Assert.All(opened, info => Assert.Equal(only.Id, info.Id));
    }

    [Fact]
    public async Task Killed_terminal_ignores_a_viewer_that_is_still_open()
    {
        var info = _host.Open(Fake());
        using var watch = new Watch(_host.View(info.Id)!);
        await watch.Until("ready");

        Assert.True(_host.Kill(info.Id));

        await watch.View.WriteAsync(Typed("hello"), CancellationToken.None);
        watch.View.Resize(80, 24);
    }

    [Fact]
    public async Task Resize_reaches_the_program()
    {
        var info = _host.Open(Fake());
        using var watch = new Watch(_host.View(info.Id)!);
        await watch.Until("ready");

        watch.View.Resize(77, 21);
        await watch.View.WriteAsync(Typed("size"), CancellationToken.None);

        await watch.Until("size 77x21");
    }

    [Fact]
    public async Task The_size_belongs_to_the_viewer_that_types_or_claims()
    {
        var info = _host.Open(Fake());
        using var first = new Watch(_host.View(info.Id)!);
        using var second = new Watch(_host.View(info.Id)!);
        await first.Until("ready");

        first.View.Resize(101, 31);
        second.View.Resize(91, 29); // not the owner: kept, not applied
        await AskSize(first, "size 101x31");
        Assert.DoesNotContain("size 91x29", first.Snapshot());

        await AskSize(second, "size 91x29"); // typing claims the stored size

        first.View.Resize(103, 33, claim: true); // the focus claims at once
        await AskSize(first, "size 103x33");

        first.Dispose(); // the owner left: the next report is applied
        second.View.Resize(93, 27);
        await AskSize(second, "size 93x27");
    }

    [Fact]
    public async Task Every_viewer_gets_the_size_and_whether_it_owns_it()
    {
        var info = _host.Open(Fake());
        using var first = new Watch(_host.View(info.Id)!);
        using var second = new Watch(_host.View(info.Id)!);
        await first.Until("ready");
        Assert.Equal(0, first.SizesWaiting); // nobody set a size yet

        first.View.Resize(101, 31);
        Assert.Equal((101, 31, true), await first.NextSize());
        Assert.Equal((101, 31, false), await second.NextSize());

        second.View.Resize(91, 29); // no claim: kept, the owner and the size stay
        Assert.Equal((0, 0), (first.SizesWaiting, second.SizesWaiting));

        await second.View.WriteAsync(Typed("size"), CancellationToken.None); // typing claims the stored size
        Assert.Equal((91, 29, false), await first.NextSize());
        Assert.Equal((91, 29, true), await second.NextSize());

        second.Dispose(); // the owner left: the size stays, nobody owns it
        Assert.Equal((91, 29, false), await first.NextSize());
    }

    [Fact]
    public async Task A_viewer_that_attaches_gets_the_size_after_the_scrollback()
    {
        var info = _host.Open(Fake());
        using var first = new Watch(_host.View(info.Id)!);
        await first.Until("ready");
        first.View.Resize(88, 22);

        using var late = _host.View(info.Id)!;
        Assert.True(late.Events.TryRead(out var kept));
        Assert.NotNull(kept.Output);
        Assert.True(late.Events.TryRead(out var size));
        Assert.Equal((TerminalEvent.Size, (int?)88, (int?)22, false), (size.Type, size.Cols, size.Rows, size.Owner));
    }

    // the program may read a size that the pseudo terminal changed a moment ago: ask again until it answers
    private static async Task AskSize(Watch watch, string expected)
    {
        for (var i = 0; i < 40; i++)
        {
            await watch.View.WriteAsync(Typed("size"), CancellationToken.None);
            await Task.Delay(250);
            if (watch.Snapshot().Contains(expected, StringComparison.Ordinal))
            {
                return;
            }
        }

        Assert.Fail($"no {expected}; output: {watch.Snapshot()}");
    }

    [Fact]
    public void The_program_gets_hyperlinks_enabled_unless_the_request_says_otherwise()
    {
        Assert.Equal("1", TerminalHost.Options(Fake()).Environment["FORCE_HYPERLINK"]);

        var own = Fake() with { Environment = new Dictionary<string, string> { ["FORCE_HYPERLINK"] = "0" } };
        Assert.Equal("0", TerminalHost.Options(own).Environment["FORCE_HYPERLINK"]);
    }

    [Fact]
    public void A_panel_session_repaints_the_whole_fullscreen_frame()
    {
        var env = Aiflow.Service.Desktop.SessionTabs.PanelEnv();

        Assert.Equal("1", env["CLAUDE_CODE_ALT_SCREEN_FULL_REPAINT"]);
        Assert.Equal("1", env["CLAUDE_CODE_DISABLE_TERMINAL_TITLE"]);
    }

    [Fact]
    public async Task End_of_the_program_is_the_exit_event_and_a_new_open_replaces_the_terminal()
    {
        var info = _host.Open(Fake());
        using var watch = new Watch(_host.View(info.Id)!);
        await watch.Until("ready");

        await watch.View.WriteAsync(Typed("exit 3"), CancellationToken.None);
        var end = await watch.UntilEnd();

        Assert.Equal(("exit", (int?)3), (end.Type, end.Code));
        Assert.Equal((TerminalInfo.Exited, (int?)3), (_host.Get(info.Id)!.State, _host.Get(info.Id)!.ExitCode));
        await watch.View.WriteAsync(Typed("ignored"), CancellationToken.None); // input after the end is dropped

        // a viewer that comes later still sees the scrollback and the end
        using var late = new Watch(_host.View(info.Id)!);
        await late.Until("ready");
        Assert.Equal("exit", (await late.UntilEnd()).Type);

        var again = _host.Open(Fake());
        Assert.NotEqual(info.Id, again.Id);
        Assert.Null(_host.Get(info.Id));
    }

    [Fact]
    public async Task Attach_that_ends_with_0_while_the_session_lives_is_elsewhere()
    {
        var moved = _host.Open(Fake("s1", alive: () => true));
        var ended = _host.Open(Fake("s2", alive: () => false));
        using var a = new Watch(_host.View(moved.Id)!);
        using var b = new Watch(_host.View(ended.Id)!);
        await a.Until("ready");
        await b.Until("ready");

        await a.View.WriteAsync(Typed("exit 0"), CancellationToken.None);
        await b.View.WriteAsync(Typed("exit 0"), CancellationToken.None);

        Assert.Equal("elsewhere", (await a.UntilEnd()).Type);
        Assert.Equal(("exit", (int?)0), ((await b.UntilEnd()).Type, (await b.UntilEnd()).Code));
        Assert.Equal(TerminalInfo.Elsewhere, _host.Get(moved.Id)!.State);
        Assert.Equal(TerminalInfo.Exited, _host.Get(ended.Id)!.State);
    }

    [Fact]
    public async Task Open_and_end_of_a_session_console_are_logged_with_the_result()
    {
        var lines = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var host = new TerminalHost(TimeProvider.System, log: lines.Enqueue);
        var moved = host.Open(Fake("s1", alive: () => true));
        var ended = host.Open(Fake("s2", kind: "resume"));
        using var a = new Watch(host.View(moved.Id)!);
        using var b = new Watch(host.View(ended.Id)!);
        await a.Until("ready");
        await b.Until("ready");

        await a.View.WriteAsync(Typed("exit 0"), CancellationToken.None);
        await b.View.WriteAsync(Typed("exit 3"), CancellationToken.None);
        await a.UntilEnd();
        await b.UntilEnd();

        var all = lines.ToList();
        var open = Assert.Single(all, l => l.StartsWith("attach open:", StringComparison.Ordinal) && l.Contains("sid=s1", StringComparison.Ordinal));
        Assert.Contains($"project=proj task=a sid=s1 kind=attach by=panel-console term={moved.Id}", open, StringComparison.Ordinal);
        Assert.Contains("kind=resume", Assert.Single(all, l => l.StartsWith("attach open:", StringComparison.Ordinal) && l.Contains("sid=s2", StringComparison.Ordinal)), StringComparison.Ordinal);
        var end = Assert.Single(all, l => l.StartsWith("attach end:", StringComparison.Ordinal) && l.Contains("sid=s1", StringComparison.Ordinal));
        Assert.Contains($"term={moved.Id}", end, StringComparison.Ordinal);
        Assert.Contains("code=0 result=elsewhere", end, StringComparison.Ordinal);
        Assert.Contains("code=3 result=exited", Assert.Single(all, l => l.StartsWith("attach end:", StringComparison.Ordinal) && l.Contains("sid=s2", StringComparison.Ordinal)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Kill_ends_the_program_and_forgets_the_terminal()
    {
        var info = _host.Open(Fake());
        using (var watch = new Watch(_host.View(info.Id)!))
        {
            await watch.Until("ready");
        }

        Assert.True(_host.Kill(info.Id));

        Assert.Null(_host.Get(info.Id));
        Assert.Null(_host.View(info.Id));
        Assert.Empty(_host.List());
        Assert.False(_host.Kill(info.Id));
    }

    /// <summary>
    /// What a viewer received: the output as text without control sequences, the size events not taken yet, and the
    /// end event.
    /// </summary>
    private sealed class Watch(ITerminalView view) : IDisposable
    {
        private readonly List<byte> _bytes = [];
        private readonly Queue<TerminalEvent> _sizes = new();
        private TerminalEvent? _end;

        public ITerminalView View => view;

        /// <summary>The size events received and not taken yet, without waiting for more.</summary>
        public int SizesWaiting
        {
            get
            {
                Snapshot();
                return _sizes.Count;
            }
        }

        private string Text => Escape().Replace(Encoding.UTF8.GetString([.. _bytes]), string.Empty);

        public void Dispose() => view.Dispose();

        /// <summary>The text received so far, without waiting for more.</summary>
        public string Snapshot()
        {
            while (view.Events.TryRead(out var e))
            {
                Take(e);
            }

            return Text;
        }

        public Task Until(string text) => Read(() => Text.Contains(text, StringComparison.Ordinal), "the text " + text);

        /// <summary>The next size event: its size and whether this viewer owns it.</summary>
        public async Task<(int Cols, int Rows, bool Owner)> NextSize()
        {
            await Read(() => _sizes.Count > 0, "a size");
            var e = _sizes.Dequeue();
            return (e.Cols!.Value, e.Rows!.Value, e.Owner);
        }

        private void Take(TerminalEvent e)
        {
            if (e.Output is { } output)
            {
                _bytes.AddRange(output);
            }
            else if (e.Type == TerminalEvent.Size)
            {
                _sizes.Enqueue(e);
            }
            else
            {
                _end = e;
            }
        }

        public async Task<TerminalEvent> UntilEnd()
        {
            await Read(() => _end is not null, "the end");
            return _end!.Value;
        }

        private async Task Read(Func<bool> done, string what)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            while (!done())
            {
                if (!await view.Events.WaitToReadAsync(timeout.Token))
                {
                    Assert.Fail($"the terminal ended before {what}; output: {Text}");
                }

                while (view.Events.TryRead(out var e))
                {
                    Take(e);
                }
            }
        }
    }
}
