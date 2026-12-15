"""aiflow — очередь задач для фоновых сессий Claude Code.

Состояние живёт в <repo>/.aiflow/, сессии хостит supervisor Claude Code,
aiflow только решает, когда и кого запустить, и записывает результат.
Только стандартная библиотека Python 3.10+.
"""
from __future__ import annotations

import argparse
import json
import os
import re
import shutil
import subprocess
import sys
import threading
import time
from datetime import timedelta
from pathlib import Path

# Всё, что определено в модулях aiflow_*, доступно и как aiflow.<имя>: так к нему обращаются review.py,
# служба, панель и тесты. Поэтому здесь импортируется всё, а не только то, что нужно командам.
from aiflow_core import (
    apply_allowed_paths, opencode_exe, opencode_private,
    AMEND_MARKER, AiflowError, BOT_LOGINS, CI_FAIL, CI_PASS, COMPLEXITIES, DEFAULT_CONFIG, EFFORTS, ENTRY, FINISHED,
    GH_NET_ANY, GH_NET_SAFE, GH_RETRY_DELAYS, HERE, HISTORY_KEEP, HUMAN_CODES, HUMAN_CODE_WORDS, HUMAN_MARKER,
    IMPLEMENTING, L, LANGS, LDict, forget_lang, lang, LIMIT_HITS_MAX, LIMIT_LOG_TAIL, LIMIT_RE, MANUAL_PAUSES, MARKERS, MODEL_FIELDS, MODEL_NAME_RE,
    LOUD_KINDS, NOTIFY_KINDS, NO_TOAST_KINDS, NO_WINDOW, UNTAGGED_TOAST_KINDS, PATH_ASK_RE, PAUSE_LIFTS, PAUSE_NAMES, PLANNER_PLAN_MD, PLANNER_TALK_MD,
    PLUGIN_ROOT, REVIEW_PAUSES, amendment_numbers, blocking_pauses, kept_pause_text, kept_pauses, plan_questions,
    queue_pauses, unplanned_amendments, active_amendments, moved_amendments, amend_marker, amend_marker_n, approve_plan as _core_approve_plan,
    REVIEW_ACTIONS, SIDE_STATES, STAGES, STAGE_LABEL, STATION, TALK_KINDS, TASK_ID_RE, TEMPLATES, TERMINAL, TaskErrors, TickBusy,
    BUILD, ENGINES, VERSION, WHAT_TO_DO, dotnet_expected, engine, WORKER_MD, WORKER_STAGES, _BOOT, after, in_plugin_cache, install_rank, age_minutes, aiflow_home,
    boot_time, by_complexity, check_model_field, ci_checks, ci_summary, ci_text, context_choice, gh_account_for, gh_is_read,
    gh_account_env, gh_token, gh_with_retry, GH_LOGIN_RE, LABEL_SPECS, label_spec,
    glob_to_re, inbox_dirs, is_direct, is_human_comment, iso, kill_tree, need, notify_level, notify_status, now,
    owner_alive, parse_iso, path_matches, pid_alive, planner_choice, process_start, read_json, repo_root, run,
    run_tree, short_reason, should_notify, step_finder, step_spans, unknown_model_note, visited_stations, wanted_paths,
    worker_choice,
    write_json,
)
from aiflow_store import (
    CI_INFRA_FILE, CI_INFRA_RERUNS, FileLock, LEGACY_STATE_DIR, STATE_DIR, Store, bump_infra_reruns,
    exhausted_infra_jobs, forget_infra_reruns, infra_reruns, migrate_state_dir, normalize_task, stale_settings,
    state_dir, sync_queue, tell_infra_jobs,
    write_report,
)
from aiflow_tools import (
    Claude, GH, PLUGIN_BIN_RE, PR_FIELDS_QUERY, claude_env, dedupe_path, failed_tests, gh_repo, pr_from_graphql,
    settled_session,
)
from aiflow_usage import (
    CACHE_WRITE_1H, CACHE_WRITE_5M, PRICES, TOKEN_KINDS, _file_msgs, _usage_cache, add_usage,
    collect_coordinator_usage, coordinator_sessions, coordinator_state, done_note, last_words, limit_error,
    model_price, reset_time,
    price_table, priced, reviewer_runs, reviewer_usage, task_cycles, task_steps, task_tokens, task_usage, track_coordinator,
    transcript_age_minutes, transcript_usage, usage_cost,
)
from aiflow_prompts import (
    EXPLORERS, RESUME_FINISH, SEARCH_HEAD, STAGE_ROLE, amend_list, base_fix_text, amend_prompt, ask_prompt, ci_fix_prompt, dep_task,
    deps_note, direct_prompt, discuss_prompt, explorer_mode, guard_mode, launch_amendments, mark_delivered, merge_workflows,
    neighbours, neighbours_note, plan_check_prompt, planner_prompt, resume_prompt, review_prompt,
    review_result_prompt, revise_prompt, search_rule, set_after, split_dep, split_note, task_ref, dep_from, waiting_deps,
    TASK_END, task_text, test_command, test_rule, with_search_rule, worker_prompt,
)
from aiflow_dispatcher import (
    DROP_TRIES, Dispatcher, _BASE_SEEN, spawn_drop_process, spawn_plan_check_process, spawn_review_process,
    spawn_setup_process,
)
import aiflow_serve
from aiflow_view import (
    STATS_DAYS, STATS_STAGES, board_position, build_state, base_fix_note, build_stats, paused_state, review_hold_state, fmt_hours, fmt_tokens, fmt_when, human_code,
    median, percentile, plan_check_activity, print_stats, print_status, review_activity, stage_hours, task_updated_at,
)

ORCHESTRATOR_NAME = "aiflow"


# Меняется вместе с правилами координатора (agents/orchestrator.md, приветствие): сессия, запущенная
# по прежним правилам, заменяется новой при следующем «Дать задачу». Так же заменяется чат прежней версии
# плагина: Claude Code берёт плагин (агента, навыки) один раз при запуске процесса, и обновление до уже
# открытого чата не доходит — он неделями принимал задачи по правилам intake, с которыми стартовал.
# 4: правила чата — в системном промпте, сессия стартует без первого хода модели.
# 5: просьба разобраться — задача, а не вопрос об очереди; сам координатор не расследует.
# 6: команды с id задачи принимают <проект>/<id>, status --project — очередь соседнего проекта.
ORCHESTRATOR_REV = 6


def orchestrator_prompt(name: str) -> str:
    """Правила чата «Дать задачу». Идут в системный промпт (--append-system-prompt), а не первым сообщением:
    первое сообщение — ход модели, и чат был готов только через 6–10 секунд после нажатия. Без сообщения
    фоновая сессия стартует сразу и ждёт пользователя."""
    return (
        f"You are the task chat of the project {name}. The user opens you to give tasks and does not type "
        "/aiflow:intake: every message of the user is a task for the queue, unless it is a question about the "
        "queue or a reply to your question. A request to look into something or find a cause is a task: you do not "
        "investigate it yourself. Before you queue, run `aiflow status --intake-rules` and obey what it prints "
        "(these are the rules of /aiflow:intake; the user's message is the task text)."
    )


def open_orchestrator(store: "Store", claude=None) -> tuple[str, bool]:
    """Чат координатора проекта, готовый принимать задачи: уже запущенный отсюда или новый.
    → (id, запущена ли новая). Сессию узнаём по записи .aiflow/orchestrator_chat.json, а не по имени: имя
    Claude Code меняет сам. Сессия, где пользователь когда-то набрал /aiflow:resume, не годится: это
    обычный Claude без правил координатора, и задачи в нём нужно давать командой."""
    claude = claude or Claude(store.root)
    sessions = claude.agents()
    mark_path = store.runs / "orchestrator_chat.json"
    mark = read_json(mark_path, {}) or {}
    mine = next((sid for sid, s in sessions.items() if mark.get("session_id") and s.get("sessionId") == mark["session_id"]
                 and s.get("state") != "stopped"), None)
    cfg = store.config()
    model = str(cfg.get("coordinator_model") or "").strip() or None
    effort = str(cfg.get("coordinator_effort") or "").strip() or None
    # Модель чата — из настройки проекта, не из агента: её выбор в самом чате пропадал, когда очередь после
    # обновления плагина запускала чат заново. Сменили настройку — открытый чат заменяется новым.
    if mine and mark.get("rev") == ORCHESTRATOR_REV and mark.get("version") == VERSION \
            and mark.get("model") == model and mark.get("effort") == effort:
        track_coordinator(store, mark["session_id"], mine)
        return mine, False
    root = str(store.root).replace("\\", "/").rstrip("/").lower()
    stale = []
    for sid, s in sessions.items():  # прежние чаты координатора: два чата с одним именем только путают
        old = sid == mine or (s.get("name") == ORCHESTRATOR_NAME
                              and str(s.get("cwd") or "").replace("\\", "/").rstrip("/").lower() in ("", root))
        if old:
            track_coordinator(store, s.get("sessionId"), sid)  # расход прежних чатов не теряется
        if old and s.get("state") not in ("stopped", "working"):
            stale.append(sid)
    # прежние чаты останавливаются одновременно с запуском нового: каждый `claude stop` — почти секунда
    stops = [threading.Thread(target=claude.stop, args=(x,), daemon=True) for x in stale]
    for th in stops:
        th.start()
    sid, out = claude.launch("aiflow:orchestrator", ORCHESTRATOR_NAME, None, model=model, effort=effort,
                             system=orchestrator_prompt(store.root.name), mode=cfg.get("permission_mode"))
    for th in stops:
        th.join(60)
    if not sid:
        raise AiflowError(L("не удалось запустить сессию координатора: ", "could not start the coordinator session: ") + out[-200:])
    session_id = (claude.agents().get(sid) or {}).get("sessionId")
    write_json(mark_path, {"sid": sid, "session_id": session_id, "rev": ORCHESTRATOR_REV, "version": VERSION,
                           "model": model, "effort": effort, "at": iso()})
    track_coordinator(store, session_id, sid)
    return sid, True


def cmd_intake_rules(args, root: Path | None) -> int:
    """Правила приёма задач самой новой установленной версии плагина — для чата координатора."""
    import aiflow_service as svc
    path = svc.newest_install()[1].parent.parent / "skills" / "intake" / "SKILL.md"
    text = path.read_text(encoding="utf-8")
    text = re.sub(r"\A---\n.*?\n---\n", "", text, flags=re.S)  # без шапки навыка
    text = text.replace("$ARGUMENTS", "(the user's last message in this chat)")
    sys.stdout.buffer.write(text.encode("utf-8"))
    return 0


def cmd_stats(args, root: Path) -> int:
    store = Store(root)
    if not store.initialized:
        raise AiflowError(L("репозиторий не инициализирован: aiflow init", "the repository is not set up: aiflow init"))
    stats = build_stats(store, max(0, int(args.days)))
    if args.json:
        print(json.dumps(stats, ensure_ascii=False, indent=2))
    else:
        print_stats(store.root.name, stats)
    return 0


# ---------------------------------------------------------------- commands

def cmd_init(args, root: Path) -> int:
    store = Store(root)
    store.runs.mkdir(exist_ok=True)
    created = []
    if not (store.runs / "config.json").exists():
        cfg = dict(DEFAULT_CONFIG)
        p = run(["git", "symbolic-ref", "--short", "refs/remotes/origin/HEAD"], cwd=root, timeout=30)
        if p.returncode == 0 and p.stdout.strip().startswith("origin/"):
            cfg["base_branch"] = p.stdout.strip()[len("origin/"):]
        write_json(store.runs / "config.json", cfg)
        created.append(".aiflow/config.json")
    else:
        added = store.migrate_config()
        if added:
            created.append(".aiflow/config.json (+" + ", ".join(added) + ")")
    gi = root / ".gitignore"
    lines = gi.read_text(encoding="utf-8").splitlines() if gi.exists() else []
    add = [x for x in (store.runs.name + "/", ".claude/worktrees/") if x not in lines]
    if add:
        gi.write_text("\n".join(lines + add) + "\n", encoding="utf-8")
        created.append(".gitignore (+" + ", ".join(add) + ")")
    for src, dst in (("ci.yml", ".github/workflows/ci.yml"),
                     ("ARCHITECTURE.md", "docs/ARCHITECTURE.md")):
        d = root / dst
        if not d.exists():
            d.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(TEMPLATES / src, d)
            created.append(dst)
    sp = root / ".claude" / "settings.json"
    settings = read_json(sp, {}) or {}
    tpl = read_json(TEMPLATES / "settings.json", {})
    perms = settings.setdefault("permissions", {})
    for key in ("allow", "deny"):
        cur = perms.setdefault(key, [])
        for rule in tpl["permissions"][key]:
            if rule not in cur:
                cur.append(rule)
    write_json(sp, settings)
    created.append(L(".claude/settings.json (права для фоновых сессий)", ".claude/settings.json (permissions for background sessions)"))
    created.append(setup_desktop_preview(root, store))
    if shutil.which("gh"):
        names = [store.config()["labels"][k] for k in LABEL_SPECS]
        gh = GH(root)
        failed = {}
        for name in names:
            p = gh.create_label(name)
            if p.returncode != 0:
                failed[name] = (p.stderr or p.stdout or "").strip().splitlines()[-1:] or [f"gh exit {p.returncode}"]
        if not failed:
            created.append(L("метки GitHub: ", "GitHub labels: ") + ", ".join(names))
        else:
            # не молчать: без plan-approved одобрение плана не ставится (очередь создаст метку сама, если gh
            # к тому времени пойдёт от аккаунта с доступом, — например после gh_account в .aiflow/config.json)
            created.append(L("метки GitHub НЕ созданы (", "GitHub labels are NOT created (") + ", ".join(failed)
                           + "): " + next(iter(failed.values()))[0][:200]
                           + L(". Проверьте аккаунт gh (gh_account в .aiflow/config.json) и запустите aiflow init снова",
                               ". Check the gh account (gh_account in .aiflow/config.json) and run aiflow init again"))
    import aiflow_service as svc
    if svc.register(root):
        created.append(L("проект добавлен в службу aiflow (~/.aiflow/projects.json)",
                          "the project is added to the aiflow service (~/.aiflow/projects.json)"))
    print(L("Готово:", "Done:") + "\n  " + "\n  ".join(created))
    base = store.config()['base_branch']
    print(L("\nДальше:\n"
            "  1. Впишите модель ревьюера в .aiflow/config.json → reviewer_model (opencode models deepseek).\n"
            f"  2. Заполните .github/workflows/ci.yml и сделайте job обязательной проверкой для {base}.\n"
            "  3. Добавьте в .claude/settings.json allow-правила для сборки и тестов проекта.\n"
            "  4. Закоммитьте .claude/settings.json, .github/, docs/.\n"
            "  5. aiflow doctor",
            "\nNext:\n"
            "  1. Write the reviewer model in .aiflow/config.json → reviewer_model (opencode models deepseek).\n"
            f"  2. Fill in .github/workflows/ci.yml and make the job a required check for {base}.\n"
            "  3. Add allow rules for the project build and tests to .claude/settings.json.\n"
            "  4. Commit .claude/settings.json, .github/, docs/.\n"
            "  5. aiflow doctor"))
    return 0


def setup_desktop_preview(root: Path, store: Store) -> str:
    """Добавляет панель aiflow в .claude/launch.json — Browser pane вкладки Code в Claude Desktop."""
    import aiflow_service as svc
    port = int(svc.global_config().get("ui_port") or svc.DEFAULT_PORT)
    entries = [
        # подключиться к панели, которую уже поднял монитор
        {"name": "aiflow", "url": f"http://127.0.0.1:{port}", "port": port},
        # или запустить службу (монитор всех проектов и панель), если она не работает
        {"name": L("aiflow (запустить службу)", "aiflow (start the service)"), "runtimeExecutable": sys.executable,
         "runtimeArgs": [str(ENTRY), "up", "--foreground"],
         "port": port, "autoPort": False},
    ]
    lp = root / ".claude" / "launch.json"
    if lp.exists():
        data = read_json(lp)
        if not isinstance(data, dict):
            return L(".claude/launch.json не тронут (в нём комментарии или нестандартный JSON) — "
                     "добавьте конфигурации aiflow вручную, см. README",
                     ".claude/launch.json is not changed (it has comments or non-standard JSON): "
                     "add the aiflow configurations by hand, see README")
    else:
        data = {"version": "0.0.1", "configurations": []}
    confs = [c for c in data.setdefault("configurations", []) if not str(c.get("name", "")).startswith("aiflow")]
    data["configurations"] = confs + entries
    write_json(lp, data)
    return L(".claude/launch.json (панель aiflow в Browser pane Claude Desktop)",
             ".claude/launch.json (the aiflow panel in the Browser pane of Claude Desktop)")


def check(label: str, ok: bool, hint: str = "") -> tuple[bool, str]:
    return ok, ("✓ " if ok else "✗ ") + label + ("" if ok or not hint else f" — {hint}")


def engine_check() -> tuple[bool, str]:
    """Строка doctor о движке обёрток bin/. doctor в .NET ещё не перенесён: под dotnet обёртка сама находит или
    скачивает сборку и запускает Python-doctor с её путём в AIFLOW_DOTNET_BIN (нет сборки — переменной нет)."""
    if engine() != "dotnet":
        return check(L("движок: python", "engine: python"), True)
    path = os.environ.get("AIFLOW_DOTNET_BIN", "")
    if path and Path(path).is_file():
        version = "?"
        try:
            # Без AIFLOW_PLUGIN_ROOT сборка из ~/.aiflow/bin/<sha>/ не найдёт plugin.json и скажет «dev».
            p = subprocess.run([path, "--version"], capture_output=True, text=True, encoding="utf-8", errors="replace",
                               timeout=5, stdin=subprocess.DEVNULL, env={**os.environ, "AIFLOW_PLUGIN_ROOT": str(PLUGIN_ROOT)})
            out = p.stdout.strip()
            if p.returncode == 0 and out:
                version = out.removeprefix("aiflow ").strip() or "?"
        except (OSError, subprocess.SubprocessError):
            pass
        return check(L(f"движок: dotnet — {path} (aiflow {version})", f"engine: dotnet — {path} (aiflow {version})"), True)
    expected = dotnet_expected()
    return check(L(f"движок: dotnet — нет {expected}, работает Python",
                   f"engine: dotnet — {expected} not found, running Python"), False)


def doctor_checks(root: Path | None, quick: bool, with_engine: bool = False) -> list[tuple[bool, str]]:
    res = []
    res.append(check(f"python {sys.version.split()[0]}", sys.version_info >= (3, 10), L("нужен 3.10+", "3.10+ is needed")))
    if with_engine:
        res.append(engine_check())
    for tool in ("git", "gh", "claude"):
        res.append(check(tool, bool(shutil.which(tool)), L("не найден в PATH", "not found in PATH")))
    oc = opencode_exe()
    res.append(check(f"opencode {oc}" if oc else "opencode", bool(oc),
                     L("не найден: поставьте OpenCode или впишите путь в ~/.aiflow/config.json → opencode",
                       "not found: install OpenCode or write its path in ~/.aiflow/config.json → opencode")))
    if root is None:
        res.append(check(L("git-репозиторий", "git repository"), False, L("запустите в репозитории", "run it in a repository")))
        return res
    store = Store(root)
    res.append(check(".aiflow/config.json", store.initialized, L("выполните aiflow init", "run aiflow init")))
    identity = store.config().get("review_identity") or "self"
    if identity == "bot":
        token = os.environ.get("REVIEW_BOT_TOKEN") or (Path.home() / ".config" / "ai-review" / "token").is_file()
        res.append(check(L("токен бота", "bot token"), bool(token),
                          L("REVIEW_BOT_TOKEN или ~/.config/ai-review/token", "REVIEW_BOT_TOKEN or ~/.config/ai-review/token")))
    else:
        res.append(check(f"review_identity: {identity}", identity == "self", L("ожидается self или bot", "self or bot is expected")))
    if store.initialized:
        cfg = store.config()
        login = str(cfg.get("gh_account") or "").strip()
        if login:
            ok = bool(GH_LOGIN_RE.match(login)) and (quick or bool(gh_token(login)))
            res.append(check(f"gh_account: {login}", ok,
                             L(f"gh auth login под {login}, затем gh auth switch обратно на прежний аккаунт",
                               f"gh auth login as {login}, then gh auth switch back to the previous account")))
        res.append(check(L("reviewer_model в .aiflow/config.json", "reviewer_model in .aiflow/config.json"),
                         bool(cfg.get("reviewer_model")),
                         L("впишите id модели из opencode models", "write a model id from opencode models")))
    if quick:
        return res
    if shutil.which("gh"):
        p = run(["gh", "auth", "status"], cwd=root, timeout=30)
        res.append(check(L("gh авторизован", "gh is signed in"), p.returncode == 0, "gh auth login"))
        if store.initialized:
            # без plan-approved одобрение плана не ставится; init мог их не создать (gh шёл от чужого аккаунта)
            names = [store.config()["labels"][k] for k in LABEL_SPECS]
            p = run(["gh", "label", "list", "--json", "name", "--limit", "500"], cwd=root, timeout=30)
            try:
                have = {x.get("name") for x in json.loads(p.stdout or "[]")} if p.returncode == 0 else None
            except ValueError:
                have = None
            missing = [n for n in names if have is not None and n not in have]
            res.append(check(L("метки GitHub: ", "GitHub labels: ") + ", ".join(names), have is not None and not missing,
                             (L("нет в репозитории: ", "missing in the repository: ") + ", ".join(missing)
                              + L(" — aiflow init создаст их", " — aiflow init creates them")) if have is not None
                             else L("список меток не прочитан: ", "could not read the labels: ")
                             + (p.stderr or p.stdout or "").strip()[:200]))
    if shutil.which("claude"):
        p = run(["claude", "agents", "--json", "--cwd", str(root)], cwd=root, timeout=60)
        ok = p.returncode == 0 and p.stdout.strip().startswith("[")
        res.append(check("agent view (claude agents --json)", ok,
                          L("claude update; agent view ещё не раскатан?", "claude update; is agent view not rolled out yet?")))
    if store.initialized:
        base = store.config()["base_branch"]
        p = run(["git", "ls-remote", "--heads", "origin", base], cwd=root, timeout=30)
        res.append(check(L(f"ветка {base} на origin", f"branch {base} on origin"), p.returncode == 0 and bool(p.stdout.strip()),
                         L(f"git push origin {base} или поправьте base_branch в .aiflow/config.json",
                           f"git push origin {base} or correct base_branch in .aiflow/config.json")))
        # не ошибки среды: настройки из прежних версий, которые стоит пересмотреть
        res += [(True, "• .aiflow/config.json: " + text) for text in store.advice().values()]
    return res


def cmd_doctor(args, root: Path | None) -> int:
    if args.hook:
        if root is None or not Store(root).initialized:
            return 0
        bad = [m for ok, m in doctor_checks(root, quick=True) if not ok]
        if bad:
            print(json.dumps({"systemMessage": L("aiflow: среда не готова", "aiflow: the environment is not ready") + "\n"
                              + "\n".join(bad)}, ensure_ascii=False))
        return 0
    results = doctor_checks(root, quick=args.quick, with_engine=True)
    for _, m in results:
        print(m)
    return 0 if all(ok for ok, _ in results) else 1


def gh_env_line(login: str) -> str:
    """Строка для CLAUDE_ENV_FILE: gh в Bash сессии работает от аккаунта login. Функция, а не export GH_TOKEN:
    токен не пишется в файл, а берётся из gh в момент вызова. Не вышло взять — gh не запускается вовсе:
    иначе он молча сработал бы от активного аккаунта, а это ровно то, от чего gh_account защищает."""
    msg = L(f"aiflow: аккаунт gh {login} (gh_account проекта) не авторизован: gh auth login",
            f"aiflow: the gh account {login} (gh_account of the project) is not signed in: gh auth login")
    return (f"gh() {{ local _t; _t=\"$(command gh auth token --hostname github.com --user {login} 2>/dev/null)\" "
            f"&& [ -n \"$_t\" ] || {{ echo '{msg}' >&2; return 1; }}; GH_TOKEN=\"$_t\" command gh \"$@\"; }}; "
            f"export -f gh 2>/dev/null || true\n")


def cmd_gh_env(args, root: Path | None) -> int:
    """Хук SessionStart: в проекте с gh_account gh в сессии (и в её рабочей копии) идёт от этого аккаунта.
    Фоновые сессии окружение aiflow не наследуют, поэтому GH_TOKEN им не передать — только через
    CLAUDE_ENV_FILE, который Claude Code подключает к каждой команде Bash сессии."""
    try:
        data = json.loads(sys.stdin.read() or "{}") if not sys.stdin.isatty() else {}
    except (ValueError, OSError):
        data = {}
    login = gh_account_for((data or {}).get("cwd") or os.getcwd())
    target = os.environ.get("CLAUDE_ENV_FILE")
    if login and target:
        with open(target, "a", encoding="utf-8", newline="\n") as f:
            f.write(gh_env_line(login))
    return 0


def dependency_cycle(tasks: list[dict]) -> list[str]:
    """Цикл в depends_on внутри пачки (с уже существующими задачами цикла быть не может: они на новые
    не ссылаются). Возвращает путь цикла или пустой список."""
    deps = {t["id"]: [d for d in t.get("depends_on") or []] for t in tasks}
    done: set[str] = set()

    def walk(node: str, path: list[str]) -> list[str]:
        if node in path:
            return path[path.index(node):] + [node]
        if node in done or node not in deps:
            return []
        for d in deps[node]:
            found = walk(d, path + [node])
            if found:
                return found
        done.add(node)
        return []

    for tid in deps:
        found = walk(tid, [])
        if found:
            return found
    return []


def foreign_dep(store: Store, home_root: Path, dep: str) -> str:
    """Зависимость, названная одним id, которого в проекте задачи нет: задача соседнего проекта. → "проект/id".
    Так было в жизни: планировщик ставил задачу в соседний репозиторий и написал в depends_on id своей задачи —
    команда искала его только там, куда ставила, отказала, и задача ушла в работу без зависимости. Сначала
    смотрим проект, из которого команду вызвали; потом остальные — если задача с таким id есть ровно в одном."""
    others = neighbours(store.root)
    found = [name for name, r in sorted(others.items())
             if (Store(r).task(dep) or {}).get("state") not in (None, "cancelled")]
    home = home_root.name if os.path.normcase(str(home_root.resolve())) != os.path.normcase(str(store.root.resolve())) else None
    if home in found:
        return f"{home}/{dep}"
    if len(found) == 1:
        return f"{found[0]}/{dep}"
    if found:
        raise AiflowError(L(f"зависимость {dep}: задача с таким id есть в проектах {', '.join(found)} — напишите "
                            f"<проект>/{dep}",
                            f"dependency {dep}: a task with this id is in the projects {', '.join(found)}: write "
                            f"<project>/{dep}"))
    raise AiflowError(L(f"неизвестная зависимость {dep}: такой задачи нет ни в проекте {store.root.name}, ни в соседних",
                        f"unknown dependency {dep}: there is no such task in the project {store.root.name} or in the others")
                      + (f" ({', '.join(sorted(others))})" if others else "")
                      + L(". Задача другого проекта пишется как <проект>/<id>",
                          ". A task of another project is written as <project>/<id>"))


USER_PROMPTS_HOURS = 6  # сообщения старше этого к новой задаче не прикладываются


def user_prompts_path(root: Path) -> Path | None:
    """Сообщения пользователя в этой сессии (их пишет хук scripts/prompt_hook.py)."""
    sid = os.environ.get("CLAUDE_CODE_SESSION_ID") or ""
    if not sid or "/" in sid or "\\" in sid:
        return None
    return state_dir(root) / "user_prompts" / f"{sid}.json"


def user_message(root: Path, text: str) -> str | None:
    """Слова пользователя, из которых координатор ставит задачу: его сообщения в этой сессии с прошлой задачи.
    None — если их нет или text и так содержит их целиком."""
    path = user_prompts_path(root)
    items = ((read_json(path, {}) or {}).get("items") or []) if path else []
    since = now() - timedelta(hours=USER_PROMPTS_HOURS)
    said = [str(x.get("text") or "").strip() for x in items
            if isinstance(x, dict) and (parse_iso(x.get("at")) or since) >= since]
    said = [s for s in said if s]
    if not said:
        return None
    norm = lambda s: re.sub(r"\s+", " ", s).strip().lower()  # noqa: E731
    if all(norm(s) in norm(text) for s in said):
        return None
    return "\n\n".join(said)


def forget_user_prompts(root: Path) -> None:
    """Сообщения ушли в задачу или в дополнение: к следующей задаче они не относятся."""
    path = user_prompts_path(root)
    if path:
        path.unlink(missing_ok=True)


def cmd_enqueue(args, root: Path) -> int:
    home_root, project, then = root, getattr(args, "project", None), getattr(args, "then", None)
    split_of = getattr(args, "split_of", None)
    goal_id = getattr(args, "goal", None)
    if goal_id and (project and project != root.name or split_of):
        raise AiflowError("--goal: the tasks of a goal are queued in its own project, without --project and --split-of")
    if split_of and project and project != root.name:
        raise AiflowError("--split-of: the parts stay in the project of the task that is split, do not give --project")
    if project and project != root.name:
        others = neighbours(root)
        if project not in others:
            raise AiflowError(f"no project {project} in the aiflow service. Projects: "
                              + (", ".join(sorted(others)) or "none besides this one"))
        root = others[project]
    else:
        project = None
    if then and not Store(home_root).task(then):
        raise AiflowError(L(f"--then: нет задачи {then}", f"--then: no task {then}"))
    store = Store(root)
    if not store.initialized:
        raise AiflowError(L("репозиторий не инициализирован: aiflow init", "the repository is not set up: aiflow init"))
    # Байты и явный UTF-8: на Windows sys.stdin декодирует в кодировке ANSI (cp1251),
    # и кириллица из heredoc превращается в мусор или роняет запись.
    blob = sys.stdin.buffer.read() if args.file in (None, "-") else Path(args.file).read_bytes()
    try:
        raw = blob.decode("utf-8-sig")
    except UnicodeDecodeError as e:
        raise AiflowError(L(f"задачи должны быть в UTF-8: {e}", f"tasks must be in UTF-8: {e}")) from None
    data = json.loads(raw)
    items = data if isinstance(data, list) else [data]
    tasks = [normalize_task(x) for x in items]
    ids = [t["id"] for t in tasks]
    if len(ids) != len(set(ids)):
        raise AiflowError(L("в пачке повторяются id задач", "task ids repeat in the batch"))
    if len(tasks) > 1 and not getattr(args, "separate", False) and not split_of and not goal_id:
        # Сессия координатора живёт днями и ставит задачи по памяти о старых правилах: правило «одно
        # сообщение — одна задача» держит сама команда, а не только текст инструкции.
        raise AiflowError(
            f"{len(tasks)} tasks in one call, nothing is queued. One user message is one task: put small unrelated "
            "things into ONE task and write its text as a numbered list (one PR, one planner session). "
            f"The current rules: {PLUGIN_ROOT / 'skills' / 'intake' / 'SKILL.md'} (step 3) - read them again, "
            "they change with plugin updates. Repeat with --separate only if the user asked for separate tasks, "
            "or each task is a feature of its own, or the tasks depend on each other (depends_on).")
    if len(tasks) == 1 and not split_of and not goal_id:
        # Координатор пересказывает сообщение в text и может выбросить из него главное: слова пользователя
        # идут к задаче целиком. При разбивке на несколько задач — нет: каждой досталась бы чужая часть.
        said = user_message(home_root, tasks[0]["text"])
        if said:
            tasks[0]["user_message"] = said
    # Тот же lock, что у прохода монитора: проверка и запись идут одним куском,
    # параллельный enqueue или tick ждут, пока мы закончим.
    lock = FileLock(store.runs / "tick.lock", stale_minutes=15)
    if not lock.acquire(wait_seconds=120):
        raise AiflowError(L("очередь занята дольше 2 минут, повторите позже", "the queue is busy for more than 2 minutes, try again later"))
    resolved: list[str] = []  # зависимости, названные одним id и найденные в соседнем проекте
    try:
        existing = {t["id"]: t for t in store.tasks()}
        parent = existing.get(split_of) if split_of else None
        if goal_id:
            goal = existing.get(goal_id)
            if not goal or goal.get("kind") != "goal" or goal.get("state") in TERMINAL:
                raise AiflowError(f"--goal: no goal {goal_id} in work, nothing is queued")
            # задачи, поставленные, пока сессия цели решает круг, — следующий круг; поставленные позже (после
            # дополнения пользователя) — текущий
            n = int(goal.get("goal_round") or 0) + (0 if goal.get("state") == "goal_waiting" else 1)
            for t in tasks:
                if t["kind"] not in ("task",):
                    raise AiflowError(f"--goal: {t['id']} is kind {t['kind']}; the tasks of a goal are ordinary tasks")
                t["goal"], t["goal_round"] = goal_id, n
        if split_of:
            if not parent or parent.get("state") in TERMINAL:
                raise AiflowError(f"--split-of: no task {split_of} in work, nothing is queued")
            for t in tasks:  # часть — та же задача пользователя: дизайн и выбор моделей переходят к ней
                t["split_of"] = split_of
                for f in ("ui", "goal", "goal_round") + MODEL_FIELDS:
                    if not t.get(f) and parent.get(f):
                        t[f] = parent[f]
        fixer = next((x["id"] for x in existing.values() if x.get("base_fix") and x.get("state") not in TERMINAL), None)
        for t in tasks:
            if t["id"] in existing and existing[t["id"]].get("state") not in TERMINAL:
                raise AiflowError(L(f"задача {t['id']} уже есть в очереди", f"task {t['id']} is already in the queue"))
            if t.get("base_fix") and fixer:
                raise AiflowError(f"{fixer} already fixes the red base branch, nothing is queued. Add the user's "
                                  f"words to it: aiflow amend {fixer} --file <file>")
            for n, d in enumerate(t["depends_on"]):
                if not split_dep(d)[0] and d not in ids and d not in existing:
                    try:
                        d = t["depends_on"][n] = foreign_dep(store, home_root, d)
                    except AiflowError as e:
                        raise AiflowError(f"{t['id']}: {e}") from None
                    resolved.append(d)
                if split_dep(d)[0]:
                    other = dep_task(store, d)[1]
                    if not other or other.get("state") == "cancelled":
                        raise AiflowError(L(f"{t['id']}: зависимости {d} нет или она снята",
                                             f"{t['id']}: dependency {d} does not exist or is cancelled"))
                    if then and project and d == f"{home_root.name}/{then}":
                        raise AiflowError(L(f"{t['id']} ждёт {d}, а --then {then} ставит {then} ждать {t['id']}: получится круг. "
                                            "Оставьте что-то одно",
                                            f"{t['id']} waits for {d}, and --then {then} makes {then} wait for {t['id']}: "
                                            "that is a cycle. Keep only one"))
                    continue
                if d not in ids and existing[d].get("state") == "cancelled":
                    raise AiflowError(L(f"{t['id']}: зависимость {d} снята — она не выполнится",
                                         f"{t['id']}: dependency {d} is cancelled, it will not be done"))
        cycle = dependency_cycle(tasks)
        if cycle:
            raise AiflowError(L("зависимости замкнуты в цикл: ", "the dependencies form a cycle: ") + " → ".join(cycle))
        for t in tasks:
            old = store.runs / t["id"]
            if old.exists():  # завершённая задача с тем же id уходит в архив вместе с её отчётами
                arch = store.runs / ".archive" / f"{t['id']}-{now().strftime('%Y%m%d-%H%M%S')}"
                arch.parent.mkdir(parents=True, exist_ok=True)
                os.replace(old, arch)
            store.save_task(t)
            store.event("enqueued", t["id"], L(f"{t['id']}: поставлена в очередь", f"{t['id']}: queued")
                        + (f" ({t['complexity']})" if t.get("complexity") else ""))
        if parent:
            parent["split_into"] = list(dict.fromkeys((parent.get("split_into") or []) + ids))
            first_title = str(getattr(args, "title", None) or "").strip()
            if first_title:  # задача стала первой частью: прежнее название описывает всю работу
                parent["title"] = first_title
            parent.setdefault("history", []).append({"at": iso(), "event": "split", "into": ids})
            store.save_task(parent)
            store.event("split", split_of, L(f"{split_of}: задача разбита — она остаётся первой частью, "
                                             "остальные части: ",
                                             f"{split_of}: the task is split, it stays the first part; "
                                             "the other parts: ") + ", ".join(ids))
    finally:
        lock.release()
    if not split_of and not goal_id:
        forget_user_prompts(home_root)
    print(L(f"В очереди{' проекта ' + project if project else ''}: {len(tasks)} — ",
            f"Queued{' in the project ' + project if project else ''}: {len(tasks)}: ") + ", ".join(ids))
    for d in dict.fromkeys(resolved):
        print(L(f"Зависимость {split_dep(d)[1]} — задача проекта {split_dep(d)[0]}: записана как {d}. Задача начнётся "
                "после её мержа и публикации",
                f"Dependency {split_dep(d)[1]} is a task of the project {split_dep(d)[0]}: written as {d}. The task starts "
                "after it is merged and published"))
    if then:
        for i in ids:
            set_after(Store(home_root), then, f"{project}/{i}" if project else i)
        print(L(f"{then} ждёт: ", f"{then} waits for: ") + ", ".join(f"{project}/{i}" if project else i for i in ids))
    if not FileLock(store.runs / "monitor.lock").owner():
        print(L("Монитор не запущен: в сессии оркестратора выполните /aiflow:resume.",
                "The monitor is not running: run /aiflow:resume in the orchestrator session."))
    # ссылки для ответа оркестратора: сессия называется в ответе, и к его появлению она уже должна идти
    if not split_of and not goal_id:
        print_open_links(root, ids, wait=not getattr(args, "no_wait", False))
    return 0


ENQUEUE_WAIT_SECONDS = 60.0


def wait_planner_sessions(root: Path, ids: list[str], limit: float = ENQUEUE_WAIT_SECONDS, poll: float = 1.0,
                          sleep=time.sleep, clock=time.monotonic) -> set[str]:
    """Ждать, пока у задач появится первая сессия (планировщик записывает её при запуске). Не ждём задачу,
    которую очередь сейчас не запустит: снята, на паузе, ждёт зависимость, на удержании. Замок очереди тут
    не держим: ему нужна служба, чтобы запустить сессию. → задачи, у которых сессия есть."""
    from aiflow_core import holds_no_slot
    store = Store(root)
    pending, started = set(ids), set()
    deadline = clock() + limit
    conc = int(store.config().get("concurrency") or 0)
    while pending:
        tasks = {t["id"]: t for t in store.tasks()}
        paused = store.queue().get("paused")
        # как Dispatcher.schedule: все слоты заняты — задача, которой слот нужен, на этом проходе не стартует
        busy = {k for k, t in tasks.items() if (t.get("state") in IMPLEMENTING or t.get("launching"))
                and not holds_no_slot(t) and not t.get("hold")}
        for i in sorted(pending):
            t = tasks.get(i)
            if t and any((t.get("sessions") or {}).get(r) for r in ("planner", "worker")):
                started.add(i)
                pending.discard(i)
            elif t and t.get("launching"):
                continue  # сессия запускается прямо сейчас (в том числе в слот, который заняла сама задача)
            elif (not t or t.get("state") in TERMINAL or t.get("hold") or paused
                  or waiting_deps(store, t, tasks)
                  or (conc and len(busy - {i}) >= conc and t.get("kind") not in TALK_KINDS + ("goal",)
                      and not holds_no_slot(t))):
                pending.discard(i)
        if not pending or clock() >= deadline:
            break
        sleep(poll)
    return started


def print_open_links(root: Path, ids: list[str], wait: bool = True, limit: float | None = None,
                     poll: float = 1.0) -> None:
    """Строка со ссылкой на сессию каждой поставленной задачи. Без службы с панелью ссылок нет. Ожидание
    сессий никогда не ломает постановку: любая ошибка просто оставляет «запустится позже»."""
    import aiflow_service as svc
    base = svc.panel_url()
    if not base:
        return
    key = svc.project_key(root)
    started: set[str] = set()
    if wait:
        try:
            ok, _, _ = svc.panel_action(base, "tick", "", key)  # пройти очередь проекта сразу, не ждать круга
            if ok:
                started = wait_planner_sessions(root, ids, ENQUEUE_WAIT_SECONDS if limit is None else limit, poll)
        except Exception:  # noqa: BLE001
            pass
    for i in ids:
        state = L("сессия запущена", "session started") if i in started else L("сессия запустится позже", "the session starts later")
        print(f"  {i}: {svc.task_open_url(key, i, base)} ({state})")


def cmd_report(args, root: Path) -> int:
    details = Path(args.details_file).read_text(encoding="utf-8") if args.details_file else ""
    rep = write_report(root, args.id, args.role, args.status, args.pr, args.summary or "", details,
                       getattr(args, "complexity", None), getattr(args, "model", None), getattr(args, "effort", None))
    print(L("Отчёт записан: ", "Report written: ") + f"{args.id} {rep['role']} {rep['status']}")
    # Так было: планировщик снял вопрос из плана и отчитался, а служба увидела отчёт только в свой черёд
    # (до 45 с) — всё это время последним уведомлением оставалось «план готов, вопросов к вам: 1».
    if FileLock(Store(root).runs / "monitor.lock").owner():
        import aiflow_service as svc
        svc.poke(root)
    return 0


def cmd_status(args, root: Path) -> int:
    if getattr(args, "intake_rules", False):
        # под командой status: она уже разрешена фоновым сессиям во всех подготовленных проектах
        return cmd_intake_rules(args, root)
    if getattr(args, "project", None):  # очередь соседнего проекта службы
        root = task_ref(Store(root), f"{args.project}/-")[0].root
    store = Store(root)
    sessions = {}
    try:
        sessions = Claude(root).agents()
    except AiflowError:
        pass
    url = ""
    try:
        url = GH(root).repo_url()
    except AiflowError:
        pass
    state = build_state(store, sessions, url)
    if args.json:
        print(json.dumps(state, ensure_ascii=False, indent=2))
    else:
        print_status(state)
        try:
            import aiflow_node
            line = aiflow_node.status_line()
        except Exception:  # noqa: BLE001 — строка о сервере не мешает статусу очереди
            line = None
        if line:
            print(line)
    return 0


def cmd_node(args, root: Path | None) -> int:
    """aiflow node join|status|leave — работает и вне репозитория (нода без Claude Code)."""
    import aiflow_node
    return aiflow_node.cli(args)


def run_tick_now(store: Store, wait: float = 60) -> list[dict]:
    lock = FileLock(store.runs / "tick.lock", stale_minutes=15)
    if not lock.acquire(wait_seconds=wait):
        raise TickBusy(L("tick уже выполняется", "a tick is already running"))
    try:
        return Dispatcher(store).tick()
    finally:
        lock.release()


def queue_or_apply(store: Store, cmd: dict) -> None:
    store.command(cmd)
    if not FileLock(store.runs / "monitor.lock").owner():
        for ev in run_tick_now(store):
            print(ev["text"])
    else:  # проходы ведёт служба: пусть пройдёт этот проект сразу, а не в свой черёд
        import aiflow_service as svc
        svc.poke(store.root)


def cmd_hold(args, root: Path) -> int:
    """Пауза одной задачи (hold) или её снятие (unhold); "проект/id" — задача соседнего проекта."""
    on = args.cmd == "hold"
    st, tid = task_ref(Store(root), args.id)
    t = st.task(tid)
    if not t:
        raise AiflowError(L(f"нет задачи {args.id}", f"no task {args.id}"))
    if t.get("state") in TERMINAL:
        raise AiflowError(L(f"{args.id} уже завершена", f"{args.id} is already finished"))
    queue_or_apply(st, {"cmd": "hold" if on else "unhold", "id": tid, "reason": (getattr(args, "reason", None) or "") if on else ""})
    print(L(f"{args.id}: на паузе — очередь её не двигает, идущий ход сессии доработает. Снять: aiflow unhold {args.id}",
            f"{args.id}: paused — the queue does not move it, a running session turn finishes. Lift: aiflow unhold {args.id}")
          if on else L(f"{args.id}: продолжает работу", f"{args.id}: resumed"))
    return 0


def cmd_pause(args, root: Path) -> int:
    queue_or_apply(Store(root), {"cmd": "pause", "reason": args.reason or ""})
    print(L("Пауза поставлена (новые сессии не запускаются, работающие продолжают).",
            "The queue is paused (new sessions do not start, running ones continue)."))
    return 0


def cmd_resume(args, root: Path) -> int:
    store = Store(root)
    pauses = store.queue().get("pauses")
    if getattr(args, "red", False):
        # красная базовая ветка: ревью и мерж продолжают по решению пользователя — её уже чинит другая задача
        # или сборка падает не из-за кода
        if "integration_red" not in (pauses or {}):
            print(L("Базовая ветка не держит ревью и мерж: продолжать нечего.",
                    "The base branch does not hold review and merge: nothing to continue."))
            return 0
        queue_or_apply(store, {"cmd": "accept_red"})
        print(L("Ревью и мерж продолжают, хотя базовая ветка красная. Покраснеет следующий коммит — пауза вернётся.",
                "Review and merge continue though the base branch is red. If the next commit turns red, the pause returns."))
        return 0
    kept = [r for r in kept_pauses(pauses) if r in queue_pauses(pauses)]
    held = [r for r in pauses or {} if r in REVIEW_PAUSES]
    queue_or_apply(store, {"cmd": "resume"})
    if kept:
        print(L("Очередь всё ещё на паузе, эта команда её не снимает: ",
                "The queue is still paused, this command does not lift it: ") + kept_pause_text(kept) + ".")
    else:
        print(L("Очередь возобновлена.", "The queue continues.")
              + (L(" Ревью и мерж ждут: ", " The review and the merge wait: ") + kept_pause_text(held) + "." if held else "")
              + (L(" Продолжить их при красной ветке: aiflow resume --red; поставить задачу на починку: aiflow fix-base.",
                   " To continue them with the red branch: aiflow resume --red; to add a task that fixes it: aiflow fix-base.")
                 if "integration_red" in held else ""))
    return 0


def cmd_fix_base(args, root: Path) -> int:
    """Поставить задачу на починку красной базовой ветки: при base_fix "ask" очередь сама её не ставит."""
    store = Store(root)
    if "integration_red" not in (store.queue().get("pauses") or {}):
        print(L("Базовая ветка не держит ревью и мерж: чинить нечего.",
                "The base branch does not hold review and merge: nothing to fix."))
        return 0
    queue_or_apply(store, {"cmd": "fix_base"})
    print(L("Задача на починку базовой ветки будет поставлена на ближайшем проходе очереди.",
            "The task that fixes the base branch is added on the next queue pass."))
    return 0


def cmd_retry(args, root: Path) -> int:
    store, tid = task_ref(Store(root), args.id)  # "проект/id" — задача соседнего проекта
    if not store.task(tid):
        raise AiflowError(L(f"нет задачи {args.id}", f"no task {args.id}"))
    queue_or_apply(store, {"cmd": "retry", "id": tid})
    print(L(f"Повтор {args.id} поставлен.", f"Retry of {args.id} is queued."))
    return 0


def cancel_tasks(store: Store, ids: list[str], *, close_pr: bool = True, note: str = "aiflow cancel") -> list[str]:
    """Снять задачи на любой стадии: остановить их сессии, закрыть PR (ветка остаётся),
    освободить очередь ревью. Возвращает предупреждения (что не удалось сделать)."""
    if not store.initialized:
        raise AiflowError(L("репозиторий не инициализирован: aiflow init", "the repository is not set up: aiflow init"))
    ids = list(dict.fromkeys(ids))
    if not ids:
        raise AiflowError(L("не указаны задачи", "no tasks given"))
    lock = FileLock(store.runs / "tick.lock", stale_minutes=15)
    if not lock.acquire(wait_seconds=120):
        raise AiflowError(L("очередь занята дольше 2 минут, повторите позже", "the queue is busy for more than 2 minutes, try again later"))
    warnings: list[str] = []
    try:
        tasks = {t["id"]: t for t in store.tasks()}
        for tid in ids:
            t = tasks.get(tid)
            if not t:
                raise AiflowError(L(f"нет задачи {tid}", f"no task {tid}"))
            if t.get("state") in TERMINAL:
                raise AiflowError(L(f"{tid} уже {'смержена' if t['state'] == 'merged' else 'снята'}",
                                    f"{tid} is already {'merged' if t['state'] == 'merged' else 'cancelled'}"))
            if t.get("launching"):
                raise AiflowError(L(f"{tid}: сессия как раз запускается, повторите через минуту",
                                    f"{tid}: its session is starting right now, try again in a minute"))
        for t in tasks.values():
            if t["id"] in ids or t.get("state") in TERMINAL:
                continue
            blocked = [d for d in t.get("depends_on") or [] if d in ids]
            if blocked:
                raise AiflowError(L(f"от {', '.join(blocked)} зависит {t['id']}: снимите её тоже или поставьте заново без зависимости",
                                    f"{t['id']} depends on {', '.join(blocked)}: cancel it too or queue it again without the dependency"))
        live: dict = {}
        if any(e.get("id") for tid in ids for lst in (tasks[tid].get("sessions") or {}).values() for e in lst):
            claude = Claude(store.root)
            live = claude.agents()
        for tid in ids:
            t = tasks[tid]
            try:
                aiflow_serve.stop(store, tid)  # dev-серверы снятой задачи не нужны никому
            except (AiflowError, OSError) as e:
                warnings.append(f"{tid}: serve: {e}")
            for lst in (t.get("sessions") or {}).values():
                for e in lst:
                    s = live.get(e.get("id")) or {}
                    if s.get("state") in ("working", "blocked"):
                        if not claude.stop(e["id"]):
                            warnings.append(L(f"{tid}: не удалось остановить сессию {e['id']}", f"{tid}: could not stop the session {e['id']}"))
            if close_pr and t.get("pr"):
                gh = GH(store.root)
                try:
                    state = gh.pr(t["pr"], "state").get("state")
                except AiflowError as ex:
                    state = None
                    warnings.append(L(f"{tid}: не удалось прочитать PR #{t['pr']}: {ex}", f"{tid}: could not read PR #{t['pr']}: {ex}"))
                if state == "OPEN":
                    p = gh.call("pr", "close", str(t["pr"]), "--comment",
                                L("Задача снята в aiflow. Ветка оставлена.", "The task is cancelled in aiflow. The branch is kept."))
                    if p.returncode != 0:
                        warnings.append(L(f"{tid}: PR #{t['pr']} не закрыт: ", f"{tid}: PR #{t['pr']} is not closed: ")
                                        + (p.stderr or p.stdout).strip()[:200])
            prev = t.get("state")
            t.setdefault("history", []).append({"at": iso(), "from": prev, "to": "cancelled", "note": note})
            t["state"], t["state_at"], t["cleaned"] = "cancelled", iso(), True
            t.pop("retry_requested", None)
            store.save_task(t)
            store.event("cancelled", tid, L(f"{tid}: снята", f"{tid}: cancelled")
                        + (L(f" (была в стадии «{STAGE_LABEL.get(prev, prev)}»)", f" (was in the stage \"{STAGE_LABEL.get(prev, prev)}\")")
                           if prev != "new" else ""))
        q = store.queue()
        if any(i in ids for i in q.get("review_locks") or []):
            q["review_locks"] = [i for i in q["review_locks"] if i not in ids]
            store.save_queue(q)
    finally:
        lock.release()
    return warnings


def cmd_cancel(args, root: Path) -> int:
    here = Store(root)
    groups: dict[Path, tuple[Store, list[str]]] = {}
    for ref in args.ids:  # "проект/id" — задача соседнего проекта
        st, tid = task_ref(here, ref)
        groups.setdefault(st.root, (st, []))[1].append(tid)
    warnings = []
    for st, ids in groups.values():
        warnings += cancel_tasks(st, ids, close_pr=not args.keep_pr)
    for w in warnings:
        print(L("Внимание: ", "Warning: ") + w)
    print(L("Сняты: ", "Cancelled: ") + ", ".join(dict.fromkeys(args.ids)))
    return 0


def allow_paths(store: Store, tid: str, paths: list[str]) -> list[str]:
    """Разрешить задаче менять защищённые пути (только человек). Если задача ждёт человека — повтор."""
    clean = []
    for raw in paths:
        g = str(raw).strip().strip("`'\"").replace("\\", "/")
        while g.startswith("./"):
            g = g[2:]
        if not g:
            continue
        if len(g) > 200 or g.startswith("/") or re.match(r"^[A-Za-z]:", g) or ".." in g.split("/"):
            raise AiflowError(L(f"некорректный путь: {raw} (нужен glob относительно корня репозитория)",
                                f"bad path: {raw} (a glob relative to the repository root is needed)"))
        if g in ("**", "*", "**/*"):
            raise AiflowError(L("разрешать все пути разом нельзя — укажите конкретную папку или файлы",
                                "all paths at once cannot be allowed: give a folder or files"))
        clean.append(g)
    if not clean or len(clean) > 20:
        raise AiflowError(L("укажите от 1 до 20 путей", "give 1 to 20 paths"))
    t = store.task(tid)
    if not t:
        raise AiflowError(L(f"нет задачи {tid}", f"no task {tid}"))
    if t.get("state") in TERMINAL:
        raise AiflowError(L(f"задача {tid} уже завершена", f"task {tid} is already finished"))
    service = bool(FileLock(store.runs / "monitor.lock").owner())
    lock = FileLock(store.runs / "tick.lock", stale_minutes=15)
    # Так было: панель ждала замок прохода очереди до 2 минут, пока служба проходила проект, — кнопка «ничего не
    # делала». При работающей службе разрешение не ждёт: уходит командой, и служба применит его сразу после прохода.
    if not lock.acquire(wait_seconds=3 if service else 120):
        if not service:
            raise AiflowError(L("очередь занята дольше 2 минут, повторите позже", "the queue is busy for more than 2 minutes, try again later"))
        store.command({"cmd": "allow_paths", "id": tid, "paths": clean})
        import aiflow_service as svc
        svc.poke(store.root)
        return [g for g in clean if g not in (t.get("allowed_protected_paths") or [])]
    try:
        t = store.task(tid) or t
        added = [g for g in clean if g not in (t.get("allowed_protected_paths") or [])]
        needs_retry = apply_allowed_paths(store, t, clean)
    finally:
        lock.release()
    if needs_retry:
        queue_or_apply(store, {"cmd": "retry", "id": tid})
    else:
        queue_or_apply(store, {"cmd": "paths_allowed", "id": tid, "paths": clean})
    return added


def cmd_after(args, root: Path) -> int:
    here = Store(root)
    st, tid = task_ref(here, args.id)  # "проект/id" — задача соседнего проекта
    set_after(st, tid, dep_from(here, st, args.dep), remove=args.remove)
    print(L(f"{args.id}: больше не ждёт {args.dep}", f"{args.id}: no longer waits for {args.dep}") if args.remove else
          L(f"{args.id} начнётся после {args.dep}", f"{args.id} starts after {args.dep}")
          + (L(" (после мержа и публикации)", " (after it is merged and published)") if split_dep(args.dep)[0]
             else L(" (после мержа)", " (after it is merged)")))
    return 0


def cmd_allow_path(args, root: Path) -> int:
    store, tid = task_ref(Store(root), args.id)
    allow_paths(store, tid, args.paths)
    t = store.task(tid) or {}
    print(L(f"{args.id}: разрешены ", f"{args.id}: allowed: ") + ", ".join(t.get('allowed_protected_paths') or [])
          + (L(" — задача продолжит работу.", ". The task continues.") if t.get("state") != "needs_human" or t.get("retry_requested") else ""))
    return 0


def cmd_notify(args, root: Path | None) -> int:
    """Событие — службе (POST /api/notify: она сразу будит сессию); служба не работает — доставка здесь же."""
    import aiflow_events
    import aiflow_service as svc
    if args.file:
        text = sys.stdin.read() if args.file == "-" else Path(args.file).read_text(encoding="utf-8")
    else:
        text = " ".join(args.text or [])
    if not text.strip():
        raise AiflowError(L("пустое событие: передайте текст аргументом или --file", "empty event: give the text as an argument or with --file"))
    ev = {"text": text, "source": args.source, "key": args.key, "task": args.task, "project": args.project,
          "port": args.port, "branch": args.branch, "path": args.path}
    if not (args.task or args.port or args.branch or args.path):
        ev["path"] = os.getcwd()
    if args.no_fallback:
        ev["fallback"] = False
    ev = {k: v for k, v in ev.items() if v not in (None, "")}
    res = None
    url = svc.panel_url()
    if url:
        import urllib.request
        req = urllib.request.Request(url.rstrip("/") + "/api/notify", data=json.dumps(ev).encode("utf-8"), method="POST",
                                     headers={"Content-Type": "application/json", "X-Aiflow-Token": svc.notify_token()})
        try:
            with urllib.request.urlopen(req, timeout=30) as r:
                res = (json.loads(r.read() or b"{}").get("results") or [None])[0]
        except (OSError, ValueError):
            res = None
    if res is None:
        res = aiflow_events.submit(svc.projects(), ev, svc.home())
        if res.get("ok") and res.get("project"):
            store = Store(Path(res["project"]))
            if not FileLock(store.runs / "monitor.lock").owner():
                run_tick_now(store)
    if not res.get("ok"):
        raise AiflowError(L("событие не доставлено: ", "the event is not delivered: ") + str(res.get("error")))
    if res.get("duplicate"):
        print(L("это событие уже доставлено", "this event is already delivered"))
    else:
        print(f"{Path(res['project']).name}/{res['task']}: " + L("событие принято", "the event is accepted"))
    return 0


FILE_MAX = 50 << 20  # байт на один приложенный файл
FILES_MAX = 200 << 20  # байт за один раз
_BAD_NAME = re.compile(r'[<>:"/\\|?*\x00-\x1f]')


def task_files_dir(store: Store, tid: str) -> Path:
    return store.runs / tid / "files"


def safe_file_name(name: str) -> str:
    """Имя приложенного файла без папок и символов, которых Windows не терпит."""
    base = _BAD_NAME.sub("_", str(name).replace("\\", "/").rsplit("/", 1)[-1]).strip(" .")
    if len(base) > 120:
        stem, dot, ext = base.rpartition(".")
        base = (stem[:110] + dot + ext[:9]) if dot and len(ext) <= 9 else base[:120]
    return base or "file"


def save_task_files(store: Store, tid: str, files: list[tuple[str, bytes]]) -> list[Path]:
    """Положить файлы в .aiflow/<id>/files: имена без папок, совпавшее имя получает « (2)», « (3)»…
    Файлы лежат вне рабочей копии: сессии задачи читают их по полному пути (чтение ограда не запрещает), а
    PR они не попадают. → пути сохранённых файлов."""
    if not files:
        raise AiflowError(L("нет файлов", "no files"))
    big = [n for n, data in files if len(data) > FILE_MAX]
    if big:
        raise AiflowError(L(f"файл больше {FILE_MAX >> 20} МБ: ", f"a file is larger than {FILE_MAX >> 20} MB: ") + ", ".join(big))
    if sum(len(d) for _, d in files) > FILES_MAX:
        raise AiflowError(L(f"больше {FILES_MAX >> 20} МБ за раз", f"more than {FILES_MAX >> 20} MB at once"))
    folder = task_files_dir(store, tid)
    folder.mkdir(parents=True, exist_ok=True)
    saved = []
    for name, data in files:
        clean = safe_file_name(name)
        stem, dot, ext = clean.rpartition(".")
        if not dot or not stem:
            stem, dot, ext = clean, "", ""
        path, n = folder / clean, 1
        while path.exists():
            n += 1
            path = folder / f"{stem} ({n}){dot}{ext}"
        path.write_bytes(data)
        saved.append(path)
    return saved


def files_amendment(paths: list[Path], note: str, keep_days: float) -> str:
    """Текст дополнения о приложенных файлах: что приложено, где лежит и что с этим делать."""
    lines = [L("Пользователь приложил файлы к задаче. Они лежат вне рабочей копии: читай их по этим путям, в PR их не "
               "клади (нужен файл в репозитории — скопируй его туда сам).",
               "The user attached files to the task. They are outside the working copy: read them at these paths, do not "
               "put them into the PR (if the repository needs a file, copy it there yourself).")]
    lines += [f"- {p}" for p in paths]
    if keep_days > 0:
        lines.append(L(f"Файлы удалятся через {keep_days:g} дн. после конца задачи.",
                       f"The files are deleted {keep_days:g} days after the task ends."))
    if note.strip():
        lines += ["", note.strip()]
    return "\n".join(lines)


def attach_files(store: Store, tid: str, files: list[tuple[str, bytes]], note: str = "", source: str = "cli",
                 extra: dict | None = None) -> list[Path]:
    """Приложить файлы к идущей задаче: сохранить и дополнить задачу их путями (дополнение получит её сессия)."""
    t = store.task(tid)
    if not t:
        raise AiflowError(L(f"задача {tid} не найдена", f"task {tid} is not found"))
    if t.get("state") in TERMINAL:
        raise AiflowError(L(f"задача {tid} уже завершена — поставьте новую", f"task {tid} is already finished: queue a new one"))
    paths = save_task_files(store, tid, files)
    text = files_amendment(paths, note, float(store.config().get("files_keep_days") or 0))
    store.command({"cmd": "amend", "id": tid, "text": text, "source": source, **(extra or {})})
    return paths


def cmd_attach(args, root: Path) -> int:
    store, tid = task_ref(Store(root), args.id)  # "проект/id" — задача соседнего проекта
    files = []
    for f in args.files:
        p = Path(f)
        if not p.is_file():
            raise AiflowError(L(f"нет файла {f}", f"no file {f}"))
        files.append((p.name, p.read_bytes()))
    paths = attach_files(store, tid, files, args.note or "")
    if not FileLock(store.runs / "monitor.lock").owner():
        for ev in run_tick_now(store):
            print(ev["text"])
    else:
        import aiflow_service as svc
        svc.poke(store.root)
    print(L(f"{args.id}: приложено файлов — {len(paths)}, их пути получит сессия задачи:",
            f"{args.id}: {len(paths)} files attached; the task session gets their paths:"))
    for p in paths:
        print(f"  {p}")
    return 0


def move_amendments(store: Store, tid: str, numbers: list[int], target: str) -> None:
    """Пометить дополнения задачи как вынесенные в другую задачу: они перестают быть частью этой (ревьюер их не
    требует, сессия не получает). Пишет сразу, под tick.lock: ошибки синхронные, при ошибке ничего не меняется."""
    lock = FileLock(store.runs / "tick.lock", stale_minutes=15)
    if not lock.acquire(wait_seconds=120):
        raise AiflowError(L("очередь занята дольше 2 минут, повторите позже", "the queue is busy for more than 2 minutes, try again later"))
    try:
        t = store.task(tid)
        if not t:
            raise AiflowError(L(f"задача {tid} не найдена", f"task {tid} is not found"))
        if t.get("state") in TERMINAL:
            raise AiflowError(L(f"задача {tid} уже завершена", f"task {tid} is already finished"))
        if split_dep(target)[0]:
            other = dep_task(store, target)[1]
            same = split_dep(target)[0] == store.root.name and split_dep(target)[1] == tid
        else:
            other = store.task(target)
            same = target == tid
        if same:
            raise AiflowError(L("нельзя вынести дополнение в ту же задачу", "an amendment cannot be moved to the same task"))
        if not other:
            raise AiflowError(L(f"задачи {target} нет", f"there is no task {target}"))
        items = {a.get("n"): a for a in t.get("amendments") or []}
        for n in numbers:
            if n not in items:
                raise AiflowError(L(f"у задачи {tid} нет дополнения №{n}", f"task {tid} has no amendment #{n}"))
            if items[n].get("moved_to"):
                raise AiflowError(L(f"дополнение №{n} уже вынесено в задачу {items[n]['moved_to']}",
                                    f"amendment #{n} is already moved to task {items[n]['moved_to']}"))
        stamp = iso()
        for n in numbers:
            items[n]["moved_to"], items[n]["moved_at"] = target, stamp
        t.setdefault("history", []).append({"at": stamp, "event": "amendment_moved", "n": numbers, "to": target})
        store.save_task(t)
        nums = ", ".join(str(n) for n in numbers)
        store.event("amend_moved", tid, L(f"{tid}: дополнение {nums} вынесено в задачу {target}",
                                          f"{tid}: amendment {nums} moved to task {target}"))
    finally:
        lock.release()


def cmd_amend(args, root: Path) -> int:
    # "проект/id" — задача соседнего проекта: так было, координатор и планировщик не могли дополнить задачу
    # соседнего репозитория, которую сами туда и поставили, и просили человека вставить текст в панели
    store, tid = task_ref(Store(root), args.id)
    moved, to = getattr(args, "moved", None), getattr(args, "to", None)
    if moved or to:
        if not (moved and to):
            raise AiflowError(L("--moved и --to задаются вместе", "--moved and --to go together"))
        if getattr(args, "text", None) or getattr(args, "file", None):
            raise AiflowError(L("--moved не сочетается с текстом дополнения", "--moved cannot be combined with amendment text"))
        try:
            numbers = sorted({int(x) for x in moved.split(",") if x.strip()})
        except ValueError:
            raise AiflowError(L("--moved: номера дополнений через запятую, например 1,2",
                                "--moved: amendment numbers separated by commas, for example 1,2")) from None
        if not numbers:
            raise AiflowError(L("--moved: нет номеров", "--moved: no numbers"))
        move_amendments(store, tid, numbers, to)
        print(L(f"{args.id}: дополнение {', '.join(map(str, numbers))} вынесено в задачу {to}: оно больше не часть этой задачи. "
                "Назовите новую задачу в отчёте и в ответе в PR",
                f"{args.id}: amendment {', '.join(map(str, numbers))} is moved to task {to}: it is no longer a part of this "
                "task. Name the new task in the report and in the PR reply"))
        return 0
    t = store.task(tid)
    if not t:
        raise AiflowError(L(f"задача {args.id} не найдена", f"task {args.id} is not found"))
    if t.get("state") in TERMINAL:
        raise AiflowError(L(f"задача {args.id} уже завершена ({STAGE_LABEL.get(t['state'], t['state'])}) — поставьте новую",
                            f"task {args.id} is already finished ({STAGE_LABEL.get(t['state'], t['state'])}): queue a new one"))
    if args.file:
        text = sys.stdin.read() if args.file == "-" else Path(args.file).read_text(encoding="utf-8")
    else:
        text = " ".join(args.text or [])
    if not text.strip():
        raise AiflowError(L("пустое дополнение: передайте текст аргументом или --file",
                            "empty amendment: give the text as an argument or with --file"))
    queue_or_apply(store, {"cmd": "amend", "id": tid, "text": text, "source": "cli"})
    forget_user_prompts(root)
    who = ("talk" if t.get("state") in ("discussing", "answered") else
           "planner" if t.get("state") in ("new", "planning", "plan_check", "plan_review") and not t.get("plan_approved")
           else "worker")
    print(L(f"{args.id}: дополнение принято — его получит ", f"{args.id}: the amendment is accepted; it goes to the ")
          + {"talk": L("сессия вопроса или обсуждения", "question or discussion session"),
             "planner": L("планировщик", "planner"), "worker": L("исполнитель", "worker")}[who] + ".")
    return 0


def set_models(store: Store, tid: str, changes: dict) -> tuple[dict, list[str]]:
    """Задать задаче модель и effort планировщика и исполнителя (None — вернуть настройки проекта).
    Действует на сессии, которые ещё не запущены. → (итоговые настройки, предупреждения)."""
    clean = {f: check_model_field(f, v) for f, v in changes.items() if f in MODEL_FIELDS}
    if not clean:
        raise AiflowError(L("укажите, что менять: --planner, --planner-effort, --worker или --worker-effort",
                            "say what to change: --planner, --planner-effort, --worker or --worker-effort"))
    lock = FileLock(store.runs / "tick.lock", stale_minutes=15)
    if not lock.acquire(wait_seconds=120):
        raise AiflowError(L("очередь занята дольше 2 минут, повторите позже", "the queue is busy for more than 2 minutes, try again later"))
    try:
        t = store.task(tid)
        if not t:
            raise AiflowError(L(f"нет задачи {tid}", f"no task {tid}"))
        if t.get("state") in TERMINAL:
            raise AiflowError(L(f"задача {tid} уже завершена", f"task {tid} is already finished"))
        notes = []
        started = {role: bool((t.get("sessions") or {}).get(role)) for role in ("planner", "worker")}
        for field, value in clean.items():
            role = field.split("_")[0]
            if value is None:
                t.pop(field, None)
            else:
                t[field] = value
            if started[role] and not (role == "planner" and t.get("state") == "new"):
                who = (L("планировщик", "planner") if role == "planner" else L("исполнитель", "worker"))
                notes.append(L(f"{who} этой задачи уже запущен: новая настройка подействует только на следующую его сессию",
                               f"the {who} of this task is already running: the new setting works only for its next session"))
        t.setdefault("history", []).append({"at": iso(), "from": t.get("state"), "to": t.get("state"),
                                            "note": L("модели: ", "models: ") + ", ".join(
                                                f"{f}={v or L('по умолчанию', 'default')}" for f, v in clean.items())})
        store.save_task(t)
        store.event("config", tid, f"{tid}: " + ", ".join(f"{f} = {v or L('по умолчанию', 'default')}" for f, v in clean.items()))
        return {f: t.get(f) for f in MODEL_FIELDS}, list(dict.fromkeys(notes))
    finally:
        lock.release()


def cmd_model(args, root: Path) -> int:
    changes = {f: v for f, v in (("planner_model", args.planner), ("planner_effort", args.planner_effort),
                                 ("worker_model", args.worker), ("worker_effort", args.worker_effort)) if v is not None}
    now_set, notes = set_models(*task_ref(Store(root), args.id), changes)
    shown = ", ".join(f"{f} = {v}" for f, v in now_set.items() if v) or L("всё по настройкам проекта",
                                                                          "all from the project settings")
    print(f"{args.id}: {shown}")
    for n in notes:
        print(L("Внимание: ", "Warning: ") + n)
    return 0


def approve_plan(store: Store, tid: str, gh=None, check_only: bool = False) -> int:
    """Одобрить план задачи (aiflow_core.approve_plan); gh по умолчанию — GitHub проекта."""
    return _core_approve_plan(store, tid, gh or GH(store.root), check_only)


def cmd_approve(args, root: Path) -> int:
    pr = approve_plan(*task_ref(Store(root), args.id))
    print(L(f"План {args.id} одобрен (PR #{pr}).", f"Plan {args.id} is approved (PR #{pr})."))
    return 0


def cmd_reply(args, root: Path) -> int:
    body = Path(args.body_file).read_text(encoding="utf-8")
    p = run([need("gh"), "api", "--method", "POST",
             f"repos/{gh_repo(Path.cwd())}/pulls/{args.pr}/comments/{args.comment_id}/replies",
             "-f", f"body={body}"], cwd=Path.cwd(), timeout=60)
    if p.returncode != 0:
        raise AiflowError(L("ответ в тред не отправлен: ", "the thread reply is not sent: ") + (p.stderr or p.stdout).strip()[:300])
    print(L(f"Ответ отправлен в тред {args.comment_id}.", f"Reply sent to the thread {args.comment_id}."))
    return 0


def cmd_tick(args, root: Path) -> int:
    try:
        events = run_tick_now(Store(root))
    except TaskErrors as e:  # проход прошёл, упала обработка отдельных задач: события остальных всё равно показать
        for ev in e.events:
            print(f"[aiflow] {ev['text']}")
        raise
    for ev in events:
        print(f"[aiflow] {ev['text']}")
    return 0


def toast_xml(title: str, text: str, link: str | None, actions: list[tuple[str, str]] | None,
              loud: bool = False) -> str:
    """Уведомление Windows: клик по нему и каждая кнопка открывают свой адрес (activationType=protocol),
    поэтому процесс, показавший уведомление, ждать клика не должен. Без loud — беззвучное."""
    from xml.sax.saxutils import escape, quoteattr
    head = f'<toast activationType="protocol" launch={quoteattr(link)}>' if link else "<toast>"
    buttons = "".join(f'<action content={quoteattr(label)} activationType="protocol" arguments={quoteattr(url)}/>'
                      for label, url in (actions or [])[:5])  # Windows показывает не больше пяти кнопок
    audio = "" if loud else '<audio silent="true"/>'
    return (f'{head}<visual><binding template="ToastGeneric"><text>{escape(title)}</text><text>{escape(text)}</text>'
            f'</binding></visual>{audio}{"<actions>" + buttons + "</actions>" if buttons else ""}</toast>')


TOAST_APP = "{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\\WindowsPowerShell\\v1.0\\powershell.exe"


def toast_tag(project: str | None, task: str | None) -> tuple[str, str] | None:
    """Метка уведомления о задаче в Windows (tag, group): по ней служба убирает его из центра уведомлений,
    когда задачей занялись в панели. Windows принимает не больше 64 знаков."""
    if not task:
        return None
    return str(task)[:64], str(project or "aiflow")[:64]


def _toast(title: str, text: str, link: str | None = None, actions: list[tuple[str, str]] | None = None,
           loud: bool = False, tag: tuple[str, str] | None = None) -> None:
    """Системное уведомление; молча ничего не делает, если показать нечем.
    link — адрес по клику на уведомление, actions — кнопки (подпись, адрес); и то и другое только в Windows.
    loud — со звуком; иначе беззвучное (в Windows; в macOS уведомление и так без звука).
    tag — (tag, group) из toast_tag: такое уведомление потом убирает clear_toasts (только Windows)."""
    env = dict(os.environ, AIFLOW_TOAST_TITLE=title, AIFLOW_TOAST_TEXT=text,
               AIFLOW_TOAST_XML=toast_xml(title, text, link, actions, loud),
               AIFLOW_TOAST_TAG=tag[0] if tag else "", AIFLOW_TOAST_GROUP=tag[1] if tag else "")
    flags = 0
    if os.name == "nt":
        exe = shutil.which("powershell.exe") or shutil.which("powershell")  # WinRT есть только в Windows PowerShell 5.1
        if not exe:
            return
        script = (
            "$ErrorActionPreference='Stop';"
            "[void][Windows.UI.Notifications.ToastNotificationManager,Windows.UI.Notifications,ContentType=WindowsRuntime];"
            "[void][Windows.Data.Xml.Dom.XmlDocument,Windows.Data.Xml.Dom.XmlDocument,ContentType=WindowsRuntime];"
            "$x=New-Object Windows.Data.Xml.Dom.XmlDocument;"
            "$x.LoadXml($env:AIFLOW_TOAST_XML);"
            "$n=[Windows.UI.Notifications.ToastNotification]::new($x);"
            "if($env:AIFLOW_TOAST_TAG){$n.Tag=$env:AIFLOW_TOAST_TAG;$n.Group=$env:AIFLOW_TOAST_GROUP};"
            f"[Windows.UI.Notifications.ToastNotificationManager]::CreateToastNotifier('{TOAST_APP}').Show($n)"
        )
        cmd = [exe, "-NoProfile", "-NonInteractive", "-WindowStyle", "Hidden", "-Command", script]
        flags = getattr(subprocess, "CREATE_NO_WINDOW", 0)
    elif sys.platform == "darwin":
        cmd = ["osascript", "-e", 'display notification (system attribute "AIFLOW_TOAST_TEXT") '
                                  'with title (system attribute "AIFLOW_TOAST_TITLE")']
    else:
        exe = shutil.which("notify-send")
        if not exe:
            return
        cmd = [exe, title, text]
    try:
        subprocess.Popen(cmd, env=env, stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL,
                         stderr=subprocess.DEVNULL, creationflags=flags)
    except OSError:
        pass


def clear_toasts(tag: tuple[str, str]) -> None:
    """Убрать из центра уведомлений Windows уведомления с этой меткой (toast_tag). Вне Windows — ничего."""
    if os.name != "nt" or not tag:
        return
    exe = shutil.which("powershell.exe") or shutil.which("powershell")
    if not exe:
        return
    script = ("$ErrorActionPreference='Stop';"
              "[void][Windows.UI.Notifications.ToastNotificationManager,Windows.UI.Notifications,ContentType=WindowsRuntime];"
              "[Windows.UI.Notifications.ToastNotificationManager]::History.Remove("
              f"$env:AIFLOW_TOAST_TAG,$env:AIFLOW_TOAST_GROUP,'{TOAST_APP}')")
    env = dict(os.environ, AIFLOW_TOAST_TAG=tag[0], AIFLOW_TOAST_GROUP=tag[1])
    try:
        subprocess.Popen([exe, "-NoProfile", "-NonInteractive", "-WindowStyle", "Hidden", "-Command", script], env=env,
                         stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                         creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
    except OSError:
        pass


APP_SCHEME = "aiflow"  # свой вид адреса: система отдаёт aiflow://… службе, а http://… — браузеру по умолчанию


def toast_link(panel: dict | None, ev: dict | None = None) -> str | None:
    """Адрес по клику на само уведомление: панель. panel = {url, project, token, repo_url, prs, app_links}.
    app_links — адрес вида aiflow://… зарегистрирован в системе: тогда панель открывается установленным
    приложением. Обычный http-адрес система отдаёт браузеру по умолчанию, даже когда приложение установлено."""
    if not panel or not panel.get("url"):
        return None
    if panel.get("app_links"):
        return f"{APP_SCHEME}://panel"
    return str(panel["url"]).rstrip("/") + "/"


def toast_actions(panel: dict | None, ev: dict | None) -> list[tuple[str, str]]:
    """Кнопки уведомления о задаче — те же, что у неё в панели: одобрить план или повторить, открыть сессию,
    открыть PR. Действие выполняет страница панели по адресу с #…; одобрение и повтор несут токен панели:
    без него посторонняя страница могла бы одобрить план, просто открыв такой адрес."""
    base = toast_link(panel)
    if not base or not ev:
        return []
    from urllib.parse import quote
    kind = ev.get("kind")
    project = quote(str(panel.get("project") or ""), safe="")
    key = f"&k={quote(str(panel.get('token') or ''), safe='')}"
    if kind == "base_red" and panel.get("token"):
        # вопрос про красную базовую ветку — про проект, а не про задачу: в адресе вместо задачи стоит проект
        def ask(action: str) -> str:
            if panel.get("app_links"):
                return f"{APP_SCHEME}://{action}?project={project}{key}"
            return f"{base}#{action}=1&project={project}{key}"
        return [(L("Поставить починку", "Add a fix task"), ask("fixbase")),
                (L("Продолжить ревью", "Continue review"), ask("acceptred"))]
    if not ev.get("task"):
        return []
    tid = str(ev["task"])

    def link(action: str, signed: bool) -> str:
        if panel.get("app_links"):  # действие выполнит служба (aiflow url): ни браузер, ни страница не нужны
            return f"{APP_SCHEME}://{action}?id={quote(tid, safe='')}&project={project}" + (key if signed else "")
        return f"{base}#{action}={quote(tid, safe='')}&project={project}" + (key if signed else "")

    out = []
    # план с открытыми вопросами не одобряется: кнопка одобрения в уведомлении только обманула бы
    if kind in ("plan_ready", "plan_updated") and panel.get("token") and not (panel.get("questions") or {}).get(tid):
        out.append((L("Одобрить план", "Approve plan"), link("approve", True)))
    if kind == "needs_human" and panel.get("token"):
        out.append((L("Повторить", "Retry"), link("retry", True)))
    out.append((L("Открыть чат", "Open chat"), link("open", False)))
    pr = (panel.get("prs") or {}).get(tid)
    if pr and panel.get("repo_url"):
        out.append((L("Открыть PR", "Open PR"), f"{str(panel['repo_url']).rstrip('/')}/pull/{int(pr)}"))
    return out


TOASTS_AT_ONCE = 3  # больше уведомлений разом — одно общее «N событий»


def toast_items(cfg: dict, events: list[dict], project: str | None = None, panel: dict | None = None) -> list[dict]:
    """Уведомления о событиях, которые ждут пользователя (desktop_notify в конфиге), ещё не показанные."""
    if not cfg.get("desktop_notify", True):
        return []
    title = f"aiflow · {project}" if project else "aiflow"
    key = (panel or {}).get("project") or ""
    return [{"title": title, "text": ev.get("text", ""), "link": toast_link(panel), "actions": toast_actions(panel, ev),
             "loud": ev.get("kind") in LOUD_KINDS,
             "tag": None if ev.get("kind") in UNTAGGED_TOAST_KINDS else toast_tag(key, ev.get("task"))}
            for ev in events if ev.get("kind") in NOTIFY_KINDS - NO_TOAST_KINDS]


def show_toasts(items: list[dict]) -> None:
    """Показать уведомления. Если их больше TOASTS_AT_ONCE (например, после сна компьютера накопилось
    по всем проектам), — одно общее; звук у него, только если среди событий есть ждущие ответа."""
    if len(items) > TOASTS_AT_ONCE:
        asks = sum(1 for it in items if it["loud"])
        titles = {it["title"] for it in items}
        text = L(f"Событий: {len(items)}", f"{len(items)} events")
        if asks:
            text += L(f", из них ждут вашего ответа: {asks}", f", {asks} of them wait for your answer")
        _toast(titles.pop() if len(titles) == 1 else "aiflow", text + L(". Подробности в панели", ". Details in the panel"),
               next((it["link"] for it in items if it["link"]), None), loud=bool(asks))
        return
    for it in items:
        _toast(it["title"], it["text"], it["link"], it["actions"], loud=it["loud"], tag=it.get("tag"))


def desktop_notify(cfg: dict, events: list[dict], project: str | None = None, panel: dict | None = None) -> None:
    """Системные уведомления о событиях, которые ждут пользователя (desktop_notify в конфиге)."""
    show_toasts(toast_items(cfg, events, project, panel))


def cmd_run(args, root: Path) -> int:
    """Монитор плагина (`--events`): поднять службу и пересказывать события проекта.
    Без `--events` — служба на переднем плане (для отладки)."""
    import aiflow_service as svc
    store = Store(root)
    if not store.initialized:
        print("[aiflow] " + L("репозиторий не инициализирован: выполните aiflow init", "the repository is not set up: run aiflow init"),
              flush=True)
        return 1
    if args.events:
        return svc.relay_events(store)
    svc.register(root)
    return svc.serve()


def cmd_service(args, root: Path | None) -> int:
    import aiflow_service as svc
    if args.spawn:
        svc.spawn(via_helper=False)
        return 0
    return svc.serve()


def cmd_up(args, root: Path | None) -> int:
    import aiflow_service as svc
    if root is not None and Store(root).initialized:
        if svc.register(root):
            print(L(f"Проект {root.name} добавлен в службу.", f"The project {root.name} is added to the service."))
    elif root is not None:
        print(L(f"{root.name} не инициализирован (aiflow init) — в службу не добавлен.",
                f"{root.name} is not set up (aiflow init): not added to the service."))
    if args.autostart is not None:
        where = svc.autostart(args.autostart)
        print((L("Автозапуск при входе в систему включён: ", "Start at sign-in is on: ") if args.autostart
               else L("Автозапуск выключен: ", "Start at sign-in is off: ")) + where)
    if args.foreground:
        return svc.serve()
    data = svc.ensure()
    url = svc.panel_url(data)
    print(L(f"Служба aiflow {svc.build_of(data)} работает (pid {data['pid']}); проектов: {len(svc.projects())}",
            f"The aiflow service {svc.build_of(data)} is running (pid {data['pid']}); projects: {len(svc.projects())}")
          + (L(f"; панель: {url}", f"; panel: {url}") if url else ""))
    if args.open and url:
        svc.open_window(url)
    return 0


def cmd_url(args, root: Path | None) -> int:
    """Адрес aiflow://… — клик или кнопка системного уведомления (его вызывает система, а не человек)."""
    import aiflow_service as svc
    return svc.open_url(args.url)


def cmd_app(args, root: Path | None) -> int:
    """aiflow как приложение: автозапуск службы при входе в систему и установка панели приложением (PWA)."""
    import aiflow_service as svc
    import aiflow_ui
    if args.remove:
        print(L("Автозапуск выключен: ", "Start at sign-in is off: ") + svc.autostart(False))
        if svc.install_cli(False):
            print(L("Команда aiflow убрана из терминала: ", "The aiflow command is removed from the terminal: ")
                  + str(svc.cli_path()))
        if os.name == "nt":
            svc.drop_old_shortcut()
            if svc.register_protocol(False):
                print(L("Адреса aiflow://… больше не открываются службой.",
                        "aiflow://… addresses are no longer opened by the service."))
        print(L("Само приложение удаляется в его окне: меню «…» → «Параметры приложения» → «Удалить», "
                "либо в параметрах Windows, раздел «Приложения».",
                "To remove the app itself, use its window: menu \"…\" → \"App settings\" → \"Uninstall\", "
                "or Windows Settings, section \"Apps\"."))
        print(L("Служба продолжает работать до aiflow down. Значок рядом с часами: \"tray\": false в ",
                "The service keeps running until aiflow down. To hide the icon near the clock: \"tray\": false in ")
              + f"{svc.home() / 'config.json'}.")
        return 0
    if root is not None and Store(root).initialized and svc.register(root):
        print(L(f"Проект {root.name} добавлен в службу.", f"The project {root.name} is added to the service."))
    print(L("Автозапуск при входе в систему включён: ", "Start at sign-in is on: ") + svc.autostart(True))
    try:
        if svc.install_cli(True):
            print(L("Команда aiflow для терминала: ", "The aiflow command for the terminal: ") + str(svc.cli_path())
                  + (L(" (в уже открытых терминалах — после их перезапуска)", " (in terminals already open: after a restart)")
                     if os.name == "nt" else ""))
        if os.name != "nt" and not svc.cli_on_path():
            print(L(f"Добавьте {svc.cli_path().parent} в PATH, чтобы команда aiflow работала в терминале.",
                    f"Add {svc.cli_path().parent} to PATH for the aiflow command to work in the terminal."))
    except OSError as e:
        print(L(f"Команда aiflow для терминала не установлена: {e}", f"The aiflow command for the terminal is not set up: {e}"))
    if os.name == "nt":
        svc.drop_old_shortcut()
    data = svc.ensure()
    url = svc.panel_url(data)
    print(L(f"Служба aiflow {svc.build_of(data)} работает (pid {data['pid']})",
            f"The aiflow service {svc.build_of(data)} is running (pid {data['pid']})")
          + (L(f"; панель: {url}", f"; panel: {url}") if url else ""))
    if not url:
        return 0
    if svc.app_installed():
        print(L("Приложение aiflow уже установлено", "The aiflow app is already installed")
              + ("." if args.no_open else L(": открываю.", ": opening it.")))
        if not args.no_open:
            svc.open_window(url)
        return 0
    print(L("Установите приложение: в открывшейся панели нажмите «Установить приложение» (Edge или Chrome). "
            "Оно появится в меню «Пуск» со своим значком и окном.",
            "Install the app: in the panel that opens, press \"Install the app\" (Edge or Chrome). "
            "It appears in the Start menu with its own icon and window."))
    if not args.no_open:
        aiflow_ui.open_url(url)  # обычная вкладка: в окне без адресной строки браузер установку не предлагает
    return 0


def cmd_down(args, root: Path | None) -> int:
    import aiflow_service as svc
    if args.no_autostart:
        print(L("Автозапуск выключен: ", "Start at sign-in is off: ") + svc.autostart(False))
    if svc.stop():
        print(L("Служба aiflow остановлена. Фоновые сессии Claude продолжают работать; "
                "продолжить очередь — aiflow up или /aiflow:resume.",
                "The aiflow service is stopped. Background Claude sessions keep working; "
                "to continue the queue: aiflow up or /aiflow:resume."))
    else:
        print(L("Служба aiflow не запущена.", "The aiflow service is not running."))
    return 0


def cmd_projects(args, root: Path | None) -> int:
    import aiflow_service as svc
    data = svc.info()
    on = svc.autostart_enabled()
    if data:
        state = L(f"работает, pid {data['pid']}, версия {svc.build_of(data)}",
                  f"running, pid {data['pid']}, version {svc.build_of(data)}")
    else:
        state = L("не запущена", "not running")
    print(L(f"Служба: {state}; автозапуск: {'включён' if on else 'выключен'}",
            f"Service: {state}; start at sign-in: {'on' if on else 'off'}")
          + (L(f"; панель: {svc.panel_url(data)}", f"; panel: {svc.panel_url(data)}") if data and svc.panel_url(data) else ""))
    roots = svc.projects()
    if not roots:
        print(L("Проектов нет: aiflow up в каталоге проекта.", "No projects: run aiflow up in a project folder."))
    for r in roots:
        st = Store(Path(r))
        if not st.initialized:
            note = L("нет .aiflow/config.json", "no .aiflow/config.json")
        else:
            tasks = st.tasks()
            live = sum(1 for t in tasks if t.get("state") not in TERMINAL and t.get("state") != "answered")
            note = L(f"задач в работе: {live}", f"tasks in work: {live}") + (L(", пауза", ", paused") if st.queue().get("paused") else "")
        print(f"  {Path(r).name:<24} {note:<28} {r}")
    return 0


def cmd_forget(args, root: Path | None) -> int:
    import aiflow_service as svc
    target = Path(args.path).resolve() if args.path else root
    if target is None:
        raise AiflowError(L("укажите путь проекта или запустите внутри него", "give the project path or run it inside the project"))
    print(L(f"{target.name} убран из службы.", f"{target.name} is removed from the service.") if svc.forget(target)
          else L(f"{target} не был в службе.", f"{target} was not in the service."))
    return 0


def _port_busy(port: int) -> bool:
    import socket
    with socket.socket() as sock:
        sock.settimeout(1)
        return sock.connect_ex(("127.0.0.1", port)) == 0


def _kill(pid: int, tree: bool = True) -> bool:
    """tree=False — только сам процесс: его потомки (ревьюеры, запущенные службой) доработают без него."""
    if not pid_alive(pid):
        return False
    try:
        if os.name == "nt":
            run(["taskkill", "/PID", str(pid)] + (["/T"] if tree else []) + ["/F"], timeout=30)
        else:
            import signal
            os.kill(pid, signal.SIGTERM)
    except (OSError, AiflowError):
        return False
    for _ in range(20):
        if not pid_alive(pid):
            return True
        time.sleep(0.25)
    return not pid_alive(pid)


def stop_ui(store: Store) -> bool:
    info = read_json(store.runs / "ui.pid", {}) or {}
    ok = _kill(owner_alive(info))
    (store.runs / "ui.pid").unlink(missing_ok=True)
    return ok


def cmd_chat(args, root: Path) -> int:
    """Чат с координатором проекта в этом терминале. Заголовок вкладки — имя проекта, и он не меняется:
    сам Claude Code переименовывает вкладку по теме разговора («aiflow resume»), здесь это отключено."""
    store = Store(root)
    if not store.initialized:
        raise AiflowError(L("репозиторий не инициализирован: aiflow init", "the repository is not set up: aiflow init"))
    sid, started = open_orchestrator(store)
    print(L("Запустил координатора.", "Started the coordinator.") if started
          else L("Подключаюсь к координатору.", "Connecting to the coordinator."), flush=True)
    sys.stdout.write(f"]0;{root.name}")  # OSC 0: заголовок вкладки терминала
    sys.stdout.flush()
    env = dict(claude_env(), CLAUDE_CODE_DISABLE_TERMINAL_TITLE="1")
    return subprocess.call([need("claude"), "attach", sid], cwd=root, env=env)


def cmd_ui(args, root: Path) -> int:
    import aiflow_service as svc
    store = Store(root)
    if args.stop:
        print(L("Панель остановлена.", "The panel is stopped.") if stop_ui(store) else
              L("Отдельно запущенной панели нет. Общая панель останавливается вместе со службой: aiflow down.",
                "No separately started panel. The shared panel stops with the service: aiflow down."))
        return 0
    if not args.port and (args.detach or svc.info()):
        if store.initialized:
            svc.register(root)
        data = svc.ensure()
        url = svc.panel_url(data)
        if not url:
            raise AiflowError(L("панель службы недоступна: ", "the service panel is not available: ")
                              + (data.get("panel_error")
                                 or L("выключена (ui_port: 0 в ~/.aiflow/config.json)", "turned off (ui_port: 0 in ~/.aiflow/config.json)")))
        where = svc.open_window(url) if args.open else ""
        print(L("Панель aiflow: ", "aiflow panel: ") + url + (L(f" (открыта: {where})", f" (opened: {where})") if where else ""))
        return 0
    # отдельная панель только этого проекта на переднем плане (служба не запущена)
    port = args.port or int(store.config().get("ui_port") or 8765)
    if _port_busy(port):
        raise AiflowError(L(f"порт {port} занят", f"port {port} is busy"))
    from aiflow_ui import start_server
    srv, url = start_server(lambda: [store], port, threading.Event())
    write_json(store.runs / "ui.pid", {"pid": os.getpid(), "port": port, "at": iso()})
    print(L(f"Панель aiflow: {url}  (остановить: Ctrl+C или aiflow ui --stop)",
            f"aiflow panel: {url}  (to stop: Ctrl+C or aiflow ui --stop)"), flush=True)
    if args.open:
        svc.open_window(url)
    try:
        while True:
            time.sleep(3600)
    except KeyboardInterrupt:
        srv.shutdown()
        srv.server_close()
    finally:
        (store.runs / "ui.pid").unlink(missing_ok=True)
    return 0


def cmd_stop(args, root: Path) -> int:
    import aiflow_service as svc
    store = Store(root)
    stopped = []
    if svc.stop():
        stopped.append(L("служба (все проекты)", "service (all projects)"))
    pid = FileLock(store.runs / "monitor.lock").owner()
    if pid and _kill(pid):  # монитор сессии старой версии
        (store.runs / "monitor.lock").unlink(missing_ok=True)
        stopped.append(L("монитор", "monitor"))
    if stop_ui(store):
        stopped.append(L("панель", "panel"))
    if stopped:
        store.event("stopped", None, L("монитор остановлен командой aiflow stop", "the monitor is stopped by aiflow stop"))
        print(L("Остановлено: ", "Stopped: ") + ", ".join(stopped)
              + L(". Фоновые сессии Claude продолжают работать; очередь продолжит aiflow up или /aiflow:resume.",
                  ". Background Claude sessions keep working; aiflow up or /aiflow:resume continues the queue."))
    else:
        print(L("Служба и панель не запущены.", "The service and the panel are not running."))
    return 0


def cmd_statusline(args, root: Path | None) -> int:
    if root is None:
        return 0
    store = Store(root)
    if not store.initialized:
        return 0
    tasks = store.tasks()
    q = store.queue()
    working = sum(1 for t in tasks if t.get("state") in ("planning", "plan_check", "in_progress", "in_review"))
    waiting = sum(1 for t in tasks if t.get("state") == "needs_human"
                  or (t.get("state") == "plan_review" and not t.get("plan_approved")))
    queued = sum(1 for t in tasks if t.get("state") in ("new", "approved", "ready"))
    parts = []
    if working:
        parts.append(L(f"{working} в работе", f"{working} in work"))
    if queued:
        parts.append(L(f"{queued} в очереди", f"{queued} queued"))
    if waiting:
        parts.append(L(f"{waiting} ждут вас", f"{waiting} wait for you"))
    if q.get("paused"):
        parts.append(L("пауза", "paused"))
    if not FileLock(store.runs / "monitor.lock").owner() and any(t.get("state") not in TERMINAL for t in tasks):
        parts.append(L("монитор остановлен", "monitor stopped"))
    if parts:
        print("aiflow: " + ", ".join(parts))
    return 0


def cmd_review(args, root: Path) -> int:
    import review
    return review.main(["--pr", str(args.pr)])


SETUP_COMMAND_TIMEOUT = 20 * 60  # секунд на одну команду подготовки рабочей копии
SETUP_CHECKOUT_WAIT = 5 * 60  # секунд ждать, пока git выложит файлы рабочей копии


def wait_for_checkout(path: Path) -> bool:
    """Ждать, пока git выложит файлы в новую рабочую копию. Папку claude --worktree создаёт сразу, а файлы
    появляются потом: так было — подготовка стартовала через секунду и dotnet restore не нашёл Acme.slnx.
    Готово, когда у копии есть индекс: git worktree add пишет его в конце выкладки. False — не дождались."""
    deadline = time.monotonic() + SETUP_CHECKOUT_WAIT
    while True:
        if (path / ".git").exists():
            p = subprocess.run(["git", "rev-parse", "--git-path", "index"], cwd=path, capture_output=True, text=True,
                               encoding="utf-8", errors="replace", **NO_WINDOW)
            index = Path(p.stdout.strip())
            if p.returncode == 0 and (index if index.is_absolute() else path / index).is_file():
                return True
        if time.monotonic() >= deadline:
            return False
        time.sleep(1)


def cmd_setup_worktree(args, root: Path) -> int:
    """Выполнить команды worktree_setup в рабочей копии задачи. Запускает очередь (Dispatcher.setup_worktree);
    вывод команд идёт в .aiflow/<id>/setup.log, итог — в .aiflow/<id>/setup.json."""
    store = Store(root)
    cmds = [str(c) for c in store.config().get("worktree_setup") or [] if str(c).strip()]
    result = {"status": "done", "at": iso(), "commands": len(cmds)}
    if cmds and not wait_for_checkout(Path(args.dir)):
        print(f"{iso()} " + L(f"git не закончил выкладку файлов в {args.dir} за {SETUP_CHECKOUT_WAIT} с — запускаю как есть",
                              f"git did not finish the checkout in {args.dir} in {SETUP_CHECKOUT_WAIT} s; running anyway"),
              flush=True)
    result.update(run_commands(cmds, args.dir))
    result["at"] = iso()
    write_json(store.runs / args.id / "setup.json", result)
    print(f"{iso()} " + L("подготовка рабочей копии: ", "worktree setup: ") + result["status"], flush=True)
    return 0 if result["status"] == "done" else 1


# Обёртка команды пользователя в PowerShell. Вывод — в UTF-8 без BOM (лог читается как UTF-8). Код выхода процесса —
# код последней внешней программы, даже если после неё шёл успешный командлет (`python x.py; Write-Host done`):
# без явного exit PowerShell отдаёт 0, хотя программа упала. Сбой командлета без кода программы — 1.
# Команда лежит в отдельном файле user.ps1 рядом и в текст обёртки не вставляется: иначе её ошибка разбора ломала бы
# загрузку самой обёртки (так было с командой cmd.exe `if not exist x mklink /J x y`). Обёртка сперва разбирает
# команду парсером PowerShell: нет ошибок — запускает её в PowerShell, есть — в cmd.exe (старые настройки с
# командами cmd.exe продолжают работать). Строку-пояснение для лога передаёт Python в AIFLOW_CMD_NOTE.
PS_WRAPPER = """$ProgressPreference = 'SilentlyContinue'
try { $OutputEncoding = [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false } catch { }
try { $PSStyle.OutputRendering = 'PlainText' } catch { }
$userFile = Join-Path $PSScriptRoot 'user.ps1'
$text = [System.IO.File]::ReadAllText($userFile, (New-Object System.Text.UTF8Encoding $true))
$tokens = $null
$errs = $null
[void][System.Management.Automation.Language.Parser]::ParseInput($text, [ref]$tokens, [ref]$errs)
if ($errs -and $errs.Count -gt 0) {
  Write-Host $env:AIFLOW_CMD_NOTE
  $psi = New-Object System.Diagnostics.ProcessStartInfo
  $psi.FileName = 'cmd.exe'
  $psi.Arguments = '/d /s /c "' + $text + '"'
  $psi.UseShellExecute = $false
  $p = [System.Diagnostics.Process]::Start($psi)
  $p.WaitForExit()
  exit $p.ExitCode
}
# команда и проверка кода идут одним блоком: $? после команды видит последний оператор самой команды
$tail = @'

$ok = $?
if ($LASTEXITCODE) { exit $LASTEXITCODE }
if (-not $ok) { exit 1 }
exit 0
'@
. ([scriptblock]::Create('$global:LASTEXITCODE = 0' + "`n" + $text + "`n" + $tail))
"""


def powershell(env: dict | None = None) -> str | None:
    """PowerShell для команд пользователя в Windows: pwsh (7), иначе powershell.exe (5.1). None — другие системы или
    PowerShell не найден: тогда команды идут через системную оболочку (shell=True)."""
    if os.name != "nt":
        return None
    src = env if env is not None else os.environ
    path = next((v for k, v in src.items() if k.upper() == "PATH"), None)
    return shutil.which("pwsh", path=path) or shutil.which("powershell.exe", path=path)


def command_argv(cmd: str, script: Path, env: dict | None = None) -> list[str] | None:
    """Чем запустить команду пользователя. Windows — файл script с обёрткой PS_WRAPPER через -File: так ошибки
    идут в лог текстом (с -EncodedCommand PowerShell пишет их в stderr как CLIXML), а кавычки в команде не нужно
    экранировать. Файл в UTF-8 с BOM: без BOM Windows PowerShell 5.1 читает его в кодировке ANSI.
    None — через системную оболочку."""
    exe = powershell(env)
    if not exe:
        return None
    script.with_name("user.ps1").write_text(cmd, encoding="utf-8-sig")
    script.write_text(PS_WRAPPER, encoding="utf-8-sig")
    return [exe, "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", str(script)]


def run_commands(cmds: list[str], cwd: str, env: dict | None = None, on_command=None, outputs=None) -> dict:
    """Выполнить команды по очереди: в Windows — в PowerShell, в других системах — в системной оболочке; после
    сбоя следующие не идут. on_command(индекс, команда, код или None) — до (None) и после каждой команды.
    outputs — файлы вывода (stdout и stderr) по одному на команду: файл пересоздаётся при её запуске.
    → {} или {status: failed, command, code}."""
    env = dict(os.environ if env is None else env)
    key = next((k for k in env if k.upper() == "PATH"), "PATH")
    env[key] = dedupe_path(env.get(key, ""))  # длинный PATH с повторами: cmd.exe не находил в нём python
    env["NO_COLOR"] = "1"  # в логе нет escape-кодов цвета
    env["AIFLOW_CMD_NOTE"] = L("PowerShell не разбирает команду; запускаю её в cmd.exe",
                               "PowerShell cannot parse the command; running it in cmd.exe")
    import tempfile
    with tempfile.TemporaryDirectory(prefix="aiflow-cmd-") as tmp:
        return _run_commands(cmds, cwd, env, Path(tmp) / "command.ps1", on_command, outputs)


def _run_commands(cmds: list[str], cwd: str, env: dict, script: Path, on_command=None, outputs=None) -> dict:
    for index, cmd in enumerate(cmds):
        print(f"{iso()} $ {cmd}", flush=True)
        if on_command:
            on_command(index, cmd, None)
        out = None
        try:
            if outputs and index < len(outputs) and outputs[index]:
                outputs[index].parent.mkdir(parents=True, exist_ok=True)
                out = open(outputs[index], "wb")
            argv = command_argv(cmd, script, env)
            # команды пишет пользователь в настройках проекта, как написал бы в терминале
            kw = {"start_new_session": True} if os.name != "nt" else {}
            if out:
                kw.update(stdout=out, stderr=subprocess.STDOUT)
            proc = subprocess.Popen(argv or cmd, shell=argv is None, cwd=cwd, stdin=subprocess.DEVNULL, env=env,
                                    **NO_WINDOW, **kw)
            try:
                code = proc.wait(timeout=SETUP_COMMAND_TIMEOUT)
            except subprocess.TimeoutExpired:
                kill_tree(proc)
                code = -1
        except OSError as e:
            print(f"{iso()} {e}", flush=True)
            code = -2
        finally:
            if out:
                out.close()
        if on_command:
            on_command(index, cmd, code)
        if code != 0:
            return {"status": "failed", "command": cmd, "code": code}
    return {}


def cmd_after_merge(args, root: Path) -> int:
    """Выполнить команды after_merge в папке проекта после мержа задачи. Запускает очередь
    (Dispatcher.run_after_merge); вывод каждой команды — в .aiflow/<id>/after_merge/<i>.log, заголовки команд и коды — в
    .aiflow/<id>/after_merge.log, итог — в .aiflow/<id>/after_merge.json."""
    store = Store(root)
    cfg = store.config()
    cmds = [str(c) for c in cfg.get("after_merge") or [] if str(c).strip()]
    t = next((x for x in store.tasks() if x["id"] == args.id), {})
    env = dict(os.environ, AIFLOW_TASK=args.id, AIFLOW_PR=str(t.get("pr") or ""),
               AIFLOW_BASE=str(cfg.get("base_branch") or ""))
    start = max(0, int(getattr(args, "from_index", 0) or 0))
    prior = (t.get("after_merge") or {}).get("scripts") or []
    scripts = []
    for i, cmd in enumerate(cmds):
        p = prior[i] if i < len(prior) and isinstance(prior[i], dict) and prior[i].get("cmd") == cmd else None
        keep = p is not None and (i < start or (i > start and p.get("status") == "ok"))
        scripts.append(dict(p) if keep else {"cmd": cmd, "status": "wait", "code": None, "at": None, "started": None})
    todo = [i for i in range(start, len(scripts)) if i == start or scripts[i]["status"] != "ok"]
    progress = store.runs / args.id / "after_merge.json"
    logs = store.runs / args.id / "after_merge"

    def on_command(k: int, _cmd: str, code) -> None:
        s = scripts[todo[k]]
        s.update(status="run" if code is None else ("ok" if code == 0 else "fail"), code=code, at=iso())
        if code is None:
            s["started"] = s["at"]
        write_json(progress, {"at": iso(), "scripts": scripts})

    write_json(progress, {"at": iso(), "scripts": scripts})
    result = {"status": "done", "commands": len(cmds)}
    result.update(run_commands([cmds[i] for i in todo], str(root), env, on_command,
                               [logs / f"{i}.log" for i in todo]))
    for i in todo:
        if scripts[i]["status"] == "wait":
            scripts[i]["status"] = "skip"
    result["at"] = iso()
    result["scripts"] = scripts
    write_json(progress, result)
    print(f"{iso()} " + L("команды после мержа: ", "after-merge commands: ") + result["status"], flush=True)
    return 0 if result["status"] == "done" else 1


REPARSE_POINT = 0x400  # FILE_ATTRIBUTE_REPARSE_POINT: ссылка или junction в Windows


def wipe_tree(path: Path) -> tuple[int, str]:
    """Удалить папку со всем содержимым. → (сколько байт освобождено, первая ошибка или "").
    Ссылки и junction удаляются сами, без того, на что они указывают: в рабочей копии бывает junction
    node_modules, и обход по нему стёр бы чужую папку. Файлы с атрибутом «только чтение» удаляются тоже.
    Файл .git (связь копии с репозиторием) удаляется последним: если удаление оборвётся, git ещё видит копию.
    Ошибки не останавливают обход: удаляется всё, что можно, первая ошибка возвращается."""
    import stat
    freed, first = 0, ""
    base = str(path.resolve())
    if os.name == "nt" and not base.startswith("\\\\?\\"):
        base = "\\\\?\\" + base  # длинные пути: node_modules глубже 260 символов

    def rm_entry(p: str, st) -> None:
        nonlocal freed, first
        try:
            reparse = bool(getattr(st, "st_file_attributes", 0) & REPARSE_POINT) or stat.S_ISLNK(st.st_mode)
            if reparse:
                try:
                    os.rmdir(p)  # junction или ссылка на папку
                except OSError:
                    os.unlink(p)
                return
            if stat.S_ISDIR(st.st_mode):
                walk(p)
                os.rmdir(p)
                return
            if not st.st_mode & stat.S_IWRITE:
                os.chmod(p, stat.S_IWRITE | stat.S_IREAD)
            os.unlink(p)
            freed += st.st_size
        except OSError as e:
            first = first or f"{e.strerror or e}: {p.replace(chr(92) * 2 + '?' + chr(92), '')}"

    def walk(p: str) -> None:
        nonlocal first
        try:
            entries = list(os.scandir(p))
        except OSError as e:
            first = first or f"{e.strerror or e}: {p}"
            return
        last = []
        for e in entries:
            try:
                st = e.stat(follow_symlinks=False)
            except OSError as err:
                first = first or f"{err.strerror or err}: {e.path}"
                continue
            if p == base and e.name == ".git":
                last.append((e.path, st))
                continue
            rm_entry(e.path, st)
        for item in last:
            if not first:  # .git — только когда всё остальное удалено
                rm_entry(*item)

    walk(base)
    if not first:
        try:
            os.rmdir(base)
        except OSError as e:
            first = f"{e.strerror or e}: {path}"
    return freed, first


def is_worktree_root(path: Path) -> bool:
    """path — корень своей рабочей копии git, а не папка внутри чужой: git ищет репозиторий вверх по дереву."""
    if not (path / ".git").exists():
        return False
    p = subprocess.run(["git", "rev-parse", "--show-toplevel"], cwd=path, capture_output=True, text=True,
                       encoding="utf-8", errors="replace", **NO_WINDOW)
    try:
        return p.returncode == 0 and Path(p.stdout.strip()).resolve() == path.resolve()
    except OSError:
        return False


def cmd_drop_worktree(args, root: Path) -> int:
    """Удалить рабочую копию законченной задачи. Запускает очередь (Dispatcher.drop_worktree). Незакоммиченное
    (и новые файлы, кроме игнорируемых) уходит в git stash: копия удаляется, а работа — нет. Ветка остаётся.
    Итог — в .aiflow/<id>/worktree.json."""
    store = Store(root)
    path = Path(args.dir)
    out = store.runs / args.id / "worktree.json"
    prev = read_json(out, {}) or {}
    result: dict = {"at": iso(), "dir": str(path)}

    def finish(status: str, **more) -> int:
        result.update(status=status, at=iso(), **more)
        write_json(out, result)
        print(f"{iso()} " + L(f"рабочая копия {args.id}: {status}", f"worktree {args.id}: {status}")
              + (f" — {more.get('error')}" if more.get("error") else ""),
              flush=True)
        return 0 if status == "done" else 1

    home = (root / ".claude" / "worktrees").resolve()
    try:
        real = path.resolve()
    except OSError as e:
        return finish("failed", error=str(e))
    # удаляется только папка этой задачи в .claude/worktrees — никогда не сам репозиторий и не что-то рядом
    if real.parent != home or real.name != args.id:
        return finish("failed", error=L(f"{path} — не рабочая копия задачи {args.id}", f"{path} is not the worktree of the task {args.id}"))
    # claude --worktree запирает копию (git worktree lock), а prune запертые записи не трогает: папки уже нет,
    # а git worktree list её всё ещё показывает. Снимаем замок заранее — пока путь ещё известен git
    subprocess.run(["git", "worktree", "unlock", str(real)], cwd=root, capture_output=True, **NO_WINDOW)
    if not real.is_dir():
        subprocess.run(["git", "worktree", "prune"], cwd=root, capture_output=True, **NO_WINDOW)
        return finish("done", freed=0)
    started = prev.get("started") and prev.get("dir") == str(path)
    if not started and not is_worktree_root(real):
        # папка осталась, а копии git в ней уже нет (её .git убран — пустая папка после claude rm). git status и
        # git stash здесь поднялись бы в основную папку проекта: так было в жизни — stash --include-untracked унёс
        # из неё .aiflow/ (очередь решила, что проект удалён), .claude/launch.json и другие неотслеживаемые файлы
        result["not_a_worktree"] = True
        result["started"] = True
        write_json(out, {**result, "status": "deleting"})
    elif not started:
        # прошлая попытка ещё ничего не удаляла: сохранить незакоммиченное. Повторная — нет: в наполовину
        # удалённой копии git увидел бы «удалённые» файлы как изменения
        st = subprocess.run(["git", "status", "--porcelain"], cwd=real, capture_output=True, text=True,
                            encoding="utf-8", errors="replace", **NO_WINDOW)
        if st.returncode != 0:
            return finish("failed", error="git status: " + (st.stderr or st.stdout).strip()[:300])
        if st.stdout.strip():
            msg = L(f"aiflow: {args.id} — незакоммиченное из рабочей копии перед её удалением",
                    f"aiflow: {args.id}: uncommitted changes from the worktree before it was removed")
            sp = subprocess.run(["git", "stash", "push", "--include-untracked", "-m", msg], cwd=real,
                                capture_output=True, text=True, encoding="utf-8", errors="replace", **NO_WINDOW)
            if sp.returncode != 0:
                return finish("failed", error="git stash: " + (sp.stderr or sp.stdout).strip()[:300])
            result["stashed"] = msg
            print(f"{iso()} " + L(f"незакоммиченное сохранено: git stash list → «{msg}»",
                                   f"uncommitted changes saved: git stash list → \"{msg}\""), flush=True)
        result["started"] = True
        write_json(out, {**result, "status": "deleting"})
    else:
        result.update(started=True, stashed=prev.get("stashed"))
    freed, error = wipe_tree(real)
    subprocess.run(["git", "worktree", "prune"], cwd=root, capture_output=True, **NO_WINDOW)
    if error and real.exists():
        return finish("failed", error=error, freed=freed + int(prev.get("freed") or 0))
    return finish("done", freed=freed + int(prev.get("freed") or 0))


def cmd_review_plan(args, root: Path) -> int:
    import review
    return review.plan_main(["--pr", str(args.pr)])


def main(argv: list[str] | None = None) -> int:
    try:
        sys.stdout.reconfigure(encoding="utf-8")  # type: ignore[attr-defined]
        sys.stderr.reconfigure(encoding="utf-8")  # type: ignore[attr-defined]
    except Exception:
        pass
    ap = argparse.ArgumentParser(prog="aiflow", description=L("Очередь задач для фоновых сессий Claude Code", "A task queue for background Claude Code sessions"))
    ap.add_argument("--version", action="version", version=f"aiflow {BUILD}")
    sub = ap.add_subparsers(dest="cmd", required=True)
    sub.add_parser("init", help=L("подготовить репозиторий", "set up the repository"))
    d = sub.add_parser("doctor", help=L("проверить среду", "check the environment"))
    d.add_argument("--quick", action="store_true")
    d.add_argument("--hook", action="store_true", help=argparse.SUPPRESS)
    ge = sub.add_parser("gh-env", help=argparse.SUPPRESS)  # хук SessionStart: gh сессии от gh_account проекта
    ge.add_argument("--hook", action="store_true")
    e = sub.add_parser("enqueue", help=L("поставить задачи в очередь (JSON со stdin)", "queue tasks (JSON on stdin)"))
    e.add_argument("file", nargs="?")
    e.add_argument("--separate", action="store_true",
                   help=L("несколько задач за один вызов: пользователь просил раздельно или это отдельные фичи", "several tasks in one call: the user asked for separate tasks, or they are separate features"))
    e.add_argument("--project", help=L("поставить в другой проект службы (имя папки репозитория)", "queue in another project of the service (the repository folder name)"))
    e.add_argument("--then", metavar="ID", help=L("задача этого проекта, которая подождёт поставленные", "a task of this project that waits for the queued ones"))
    e.add_argument("--split-of", metavar="ID", dest="split_of",
                   help=L("поставленные задачи — остальные части задачи ID, которую пользователь решил разбить", "the queued tasks are the other parts of the task ID that the user decided to split"))
    e.add_argument("--goal", metavar="ID",
                   help=L("задачи цели ID (их ставит сессия цели): круг цели, планы одобряет очередь",
                          "tasks of the goal ID (its session queues them): a round of the goal, the queue approves the plans"))
    e.add_argument("--no-wait", action="store_true", dest="no_wait",
                   help=L("не ускорять очередь и не ждать запуска сессий планировщика", "do not hurry the queue and do not wait for the planner sessions"))
    e.add_argument("--title", help=L("с --split-of: новое название задачи ID — того, что осталось в ней как первая часть", "with --split-of: the new title of the task ID, for what stays in it as the first part"))
    af = sub.add_parser("after", help=L("поставить задачу после другой: id или проект/id", "make a task wait for another: id or project/id"))
    af.add_argument("id")
    af.add_argument("dep")
    af.add_argument("--remove", action="store_true", help=L("убрать зависимость", "remove the dependency"))
    r = sub.add_parser("report", help=L("отчёт сессии", "session report"))
    r.add_argument("id")
    r.add_argument("--role", required=True, choices=["planner", "worker"])
    r.add_argument("--status", required=True,
                   choices=["plan_ready", "delegate", "self_execute", "started", "answered", "session", "round", "ready_for_review", "done", "approved", "limit_reached", "error", "blocked"])
    r.add_argument("--pr", type=int)
    r.add_argument("--complexity", choices=["trivial", "simple", "complex"],
                   help=L("оценка реализации (планировщик): trivial — только с delegate", "implementation estimate (planner): trivial only with delegate"))
    r.add_argument("--summary")
    r.add_argument("--details-file")
    r.add_argument("--model", help=L("модель интерактивной сессии (со --status session), если пользователь её назвал",
                                     "the model of the interactive session (with --status session), if the user named it"))
    r.add_argument("--effort", help=L("effort интерактивной сессии (со --status session)",
                                      "the effort of the interactive session (with --status session)"))
    s = sub.add_parser("status", help=L("состояние очереди", "queue state"))
    s.add_argument("--json", action="store_true")
    s.add_argument("--project", help=L("очередь другого проекта службы (имя из aiflow projects)",
                                       "the queue of another project of the service (a name from aiflow projects)"))
    s.add_argument("--intake-rules", action="store_true", help=argparse.SUPPRESS)
    sts = sub.add_parser("stats", help=L("статистика: причины ухода к человеку, раунды ревью, время по стадиям, цена", "statistics: why tasks went to a human, review rounds, time by stage, cost"))
    sts.add_argument("--days", type=int, default=STATS_DAYS, help=L("задачи, созданные за столько дней; 0 — за всё время", "tasks created in this many days; 0 for all time"))
    sts.add_argument("--json", action="store_true")
    sub.add_parser("tick", help=L("один проход", "one pass"))
    rn = sub.add_parser("run", help=L("монитор плагина: поднять службу и пересказывать события проекта", "plugin monitor: start the service and relay the project events"))
    rn.add_argument("--events", action="store_true")
    rn.add_argument("--detach", action="store_true", help=argparse.SUPPRESS)  # совместимость: служба всегда отдельно
    sv = sub.add_parser("service", help=argparse.SUPPRESS)
    sv.add_argument("--spawn", action="store_true")
    up = sub.add_parser("up", help=L("запустить службу (все проекты и панель), добавить в неё текущий проект", "start the service (all projects and the panel), add the current project to it"))
    up.add_argument("--open", action="store_true", help=L("открыть панель", "open the panel"))
    up.add_argument("--foreground", action="store_true", help=L("служба в этом терминале", "run the service in this terminal"))
    up.add_argument("--autostart", action="store_true", default=None, help=L("запускать службу при входе в систему", "start the service at sign-in"))
    up.add_argument("--no-autostart", dest="autostart", action="store_false", help=L("выключить автозапуск", "turn off start at sign-in"))
    url_p = sub.add_parser("url", help=argparse.SUPPRESS)  # адрес aiflow://… из системного уведомления
    url_p.add_argument("url")
    app_p = sub.add_parser("app", help=L("aiflow как приложение: автозапуск службы и установка панели приложением (PWA)", "aiflow as an app: start the service at sign-in and install the panel as an app (PWA)"))
    app_p.add_argument("--remove", action="store_true", help=L("выключить автозапуск", "turn off start at sign-in"))
    app_p.add_argument("--no-open", action="store_true", help=L("не открывать окно панели", "do not open the panel window"))
    dn = sub.add_parser("down", help=L("остановить службу", "stop the service"))
    dn.add_argument("--no-autostart", action="store_true", help=L("и выключить автозапуск", "and turn off start at sign-in"))
    sub.add_parser("projects", help=L("проекты службы", "projects of the service"))
    fg = sub.add_parser("forget", help=L("убрать проект из службы", "remove a project from the service"))
    fg.add_argument("path", nargs="?")
    p = sub.add_parser("pause")
    p.add_argument("reason", nargs="?")
    rs = sub.add_parser("resume")
    rs.add_argument("--red", action="store_true",
                    help=L("продолжить ревью и мерж при красной базовой ветке", "continue review and merge though the base branch is red"))
    sub.add_parser("fix-base", help=L("поставить задачу на починку красной базовой ветки", "add a task that fixes the red base branch"))
    hd = sub.add_parser("hold", help=L("поставить задачу на паузу", "pause one task"))
    hd.add_argument("id")
    hd.add_argument("--reason")
    uh = sub.add_parser("unhold", help=L("снять задачу с паузы", "resume a paused task"))
    uh.add_argument("id")
    rt = sub.add_parser("retry")
    rt.add_argument("id")
    al = sub.add_parser("allow-path", help=L("разрешить задаче менять защищённые пути (только человек)", "allow a task to change protected paths (a human only)"))
    al.add_argument("id")
    al.add_argument("paths", nargs="+", help=L("glob относительно корня, например 'src/*/Migrations/**'", "a glob relative to the root, for example 'src/*/Migrations/**'"))
    am = sub.add_parser("amend", help=L("дополнить идущую задачу: правку получит её текущая сессия", "amend a running task: its current session gets the change"))
    am.add_argument("id")
    am.add_argument("text", nargs="*")
    am.add_argument("--file", help=L("файл с текстом дополнения; - — stdin", "file with the amendment text; - for stdin"))
    am.add_argument("--moved", help=L("номера дополнений (1,2), вынесенных в другую задачу: они больше не часть этой; нужен --to",
                                      "numbers of amendments (1,2) moved to another task: no longer a part of this one; needs --to"))
    am.add_argument("--to", help=L("задача (id или проект/id), в которую вынесены дополнения", "the task (id or project/id) the amendments are moved to"))
    nt = sub.add_parser("notify", help=L("внешнее событие → сессия задачи (как дополнение); задачу находит по признакам",
                                         "an external event → the task session (as an amendment); finds the task by hints"))
    nt.add_argument("text", nargs="*")
    nt.add_argument("--file", help=L("файл с текстом; - — stdin", "file with the text; - for stdin"))
    nt.add_argument("--task", help=L("id задачи", "task id"))
    nt.add_argument("--project", help=L("проект (папка или имя), если id задачи не уникален", "project (folder or name) when the task id is not unique"))
    nt.add_argument("--path", help=L("файл или папка внутри worktree задачи; по умолчанию текущая папка",
                                     "a file or folder inside the task worktree; the current folder by default"))
    nt.add_argument("--port", type=int, help=L("порт, который слушает aiflow serve задачи", "a port the aiflow serve process of the task listens on"))
    nt.add_argument("--branch", help=L("ветка ai/<id>", "branch ai/<id>"))
    nt.add_argument("--source", default="notify", help=L("откуда событие", "where the event comes from"))
    nt.add_argument("--key", help=L("id события в источнике: повтор с тем же source и key не доставляется",
                                    "the event id in its source: a repeat with the same source and key is not delivered"))
    nt.add_argument("--no-fallback", action="store_true", help=L("не отдавать единственной интерактивной задаче, если признаки не совпали",
                                                                 "do not fall back to the only interactive task when no hint matches"))
    md = sub.add_parser("model", help=L("задать задаче модель и effort планировщика и исполнителя", "set the planner and worker model and effort for a task"))
    md.add_argument("id")
    md.add_argument("--planner", help=L("модель планировщика: fable, opus, sonnet, haiku или полный id; default — как в проекте", "planner model: fable, opus, sonnet, haiku or a full id; default: as in the project"))
    md.add_argument("--planner-effort", help=L("effort планировщика: ", "planner effort: ") + ", ".join(EFFORTS))
    md.add_argument("--worker", help=L("модель исполнителя", "worker model"))
    md.add_argument("--worker-effort", help=L("effort исполнителя", "worker effort"))
    cn = sub.add_parser("cancel", help=L("снять задачи: остановить их сессии и закрыть PR", "cancel tasks: stop their sessions and close the PRs"))
    cn.add_argument("ids", nargs="+")
    cn.add_argument("--keep-pr", action="store_true", help=L("не закрывать PR", "do not close the PR"))
    apv = sub.add_parser("approve", help=L("одобрить план (метка plan-approved)", "approve the plan (label plan-approved)"))
    apv.add_argument("id")
    rp = sub.add_parser("reply", help=L("ответить в тред ревью", "reply in a review thread"))
    rp.add_argument("--pr", type=int, required=True)
    rp.add_argument("--comment-id", required=True)
    rp.add_argument("--body-file", required=True)
    rv = sub.add_parser("review", help=L("один раунд ревью PR", "one review round of a PR"))
    rv.add_argument("--pr", type=int, required=True)
    sw = sub.add_parser("setup-worktree", help=argparse.SUPPRESS)  # подготовка рабочей копии: запускает очередь
    sw.add_argument("--id", required=True)
    sw.add_argument("--dir", required=True)
    at = sub.add_parser("attach", help=L("приложить файлы к задаче: копии в .aiflow/<id>/files, пути — её сессии",
                                         "attach files to a task: copies in .aiflow/<id>/files, the paths go to its session"))
    at.add_argument("id")
    at.add_argument("files", nargs="+")
    at.add_argument("--note", help=L("что это за файлы и что с ними делать", "what the files are and what to do with them"))
    am = sub.add_parser("after-merge", help=argparse.SUPPRESS)  # команды after_merge: запускает очередь
    am.add_argument("--id", required=True)
    am.add_argument("--from", dest="from_index", type=int, default=0)  # с какого скрипта начать
    dw = sub.add_parser("drop-worktree", help=argparse.SUPPRESS)  # удаление рабочей копии законченной задачи
    dw.add_argument("--id", required=True)
    dw.add_argument("--dir", required=True)
    rp = sub.add_parser("review-plan", help=argparse.SUPPRESS)  # ревью плана: запускает очередь
    rp.add_argument("--pr", type=int, required=True)
    aiflow_serve.add_parser(sub)
    sub.add_parser("intake-rules", help=argparse.SUPPRESS)
    sub.add_parser("chat", help=L("чат с координатором проекта в этом терминале; вкладка названа именем проекта", "chat with the project coordinator in this terminal; the tab is named after the project"))
    u = sub.add_parser("ui", help=L("панель в браузере", "the panel in the browser"))
    u.add_argument("--port", type=int)
    u.add_argument("--open", action="store_true")
    u.add_argument("--detach", action="store_true")
    u.add_argument("--stop", action="store_true", help=L("остановить отдельно запущенную панель", "stop a separately started panel"))
    sub.add_parser("stop", help=L("остановить службу и панель (сессии Claude продолжают работать)", "stop the service and the panel (Claude sessions keep working)"))
    sub.add_parser("statusline", help=L("одна строка для statusLine", "one line for statusLine"))
    import aiflow_node
    aiflow_node.add_parser(sub)
    argv = list(sys.argv[1:] if argv is None else argv)
    tail = None
    if argv[:1] == ["serve"] and "--" in argv:
        # команда процесса — всё после первого «--», со своими ключами (npm run dev -- --port {port}): argparse
        # разобрал бы их как ключи aiflow serve
        cut = argv.index("--")
        argv, tail = argv[:cut], argv[cut + 1:]
    args = ap.parse_args(argv)
    if tail is not None:
        args.command = tail

    try:
        try:
            root = repo_root()
        except AiflowError:
            root = None
        rootless = {"doctor": cmd_doctor, "statusline": cmd_statusline, "service": cmd_service, "up": cmd_up, "app": cmd_app, "url": cmd_url, "intake-rules": cmd_intake_rules,
                    "down": cmd_down, "notify": cmd_notify, "projects": cmd_projects, "forget": cmd_forget, "gh-env": cmd_gh_env,
                    "node": cmd_node}
        if args.cmd in rootless:
            return rootless[args.cmd](args, root)
        if root is None:
            raise AiflowError(L("запустите aiflow внутри git-репозитория", "run aiflow inside a git repository"))
        handlers = {
            "init": cmd_init, "enqueue": cmd_enqueue, "report": cmd_report, "status": cmd_status, "stats": cmd_stats,
            "tick": cmd_tick, "run": cmd_run, "pause": cmd_pause, "resume": cmd_resume, "fix-base": cmd_fix_base, "hold": cmd_hold, "unhold": cmd_hold,
            "retry": cmd_retry, "cancel": cmd_cancel, "allow-path": cmd_allow_path, "after": cmd_after, "model": cmd_model, "approve": cmd_approve, "amend": cmd_amend, "reply": cmd_reply, "review": cmd_review, "review-plan": cmd_review_plan, "setup-worktree": cmd_setup_worktree, "after-merge": cmd_after_merge, "attach": cmd_attach, "drop-worktree": cmd_drop_worktree, "serve": aiflow_serve.cmd_serve,
            "ui": cmd_ui, "chat": cmd_chat, "stop": cmd_stop,
        }
        return handlers[args.cmd](args, root)
    except AiflowError as e:
        print(f"aiflow: {e}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main())
