using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Core;

namespace Aiflow.Queue.Review;

/// <summary>
/// The merge helpers and the small functions of the review round (<c>review.py</c>): <c>try_merge</c>,
/// <c>behind_base</c>, <c>patch_id</c>, <c>diff_lines</c>, <c>final_verdict</c> and the streak of equal outcomes.
/// </summary>
public static partial class MergeHelpers
{
    /// <summary><c>try_merge</c>: merges the PR. <paramref name="head"/> is the checked commit: GitHub refuses the merge if the branch has another.</summary>
    public static string TryMerge(IReviewRunner r, long pr, string? head = null)
    {
        var number = pr.ToString(CultureInfo.InvariantCulture);
        string[] pin = string.IsNullOrEmpty(head) ? [] : ["--match-head-commit", head];
        if (Conflicting(r, number))
        {
            return "conflict";
        }

        if (r.GhRun(["pr", "merge", number, "--auto", "--squash", .. pin], check: false).ExitCode == 0)
        {
            return "auto_merge_enabled";
        }

        var direct = r.GhRun(["pr", "merge", number, "--squash", .. pin], check: false);
        if (direct.ExitCode == 0)
        {
            return "merged";
        }

        if (Conflicting(r, number))
        {
            return "conflict";
        }

        throw new ReviewError(Lang.L("не удалось смержить: ", "could not merge: ") + ReviewRunner.Head(direct.Stderr.Trim(), 300));
    }

    /// <summary>
    /// <c>behind_base</c>: how many commits the PR branch is behind the base. Behind: CI and the review saw not what comes
    /// after the merge: the rebase first.
    /// </summary>
    public static int BehindBase(IReviewRunner r, string baseBranch, string head)
    {
        var text = r.GhRun(["api", $"repos/{r.Repo}/compare/{baseBranch}...{head}", "--jq", ".behind_by"]).Stdout.Trim();
        return text.Length == 0 ? 0 : int.Parse(text, CultureInfo.InvariantCulture);
    }

    /// <summary><c>patch_id</c>: the fingerprint of a diff that does not depend on line numbers or the base commit (<c>git patch-id --stable</c>).</summary>
    public static string? PatchId(IReviewRunner r, string diff)
    {
        var git = ProcessRunner.Which("git");
        if (git is null || diff.Trim().Length == 0)
        {
            return null;
        }

        var proc = r.Run([git, "patch-id", "--stable"], r.PlainEnv, check: false, input: diff);
        var parts = proc.Stdout.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return proc.ExitCode == 0 && parts.Length > 0 ? parts[0] : null;
    }

    /// <summary><c>diff_lines</c>: the line numbers of the new version where GitHub takes inline comments.</summary>
    public static Dictionary<string, HashSet<int>> DiffLines(string diff)
    {
        var result = new Dictionary<string, HashSet<int>>();
        HashSet<int>? cur = null;
        var newLine = 0;
        foreach (var line in Py.SplitLines(diff))
        {
            if (line.StartsWith("+++ ", StringComparison.Ordinal))
            {
                var path = line[4..].Trim();
                if (path == "/dev/null")
                {
                    cur = null;
                }
                else
                {
                    var name = path.StartsWith("b/", StringComparison.Ordinal) ? path[2..] : path;
                    if (!result.TryGetValue(name, out cur))
                    {
                        cur = result[name] = [];
                    }
                }
            }
            else if (line.StartsWith("@@", StringComparison.Ordinal))
            {
                var m = HunkHeader().Match(line);
                newLine = m.Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
            }
            else if (cur is null || line.StartsWith("--- ", StringComparison.Ordinal)
                || line.StartsWith("diff --git", StringComparison.Ordinal) || line.StartsWith("index ", StringComparison.Ordinal))
            {
                continue;
            }
            else if (line.StartsWith('+') || line.StartsWith(' '))
            {
                cur.Add(newLine);
                newLine++;
            }
        }

        return result;
    }

    /// <summary>
    /// <c>final_verdict</c>: the outcome of the round. Open threads always block. Nits alone block only the first
    /// <paramref name="nitRounds"/> rounds (and never the last): after that they stay in the PR as optional.
    /// </summary>
    public static string FinalVerdict(string verdict, IReadOnlyList<JsonObject> comments, IReadOnlyList<JsonObject> stillOpen,
        int round, int maxRounds, int nitRounds)
    {
        if (stillOpen.Count > 0)
        {
            return "changes";
        }

        if (verdict == "changes" && !comments.Any(c => Py.AsString(c["severity"]) == "blocking")
            && round > Math.Min(Math.Max(0, nitRounds), maxRounds - 1))
        {
            return "approve";
        }

        return verdict;
    }

    /// <summary>
    /// <c>bump_streak</c>: how many times in a row the round ends with the same outcome (ci_failed; human_input for the
    /// same comment). The code keeps the count: such outcomes spend no review round and are not limited otherwise.
    /// </summary>
    public static int BumpStreak(string root, string tid, string status, string key = "")
    {
        var path = StreakPath(root, tid);
        var st = PyJson.Read(path) as JsonObject ?? [];
        var n = Py.AsString(st["status"]) == status && Py.AsString(st["key"]) == key ? (int)(Py.Int(st["n"]) ?? 0) + 1 : 1;
        PyJson.Write(path, new JsonObject { ["status"] = status, ["key"] = key, ["n"] = n });
        return n;
    }

    /// <summary><c>clear_streak</c>.</summary>
    public static void ClearStreak(string root, string tid)
    {
        try
        {
            File.Delete(StreakPath(root, tid));
        }
        catch (DirectoryNotFoundException)
        {
            // nothing to delete
        }
    }

    private static string StreakPath(string root, string tid) => Path.Combine(Store.StateDir(root), tid, "review_state.json");

    /// <summary><c>pr_conflicting</c>: the PR conflicts with the base branch (mergeable: CONFLICTING); UNKNOWN is not a conflict.</summary>
    public static bool PrConflicting(IReviewRunner r, long pr) => Conflicting(r, pr.ToString(CultureInfo.InvariantCulture));

    private static bool Conflicting(IReviewRunner r, string number) =>
        (r.GhJson("pr", "view", number, "--json", "mergeable") as JsonObject)?["mergeable"] is JsonValue v
        && Py.AsString(v) == "CONFLICTING";

    [GeneratedRegex(@"^@@ -[0-9]+(?:,[0-9]+)? \+([0-9]+)(?:,[0-9]+)? @@", RegexOptions.CultureInvariant)]
    private static partial Regex HunkHeader();
}
