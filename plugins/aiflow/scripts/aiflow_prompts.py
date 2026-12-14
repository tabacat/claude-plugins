"""Тексты, с которыми запускаются и будятся сессии задач, и то, что в них подставляется:
зависимости задачи, соседние проекты, дополнения пользователя.
"""
from __future__ import annotations

import json
import os
import re
from pathlib import Path

from aiflow_core import (
    AiflowError, FINISHED, L, PLANNER_PLAN_MD, PLANNER_TALK_MD, TERMINAL, WORKER_MD, active_amendments, age_minutes, aiflow_home, iso,
    is_interactive, read_json, run,
)
from aiflow_store import FileLock, Store, state_dir

# ---------------------------------------------------------------- prompts

EXPLORERS = ("aiflow", "project")


def explorer_mode(cfg: dict) -> str:
    v = str(cfg.get("explorer") or "aiflow").lower()
    return v if v in EXPLORERS else "aiflow"


SEARCH_HEAD = (
    "How to search the code. There are two cases. "
    "1) A file that you change, or that your decision depends on: read it yourself, one time, in full, with Read. "
    "2) A question about the code base (where is X declared, who calls or creates X, every usage of a symbol, "
    "how many places; for example \"every place that creates TaxonRefDto\"): do not answer it with grep, git grep, "
    "sed or cat through Bash. Their full output stays in your context and you pay for it in each later request. ")


def guard_mode(cfg: dict) -> str:
    """Режим хука поиска: note | deny | off. true из прежней версии — режим по умолчанию (deny), false — выключен."""
    v = cfg.get("search_guard", "deny")
    if v is False or str(v).lower() in ("off", "false", "none"):
        return "off"
    return "note" if str(v).lower() == "note" else "deny"


def guard_note(cfg: dict) -> str:
    """Сессии сказано заранее, что поиск символа по дереву будет отклонён: иначе первый отказ — сюрприз."""
    if guard_mode(cfg) != "deny":
        return ""
    return (" aiflow refuses a search for a symbol over a directory or the whole tree in this session (git grep, "
            "grep -r, rg, the Grep tool): the refusal names what still works.")


LSP_RULE = ("For one symbol (where it is declared, its signature, who calls or implements it, every usage) use the "
            "LSP tool first: workspaceSymbol, goToDefinition, findReferences, documentSymbol give a few exact lines "
            "in one call. It is deferred: load it one time with ToolSearch, `select:LSP`. ")


def search_rule(cfg: dict) -> str:
    """Правило поиска по коду для первого сообщения сессии: одной строкой, с примером вопроса.
    Без него сессия ищет своим grep и sed, и весь вывод оседает в её контексте. В режиме explorer: project
    средства aiflow не названы: чем искать, решают CLAUDE.md и агенты проекта, и две инструкции спорили бы."""
    if explorer_mode(cfg) == "project":
        return SEARCH_HEAD + LSP_RULE + ("A bigger question (several symbols, how a flow goes through the "
                                         "code): the way the project CLAUDE.md says, to the subagent or the tool that "
                                         "it names (several questions in parallel)." + guard_note(cfg))
    return SEARCH_HEAD + LSP_RULE + ("A bigger question (several symbols, how a flow goes through the code): the "
                                     "aiflow:explorer subagent, several in parallel." + guard_note(cfg))


TASK_INLINE_MAX = 12000  # символов: длиннее — путь к файлу; промпт идёт аргументом claude, а в Windows строка ≤ 32k
TASK_END = "(end of the task)"


def task_text(store: Store, t: dict) -> str:
    """Задача прямо в первом сообщении: текст, сообщения пользователя, дизайн. Раньше сессия получала путь к
    task.json и читала его отдельным вызовом, а в файле на каждое нужное поле — килобайты служебного (история
    переходов, сессии, расход, отметки уведомлений), и всё это потом пересылалось с каждым её запросом. Слишком
    длинная задача — по-прежнему файлом."""
    parts = [f"Task text:\n{str(t.get('text') or '').strip()}"]
    said = re.sub(r"<(task-notification|system-reminder)>.*?</\1>\s*", "", str(t.get("user_message") or ""),
                  flags=re.S).strip()  # служебные блоки Claude Code — не слова пользователя (задачи до 0.2.165)
    if said and said not in str(t.get("text") or ""):
        parts.append(f"user_message (the user's own messages, as written):\n{said}")
    if t.get("ui"):
        parts.append(f"ui (link to the design artifact for the interface): {t['ui']}")
    body = "\n\n".join(parts)
    if len(body) > TASK_INLINE_MAX:
        return (f"Task file: {store.task_path(t['id'])}. The task is too long for this message: read its fields "
                "text, user_message and ui.\n")
    return f"{body}\n{TASK_END}\n"


def test_command(cfg: dict) -> str:
    """Команда тестов проекта из настройки test_command; пусто — сессия запускает тесты как обычно."""
    return " ".join(str(cfg.get("test_command") or "").split())


def test_rule(cfg: dict) -> str:
    """Тесты проекта — только заданной командой (например, в контейнере): сказано в первом сообщении сессии,
    иначе первый отказ хука — сюрприз и лишний цикл модели."""
    cmd = test_command(cfg)
    if not cmd:
        return ""
    where = ("In place of {args} put what you would give the test runner (a test project, a filter)"
             if "{args}" in cmd else "Add what you would give the test runner (a test project, a filter) at its end")
    return (f"Tests of this project run only with this command (test_command in .aiflow/config.json): `{cmd}`. "
            f"{where}; with nothing it runs all the tests. Never run a test runner directly (dotnet test, pytest, "
            "npm test, vitest, go test and the like), also not for one test: aiflow refuses it. The build, the "
            "linter and the type check run as usual.")


def protected_note(t: dict, cfg: dict) -> str:
    """Какие пути проекта защищены и какие из них разрешены задаче: список берётся из настройки проекта.

    Без этой строки исполнитель держится списка по умолчанию из своих правил и встаёт на «protected path» даже
    в проекте, где protected_paths пустой."""
    prot = [str(g) for g in (cfg.get("protected_paths") or [])]
    allowed = [str(g) for g in (t.get("allowed_protected_paths") or [])]
    if not prot:
        return ("The project has no protected paths (protected_paths is empty): change any file the plan needs, "
                "also .github/, configs, lock files and migrations, without asking.\n")
    note = "Protected paths of the project (protected_paths): " + ", ".join(prot) + "."
    if allowed:
        note += " This task may change: " + ", ".join(allowed) + "."
    return note + " Other files are not protected.\n"


def with_search_rule(prompt: str, cfg: dict) -> str:
    """Вставить правило поиска (и правило тестов) сразу после задачи: до описания путей и отчётов.
    В конце длинного сообщения его не замечали — сессия начинала искать раньше, чем дочитывала."""
    rule = "\n".join(x for x in (search_rule(cfg), test_rule(cfg)) if x)
    if not rule:
        return prompt
    at = prompt.find(TASK_END)
    if at == -1:
        at = prompt.find("Task file")
    end = prompt.find("\n", at) if at != -1 else -1
    if end == -1:
        return rule + "\n" + prompt
    return prompt[:end + 1] + rule + "\n" + prompt[end + 1:]


def neighbours(root: Path) -> dict[str, Path]:
    """Другие проекты службы aiflow на этой машине: имя папки → корень репозитория."""
    data = read_json(aiflow_home() / "projects.json", {}) or {}
    me = os.path.normcase(str(Path(root).resolve()))
    out: dict[str, Path] = {}
    for e in data.get("projects") or []:
        r = Path(str((e or {}).get("root") or ""))
        try:
            if not r.is_dir() or os.path.normcase(str(r.resolve())) == me:
                continue
        except OSError:
            continue
        if (state_dir(r) / "config.json").is_file():
            out.setdefault(r.name, r)
    return out


def split_dep(d: str) -> tuple[str | None, str]:
    """Зависимость: "id" — задача этого проекта, "проект/id" — задача соседнего."""
    project, _, tid = str(d).rpartition("/")
    return (project or None), tid


def dep_task(store: Store, d: str, by_id: dict[str, dict] | None = None) -> tuple[Store | None, dict | None]:
    project, tid = split_dep(d)
    if not project:
        return store, (by_id.get(tid) if by_id is not None else store.task(tid))
    root = neighbours(store.root).get(project)
    other = Store(root) if root else None
    return other, (other.task(tid) if other else None)


def task_ref(store: Store, ref: str) -> tuple[Store, str]:
    """Задача команды: "id" — этого проекта, "проект/id" — соседнего (или этого же по имени). → (её хранилище, id).
    Так было: планировщик поставил задачу в соседний проект и хотел сделать её зависимой от своей —
    `aiflow after сосед/id своя-id` отвечал «нет задачи», потому что id искали только в этом проекте."""
    project, tid = split_dep(ref)
    if not project or project == store.root.name:
        return store, tid
    root = neighbours(store.root).get(project)
    if not root:
        raise AiflowError(L(f"нет проекта {project} в службе aiflow. Есть: ", f"no project {project} in the aiflow service. There are: ")
                          + (", ".join(sorted(neighbours(store.root))) or L("других проектов нет", "no other projects")))
    return Store(root), tid


def dep_from(here: Store, there: Store, dep: str) -> str:
    """Зависимость, названная в проекте here, — так, как её пишут в проекте there (у задачи там)."""
    project, did = split_dep(dep)
    if here.root == there.root:
        return dep
    project = project or here.root.name
    return did if project == there.root.name else f"{project}/{did}"


def merge_workflows(root: Path, task: dict) -> tuple[str, str]:
    """Workflow на коммите мержа задачи (публикация пакета). ("ok" | "wait" | "failed", пояснение).
    Упавший там workflow, который позже прошёл на той же ветке, — починен: чинят его другим коммитом, а запуск
    на коммите мержа так и остаётся красным."""
    p = run(["gh", "pr", "view", str(task["pr"]), "--json", "mergeCommit,mergedAt,baseRefName"], cwd=root, timeout=60)
    try:
        data = json.loads(p.stdout) if p.returncode == 0 else None
    except ValueError:
        data = None
    if not isinstance(data, dict):
        return "wait", L("не удалось узнать коммит мержа", "could not read the merge commit")
    sha = (data.get("mergeCommit") or {}).get("oid")
    if not sha:
        return "ok", ""
    p = run(["gh", "run", "list", "--commit", sha, "--limit", "50", "--json",
             "status,conclusion,workflowName,createdAt"], cwd=root, timeout=60)
    try:
        runs = json.loads(p.stdout) if p.returncode == 0 else None
    except ValueError:
        runs = None
    if not isinstance(runs, list):
        return "wait", L("не удалось узнать состояние workflow", "could not read the workflow state")
    if not runs:
        return ("wait", L("ждёт запуска workflow после мержа", "waits for the workflow to start after the merge")) if age_minutes(data.get("mergedAt")) < 3 else ("ok", "")
    names = lambda rs: ", ".join(sorted({str(r.get("workflowName") or "?") for r in rs}))  # noqa: E731
    going = [r for r in runs if r.get("status") != "completed"]
    if going:
        return "wait", L(f"идёт {names(going)}", f"running: {names(going)}")
    bad = [r for r in runs if r.get("conclusion") not in ("success", "skipped", "neutral")
           and not passed_later(root, r, data.get("baseRefName"))]
    if bad:
        return "failed", L(f"после мержа упал workflow {names(bad)}", f"after the merge, the workflow failed: {names(bad)}")
    return "ok", ""


def passed_later(root: Path, failed: dict, branch: str | None) -> bool:
    """Тот же workflow прошёл на ветке PR позже, чем упал на коммите мержа: следующие коммиты ветки содержат мерж."""
    name, at = failed.get("workflowName"), failed.get("createdAt")
    if not (name and at and branch):
        return False
    p = run(["gh", "run", "list", "--workflow", str(name), "--branch", branch, "--status", "success", "--limit", "1",
             "--json", "createdAt"], cwd=root, timeout=60)
    try:
        runs = json.loads(p.stdout) if p.returncode == 0 else None
    except ValueError:
        return False
    return isinstance(runs, list) and any(str(r.get("createdAt") or "") > str(at) for r in runs)


def waiting_deps(store: Store, t: dict, by_id: dict[str, dict]) -> list[str]:
    """Зависимости, которых задача ещё ждёт, — для панели."""
    out = []
    for d in t.get("depends_on") or []:
        _, other = dep_task(store, d, by_id)
        st = (other or {}).get("state")
        if st not in FINISHED:
            out.append(d + (L(" (снята)", " (cancelled)") if st in (None, "cancelled") else ""))
        elif split_dep(d)[0] and d not in (t.get("deps_published") or []):
            note = ((t.get("deps_checked") or {}).get(d) or {}).get("note")
            if note:
                out.append(f"{d} ({note})")
    return out


def deps_note(store: Store, t: dict) -> str:
    """Что сделали задачи, после которых поставлена эта, — в промпт запуска."""
    lines = []
    for d in t.get("depends_on") or []:
        other_store, other = dep_task(store, d)
        if not other or other.get("state") not in FINISHED:
            continue
        rep = other_store.report(other["id"]) or {}
        line = f"- {d}: {other.get('title') or ''}"
        if other.get("pr"):
            line += f" (merged PR #{other['pr']}" + (f", repository {other_store.root}" if split_dep(d)[0] else "") + ")"
        if rep.get("summary"):
            line += f". Result: {rep['summary']}"
        lines.append(line)
    if not lines:
        return ""
    return ("\nThis task was queued after other tasks, and they are finished. Their result is already in the base "
            "branch (for another repository: merged and published there):\n" + "\n".join(lines) + "\n")


def neighbours_note(store: Store, tid: str) -> str:
    """Соседние проекты службы — планировщику: куда поставить задачу, если она не про этот репозиторий."""
    others = neighbours(store.root)
    if not others:
        return ""
    items = []
    for name, root in sorted(others.items()):
        about = str(Store(root).config().get("description") or "").strip()
        items.append(f"{name} ({about[:160]})" if about else name)
    return (
        "\nOther repositories in this aiflow queue: " + "; ".join(items) + ". You cannot change them from this "
        "session. If the task needs a change there, queue a task for that repository: "
        f"aiflow enqueue --project <name> --then {tid} (JSON on stdin: id, title, text; write in the text what to "
        "change, why, and the contract that this task expects). A task there that is already queued: see it with "
        "aiflow status --project <name>, and add to it with aiflow amend <name>/<id> --file <file>. This task then waits for it: write the plan for the "
        "part in this repository (route complex, do not do it yourself); the worker starts when that task is merged "
        "and its publish workflows are complete. The other direction: a task there must start after THIS task is "
        f"merged and published (it uses what this task adds). Then queue it without --then and with "
        f"\"depends_on\": [\"{store.root.name}/{tid}\"] in its JSON (queued without it: "
        f"aiflow after <name>/<id> {tid}): it waits in its queue, and that repository's "
        "planner starts when this task is merged.\n"
    )


def set_after(store: Store, tid: str, dep: str, remove: bool = False) -> dict:
    """Поставить задачу tid после dep ("id" или "проект/id") либо убрать такую зависимость."""
    lock = FileLock(store.runs / "tick.lock", stale_minutes=15)
    if not lock.acquire(wait_seconds=120):
        raise AiflowError(L("очередь занята дольше 2 минут, повторите позже", "the queue is busy for more than 2 minutes, try again later"))
    try:
        t = store.task(tid)
        if not t:
            raise AiflowError(L(f"нет задачи {tid}", f"no task {tid}"))
        deps = list(t.get("depends_on") or [])
        if remove:
            if dep not in deps:
                raise AiflowError(L(f"{tid} не зависит от {dep}", f"{tid} does not depend on {dep}"))
            deps.remove(dep)
            note = L(f"{tid}: больше не ждёт {dep}", f"{tid}: no longer waits for {dep}")
        else:
            if t.get("state") in TERMINAL:
                raise AiflowError(L(f"{tid} уже завершена", f"{tid} is already finished"))
            if t.get("state") in ("in_progress", "ready", "in_review"):
                raise AiflowError(L(f"{tid}: исполнитель уже работает, поставить её после другой задачи поздно",
                                    f"{tid}: the worker is already working, it is too late to make it wait for another task"))
            project, did = split_dep(dep)
            if not project and did == tid:
                raise AiflowError(L("задача не может ждать саму себя", "a task cannot wait for itself"))
            other_store, other = dep_task(store, dep)
            if project and not other_store:
                raise AiflowError(L(f"нет проекта {project} в службе aiflow. Есть: ",
                                    f"no project {project} in the aiflow service. There are: ")
                                  + (", ".join(sorted(neighbours(store.root))) or L("других проектов нет", "no other projects")))
            if not other:
                raise AiflowError(L(f"нет задачи {dep}", f"no task {dep}"))
            if other.get("state") == "cancelled":
                raise AiflowError(L(f"{dep} снята — она не выполнится", f"{dep} is cancelled, it will not be done"))
            if dep in deps:
                raise AiflowError(L(f"{tid} уже ждёт {dep}", f"{tid} already waits for {dep}"))
            if project:
                if f"{store.root.name}/{tid}" in (other.get("depends_on") or []):
                    raise AiflowError(L(f"{dep} сама ждёт {tid}: получится круг", f"{dep} itself waits for {tid}: that is a cycle"))
            else:
                seen, todo = set(), [did]
                while todo:
                    cur = todo.pop()
                    if cur == tid:
                        raise AiflowError(L(f"{dep} сама ждёт {tid}: получится круг", f"{dep} itself waits for {tid}: that is a cycle"))
                    if cur in seen:
                        continue
                    seen.add(cur)
                    todo += [x for x in (store.task(cur) or {}).get("depends_on") or [] if not split_dep(x)[0]]
            deps.append(dep)
            note = L(f"{tid}: поставлена после {dep}", f"{tid}: waits for {dep}")
        t["depends_on"] = deps
        t["deps_published"] = [d for d in t.get("deps_published") or [] if d in deps]
        t.pop("deps_checked", None)
        store.save_task(t)
        store.event("deps", tid, note)
    finally:
        lock.release()
    return t


def split_note(store: Store, t: dict) -> str:
    """Задача — часть другой, разбитой по решению пользователя: откуда она и где исходный план."""
    first = store.task(t.get("split_of") or "") if t.get("split_of") else None
    if not first:
        return ""
    return (f"This task is a part of task {first['id']}: the user decided to split it into several PRs"
            + (f" (its plan is PR #{first['pr']})" if first.get("pr") else "") + ". The task text already carries "
            "the decisions of that plan for this part: keep them, and do not plan the other parts again.\n")


USER_MESSAGE_RULE = (
    "The field user_message is the user's own messages, as written, from which the coordinator made this task; "
    "the field text is the coordinator's wording and can omit things. The task is what the user asked in "
    "user_message (text adds the coordinator's clarifications): do not drop a request because text does not have it. "
    "Ignore only what is clearly not about this task (a question about the queue state, a greeting).")


def user_message_note(t: dict) -> str:
    return USER_MESSAGE_RULE + "\n" if t.get("user_message") else ""


def goal_note(store: Store, t: dict, cfg: dict, role: str) -> str:
    """Задача цели: человека рядом нет (цель идёт ночью), план одобряет очередь. Вопрос к человеку остановил бы
    всю цель до утра."""
    if not t.get("goal"):
        return ""
    goal = store.task(t["goal"]) or {}
    head = (f"This task is a step of the goal {t['goal']} ({goal.get('title') or ''}), round {t.get('goal_round') or 1}. "
            "The goal runs unattended: nobody answers questions until the morning, so do not wait for a human. ")
    if role == "planner":
        auto = bool(cfg.get("goal_auto_approve", True))
        return head + (
            ("aiflow approves the plan by itself as soon as it has no Open questions: " if auto else "")
            + "decide every question yourself — take the option you would recommend and record it in \"Options "
            "considered\" — and leave \"Open questions\" empty. A task that is too large for one PR: split it "
            "yourself (aiflow enqueue --split-of, as the plan rules say) without asking. If the task cannot be done "
            "as written, do the closest useful part and say in the plan what is left: the goal session reads it.\n")
    return head + ("Decide yourself where the plan is silent and record it in the section \"Decisions\" of the PR. "
                   "Report blocked only for what no decision can solve (a missing secret or account).\n")


def goal_prompt(store: Store, t: dict, cfg: dict) -> str:
    """Задача kind: goal — сессия цели ведёт её кругами: ставит задачи, смотрит итог, ставит следующие."""
    gid = t["id"]
    rounds = goal_rounds(t, cfg)
    return with_search_rule((
        f"aiflow goal {gid}: {t.get('title', '')}\n"
        + task_text(store, t) + user_message_note(t) +
        f"Base branch: {cfg['base_branch']}.\n"
        "You lead this goal to its result over several rounds, unattended: the user is away (for example overnight) "
        "and looks at the result later. You do not write the code yourself: you decide the work, and aiflow plans, "
        "implements, reviews and merges it. Plans of the goal's tasks are approved automatically. After each round "
        "aiflow wakes you here with its result.\n"
        "Each round:\n"
        f"1. Look at the current state of the project: git fetch origin, then git switch --detach "
        f"origin/{cfg['base_branch']} in your working directory (do not commit there). Read the code, the docs, "
        "the CI state; run the build, the tests and the app when the state is not clear. In the first round also "
        "write down the acceptance criteria of the goal: concrete and checkable (a command that passes, a screen "
        "that works, a document that exists).\n"
        "2. Decide the next tasks: what brings the goal closest now. One task is one PR of a reasonable size. "
        "Usually 1-5 tasks per round; tasks that can go in parallel are independent, the others get depends_on. "
        "A new or empty repository: the first round makes the skeleton (project layout, build, tests, a CI workflow "
        "that runs them, README), so that the following rounds have CI to rely on. Each task text is a complete brief: "
        "its planner sees only that text — what to do, why, the acceptance criteria, what not to touch.\n"
        f"3. Queue them in one command: aiflow enqueue --goal {gid} with a JSON list of tasks on stdin (the fields as "
        "in /aiflow:intake: id, title, text, depends_on; ids: lowercase Latin letters, digits, hyphens).\n"
        f"4. Report and end your turn: aiflow report {gid} --role planner --status round --summary \"<round N: what "
        "and why, one line>\" --details-file <your goal notes in $CLAUDE_JOB_DIR/tmp/: the criteria with their "
        "status, what is done, what is next>. aiflow keeps these notes and gives them back to you each round.\n"
        "When every criterion is met and you checked it on the base branch: aiflow report "
        f"{gid} --role planner --status done --summary \"<the result, one line>\" --details-file <the final report: "
        "what is done, how to run and check it, what is left or could be better>.\n"
        "If the goal cannot go on without the user (a secret, an account, a paid service, a choice that changes the "
        f"goal): aiflow report {gid} --role planner --status blocked --summary \"<what you need>\".\n"
        f"Limits: at most {rounds} rounds. Do not create branches, PRs or code changes yourself. Touch only the "
        "tasks of this goal. Plan the work so that it converges: fix what is broken before adding new features."
    ), cfg)


def goal_rounds(t: dict, cfg: dict) -> int:
    """Сколько кругов у цели: настройка (или своя у задачи) плюс выданные «Повторить» после исчерпания."""
    try:
        base = int(t.get("goal_max_rounds") or cfg.get("goal_max_rounds") or 10)
    except (TypeError, ValueError):
        base = 10
    return base + int(t.get("goal_extra_rounds") or 0)


def goal_round_prompt(store: Store, t: dict, cfg: dict, children: list[dict]) -> str:
    """Круг цели закончился: итог её задач и что делать дальше."""
    gid, n = t["id"], int(t.get("goal_round") or 0)
    rows = []
    for c in children:
        st = c.get("state")
        line = f"- {c['id']} ({c.get('title') or ''}): {st}"
        if c.get("pr"):
            line += f", PR #{c['pr']}"
        if st == "needs_human":
            line += f" — stopped: {c.get('human_reason') or 'needs a human'}"
        elif st == "done":
            line += f" — {(c.get('history') or [{}])[-1].get('note') or ''}"
        rows.append(line)
    notes = store.runs / gid / "goal-notes.md"
    left = goal_rounds(t, cfg) - n
    return (
        f"Round {n} of the goal {gid} is finished. Its tasks:\n" + ("\n".join(rows) or "- (none)") + "\n"
        + (f"Your goal notes from the last report: {notes}.\n" if notes.is_file() else "")
        + "A task that needs a human will not get one tonight. Decide for each: cancel it (aiflow cancel <id>) and "
        "queue a replacement that avoids the cause, or go on without it.\n"
        "Now check the result on the base branch (git fetch origin; git switch --detach "
        f"origin/{cfg['base_branch']}; build, tests, run the app) against the criteria, and continue as in your "
        f"first message: the next round (aiflow enqueue --goal {gid}, then report --status round), or report done, "
        f"or blocked. Rounds left: {left}."
        + (" This is the last round: make it the one that finishes the most important criteria, and in the report "
           "say what is still left." if left <= 1 else "")
    )


def planner_prompt(store: Store, t: dict, cfg: dict) -> str:
    tid = t["id"]
    return with_search_rule((
        f"aiflow task {tid}: {t.get('title', '')}\n"
        + task_text(store, t) + user_message_note(t) +
        f"Base branch: {cfg['base_branch']}. Task branch: ai/{tid}.\n"
        + deps_note(store, t) + split_note(store, t) + neighbours_note(store, tid) + goal_note(store, t, cfg, "planner")
        + ("This task is interactive: the worker works on it together with the user in its session. Do not take the "
           "route \"do it yourself\": make a plan or delegate.\n" if t.get("interactive") else "") +
        "First assess the task (section \"Task assessment\" of your instructions) and select one route:\n"
        f"- complex: read the plan rules ({PLANNER_PLAN_MD}) and make a draft PR with a plan. Then run "
        f"aiflow report {tid} --role planner --status plan_ready "
        "--pr <number> --complexity simple|complex --summary \"<one line>\" "
        "--details-file <notes for the worker, in $CLAUDE_JOB_DIR/tmp/>"
        + ("" if str(cfg.get("plan_check") or "off").lower() != "off" else
           " (this project has no plan check: the plan goes to the user for approval at once)") + ";\n"
        "- the user wants to do the work live together with an agent (interactively, with a running dev server, "
        f"\"I will dictate the edits\"): this is not your route. Run aiflow report {tid} --role planner --status session "
        "--summary \"<one line>\" (--details-file <what you already found: files, commands>, optional). If the user "
        "named a model or an effort for this work anywhere in the task or the chat (\"with opus\", \"с опусом\"), "
        "add --model <alias, e.g. opus> and --effort <level>: without it the session gets the default model. End your "
        "turn: aiflow starts an interactive session (agent aiflow:session) in this task worktree, and the user works "
        "there.\n"
        f"- simple, delegate to the worker: aiflow report {tid} --role planner --status delegate "
        "--complexity trivial|simple --summary \"<one line>\" "
        "--details-file <instructions for the worker, in $CLAUDE_JOB_DIR/tmp/>;\n"
        "- simple, do it yourself: obey the section \"Do it yourself\" and report "
        f"aiflow report {tid} --role planner --status ready_for_review --pr <number> --summary \"<1-2 lines>\" "
        f"(or --status done if the repository did not have to change). Worker instructions: {WORKER_MD}. "
        f"When you decide to do it yourself, before the first edit open a draft PR and run aiflow report {tid} "
        "--role planner --status self_execute --pr <number> --summary \"<what you do, one line>\" and continue: "
        "then the queue shows work and the PR, not planning.\n"
        "End your turn after the report."
    ), cfg)


def amend_list(items: list[dict]) -> str:
    return "\n\n".join(f"Amendment {a['n']} ({a.get('author') or 'user'}, {a['at'][:16].replace('T', ' ')}):\n"
                       f"{a['text'].strip()}" for a in items)


def amend_prompt(t: dict, role: str, state: str, items: list[dict], live: bool) -> str:
    """Дополнения пользователя к задаче. live — сессия сейчас работает (доставка хуком)."""
    head = f"The user amended task {t['id']}:\n\n{amend_list(items)}\n\n"
    if state == "discussing":
        return head + "Include this in the discussion and reply to the user."
    if t.get("kind") == "goal":
        # цель: дополнение меняет курс, а не план одного PR
        return head + ("This changes the course of the goal. Take it into account from now on: in the criteria, in "
                       "the tasks of the round that runs now (aiflow amend <task id> --file <file> passes it to a task "
                       "of this goal, aiflow cancel <task id> stops one that is no longer needed) and in the next rounds. "
                       + ("Then continue by your first message." if live else
                          f"If the change needs new tasks now, queue them (aiflow enqueue --goal {t['id']}) and report "
                          f"aiflow report {t['id']} --role planner --status round; otherwise end your turn without a "
                          "report: aiflow wakes you when the round is finished."))
    if state == "answered":
        return head + ("This continues your answer to the question. If the user asks for a code change, write a plan "
                       f"by the plan rules ({PLANNER_PLAN_MD}; branch ai/{t['id']}, draft PR) and run "
                       f"aiflow report {t['id']} --role planner "
                       "--status plan_ready --pr <number> --complexity simple|complex --summary \"<one line>\". "
                       f"If it is a new question, answer it and run aiflow report {t['id']} --role planner "
                       "--status answered --summary \"<the answer in 1-3 lines>\". If the user wants to discuss, "
                       "discuss and end your turn.")
    if role == "worker" and state == "in_progress" and is_interactive(t):
        return head + ("Do it as the next step of the session: tell the user what you changed and where to look, then "
                       "end your turn and wait for the user, as in your first message.")
    if role == "planner":
        if not t.get("pr"):
            return head + ("Include this in the plan that you write now (or in the work, if you do the task yourself)."
                           if live else
                           f"Include this in the plan, complete the plan and report aiflow report {t['id']} "
                           "--role planner --status plan_ready --pr <number> --summary \"<one line>\", as in your "
                           "instructions.")
        tail = ("Include the amendment in the plan: update the PR description (gh pr edit --body-file), add a line to "
                "\"Plan change history\", and reply in the PR with one comment whose first line is "
                "<!-- aiflow:planner -->.")
        return head + tail + (" Then continue by your instructions." if live else
                              f" Then run aiflow report {t['id']} --role planner --status plan_ready "
                              f"--pr {t['pr']} --summary \"<what changed>\".")
    head += ("This is a part of the task, equal to the plan. Include the amendment in the implementation. If finished "
             "work contradicts it, redo that work. When it is done, reply in the PR with a comment whose first line is "
             "<!-- ai-review-reply -->: what you did for the amendment, or why you did not. ")
    if live:
        return head + ("If you are in the review cycle now: edit, run the checks of the change, push, reply and run aiflow review "
                       "again. If aiflow review already returned the same amendment as human_input, do not process it "
                       "a second time. Then continue by your instructions.")
    pr = t.get("pr")
    if not pr:
        return head + ("Then obey the section \"Task without a plan\" of your instructions: report done, or open a PR "
                       "and report ready_for_review.")
    return head + ("Run the checks of the change (not the full suite), commit, git push, then run "
                   f"aiflow report {t['id']} --role worker --status ready_for_review --pr {pr} --summary \"<1-2 lines>\" "
                   "and end your turn. Do not start the review yourself: aiflow wakes you when it is your turn.")


def launch_amendments(t: dict) -> str:
    """Недоставленные дополнения — в промпт запуска новой сессии."""
    items = [a for a in active_amendments(t) if not a.get("delivered_at")]
    if not items:
        return ""
    return ("\n\nUser amendments to the task (a part of the task, equal to its text and plan):\n\n" + amend_list(items)
            + "\n\nIf the task has a PR, after the implementation reply in it with a comment whose first line is "
              "<!-- ai-review-reply -->: what you did for the amendments.")


def mark_delivered(t: dict, via: str) -> None:
    for a in active_amendments(t):
        if not a.get("delivered_at"):
            a["delivered_at"], a["via"] = iso(), via


def plan_check_prompt(t: dict, result: dict, again: bool = False) -> str:
    """Замечания ревьюера плана — планировщику. Один ход: исправить или возразить, затем снова plan_ready.
    again — ревьюер посмотрит исправленный план ещё раз (plan_check_rounds больше 1): иначе план сразу идёт
    к пользователю, и планировщик не должен обещать ему второе ревью."""
    items = "\n".join(f"{i}. [{f.get('severity')}]" + (f" ({f['section']})" if f.get("section") else "")
                      + f" {f.get('text', '')}" for i, f in enumerate(result.get("findings") or [], 1))
    return (
        f"Another model reviewed your plan in PR #{t['pr']} (task {t['id']}) before the user sees it. Its findings:\n\n"
        f"{items}\n\n"
        "Obey the section \"Plan check\" of the plan rules. For each finding: check it against the code, then fix "
        "the plan, or disagree and say why. The reviewer can be wrong. A `question` is for the user: put it into "
        "the plan where the user will see it, do not decide it yourself. Update the PR description "
        "(gh pr edit --body-file), add a line to \"Plan change history\", and reply in the PR with one comment "
        "whose first line is <!-- aiflow:planner -->: one line for each finding, \"fixed: how\" or \"disagree: why\". "
        f"Then run aiflow report {t['id']} --role planner --status plan_ready --pr {t['pr']} "
        "--summary \"<what changed>\" and end your turn. "
        + ("Then the reviewer looks at the corrected plan again; the request to approve the plan comes after that. "
           "Say so in your last message." if again else
           "The reviewer does not look at the plan again: after this report the plan goes to the user for approval. "
           "In your last message, say what you changed and that the plan waits for the user's approval in the PR.")
    )


def revise_prompt(t: dict, comments: list[dict]) -> str:
    quoted = "\n\n".join(f"- {c.get('author', {}).get('login', '?')} ({c.get('createdAt', '')}):\n{c.get('body', '').strip()}"
                         for c in comments)
    return (
        f"New comments on the plan in PR #{t['pr']} (task {t['id']}):\n\n{quoted}\n\n"
        "Include them: update the plan in the PR description (gh pr edit --body-file), add a line to "
        "\"Plan change history\", and reply in the PR with one comment whose first line is <!-- aiflow:planner -->. "
        f"Then run aiflow report {t['id']} --role planner --status plan_ready --pr {t['pr']} "
        "--summary \"<what changed>\"."
    )


def worker_prompt(store: Store, t: dict, cfg: dict, retry: bool = False) -> str:
    base = (
        f"aiflow task {t['id']}: {t.get('title', '')}\n"
        f"PR #{t['pr']}, branch ai/{t['id']}, base branch {cfg['base_branch']}. "
        f"The plan is in the PR description (gh pr view {t['pr']}). Task file: {store.task_path(t['id'])}.\n"
    )
    if store.notes_path(t["id"]).is_file():
        base += (
            f"The planner's notes about the code: {store.notes_path(t['id'])}. Read them before you search: they "
            "contain what the planner already found (where things are, signatures, commands that work, pitfalls). "
            "Search only for what the notes do not answer. The notes name the commit they were written at: files "
            "that changed in the base branch after it can differ from the notes.\n"
        )
    base += deps_note(store, t).lstrip("\n") + goal_note(store, t, cfg, "worker") + protected_note(t, cfg)
    if retry:
        rep = store.report(t["id"]) or {}
        base += (
            "This is a new attempt after a stop. Read the open review threads in the PR and the last report: "
            f"{json.dumps(rep, ensure_ascii=False)}\n"
            "If the PR was already in review, fix the open blocking findings and report ready_for_review again.\n"
        )
    base += (
        "When the implementation is complete, the PR is ready (not a draft) and the checks pass, run "
        f"aiflow report {t['id']} --role worker --status ready_for_review --pr {t['pr']} --summary \"<1-2 lines>\" "
        "and end your turn. Do not start the review yourself: aiflow wakes you when it is your turn."
    )
    return with_search_rule(base + interactive_note(t, cfg), cfg)


def base_fix_text(base: str, run: dict, log: str, recent: list[dict], reruns: int) -> str:
    """Текст задачи, которую очередь ставит сама, когда базовая ветка покраснела после мержа."""
    merged = "\n".join(f"- {t['id']}: {t.get('title', '')}" + (f", PR #{t['pr']}" if t.get("pr") else "") for t in recent)
    run_id = run.get("databaseId") or "<run id>"
    return "\n".join(x for x in (
        f"The CI of the base branch {base} is red after a merge. The aiflow queue is stopped until it is green again. "
        "Make it green.",
        "",
        f"Failed run: {run.get('url') or ''}",
        f"Commit: {run.get('headSha') or ''}" + (f" ({run['displayTitle']})" if run.get("displayTitle") else ""),
        "aiflow ran the failed jobs again, and they failed again." if reruns else None,
        "",
        ("The end of the log of the failed jobs:\n```\n" + log.strip() + "\n```\n") if log.strip() else None,
        ("The tasks that were merged last (the cause is probably in one of them):\n" + merged + "\n") if merged else None,
        "What to do:",
        f"1. Read the full log: gh run view {run_id} --log-failed",
        f"2. Find the cause in the code of {base} and correct it. Run the failed tests locally before the push.",
        "3. If a test fails without a relation to the last changes (it is unstable), make it stable. Do not delete it, "
        "do not skip it and do not weaken what it checks.",
        "4. Change only what the correction needs.",
        "If the cause is outside the repository (a service that does not respond, a secret, the runner), report "
        "blocked and say what is necessary.",
    ) if x is not None)


def direct_prompt(store: Store, t: dict, cfg: dict) -> str:
    """Задача без плана: исполнитель делает её сразу — по указаниям планировщика, если они есть."""
    brief = (t.get("brief") or "").strip()
    head = (f"The planner already studied the code and delegated the task to you. Its instructions:\n\n{brief}\n\n"
            if brief else "")
    return with_search_rule((
        f"aiflow task {t['id']}: {t.get('title', '')}\n"
        + task_text(store, t) + user_message_note(t) +
        "There is no plan: do the task now by the section \"Task without a plan\" of your instructions.\n" + head
        + goal_note(store, t, cfg, "worker") + protected_note(t, cfg) +
        f"Base branch: {cfg['base_branch']}. Task branch, if the repository must change: ai/{t['id']}.\n"
        f"If the repository does not have to change, when the work is done run: aiflow report {t['id']} --role worker "
        "--status done --summary \"<what was done and how it was checked>\" and end your turn.\n"
        "If the repository must change: open a draft PR before the first edit and run "
        f"aiflow report {t['id']} --role worker --status started --pr <number>. Then do the work, commit, push, "
        "gh pr ready, and run "
        f"aiflow report {t['id']} --role worker --status ready_for_review --pr <number> --summary \"<1-2 lines>\" "
        "and end your turn. Do not start the review yourself: aiflow wakes you when it is your turn."
    ) + interactive_note(t, cfg), cfg)


def serve_note(t: dict, cfg: dict) -> str:
    """Как держать dev-сервер: только через aiflow serve, никогда фоновой командой Bash."""
    dev = str(cfg.get("dev_server") or "").strip()
    return (f"Long-running processes (a dev server, a watcher): start them only with aiflow serve {t['id']}, never "
            "with Bash, also not with run_in_background: aiflow stops a session that waits on a silent background "
            "command. "
            + (f"The project dev server: aiflow serve {t['id']} (the command from dev_server: {dev}). "
               if dev else
               f"The project has no dev_server setting: aiflow serve {t['id']} -- <command>, with {{port}} where "
               "the command takes its port (vite: npm run dev -- --port {port} --strictPort). ")
            + "It prints the URL: give it to the user. --list, --stop [--name N]; the same command again restarts "
              "the process. aiflow restarts a process that exits and stops them all when the task is finished.\n")


def interactive_note(t: dict, cfg: dict) -> str:
    """Обычная задача с interactive: true — исполнитель после реализации ждёт пользователя в своей сессии."""
    if not t.get("interactive") or t.get("kind") == "session":
        return ""
    return ("\nThis task is interactive, and this changes the end of the work above: the user works with you in "
            "this session. When the implementation is ready, do not report ready_for_review yet. Commit and push, tell the user what is ready and where to "
            "look, and end your turn. Make the changes the user asks for in the same way, one turn each. Between "
            "the user's edits do not run tests, the build, the linter or the type check — no exception, also not "
            "for a risky edit or after changing tests: the user waits for each check, and the full checks find "
            "the rest at the end. Run them only when the user asks. When the user says the work is done, run the "
            "full checks, correct the failures, push, and only then report ready_for_review (or --status done --pr <number> if the user "
            "wants the PR left open without the review and the merge). " + serve_note(t, cfg))


def session_prompt(store: Store, t: dict, cfg: dict) -> str:
    """Задача kind: session — интерактивная сессия. Сценарий — текст задачи, ведёт его пользователь в чате."""
    tid, base = t["id"], cfg["base_branch"]
    return with_search_rule((
        f"aiflow interactive session {tid}: {t.get('title', '')}\n"
        + task_text(store, t) + user_message_note(t) +
        "The task is the scenario of this session. "
        f"Base branch: {base}. Task branch: ai/{tid}. Run git fetch origin and git branch --list ai/{tid}. If the "
        f"branch does not exist, create it before the first edit: git switch -c ai/{tid} origin/{base}. If it exists, "
        "this is a new attempt after a stop: git switch to it, read git log and git status, keep the work that is "
        "there, tell the user where the work stopped and ask how to continue — do not start the scenario again.\n"
        + deps_note(store, t).lstrip("\n") + serve_note(t, cfg) + protected_note(t, cfg)
        + (f"The planner looked at the task first and sent it here. Its notes:\n\n{t['brief'].strip()}\n\n"
           if str(t.get("brief") or "").strip() else "") +
        f"Worker instructions (read the sections \"Tool calls\" and \"Turn 2: review\" when you need them): {WORKER_MD}.\n"
        "Do the first part of the scenario now. Then tell the user what is ready and where to look, and end your turn: "
        "the user replies in this session. Finish only as your instructions say (section \"Finish\")."
    ), cfg)


def discuss_prompt(store: Store, t: dict, cfg: dict) -> str:
    """Задача kind: discuss — обсуждение с пользователем в сессии, PR только по договорённости."""
    tid = t["id"]
    return with_search_rule((
        f"aiflow discussion {tid}: {t.get('title', '')}\n"
        + task_text(store, t) + user_message_note(t) +
        f"Base branch: {cfg['base_branch']}.\n"
        + deps_note(store, t) + neighbours_note(store, tid) +
        f"Discussion mode: read the talk rules ({PLANNER_TALK_MD}). When the work becomes a plan, read the plan rules "
        f"({PLANNER_PLAN_MD}). The user wants to discuss how to do this, not to get a plan immediately. "
        "Study the code and the documentation as much as a useful conversation needs (send documentation questions "
        "to the aiflow:researcher subagent). Then write to the user: how you understand the task, 2 or 3 options "
        "with advantages and disadvantages, your recommendation and your questions. Then end your turn: the user "
        "replies in this session. Do not create a branch, a PR or files until the user clearly says that you agree.\n"
        "How to finish when you agree:\n"
        f"- one task: write the plan by the plan rules (branch ai/{tid}, draft PR) and run "
        f"aiflow report {tid} --role planner --status plan_ready --pr <number> --complexity simple|complex "
        "--summary \"<one line>\";\n"
        "- two or more independent tasks: put them into the queue with one aiflow enqueue command (the format is in "
        f"/aiflow:intake) and run aiflow report {tid} --role planner --status done --summary \"queued: <id>…\";\n"
        f"- nothing to do: aiflow report {tid} --role planner --status done --summary \"<result of the discussion>\";\n"
        "- the user wants to do the work live together with an agent (interactively, with a running dev server, "
        f"\"I will dictate the edits\"): this is not your route. Run aiflow report {tid} --role planner --status session "
        "--summary \"<one line>\" (--details-file <what you already found: files, commands>, optional). If the user "
        "named a model or an effort for this work anywhere in the task or the chat (\"with opus\", \"с опусом\"), "
        "add --model <alias, e.g. opus> and --effort <level>: without it the session gets the default model. End your "
        "turn: aiflow starts an interactive session (agent aiflow:session) in this task worktree, and the user works "
        "there."
    ), cfg)


def ask_prompt(store: Store, t: dict, cfg: dict) -> str:
    """Задача kind: ask — вопрос о коде. Ответ, а план — только если пользователь попросит изменение."""
    tid = t["id"]
    return with_search_rule((
        f"aiflow question {tid}: {t.get('title', '')}\n"
        + task_text(store, t) + user_message_note(t) +
        f"Base branch: {cfg['base_branch']}.\n"
        f"This is a question, not a task: read the talk rules ({PLANNER_TALK_MD}). Find the answer in the code and the "
        "documentation (send documentation questions to the aiflow:researcher subagent). Answer the user here: "
        "directly, with paths and line numbers. Do not create a branch, a PR or files. Then run "
        f"aiflow report {tid} --role planner --status answered --summary \"<the answer in 1-3 lines>\" "
        "--details-file <file with the full answer, in $CLAUDE_JOB_DIR/tmp/> and end your turn.\n"
        f"If the user then asks for a change, write a plan by the plan rules ({PLANNER_PLAN_MD}; "
        f"branch ai/{tid}, draft PR) and run aiflow report {tid} --role planner --status plan_ready "
        "--pr <number> --complexity simple|complex --summary \"<one line>\". For a new question, answer again and "
        "report --status answered."
    ), cfg)


def review_prompt(t: dict, cfg: dict) -> str:
    where = (f"by the section \"Turn 2: review\" of the worker instructions ({WORKER_MD}; read it if you did not)"
             if t.get("self_executed") or t.get("kind") == "session" else "as your instructions tell you")
    return (
        f"It is your turn for the review of PR #{t['pr']} (task {t['id']}). "
        f"git fetch origin, then git merge origin/{cfg['base_branch']} as separate commands (do not rebase and do not force-push); "
        "resolve the conflicts; if there were conflicts, run the checks of the changed files; git push. Then run aiflow review --pr "
        f"{t['pr']} and act on the status {where}, until a final status."
    )


def review_result_prompt(store: "Store", t: dict, cfg: dict, status: str) -> str:
    """Ревью запустил сам aiflow, и оно требует работы модели: исправлений, rebase, ответа человеку."""
    where = (f"by the section \"Turn 2: review\" of the worker instructions ({WORKER_MD}; read it if you did not)"
             if t.get("self_executed") or t.get("kind") == "session"
             else "by the status table in your instructions (\"Turn 2: review\")")
    return (
        f"aiflow already ran the review of PR #{t['pr']} (task {t['id']}) without you: the branch was not behind "
        f"{cfg['base_branch']}. The result is the status {status}. The details are in the file "
        f"{store.runs / t['id'] / 'review.json'} (read it). Act {where}: do what this status needs, then run "
        f"aiflow review --pr {t['pr']} yourself and continue until a final status."
    )


def ci_fix_prompt(t: dict, failed: list[str]) -> str:
    return (
        f"PR #{t['pr']} is approved, but CI checks failed after that: {', '.join(failed) or 'see gh pr checks'}. "
        "Look at gh pr checks and the logs of the failed jobs. Fix, run the failed tests by name, push and run "
        f"aiflow review --pr {t['pr']} again."
    )

STAGE_ROLE = {"planning": "planner", "discussing": "planner", "goal_working": "planner", "answered": "planner", "in_progress": "worker", "in_review": "worker"}

RESUME_FINISH = {
    "discussing": "Continue the discussion with the user. Open a PR only when you agree. The result is aiflow report "
                  "{id} --role planner (plan_ready or done), as in the first message of this session.",
    "goal_working": "Complete the round you were deciding: queue its tasks with aiflow enqueue --goal {id} if you did "
                    "not yet, and report aiflow report {id} --role planner (round, done or blocked), as in the first "
                    "message of this session.",
    "planning": "Complete the route that you selected and report aiflow report {id} --role planner (plan_ready, "
                "delegate, ready_for_review or done), as in the first message of this session.",
    "interactive": "This task is interactive: if you were in the middle of a step, complete it, tell the user what "
                   "is ready and end your turn. Report only when the user decides how to finish, as in your "
                   "first message. Processes started with aiflow serve keep running: check them with "
                   "aiflow serve {id} --list.",
    "in_progress": "Complete the implementation and report aiflow report {id} --role worker --status ready_for_review "
                   "(or --status done for a task without a plan and without repository changes), as in your instructions.",
    "in_review": "Continue the review cycle of PR #{pr} (aiflow review --pr {pr}) until a final status, as in your "
                 "instructions.",
}


def resume_prompt(t: dict, state: str, why: str, base: str) -> str:
    """Промпт для возобновления той же сессии после остановки. why — причина по-русски, как в панели."""
    if state == "in_progress" and is_interactive(t):
        state = "interactive"
    return (
        f"The work on task {t['id']} was interrupted ({why}). The base branch now is {base}: "
        "if a different one was given before, use this one. Continue from where you stopped: "
        "check git status and git log in your working directory. Uncommitted edits are still there. "
        "Complete what you started. Do not start again. "
        + RESUME_FINISH.get(state, "Continue by your instructions.").format(id=t["id"], pr=t.get("pr"))
    )
