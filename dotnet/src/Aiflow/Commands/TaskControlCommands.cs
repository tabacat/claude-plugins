using Aiflow.Core;
using Aiflow.Queue;
using Aiflow.Queue.Prompts;
using Aiflow.Tools;
using static Aiflow.Core.Lang;

namespace Aiflow.Commands;

/// <summary><c>aiflow cancel</c>, <c>allow-path</c> and <c>attach</c> (<c>cmd_cancel</c>, <c>cmd_allow_path</c>, <c>cmd_attach</c>).</summary>
public static class TaskControlCommands
{
    /// <summary><c>cmd_cancel</c>: the ids are grouped by project ("project/id" is a task of a neighbour).</summary>
    public static int Cancel(CliContext c)
    {
        var here = c.Store(c.Root);
        var ids = c.Args.List("ids")!;
        var groups = new List<(Store Store, List<string> Ids)>();
        foreach (var reference in ids)
        {
            var (st, tid) = Prompts.TaskRef(here, reference);
            var i = groups.FindIndex(g => g.Store.Root == st.Root);
            if (i < 0)
            {
                groups.Add((st, [tid]));
            }
            else
            {
                groups[i].Ids.Add(tid);
            }
        }

        var warnings = new List<string>();
        var cancelled = new List<string>();
        // "project/id" of every task cancelled in this run: an earlier group can cancel a task of a later one as its
        // dependent, and the later group then skips it instead of failing with "already cancelled"
        var done = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (st, given) in groups)
        {
            var name = ProjectName(st.Root);
            var list = given.Where(id => !done.Contains($"{name}/{id}")).ToList();
            if (list.Count == 0)
            {
                continue;
            }

            var r = TaskControl.CancelTasks(st, list, () => ClaudeOf(c, st.Root), () => GhOf(c, st.Root),
                closePr: !c.Args.Flag("keep_pr"), clock: c.Clock, withDependents: c.Args.Flag("with_dependents"),
                claudeAt: root => ClaudeOf(c, root), ghAt: root => GhOf(c, root));
            warnings.AddRange(r.Warnings);
            // a task of another group is named with its project, as it was given
            var prefix = st.Root == here.Root ? string.Empty : name + "/";
            cancelled.AddRange(r.Cancelled.Select(id => id.Contains('/') ? id : prefix + id));
            foreach (var id in r.Cancelled)
            {
                done.Add(id.Contains('/') ? id : $"{name}/{id}");
            }

            c.PokeOwner(st);
        }

        foreach (var w in warnings)
        {
            c.Print(L("Внимание: ", "Warning: ") + w);
        }

        c.Print(L("Сняты: ", "Cancelled: ") + string.Join(", ", cancelled.Distinct(StringComparer.Ordinal)));
        return 0;
    }

    /// <summary><c>cmd_allow_path</c>.</summary>
    public static int AllowPath(CliContext c)
    {
        var id = c.Args.Str("id")!;
        var (store, tid) = Prompts.TaskRef(c.Store(c.Root), id);
        TaskControl.AllowPaths(store, tid, c.Args.List("paths")!, cmd => TickCommand.QueueOrApply(c, store, cmd), c.Clock);
        var t = store.Task(tid) ?? [];
        var allowed = (Py.Or(t["allowed_protected_paths"], null) as System.Text.Json.Nodes.JsonArray ?? []).Select(Py.Str);
        c.Print(L($"{id}: разрешены ", $"{id}: allowed: ") + string.Join(", ", allowed)
            + (Py.AsString(t["state"]) != "needs_human" || Py.Truthy(t["retry_requested"])
                ? L(" — задача продолжит работу.", ". The task continues.")
                : string.Empty));
        return 0;
    }

    /// <summary><c>cmd_attach</c>: copies the files to the task folder and amends the task with their paths.</summary>
    public static int Attach(CliContext c)
    {
        var id = c.Args.Str("id")!;
        var (store, tid) = Prompts.TaskRef(c.Store(c.Root), id);
        var files = new List<(string Name, byte[] Data)>();
        foreach (var f in c.Args.List("files")!)
        {
            var p = c.FilePath(f);
            if (!File.Exists(p))
            {
                throw new AiflowError(L($"нет файла {f}", $"no file {f}"));
            }

            files.Add((Path.GetFileName(p), File.ReadAllBytes(p)));
        }

        var paths = TaskControl.AttachFiles(store, tid, files, c.Args.Str("note") ?? string.Empty);
        if (!CliContext.MonitorRuns(store))
        {
            foreach (var ev in TickCommand.RunTickNow(c, store))
            {
                c.Print(Py.Str(ev["text"]));
            }
        }
        else
        {
            c.Seams.Service.Poke(store.Root);
        }

        c.Print(L($"{id}: приложено файлов — {paths.Count}, их пути получит сессия задачи:",
            $"{id}: {paths.Count} files attached; the task session gets their paths:"));
        foreach (var p in paths)
        {
            c.Print($"  {p}");
        }

        return 0;
    }

    private static string ProjectName(string root) => Path.GetFileName(Path.TrimEndingDirectorySeparator(root));

    private static IClaude ClaudeOf(CliContext c, string root) => c.Seams.Claude?.Invoke(root) ?? Claude.Create(root);

    private static IGh GhOf(CliContext c, string root) => c.Seams.Gh?.Invoke(root) ?? GH.Create(root);
}
