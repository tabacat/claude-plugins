using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Queue.Prompts;

public static partial class Prompts
{
    /// <summary>
    /// The first message of the designer (the stage <see cref="DesignStage"/>): the task, the branch, the preview of the
    /// project, and what an earlier planner or designer left.
    /// </summary>
    public static string DesignerPrompt(Store store, JsonObject t, JsonObject cfg)
    {
        var tid = JsonRead.Str(t["id"]);
        var bb = JsonRead.Str(cfg["base_branch"]);
        var brief = StrOr(t[TaskKeys.DesignBrief]).Trim();
        var earlier = StrOr(t[TaskKeys.DesignNotes]).Trim();
        var pr = JsonRead.Str(t["pr"]);
        return WithSearchRule(
            $"aiflow interface design {tid}: {Get(t, "title")}\n"
            + TaskText(store, t) + UserMessageNote(t)
            + "You are the designer: draw the interface of this task together with the user, before anyone plans it. After you "
            + "a planner checks the data and plans the work, and a worker connects your components.\n"
            + $"Base branch: {bb}. Task branch: ai/{tid}. The session starts without a branch (a detached HEAD). Before the first "
            + $"edit run git fetch origin and git branch --list ai/{tid}. If the branch does not exist: git switch -c ai/{tid} "
            + $"origin/{bb}. If it exists: git switch ai/{tid}, read git log and git status and go on from the work that is there.\n"
            + PreviewNote(tid, cfg) + DepsNote(store, t).TrimStart('\n') + ProtectedNote(t, cfg)
            + (JsonRead.Truthy(t["pr"])
                ? $"The task already has PR #{pr} from this branch, with an earlier plan. Do not change its description. Push your "
                  + "commits to it when the user accepts the design.\n"
                : "The task has no PR: do not open one and do not push.\n")
            + (brief.Length > 0 ? $"The planner looked at the task first. What it found:\n\n{brief}\n\n" : string.Empty)
            + (earlier.Length > 0 ? $"An earlier designer already worked on this task. Its note:\n\n{earlier}\n\n" : string.Empty)
            + AllAmendments(t, "\n\n")
            + "Draw the first version now, show it in the preview, tell the user what is ready and where to look, and end your "
            + "turn: the user replies in this session. When the user says that the design is ready, commit and run "
            + $"aiflow report {tid} --role designer --status designed --summary \"<one line>\" --details-file <note for the "
            + "planner>, as in your instructions (section \"Finish\").",
            cfg);
    }

    /// <summary>
    /// For the planner: what the design stage left. A planner that sent the task to the design found something before
    /// (<c>design_brief</c>); the designer left commits in the branch and a note. Empty when the task never had the stage.
    /// </summary>
    public static string PlannerDesignNote(JsonObject t)
    {
        var tid = JsonRead.Str(t["id"]);
        var brief = StrOr(t[TaskKeys.DesignBrief]).Trim();
        var done = DesignStage.Done(t);
        if (!done && brief.Length == 0)
        {
            return string.Empty;
        }

        return (done
                ? "The interface of this task is already designed with the user. The branch "
                  + $"ai/{tid} exists and has the design commits: real components with example data. Keep these commits: do not "
                  + "create the branch again and do not start it from the base branch; aiflow start-pr takes the branch as it is. "
                  + "Obey the section \"After the interface design\" of your instructions. The designer's note:\n\n"
                  + $"{StrOr(t[TaskKeys.DesignNotes]).Trim()}\n\n"
                : string.Empty)
            + (brief.Length > 0 ? $"An earlier planner session of this task already found:\n\n{brief}\n\n" : string.Empty)
            + (JsonRead.Truthy(t["pr"])
                ? $"The task already has PR #{JsonRead.Str(t["pr"])} with an earlier plan. Do not open a new one: read its "
                  + "comments, then put the new plan into its description.\n"
                : string.Empty);
    }

    /// <summary>For the worker: the design commits of the branch stay. Empty when the task had no design stage.</summary>
    public static string WorkerDesignNote(JsonObject t) => DesignStage.Done(t)
        ? $"The branch ai/{JsonRead.Str(t["id"])} already exists and has the commits of the interface design that the user accepted: "
          + "connect these components, do not make them again and do not start the branch from the base branch. The designer's "
          + $"note:\n\n{StrOr(t[TaskKeys.DesignNotes]).Trim()}\n\n"
        : string.Empty;

    /// <summary>
    /// Every amendment of the task, for a session that is not the one that got the earlier ones: with
    /// <paramref name="end"/> after the list. Empty when there are none.
    /// </summary>
    public static string AllAmendments(JsonObject t, string end = "")
    {
        var items = Amendments.Active(t).ToList();
        return items.Count == 0
            ? string.Empty
            : "\n\nUser amendments to the task (a part of the task, equal to its text; an earlier session may have done some of "
              + "them already, see the branch):\n\n" + AmendList(items) + end;
    }

    // the preview is the only process of the stage: the designer needs no other server and no other command
    private static string PreviewNote(string tid, JsonObject cfg)
    {
        var notes = DesignStage.Notes(cfg);
        var dir = DesignStage.Dir(cfg);
        return $"The preview of the interface: aiflow serve {tid} (nothing after the id). It runs the project command "
            + $"`{DesignStage.Command(cfg)}`{(dir.Length > 0 ? $" in {dir}" : string.Empty)}, prints the address and keeps the "
            + "process; the same command again restarts it. --list shows it, --stop stops it. aiflow refuses any other command at "
            + "this stage: do not start the application, its servers or a preview of your own.\n"
            + (notes.Length > 0 ? $"The project says about the preview: {notes}\n" : string.Empty);
    }
}
