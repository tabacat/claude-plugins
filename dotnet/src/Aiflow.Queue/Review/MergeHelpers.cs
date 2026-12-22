using System.Globalization;
using System.Text;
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

    /// <summary>
    /// <c>pr_diff</c>: the diff of the PR and its files; <c>Local</c> says that it came from git. GitHub gives no diff of a
    /// PR with more than 300 files (HTTP 406): then it is <c>git diff origin/&lt;base&gt;...&lt;head&gt;</c>, the same as
    /// the PR shows. So it was: a PR with the expected outputs of tests ended in "tool failure" and waited for a human.
    /// The same when gh refuses to print a diff with raw terminal escape sequences (a project about terminals keeps
    /// them in its test files): gh then asks for <c>--allow-escape-sequences</c>, which older gh does not know.
    /// <c>Files</c> has every path the PR touches, a renamed file with its old and its new path; a list that cannot be
    /// read is a <see cref="ReviewError"/>. <c>Exact</c> is the diff for <see cref="PatchId"/>: one character for each
    /// byte, so that line ends and bytes that are not UTF-8 count too.
    /// </summary>
    public static (string Diff, List<string> Files, bool Local, string Exact) PrDiff(IReviewRunner r, long pr, string baseBranch,
        string? head)
    {
        var number = pr.ToString(CultureInfo.InvariantCulture);
        static string Exact(ProcessResult p) => p.StdoutBytes is { } bytes ? Encoding.Latin1.GetString(bytes) : p.Stdout;
        ProcessResult? diff = null;
        try
        {
            diff = r.GhRun(["pr", "diff", number]);
        }
        catch (ReviewError e) when (NoGhDiff.Any(mark => e.Message.Contains(mark, StringComparison.OrdinalIgnoreCase)))
        {
            // the diff comes from the working copy below
        }

        if (diff is not null)
        {
            return (diff.Stdout, Listed(diff.Stdout, GhFiles(r, number)), false, Exact(diff));
        }

        var git = ProcessRunner.Which("git") ?? "git";
        r.Run([git, "fetch", "-q", "origin", BranchName.FullRef(baseBranch), $"refs/pull/{number}/head"], r.PlainEnv, check: false, timeout: 300);
        var span = $"origin/{baseBranch}...{(string.IsNullOrEmpty(head) ? "HEAD" : head)}";
        var local = r.Run([git, "diff", span], r.PlainEnv, timeout: 300);
        // without the pairing of renames both paths are in the list; -z gives the names as they are, not quoted
        var names = r.Run([git, "diff", "--name-only", "--no-renames", "-z", span], r.PlainEnv, timeout: 300).Stdout;
        return (local.Stdout, Listed(local.Stdout, [.. names.Split('\0', StringSplitOptions.RemoveEmptyEntries)]), true, Exact(local));
    }

    /// <summary>The changed paths by GitHub: JSON, so a name is never quoted or cut; a renamed file has both names.</summary>
    private static List<string> GhFiles(IReviewRunner r, string number)
    {
        var text = r.GhRun(["api", $"repos/{r.Repo}/pulls/{number}/files", "--paginate",
            "--jq", ".[] | {filename, previous_filename, status}"]).Stdout;
        var files = new List<string>();
        foreach (var line in text.Split('\n').Where(x => x.Trim(Reviewer.Whitespace).Length > 0))
        {
            if (AiflowJson.Parse(line) is not JsonObject f || JsonRead.AsString(f["filename"]) is not { Length: > 0 } name)
            {
                throw NoFiles();
            }

            if (JsonRead.AsString(f["previous_filename"]) is { Length: > 0 } old && JsonRead.AsString(f["status"]) != "copied")
            {
                files.Add(old);
            }

            files.Add(name);
        }

        return files;
    }

    /// <summary>The list, checked: a diff without any path is a list that was not read.</summary>
    private static List<string> Listed(string diff, List<string> files) =>
        files.Count == 0 && diff.Trim().Length > 0 ? throw NoFiles() : [.. files.Distinct(StringComparer.Ordinal)];

    private static ReviewError NoFiles() =>
        new(Lang.L("не удалось прочитать список изменённых файлов PR", "could not read the list of changed files of the PR"));

    /// <summary>Marks of a gh refusal to give the diff: a PR too large for GitHub, or escape sequences in the diff.</summary>
    private static readonly string[] NoGhDiff =
        ["maximum number of files", "too_large", "diff exceeded", "http 406", "escape sequences", "allow-escape-sequences"];

    /// <summary>
    /// <c>patch_id</c>: the fingerprint of a diff that does not depend on line numbers or the base commit, and changes with
    /// everything else, whitespace too (<c>git patch-id --verbatim</c>). Null: it cannot be computed, also with a git that
    /// does not know the exact mode; an approval is not reused then.
    /// </summary>
    public static string? PatchId(IReviewRunner r, string diff)
    {
        var git = ProcessRunner.Which("git");
        if (git is null || diff.Trim().Length == 0)
        {
            return null;
        }

        var proc = r.Run([git, "patch-id", "--verbatim"], r.PlainEnv, check: false, input: diff);
        var parts = proc.Stdout.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        // one id for the whole diff ("<patch id> <commit>"): several would mean that git read it as several patches
        return proc.ExitCode == 0 && parts.Length == 2 ? parts[0] : null;
    }

    /// <summary><c>diff_lines</c>: the line numbers of the new version where GitHub takes inline comments.</summary>
    public static Dictionary<string, HashSet<int>> DiffLines(string diff)
    {
        var result = new Dictionary<string, HashSet<int>>();
        HashSet<int>? cur = null;
        var newLine = 0;
        foreach (var line in TextTools.SplitLines(diff))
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

        if (verdict == "changes" && !comments.Any(c => JsonRead.AsString(c["severity"]) == "blocking")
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
        var st = AiflowJson.Read(path) as JsonObject ?? [];
        var n = JsonRead.AsString(st["status"]) == status && JsonRead.AsString(st["key"]) == key ? (int)(JsonRead.Int(st["n"]) ?? 0) + 1 : 1;
        AiflowJson.Write(path, new JsonObject { ["status"] = status, ["key"] = key, ["n"] = n });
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

    /// <summary>
    /// Turns the GitHub auto-merge of the PR off. True: it is off (also when it was not on); after a failed call the PR
    /// itself decides, and no answer is false.
    /// </summary>
    public static bool AutoMergeOff(IReviewRunner r, long pr)
    {
        var number = pr.ToString(CultureInfo.InvariantCulture);
        if (r.GhRun(["pr", "merge", number, "--disable-auto"], check: false).ExitCode == 0)
        {
            return true;
        }

        var view = r.GhRun(["pr", "view", number, "--json", "autoMergeRequest"], check: false);
        return view.ExitCode == 0 && AiflowJson.TryParse(view.Stdout, out var data) && data is JsonObject o
            && o.ContainsKey("autoMergeRequest") && o["autoMergeRequest"] is null;
    }

    /// <summary><c>pr_conflicting</c>: the PR conflicts with the base branch (mergeable: CONFLICTING); UNKNOWN is not a conflict.</summary>
    public static bool PrConflicting(IReviewRunner r, long pr) => Conflicting(r, pr.ToString(CultureInfo.InvariantCulture));

    private static bool Conflicting(IReviewRunner r, string number) =>
        (r.GhJson("pr", "view", number, "--json", "mergeable") as JsonObject)?["mergeable"] is JsonValue v
        && JsonRead.AsString(v) == "CONFLICTING";

    [GeneratedRegex(@"^@@ -[0-9]+(?:,[0-9]+)? \+([0-9]+)(?:,[0-9]+)? @@", RegexOptions.CultureInvariant)]
    private static partial Regex HunkHeader();
}
