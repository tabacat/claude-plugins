using System.ComponentModel;
using System.Text.Json.Nodes;
using Aiflow.Core;
using P = Aiflow.Queue.Prompts.Prompts;

namespace Aiflow.Queue.Dispatch;

/// <summary>
/// The stage "interface design" (<see cref="DesignStage"/>) before the planner: the designer draws the interface with
/// the user in the task branch, then a new planner session starts with the note of the designer.
/// </summary>
public partial class Dispatcher
{
    /// <summary>The counter in <c>auto_resumed</c>: a new designer in place of a lost one.</summary>
    private const string NewDesigner = "designer_new";

    /// <summary>The planner's report <c>design</c> that this pass has not read yet; null otherwise.</summary>
    private JsonObject? DesignReport(JsonObject t) =>
        JsonRead.AsString((Store.Report(JsonRead.Str(t["id"])) as JsonObject)?["status"]) == "design" ? NewReport(t, "planner") : null;

    /// <summary>
    /// The user asked the planner for the interface design: its session ends, what it found is kept, and the task waits
    /// for the start of the designer. A PR with a plan stays open. The command checked the report already; the settings
    /// or the task can be different now, and then the planner is told to go on without the design.
    /// </summary>
    private void ToDesign(JsonObject t, JsonObject rep)
    {
        var id = JsonRead.Str(t["id"]);
        if (DesignStage.Refusal(Cfg, t) is { } why)
        {
            if (HeldWake(t, "planner"))
            {
                Unread(t);
                return;
            }

            Store.Log(id, new JsonObject { ["report_rejected"] = why });
            Emit(t, "report_rejected", Lang.L($"{id}: этап дизайна не начат — {why}", $"{id}: the design stage did not start: {why}"),
                key: $"rejected:{JsonRead.Str(rep["rid"])}");
            if (Wake(t, "planner", $"The report design for task {id} was refused: {why}. Tell the user and go on without the "
                + "interface design stage, by your instructions.", why: "report"))
            {
                Touch(t, "planner");
            }
            else
            {
                ToHuman(t, why, "session");
            }

            return;
        }

        t["kind"] = "task";
        t[TaskKeys.Design] = true;
        t.Remove(TaskKeys.DesignDoneAt);
        if (ReportText(rep) is { Length: > 0 } found)
        {
            t[TaskKeys.DesignBrief] = found;
        }

        // the new planner assesses the task again; an old plan does not wait for an approval any more
        foreach (var key in new[]
        {
            "route", "route_note", "answer", "revising", "complexity", "waits", "plan_check", "plan_owed", "plan_questions", "plan_at",
        })
        {
            t.Remove(key);
        }

        StopSession(Cur(t, "planner"));
        SetState(t, "new", Lang.L("в дизайн интерфейса", "to the interface design"));
        Emit(t, "session", Lang.L($"{id}: сначала дизайн интерфейса — сессия дизайнера скоро начнётся",
            $"{id}: the interface design comes first — the designer session starts shortly"), key: $"to_design:{JsonRead.Str(rep["rid"])}");
    }

    /// <summary>
    /// The task asked for the design, and the project has no <c>ui_preview</c> any more: it goes the usual way, and the
    /// user is told why.
    /// </summary>
    private void DropDesign(JsonObject t)
    {
        var id = JsonRead.Str(t["id"]);
        t.Remove(TaskKeys.Design);
        Emit(t, "error", Lang.L($"{id}: дизайна интерфейса не будет, задача идёт сразу к планировщику — {DesignStage.NoPreviewText()}",
            $"{id}: no interface design, the task goes straight to the planner: {DesignStage.NoPreviewText()}"));
        Store.SaveTask(t);
    }

    /// <summary>Starts the designer of the task. It waits for the user, so it holds no concurrency slot.</summary>
    private void StartDesigner(JsonObject t)
    {
        var (model, effort) = Models.DesignerChoice(Cfg, t);
        if (HeldLaunch(t, DesignStage.Role, model))
        {
            return;
        }

        if (Launch(t, DesignStage.Role, P.DesignerPrompt(Store, t, Cfg), model, effort))
        {
            t.Remove("retry_pending");
            t.Remove("deps_wait_merge");
            P.MarkDelivered(t, "launch", _clock);
            SetState(t, DesignStage.State);
            KeepOnlyPreview(t);
        }

        Store.SaveTask(t);
    }

    /// <summary>The designer's reports and the state of its session.</summary>
    public void AdvDesigning(JsonObject t)
    {
        var id = JsonRead.Str(t["id"]);
        var rep = NewReport(t, DesignStage.Role);
        var status = JsonRead.AsString(rep?["status"]);
        if (status == "designed")
        {
            t[TaskKeys.DesignNotes] = ReportText(rep!);
            t[TaskKeys.DesignDoneAt] = Iso();
            t.Remove("waits");
            StopSession(Cur(t, DesignStage.Role));
            SetState(t, "new", Lang.L("дизайн готов", "the design is ready"));
            Emit(t, "session", Lang.L($"{id}: дизайн интерфейса готов — задача идёт к планировщику",
                $"{id}: the interface design is ready — the task goes to the planner"), key: $"designed:{JsonRead.Str(rep!["rid"])}");
            return;
        }

        if (status is "error" or "blocked")
        {
            var summary = JsonRead.AsString(JsonRead.Or(rep!["summary"], null)) ?? string.Empty;
            ToHuman(t, summary.Length > 0 ? summary : Lang.L("дизайнер сообщил о проблеме", "the designer reported a problem"), "asks");
            return;
        }

        WatchSession(t, DesignStage.Role, Lang.L("сессия дизайнера завершилась, а дизайн не готов",
            "the designer session ended before the design was ready"));
    }

    /// <summary>
    /// The session of the designer cannot go on: a new one continues from the branch, once until a human retries. True:
    /// it starts in this pass or the next one.
    /// </summary>
    private bool DesignerAnew(JsonObject t, string why)
    {
        if (!NewDesignerLeft(t))
        {
            return false;
        }

        SetDefaultObject(t, "auto_resumed")[NewDesigner] = 1;
        var id = JsonRead.Str(t["id"]);
        StopSession(Cur(t, DesignStage.Role));
        SetState(t, "new", why);
        Emit(t, "resumed", Lang.L($"{id}: сессию дизайнера не продолжить ({why}) — новая продолжит с ветки задачи",
            $"{id}: the designer session cannot go on ({why}) — a new one continues from the task branch"), key: $"designer_new:{Iso()}");
        return true;
    }

    private static bool NewDesignerLeft(JsonObject t) => Count(t["auto_resumed"] as JsonObject, NewDesigner) == 0;

    // the stage shows only the preview: a server that a planner started before it would show another state of the code
    private void KeepOnlyPreview(JsonObject t)
    {
        var id = JsonRead.Str(t["id"]);
        try
        {
            foreach (var name in ServeFile.Entries(Store, id).Select(x => x.Key).Where(n => n != DesignStage.PreviewName).ToList())
            {
                ServeProcesses.Stop(Store, id, name);
            }
        }
        catch (Exception e) when (e is AiflowError or IOException or UnauthorizedAccessException or Win32Exception)
        {
            Store.Log(id, new JsonObject { ["serve_error"] = e.Message });
        }
    }

    // the summary and the details of a report, one after another
    private static string ReportText(JsonObject rep) =>
        string.Join("\n\n", new[] { rep["summary"], rep["details"] }.Where(JsonRead.Truthy).Select(x => JsonRead.Str(x).Trim())
            .Where(x => x.Length > 0));

    // stops the session of the entry when it is there; its conversation stays
    private void StopSession(JsonObject? e)
    {
        if (e is not null && SState(e) is "working" or "done" or "blocked" && Clis.Of(JsonRead.Str(e["id"])).Stop(JsonRead.Str(e["id"]))
            && Sessions.TryGetValue(JsonRead.Str(e["id"]), out var s))
        {
            s["state"] = "stopped";
        }
    }
}
