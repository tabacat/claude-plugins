using System.Globalization;
using Aiflow.Args;
using Aiflow.Commands;
using Aiflow.Core;
using Aiflow.Service.Mcp;

namespace Aiflow;

/// <summary>
/// The entry of the <c>aiflow</c> command: the parser of every command, the dispatch and the errors. A parsed command
/// without a handler is an internal error (<see cref="NoHandler"/>).
/// </summary>
public static class Cli
{
    /// <summary>The commands that work outside a git repository.</summary>
    public static readonly IReadOnlySet<string> Rootless = new HashSet<string>(StringComparer.Ordinal)
    {
        "doctor", "statusline", "service", "up", "app", "url", "intake-rules", "down", "notify", "projects", "forget",
        "gh-env", "node", "update", "plugin", "mcp", "ui", "stop", "agent-host", "session-view",
        "session-events", "search",
    };

    private static readonly Dictionary<string, Func<CliContext, int>> Handlers = new(StringComparer.Ordinal)
    {
        ["init"] = InitCommand.Run,
        ["chat"] = ChatCommand.Run,
        ["enqueue"] = EnqueueCommand.Run,
        ["report"] = AgentCommands.Report,
        ["start-pr"] = StartPrCommand.Run,
        ["status"] = AgentCommands.Status,
        ["stats"] = AgentCommands.Stats,
        ["tick"] = TickCommand.Run,
        ["after"] = AgentCommands.After,
        ["model"] = ModelCommand.Run,
        ["approve"] = AgentCommands.Approve,
        ["amend"] = AmendCommand.Run,
        ["reply"] = AgentCommands.Reply,
        ["review"] = c => PokeAfter(c, Aiflow.Queue.Review.ReviewRound.Main(c.PrArgs(), c.Stdout, c.Stderr)),
        ["review-plan"] = c => PokeAfter(c, Aiflow.Queue.Review.PlanReview.Main(c.PrArgs(), c.Stdout, c.Stderr)),
        ["setup-worktree"] = c => WorktreeCommands.SetupWorktree(c.Args.Str("id")!, c.Args.Str("dir")!, c.Root, c.Stdout),
        ["after-merge"] = c => WorktreeCommands.AfterMerge(c.Args.Str("id")!, (int)(c.Args.Int("from_index") ?? 0), c.Root, c.Stdout),
        ["drop-worktree"] = c => WorktreeCommands.DropWorktree(c.Args.Str("id")!, c.Args.Str("dir")!, c.Root, c.Stdout),
        ["pause"] = QueueControlCommands.Pause,
        ["resume"] = QueueControlCommands.Resume,
        ["fix-base"] = QueueControlCommands.FixBase,
        ["hold"] = QueueControlCommands.Hold,
        ["unhold"] = QueueControlCommands.Hold,
        ["retry"] = QueueControlCommands.Retry,
        ["cancel"] = TaskControlCommands.Cancel,
        ["allow-path"] = TaskControlCommands.AllowPath,
        ["attach"] = TaskControlCommands.Attach,
        ["run"] = ServiceCommands.Run,
        ["serve"] = ServeCommand.Run,
    };

    /// <summary>The handlers of the <see cref="Rootless"/> commands: they get the root or null.</summary>
    private static readonly Dictionary<string, Func<RootlessContext, int>> RootlessHandlers = new(StringComparer.Ordinal)
    {
        ["notify"] = RootlessCommands.Notify,
        ["statusline"] = RootlessCommands.Statusline,
        ["doctor"] = c => DoctorCommand.Run(AsCliContext(c)),
        ["gh-env"] = c => GhEnvCommand.Run(AsCliContext(c)),
        ["intake-rules"] = c => IntakeRulesCommand.Run(AsCliContext(c)),
        ["service"] = ServiceCommands.Service,
        ["up"] = ServiceCommands.Up,
        ["down"] = ServiceCommands.Down,
        ["ui"] = ServiceCommands.Ui,
        ["stop"] = ServiceCommands.Stop,
        ["search"] = SearchCommand.Run,
        ["projects"] = ServiceCommands.Projects,
        ["forget"] = ServiceCommands.Forget,
        ["app"] = ServiceCommands.App,
        ["node"] = c => Service.Node.NodeCli.Run(c.Args.Str("node_cmd"), c.Args.Str("origin"), c.Args.Str("name"),
            c.Args.Flag("new_key"), c.Args.Flag("json"), c.Stdout, c.Stderr, c.Seams.Time),
        ["url"] = ServiceCommands.Url,
        ["update"] = c => UpdateCommand.Run(AsCliContext(c)),
        ["plugin"] = c => HarnessCommands.Plugin(AsCliContext(c)),
        ["mcp"] = c => HarnessCommands.Mcp(AsCliContext(c)),
        ["agent-host"] = c => HostedCommands.AgentHost(AsCliContext(c)),
        ["session-view"] = c => HostedCommands.SessionView(AsCliContext(c)),
        ["session-events"] = c => HostedCommands.SessionEvents(AsCliContext(c)),
    };

    /// <summary>
    /// <c>aiflow --check-db</c>: creates a session store in a temporary folder, writes a row and reads it back; prints
    /// <c>sqlite: ok</c>. The aiflow home is not touched.
    /// </summary>
    public static int CheckDb(TextWriter stdout, TextWriter stderr, TimeProvider clock)
    {
        var dir = Path.Combine(Path.GetTempPath(), $"aiflow-check-db-{Environment.ProcessId}");
        try
        {
            using (var store = Service.SessionStore.Open(dir, line => stderr.Write(line + "\n")))
            {
                if (store is null)
                {
                    return 1;
                }

                var totals = new Tools.MeterTotals(new System.Text.Json.Nodes.JsonObject { ["m"] = new System.Text.Json.Nodes.JsonObject() }, "m", 1, 2);
                store.Save("check", new Tools.MeterRow("key", totals), clock);
                if (store.All() is not [("check", "key", { Tokens: 2 })])
                {
                    stderr.Write("sqlite: the row read back differs\n");
                    return 1;
                }
            }

            stdout.Write("sqlite: ok\n");
            return 0;
        }
#pragma warning disable CA1031 // a missing native library is a TypeInitializationException or a DllNotFoundException: report any
        catch (Exception e)
#pragma warning restore CA1031
        {
            stderr.Write($"sqlite: {e.GetType().Name}: {e.Message}\n");
            return 1;
        }
        finally
        {
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>The review wrote its result: the service passes the project now, not in its turn.</summary>
    private static int PokeAfter(CliContext c, int code)
    {
        c.PokeOwner(c.Store(c.Root));
        return code;
    }

    /// <summary>The context of a command class for a rootless run: <see cref="CliContext.RepositoryRoot"/> may be null.</summary>
    private static CliContext AsCliContext(RootlessContext c) => new(c.Args, c.Root, c.Stdin, c.Stdout, c.Stderr, c.Seams);

    /// <summary>
    /// Runs one command line and returns the exit code. Output is written with <c>\n</c> line ends; the caller gives
    /// UTF-8 writers.
    /// </summary>
    public static int Run(IReadOnlyList<string> args, Stream stdin, TextWriter stdout, TextWriter stderr, CliSeams seams)
    {
        if (args is ["--version"])
        {
            // cheap: no parser, no state of the machine
            stdout.Write($"aiflow {BuildInfo.Current}\n");
            return 0;
        }

        if (args is ["--check-db"])
        {
            // the install tests of CI: the native SQLite library of the package loads and a database works
            return CheckDb(stdout, stderr, seams.Time);
        }

        if (args.Count == 0)
        {
            // no command: open the panel, as `aiflow up --open` (it starts the service and works outside a repository)
            args = ["up", "--open"];
        }

        if (args.Count > 0 && args[0] == "up" && args.Contains("--hub"))
        {
            // The hub (the server image runs `up --foreground --hub`): the rest are ASP.NET Core host arguments, which
            // the parser of `up` does not know. The hub always runs in the foreground.
            return seams.RunHub([.. args.Skip(1).Where(a => a is not "--hub" and not "--foreground")]);
        }

        if (args.Count > 0 && args[0] == "hook")
        {
            // the hooks of Claude Code: JSON on stdin, JSON (or nothing) on stdout, always exit 0; no parser, no state
            return Hooks.HookCommand.Run([.. args.Skip(1)], stdin, stdout, stderr, seams);
        }

        if (args.Count > 0 && args[0] == DesktopCommands.Verb)
        {
            // the entries of the desktop (autostart, aiflow://, the Start menu, the MCP entry) run this binary;
            // everything after the mode passes untouched, so no parser
            return Service.Desktop.DesktopVerb.Run([.. args.Skip(1)], stderr, seams.DesktopVerb);
        }

        if (args is ["mcp", "--config"])
        {
            // the entry for claude_desktop_config.json (Settings → Developer → Edit Config)
            System.Text.Json.Nodes.JsonObject entry;
            try
            {
                entry = Service.Desktop.Autostart.DesktopEntry(seams.Desktop ?? new Service.Desktop.DesktopPlaces());
            }
            catch (AiflowError e)
            {
                stderr.Write($"aiflow: {e.Message}\n");
                return 1;
            }

            stdout.Write(AiflowJson.Indented(new System.Text.Json.Nodes.JsonObject
            {
                ["mcpServers"] = new System.Text.Json.Nodes.JsonObject { ["aiflow"] = entry },
            }, 2) + "\n");
            return 0;
        }

        if (args.Count > 0 && args[0] == "mcp" && !(args.Count > 1 && args[1] is "install" or "-h" or "--help"))
        {
            // the MCP server of the Claude app: JSON-RPC lines on stdin and stdout until stdin ends; it has no parser and no
            // help. Only `mcp install` and `mcp -h` go to the parser (HarnessCommands.Mcp)
            return new McpServer(new McpProjects(seams.Service, seams.Links, seams.Time), seams.Time).Serve(stdin, stdout);
        }

        var argv = args.ToList();
        List<string>? tail = null;
        if (argv.Count > 0 && argv[0] == "serve" && argv.IndexOf("--") is var cut and >= 0)
        {
            // the command of the process is everything after the first "--", with its own options
            tail = argv[(cut + 1)..];
            argv = argv[..cut];
        }

        ParsedArgs parsed;
        try
        {
            parsed = AiflowArgs.Build().Parse(argv, HelpWidth(seams));
        }
        catch (ArgExit e)
        {
            stdout.Write(e.Stdout);
            stderr.Write(e.Stderr);
            return e.Code;
        }

        if (tail is not null)
        {
            parsed["command"] = tail;
        }

        var cmd = parsed.Str("cmd")!;
        try
        {
            string? root;
            try
            {
                root = seams.RepoRoot();
            }
            catch (AiflowError)
            {
                root = null;
            }

            if (Rootless.Contains(cmd))
            {
                return RootlessHandlers.TryGetValue(cmd, out var rootless)
                    ? rootless(new RootlessContext(parsed, root, stdin, stdout, stderr, seams))
                    : NoHandler($"aiflow {cmd}", stderr);
            }

            if (root is null)
            {
                throw new AiflowError(Lang.L("запустите aiflow внутри git-репозитория", "run aiflow inside a git repository"));
            }

            var context = new CliContext(parsed, root, stdin, stdout, stderr, seams);
            if (cmd == "status" && parsed.Flag("intake_rules"))
            {
                return IntakeRulesCommand.Run(context);
            }

            return Handlers.TryGetValue(cmd, out var handler) ? handler(context) : NoHandler($"aiflow {cmd}", stderr);
        }
        catch (AiflowError e)
        {
            stderr.Write($"aiflow: {e.Message}\n");
            return 1;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // a file that cannot be read: one line is enough
            stderr.Write($"aiflow: {e.Message}\n");
            return 1;
        }
    }

    /// <summary>
    /// The width of the help, two columns less than the terminal: <c>COLUMNS</c> when it is a positive number, else the
    /// terminal of stdout, else 80.
    /// </summary>
    public static int HelpWidth(CliSeams seams)
    {
        if (int.TryParse(Environment.GetEnvironmentVariable("COLUMNS"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)
            && n > 0)
        {
            return n - 2;
        }

        return (seams.TerminalColumns() is int columns and > 0 ? columns : 80) - 2;
    }

    /// <summary>The answer of a command that the parser knows and no handler runs: exit 1.</summary>
    public static int NoHandler(string command, TextWriter stderr)
    {
        stderr.Write(Lang.L($"«{command}»: у этой команды нет обработчика", $"\"{command}\": this command has no handler") + "\n");
        return 1;
    }
}
