using Aiflow.Core;
using static Aiflow.Core.Lang;

namespace Aiflow.Args;

/// <summary>
/// The parser of <c>main()</c> of <c>aiflow.py</c>: every sub-command with its arguments and help texts, in the order
/// of Python (the order is the order of the help and of the <c>{…}</c> list). Texts follow the language of
/// <see cref="Lang"/> at the moment the parser is built.
/// </summary>
public static class AiflowArgs
{
    private const string S = ArgParser.Suppress;

    private static string HarnessNames => string.Join(", ", new Service.Harness.Harnesses(new Service.Harness.HarnessEnv()).Known);

    public static ArgParser Build()
    {
        var ap = new ArgParser("aiflow", L("Очередь задач для фоновых сессий Claude Code", "A task queue for background Claude Code sessions"));
        ap.Add("--version", kind: ArgKind.Version, help: "show program's version number and exit", version: $"aiflow {BuildInfo.Current}");
        var sub = ap.AddSubparsers("cmd", required: true);
        ap.AddParser(sub, "init", L("подготовить репозиторий", "set up the repository"));
        var d = ap.AddParser(sub, "doctor", L("проверить среду", "check the environment"));
        d.Add("--quick", kind: ArgKind.StoreTrue);
        d.Add("--hook", kind: ArgKind.StoreTrue, help: S);
        d.Add("--min-version", S, dest: "min_version");
        var ge = ap.AddParser(sub, "gh-env", S);
        ge.Add("--hook", kind: ArgKind.StoreTrue);
        var e = ap.AddParser(sub, "enqueue", L("поставить задачи в очередь (JSON со stdin)", "queue tasks (JSON on stdin)"));
        e.Add("file", nargs: Nargs.Optional);
        e.Add("--separate", kind: ArgKind.StoreTrue,
            help: L("несколько задач за один вызов: пользователь просил раздельно или это отдельные фичи", "several tasks in one call: the user asked for separate tasks, or they are separate features"));
        e.Add("--project", L("поставить в другой проект службы (имя папки репозитория)", "queue in another project of the service (the repository folder name)"));
        e.Add("--then", L("задача этого проекта, которая подождёт поставленные", "a task of this project that waits for the queued ones"), metavar: "ID");
        e.Add("--split-of", L("поставленные задачи — остальные части задачи ID, которую пользователь решил разбить", "the queued tasks are the other parts of the task ID that the user decided to split"),
            metavar: "ID", dest: "split_of");
        e.Add("--goal", L("задачи цели ID (их ставит сессия цели): круг цели, планы одобряет очередь",
            "tasks of the goal ID (its session queues them): a round of the goal, the queue approves the plans"), metavar: "ID");
        e.Add("--no-wait", kind: ArgKind.StoreTrue, dest: "no_wait",
            help: L("не ускорять очередь и не ждать запуска сессий планировщика", "do not hurry the queue and do not wait for the planner sessions"));
        e.Add("--title", L("с --split-of: новое название задачи ID — того, что осталось в ней как первая часть", "with --split-of: the new title of the task ID, for what stays in it as the first part"));
        var af = ap.AddParser(sub, "after", L("поставить задачу после другой: id или проект/id", "make a task wait for another: id or project/id"));
        af.Add("id");
        af.Add("dep");
        af.Add("--remove", L("убрать зависимость", "remove the dependency"), ArgKind.StoreTrue);
        var r = ap.AddParser(sub, "report", L("отчёт сессии", "session report"));
        r.Add("id");
        r.Add("--role", required: true, choices: ["planner", "worker"]);
        r.Add("--status", required: true,
            choices: ["plan_ready", "delegate", "self_execute", "started", "answered", "session", "round", "ready_for_review", "done", "approved", "limit_reached", "error", "blocked"]);
        r.Add("--pr", type: ArgType.Int);
        r.Add("--complexity", L("оценка реализации (планировщик): trivial — только с delegate", "implementation estimate (planner): trivial only with delegate"),
            choices: ["trivial", "simple", "complex"]);
        r.Add("--summary");
        r.Add("--details-file");
        r.Add("--model", L("модель интерактивной сессии (со --status session), если пользователь её назвал",
            "the model of the interactive session (with --status session), if the user named it"));
        r.Add("--effort", L("effort интерактивной сессии (со --status session)", "the effort of the interactive session (with --status session)"));
        var s = ap.AddParser(sub, "status", L("состояние очереди", "queue state"));
        s.Add("--json", kind: ArgKind.StoreTrue);
        s.Add("--project", L("очередь другого проекта службы (имя из aiflow projects)", "the queue of another project of the service (a name from aiflow projects)"));
        s.Add("--intake-rules", S, ArgKind.StoreTrue);
        var sts = ap.AddParser(sub, "stats", L("статистика: причины ухода к человеку, раунды ревью, время по стадиям, цена", "statistics: why tasks went to a human, review rounds, time by stage, cost"));
        sts.Add("--days", L("задачи, созданные за столько дней; 0 — за всё время", "tasks created in this many days; 0 for all time"),
            type: ArgType.Int, @default: (long)Aiflow.View.Stats.DefaultDays);
        sts.Add("--json", kind: ArgKind.StoreTrue);
        ap.AddParser(sub, "tick", L("один проход", "one pass"));
        var rn = ap.AddParser(sub, "run", L("монитор плагина: поднять службу и пересказывать события проекта", "plugin monitor: start the service and relay the project events"));
        rn.Add("--events", kind: ArgKind.StoreTrue);
        rn.Add("--detach", S, ArgKind.StoreTrue);
        var sv = ap.AddParser(sub, "service", S);
        sv.Add("--spawn", kind: ArgKind.StoreTrue);
        var up = ap.AddParser(sub, "up", L("запустить службу (все проекты и панель), добавить в неё текущий проект", "start the service (all projects and the panel), add the current project to it"));
        up.Add("--open", L("открыть панель", "open the panel"), ArgKind.StoreTrue);
        up.Add("--foreground", L("служба в этом терминале", "run the service in this terminal"), ArgKind.StoreTrue);
        up.Add("--autostart", L("запускать службу при входе в систему", "start the service at sign-in"), ArgKind.StoreTrue, noneDefault: true);
        up.Add("--no-autostart", L("выключить автозапуск", "turn off start at sign-in"), ArgKind.StoreFalse, dest: "autostart");
        var url = ap.AddParser(sub, "url", S);
        url.Add("url");
        var app = ap.AddParser(sub, "app", L("aiflow как приложение: автозапуск службы и установка панели приложением (PWA)", "aiflow as an app: start the service at sign-in and install the panel as an app (PWA)"));
        app.Add("--remove", L("выключить автозапуск", "turn off start at sign-in"), ArgKind.StoreTrue);
        app.Add("--no-open", L("не открывать окно панели", "do not open the panel window"), ArgKind.StoreTrue);
        var dn = ap.AddParser(sub, "down", L("остановить службу", "stop the service"));
        dn.Add("--no-autostart", L("и выключить автозапуск", "and turn off start at sign-in"), ArgKind.StoreTrue);
        ap.AddParser(sub, "projects", L("проекты службы", "projects of the service"));
        var fg = ap.AddParser(sub, "forget", L("убрать проект из службы", "remove a project from the service"));
        fg.Add("path", nargs: Nargs.Optional);
        var p = ap.AddParser(sub, "pause");
        p.Add("reason", nargs: Nargs.Optional);
        var rs = ap.AddParser(sub, "resume");
        rs.Add("--red", L("продолжить ревью и мерж при красной базовой ветке", "continue review and merge though the base branch is red"), ArgKind.StoreTrue);
        ap.AddParser(sub, "fix-base", L("поставить задачу на починку красной базовой ветки", "add a task that fixes the red base branch"));
        var hd = ap.AddParser(sub, "hold", L("поставить задачу на паузу", "pause one task"));
        hd.Add("id");
        hd.Add("--reason");
        var uh = ap.AddParser(sub, "unhold", L("снять задачу с паузы", "resume a paused task"));
        uh.Add("id");
        var rt = ap.AddParser(sub, "retry");
        rt.Add("id");
        var al = ap.AddParser(sub, "allow-path", L("разрешить задаче менять защищённые пути (только человек)", "allow a task to change protected paths (a human only)"));
        al.Add("id");
        al.Add("paths", L("glob относительно корня, например 'src/*/Migrations/**'", "a glob relative to the root, for example 'src/*/Migrations/**'"), nargs: Nargs.OneOrMore);
        var am = ap.AddParser(sub, "amend", L("дополнить идущую задачу: правку получит её текущая сессия", "amend a running task: its current session gets the change"));
        am.Add("id");
        am.Add("text", nargs: Nargs.ZeroOrMore);
        am.Add("--file", L("файл с текстом дополнения; - — stdin", "file with the amendment text; - for stdin"));
        am.Add("--moved", L("номера дополнений (1,2), вынесенных в другую задачу: они больше не часть этой; нужен --to",
            "numbers of amendments (1,2) moved to another task: no longer a part of this one; needs --to"));
        am.Add("--to", L("задача (id или проект/id), в которую вынесены дополнения", "the task (id or project/id) the amendments are moved to"));
        var nt = ap.AddParser(sub, "notify", L("внешнее событие → сессия задачи (как дополнение); задачу находит по признакам",
            "an external event → the task session (as an amendment); finds the task by hints"));
        nt.Add("text", nargs: Nargs.ZeroOrMore);
        nt.Add("--file", L("файл с текстом; - — stdin", "file with the text; - for stdin"));
        nt.Add("--task", L("id задачи", "task id"));
        nt.Add("--project", L("проект (папка или имя), если id задачи не уникален", "project (folder or name) when the task id is not unique"));
        nt.Add("--path", L("файл или папка внутри worktree задачи; по умолчанию текущая папка", "a file or folder inside the task worktree; the current folder by default"));
        nt.Add("--port", L("порт, который слушает aiflow serve задачи", "a port the aiflow serve process of the task listens on"), type: ArgType.Int);
        nt.Add("--branch", L("ветка ai/<id>", "branch ai/<id>"));
        nt.Add("--source", L("откуда событие", "where the event comes from"), @default: "notify");
        nt.Add("--key", L("id события в источнике: повтор с тем же source и key не доставляется",
            "the event id in its source: a repeat with the same source and key is not delivered"));
        nt.Add("--no-fallback", L("не отдавать единственной интерактивной задаче, если признаки не совпали",
            "do not fall back to the only interactive task when no hint matches"), ArgKind.StoreTrue);
        var md = ap.AddParser(sub, "model", L("задать задаче модель и effort планировщика и исполнителя", "set the planner and worker model and effort for a task"));
        md.Add("id");
        md.Add("--planner", L("модель планировщика: fable, opus, sonnet, haiku или полный id; default — как в проекте", "planner model: fable, opus, sonnet, haiku or a full id; default: as in the project"));
        md.Add("--planner-effort", L("effort планировщика: ", "planner effort: ") + string.Join(", ", Models.Efforts));
        md.Add("--worker", L("модель исполнителя", "worker model"));
        md.Add("--worker-effort", L("effort исполнителя", "worker effort"));
        var cn = ap.AddParser(sub, "cancel", L("снять задачи: остановить их сессии и закрыть PR", "cancel tasks: stop their sessions and close the PRs"));
        cn.Add("ids", nargs: Nargs.OneOrMore);
        cn.Add("--keep-pr", L("не закрывать PR", "do not close the PR"), ArgKind.StoreTrue);
        var apv = ap.AddParser(sub, "approve", L("одобрить план (метка plan-approved)", "approve the plan (label plan-approved)"));
        apv.Add("id");
        var rp = ap.AddParser(sub, "reply", L("ответить в тред ревью", "reply in a review thread"));
        rp.Add("--pr", type: ArgType.Int, required: true);
        rp.Add("--comment-id", required: true);
        rp.Add("--body-file", required: true);
        var rv = ap.AddParser(sub, "review", L("один раунд ревью PR", "one review round of a PR"));
        rv.Add("--pr", type: ArgType.Int, required: true);
        var sw = ap.AddParser(sub, "setup-worktree", S);
        sw.Add("--id", required: true);
        sw.Add("--dir", required: true);
        var at = ap.AddParser(sub, "attach", L("приложить файлы к задаче: копии в .aiflow/<id>/files, пути — её сессии",
            "attach files to a task: copies in .aiflow/<id>/files, the paths go to its session"));
        at.Add("id");
        at.Add("files", nargs: Nargs.OneOrMore);
        at.Add("--note", L("что это за файлы и что с ними делать", "what the files are and what to do with them"));
        var amg = ap.AddParser(sub, "after-merge", S);
        amg.Add("--id", required: true);
        amg.Add("--from", dest: "from_index", type: ArgType.Int, @default: 0L);
        var dw = ap.AddParser(sub, "drop-worktree", S);
        dw.Add("--id", required: true);
        dw.Add("--dir", required: true);
        var rvp = ap.AddParser(sub, "review-plan", S);
        rvp.Add("--pr", type: ArgType.Int, required: true);
        var serve = ap.AddParser(sub, "serve", L("долгий процесс задачи (dev-сервер): запускает и держит служба",
            "a long-running process of a task (dev server), kept by the service"));
        serve.Add("id");
        serve.Add("--name", L("имя процесса (dev)", "process name (dev)"));
        serve.Add("--port", type: ArgType.Int);
        serve.Add("--dir", L("папка (по умолчанию текущая)", "folder (the current one by default)"));
        serve.Add("--wait", type: ArgType.Float, @default: 60.0);
        serve.Add("--stop", kind: ArgKind.StoreTrue);
        serve.Add("--list", kind: ArgKind.StoreTrue);
        serve.Add("command", L("-- <команда>; {port} — свободный порт", "-- <command>; {port} is a free port"), nargs: Nargs.ZeroOrMore);
        ap.AddParser(sub, "intake-rules", S);
        var upd = ap.AddParser(sub, "update", L("обновить приложение aiflow до последнего выпуска", "update the aiflow app to the latest release"));
        upd.Add("--check", L("только проверить, есть ли новый выпуск", "only check whether there is a newer release"), ArgKind.StoreTrue);
        upd.Add("--harness", L("после приложения обновить и плагин этого харнесса (можно несколько раз): ", "after the app also update the plugin of this harness (repeatable): ")
            + HarnessNames, ArgKind.Append, metavar: "NAME");
        var pl = ap.AddParser(sub, "plugin", L("плагин aiflow в харнессе", "the aiflow plugin in a harness"));
        var pls = pl.AddSubparsers("plugin_cmd", required: true);
        var plu = pl.AddParser(pls, "update", L("обновить плагин до последней версии его маркетплейса", "update the plugin to the newest version of its marketplace"));
        plu.Add("--harness", L("харнесс (можно несколько раз): ", "the harness (repeatable): ") + HarnessNames, ArgKind.Append, metavar: "NAME");
        var mc = ap.AddParser(sub, "mcp", L("MCP-сервер aiflow для чата Claude (mcp --config — запись для конфига)",
            "the aiflow MCP server for the Claude chat (mcp --config prints the config entry)"));
        var mcs = mc.AddSubparsers("mcp_cmd", required: true);
        var mci = mc.AddParser(mcs, "install", L("добавить запись MCP aiflow в харнесс", "add the aiflow MCP entry to a harness"));
        mci.Add("--harness", L("харнесс (можно несколько раз): ", "the harness (repeatable): ") + HarnessNames, ArgKind.Append, metavar: "NAME");
        ap.AddParser(sub, "chat", L("чат с координатором проекта в этом терминале; вкладка названа именем проекта", "chat with the project coordinator in this terminal; the tab is named after the project"));
        var u = ap.AddParser(sub, "ui", L("панель в браузере", "the panel in the browser"));
        u.Add("--port", type: ArgType.Int);
        u.Add("--open", kind: ArgKind.StoreTrue);
        u.Add("--detach", kind: ArgKind.StoreTrue);
        u.Add("--stop", L("остановить отдельно запущенную панель", "stop a separately started panel"), ArgKind.StoreTrue);
        ap.AddParser(sub, "stop", L("остановить службу и панель (сессии Claude продолжают работать)", "stop the service and the panel (Claude sessions keep working)"));
        ap.AddParser(sub, "statusline", L("одна строка для statusLine", "one line for statusLine"));
        var n = ap.AddParser(sub, "node", L("нода aiflow-server: войти, статус, выйти", "aiflow-server node: join, status, leave"));
        var ns = n.AddSubparsers("node_cmd", required: true);
        var j = n.AddParser(ns, "join", L("войти в сервер (ключ создаётся сам); выход 0 — ждёт одобрения или уже одобрена",
            "join a server (the key is made by itself); exit 0: waits for approval or approved"));
        j.Add("origin", L("адрес сервера, https://хост[:порт]", "server address, https://host[:port]"));
        j.Add("--name", L("имя ноды на сервере; по умолчанию имя компьютера", "node name on the server; the host name by default"));
        j.Add("--new-key", L("новый ключ (новая нода)", "a new key (a new node)"), ArgKind.StoreTrue);
        var nst = n.AddParser(ns, "status", L("связь с сервером", "the server link"));
        nst.Add("--json", kind: ArgKind.StoreTrue);
        n.AddParser(ns, "leave", L("выйти: удалить ключ и настройки ноды", "leave: delete the key and node settings"));
        return ap;
    }
}
