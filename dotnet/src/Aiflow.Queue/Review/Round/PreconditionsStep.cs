using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Queue.Review;

/// <summary>
/// The first step of a round: the PR is open, GitHub does not merge it by itself, the publisher may review it and the
/// queue is not paused. Then it reads what people wrote and the changes, and looks for an earlier approval of them.
/// </summary>
internal static class PreconditionsStep
{
    public static string AutoMergeStaysOn() => Lang.L(
        "не удалось выключить авто-мерж PR на GitHub: выключите его в PR и повторите задачу",
        "could not turn off the auto-merge of the PR on GitHub: turn it off in the PR and retry the task");

    public static RoundState Run(RoundSetup setup)
    {
        var r = setup.Runner;
        var login = r.GhRun(["api", "user", "--jq", ".login"]).Stdout.Trim(Reviewer.Whitespace);
        var view = r.GhJson("pr", "view", setup.PrText, "--json",
                "state,title,body,comments,headRefOid,author,autoMergeRequest") as JsonObject
            ?? throw new ReviewError("'NoneType' object has no attribute 'get'");
        if (JsonRead.AsString(view["state"]) != "OPEN")
        {
            setup.Outcome.Finish("already_closed", data: new JsonObject { ["state"] = view["state"]?.DeepClone() });
        }

        // GitHub must not merge the PR while it is reviewed: only the merge step of a round turns auto-merge on
        if (view["autoMergeRequest"] is not null && !MergeHelpers.AutoMergeOff(r, setup.Pr))
        {
            setup.Outcome.Error(AutoMergeStaysOn());
        }

        if (setup.Identity == "bot" && JsonRead.AsString((JsonRead.Or(view["author"], null) as JsonObject)?["login"]) == login)
        {
            setup.Outcome.Error(Lang.L("PR создан ботом — бот не может его одобрить. "
                + "Создавайте PR своим аккаунтом или переключите review_identity на self",
                "the PR is created by the bot, and the bot cannot approve it. "
                + "Create PRs with your account or switch review_identity to self"));
        }

        setup.EndIfPaused();

        var input = setup.ReadInput(login, view);
        var (diff, files, local, exact) = MergeHelpers.PrDiff(r, setup.Pr, setup.BaseBranch, JsonRead.AsString(view["headRefOid"]));
        var changes = new RoundChanges(diff, files, local, MergeHelpers.DiffLines(diff), setup.Seams.PatchId(r, exact));
        return new RoundState(setup, login, view, input, changes, EarlierApproval(setup, changes.PatchId));
    }

    // The same diff the reviewer has approved (after a merge of the base branch that moved ahead): no second review. The
    // approval must cover the amendments too: a new round has them in its brief. An approval of something else is deleted.
    private static ReviewApproval? EarlierApproval(RoundSetup setup, string? patchId)
    {
        if (setup.ApprovedFile is not { } file)
        {
            return null;
        }

        var record = ReviewApproval.Read(file);
        var lastAmendment = Amendments.Active(setup.FreshTask() ?? []).Select(a => JsonRead.Int(a["n"]) ?? long.MaxValue).DefaultIfEmpty(0).Max();
        if (record is not null && record.Covers(patchId, lastAmendment))
        {
            return record;
        }

        setup.DropApproval();
        return null;
    }
}
