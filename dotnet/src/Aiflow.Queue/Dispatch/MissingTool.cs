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

    public (string? Sid, string Output) Launch(string agent, string name, string? prompt, string? model = null,
        string? effort = null, string? mode = null, string? worktree = null, long window = 0, string? system = null) =>
        throw Fail();

    public (string? Sid, string Output) Resume(string sessionId, string prompt, string? mode = null, string? cwd = null,
        string? model = null, string? effort = null, long window = 0, string? name = null) => throw Fail();

    public string Logs(string sid) => throw Fail();

    public bool Stop(string sid) => throw Fail();

    public bool Attached(string sid) => throw Fail();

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

    public string? InfraFailure(long runId) => throw Fail();

    public bool RerunFailed(long runId) => throw Fail();

    public string FailedLog(long runId, int budget = 3000) => throw Fail();
}

/// <summary>
/// The background processes the Dispatcher starts (the <c>spawn_*</c> and <c>open_tab</c> arguments of Python's
/// <c>Dispatcher</c>); tests pass their own. A launcher is a pid, or null when the process did not start. The real
/// launchers are ported with the commands they start: until then the default is "did not start" (null), and
/// <see cref="OpenTab"/> raises.
/// </summary>
public sealed record DispatchSpawners
{
    /// <summary><c>spawn_review</c>: <c>aiflow review --pr N</c> in the folder (→ <c>dotnet-dispatch-flow</c>).</summary>
    public Func<Store, JsonObject, string, long?> SpawnReview { get; init; } = (_, _, _) => null;

    /// <summary><c>spawn_plan_check</c>: <c>aiflow review-plan --pr N</c> (→ <c>dotnet-dispatch-plan</c>).</summary>
    public Func<Store, JsonObject, string, long?> SpawnPlanCheck { get; init; } = (_, _, _) => null;

    /// <summary><c>spawn_setup</c>: <c>aiflow setup-worktree</c> (→ <c>dotnet-dispatch-flow</c>).</summary>
    public Func<Store, JsonObject, string, long?> SpawnSetup { get; init; } = (_, _, _) => null;

    /// <summary><c>spawn_drop</c>: <c>aiflow drop-worktree</c> (→ <c>dotnet-dispatch-flow</c>).</summary>
    public Func<Store, JsonObject, string, long?> SpawnDrop { get; init; } = (_, _, _) => null;

    /// <summary><c>open_tab</c>: opens the session in a terminal tab, as the panel button (→ <c>dotnet-service</c>).</summary>
    public Action<string, JsonObject, string> OpenTab { get; init; } =
        (_, _, _) => throw new AiflowError("open_tab is not ported");

    /// <summary><c>spawn_after_merge</c>: <c>aiflow after-merge</c> (→ <c>dotnet-dispatch-flow</c>).</summary>
    public Func<Store, JsonObject, long?> SpawnAfterMerge { get; init; } = (_, _) => null;
}
