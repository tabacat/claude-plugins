using System.Text.Json.Nodes;
using Aiflow.Queue.Review;

namespace Aiflow.Queue.Tests.Review;

/// <summary>
/// Answers the gh calls of <c>aiflow review</c> by their arguments and records the merges and the publications.
/// <see cref="Before"/> answers a call first (the spies of the tests).
/// </summary>
internal sealed class FakeReviewRunner(string cwd) : IReviewRunner
{
    /// <summary>The diff of the PR until a test changes <see cref="DiffText"/>.</summary>
    public const string Diff = "diff --git a/src/a.py b/src/a.py\n--- a/src/a.py\n+++ b/src/a.py\n@@ -1,2 +1,3 @@\n keep\n-old\n+new\n+more\n";

    private readonly Lock _lock = new();

    public string Gh => "gh";

    public string Opencode => "opencode";

    public string Cwd => cwd;

    public IReadOnlyDictionary<string, string> GhEnv { get; } = new Dictionary<string, string>();

    public IReadOnlyDictionary<string, string> PlainEnv { get; } = new Dictionary<string, string>();

    public IReadOnlyList<string> Private { get; } = [];

    public string Repo => "o/r";

    public JsonObject Pr { get; } = (JsonObject)AiflowJson.Parse(
        """{"state": "OPEN", "title": "t", "body": "", "comments": [], "headRefOid": "sha1", "author": {"login": "me"}}""")!;

    /// <summary>
    /// The reviews of the PR, through the projection of the jq. One without <c>user</c> is of the review account; one with
    /// <c>user: {login}</c> is another account's.
    /// </summary>
    public List<JsonObject> Reviews { get; set; } = [];

    /// <summary>The review comments of the PR as REST gives them (<c>user: {login}</c>), through the projection of the jq.</summary>
    public List<JsonObject> ReviewComments { get; set; } = [];

    /// <summary>The threads GitHub knows: the first comment and whether the thread is resolved. The round resolves them too.</summary>
    public SortedDictionary<long, bool> ThreadStates { get; } = [];

    /// <summary>The replies posted into threads: the comment and the text.</summary>
    public List<(string Comment, string Text)> Replies { get; } = [];

    public string DiffText { get; set; } = Diff;

    public List<string> Files { get; set; } = ["src/a.py"];

    /// <summary>The answers of <c>gh pr checks --json</c> in turn; the last one stays.</summary>
    public List<JsonArray> Checks { get; set; } = [Bucket("pass")];

    /// <summary>The answer of <c>gh pr view --json mergeable</c>.</summary>
    public string Mergeable { get; set; } = "MERGEABLE";

    public int Behind { get; set; }

    public List<List<string>> Merges { get; } = [];

    public List<JsonObject> Published { get; } = [];

    /// <summary>The comments on a whole file (<c>subject_type: file</c>).</summary>
    public List<JsonObject> FileComments { get; } = [];

    public bool FileCommentOk { get; set; } = true;

    public List<string> Labels { get; } = [];

    /// <summary>The answer of <c>gh api .../actions/runs/N/jobs</c> (after <c>--jq</c>).</summary>
    public string Jobs { get; set; } = "[]";

    /// <summary>The builds of <c>gh run rerun N --failed</c>.</summary>
    public List<string> Reruns { get; } = [];

    /// <summary>
    /// Every gh call, without "gh", and every other command, whole. A file argument (the <c>--input</c> and
    /// <c>--body-file</c> of the round) is "&lt;file&gt;", and its text is in <see cref="Bodies"/>.
    /// </summary>
    public List<List<string>> Calls { get; } = [];

    /// <summary>The texts of the file arguments of <see cref="Calls"/>, with LF line ends.</summary>
    public List<string> Bodies { get; } = [];

    /// <summary>Answers a gh call before the fake (null: the fake answers); the arguments are without "gh".</summary>
    public Func<List<string>, ProcessResult?>? Before { get; set; }

    /// <summary>One check "build" in the bucket.</summary>
    public static JsonArray Bucket(string bucket) => [new JsonObject { ["name"] = "build", ["bucket"] = bucket, ["link"] = string.Empty }];

    public static ProcessResult Out(string stdout = "", int rc = 0, string stderr = "") => new(["gh"], rc, stdout, stderr);

    public ProcessResult Run(IReadOnlyList<string> cmd, IReadOnlyDictionary<string, string>? env, bool check = true,
        double timeout = 180, string? input = null)
    {
        if (cmd.Count > 0 && cmd[0] == Gh)
        {
            return GhRun(cmd.Skip(1).ToList(), check, timeout);
        }

        lock (_lock)
        {
            Calls.Add([.. cmd]);
        }

        return Out();
    }

    public ProcessResult GhRun(IReadOnlyList<string> args, bool check = true, double timeout = 180)
    {
        var a = args.ToList();
        lock (_lock)
        {
            Calls.Add([.. a.Select(Logged)]);
        }

        if (Before?.Invoke(a) is { } early)
        {
            return early;
        }

        lock (_lock)
        {
            return Answer(a);
        }
    }

    public JsonNode? GhJson(params string[] args)
    {
        var stdout = GhRun(args).Stdout;
        return AiflowJson.Parse(stdout.Length > 0 ? stdout : "null");
    }

    private ProcessResult Answer(List<string> a)
    {
        if (a.Take(2).SequenceEqual(["api", "user"]))
        {
            return Out("me\n");
        }

        if (a.Take(2).SequenceEqual(["pr", "view"]))
        {
            var fields = a[a.IndexOf("--json") + 1];
            return fields == "mergeable" ? Out($$"""{"mergeable": "{{Mergeable}}"}""") : Out(AiflowJson.Line(Pr));
        }

        if (a.Take(2).SequenceEqual(["pr", "diff"]))
        {
            return Out(DiffText);
        }

        if (a.Take(2).SequenceEqual(["pr", "checks"]))
        {
            if (a.Contains("--watch"))
            {
                return Out();
            }

            JsonArray cur;
            if (Checks.Count == 1)
            {
                cur = Checks[0];
            }
            else
            {
                cur = Checks[0];
                Checks.RemoveAt(0);
            }

            return cur.Count > 0 ? Out(AiflowJson.Line(cur)) : Out(string.Empty, 1, "no checks reported on the 'ai/a' branch");
        }

        if (a.Take(2).SequenceEqual(["pr", "merge"]))
        {
            Merges.Add(a.Skip(2).ToList());
            return Out();
        }

        if (a.Take(2).SequenceEqual(["pr", "edit"]))
        {
            Labels.Add(a[^1]);
            return Out();
        }

        if (a[0] == "label")
        {
            return Out();
        }

        if (a.Take(2).SequenceEqual(["run", "rerun"]))
        {
            Reruns.Add(a[2]);
            return Out();
        }

        if (a.Take(2).SequenceEqual(["run", "view"]))
        {
            return Out("FAIL test_login\n");
        }

        var path = a.FirstOrDefault(x => x.StartsWith("repos/", StringComparison.Ordinal)) ?? string.Empty;
        if (path.EndsWith("/jobs", StringComparison.Ordinal))
        {
            return Out(Jobs);
        }

        if (path.EndsWith("/pulls/1/files", StringComparison.Ordinal))
        {
            return Out(string.Join("\n", Files.Select(f => AiflowJson.Line(new JsonObject { ["filename"] = f, ["status"] = "modified" }))));
        }

        if (path.Contains("/compare/", StringComparison.Ordinal))
        {
            return Out($"{Behind}\n");
        }

        if (path.EndsWith("/pulls/1/comments", StringComparison.Ordinal) && a.Contains("--method"))
        {
            if (!FileCommentOk)
            {
                return Out(string.Empty, 1, "HTTP 422: path could not be resolved");
            }

            FileComments.Add(ReadInput(a));
            return Out(AiflowJson.Line(new JsonObject { ["id"] = 900 + FileComments.Count }));
        }

        if (path.EndsWith("/pulls/1/comments", StringComparison.Ordinal))
        {
            return Out(string.Join("\n", ReviewComments.Select(x => AiflowJson.Line(Project(x, Jq(a))))));
        }

        if (path.EndsWith("/reviews", StringComparison.Ordinal) && !a.Contains("--method"))
        {
            return Out(string.Join("\n", Reviews.Select(x =>
            {
                var review = (JsonObject)x.DeepClone();
                review["user"] ??= new JsonObject { ["login"] = "me" };
                return AiflowJson.Line(Project(review, Jq(a)));
            })));
        }

        if (path.EndsWith("/reviews", StringComparison.Ordinal))
        {
            Published.Add(ReadInput(a));
            return Out("""{"id": 1}""");
        }

        if (a[0] == "api" && a[1] == "graphql")
        {
            if (a.FirstOrDefault(x => x.StartsWith("id=T", StringComparison.Ordinal)) is { } thread)
            {
                ThreadStates[long.Parse(thread["id=T".Length..], System.Globalization.CultureInfo.InvariantCulture)] = true;
                return Out("{}");
            }

            var nodes = ThreadStates.Select(t => (JsonNode)new JsonObject
            {
                ["id"] = $"T{t.Key}",
                ["isResolved"] = t.Value,
                ["comments"] = new JsonObject { ["nodes"] = new JsonArray(new JsonObject { ["databaseId"] = t.Key }) },
            });
            var answer = (JsonObject)AiflowJson.Parse("""{"data": {"repository": {"pullRequest": {"reviewThreads": {}}}}}""")!;
            answer["data"]!["repository"]!["pullRequest"]!["reviewThreads"]!["nodes"] = new JsonArray([.. nodes]);
            return Out(AiflowJson.Line(answer));
        }

        if (path.EndsWith("/replies", StringComparison.Ordinal))
        {
            Replies.Add((path.Split('/')[^2], File.ReadAllText(a[^1]["body=@".Length..]).Replace("\r\n", "\n", StringComparison.Ordinal)));
            return Out("{}");
        }

        if (a[0] == "api")
        {
            return Out();
        }

        throw new InvalidOperationException("unexpected gh call: " + string.Join(' ', a));
    }

    private string Logged(string arg)
    {
        if (!Path.IsPathFullyQualified(arg) || !File.Exists(arg))
        {
            return arg;
        }

        Bodies.Add(File.ReadAllText(arg).Replace("\r\n", "\n", StringComparison.Ordinal));
        return "<file>";
    }

    private static string Jq(List<string> a) => a.IndexOf("--jq") is var i and >= 0 ? a[i + 1] : string.Empty;

    /// <summary>
    /// The object projection at the end of a jq filter (<c>{id, body, user: .user.login}</c>) applied to a REST object:
    /// a field the filter does not name is not in the answer, as with gh.
    /// </summary>
    private static JsonObject Project(JsonObject src, string jq)
    {
        var from = jq.LastIndexOf('{');
        var to = jq.LastIndexOf('}');
        if (from < 0 || to < from)
        {
            return (JsonObject)src.DeepClone();
        }

        var output = new JsonObject();
        foreach (var part in jq[(from + 1)..to].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var colon = part.IndexOf(':', StringComparison.Ordinal);
            var name = colon < 0 ? part : part[..colon].Trim();
            JsonNode? value = src;
            foreach (var key in (colon < 0 ? part : part[(colon + 1)..].Trim().TrimStart('.')).Split('.'))
            {
                value = (value as JsonObject)?[key];
            }

            output[name] = value?.DeepClone();
        }

        return output;
    }

    private static JsonObject ReadInput(List<string> a) => (JsonObject)AiflowJson.Parse(File.ReadAllText(a[a.IndexOf("--input") + 1]))!;
}
