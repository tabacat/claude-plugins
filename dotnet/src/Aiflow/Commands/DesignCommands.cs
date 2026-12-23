using System.Text.Json.Nodes;
using Aiflow.Core;
using static Aiflow.Core.Lang;

namespace Aiflow.Commands;

/// <summary>
/// What the commands of the sessions check for the stage "interface design" (<see cref="DesignStage"/>): the reports
/// that begin and end it, and the only process that <c>aiflow serve</c> runs during it.
/// </summary>
public static class DesignCommands
{
    private const int GitTimeout = 60;

    /// <summary>
    /// Refuses a report that the queue could not act on, while the session is still there to correct it: <c>design</c>
    /// when the task cannot go to the stage, <c>designed</c> without the note or with work that the planner would lose.
    /// </summary>
    public static void CheckReport(CliContext c, string id, string role, string status, string details)
    {
        if (role == DesignStage.Role && status is not ("designed" or "blocked" or "error"))
        {
            throw new AiflowError(L($"дизайнер отправляет designed, blocked или error, а не {status}",
                $"the designer reports designed, blocked or error, not {status}"));
        }

        if (status == "design")
        {
            var store = c.Store(c.Root);
            var t = store.Task(id) ?? throw new AiflowError(L($"нет задачи {id}", $"no task {id}"));
            var why = role == "planner" ? DesignStage.Refusal(store.Config(), t) : L("design отправляет только планировщик", "only the planner reports design");
            if (why is not null)
            {
                throw new AiflowError(L("отчёт design не принят: ", "the report design is refused: ") + why);
            }
        }

        if (status == "designed")
        {
            if (role != DesignStage.Role)
            {
                throw new AiflowError(L("designed отправляет только дизайнер", "only the designer reports designed"));
            }

            if (details.Trim().Length == 0)
            {
                throw new AiflowError(L("нужен --details-file с запиской планировщику: что решено, что отвергнуто, что осталось подключить",
                    "--details-file is needed, the note for the planner: what is decided, rejected and left to connect"));
            }

            CheckBranch(c, id);
        }
    }

    /// <summary>
    /// The task in the design stage whose rules a call of <c>aiflow serve</c> obeys: the given one, or the one whose
    /// worktree the command is called from. Null: neither is in the stage.
    /// </summary>
    public static JsonObject? ServeTask(Store store, JsonObject given, string cwd)
    {
        if (InStage(given))
        {
            return given;
        }

        var here = RealPath.Resolve(cwd);
        return store.Tasks().FirstOrDefault(t => InStage(t) && Events.TaskDirs(store, t).Any(d => RealPath.Inside(here, d)));
    }

    /// <summary>The preview that <c>aiflow serve</c> runs for a task in the stage; every other call is refused.</summary>
    public static (string Command, string Cwd) Preview(CliContext c, Store store, JsonObject stage, string tid, bool hasCommand)
    {
        var id = JsonRead.Str(stage["id"]);
        var name = c.Args.Str("name");
        if (tid != id || hasCommand || !string.IsNullOrEmpty(c.Args.Str("dir")) || (name is not null && name != DesignStage.PreviewName))
        {
            throw new AiflowError(L(
                $"задача {id} — на этапе «дизайн интерфейса»: aiflow serve запускает только предпросмотр проекта, без команды, --dir и --name. Нужный вызов: aiflow serve {id}",
                $"task {id} is at the stage \"interface design\": aiflow serve runs only the project preview, without a command, --dir and --name. The correct call: aiflow serve {id}"));
        }

        var cfg = store.Config();
        if (!DesignStage.Available(cfg))
        {
            throw new AiflowError(DesignStage.NoPreviewText());
        }

        var tree = Path.Combine(store.Root, ".claude", "worktrees", id);
        var cwd = Path.GetFullPath(Path.Combine(tree, DesignStage.Dir(cfg)));
        return DesignStage.IsInnerDir(DesignStage.Dir(cfg)) && Directory.Exists(cwd)
            ? (DesignStage.Command(cfg), cwd)
            : throw new AiflowError(L($"папки предпросмотра нет в рабочей копии задачи: {cwd} (ui_preview.dir)",
                $"the worktree of the task has no preview folder: {cwd} (ui_preview.dir)"));
    }

    private static bool InStage(JsonObject t) => JsonRead.AsString(t["state"]) == DesignStage.State;

    // the planner starts from the branch: a commit elsewhere or a change without a commit is lost for it
    private static void CheckBranch(CliContext c, string id)
    {
        var cwd = c.Seams.CurrentDirectory();
        var branch = Git(c, cwd, "branch", "--show-current");
        if (branch != $"ai/{id}")
        {
            var where = branch.Length > 0 ? branch : L("без ветки", "no branch");
            throw new AiflowError(L(
                $"рабочая копия не на ветке ai/{id} ({where}): планировщик не увидит дизайн. Переключитесь на неё, перенесите коммиты и отправьте отчёт снова",
                $"the worktree is not on the branch ai/{id} ({where}): the planner would not see the design. Switch to it, bring the commits and report again"));
        }

        var changes = Git(c, cwd, "status", "--porcelain");
        if (changes.Length > 0)
        {
            var files = string.Join(", ", changes.Split('\n').Take(5).Select(x => x.Trim()));
            throw new AiflowError(L($"есть изменения без коммита ({files}): закоммитьте или уберите их и отправьте отчёт снова",
                $"there are changes without a commit ({files}): commit or remove them and report again"));
        }
    }

    private static string Git(CliContext c, string cwd, params string[] args)
    {
        var p = c.Seams.RunProcess(["git", .. args], cwd, GitTimeout, null);
        return p.ExitCode == 0
            ? p.Stdout.Trim()
            : throw new AiflowError($"git {args[0]}: {(p.Stderr.Trim().Length > 0 ? p.Stderr : p.Stdout).Trim()}");
    }
}
