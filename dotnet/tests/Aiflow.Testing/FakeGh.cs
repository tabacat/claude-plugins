using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Tools;

namespace Aiflow.Testing;

/// <summary>GitHub for the tests: PRs in memory in the form <c>gh pr view --json</c> gives them.</summary>
public sealed class FakeGh : IGh
{
    /// <summary>The default PR body.</summary>
    public const string Plan = "<!-- ai-plan v1 -->\n## Цель и границы\nплан";

    public Dictionary<int, JsonObject> Prs { get; } = [];

    /// <summary>The files of each PR; null: unknown.</summary>
    public Dictionary<int, HashSet<string>?> Files { get; } = [];

    public JsonObject? PushRun { get; set; }

    /// <summary>The answer of <see cref="PushRuns"/>: the last run of each workflow that runs on push.</summary>
    public List<JsonObject> Runs { get; set; } = [];

    /// <summary>gh run list did not answer.</summary>
    public bool RunsDown { get; set; }

    public string? Infra { get; set; }

    /// <summary>The kind of <see cref="Infra"/>: <c>runner</c> or <c>network</c>.</summary>
    public string InfraKind { get; set; } = "runner";

    /// <summary>The names of the jobs without a runner; given only while <see cref="Infra"/> is set.</summary>
    public List<string> InfraNames { get; set; } = [];

    public (int Online, List<string> Offline)? RunnerState { get; set; }

    /// <summary>The outage of GitHub by githubstatus.com; null: the status cannot be read.</summary>
    public List<string>? OutageState { get; set; } = [];

    public List<IReadOnlyList<string>> Calls { get; } = [];

    /// <summary>The requests of <see cref="LinesBatch"/>.</summary>
    public List<List<int>> Batches { get; } = [];

    /// <summary>GitHub does not answer.</summary>
    public bool Down { get; set; }

    /// <summary>The exit code of the gh calls through <see cref="Call"/>.</summary>
    public int CallRc { get; set; }

    /// <summary>The stderr of a failed call through <see cref="Call"/>.</summary>
    public string CallError { get; set; } = "gh failed";

    /// <summary>How many commits PR branches are behind the base; null: unknown.</summary>
    public int? BehindBy { get; set; }

    /// <summary>Runs whose failed jobs were rerun.</summary>
    public List<long> Reruns { get; } = [];

    public bool RerunOk { get; set; } = true;

    public string FailLog { get; set; } = "FAIL Tests.Login_is_limited";

    public JsonObject AddPr(int n, string tid, string body = Plan, bool draft = false, string state = "OPEN",
        string? branch = null, IEnumerable<string>? files = null)
    {
        Prs[n] = new JsonObject
        {
            ["state"] = state,
            ["isDraft"] = draft,
            ["headRefName"] = branch ?? $"ai/{tid}",
            ["headRefOid"] = $"sha{n}",
            ["body"] = body,
            ["labels"] = new JsonArray(),
            ["comments"] = new JsonArray(),
            ["reviews"] = new JsonArray(),
            ["statusCheckRollup"] = new JsonArray(),
        };
        Files[n] = [.. files ?? []];
        return Prs[n];
    }

    public void Prefetch(IEnumerable<int> numbers)
    {
    }

    public void Forget(int number)
    {
    }

    public Dictionary<int, JsonObject?> LinesBatch(IEnumerable<int> numbers)
    {
        var nums = numbers.Distinct().Order().ToList();
        Batches.Add(nums);
        return Down ? [] : nums.ToDictionary(n => n, n => Prs.GetValueOrDefault(n));
    }

    public JsonObject? Seen(int number) => Down ? null : Prs.GetValueOrDefault(number);

    public JsonObject Pr(int number, string fields) =>
        !Down && Prs.TryGetValue(number, out var pr) ? pr : throw new AiflowError($"gh pr view {number}: нет ответа");

    public HashSet<string>? PrFiles(int number) => Files.GetValueOrDefault(number);

    /// <summary>The changed lines of each PR by file; a PR that is only in <see cref="Prs"/> has none.</summary>
    public Dictionary<int, List<FileLines>> Lines { get; } = [];

    /// <summary>The PRs whose files were asked, in order.</summary>
    public List<int> LinesAsked { get; } = [];

    /// <summary>GitHub does not give the files of PRs.</summary>
    public bool LinesDown { get; set; }

    public PrFileLines? PrLines(int number)
    {
        LinesAsked.Add(number);
        return Down || LinesDown ? null : new PrFileLines(Prs.ContainsKey(number), Lines.GetValueOrDefault(number) ?? []);
    }

    /// <summary>How many times the description of a PR was replaced.</summary>
    public int BodyEdits { get; private set; }

    /// <summary>GitHub refuses an edit of a PR description.</summary>
    public bool BodyEditFails { get; set; }

    public void SetPrBody(int number, string body)
    {
        if (BodyEditFails)
        {
            throw new AiflowError($"gh pr edit {number}: failed");
        }

        BodyEdits++;
        Prs[number]["body"] = body;
    }

    public int? Behind(string @base, string head) => BehindBy;

    public void AddLabel(int number, string label) => ((JsonArray)Prs[number]["labels"]!).Add(new JsonObject { ["name"] = label });

    public void RemoveLabel(int number, string label)
    {
        var pr = Prs[number];
        pr["labels"] = new JsonArray([.. ((JsonArray)pr["labels"]!)
            .Where(x => JsonRead.AsString(x?["name"]) != label)
            .Select(x => x?.DeepClone())]);
    }

    /// <summary>Runs on each call through <see cref="Call"/>, e.g. to read a <c>--body-file</c> before it is removed.</summary>
    public Action<IReadOnlyList<string>>? OnCall { get; set; }

    /// <summary>
    /// <c>gh pr merge --disable-auto</c> fails: true, and auto-merge stays on; false, and it was not enabled; null: it works.
    /// </summary>
    public bool? DisableAutoFails { get; set; }

    /// <summary>The calls that turn auto-merge off.</summary>
    public int DisableAutoCalls => Calls.Count(c => c.Contains("--disable-auto"));

    public ProcessResult Call(IReadOnlyList<string> args, int timeout = 60)
    {
        Calls.Add([.. args]);
        OnCall?.Invoke(args);
        var rc = CallRc == 0 && DisableAutoFails is not null && args.Contains("--disable-auto") ? 1 : CallRc;
        return new ProcessResult(["gh", .. args], rc, string.Empty, rc != 0 ? CallError : string.Empty);
    }

    public JsonNode? Json(params string[] args)
    {
        var p = Call(args);
        if (p.ExitCode != 0)
        {
            throw new AiflowError("gh " + string.Join(' ', args.Take(3)) + ": " + p.Stderr);
        }

        if (args.Contains("state,autoMergeRequest"))
        {
            return new JsonObject
            {
                ["state"] = Prs[int.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture)]["state"]?.DeepClone(),
                ["autoMergeRequest"] = DisableAutoFails == true ? new JsonObject { ["mergeMethod"] = "SQUASH" } : null,
            };
        }

        return null;
    }

    public ProcessResult CreateLabel(string name) => Call(["label", "create", name]);

    public List<JsonObject>? PushRuns(string branch)
    {
        Calls.Add(["run", "list", branch]);
        return RunsDown ? null : Runs;
    }

    public JsonObject? LastPushRun(string branch, IReadOnlyList<JsonObject>? runs = null) => PushRun;

    public bool RerunFailed(long runId)
    {
        if (RerunOk)
        {
            Reruns.Add(runId);
        }

        return RerunOk;
    }

    public string FailedLog(long runId, int budget = 3000) => FailLog;

    public List<string>? Outage()
    {
        Calls.Add(["outage"]);
        return OutageState;
    }

    /// <summary>null: no self-hosted runners; (online, [offline]).</summary>
    public (int Online, List<string> Offline)? Runners() => RunnerState;

    /// <summary>null: the code failed; a text: the runner or the network (<see cref="InfraKind"/>).</summary>
    public CiInfra? InfraFailure(long runId) =>
        Infra is null ? null : new CiInfra(InfraKind, Infra, [.. InfraNames]);

    /// <summary>Answers <see cref="RepoUrl"/> in place of the default, e.g. to hold or count the lookup.</summary>
    public Func<string>? OnRepoUrl { get; set; }

    public string RepoUrl() => OnRepoUrl?.Invoke() ?? "https://example.test/o/r";

    /// <summary>The label names of a PR.</summary>
    public HashSet<string> Labels(int number) =>
        [.. ((JsonArray)Prs[number]["labels"]!).Select(x => JsonRead.Str(x?["name"]))];
}
