using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Core;

namespace Aiflow.Tools;

/// <summary>GitHub as the queue uses it.</summary>
public interface IGh : IPlanGh
{
    /// <summary>Runs gh with the retry of network failures.</summary>
    ProcessResult Call(IReadOnlyList<string> args, int timeout = 60);

    /// <summary>The JSON output of gh; throws <see cref="AiflowError"/> when gh fails.</summary>
    JsonNode? Json(params string[] args);

    /// <summary>The state of all PRs of a pass in GraphQL requests of 20, as <c>gh pr view --json</c>.</summary>
    void Prefetch(IEnumerable<int> numbers);

    /// <summary>
    /// One GraphQL request for the line counts; {number: PR} found, {number: null} no such PR; a number that the
    /// answer does not have is left out.
    /// </summary>
    Dictionary<int, JsonObject?> LinesBatch(IEnumerable<int> numbers);

    /// <summary>The PR from the prefetch of this pass, without a gh call.</summary>
    JsonObject? Seen(int number);

    void Forget(int number);

    /// <summary>How many commits <paramref name="head"/> is behind <paramref name="base"/>; null: unknown.</summary>
    int? Behind(string @base, string head);

    /// <summary>The files a PR changes; null: unknown.</summary>
    HashSet<string>? PrFiles(int number);

    /// <summary>The changed lines of a PR by file; null: gh did not answer.</summary>
    PrFileLines? PrLines(int number);

    /// <summary>Replaces the description of a PR; throws <see cref="AiflowError"/> when gh fails.</summary>
    void SetPrBody(int number, string body);

    /// <summary>Creates (or updates) a queue label.</summary>
    ProcessResult CreateLabel(string name);

    void RemoveLabel(int number, string label);

    /// <summary>The URL of the repository; "" when gh cannot tell it.</summary>
    string RepoUrl();

    /// <summary>
    /// For each workflow that runs on push, its newest run of push or <c>workflow_dispatch</c>; [] no such workflow,
    /// null gh did not answer.
    /// </summary>
    List<JsonObject>? PushRuns(string branch);

    /// <summary>The CI state of a branch: red when one workflow of <see cref="PushRuns"/> is red.</summary>
    JsonObject? LastPushRun(string branch, IReadOnlyList<JsonObject>? runs = null);

    /// <summary>The parts of GitHub with an outage that keeps CI from starting; null: unknown.</summary>
    List<string>? Outage();

    /// <summary>Self-hosted runners (online count, offline names); null: none or unknown.</summary>
    (int Online, List<string> Offline)? Runners();

    /// <summary>
    /// The build failed not because of the code: no failed step in a failed job (a runner), or a network error in the
    /// log of every failed job. Null: the code failed, or gh did not answer.
    /// </summary>
    CiInfra? InfraFailure(long runId);

    bool RerunFailed(long runId);

    /// <summary>The excerpt of the log of the failed jobs, without time stamps.</summary>
    string FailedLog(long runId, int budget = 3000);
}

/// <summary>The changed lines of a PR by file, at most the 3000 files that GitHub lists; not <paramref name="Found"/>: there is no such PR.</summary>
public sealed record PrFileLines(bool Found, IReadOnlyList<FileLines> Files);

/// <summary>The <c>gh</c> program in the project folder.</summary>
public sealed partial class GH : IGh
{
    public const string GithubStatusUrl = "https://www.githubstatus.com/api/v2/components.json";

    /// <summary>An outage of these is why CI does not appear on a PR.</summary>
    public static readonly IReadOnlyList<string> OutageComponents = ["Actions", "Webhooks", "Pull Requests"];

    private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromSeconds(10) };

    private readonly RunProcess _run;
    private readonly Action<TimeSpan>? _sleep;
    private readonly HttpClient _http;
    private readonly string? _home;
    private Dictionary<int, JsonObject> _prs = [];
    private string? _repoUrl;
    private string? _slug;

    /// <summary>
    /// <paramref name="bin"/> is the path of gh; <paramref name="run"/> replaces <see cref="ProcessRunner.Default"/>,
    /// <paramref name="sleep"/> the waits between retries, <paramref name="http"/> the client of githubstatus.com,
    /// <paramref name="home"/> the aiflow home with the defaults for all projects (default <see cref="AiflowPaths.Home"/>).
    /// </summary>
    public GH(string root, string bin, RunProcess? run = null, Action<TimeSpan>? sleep = null, HttpClient? http = null, string? home = null)
    {
        Root = root;
        Bin = bin;
        _run = run ?? ProcessRunner.Default;
        _sleep = sleep;
        _http = http ?? SharedHttp;
        _home = home;
    }

    public string Root { get; }

    public string Bin { get; }

    /// <summary>GitHub through the <c>gh</c> from PATH (<see cref="ProcessRunner.Need"/>).</summary>
    public static GH Create(string root) => new(root, ProcessRunner.Need("gh"));

    /// <summary>
    /// The owner/name of the repository as GitHub has it now (after a rename the remote still has the old one, and
    /// requests with a method do not follow the redirect); <c>{owner}/{repo}</c> when gh cannot tell it.
    /// </summary>
    public static string GhRepo(string? cwd, IReadOnlyDictionary<string, string>? env = null, RunProcess? run = null,
        Func<string, string>? need = null, Action<TimeSpan>? sleep = null)
    {
        run ??= ProcessRunner.Default;
        var p = GhRetry.WithRetry(
            () => run([(need ?? ProcessRunner.Need)("gh"), "repo", "view", "--json", "nameWithOwner", "-q", ".nameWithOwner"], cwd, 60, env),
            ["repo", "view"], sleep);
        var name = p.Stdout.Trim();
        return p.ExitCode == 0 && SlugRegex().IsMatch(name) ? name : "{owner}/{repo}";
    }

    public ProcessResult Call(IReadOnlyList<string> args, int timeout = 60) =>
        GhRetry.WithRetry(() => _run([Bin, .. args], Root, timeout, null), args, _sleep);

    public JsonNode? Json(params string[] args)
    {
        var p = Call(args);
        if (p.ExitCode != 0)
        {
            throw new AiflowError("gh " + string.Join(' ', args.Take(3)) + ": " + CommandText.Head(CommandText.Or(p.Stderr, p.Stdout).Trim(), 300));
        }

        return AiflowJson.Parse(p.Stdout.Length > 0 ? p.Stdout : "null");
    }

    public JsonObject Pr(int number, string fields)
    {
        if (_prs.TryGetValue(number, out var cached) && fields.Split(',').All(cached.ContainsKey))
        {
            return cached;
        }

        return Json("pr", "view", number.ToString(CultureInfo.InvariantCulture), "--json", fields) as JsonObject ?? [];
    }

    public void Prefetch(IEnumerable<int> numbers)
    {
        _prs = [];
        var nums = Numbers(numbers);
        if (nums.Count == 0)
        {
            return;
        }

        _slug ??= RepoSlug();
        var (owner, name) = Partition(_slug);
        if (name.Length == 0 || _slug.Contains('{', StringComparison.Ordinal))
        {
            return;
        }

        for (var i = 0; i < nums.Count; i += 20)
        {
            var part = nums.Skip(i).Take(20).ToList();
            var p = Call(GraphqlArgs(Query(part, PrGraphql.FieldsQuery), owner, name));
            var repo = Repository(p.Stdout) ?? [];
            foreach (var n in part)
            {
                if (repo[$"p{n}"] is JsonObject node)
                {
                    _prs[n] = PrGraphql.PrFromGraphql(node);
                }
            }
        }
    }

    public Dictionary<int, JsonObject?> LinesBatch(IEnumerable<int> numbers)
    {
        var output = new Dictionary<int, JsonObject?>();
        var nums = Numbers(numbers);
        if (nums.Count == 0)
        {
            return output;
        }

        _slug ??= RepoSlug();
        var (owner, name) = Partition(_slug);
        if (name.Length == 0 || _slug.Contains('{', StringComparison.Ordinal))
        {
            return output;
        }

        JsonObject? repo;
        try
        {
            var p = Call(GraphqlArgs(Query(nums, "state additions deletions mergedAt"), owner, name));
            repo = p.ExitCode == 0 ? Repository(p.Stdout, strict: true) : null;
        }
        catch (Exception e) when (e is AiflowError or System.Text.Json.JsonException or InvalidOperationException)
        {
            return output;
        }

        if (repo is null)
        {
            return output;
        }

        foreach (var n in nums)
        {
            if (!repo.TryGetPropertyValue($"p{n}", out var node))
            {
                continue;
            }

            if (node is JsonObject o)
            {
                output[n] = PrGraphql.PrFromGraphql(o);
            }
            else if (node is null)
            {
                output[n] = null;
            }
        }

        return output;
    }

    public JsonObject? Seen(int number) => _prs.GetValueOrDefault(number);

    public void Forget(int number) => _prs.Remove(number);

    public int? Behind(string @base, string head)
    {
        _slug ??= RepoSlug();
        var p = Call(["api", $"repos/{_slug}/compare/{@base}...{head}", "--jq", ".behind_by"]);
        return p.ExitCode == 0 && int.TryParse(p.Stdout.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n)
            ? n
            : null;
    }

    public HashSet<string>? PrFiles(int number)
    {
        var p = Call(["pr", "diff", number.ToString(CultureInfo.InvariantCulture), "--name-only"]);
        if (p.ExitCode != 0)
        {
            return null;
        }

        return [.. TextTools.SplitLines(p.Stdout).Select(x => x.Trim()).Where(x => x.Length > 0)];
    }

    public PrFileLines? PrLines(int number)
    {
        _slug ??= RepoSlug();
        var p = Call(["api", $"repos/{_slug}/pulls/{number.ToString(CultureInfo.InvariantCulture)}/files?per_page=100", "--paginate",
            "--jq", ".[] | {path: .filename, added: .additions, deleted: .deletions}"], timeout: 120);
        if (p.ExitCode != 0)
        {
            return p.Stderr.Contains("HTTP 404", StringComparison.Ordinal) ? new PrFileLines(false, []) : null;
        }

        var files = new List<FileLines>();
        foreach (var line in TextTools.SplitLines(p.Stdout).Where(x => x.Trim().Length > 0))
        {
            if (!AiflowJson.TryParse(line, out var parsed) || parsed is not JsonObject f || JsonRead.AsString(f["path"]) is not { } path)
            {
                return null;
            }

            files.Add(new FileLines(path, JsonRead.Int(f["added"]) ?? 0, JsonRead.Int(f["deleted"]) ?? 0));
        }

        return new PrFileLines(true, files);
    }

    public void SetPrBody(int number, string body)
    {
        // through a file: a description can be longer than a command line may be
        var file = Path.GetTempFileName();
        ProcessResult p;
        try
        {
            File.WriteAllText(file, body);
            p = Call(["pr", "edit", number.ToString(CultureInfo.InvariantCulture), "--body-file", file]);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new AiflowError(e.Message);
        }
        finally
        {
            File.Delete(file);
        }

        Forget(number);
        if (p.ExitCode != 0)
        {
            throw new AiflowError($"gh pr edit {number}: " + CommandText.Head(CommandText.Or(p.Stderr, p.Stdout).Trim(), 300));
        }
    }

    public ProcessResult CreateLabel(string name)
    {
        // the configured names: the defaults for all projects and the project's own over them
        var (color, description) = Labels.Spec(name, new Store(Root, home: _home).Config()["labels"] as JsonObject);
        return Call(["label", "create", name, "--color", color, "--description", description, "--force"]);
    }

    public void AddLabel(int number, string label)
    {
        var n = number.ToString(CultureInfo.InvariantCulture);
        var p = Call(["pr", "edit", n, "--add-label", label]);
        if (p.ExitCode != 0 && LabelMissingRegex().IsMatch(p.Stderr + p.Stdout))
        {
            var made = CreateLabel(label);
            if (made.ExitCode == 0)
            {
                p = Call(["pr", "edit", n, "--add-label", label]);
            }
        }

        Forget(number);
        if (p.ExitCode != 0)
        {
            var text = CommandText.Head(CommandText.Or(p.Stderr, p.Stdout).Trim(), 300);
            throw new AiflowError(Lang.L($"метка {label} не поставлена на PR #{number}: ", $"label {label} is not set on PR #{number}: ")
                + (text.Length > 0 ? text : $"gh exit {p.ExitCode}"));
        }
    }

    public void RemoveLabel(int number, string label)
    {
        Call(["pr", "edit", number.ToString(CultureInfo.InvariantCulture), "--remove-label", label]);
        Forget(number);
    }

    public string RepoUrl()
    {
        if (_repoUrl is null)
        {
            var p = Call(["repo", "view", "--json", "url", "-q", ".url"]);
            _repoUrl = p.ExitCode == 0 ? p.Stdout.Trim() : string.Empty;
        }

        return _repoUrl;
    }

    public List<JsonObject>? PushRuns(string branch)
    {
        var p = Call(["run", "list", "--branch", branch, "--limit", "40",
            "--json", "conclusion,status,url,headSha,event,workflowName,createdAt,databaseId,attempt,displayTitle"]);
        if (p.ExitCode != 0 || !AiflowJson.TryParse(p.Stdout.Length > 0 ? p.Stdout : "[]", out var parsed))
        {
            return null;
        }

        var runs = parsed is JsonArray a ? a.OfType<JsonObject>().ToList() : [];
        var onPush = runs.Where(r => JsonRead.AsString(r["event"]) == "push").Select(r => Key(r["workflowName"])).ToHashSet();
        var latest = new List<JsonObject>();
        var taken = new HashSet<string>();
        foreach (var r in runs)
        {
            // gh gives the newest first
            var wf = Key(r["workflowName"]);
            if (onPush.Contains(wf) && JsonRead.AsString(r["event"]) is "push" or "workflow_dispatch" && taken.Add(wf))
            {
                latest.Add(r);
            }
        }

        return latest;
    }

    public JsonObject? LastPushRun(string branch, IReadOnlyList<JsonObject>? runs = null)
    {
        runs ??= PushRuns(branch);
        if (runs is null || runs.Count == 0)
        {
            return null;
        }

        if (runs.Any(r => JsonRead.AsString(r["status"]) != "completed"))
        {
            return new JsonObject { ["status"] = "in_progress" };
        }

        var red = runs.FirstOrDefault(r => JsonRead.AsString(r["conclusion"]) is "failure" or "timed_out" or "startup_failure");
        if (red is not null)
        {
            return red;
        }

        var best = runs[0];
        foreach (var r in runs.Skip(1))
        {
            if (string.CompareOrdinal(CreatedAt(r), CreatedAt(best)) > 0)
            {
                best = r;
            }
        }

        return best;
    }

    public List<string>? Outage()
    {
        var host = (Environment.GetEnvironmentVariable("GH_HOST") ?? "github.com").ToLowerInvariant();
        if (host is not ("github.com" or "www.github.com"))
        {
            return null;
        }

        JsonNode? data;
        try
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            data = AiflowJson.Parse(_http.GetStringAsync(GithubStatusUrl, cancel.Token).GetAwaiter().GetResult());
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException
            or InvalidOperationException or IOException)
        {
            return null;
        }

        var components = (data as JsonObject)?["components"] as JsonArray ?? [];
        return [.. components.OfType<JsonObject>()
            .Where(c => JsonRead.AsString(c["name"]) is { } name && OutageComponents.Contains(name)
                && JsonRead.AsString(c["status"]) is "partial_outage" or "major_outage")
            .Select(c => JsonRead.Str(c["name"]))];
    }

    public (int Online, List<string> Offline)? Runners()
    {
        _slug ??= RepoSlug();
        var p = Call(["api", $"repos/{_slug}/actions/runners", "--jq", "[.runners[] | {name, status}]"]);
        if (p.ExitCode != 0 || !AiflowJson.TryParse(p.Stdout.Length > 0 ? p.Stdout : "[]", out var parsed))
        {
            return null;
        }

        if (parsed is not JsonArray { Count: > 0 } items)
        {
            return null;
        }

        var list = items.OfType<JsonObject>().ToList();
        return (list.Count(x => JsonRead.AsString(x["status"]) == "online"),
            [.. list.Where(x => JsonRead.AsString(x["status"]) != "online").Select(x => JsonRead.Str(x["name"]))]);
    }

    public CiInfra? InfraFailure(long runId)
    {
        if (FailedJobs(runId) is not { } jobs)
        {
            return null;
        }

        var jobNames = jobs.Select(j => JsonRead.Str(j["name"])).ToList();
        var names = string.Join(", ", jobNames);
        if (!jobs.Any(j => JsonRead.Truthy(j["failed"])))
        {
            var runners = string.Join(", ", TextTools.Sorted(jobs.Where(j => JsonRead.Truthy(j["runner"])).Select(j => JsonRead.Str(j["runner"])).Distinct()));
            return new CiInfra("runner", Lang.L(
                $"задания {names} упали без единого упавшего шага" + (runners.Length > 0 ? $" на раннере {runners}" : string.Empty)
                + " — сбой раннера или сети, не кода",
                $"the jobs {names} failed without a failed step" + (runners.Length > 0 ? $" on the runner {runners}" : string.Empty)
                + ": a runner or network failure, not the code"), jobNames);
        }

        // the raw log, not the excerpt of FailedLog: its budget may cut the network line
        var p = Call(["run", "view", runId.ToString(CultureInfo.InvariantCulture), "--log-failed"], timeout: 120);
        if (p.ExitCode != 0 || p.Stdout.Trim().Length == 0)
        {
            return new CiInfra(string.Empty, string.Empty, [], LogMissing: true);
        }

        var lines = CiNetworkFailure.Lines(p.Stdout);
        if (jobNames.Any(n => !lines.ContainsKey(n)))
        {
            return null;
        }

        var line = lines[jobNames[0]];
        return new CiInfra("network", Lang.L(
            $"задания {names} упали из-за сети GitHub («{line}») — сбой не кода",
            $"the jobs {names} failed because of the GitHub network (\"{line}\"): not the code"), jobNames);
    }

    // the failed jobs of the build with their failed steps; null when gh did not answer or no job failed
    private List<JsonObject>? FailedJobs(long runId)
    {
        _slug ??= RepoSlug();
        var p = Call(["api", $"repos/{_slug}/actions/runs/{runId}/jobs", "--jq",
            "[.jobs[] | select(.conclusion == \"failure\" or .conclusion == \"cancelled\") | "
            + "{name, runner: .runner_name, failed: [.steps[]? | select(.conclusion == \"failure\") | .name]}]"]);
        if (p.ExitCode != 0 || !AiflowJson.TryParse(p.Stdout.Length > 0 ? p.Stdout : "[]", out var parsed))
        {
            return null;
        }

        var jobs = (parsed as JsonArray)?.OfType<JsonObject>().ToList() ?? [];
        return jobs.Count == 0 ? null : jobs;
    }

    public bool RerunFailed(long runId) =>
        Call(["run", "rerun", runId.ToString(CultureInfo.InvariantCulture), "--failed"]).ExitCode == 0;

    public string FailedLog(long runId, int budget = 3000)
    {
        var p = Call(["run", "view", runId.ToString(CultureInfo.InvariantCulture), "--log-failed"], timeout: 120);
        if (p.ExitCode != 0)
        {
            return string.Empty;
        }

        // a log row is "job<TAB>step<TAB>time message": the job and the step repeat on every row, only the message stays
        var rows = TextTools.SplitLines(p.Stdout).Select(x => LogPrefixRegex().Replace(x, string.Empty, 1).TrimEnd()).ToList();
        return FailedTests.Excerpt(rows, budget);
    }

    private static List<int> Numbers(IEnumerable<int> numbers) => [.. numbers.Where(n => n != 0).Distinct().Order()];

    private static (string Owner, string Name) Partition(string slug)
    {
        var i = slug.IndexOf('/', StringComparison.Ordinal);
        return i < 0 ? (slug, string.Empty) : (slug[..i], slug[(i + 1)..]);
    }

    private static string Query(IEnumerable<int> numbers, string fields) =>
        "query($owner: String!, $name: String!) { repository(owner: $owner, name: $name) { "
        + string.Join(' ', numbers.Select(n => $"p{n}: pullRequest(number: {n}) {{ {fields} }}")) + " } }";

    private static string[] GraphqlArgs(string query, string owner, string name) =>
        ["api", "graphql", "-f", $"query={query}", "-F", $"owner={owner}", "-F", $"name={name}"];

    // data.repository of the answer, null without it; strict: text that is not JSON throws
    private static JsonObject? Repository(string stdout, bool strict = false)
    {
        JsonNode? parsed;
        if (strict)
        {
            parsed = AiflowJson.Parse(stdout.Length > 0 ? stdout : "{}");
        }
        else if (!AiflowJson.TryParse(stdout.Length > 0 ? stdout : "{}", out parsed))
        {
            return null;
        }

        var data = (parsed as JsonObject)?["data"] as JsonObject;
        return data?["repository"] as JsonObject;
    }

    private static string Key(JsonNode? node) => node is null ? "\0null" : AiflowJson.Line(node);

    private static string CreatedAt(JsonObject r) => JsonRead.AsString(JsonRead.Or(r["createdAt"], string.Empty)) ?? string.Empty;

    private string RepoSlug() => GhRepo(Root, null, _run, _ => Bin, _sleep);

    // gh pr edit --add-label with a label the repository lacks: "'plan-approved' not found"
    [GeneratedRegex("not found", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LabelMissingRegex();

    [GeneratedRegex(@"^[\w.-]+/[\w.-]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex SlugRegex();

    [GeneratedRegex(@"^[^\t]*\t[^\t]*\t(\d{4}-\d\d-\d\dT[\d:.]+Z ?)?", RegexOptions.CultureInvariant)]
    private static partial Regex LogPrefixRegex();
}
