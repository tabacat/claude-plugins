using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Core;

namespace Aiflow.Queue.Review;

/// <summary>The verdict of the reviewer on one open thread; <paramref name="CommentId"/> is its first comment.</summary>
public sealed record ThreadAnswer(long CommentId, string Thread, bool Accepted, string Text);

/// <summary>
/// The reviews and the code threads of a PR: the rounds of the bot, the review comments, the state of the threads, the
/// open threads of earlier rounds and the verdicts the reviewer gives on them.
/// </summary>
public static partial class Threads
{
    /// <summary>The GraphQL query for the review threads of a PR, a page of 100.</summary>
    public const string ThreadsQuery = "\n"
        + "query($owner: String!, $name: String!, $number: Int!, $after: String) {\n"
        + "  repository(owner: $owner, name: $name) {\n"
        + "    pullRequest(number: $number) {\n"
        + "      reviewThreads(first: 100, after: $after) {\n"
        + "        pageInfo { hasNextPage endCursor }\n"
        + "        nodes { id isResolved comments(first: 1) { nodes { databaseId author { login } } } }\n"
        + "      }\n"
        + "    }\n"
        + "  }\n"
        + "}";

    /// <summary>The GraphQL mutation that resolves a review thread.</summary>
    public const string ResolveMutation = "mutation($id: ID!) { resolveReviewThread(input: {threadId: $id}) { thread { id } } }";

    /// <summary>A finding of the reviewer starts with its severity in bold.</summary>
    [GeneratedRegex(@"^\*\*(blocking|nit|блокирующее|необязательное)\*\*", RegexOptions.CultureInvariant)]
    public static partial Regex SeverityTag();

    /// <summary>The verdict prefix at the start of the reviewer's thread text, in English or in Russian.</summary>
    [GeneratedRegex(@"^\s*(not accepted|accepted|не принято|принято)\s*:\s*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VerdictPrefix();

    /// <summary>Every review of the PR, of all accounts.</summary>
    public static List<JsonObject> Reviews(IReviewRunner r, long pr)
    {
        var output = r.GhRun(["api", $"repos/{r.Repo}/pulls/{N(pr)}/reviews", "--paginate",
            "--jq", ".[] | {id, state, body, submitted_at, commit_id, user: .user.login, author_association, html_url}"]).Stdout;
        return JsonLines(output);
    }

    /// <summary>The review rounds of <paramref name="login"/> (with <see cref="ReviewTexts.ReviewMarker"/>).</summary>
    public static List<JsonObject> BotReviews(IEnumerable<JsonObject> reviews, string login) =>
        [.. reviews.Where(i => Comments.Login(i) == login && Text(i["body"]).Contains(ReviewTexts.ReviewMarker, StringComparison.Ordinal))];

    /// <summary>
    /// The reviews of outside accounts (<see cref="Comments.Foreign"/> of kind <c>review</c>): login and link, never the
    /// text. The reviews of <paramref name="login"/> and of trusted accounts are left out.
    /// </summary>
    public static List<JsonObject> ForeignReviews(IEnumerable<JsonObject> reviews, string login) =>
        [.. reviews.Select(x => Comments.Foreign(x, "review", login)).OfType<JsonObject>()];

    /// <summary>Every review comment of the PR.</summary>
    public static List<JsonObject> ReviewComments(IReviewRunner r, long pr)
    {
        var output = r.GhRun(["api", $"repos/{r.Repo}/pulls/{N(pr)}/comments", "--paginate",
            "--jq", ".[] | {id, in_reply_to_id, pull_request_review_id, path, line, original_line, start_line, original_start_line, side, subject_type, diff_hunk, body, created_at, user: .user.login, avatar_url: .user.avatar_url, author_association, html_url}"]).Stdout;
        return JsonLines(output);
    }

    /// <summary>The review comments of trusted authors: only they reach the reviewer (<see cref="Comments.IsTrustedAuthor"/>).</summary>
    public static List<JsonObject> Trusted(IEnumerable<JsonObject> threads, string? login) =>
        [.. threads.Where(c => Comments.IsTrustedAuthor(c, login))];

    /// <summary>
    /// The state of the review threads: {the id of the first comment of a thread: (the thread node id, resolved)}.
    /// </summary>
    public static Dictionary<long, (string Thread, bool Resolved)> ReviewThreads(IReviewRunner r, long pr)
    {
        var slash = r.Repo.IndexOf('/', StringComparison.Ordinal);
        var (owner, name) = slash < 0 ? (r.Repo, string.Empty) : (r.Repo[..slash], r.Repo[(slash + 1)..]);
        var output = new Dictionary<long, (string, bool)>();
        string? after = null;
        for (var page = 0; page < 20; page++)
        {
            List<string> args = ["api", "graphql", "-f", $"query={ThreadsQuery}", "-F", $"owner={owner}", "-F", $"name={name}",
                "-F", $"number={N(pr)}"];
            if (!string.IsNullOrEmpty(after))
            {
                args.AddRange(["-F", $"after={after}"]);
            }

            var stdout = r.GhRun(args).Stdout;
            var data = AiflowJson.Parse(stdout.Length > 0 ? stdout : "{}") as JsonObject ?? [];
            var rt = Obj(Obj(Obj(Obj(data["data"])["repository"])["pullRequest"])["reviewThreads"]);
            foreach (var n in (JsonRead.Or(rt["nodes"], null) as JsonArray ?? []).OfType<JsonObject>())
            {
                var nodes = JsonRead.Or(Obj(n["comments"])["nodes"], null) as JsonArray;
                var first = nodes is { Count: > 0 } ? Obj(nodes[0]) : [];
                if (JsonRead.Truthy(first["databaseId"]) && JsonRead.Int(first["databaseId"]) is { } id)
                {
                    output[id] = (JsonRead.Str(n["id"]), JsonRead.Truthy(n["isResolved"]));
                }
            }

            var info = Obj(rt["pageInfo"]);
            if (!JsonRead.Truthy(info["hasNextPage"]))
            {
                break;
            }

            after = JsonRead.Truthy(info["endCursor"]) ? JsonRead.Str(info["endCursor"]) : null;
        }

        return output;
    }

    /// <summary>The unresolved threads of the reviewer's findings from earlier rounds, with their replies.</summary>
    public static List<JsonObject> OpenThreads(IReadOnlyList<JsonObject> threads, IReadOnlyDictionary<long, (string Thread, bool Resolved)> states,
        string login)
    {
        var result = new List<JsonObject>();
        foreach (var c in threads)
        {
            if (JsonRead.Truthy(c["in_reply_to_id"]) || JsonRead.AsString(c["user"]) != login || !SeverityTag().IsMatch(Text(c["body"])))
            {
                continue;
            }

            if (JsonRead.Int(c["id"]) is not { } id || !states.TryGetValue(id, out var st) || st.Resolved)
            {
                continue;
            }

            // a reply of an outside account does not answer the thread: the reviewer never sees it
            var replies = threads.Where(x => JsonRead.Int(x["in_reply_to_id"]) == id && x["in_reply_to_id"] is JsonValue
                && Comments.IsTrustedAuthor(x, login));
            result.Add(new JsonObject
            {
                ["comment_id"] = c["id"]?.DeepClone(),
                ["thread"] = st.Thread,
                ["path"] = c["path"]?.DeepClone(),
                ["line"] = c["line"]?.DeepClone(),
                ["body"] = ReviewTexts.StripMarkers(Text(c["body"])),
                ["replies"] = new JsonArray([.. replies.Select(x =>
                    (JsonNode)$"{JsonRead.Str(x["user"])}: {ReviewTexts.StripMarkers(Text(x["body"]))}")]),
            });
        }

        return result;
    }

    /// <summary>The open threads for the reviewer's brief.</summary>
    public static string FormatOpenThreads(IReadOnlyList<JsonObject> items)
    {
        if (items.Count == 0)
        {
            return string.Empty;
        }

        var parts = new List<string>
        {
            "# Open threads from earlier rounds", string.Empty,
            "For each thread, return a verdict in the field threads (comment_id is the number in square brackets).", string.Empty,
        };
        foreach (var t in items)
        {
            parts.Add($"[{JsonRead.Str(t["comment_id"])}] `{ReviewTexts.Place(t["path"], t["line"])}` {JsonRead.Str(t["body"])}");
            var replies = (t["replies"] as JsonArray ?? []).Select(x => $"  ↳ {JsonRead.Str(x)}").ToList();
            parts.AddRange(replies.Count > 0 ? replies : ["  ↳ (no reply from the worker)"]);
            parts.Add(string.Empty);
        }

        return string.Join("\n", parts);
    }

    /// <summary>
    /// The verdicts for the open threads, nothing is posted: what <see cref="PostAnswers"/> posts, and the threads that
    /// stay open: they block the approval. A thread of <paramref name="untouched"/> has a comment of a person that the
    /// reviewer did not see: it gets no verdict and stays open.
    /// </summary>
    public static (List<ThreadAnswer> Answers, List<JsonObject> StillOpen) JudgeThreads(IReadOnlyList<JsonObject> items,
        IReadOnlyList<JsonObject> verdicts, IReadOnlySet<long>? untouched = null)
    {
        var byId = new Dictionary<long, JsonObject>();
        foreach (var v in verdicts)
        {
            byId[(long)JsonRead.Int(v["comment_id"])!] = v;
        }

        var answers = new List<ThreadAnswer>();
        var stillOpen = new List<JsonObject>();
        foreach (var t in items)
        {
            var cid = JsonRead.Int(t["comment_id"]) ?? throw new ReviewError("invalid comment_id: " + JsonRead.Str(t["comment_id"]));
            if (untouched?.Contains(cid) == true)
            {
                stillOpen.Add(With(t, "reason", Lang.L("человек написал в треде во время ревью: ответьте ему",
                    "a person wrote in the thread during the review: answer it")));
                continue;
            }

            if (!byId.TryGetValue(cid, out var v))
            {
                stillOpen.Add(With(t, "reason", Lang.L("ревьюер не дал вердикт по треду", "the reviewer gave no verdict on the thread")));
                continue;
            }

            var accepted = JsonRead.Truthy(v["accepted"]);
            // the reviewer may write the prefix itself: aiflow adds its own, so one prefix is posted
            var text = VerdictPrefix().Replace(JsonRead.Str(v["text"]), string.Empty, 1);
            if (text.Length == 0)
            {
                text = accepted ? "fixed" : "the finding stands";
            }

            answers.Add(new ThreadAnswer(cid, JsonRead.Str(t["thread"]), accepted, text));
            if (!accepted)
            {
                stillOpen.Add(With(t, "reason", text));
            }
        }

        return (answers, stillOpen);
    }

    /// <summary>
    /// Replies in each judged thread: "Accepted: …" and resolves it, or "Not accepted: …" and leaves it open. The reply
    /// has <see cref="ReviewTexts.ReviewMarker"/>: it is neither a request of a person nor an answer to one.
    /// </summary>
    public static void PostAnswers(IReviewRunner r, long pr, IReadOnlyList<ThreadAnswer> answers, string tmp)
    {
        foreach (var a in answers)
        {
            var p = Path.Combine(tmp, $"reply-{N(a.CommentId)}.md");
            File.WriteAllText(p, AiflowJson.TextMode(ReviewTexts.ReviewMarker + "\n" + (a.Accepted ? "Accepted: " : "Not accepted: ") + a.Text),
                new UTF8Encoding(false));
            r.GhRun(["api", "--method", "POST", $"repos/{r.Repo}/pulls/{N(pr)}/comments/{N(a.CommentId)}/replies", "-F", $"body=@{p}"],
                check: false);
            if (a.Accepted)
            {
                r.GhRun(["api", "graphql", "-f", $"query={ResolveMutation}", "-F", $"id={a.Thread}"], check: false);
            }
        }
    }

    /// <summary>The reviewer's verdicts on the open threads: comment_id, accepted, text.</summary>
    public static List<JsonObject> ThreadVerdicts(JsonObject data)
    {
        var output = new List<JsonObject>();
        foreach (var item in JsonRead.Or(data["threads"], null) as JsonArray ?? [])
        {
            if (item is not JsonObject v || JsonRead.Int(v["comment_id"]) is not { } cid)
            {
                continue;
            }

            output.Add(new JsonObject
            {
                ["comment_id"] = cid,
                ["accepted"] = v["accepted"] is JsonValue a && a.GetValueKind() == JsonValueKind.True,
                ["text"] = Text(v["text"]).Trim(Reviewer.Whitespace),
            });
        }

        return output;
    }

    internal static string N(long n) => n.ToString(CultureInfo.InvariantCulture);

    /// <summary>A copy of <paramref name="item"/> with the key set to the value.</summary>
    internal static JsonObject With(JsonObject item, string key, JsonNode? value)
    {
        var copy = (JsonObject)item.DeepClone();
        copy[key] = value;
        return copy;
    }

    private static List<JsonObject> JsonLines(string output) =>
        [.. TextTools.SplitLines(output).Where(x => x.Trim(Reviewer.Whitespace).Length > 0).Select(x => AiflowJson.Parse(x) as JsonObject ?? [])];

    private static JsonObject Obj(JsonNode? node) => JsonRead.Or(node, null) as JsonObject ?? [];

    private static string Text(JsonNode? node) => JsonRead.Truthy(node) ? JsonRead.Str(node) : string.Empty;
}
