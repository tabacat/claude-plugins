using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Tools;

namespace Aiflow.Queue.Dispatch;

/// <summary>
/// <c>MissingTool</c>: stands in for <c>claude</c> or <c>gh</c> that the machine does not have. Every call raises an
/// <see cref="AiflowError"/> with the cause. The queue pass then runs only the commands (pause, resume, retry,
/// amendment) and fails with this cause.
/// </summary>
public sealed class MissingTool(AiflowError error) : IClaude, IGh
{
    /// <summary>Why the tool is missing.</summary>
    public AiflowError Error { get; } = error;

    private AiflowError Fail() => new(Error.Message);

    public IReadOnlyDictionary<string, JsonObject> Agents() => throw Fail();

    public (string? Sid, string Output) Launch(string? agent, string name, string? prompt, string? model = null,
        string? effort = null, string? mode = null, string? worktree = null, long window = 0, string? system = null,
        IReadOnlyList<string>? dirs = null) => throw Fail();

    public (string? Sid, string Output) Resume(string sessionId, string? prompt, string? mode = null, string? cwd = null,
        string? model = null, string? effort = null, long window = 0, string? name = null, IReadOnlyList<string>? dirs = null) =>
        throw Fail();

    public string Logs(string sid) => throw Fail();

    public bool Stop(string sid) => throw Fail();

    public Attachment Attached(string sid) => throw Fail();

    public bool Rm(string sid) => throw Fail();

    public JsonObject Pr(int number, string fields) => throw Fail();

    public void AddLabel(int number, string label) => throw Fail();

    public ProcessResult Call(IReadOnlyList<string> args, int timeout = 60) => throw Fail();

    public JsonNode? Json(params string[] args) => throw Fail();

    public void Prefetch(IEnumerable<int> numbers) => throw Fail();

    public Dictionary<int, JsonObject?> LinesBatch(IEnumerable<int> numbers) => throw Fail();

    public JsonObject? Seen(int number) => throw Fail();

    public void Forget(int number) => throw Fail();

    public int? Behind(string @base, string head) => throw Fail();

    public HashSet<string>? PrFiles(int number) => throw Fail();

    public ProcessResult CreateLabel(string name) => throw Fail();

    public void RemoveLabel(int number, string label) => throw Fail();

    public string RepoUrl() => throw Fail();

    public List<JsonObject>? PushRuns(string branch) => throw Fail();

    public JsonObject? LastPushRun(string branch, IReadOnlyList<JsonObject>? runs = null) => throw Fail();

    public List<string>? Outage() => throw Fail();

    public (int Online, List<string> Offline)? Runners() => throw Fail();

    public CiInfra? InfraFailure(long runId) => throw Fail();

    public bool RerunFailed(long runId) => throw Fail();

    public string FailedLog(long runId, int budget = 3000) => throw Fail();
}

/// <summary>
/// The background processes the Dispatcher starts (the <c>spawn_*</c> and <c>open_tab</c> arguments of Python's
/// <c>Dispatcher</c>); tests pass their own. A launcher is a pid, or null when the process did not start. The real
/// launchers are ported with the commands they start: <see cref="SpawnReview"/> starts <c>aiflow review</c>,
/// <see cref="SpawnPlanCheck"/> <c>aiflow review-plan</c>, <see cref="SpawnSetup"/>, <see cref="SpawnAfterMerge"/> and
/// <see cref="SpawnDrop"/> the worktree commands; <see cref="OpenTab"/> (not ported yet) raises.
/// </summary>
public sealed record DispatchSpawners
{
    /// <summary><c>spawn_review</c> (<c>spawn_review_process</c>): <c>aiflow review --pr N</c> in the folder.</summary>
    public Func<Store, JsonObject, string, long?> SpawnReview { get; init; } =
        (store, t, cwd) => AiflowProcess.Spawn(store, t, cwd, "review");

    /// <summary><c>spawn_plan_check</c> (<c>spawn_plan_check_process</c>): <c>aiflow review-plan --pr N</c> in the folder.</summary>
    public Func<Store, JsonObject, string, long?> SpawnPlanCheck { get; init; } =
        (store, t, cwd) => AiflowProcess.Spawn(store, t, cwd, "review-plan");

    /// <summary>
    /// <c>spawn_setup</c> (<c>spawn_setup_process</c>): <c>aiflow setup-worktree --id &lt;id&gt; --dir &lt;worktree&gt;</c>
    /// in the project folder, output to <c>runs/&lt;id&gt;/setup.log</c>.
    /// </summary>
    public Func<Store, JsonObject, string, long?> SpawnSetup { get; init; } =
        (store, t, dir) => AiflowProcess.Spawn(store, t, store.Root,
            ["setup-worktree", "--id", Py.Str(t["id"]), "--dir", dir], "setup.log");

    /// <summary>
    /// <c>spawn_drop</c> (<c>spawn_drop_process</c>): <c>aiflow drop-worktree --id &lt;id&gt; --dir &lt;worktree&gt;</c>
    /// in the project folder, output to <c>runs/&lt;id&gt;/worktree.log</c>.
    /// </summary>
    public Func<Store, JsonObject, string, long?> SpawnDrop { get; init; } =
        (store, t, dir) => AiflowProcess.Spawn(store, t, store.Root,
            ["drop-worktree", "--id", Py.Str(t["id"]), "--dir", dir], "worktree.log");

    /// <summary>One line of the service log (the queue pass of the service sets it; a pass of the CLI logs nothing).</summary>
    public Action<string> Log { get; init; } = _ => { };

    /// <summary><c>open_tab</c>: opens the session in a terminal tab, as the panel button (→ <c>dotnet-service</c>).</summary>
    public Action<string, JsonObject, string> OpenTab { get; init; } =
        (_, _, _) => throw new AiflowError("open_tab is not ported");

    /// <summary>
    /// <c>spawn_after_merge</c> (<c>spawn_after_merge_process</c>): <c>aiflow after-merge --id &lt;id&gt; --from &lt;n&gt;</c>
    /// in the project folder (<c>n</c> is <c>after_merge.from</c>, 0 by default), output to
    /// <c>runs/&lt;id&gt;/after_merge.log</c>.
    /// </summary>
    public Func<Store, JsonObject, long?> SpawnAfterMerge { get; init; } =
        (store, t) => AiflowProcess.Spawn(store, t, store.Root,
            ["after-merge", "--id", Py.Str(t["id"]), "--from", AfterMergeFrom(t)], "after_merge.log");

    // int((t.get("after_merge") or {}).get("from") or 0)
    private static string AfterMergeFrom(JsonObject t)
    {
        var from = (Py.Or(t["after_merge"], null) as JsonObject)?["from"];
        var n = Py.Truthy(from) ? Py.Int(from) ?? (long)(Py.Float(from) ?? 0) : 0;
        return n.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
}

/// <summary>
/// <c>spawn_review_process</c>: starts a command of this <c>aiflow</c> executable as a background process that outlives
/// the pass. Python starts <c>sys.executable aiflow.py</c>; here it is the running .NET executable.
/// </summary>
public static class AiflowProcess
{
    /// <summary>
    /// <c>aiflow &lt;command&gt; --pr N</c> in <paramref name="cwd"/>: stdin empty, stdout and stderr appended to
    /// <c>runs/&lt;id&gt;/auto-review.log</c>, no window. Returns the pid, or null when the process did not start.
    /// <paramref name="aiflow"/> replaces the program and its first arguments (tests); by default
    /// <see cref="Command"/>.
    /// </summary>
    public static long? Spawn(Store store, JsonObject t, string cwd, string command, IReadOnlyList<string>? aiflow = null) =>
        Spawn(store, t, cwd, [command, "--pr", Py.Str(t["pr"])], "auto-review.log", aiflow);

    /// <summary>
    /// <c>aiflow &lt;args&gt;</c> in <paramref name="cwd"/>: stdin empty, stdout and stderr appended to
    /// <c>runs/&lt;id&gt;/&lt;log&gt;</c>, no window. Returns the pid, or null when the process did not start.
    /// </summary>
    public static long? Spawn(Store store, JsonObject t, string cwd, IReadOnlyList<string> args, string log,
        IReadOnlyList<string>? aiflow = null)
    {
        aiflow ??= Command();
        if (aiflow is null || aiflow.Count == 0)
        {
            return null;
        }

        try
        {
            log = Path.Combine(store.Runs, Py.Str(t["id"]), log);
            Directory.CreateDirectory(Path.GetDirectoryName(log)!);
            List<string> cmd = [.. aiflow, .. args];
            var info = new System.Diagnostics.ProcessStartInfo
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                WorkingDirectory = cwd,
            };
            if (OperatingSystem.IsWindows())
            {
                // cmd appends both streams to the log: the process keeps writing after this one exits
                info.FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
                info.Arguments = "/d /s /c \"" + string.Join(' ', cmd.Select(a => $"\"{a}\"")) + $" >> \"{log}\" 2>&1\"";
            }
            else
            {
                info.FileName = "/bin/sh";
                foreach (var arg in (string[])["-c", "log=$1; shift; exec \"$@\" >>\"$log\" 2>&1 </dev/null", "sh", log, .. cmd])
                {
                    info.ArgumentList.Add(arg);
                }
            }

            using var process = System.Diagnostics.Process.Start(info);
            if (process is null)
            {
                return null;
            }

            process.StandardInput.Close();
            return process.Id;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// The running <c>aiflow</c>: its apphost (or single file), or <c>dotnet aiflow.dll</c> when the process is the
    /// <c>dotnet</c> host. Null when this process is not <c>aiflow</c> and none is next to it (a test host).
    /// </summary>
    public static IReadOnlyList<string>? Command()
    {
        var host = Environment.ProcessPath;
        if (host is null)
        {
            return null;
        }

        if (string.Equals(Path.GetFileNameWithoutExtension(host), "aiflow", StringComparison.OrdinalIgnoreCase))
        {
            return [host];
        }

        var dir = AppContext.BaseDirectory;
        var apphost = Path.Combine(dir, OperatingSystem.IsWindows() ? "aiflow.exe" : "aiflow");
        if (File.Exists(apphost))
        {
            return [apphost];
        }

        var dll = Path.Combine(dir, "aiflow.dll");
        return File.Exists(dll) && string.Equals(Path.GetFileNameWithoutExtension(host), "dotnet",
            StringComparison.OrdinalIgnoreCase) ? [host, dll] : null;
    }
}
