using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Aiflow.Core;

/// <summary>What <see cref="PlanApproval.ApprovePlan"/> needs of GitHub: the methods of <c>GH</c> with Python's names.</summary>
public interface IPlanGh
{
    /// <summary><c>gh.pr(number, fields)</c>: the fields of a PR as <c>gh pr view --json</c> gives them.</summary>
    JsonObject Pr(int number, string fields);

    /// <summary><c>gh.add_label(number, label)</c>; throws <see cref="AiflowError"/> when the label is not set.</summary>
    void AddLabel(int number, string label);
}

/// <summary>Approving a plan and the planner's open questions (<c>approve_plan</c>, <c>plan_questions</c> of <c>aiflow_core.py</c>).</summary>
public static partial class PlanApproval
{
    /// <summary>
    /// <c>approve_plan</c>: approves the plan of the task, a label on its PR. Returns the PR number. A plan with
    /// amendments not in it yet, or with open questions of the planner, is refused. <paramref name="checkOnly"/> only
    /// checks (the approval waits for the queue pass and can be taken back until then).
    /// </summary>
    public static int ApprovePlan(Store store, string tid, IPlanGh gh, bool checkOnly = false)
    {
        var t = store.Task(tid);
        if (t is null || !JsonRead.Truthy(t["pr"]) || JsonRead.Int(t["pr"]) is not { } number)
        {
            throw new AiflowError(Lang.L($"у задачи {tid} нет PR с планом", $"task {tid} has no PR with a plan"));
        }

        var pr = (int)number;
        var waits = Amendments.Unplanned(t);
        if (waits.Count > 0)
        {
            var numbers = Amendments.Numbers(waits);
            throw new AiflowError(Lang.L(
                $"план нельзя одобрить: в нём ещё нет вашего дополнения {numbers} — "
                + "планировщик вносит его. Одобрите, когда придёт сообщение, что план готов",
                $"the plan cannot be approved: it does not have your amendment {numbers} yet, "
                + "the planner is adding it. Approve it when the message comes that the plan is ready"));
        }

        var qs = PlanQuestions(JsonRead.AsString(gh.Pr(pr, "body")["body"]));
        if (qs.Count > 0)
        {
            throw new AiflowError(Lang.L(
                    "план нельзя одобрить: у планировщика есть вопросы без ответа. Ответьте в PR #"
                    + $"{pr} или в чате задачи (можно «реши сам»), и одобрите, когда он внесёт ответы в план:\n",
                    "the plan cannot be approved: the planner has questions without an answer. Answer in PR #"
                    + $"{pr} or in the task chat (\"decide yourself\" is fine), and approve the plan when the "
                    + "planner adds the answers to it:\n")
                + string.Join("\n", qs.Select((q, i) => $"  {i + 1}. {q}")));
        }

        if (!checkOnly)
        {
            gh.AddLabel(pr, JsonRead.Str((store.Config()["labels"] as JsonObject)?["approved"]));
        }

        return pr;
    }

    /// <summary>
    /// <c>plan_questions</c>: the planner's open questions to the user: the list items of the "## Open questions"
    /// section of the plan (the PR description). An item checked <c>[x]</c> is closed; "none", "нет", "n/a" are no
    /// question. No section or an empty one — no questions.
    /// </summary>
    public static List<string> PlanQuestions(string? body)
    {
        body ??= string.Empty;
        var m = QuestionsHeadingRegex().Match(body);
        if (!m.Success)
        {
            return [];
        }

        var rest = body[(m.Index + m.Length)..];
        var next = NextHeadingRegex().Match(rest);
        var items = new List<string>();
        string? cur = null;
        foreach (var line in TextTools.SplitLines(next.Success ? rest[..next.Index] : rest))
        {
            var item = ItemRegex().Match(line);
            if (item.Success)
            {
                if (cur is not null)
                {
                    items.Add(cur);
                }

                cur = item.Groups[1].Value.Trim();
            }
            else if (line.Trim().Length == 0)
            {
                if (cur is not null)
                {
                    items.Add(cur);
                }

                cur = null;
            }
            else if (cur is not null)
            {
                cur += " " + line.Trim(); // the item goes on on the next line
            }
        }

        if (cur is not null)
        {
            items.Add(cur);
        }

        var output = new List<string>();
        foreach (var raw in items)
        {
            if (CheckedRegex().IsMatch(raw))
            {
                continue;
            }

            var it = UncheckedRegex().Replace(raw, string.Empty, 1).Trim();
            if (it.Length > 0 && it.ToLowerInvariant().Trim(' ', '.', '—', '-') is not ("none" or "нет" or "n/a"))
            {
                output.Add(it);
            }
        }

        return output;
    }

    /// <summary><c>QUESTIONS_HEADING_RE</c>.</summary>
    [GeneratedRegex(@"^#{2,3}[ \t]+Open questions\b.*$",
        RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    public static partial Regex QuestionsHeadingRegex();

    [GeneratedRegex(@"^#{1,3}[ \t]", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex NextHeadingRegex();

    [GeneratedRegex(@"^\s{0,3}(?:[-*+]|\d+[.)])\s+(.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex ItemRegex();

    [GeneratedRegex(@"^\[[xX]\]", RegexOptions.CultureInvariant)]
    private static partial Regex CheckedRegex();

    [GeneratedRegex(@"^\[\s?\]\s*", RegexOptions.CultureInvariant)]
    private static partial Regex UncheckedRegex();
}
