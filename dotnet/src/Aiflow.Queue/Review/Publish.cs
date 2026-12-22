using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Queue.Review;

/// <summary>
/// The answer of the code reviewer and how it goes to GitHub (<c>review.py</c>): <c>normalize</c>, the review text,
/// the review event, the comments on whole files and the publication of a round.
/// </summary>
public static class ReviewPublish
{
    /// <summary><c>SEVERITY</c>: the known severities; any other one is blocking (fail-closed).</summary>
    public static readonly IReadOnlyDictionary<string, string> Severity = new Dictionary<string, string>
    {
        ["blocking"] = "blocking",
        ["nit"] = "nit",
        ["minor"] = "nit",
    };

    /// <summary>How much of a finding that cannot be read goes to the worker as it is.</summary>
    public const int RawFindingChars = 1000;

    /// <summary>
    /// <c>normalize</c>: the verdict, the findings and the summary of the reviewer's answer. A nit is fixed too: the
    /// verdict is "approve" only without any finding. <paramref name="truncated"/>: the diff is large, and an answer
    /// without <c>"diff_fully_read": true</c> gets a blocking finding. An item that is not an object, or has no text, is a
    /// blocking finding with the item itself as its text; only an empty item (null, an empty string, <c>{}</c>) is skipped.
    /// </summary>
    public static (string Verdict, List<JsonObject> Comments, string Summary) Normalize(JsonObject data, bool truncated)
    {
        var comments = new List<JsonObject>();
        foreach (var item in JsonRead.Or(data["comments"], null) as JsonArray ?? [])
        {
            var c = item as JsonObject;
            if (item is null || c is { Count: 0 }
                || (JsonRead.AsString(item) is { } s && s.Trim(Reviewer.Whitespace).Length == 0))
            {
                continue;
            }

            var text = (JsonRead.AsString(c?["text"]) ?? string.Empty).Trim(Reviewer.Whitespace); // only a string is a text
            var sev = "blocking";
            if (text.Length > 0)
            {
                sev = Severity.GetValueOrDefault(Text(c!["severity"]).ToLowerInvariant(), "blocking");
            }
            else
            {
                text = ReviewRunner.Head((JsonRead.AsString(item) ?? AiflowJson.Line(item)).Trim(Reviewer.Whitespace), RawFindingChars);
            }

            long? line = c?["line"] is JsonValue v && v.GetValueKind() != JsonValueKind.Null ? JsonRead.Int(v) : null;
            comments.Add(new JsonObject { ["severity"] = sev, ["file"] = Text(c?["file"]), ["line"] = line, ["text"] = text });
        }

        if (truncated && !(data["diff_fully_read"] is JsonValue read && read.GetValueKind() == JsonValueKind.True))
        {
            comments.Add(new JsonObject
            {
                ["severity"] = "blocking",
                ["file"] = string.Empty,
                ["line"] = null,
                ["text"] = "The diff is large, and the reviewer did not confirm that it read all of it. Split the changes or run the round again.",
            });
        }

        return (comments.Count > 0 ? "changes" : "approve", comments, Get(data, "summary").Trim(Reviewer.Whitespace));
    }

    /// <summary><c>format_body</c>: the text of the review: the verdict, the summary and the findings with no place in the code.</summary>
    public static string FormatBody(long rnd, long maxRounds, string verdict, string summary, IReadOnlyList<JsonObject> offDiff,
        int inlineCount)
    {
        var left = inlineCount > 0 || offDiff.Count > 0;
        var head = verdict != "approve"
            ? "❌ changes needed"
            : left
                ? "✅ approved, the remaining findings are optional"
                : "✅ no findings";
        var parts = new List<string>
        {
            ReviewTexts.ReviewMarker,
            $"**AI review, round {rnd}/{maxRounds}**: {head}",
            string.Empty,
        };
        if (summary.Length > 0)
        {
            parts.AddRange([summary, string.Empty]);
        }

        if (inlineCount > 0)
        {
            parts.AddRange([$"Findings in code threads: {inlineCount}.", string.Empty]);
        }

        foreach (var (title, sev) in new[] { ("Blocking", "blocking"), ("Nit", "nit") })
        {
            var group = offDiff.Where(c => JsonRead.AsString(c["severity"]) == sev).ToList();
            if (group.Count == 0)
            {
                continue;
            }

            parts.Add($"### {title} (outside the PR files)");
            for (var i = 0; i < group.Count; i++)
            {
                var c = group[i];
                var file = JsonRead.Str(c["file"]);
                var where = file.Length > 0 && JsonRead.Truthy(c["line"]) ? $"`{file}:{JsonRead.Str(c["line"])}` "
                    : file.Length > 0 ? $"`{file}` " : string.Empty;
                parts.Add($"{i + 1}. {where}{JsonRead.Str(c["text"])}");
            }

            parts.Add(string.Empty);
        }

        return string.Join("\n", parts);
    }

    /// <summary>
    /// <c>review_event</c>: GitHub takes neither APPROVE nor REQUEST_CHANGES from the author of the PR: with the own
    /// account the text carries the verdict, and the review round merges itself.
    /// </summary>
    public static string ReviewEvent(string identity, string verdict) =>
        identity == "self" ? "COMMENT" : verdict == "approve" ? "APPROVE" : "REQUEST_CHANGES";

    /// <summary>
    /// <c>file_comment</c>: a finding on a line outside the diff. GitHub does not attach a comment to such a line, but it
    /// attaches one to the whole file (<c>subject_type: file</c>) if the file is in the PR. The finding gets its own
    /// thread. → the comment id, or null when GitHub refused.
    /// </summary>
    public static long? FileComment(IReviewRunner r, long pr, string? headSha, JsonObject c, string tmp)
    {
        var where = JsonRead.Truthy(c["line"])
            ? $"line {JsonRead.Str(c["line"])}, outside the diff"
            : "outside the diff";
        var p = Path.Combine(tmp, $"file-comment-{Directory.EnumerateFiles(tmp, "file-comment-*.json").Count()}.json");
        File.WriteAllText(p, AiflowJson.TextMode(AiflowJson.Line(new JsonObject
        {
            ["commit_id"] = headSha,
            ["path"] = c["file"]?.DeepClone(),
            ["subject_type"] = "file",
            ["body"] = $"**{JsonRead.Str(c["severity"])}**: ({where}) {JsonRead.Str(c["text"])}",
        })), new UTF8Encoding(false));
        var res = r.GhRun(["api", "--method", "POST", $"repos/{r.Repo}/pulls/{Threads.N(pr)}/comments", "--input", p], check: false);
        if (res.ExitCode != 0)
        {
            return null;
        }

        try
        {
            var answer = AiflowJson.Parse(res.Stdout.Length > 0 ? res.Stdout : "{}") as JsonObject;
            var id = answer is null ? null : JsonRead.Or(answer["id"], null);
            return id is null ? null : JsonRead.Int(id) is { } n && n != 0 ? n : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// <c>publish</c>: publishes the round. A finding on a diff line is a line comment; on another line of a file of the
    /// PR a comment on the whole file; on a file that is not in the PR an item of the list in the review text. → the
    /// findings with their <c>comment_id</c> (null for the list items).
    /// </summary>
    public static List<JsonObject> Publish(IReviewRunner r, long pr, string? headSha, string verdict, long rnd, long maxRounds,
        string summary, IReadOnlyList<JsonObject> comments, IReadOnlyDictionary<string, HashSet<int>> lines, string tmp,
        string identity = "bot")
    {
        List<JsonObject> inline = [], inFile = [], off = [];
        foreach (var c in comments)
        {
            if (lines.TryGetValue(JsonRead.Str(c["file"]), out var set))
            {
                (JsonRead.Int(c["line"]) is { } line && c["line"] is JsonValue && set.Contains((int)line) ? inline : inFile).Add(c);
            }
            else
            {
                off.Add(c);
            }
        }

        // the comments on files go before the review: one that GitHub refused still gets into the list of its text
        var filed = new List<JsonObject>();
        foreach (var c in inFile)
        {
            if (FileComment(r, pr, headSha, c, tmp) is { } cid)
            {
                filed.Add(Threads.With(c, "comment_id", cid));
            }
            else
            {
                off.Add(c);
            }
        }

        var payload = new JsonObject
        {
            ["commit_id"] = headSha,
            ["event"] = ReviewEvent(identity, verdict),
            ["body"] = FormatBody(rnd, maxRounds, verdict, summary, off, inline.Count + filed.Count),
            ["comments"] = new JsonArray([.. inline.Select(c => (JsonNode)new JsonObject
            {
                ["path"] = c["file"]?.DeepClone(),
                ["line"] = c["line"]?.DeepClone(),
                ["side"] = "RIGHT",
                ["body"] = $"**{JsonRead.Str(c["severity"])}**: {JsonRead.Str(c["text"])}",
            })]),
        };
        var p = Path.Combine(tmp, "review.json");
        File.WriteAllText(p, AiflowJson.TextMode(AiflowJson.Line(payload)), new UTF8Encoding(false));
        var stdout = r.GhRun(["api", "--method", "POST", $"repos/{r.Repo}/pulls/{Threads.N(pr)}/reviews", "--input", p]).Stdout;
        var res = AiflowJson.Parse(stdout.Length > 0 ? stdout : "{}") as JsonObject ?? [];
        var posted = new List<JsonObject>();
        if (inline.Count > 0 && JsonRead.Truthy(res["id"]))
        {
            var text = r.GhRun(["api", $"repos/{r.Repo}/pulls/{Threads.N(pr)}/reviews/{JsonRead.Str(res["id"])}/comments"]).Stdout;
            posted = [.. (AiflowJson.Parse(text.Length > 0 ? text : "[]") as JsonArray ?? []).OfType<JsonObject>()
                .OrderBy(x => x.ContainsKey("id") ? JsonRead.Int(x["id"]) ?? 0 : 0)];
        }

        // a finding stays in the answer to the worker also when GitHub gave no id of its comment: without the id the
        // worker answers with a PR comment, and without the finding it would not be fixed at all
        var output = inline.Select((c, i) => Threads.With(c, "comment_id", i < posted.Count ? posted[i]["id"]?.DeepClone() : null)).ToList();
        output.AddRange(filed);
        output.AddRange(off.Select(c => Threads.With(c, "comment_id", null)));
        return output;
    }

    /// <summary><c>str(d.get(key, ""))</c>: a missing key is empty, a null is "None".</summary>
    private static string Get(JsonObject d, string key) => d.ContainsKey(key) ? JsonRead.Str(d[key]) : string.Empty;

    private static string Text(JsonNode? node) => JsonRead.Truthy(node) ? JsonRead.Str(node) : string.Empty;
}
