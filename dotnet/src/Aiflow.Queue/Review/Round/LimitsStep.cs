using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Queue.Review;

/// <summary>The round limit, then the input of people that the worker has not answered yet.</summary>
internal static class LimitsStep
{
    public static void Run(RoundState state)
    {
        CheckRounds(state);
        state.Setup.Context.Round = state.Number;
        CheckHumanInput(state);
    }

    private static void CheckRounds(RoundState state)
    {
        var setup = state.Setup;

        // a merge of the base branch was needed (merge_conflict) and no review came after it: one round more, even past the
        // limit. The merge changes the diff, and without this round the approved PR stops at the limit
        if (setup.TaskId is { } tid
            && JsonRead.Int((AiflowJson.Read(RoundOutcome.MergeRoundPath(setup.Root, tid)) as JsonObject)?["reviews"]) is { } merged
            && state.Done <= merged)
        {
            state.MaxRounds = Math.Max(state.MaxRounds, merged + 1);
        }

        if (state.Done >= state.MaxRounds && state.Reused is null)
        {
            setup.LabelNeedsHuman();
            setup.Outcome.Finish("limit_reached", data: new JsonObject
            {
                ["rounds_done"] = state.Done,
                ["max_rounds"] = state.MaxRounds,
                ["message"] = Lang.L("лимит раундов исчерпан, PR помечен needs-human",
                    "the review round limit is used up, the PR is labeled needs-human"),
            });
        }
    }

    // The amendments are not checked here: the brief of the reviewer has them.
    private static void CheckHumanInput(RoundState state)
    {
        var setup = state.Setup;
        var human = ReviewTexts.HumanInput(state.Input, state.CommentsFloor, setup.Task, state.Login);
        if (human.Count == 0)
        {
            return;
        }

        setup.Context.Round = state.Done;
        const int repeats = ReviewRound.HumanInputRepeats;
        var key = JsonRead.Truthy(human[^1]["at"]) ? JsonRead.Str(human[^1]["at"]) : string.Empty;
        if (setup.TaskId is { } tid && MergeHelpers.BumpStreak(setup.Root, tid, "human_input", key) > repeats)
        {
            setup.Outcome.Error(Lang.L("комментарий человека возвращается исполнителю уже "
                + $"{repeats} раза, а ответа с <!-- ai-review-reply --> нет",
                $"the human comment went back to the worker {repeats} times, "
                + "and there is no reply with <!-- ai-review-reply -->"));
        }

        state.EndWithHumanInput(human, string.Empty, state.Done);
    }
}
