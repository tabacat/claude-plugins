using Aiflow.Core;

namespace Aiflow.Args;

/// <summary>
/// The parser of <see cref="Cli.Run"/>: every sub-command with its arguments and help texts. The help is English
/// whatever the interface language is (an exception to the <c>L(ru, en)</c> rule). The order of the <c>AddParser</c>
/// calls is the order of the help inside a group; the groups come in the order of <see cref="Groups"/>.
/// </summary>
public static class AiflowArgs
{
    private const string S = ArgParser.Suppress;

    private const string Queue = "Queue";
    private const string Tasks = "Tasks";
    private const string Service = "Service";
    private const string Setup = "Setup";

    /// <summary>The groups of the commands in the help of <c>aiflow</c>, in this order.</summary>
    internal static readonly string[] Groups = [Queue, Tasks, Service, Setup];

    private static string HarnessNames => string.Join(", ", new Aiflow.Service.Harness.Harnesses(new Aiflow.Service.Harness.HarnessEnv()).Known);

    public static ArgParser Build()
    {
        var ap = new ArgParser("aiflow", $"aiflow {BuildInfo.Current}: a task queue for background Claude Code sessions");
        ap.Add("--version", kind: ArgKind.Version, help: "show program's version number and exit", version: $"aiflow {BuildInfo.Current}");
        var sub = ap.AddSubparsers("cmd", required: true, Groups);

        // Queue
        var e = ap.AddParser(sub, "enqueue", "queue tasks (JSON on stdin)", Queue);
        e.Add("file", "a JSON file with the tasks; stdin by default", nargs: Nargs.Optional);
        e.Add("--separate", kind: ArgKind.StoreTrue,
            help: "several tasks in one call: the user asked for separate tasks, or they are separate features");
        e.Add("--project", "queue in another project of the service (the repository folder name)");
        e.Add("--then", "a task of this project that waits for the queued ones", metavar: "ID");
        e.Add("--split-of", "the queued tasks are the other parts of the task ID that the user decided to split",
            metavar: "ID", dest: "split_of");
        e.Add("--goal", "tasks of the goal ID (its session queues them): a round of the goal, the queue approves the plans", metavar: "ID");
        e.Add("--no-wait", kind: ArgKind.StoreTrue, dest: "no_wait",
            help: "do not hurry the queue and do not wait for the planner sessions");
        e.Add("--title", "with --split-of: the new title of the task ID, for what stays in it as the first part");
        var s = ap.AddParser(sub, "status", "queue state", Queue);
        s.Add("--json", "print JSON", ArgKind.StoreTrue);
        s.Add("--active", "only the unfinished tasks, with their links", ArgKind.StoreTrue);
        s.Add("--project", "the queue of another project of the service (a name from aiflow projects)");
        s.Add("--intake-rules", S, ArgKind.StoreTrue);
        var sts = ap.AddParser(sub, "stats", "statistics: why tasks went to a human, review rounds, time by stage, cost", Queue);
        sts.Add("--days", "tasks created in this many days; 0 for all time", type: ArgType.Int, @default: (long)Aiflow.View.Stats.DefaultDays);
        sts.Add("--json", "print JSON", ArgKind.StoreTrue);
        var se = ap.AddParser(sub, "search", "find past work by the words of the tasks and their chats", Queue);
        se.Add("words", "all of them must occur in a task; '\"exact words\"' is a phrase; give the options after the words",
            nargs: Nargs.ZeroOrMore);
        se.Add("--project", "another project of the service (a name from aiflow projects); default: the current one");
        se.Add("--all", "every project of the service", ArgKind.StoreTrue);
        se.Add("--task", "only this task: id or project/id", metavar: "ID");
        se.Add("--days", "only messages of the last DAYS days", type: ArgType.Int);
        se.Add("--limit", "how many tasks to show", type: ArgType.Int, @default: Commands.SearchCommand.DefaultLimit);
        se.Add("--around", "in place of words: the messages around a hit; REF is in square brackets in the output", metavar: "REF");
        se.Add("--json", "print JSON", ArgKind.StoreTrue);
        ap.AddParser(sub, "tick", "one pass of the queue", Queue);
        ap.AddParser(sub, "fix-base", "add a task that fixes the red base branch", Queue);

        // Tasks
        var af = ap.AddParser(sub, "after", "make a task wait for another: id or project/id", Tasks);
        af.Add("id", "the task that waits");
        af.Add("dep", "the task it waits for: id or project/id");
        af.Add("--remove", "remove the dependency", ArgKind.StoreTrue);
        var r = ap.AddParser(sub, "report", "session report", Tasks);
        r.Add("id", "task id");
        r.Add("--role", "the role of the reporting session", required: true, choices: ["planner", "designer", "worker"]);
        r.Add("--status", "the state to report", required: true,
            choices: ["plan_ready", "delegate", "self_execute", "started", "answered", "session", "design", "designed", "round", "resolve", "ready_for_review", "done", "approved", "limit_reached", "error", "blocked"]);
        r.Add("--pr", "pull request number", type: ArgType.Int);
        r.Add("--complexity", "implementation estimate (planner): trivial only with delegate", choices: ["trivial", "simple", "complex"]);
        r.Add("--summary", "one or two lines for the user");
        r.Add("--details-file", "a file with the details (Markdown; with --status resolve a JSON list of decisions about stopped tasks)");
        r.Add("--model", "the model of the interactive session (with --status session), if the user named it");
        r.Add("--effort", "the effort of the interactive session (with --status session)");
        r.Add("--context", "the context window of the interactive session, for example 200k or 1M (with --status session)");
        var sp = ap.AddParser(sub, "start-pr", "in the task worktree: the task branch, a draft PR and the report about it", Tasks);
        sp.Add("id", "task id");
        sp.Add("--role", "the role of the session: planner reports self_execute, worker reports started", required: true,
            choices: ["planner", "worker"]);
        sp.Add("--title", "the title of the PR", required: true);
        sp.Add("--body", "the description of the PR; default: the title");
        sp.Add("--body-file", "a file with the description (Markdown)");
        sp.Add("--summary", "one line for the user; default: the title");
        sp.Add("--plan", "a plan PR (planner): release the branch for the worker and send no report", ArgKind.StoreTrue);
        var hd = ap.AddParser(sub, "hold", "pause one task", Tasks);
        hd.Add("id", "task id");
        hd.Add("--reason", "why the task is paused");
        var uh = ap.AddParser(sub, "unhold", "resume a paused task", Tasks);
        uh.Add("id", "task id");
        var cn = ap.AddParser(sub, "cancel", "cancel tasks: stop their sessions and close the PRs", Tasks);
        cn.Add("ids", "task ids", nargs: Nargs.OneOrMore);
        cn.Add("--keep-pr", "do not close the PR", ArgKind.StoreTrue);
        cn.Add("--with-dependents", "also cancel the open tasks that depend on these ones (also in other projects)", ArgKind.StoreTrue);
        var apv = ap.AddParser(sub, "approve", "approve the plan (label plan-approved)", Tasks);
        apv.Add("id", "task id");
        var al = ap.AddParser(sub, "allow-path", "allow a task to change protected paths (a human only)", Tasks);
        al.Add("id", "task id");
        al.Add("paths", "a glob relative to the root, for example 'src/*/Migrations/**'", nargs: Nargs.OneOrMore);
        var am = ap.AddParser(sub, "amend", "amend a running task: its current session gets the change", Tasks);
        am.Add("id", "task id");
        am.Add("text", "the amendment", nargs: Nargs.ZeroOrMore);
        am.Add("--file", "file with the amendment text; - for stdin");
        am.Add("--moved", "numbers of amendments (1,2) moved to another task: no longer a part of this one; needs --to");
        am.Add("--to", "the task (id or project/id) the amendments are moved to");
        var nt = ap.AddParser(sub, "notify", "an external event → the task session (as an amendment); finds the task by hints", Tasks);
        nt.Add("text", "the event text", nargs: Nargs.ZeroOrMore);
        nt.Add("--file", "file with the text; - for stdin");
        nt.Add("--task", "task id");
        nt.Add("--project", "project (folder or name) when the task id is not unique");
        nt.Add("--path", "a file or folder inside the task worktree; the current folder by default");
        nt.Add("--port", "a port the aiflow serve process of the task listens on", type: ArgType.Int);
        nt.Add("--branch", "branch ai/<id>");
        nt.Add("--source", "where the event comes from", @default: "notify");
        nt.Add("--key", "the event id in its source: a repeat with the same source and key is not delivered");
        nt.Add("--no-fallback", "do not fall back to the only interactive task when no hint matches", ArgKind.StoreTrue);
        var md = ap.AddParser(sub, "model", "set the planner, designer and worker model, effort and context window for a task", Tasks);
        md.Add("id", "task id");
        md.Add("--planner", "planner model: fable, opus, sonnet, haiku or a full id; default: as in the project");
        md.Add("--planner-effort", "planner effort: " + string.Join(", ", Models.Efforts));
        md.Add("--designer", "designer model (the stage \"interface design\")");
        md.Add("--designer-effort", "designer effort");
        md.Add("--worker", "worker model");
        md.Add("--worker-effort", "worker effort");
        md.Add("--planner-context", "planner context window in tokens: 200k, 1M, or default");
        md.Add("--designer-context", "designer context window in tokens");
        md.Add("--worker-context", "worker context window in tokens");
        var at = ap.AddParser(sub, "attach", "attach files to a task: copies in .aiflow/<id>/files, the paths go to its session", Tasks);
        at.Add("id", "task id");
        at.Add("files", "the files to attach", nargs: Nargs.OneOrMore);
        at.Add("--note", "what the files are and what to do with them");
        var rp = ap.AddParser(sub, "reply", "reply in a review thread", Tasks);
        rp.Add("--pr", "pull request number", type: ArgType.Int, required: true);
        rp.Add("--comment-id", "the review comment to reply to", required: true);
        rp.Add("--body-file", "a file with the reply text", required: true);
        var rv = ap.AddParser(sub, "review", "one review round of a PR", Tasks);
        rv.Add("--pr", "pull request number", type: ArgType.Int, required: true);
        var serve = ap.AddParser(sub, "serve", "a long-running process of a task (dev server), kept by the service", Tasks);
        serve.Add("id", "task id");
        serve.Add("--name", "process name (dev)");
        serve.Add("--port", "the port of the process", type: ArgType.Int);
        serve.Add("--dir", "folder (the current one by default)");
        serve.Add("--wait", "seconds to wait until the process is ready", type: ArgType.Float, @default: 60.0);
        serve.Add("--stop", "stop the process", kind: ArgKind.StoreTrue);
        serve.Add("--list", "list the processes of the task", kind: ArgKind.StoreTrue);
        serve.Add("command", "-- <command>; {port} is a free port", nargs: Nargs.ZeroOrMore);

        // Service
        var up = ap.AddParser(sub, "up", "start the service (all projects and the panel), add the current project to it", Service);
        up.Add("--open", "open the panel", ArgKind.StoreTrue);
        up.Add("--foreground", "run the service in this terminal", ArgKind.StoreTrue);
        up.Add("--autostart", "start the service at sign-in", ArgKind.StoreTrue, noneDefault: true);
        up.Add("--no-autostart", "turn off start at sign-in", ArgKind.StoreFalse, dest: "autostart");
        var u = ap.AddParser(sub, "ui", "the panel in the browser", Service);
        u.Add("--port", "the port of the panel", type: ArgType.Int);
        u.Add("--open", "open the panel in the browser", kind: ArgKind.StoreTrue);
        u.Add("--detach", "run in the background", kind: ArgKind.StoreTrue);
        u.Add("--stop", "stop a separately started panel", ArgKind.StoreTrue);
        u.Add("--demo", "a demo panel with fixture data on its own port (8766 by default): reads and writes no queue", ArgKind.StoreTrue);
        u.Add("--scenario", "with --demo: the fixture scenario (board by default)", metavar: "NAME");
        var app = ap.AddParser(sub, "app", "aiflow as an app: start the service at sign-in and install the panel as an app (PWA)", Service);
        app.Add("--remove", "turn off start at sign-in", ArgKind.StoreTrue);
        app.Add("--no-open", "do not open the panel window", ArgKind.StoreTrue);
        var dn = ap.AddParser(sub, "down", "stop the service", Service);
        dn.Add("--no-autostart", "and turn off start at sign-in", ArgKind.StoreTrue);
        ap.AddParser(sub, "stop", "stop the service and the panel (Claude sessions keep working)", Service);
        var rn = ap.AddParser(sub, "run", "plugin monitor: start the service and relay the project events", Service);
        rn.Add("--events", "relay the project events", kind: ArgKind.StoreTrue);
        rn.Add("--detach", S, ArgKind.StoreTrue);
        ap.AddParser(sub, "projects", "projects of the service", Service);
        var fg = ap.AddParser(sub, "forget", "remove a project from the service", Service);
        fg.Add("path", "the project folder; the current one by default", nargs: Nargs.Optional);
        ap.AddParser(sub, "chat", "chat with the project coordinator in this terminal; the tab is named after the project", Service);
        ap.AddParser(sub, "statusline", "one line for statusLine", Service);

        // Setup
        ap.AddParser(sub, "init", "set up the repository", Setup);
        var d = ap.AddParser(sub, "doctor", "check the environment", Setup);
        d.Add("--quick", "skip the slow checks", ArgKind.StoreTrue);
        d.Add("--hook", kind: ArgKind.StoreTrue, help: S);
        d.Add("--min-version", S, dest: "min_version");
        var upd = ap.AddParser(sub, "update", "update the aiflow app to the latest release", Setup);
        upd.Add("--check", "only check whether there is a newer release", ArgKind.StoreTrue);
        upd.Add("--channel", "save the update channel first: stable (stable releases only) or prerelease (also the newest build of master)",
            metavar: "CHANNEL");
        upd.Add("--harness", "after the app also update the plugin of this harness (repeatable): " + HarnessNames, ArgKind.Append, metavar: "NAME");
        var pl = ap.AddParser(sub, "plugin", "the aiflow plugin in a harness", Setup);
        var pls = pl.AddSubparsers("plugin_cmd", required: true);
        var plu = pl.AddParser(pls, "update", "update the aiflow plugin in a harness");
        plu.Add("--harness", "the harness (repeatable): " + HarnessNames, ArgKind.Append, metavar: "NAME");
        var pli = pl.AddParser(pls, "install", "install the aiflow plugin in a harness (codex, gemini, qwen, opencode)");
        pli.Add("--harness", "the harness (repeatable): " + HarnessNames, ArgKind.Append, metavar: "NAME");
        var mc = ap.AddParser(sub, "mcp", "the aiflow MCP server for the Claude chat (mcp --config prints the config entry)", Setup);
        var mcs = mc.AddSubparsers("mcp_cmd", required: true);
        var mci = mc.AddParser(mcs, "install", "add the aiflow MCP entry to a harness");
        mci.Add("--harness", "the harness (repeatable): " + HarnessNames, ArgKind.Append, metavar: "NAME");
        var n = ap.AddParser(sub, "node", "aiflow-server node: join, status, leave", Setup);
        var ns = n.AddSubparsers("node_cmd", required: true);
        var j = n.AddParser(ns, "join", "join a server (the key is made by itself); exit 0: waits for approval or approved");
        j.Add("origin", "server address, https://host[:port]");
        j.Add("--name", "node name on the server; the host name by default");
        j.Add("--new-key", "a new key (a new node)", ArgKind.StoreTrue);
        var nst = n.AddParser(ns, "status", "the server link");
        nst.Add("--json", "print JSON", ArgKind.StoreTrue);
        n.AddParser(ns, "leave", "leave: delete the key and node settings");

        // hidden: they parse, but the help does not list them
        var ge = ap.AddParser(sub, "gh-env", S);
        ge.Add("--hook", kind: ArgKind.StoreTrue);
        var sv = ap.AddParser(sub, "service", S);
        sv.Add("--spawn", kind: ArgKind.StoreTrue);
        var url = ap.AddParser(sub, "url", S);
        url.Add("url");
        var p = ap.AddParser(sub, "pause");
        p.Add("reason", nargs: Nargs.Optional);
        var rs = ap.AddParser(sub, "resume");
        rs.Add("--red", "continue review and merge though the base branch is red", ArgKind.StoreTrue);
        var rt = ap.AddParser(sub, "retry");
        rt.Add("id");
        var sw = ap.AddParser(sub, "setup-worktree", S);
        sw.Add("--id", required: true);
        sw.Add("--dir", required: true);
        var amg = ap.AddParser(sub, "after-merge", S);
        amg.Add("--id", required: true);
        amg.Add("--from", dest: "from_index", type: ArgType.Int, @default: 0L);
        var dw = ap.AddParser(sub, "drop-worktree", S);
        dw.Add("--id", required: true);
        dw.Add("--dir", required: true);
        var rvp = ap.AddParser(sub, "review-plan", S);
        rvp.Add("--pr", type: ArgType.Int, required: true);
        ap.AddParser(sub, "intake-rules", S);
        var ah = ap.AddParser(sub, "agent-host", S); // one turn of a hosted session, detached
        ah.Add("sid");
        var vw = ap.AddParser(sub, "session-view", S); // the console of a hosted session
        vw.Add("sid");
        var ev = ap.AddParser(sub, "session-events", S); // the event log of a hosted session as text
        ev.Add("sid");
        ev.Add("--follow", "keep printing new events", ArgKind.StoreTrue);
        ev.Add("--chat", "keep printing new events and send the typed lines to the session", ArgKind.StoreTrue);
        return ap;
    }
}
