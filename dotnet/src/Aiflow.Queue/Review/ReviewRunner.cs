using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Tools;

namespace Aiflow.Queue.Review;

/// <summary>An error of the review that ends it with its message (<c>RuntimeError</c> of <c>review.py</c>).</summary>
public class ReviewError(string message) : Exception(message);

/// <summary>
/// How the review runs gh, opencode and git (<c>Runner</c> of <c>review.py</c>). The tests give a fake.
/// </summary>
public interface IReviewRunner
{
    /// <summary>The gh program.</summary>
    string Gh { get; }

    /// <summary>The opencode program.</summary>
    string Opencode { get; }

    /// <summary>The folder every program runs in: the top of the working copy.</summary>
    string Cwd { get; }

    /// <summary>The environment of gh: the bot token, or the user's own authorization.</summary>
    IReadOnlyDictionary<string, string> GhEnv { get; }

    /// <summary>The environment without any GitHub token (opencode, git).</summary>
    IReadOnlyDictionary<string, string> PlainEnv { get; }

    /// <summary>The flags of the own opencode 2 server (<see cref="Core.Opencode.Private"/>); asked on first use.</summary>
    IReadOnlyList<string> Private { get; }

    /// <summary>owner/name of the repository (<see cref="GH.GhRepo"/>); asked on first use.</summary>
    string Repo { get; }

    /// <summary>
    /// <c>run</c>: runs <paramref name="cmd"/> in <see cref="Cwd"/>; past the time limit the whole process tree is
    /// killed (<see cref="RunTimeoutException"/>). With <paramref name="check"/> a failure is a <see cref="ReviewError"/>.
    /// </summary>
    ProcessResult Run(IReadOnlyList<string> cmd, IReadOnlyDictionary<string, string>? env, bool check = true,
        double timeout = 180, string? input = null);

    /// <summary><c>gh_run</c>: gh with <see cref="GhEnv"/> and the retry of reads on a network error.</summary>
    ProcessResult GhRun(IReadOnlyList<string> args, bool check = true, double timeout = 180);

    /// <summary><c>gh_json</c>: the JSON answer of gh; null for an empty answer.</summary>
    JsonNode? GhJson(params string[] args);
}

/// <summary>The real <see cref="IReviewRunner"/>.</summary>
public sealed class ReviewRunner : IReviewRunner
{
    private static readonly string[] Tokens = ["GH_TOKEN", "GITHUB_TOKEN", "REVIEW_BOT_TOKEN"];

    private readonly Func<IReadOnlyList<string>, string?, double, IReadOnlyDictionary<string, string>?, string?, ProcessResult> _runTree;
    private readonly Action<TimeSpan>? _sleep;
    private IReadOnlyList<string>? _private;
    private string? _repo;

    /// <param name="token">null: gh works with the user's own authorization (<c>review_identity: self</c>).</param>
    /// <param name="runTree">Replaces <see cref="ProcessRunner.RunTree"/>.</param>
    /// <param name="sleep">Replaces the pause between gh retries.</param>
    public ReviewRunner(string gh, string opencode, string? token, string cwd,
        Func<IReadOnlyList<string>, string?, double, IReadOnlyDictionary<string, string>?, string?, ProcessResult>? runTree = null,
        Action<TimeSpan>? sleep = null)
    {
        Gh = gh;
        Opencode = opencode;
        Cwd = cwd;
        _runTree = runTree ?? ((cmd, dir, seconds, env, input) => ProcessRunner.RunTree(cmd, dir, seconds, env, input));
        _sleep = sleep;
        var current = GhAccount.CurrentEnvironment();
        var plain = new Dictionary<string, string>(current, current.Comparer);
        foreach (var key in Tokens)
        {
            plain.Remove(key);
        }

        Dictionary<string, string> ghEnv;
        if (!string.IsNullOrEmpty(token))
        {
            ghEnv = new Dictionary<string, string>(plain, plain.Comparer) { ["GH_TOKEN"] = token };
        }
        else
        {
            ghEnv = new Dictionary<string, string>(current, current.Comparer);
            ghEnv.Remove("REVIEW_BOT_TOKEN");
        }

        GhEnv = ghEnv;
        PlainEnv = plain;
    }

    public string Gh { get; }

    public string Opencode { get; }

    public string Cwd { get; }

    public IReadOnlyDictionary<string, string> GhEnv { get; }

    public IReadOnlyDictionary<string, string> PlainEnv { get; }

    public IReadOnlyList<string> Private => _private ??= Core.Opencode.Private(Opencode);

    public string Repo => _repo is { Length: > 0 } repo ? repo : _repo = GH.GhRepo(Cwd, GhEnv);

    public ProcessResult Run(IReadOnlyList<string> cmd, IReadOnlyDictionary<string, string>? env, bool check = true,
        double timeout = 180, string? input = null)
    {
        // run_tree: on a timeout the whole tree is killed. On Windows opencode starts through opencode.CMD, and without
        // that a hung reviewer outlived its time limit while the review waited for it forever.
        var p = _runTree(cmd, Cwd, timeout, env, input);
        if (check && p.ExitCode != 0)
        {
            var head = string.Join(' ', cmd.Skip(1).Take(2));
            throw new ReviewError($"{Path.GetFileNameWithoutExtension(cmd[0])} {head}: {Head(Or(p.Stderr, p.Stdout).Trim(), 500)}");
        }

        return p;
    }

    public ProcessResult GhRun(IReadOnlyList<string> args, bool check = true, double timeout = 180)
    {
        var p = GhRetry.WithRetry(() => Run([Gh, .. args], GhEnv, check: false, timeout), args, _sleep);
        if (check && p.ExitCode != 0)
        {
            throw new ReviewError($"gh {string.Join(' ', args.Take(2))}: {Head(Or(p.Stderr, p.Stdout).Trim(), 500)}");
        }

        return p;
    }

    public JsonNode? GhJson(params string[] args)
    {
        var stdout = GhRun(args).Stdout;
        return AiflowJson.Parse(stdout.Length > 0 ? stdout : "null");
    }

    internal static string Head(string s, int n) => s.Length <= n ? s : s[..n];

    private static string Or(string a, string b) => a.Length > 0 ? a : b;
}
