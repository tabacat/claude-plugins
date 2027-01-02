using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Core;

namespace Aiflow.Queue.Review;

/// <summary>
/// Builds, merges, refreshes, and persists <c>.takt/&lt;id&gt;/review_snapshot.json</c> with per-round review summaries
/// and full GitHub PR review threads (diff hunks, replies, roles, resolved/outdated state).
/// </summary>
public static partial class ReviewSnapshot
{
    private static readonly HashSet<string> VerdictStatuses = ["changes_requested", "approved", "merged"];

    /// <summary>Matches any Takt HTML review marker (<c>&lt;!-- ai-review* --&gt;</c>).</summary>
    [GeneratedRegex(@"<!--\s*ai-review[^>]*-->", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AiReviewMarker();

    /// <summary>Matches a leading bold severity prefix in English or Russian.</summary>
    [GeneratedRegex(@"^\*\*(blocking|nit|question|блокирующее|необязательное|вопрос)\*\*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LeadingSeverity();

    /// <summary>Strips Takt HTML markers (<c>&lt;!-- ai-review* --&gt;</c>, <c>&lt;!-- human --&gt;</c>) from comment bodies.</summary>
    public static string CleanBody(string? raw)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return string.Empty;
        }

        var cleaned = AiReviewMarker().Replace(raw, string.Empty);
        cleaned = ReviewTexts.StripMarkers(cleaned);
        return cleaned.Trim(Reviewer.Whitespace);
    }

    /// <summary>Classifies a PR review comment as <c>reviewer</c>, <c>worker</c>, or <c>human</c>.</summary>
    public static string ClassifyRole(string? rawBody, string? author, string? reviewLogin, bool isRoot)
    {
        var raw = rawBody ?? string.Empty;
        if (raw.Contains(ReviewTexts.ReplyMarker, StringComparison.Ordinal))
        {
            return "worker";
        }

        if (raw.Contains(ReviewTexts.HumanMarker, StringComparison.Ordinal))
        {
            return "human";
        }

        if (raw.Contains(ReviewTexts.ReviewMarker, StringComparison.Ordinal) || AiReviewMarker().IsMatch(raw))
        {
            return "reviewer";
        }

        var cleaned = CleanBody(raw);
        if (isRoot && LeadingSeverity().IsMatch(cleaned)
            && (string.IsNullOrEmpty(reviewLogin) || string.Equals(author, reviewLogin, StringComparison.OrdinalIgnoreCase)))
        {
            return "reviewer";
        }

        return "human";
    }

    /// <summary>Extracts normalized severity (<c>blocking</c>, <c>nit</c>, <c>question</c>) from a comment body.</summary>
    public static string? ExtractSeverity(string? body)
    {
        if (string.IsNullOrEmpty(body))
        {
            return null;
        }

        var m = LeadingSeverity().Match(CleanBody(body));
        if (!m.Success)
        {
            return null;
        }

        return m.Groups[1].Value.ToLowerInvariant() switch
        {
            "blocking" or "блокирующее" => "blocking",
            "nit" or "необязательное" => "nit",
            "question" or "вопрос" => "question",
            _ => null,
        };
    }

    /// <summary>Builds normalized thread objects from GitHub PR review comments, thread resolution states, and reviews.</summary>
    public static JsonArray BuildThreads(
        IReadOnlyList<JsonObject> reviewComments,
        IReadOnlyDictionary<long, (string Thread, bool Resolved)> threadStates,
        IReadOnlyList<JsonObject>? reviews = null,
        string? reviewLogin = null)
    {
        var reviewToRound = MapReviewsToRounds(reviews, reviewLogin);
        var roots = new List<JsonObject>();
        var repliesByRoot = new Dictionary<long, List<JsonObject>>();

        foreach (var c in reviewComments)
        {
            if (JsonRead.Int(c["id"]) is not { } id)
            {
                continue;
            }

            if (JsonRead.Truthy(c["in_reply_to_id"]) && JsonRead.Int(c["in_reply_to_id"]) is { } parentId)
            {
                if (!repliesByRoot.TryGetValue(parentId, out var list))
                {
                    list = [];
                    repliesByRoot[parentId] = list;
                }

                list.Add(c);
            }
            else
            {
                roots.Add(c);
            }
        }

        roots.Sort((a, b) => CompareCreated(a, b));

        var result = new JsonArray();
        foreach (var root in roots)
        {
            var rootId = JsonRead.Int(root["id"])!.Value;
            var hasState = threadStates.TryGetValue(rootId, out var state);
            var threadId = hasState && !string.IsNullOrEmpty(state.Thread) ? state.Thread : $"comment-{rootId}";
            var isResolved = hasState && state.Resolved;

            var subjectType = JsonRead.AsString(root["subject_type"]);
            var isFile = string.Equals(subjectType, "file", StringComparison.OrdinalIgnoreCase);
            var line = JsonRead.Int(root["line"]);
            var originalLine = JsonRead.Int(root["original_line"]);
            var isOutdated = !isFile && line is null && originalLine is not null;
            var effectiveLine = isFile ? null : line ?? originalLine;
            var startLine = isFile ? null : JsonRead.Int(root["start_line"]) ?? JsonRead.Int(root["original_start_line"]);
            var side = isFile ? null : NonEmpty(JsonRead.AsString(root["side"]));
            var diffHunk = isFile ? null : NonEmpty(JsonRead.AsString(root["diff_hunk"]));

            var rawRootBody = Text(root["body"]);
            var severity = ExtractSeverity(rawRootBody);
            long? round = JsonRead.Int(root["pull_request_review_id"]) is { } revId && reviewToRound.TryGetValue(revId, out var r)
                ? r
                : null;

            var comments = new JsonArray { BuildComment(root, reviewLogin, isRoot: true) };
            if (repliesByRoot.TryGetValue(rootId, out var replies))
            {
                replies.Sort(CompareCreated);
                foreach (var reply in replies)
                {
                    comments.Add(BuildComment(reply, reviewLogin, isRoot: false));
                }
            }

            result.Add(new JsonObject
            {
                ["id"] = threadId,
                ["comment_id"] = rootId,
                ["path"] = Text(root["path"]),
                ["line"] = effectiveLine is { } l ? JsonValue.Create(l) : null,
                ["start_line"] = startLine is { } sl ? JsonValue.Create(sl) : null,
                ["side"] = side is not null ? JsonValue.Create(side) : null,
                ["diff_hunk"] = diffHunk is not null ? JsonValue.Create(diffHunk) : null,
                ["is_resolved"] = isResolved,
                ["is_outdated"] = isOutdated,
                ["severity"] = severity is not null ? JsonValue.Create(severity) : null,
                ["round"] = round is { } rn ? JsonValue.Create(rn) : null,
                ["html_url"] = NonEmpty(JsonRead.AsString(root["html_url"])),
                ["comments"] = comments,
            });
        }

        return result;
    }

    /// <summary>
    /// Merges a completed round into the existing snapshot (preserving prior rounds and threads) and persists it to
    /// <c>.takt/&lt;id&gt;/review_snapshot.json</c>. When <paramref name="runner"/> is provided, also refreshes GitHub PR threads.
    /// </summary>
    public static JsonObject Record(
        Store store,
        string tid,
        long pr,
        string status,
        JsonObject roundData,
        string? reviewerSid = null,
        IReviewRunner? runner = null,
        string? reviewLogin = null,
        TimeProvider? clock = null)
    {
        var now = Time.Iso(clock);
        var existing = LoadForPr(store, tid, pr);
        var rounds = CloneRounds(existing);
        var threads = CloneThreads(existing);
        var fetchedAt = NonEmpty(JsonRead.AsString(existing?["fetched_at"]));

        var effectiveStatus = status == "approved" && JsonRead.AsString(roundData["merge"]) == "merged"
            ? "merged"
            : status;
        var roundNum = JsonRead.Int(roundData["round"]) ?? NextRoundNumber(rounds);
        var at = NonEmpty(JsonRead.AsString(roundData["at"])) ?? now;

        var entry = new JsonObject
        {
            ["round"] = roundNum,
            ["max_rounds"] = roundData["max_rounds"]?.DeepClone(),
            ["status"] = effectiveStatus,
            ["at"] = at,
            ["summary"] = NonEmpty(JsonRead.AsString(roundData["summary"])),
            ["message"] = NonEmpty(JsonRead.AsString(roundData["message"])),
            ["reviewer_sid"] = NonEmpty(reviewerSid),
            ["general_comments"] = ExtractGeneralComments(roundData),
        };

        UpsertRound(rounds, entry);

        if (runner is not null)
        {
            var reviews = Threads.Reviews(runner, pr);
            var reviewComments = Threads.ReviewComments(runner, pr);
            var threadStates = Threads.ReviewThreads(runner, pr);
            threads = BuildThreads(reviewComments, threadStates, reviews, reviewLogin);
            fetchedAt = now;
        }

        var snapshot = new JsonObject
        {
            ["pr"] = pr,
            ["fetched_at"] = fetchedAt,
            ["rounds"] = rounds,
            ["threads"] = threads,
        };

        AiflowJson.Write(store.ReviewSnapshotPath(tid), snapshot);
        return snapshot;
    }

    /// <summary>
    /// Refreshes PR review threads and reviews from GitHub, merging with any existing snapshot (or <c>review.json</c>
    /// fallback) and persisting <c>.takt/&lt;id&gt;/review_snapshot.json</c>.
    /// </summary>
    public static JsonObject Refresh(
        IReviewRunner runner,
        Store store,
        string tid,
        long pr,
        string? reviewLogin = null,
        TimeProvider? clock = null)
    {
        var now = Time.Iso(clock);
        var existing = LoadForPr(store, tid, pr);
        var rounds = CloneRounds(existing);

        var reviews = Threads.Reviews(runner, pr);
        var reviewComments = Threads.ReviewComments(runner, pr);
        var threadStates = Threads.ReviewThreads(runner, pr);

        if (rounds.Count == 0)
        {
            SeedRoundsFromGitHubAndReviewJson(rounds, reviews, store.Review(tid) as JsonObject, reviewLogin, pr);
        }

        var threads = BuildThreads(reviewComments, threadStates, reviews, reviewLogin);
        var snapshot = new JsonObject
        {
            ["pr"] = pr,
            ["fetched_at"] = now,
            ["rounds"] = rounds,
            ["threads"] = threads,
        };

        AiflowJson.Write(store.ReviewSnapshotPath(tid), snapshot);
        return snapshot;
    }

    private static JsonObject BuildComment(JsonObject c, string? reviewLogin, bool isRoot)
    {
        var rawBody = Text(c["body"]);
        var author = Text(c["user"]);
        return new JsonObject
        {
            ["id"] = JsonRead.Int(c["id"]) ?? 0L,
            ["author"] = author,
            ["avatar_url"] = NonEmpty(JsonRead.AsString(c["avatar_url"])),
            ["role"] = ClassifyRole(rawBody, author, reviewLogin, isRoot),
            ["body"] = CleanBody(rawBody),
            ["created_at"] = Text(c["created_at"]),
            ["html_url"] = NonEmpty(JsonRead.AsString(c["html_url"])),
        };
    }

    private static Dictionary<long, long> MapReviewsToRounds(IReadOnlyList<JsonObject>? reviews, string? reviewLogin)
    {
        var map = new Dictionary<long, long>();
        if (reviews is null || reviews.Count == 0)
        {
            return map;
        }

        var botReviews = !string.IsNullOrEmpty(reviewLogin)
            ? Threads.BotReviews(reviews, reviewLogin)
            : reviews.Where(r => Text(r["body"]).Contains(ReviewTexts.ReviewMarker, StringComparison.Ordinal)).ToList();

        botReviews.Sort((a, b) =>
        {
            var cmp = string.CompareOrdinal(Text(a["submitted_at"]), Text(b["submitted_at"]));
            return cmp != 0 ? cmp : Comparer<long>.Default.Compare(JsonRead.Int(a["id"]) ?? 0, JsonRead.Int(b["id"]) ?? 0);
        });

        for (var i = 0; i < botReviews.Count; i++)
        {
            if (JsonRead.Int(botReviews[i]["id"]) is { } id)
            {
                map[id] = i + 1;
            }
        }

        return map;
    }

    private static void SeedRoundsFromGitHubAndReviewJson(
        JsonArray rounds,
        IReadOnlyList<JsonObject> reviews,
        JsonObject? reviewJson,
        string? reviewLogin,
        long pr)
    {
        var botReviews = !string.IsNullOrEmpty(reviewLogin)
            ? Threads.BotReviews(reviews, reviewLogin)
            : reviews.Where(r => Text(r["body"]).Contains(ReviewTexts.ReviewMarker, StringComparison.Ordinal)).ToList();

        botReviews.Sort((a, b) => string.CompareOrdinal(Text(a["submitted_at"]), Text(b["submitted_at"])));

        for (var i = 0; i < botReviews.Count; i++)
        {
            var rev = botReviews[i];
            var ghState = Text(rev["state"]).ToUpperInvariant();
            var status = ghState switch
            {
                "APPROVED" => "approved",
                "CHANGES_REQUESTED" => "changes_requested",
                _ => "changes_requested",
            };
            var body = CleanBody(Text(rev["body"]));
            rounds.Add(new JsonObject
            {
                ["round"] = i + 1L,
                ["max_rounds"] = null,
                ["status"] = status,
                ["at"] = Text(rev["submitted_at"]),
                ["summary"] = NonEmpty(body),
                ["message"] = null,
                ["reviewer_sid"] = null,
                ["general_comments"] = new JsonArray(),
            });
        }

        if (reviewJson is not null && (JsonRead.Int(reviewJson["pr"]) is null || JsonRead.Int(reviewJson["pr"]) == pr))
        {
            var roundNum = JsonRead.Int(reviewJson["round"]) ?? Math.Max(1L, rounds.Count);
            var rawStatus = NonEmpty(JsonRead.AsString(reviewJson["status"])) ?? "changes_requested";
            var status = rawStatus == "approved" && JsonRead.AsString(reviewJson["merge"]) == "merged"
                ? "merged"
                : rawStatus;
            UpsertRound(rounds, new JsonObject
            {
                ["round"] = roundNum,
                ["max_rounds"] = reviewJson["max_rounds"]?.DeepClone(),
                ["status"] = status,
                ["at"] = NonEmpty(JsonRead.AsString(reviewJson["at"])) ?? string.Empty,
                ["summary"] = NonEmpty(JsonRead.AsString(reviewJson["summary"])),
                ["message"] = NonEmpty(JsonRead.AsString(reviewJson["message"])),
                ["reviewer_sid"] = null,
                ["general_comments"] = ExtractGeneralComments(reviewJson),
            });
        }
    }

    private static void UpsertRound(JsonArray rounds, JsonObject entry)
    {
        var roundNum = JsonRead.Int(entry["round"]) ?? 0;
        var newStatus = Text(entry["status"]);
        if (roundNum > 0)
        {
            for (var i = 0; i < rounds.Count; i++)
            {
                if (rounds[i] is not JsonObject existing || JsonRead.Int(existing["round"]) != roundNum)
                {
                    continue;
                }

                var oldStatus = Text(existing["status"]);
                // Do not clobber a completed review verdict with a transient pre-round status (e.g. ci_failed / human_input)
                if (VerdictStatuses.Contains(oldStatus) && !VerdictStatuses.Contains(newStatus))
                {
                    return;
                }

                // Preserve earlier reviewer_sid / summary if the update (e.g. merged/paused) omits them
                if (!JsonRead.Truthy(entry["reviewer_sid"]) && JsonRead.Truthy(existing["reviewer_sid"]))
                {
                    entry["reviewer_sid"] = existing["reviewer_sid"]!.DeepClone();
                }

                if (!JsonRead.Truthy(entry["summary"]) && JsonRead.Truthy(existing["summary"]))
                {
                    entry["summary"] = existing["summary"]!.DeepClone();
                }

                rounds[i] = entry;
                return;
            }
        }

        rounds.Add(entry);
    }

    private static JsonArray ExtractGeneralComments(JsonObject roundData)
    {
        var result = new JsonArray();
        if (roundData["comments"] is not JsonArray arr)
        {
            return result;
        }

        foreach (var item in arr.OfType<JsonObject>())
        {
            // Inline findings with a comment_id are represented as full GitHub threads; keep general/fallback comments here
            if (JsonRead.Truthy(item["comment_id"]))
            {
                continue;
            }

            var text = CleanBody(NonEmpty(JsonRead.AsString(item["text"])) ?? NonEmpty(JsonRead.AsString(item["body"])));
            if (string.IsNullOrEmpty(text))
            {
                continue;
            }

            result.Add(new JsonObject
            {
                ["severity"] = NonEmpty(JsonRead.AsString(item["severity"])),
                ["file"] = NonEmpty(JsonRead.AsString(item["file"])) ?? NonEmpty(JsonRead.AsString(item["path"])),
                ["line"] = item["line"]?.DeepClone(),
                ["text"] = text,
                ["author"] = NonEmpty(JsonRead.AsString(item["author"])) ?? NonEmpty(JsonRead.AsString(item["user"])),
                ["html_url"] = NonEmpty(JsonRead.AsString(item["html_url"])),
            });
        }

        return result;
    }

    private static JsonObject? LoadForPr(Store store, string tid, long pr)
    {
        var existing = store.ReviewSnapshot(tid);
        return existing is not null && JsonRead.Int(existing["pr"]) == pr ? existing : null;
    }

    private static JsonArray CloneRounds(JsonObject? snapshot)
    {
        var arr = new JsonArray();
        if (snapshot?["rounds"] is JsonArray src)
        {
            foreach (var item in src.OfType<JsonObject>())
            {
                arr.Add(item.DeepClone());
            }
        }

        return arr;
    }

    private static JsonArray CloneThreads(JsonObject? snapshot)
    {
        var arr = new JsonArray();
        if (snapshot?["threads"] is JsonArray src)
        {
            foreach (var item in src.OfType<JsonObject>())
            {
                arr.Add(item.DeepClone());
            }
        }

        return arr;
    }

    private static long NextRoundNumber(JsonArray rounds)
    {
        long max = 0;
        foreach (var r in rounds.OfType<JsonObject>())
        {
            if (JsonRead.Int(r["round"]) is { } n && n > max)
            {
                max = n;
            }
        }

        return max > 0 ? max : 1;
    }

    private static int CompareCreated(JsonObject a, JsonObject b)
    {
        var cmp = string.CompareOrdinal(Text(a["created_at"]), Text(b["created_at"]));
        return cmp != 0 ? cmp : Comparer<long>.Default.Compare(JsonRead.Int(a["id"]) ?? 0, JsonRead.Int(b["id"]) ?? 0);
    }

    private static string Text(JsonNode? node) => JsonRead.Truthy(node) ? JsonRead.Str(node) : string.Empty;

    private static string? NonEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
