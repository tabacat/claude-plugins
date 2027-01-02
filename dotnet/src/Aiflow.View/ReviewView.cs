using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.View;

/// <summary>
/// Builds the normalized review payload for the panel (<c>get_task_review</c>) from disk artifacts:
/// <c>review_snapshot.json</c>, <c>review.json</c> fallback, <c>plan-review.json</c>, <c>phase.json</c>,
/// and <c>session_steps</c>.
/// </summary>
public static class ReviewView
{
    private static readonly HashSet<string> KnownStatuses =
    [
        "running", "waiting_ci", "changes_requested", "approved", "merged",
        "human_input", "ci_failed", "merge_conflict", "limit_reached", "paused", "blocked", "error",
    ];

    /// <summary>Builds the <c>get_task_review</c> JSON response for <paramref name="tid"/>.</summary>
    public static JsonObject Build(Store store, string tid, string repoUrl = "", TimeProvider? clock = null)
    {
        var task = store.Task(tid);
        if (task is null)
        {
            return Empty();
        }

        var pr = JsonRead.Int(task["pr"]);
        var prUrl = pr is { } prNum && !string.IsNullOrEmpty(repoUrl)
            ? $"{repoUrl.TrimEnd('/')}/pull/{prNum}"
            : null;
        var prState = NonEmpty(JsonRead.AsString(task["pr_state"]));
        var taskState = JsonRead.AsString(task["state"]) ?? string.Empty;
        var cfg = store.Config();
        var maxRounds = (JsonRead.Int(cfg["max_rounds"]) ?? 0) + (JsonRead.Int(JsonRead.Or(task["extra_rounds"], null)) ?? 0);
        long? maxRoundsOpt = maxRounds > 0 ? maxRounds : null;

        var (reviewerSids, planReviewerSid) = ReviewerSids(store, task);
        var snapshot = store.ReviewSnapshot(tid);
        if (snapshot is not null && pr is not null && JsonRead.Int(snapshot["pr"]) is { } snapPr && snapPr != pr)
        {
            snapshot = null;
        }

        var reviewJson = store.Review(tid) as JsonObject;
        if (reviewJson is not null && pr is not null && JsonRead.Int(reviewJson["pr"]) is { } revPr && revPr != pr)
        {
            reviewJson = null;
        }

        var fetchedAt = NonEmpty(JsonRead.AsString(snapshot?["fetched_at"]));
        var rounds = snapshot is not null
            ? BuildFromSnapshot(snapshot, reviewJson, pr, prUrl, maxRoundsOpt, taskState, reviewerSids, fetchedAt, task)
            : BuildFromReviewFallback(reviewJson, pr, prUrl, maxRoundsOpt, taskState, reviewerSids);

        var ph = ViewNodes.Phase(store, tid);
        var alive = ProcessInfo.OwnerAlive(ph) != 0;
        var activeRound = BuildActiveRound(ph, alive, rounds, pr, prUrl, maxRoundsOpt, clock);
        var planReview = BuildPlanReview(store, tid, ph, alive, pr, prUrl, planReviewerSid, clock);

        return new JsonObject
        {
            ["pr"] = pr is { } p ? JsonValue.Create(p) : null,
            ["pr_url"] = prUrl,
            ["pr_state"] = prState,
            ["fetched_at"] = fetchedAt,
            ["active_round"] = activeRound,
            ["rounds"] = rounds,
            ["plan_review"] = planReview,
        };
    }

    private static JsonObject Empty() => new()
    {
        ["pr"] = null,
        ["pr_url"] = null,
        ["pr_state"] = null,
        ["fetched_at"] = null,
        ["active_round"] = null,
        ["rounds"] = new JsonArray(),
        ["plan_review"] = null,
    };

    private static (Dictionary<long, string> Rounds, string? PlanSid) ReviewerSids(Store store, JsonObject task)
    {
        var byRound = new Dictionary<long, string>();
        string? planSid = null;
        var steps = BoardSessions.SessionSteps(store, task, null);
        if (steps["items"] is not JsonArray items)
        {
            return (byRound, planSid);
        }

        foreach (var item in items.OfType<JsonObject>())
        {
            var role = JsonRead.AsString(item["role"]);
            var sid = NonEmpty(JsonRead.AsString(item["sid"]));
            if (sid is null)
            {
                continue;
            }

            if (role == "reviewer")
            {
                if (JsonRead.Int(item["round"]) is { } round && round > 0)
                {
                    byRound[round] = sid;
                }
                else if (JsonRead.AsString(item["half"]) == "plan")
                {
                    planSid = sid;
                }
            }
        }

        return (byRound, planSid);
    }

    private static JsonArray BuildFromSnapshot(
        JsonObject snapshot,
        JsonObject? reviewJson,
        long? pr,
        string? prUrl,
        long? maxRounds,
        string taskState,
        Dictionary<long, string> reviewerSids,
        string? fetchedAt,
        JsonObject task)
    {
        var rawRounds = (snapshot["rounds"] as JsonArray ?? [])
            .OfType<JsonObject>()
            .OrderBy(r => JsonRead.Int(r["round"]) ?? 0)
            .ThenBy(r => Text(r["at"]), StringComparer.Ordinal)
            .ToList();

        var rawThreads = (snapshot["threads"] as JsonArray ?? [])
            .OfType<JsonObject>()
            .ToList();

        // Build normalized round entries
        var roundList = new List<JsonObject>();
        var byRoundNum = new Dictionary<long, JsonObject>();
        foreach (var r in rawRounds)
        {
            var num = JsonRead.Int(r["round"]) ?? (roundList.Count + 1L);
            var status = NormalizeStatus(JsonRead.AsString(r["status"]), taskState, isLast: false);
            var entry = new JsonObject
            {
                ["round"] = num,
                ["max_rounds"] = r["max_rounds"]?.DeepClone() ?? (maxRounds is { } mr ? JsonValue.Create(mr) : null),
                ["status"] = status,
                ["at"] = Text(r["at"]),
                ["summary"] = NonEmpty(JsonRead.AsString(r["summary"])),
                ["message"] = NonEmpty(JsonRead.AsString(r["message"])),
                ["pr"] = pr is { } p ? JsonValue.Create(p) : null,
                ["pr_url"] = prUrl,
                ["reviewer_sid"] = NonEmpty(JsonRead.AsString(r["reviewer_sid"]))
                    ?? (reviewerSids.TryGetValue(num, out var sid) ? sid : null),
                ["threads"] = new JsonArray(),
                ["general_comments"] = CloneArray(r["general_comments"] as JsonArray),
            };
            roundList.Add(entry);
            byRoundNum[num] = entry;
        }

        // If review.json has a newer round not in snapshot, append it
        if (reviewJson is not null)
        {
            var revRound = JsonRead.Int(reviewJson["round"]) ?? 0;
            if (revRound > 0 && !byRoundNum.ContainsKey(revRound))
            {
                var fallback = BuildRoundFromReviewJson(reviewJson, pr, prUrl, maxRounds, taskState, reviewerSids);
                roundList.Add(fallback);
                byRoundNum[revRound] = fallback;
            }
        }

        // If threads exist without any recorded round (e.g. human-only PR comments), create a synthetic round
        if (roundList.Count == 0 && rawThreads.Count > 0)
        {
            var anyOpen = rawThreads.Any(t => !JsonRead.Truthy(t["is_resolved"]));
            var at = FirstThreadTime(rawThreads) ?? fetchedAt ?? NonEmpty(JsonRead.AsString(task["state_at"])) ?? string.Empty;
            var synthetic = new JsonObject
            {
                ["round"] = 1L,
                ["max_rounds"] = maxRounds is { } mr ? JsonValue.Create(mr) : null,
                ["status"] = taskState == "merged" ? "merged" : anyOpen ? "changes_requested" : "approved",
                ["at"] = at,
                ["summary"] = null,
                ["message"] = null,
                ["pr"] = pr is { } p ? JsonValue.Create(p) : null,
                ["pr_url"] = prUrl,
                ["reviewer_sid"] = reviewerSids.TryGetValue(1, out var sid) ? sid : null,
                ["threads"] = new JsonArray(),
                ["general_comments"] = new JsonArray(),
            };
            roundList.Add(synthetic);
            byRoundNum[1] = synthetic;
        }

        // Attach every thread to its matching round (by explicit round number, or by timestamp, falling back to latest round)
        foreach (var thread in rawThreads)
        {
            JsonObject? target = null;
            if (JsonRead.Int(thread["round"]) is { } tr && byRoundNum.TryGetValue(tr, out var byNum))
            {
                target = byNum;
            }
            else if (roundList.Count > 0)
            {
                var created = ThreadCreatedAt(thread);
                if (!string.IsNullOrEmpty(created))
                {
                    target = roundList.FirstOrDefault(r => string.CompareOrdinal(Text(r["at"]), created) >= 0)
                        ?? roundList[^1];
                }
                else
                {
                    target = roundList[^1];
                }
            }

            if (target?["threads"] is JsonArray arr)
            {
                arr.Add(thread.DeepClone());
            }
        }

        if (roundList.Count > 0)
        {
            var last = roundList[^1];
            last["status"] = NormalizeStatus(JsonRead.AsString(last["status"]), taskState, isLast: true);
        }

        var result = new JsonArray();
        foreach (var r in roundList)
        {
            result.Add(r);
        }

        return result;
    }

    private static JsonArray BuildFromReviewFallback(
        JsonObject? reviewJson,
        long? pr,
        string? prUrl,
        long? maxRounds,
        string taskState,
        Dictionary<long, string> reviewerSids)
    {
        var result = new JsonArray();
        if (reviewJson is null)
        {
            return result;
        }

        var entry = BuildRoundFromReviewJson(reviewJson, pr, prUrl, maxRounds, taskState, reviewerSids);
        entry["status"] = NormalizeStatus(JsonRead.AsString(entry["status"]), taskState, isLast: true);
        result.Add(entry);
        return result;
    }

    private static JsonObject BuildRoundFromReviewJson(
        JsonObject reviewJson,
        long? pr,
        string? prUrl,
        long? maxRounds,
        string taskState,
        Dictionary<long, string> reviewerSids)
    {
        var roundNum = JsonRead.Int(reviewJson["round"]) ?? 1L;
        var rawStatus = JsonRead.AsString(reviewJson["status"]);
        if (rawStatus == "approved" && JsonRead.AsString(reviewJson["merge"]) == "merged")
        {
            rawStatus = "merged";
        }

        var general = new JsonArray();
        if (reviewJson["comments"] is JsonArray comments)
        {
            foreach (var c in comments.OfType<JsonObject>())
            {
                var text = NonEmpty(JsonRead.AsString(c["text"])) ?? NonEmpty(JsonRead.AsString(c["body"]));
                if (text is null)
                {
                    continue;
                }

                general.Add(new JsonObject
                {
                    ["severity"] = NonEmpty(JsonRead.AsString(c["severity"])),
                    ["file"] = NonEmpty(JsonRead.AsString(c["file"])) ?? NonEmpty(JsonRead.AsString(c["path"])),
                    ["line"] = c["line"]?.DeepClone(),
                    ["text"] = text,
                    ["author"] = NonEmpty(JsonRead.AsString(c["author"])) ?? NonEmpty(JsonRead.AsString(c["user"])),
                    ["html_url"] = NonEmpty(JsonRead.AsString(c["html_url"])),
                });
            }
        }

        if (reviewJson["open_threads"] is JsonArray openThreads)
        {
            foreach (var ot in openThreads.OfType<JsonObject>())
            {
                var reason = NonEmpty(JsonRead.AsString(ot["reason"]));
                if (reason is null)
                {
                    continue;
                }

                general.Add(new JsonObject
                {
                    ["severity"] = "blocking",
                    ["file"] = NonEmpty(JsonRead.AsString(ot["file"])) ?? NonEmpty(JsonRead.AsString(ot["path"])),
                    ["line"] = ot["line"]?.DeepClone(),
                    ["text"] = reason,
                    ["author"] = null,
                    ["html_url"] = null,
                });
            }
        }

        return new JsonObject
        {
            ["round"] = roundNum,
            ["max_rounds"] = reviewJson["max_rounds"]?.DeepClone() ?? (maxRounds is { } mr ? JsonValue.Create(mr) : null),
            ["status"] = NormalizeStatus(rawStatus, taskState, isLast: false),
            ["at"] = Text(reviewJson["at"]),
            ["summary"] = NonEmpty(JsonRead.AsString(reviewJson["summary"])),
            ["message"] = NonEmpty(JsonRead.AsString(reviewJson["message"])),
            ["pr"] = pr is { } p ? JsonValue.Create(p) : null,
            ["pr_url"] = prUrl,
            ["reviewer_sid"] = reviewerSids.TryGetValue(roundNum, out var sid) ? sid : null,
            ["threads"] = new JsonArray(),
            ["general_comments"] = general,
        };
    }

    private static JsonObject? BuildActiveRound(
        JsonObject ph,
        bool alive,
        JsonArray rounds,
        long? pr,
        string? prUrl,
        long? maxRounds,
        TimeProvider? clock)
    {
        if (!alive)
        {
            return null;
        }

        var phase = JsonRead.AsString(ph["phase"]);
        if (phase is not ("reviewer" or "ci" or "ci_appear" or "merge"))
        {
            return null;
        }

        long lastRound = 0;
        foreach (var r in rounds.OfType<JsonObject>())
        {
            if (JsonRead.Int(r["round"]) is { } n && n > lastRound)
            {
                lastRound = n;
            }
        }

        var roundNum = JsonRead.Int(ph["round"]) ?? (lastRound + 1);
        var status = phase is "ci" or "ci_appear" ? "waiting_ci" : "running";
        var at = NonEmpty(JsonRead.AsString(ph["since"])) ?? NonEmpty(JsonRead.AsString(ph["at"])) ?? Time.Iso(clock);
        var doing = NonEmpty(JsonRead.AsString(ph["doing"]));
        var activity = doing ?? phase switch
        {
            "ci" or "ci_appear" => Lang.L("Ждём проверки CI…", "Waiting for CI checks…"),
            "merge" => Lang.L("Сливаем PR…", "Merging PR…"),
            _ => Lang.L("Ревьюер проверяет изменения…", "Reviewer is checking the diff…"),
        };

        return new JsonObject
        {
            ["round"] = roundNum,
            ["max_rounds"] = maxRounds is { } mr ? JsonValue.Create(mr) : null,
            ["status"] = status,
            ["at"] = at,
            ["activity"] = activity,
            ["summary"] = null,
            ["message"] = null,
            ["pr"] = pr is { } p ? JsonValue.Create(p) : null,
            ["pr_url"] = prUrl,
            ["reviewer_sid"] = NonEmpty(JsonRead.AsString(ph["hosted_sid"])) ?? NonEmpty(JsonRead.AsString(ph["session"])),
            ["threads"] = new JsonArray(),
            ["general_comments"] = new JsonArray(),
        };
    }

    private static JsonObject? BuildPlanReview(
        Store store,
        string tid,
        JsonObject ph,
        bool alive,
        long? pr,
        string? prUrl,
        string? planReviewerSid,
        TimeProvider? clock)
    {
        if (alive && JsonRead.AsString(ph["phase"]) == "plan_reviewer")
        {
            return new JsonObject
            {
                ["status"] = "running",
                ["at"] = NonEmpty(JsonRead.AsString(ph["since"])) ?? NonEmpty(JsonRead.AsString(ph["at"])) ?? Time.Iso(clock),
                ["pr"] = pr is { } p ? JsonValue.Create(p) : null,
                ["pr_url"] = prUrl,
                ["summary"] = null,
                ["message"] = NonEmpty(JsonRead.AsString(ph["doing"])),
                ["findings"] = new JsonArray(),
                ["reviewer_sid"] = NonEmpty(JsonRead.AsString(ph["hosted_sid"]))
                    ?? NonEmpty(JsonRead.AsString(ph["session"]))
                    ?? planReviewerSid,
            };
        }

        var doc = store.PlanReview(tid);
        if (doc is null)
        {
            return null;
        }

        var status = JsonRead.AsString(doc["status"]) switch
        {
            "ok" => "ok",
            "findings" => "findings",
            "error" => "error",
            _ => "ok",
        };
        var findings = new JsonArray();
        if (doc["findings"] is JsonArray arr)
        {
            foreach (var f in arr.OfType<JsonObject>())
            {
                var sev = JsonRead.AsString(f["severity"]) switch
                {
                    "blocking" => "blocking",
                    "question" => "question",
                    "nit" => "nit",
                    _ => "nit",
                };
                findings.Add(new JsonObject
                {
                    ["severity"] = sev,
                    ["section"] = Text(f["section"]),
                    ["text"] = Text(f["text"]),
                });
            }
        }

        var docPr = JsonRead.Int(doc["pr"]) ?? pr;
        return new JsonObject
        {
            ["status"] = status,
            ["at"] = Text(doc["at"]),
            ["pr"] = docPr is { } dp ? JsonValue.Create(dp) : null,
            ["pr_url"] = prUrl,
            ["summary"] = NonEmpty(JsonRead.AsString(doc["summary"])),
            ["message"] = NonEmpty(JsonRead.AsString(doc["message"])),
            ["findings"] = findings,
            ["reviewer_sid"] = NonEmpty(JsonRead.AsString(doc["hosted_sid"]))
                ?? NonEmpty(JsonRead.AsString(doc["session"]))
                ?? planReviewerSid,
        };
    }

    private static string NormalizeStatus(string? raw, string taskState, bool isLast)
    {
        var s = !string.IsNullOrEmpty(raw) && KnownStatuses.Contains(raw) ? raw : "changes_requested";
        if (isLast && s == "approved" && taskState == "merged")
        {
            return "merged";
        }

        return s;
    }

    private static string? ThreadCreatedAt(JsonObject thread)
    {
        if (thread["comments"] is JsonArray arr && arr.Count > 0 && arr[0] is JsonObject first)
        {
            return NonEmpty(JsonRead.AsString(first["created_at"]));
        }

        return null;
    }

    private static string? FirstThreadTime(List<JsonObject> threads) =>
        threads.Select(ThreadCreatedAt).Where(t => !string.IsNullOrEmpty(t)).Order(StringComparer.Ordinal).FirstOrDefault();

    private static JsonArray CloneArray(JsonArray? src)
    {
        var arr = new JsonArray();
        if (src is not null)
        {
            foreach (var item in src)
            {
                if (item is not null)
                {
                    arr.Add(item.DeepClone());
                }
            }
        }

        return arr;
    }

    private static string Text(JsonNode? node) => JsonRead.Truthy(node) ? JsonRead.Str(node) : string.Empty;

    private static string? NonEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
