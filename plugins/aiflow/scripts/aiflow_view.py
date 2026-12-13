"""Состояние очереди для панели и `aiflow status`; статистика (`aiflow stats`).
"""
from __future__ import annotations

import datetime as dt
import math
from pathlib import Path

from aiflow_core import (
    DENIED_RE, GOAL_STATES, PAUSE_NAMES,
    FINISHED, HUMAN_CODES, HUMAN_CODE_WORDS, MODEL_FIELDS, PATH_ASK_RE, PAUSE_LIFTS, STAGE_LABEL, STATION, TALK_KINDS,
    TERMINAL, active_amendments, amendment_numbers, base_fix_mode, blocking_pauses, kept_pauses, L, lang, queue_pauses,
    unplanned_amendments,
    BUILD, age_minutes, ci_text, is_interactive, iso, now, owner_alive, parse_iso, read_json, short_reason, visited_stations,
    wanted_paths,
)
import aiflow_serve
from aiflow_store import FileLock, Store
from aiflow_usage import (
    CYCLE_ROLES, add_usage, cache_hit_rate, coordinator_sessions, coordinator_state, done_note, message_usage, price_table, priced,
    reviewer_runs, session_messages, task_cycles, task_steps, task_tokens, task_tokens_by_role, task_usage,
    transcript_written_at, usage_cost,
)
from aiflow_prompts import goal_rounds, waiting_deps


def limit_text(q: dict) -> str:
    """Строка задачи, чья сессия остановилась на лимите использования."""
    until = parse_iso(((q.get("pauses") or {}).get("rate_limit") or {}).get("until"))
    if until:
        at = until.astimezone().strftime('%H:%M')
        return L(f"остановилась на лимите использования — продолжит сама в {at}",
                 f"stopped at the usage limit — resumes on its own at {at}")
    return L("остановилась на лимите использования — продолжит сама после сброса",
             "stopped at the usage limit — resumes on its own after the reset")


def review_activity(store: "Store", t: dict, session_state: str | None, max_rounds: int) -> str | None:
    """Чем сейчас занято ревью задачи: ожидание CI, ревьюер opencode, мерж или работа исполнителя.
    Фазу пишет сам aiflow review (.aiflow/<id>/phase.json), пока работает; сводку CI — проход очереди."""
    st = t.get("state")
    ci = ci_text(t.get("ci"))
    if st == "ready":
        wait = t.get("review_wait")
        return ((L(f"ждёт ревью {wait}: общие файлы", f"waits for review {wait}: shared files") if wait
                 else L("в очереди на ревью", "queued for review"))
                + (f"; CI: {ci}" if ci else ""))
    if st != "in_review":
        return None
    ph = read_json(store.runs / t["id"] / "phase.json", {}) or {}
    if ph and owner_alive(ph):
        mins = int(age_minutes(ph.get("since") or ph.get("at")))
        took = L(f" ({mins} мин)", f" ({mins} min)") if mins >= 1 else ""
        kind = ph.get("phase")
        if kind == "ci_appear":
            return L("ждёт, пока GitHub запустит CI", "waiting for GitHub to start CI") + took
        if kind == "ci":
            # reviewed — ревьюер работал одновременно с CI и уже ответил: его итог ждёт конца сборки
            return ((L("ревьюер ответил, ждёт CI", "reviewer answered, waiting for CI") if ph.get("reviewed")
                     else L("ждёт CI", "waiting for CI")) + (f": {ci}" if ci else "") + took)
        if kind == "reviewer":
            more = phase_progress(ph)
            # CI может ещё идти: ревьюер читает PR одновременно с ним
            rnd = f"{ph.get('round') or '?'}/{max_rounds}"
            return (L(f"ревьюер opencode, раунд {rnd}", f"opencode reviewer, round {rnd}")
                    + (": " + ", ".join(more) if more else "") + took + (f"; CI: {ci}" if ci else ""))
        if kind == "merge":
            return L("мерж", "merging") + took
    if t.get("approved_sha"):
        return L("одобрен, ждёт мержа", "approved, waiting for merge") + (f"; CI: {ci}" if ci else "")
    if t.get("auto_review"):
        return L("aiflow запускает ревью", "aiflow is starting the review")
    if session_state == "working":
        rv = store.review(t["id"]) or {}
        if rv.get("status") == "ci_failed":
            failed = ": " + ", ".join(map(str, rv["failed"])) if rv.get("failed") else ""
            return L(f"CI упал{failed} — исполнитель чинит", f"CI failed{failed} — the worker is fixing it")
        if rv.get("status") == "changes_requested":
            rnd = f"{rv.get('round') or '?'}/{max_rounds}"
            return L(f"исполнитель правит замечания ревьюера (раунд {rnd})",
                     f"the worker is addressing review comments (round {rnd})")
        return L("исполнитель: слияние с базой, тесты или правки", "worker: merging the base branch, tests or fixes")
    return None


# ---------------------------------------------------------------- status / state for UI

def goal_view(t: dict, tasks: list[dict], cfg: dict) -> dict:
    """Цель в панели: круг, сколько кругов, задачи текущего круга и что с ними."""
    n = int(t.get("goal_round") or 0)
    mine = [c for c in tasks if c.get("goal") == t["id"]]
    now_ = [c for c in mine if int(c.get("goal_round") or 0) == n]
    done = sum(1 for c in mine if c.get("state") in ("merged", "done"))
    top = goal_rounds(t, cfg)
    if t.get("state") == "goal_waiting":
        left = [c["id"] for c in now_ if c.get("state") not in TERMINAL]
        text = L(f"круг {n} из {top}: идут {', '.join(left) or '—'}", f"round {n} of {top}: running {', '.join(left) or '-'}")
    elif t.get("state") == "goal_working":
        text = (L(f"круг {n} закончен — сессия цели решает, что дальше", f"round {n} finished: the goal session decides what is next")
                if n else L("сессия цели изучает проект и ставит первый круг", "the goal session studies the project and queues the first round"))
    else:
        text = ""
    return {"round": n, "max": top, "tasks": len(mine), "finished": done, "text": text,
            "log": [{"round": x.get("round"), "summary": x.get("summary"), "tasks": x.get("tasks") or []}
                    for x in (t.get("goal_log") or [])][-20:]}


def after_merge_cmds(cfg: dict) -> list[str]:
    return [str(c) for c in cfg.get("after_merge") or [] if str(c).strip()]


def scripts_pending(t: dict, cfg: dict) -> bool:
    """Смерженная задача, у которой команды after_merge ещё не прошли: на доске она остаётся на шаге «Мерж»."""
    am = t.get("after_merge")
    return bool(t.get("state") == "merged" and am and isinstance(am.get("scripts"), list) and after_merge_cmds(cfg)
                and am.get("status") != "done")


def step_scripts(t: dict, cfg: dict, runs_dir: Path | None = None) -> list[dict]:
    """Скрипты шагов задачи с состоянием: сейчас только after_merge у смерженной задачи (шаг «Мерж», после
    конца — «Готово»). Результат, у которого команда не совпала с настроенной на этом месте, показывается как
    «ждёт». Запись без списка scripts — от задачи прежней версии: не отслеживается. log — есть файл вывода
    команды (runs_dir/<id>/after_merge/<i>.log) от этой же команды."""
    am = t.get("after_merge")
    cmds = after_merge_cmds(cfg)
    if t.get("state") != "merged" or not am or not cmds or not isinstance(am.get("scripts"), list):
        return []
    st = am.get("status")
    whole = {"done": "ok", "failed": "fail", "lost": "fail"}.get(st) or ("run" if am.get("at") else "wait")
    stored = am["scripts"]
    rows = []
    for i, cmd in enumerate(cmds):
        s = stored[i] if i < len(stored) and isinstance(stored[i], dict) and stored[i].get("cmd") == cmd else None
        status = (s or {}).get("status") or "wait"
        if status == "run" and st in ("failed", "lost"):
            status = "fail"
        status = "run" if status == "run" and not st else status if s else "wait"
        rows.append({"cmd": cmd, "status": status, "code": (s or {}).get("code"), "at": (s or {}).get("at"),
                     "started": (s or {}).get("started"),
                     "log": bool(s and status != "wait" and runs_dir is not None
                                 and (runs_dir / t["id"] / "after_merge" / f"{i}.log").is_file())})
    return [{"hook": "after_merge", "step": STATION["merged"], "status": whole, "busy": not st, "scripts": rows}]


def board_position(t: dict, has_pr: bool, scripts_pending: bool = False) -> tuple[int | None, list[int]]:
    """Где задача на доске и какие шаги она пропустила. → (шаг, пропущенные шаги).
    Законченная задача (смержено, выполнено, ответ дан) стоит на последнем шаге «Готово»; шаги, через
    которые она не проходила, панель рисует бледными. Вопрос или обсуждение без PR идёт «план → готово»:
    шаги между ними бледные заранее; появился PR — задача идёт обычным путём."""
    st = t.get("state", "new")
    final = STATION["done"]
    history = t.get("history") or []
    visited = visited_stations(t)
    if t.get("route") == "self" or t.get("self_executed"):
        visited.add(STATION["in_progress"])  # планировщик делал сам: состояние было planning, шаг — реализация
    if st == "merged" and scripts_pending:
        stage = STATION["merged"]  # команды after_merge ещё не прошли: шаг «Мерж», не «Готово»
    elif st in ("merged", "done", "answered"):
        stage = final
    elif st == "planning" and t.get("route") == "self":
        stage = STATION["in_progress"]
    elif st == "in_review" and t.get("awaiting_merge"):
        stage = STATION["merged"]  # ревьюер одобрил этот коммит, CI не красный: PR ждёт мержа — шаг «Мерж»
    elif st in STATION:
        stage = STATION[st]
    else:  # нужен человек, снята: шаг, на котором задача остановилась
        stage = next((STATION[h["from"]] for h in reversed(history) if h.get("from") in STATION), None)
    if stage is None:
        return None, []
    if stage != final:
        visited.add(stage)
    skipped = [i for i in range(1, stage) if i not in visited]
    if t.get("kind") in TALK_KINDS and not has_pr and stage != final:
        skipped += [i for i in range(max(stage, STATION["planning"]) + 1, final) if i not in skipped]
    return stage, skipped


def plan_check_activity(t: dict, store: "Store | None" = None) -> str:
    """Чем занято ревью плана — строка под названием задачи в панели."""
    pc = t.get("plan_check") or {}
    if pc.get("phase") == "reviewing" and store:
        # ревью плана идёт десятки минут: без шагов и минут в панели оно выглядит зависшим
        ph = read_json(store.runs / t["id"] / "phase.json", {}) or {}
        more = phase_progress(ph)
        mins = int(age_minutes(ph.get("since") or pc.get("started_at")))
        if ph.get("phase") == "plan_reviewer" and more:
            took = L(f" ({mins} мин)", f" ({mins} min)") if mins >= 1 else ""
            return (L("ревьюер проверяет план: ", "the reviewer is checking the plan: ") + ", ".join(more) + took
                    + L("; одобрение — после ревью", "; approval after the review"))
    phase = pc.get("phase") or ""
    if phase == "reviewing":
        return L("ревьюер проверяет план, одобрение — после ревью", "the reviewer is checking the plan, approval after the review")
    if phase == "answering":
        n = pc.get('findings') or 0
        return L(f"планировщик отвечает на замечания ревьюера ({n})", f"the planner is answering the reviewer's comments ({n})")
    return L("план ждёт ревьюера, одобрение — после ревью", "the plan waits for the reviewer, approval after the review")


def reviewer_session(store: "Store", tid: str) -> dict | None:
    """Сессия ревьюера opencode, которую открывает ссылка «Ревьюер»: {session, dir}. Пока ревью идёт — текущая
    (из phase.json): в reviewer.json прогон попадает, только когда закончится. Так было: шло ревью кода, а ссылка
    открывала прошлую сессию — ревью плана."""
    ph = read_json(store.runs / tid / "phase.json", {}) or {}
    if ph.get("session") and owner_alive(ph):
        wt = store.root / ".claude" / "worktrees" / tid  # ревьюер работает в рабочей копии задачи
        return {"session": ph["session"], "dir": str(wt if wt.is_dir() else store.root)}
    run = next((r for r in reversed(reviewer_runs(store, tid)) if r.get("session")), None)
    return {"session": run["session"], "dir": run.get("dir")} if run else None


def wake_reasons() -> dict[str, str]:
    """Зачем очередь будила сессию (поле why записи сессии) — подпись в списке сессий панели."""
    return {"review": L("ревью", "review"), "review_fix": L("правки по ревью", "review fixes"),
            "ci": L("чинит CI", "CI fix"), "conflict": L("конфликт с базовой веткой", "merge conflict"),
            "plan_check": L("ответ на ревью плана", "answers the plan review"),
            "plan_comments": L("правки плана по комментариям", "plan comments"), "amend": L("дополнение", "amendment"),
            "resume": L("возобновление", "resumed"), "nudge": L("напоминание об отчёте", "report reminder"),
            "report": L("отчёт не принят", "report rejected"), "paths": L("разрешены пути", "paths allowed")}


# состояние задачи в момент пробуждения → зачем будили: у записей версий до 0.2.210 поля why нет
WHY_BY_STATE = {"in_review": "review_fix", "ready": "review", "plan_check": "plan_check",
                "plan_review": "plan_comments"}


def session_purpose(t: dict, n: int, e: dict) -> str | None:
    """Подпись сессии в списке: зачем её разбудили. Первая сессия роли — без подписи. Так было: у задачи шесть
    сессий «Исполнитель», и не понять, какая писала код, а какая правила замечания ревьюера."""
    why = e.get("why")
    if not why and n > 1:
        at = parse_iso(e.get("started_at"))
        state = None
        for h in t.get("history") or []:
            ha = parse_iso(h.get("at"))
            if at and ha and ha <= at + dt.timedelta(seconds=5) and h.get("to"):
                state = h["to"]  # состояние, в котором будили (5 с — запас на запись перехода после пробуждения)
        why = WHY_BY_STATE.get(state or "")
    return wake_reasons().get(why) if why else None


def reviewer_sessions(store: "Store", tid: str) -> list[dict]:
    """Сессии ревьюера opencode в списке сессий задачи. Одна сессия идёт несколько раундов (ревьюер продолжает
    её), поэтому прогоны собраны по сессии; идущая сейчас (phase.json) — ещё не в reviewer.json."""
    out: dict[str, dict] = {}
    for run in reviewer_runs(store, tid):
        sid = run.get("session")
        if not sid:
            continue
        s = out.setdefault(sid, {"role": "reviewer", "id": sid, "started_at": run.get("at"),
                                 "model": str(run.get("model") or "").split("/")[-1] or None,
                                 "purpose": L("план", "plan") if run.get("kind") == "plan" else L("код", "code"),
                                 "rounds": 0})
        s["rounds"] += 1
    ph = read_json(store.runs / tid / "phase.json", {}) or {}
    if ph.get("session") and owner_alive(ph):
        s = out.setdefault(ph["session"], {"role": "reviewer", "id": ph["session"], "started_at": ph.get("at"),
                                           "model": None, "rounds": 0,
                                           "purpose": L("план", "plan") if ph.get("kind") == "plan" else L("код", "code")})
        s["state"] = "working"
    for n, s in enumerate(out.values(), 1):
        s["n"] = n
    return list(out.values())


def phase_progress(ph: dict) -> list[str]:
    """Что ревьюер сейчас делает, сколько шагов и токенов — части строки активности."""
    more = [str(ph["doing"])] if ph.get("doing") else []
    if ph.get("steps"):
        more.append(L(f"шаг {ph['steps']}", f"step {ph['steps']}"))
    if ph.get("tokens"):
        more.append(L(f"{fmt_tokens(int(ph['tokens']))} токенов", f"{fmt_tokens(int(ph['tokens']))} tokens"))
    return more


def base_fix_note(q: dict, cfg: dict | None, by_id: dict[str, dict] | None) -> str:
    """Что aiflow делает с красной базовой веткой — или что сделать человеку, если сам он не чинит."""
    by_hand = L("почините ветку или перезапустите упавшую сборку", "fix the branch or rerun the failed build")
    mode = base_fix_mode(cfg)
    fix = q.get("base_fix") or {}
    if mode == "off" and not fix.get("wanted") and not fix.get("task"):
        return by_hand
    decide = L("решите: поставить задачу на починку или продолжить ревью и мерж, если ветку уже чинит другая задача",
               "decide: add a task to fix it, or continue review and merge if another task already fixes the branch")
    if fix.get("infra"):
        at = fmt_when(fix["rerun_at"]) if fix.get("rerun_at") else ""
        return L(f"{fix['infra']}; aiflow перезапускает упавшие задания сам" + (f" (последний раз в {at})" if at else "")
                 + ", задачу на починку не ставит. Если раннеры офлайн — поднимите их",
                 f"{fix['infra']}; aiflow reruns the failed jobs itself" + (f" (last at {at})" if at else "")
                 + " and queues no fix task. If the runners are offline, bring them back")
    if fix.get("task"):
        state = ((by_id or {}).get(fix["task"]) or {}).get("state")
        if state in TERMINAL:
            return L(f"задача {fix['task']} закончилась, а ветка всё ещё красная — {decide}",
                     f"task {fix['task']} has ended, but the branch is still red — {decide}")
        if state == "needs_human":
            return L(f"чинит задача {fix['task']}, и ей нужны вы", f"task {fix['task']} is fixing it and needs you")
        return L(f"чинит задача {fix['task']}", f"task {fix['task']} is fixing it")
    if fix.get("wanted"):
        return L("задача на починку будет поставлена на ближайшем проходе очереди",
                 "the task to fix it is added on the next queue pass")
    if fix.get("asked"):
        return L(f"сборка упала и после перезапуска — {decide}", f"the build failed after the rerun too — {decide}")
    then = (L("поставит задачу на починку", "it queues a task to fix them") if mode == "auto"
            else L("спросит вас, что делать", "it asks you what to do"))
    if fix.get("reruns"):
        failed = str(fix.get("failed") or "")
        at = fmt_when(fix["rerun_at"]) if fix.get("rerun_at") else ""
        if lang() == "en":
            what = f"{failed} failed, " if failed else ""
            return (f"{what}aiflow reran the failed build jobs{' at ' + at if at else ''} and waits for the result; "
                    f"if they fail again, {then}")
        what = f"упал{'и' if failed[:1].isdigit() else ''} {failed}, " if failed else ""
        return (f"{what}aiflow перезапустил упавшие задания сборки{' в ' + at if at else ''}"
                f" и ждёт их итога; упадут снова — {then}")
    if mode == "auto":
        return L("aiflow чинит сам: перезапускает упавшие задания сборки, а если они падают снова — ставит задачу на починку",
                 "aiflow fixes it on its own: it reruns the failed build jobs, and if they fail again, it queues a task to fix them")
    return L("aiflow перезапускает упавшие задания сборки, а если они падают снова — спросит вас, что делать",
             "aiflow reruns the failed build jobs, and if they fail again, it asks you what to do")


def paused_state(q: dict) -> dict | None:
    """Пауза очереди для панели. kept — причины, которые кнопка «Продолжить очередь» не снимает (нет базовой
    ветки): у каждой, что её снимет. Когда других причин нет, кнопка не работает совсем."""
    paused = q.get("paused")
    if not paused:
        return None
    pauses = q.get("pauses") or {}
    lifts = L("пауза снимется сама", "the pause lifts on its own")
    return {**paused, "kept": [{"reason": r, "lifts": PAUSE_LIFTS.get(r, lifts)}
                               for r in kept_pauses(pauses) if r in queue_pauses(pauses)]}


def review_hold_state(q: dict, cfg: dict | None = None, by_id: dict[str, dict] | None = None) -> dict | None:
    """Ревью и мерж ждут, а очередь работает (красная базовая ветка): что их отпустит, что aiflow уже
    делает и адрес упавшей сборки, если он известен."""
    hold = q.get("review_hold")
    if not hold:
        return None
    note = str(hold.get("note") or "")
    fix = q.get("base_fix") or {}
    reasons = hold.get("reasons") or []
    if "integration_red" not in reasons:  # держат только упавшие раннеры: панели нужен свой заголовок
        return {"reasons": reasons, "at": hold.get("at"), "rerun": False, "url": "",
                "title": PAUSE_NAMES.get(reasons[0], reasons[0]) if reasons else "",
                "lifts": "; ".join(PAUSE_LIFTS.get(r, "") for r in reasons)}
    return {"reasons": reasons, "at": hold.get("at"),
            # перезапуск идёт: на GitHub сборка уже не красная, а идущая — панель так и пишет
            "rerun": bool(fix.get("reruns") and not fix.get("task") and not fix.get("asked") and not fix.get("wanted")
                          and base_fix_mode(cfg) != "off"),
            # ask — очередь ждёт вашего решения; can_fix — задачу на починку можно поставить кнопкой: её ещё нет
            # или прежняя закончилась, а ветка так и красная
            "ask": bool(fix.get("asked") and not fix.get("task") and not fix.get("wanted")),
            "can_fix": not fix.get("wanted") and (
                not fix.get("task") or ((by_id or {}).get(fix["task"]) or {}).get("state") in TERMINAL),
            "lifts": PAUSE_LIFTS["integration_red"] + ": " + base_fix_note(q, cfg, by_id),
            "url": note if note.startswith("http") else ""}


def hold_text(t: dict) -> str:
    """Строка задачи на паузе: с какого времени и почему; что делать, чтобы она пошла дальше."""
    h = t.get("hold") or {}
    reason = f" ({h['reason']})" if h.get("reason") else ""
    return L(f"на паузе{reason}: очередь её не двигает, идущий ход сессии доработает — нажмите «Продолжить»",
             f"paused{reason}: the queue does not move it, a running session turn finishes — press “Resume”")


def build_state(store: Store, sessions: dict[str, dict] | None = None, repo_url: str = "") -> dict:
    import aiflow_service as svc  # импорт здесь: aiflow → aiflow_view → aiflow_service → aiflow
    cfg = store.config()
    q = store.queue()
    tasks = store.tasks()
    panel, project = svc.panel_url(), svc.project_key(store.root)
    app_links = bool(panel) and svc.protocol_registered()  # один раз на снимок: это чтение реестра
    prices = price_table()
    project_usage: dict[str, dict] = {}
    out = []
    by_id = {t["id"]: t for t in tasks}
    # команды панели и CLI, которые очередь ещё не выполнила: кнопки задачи держатся выключенными и после
    # перезагрузки страницы (раньше это помнила только сама страница)
    waiting_cmds: dict[str, list[str]] = {}
    for c in store.pending_commands():
        if isinstance(c, dict) and c.get("id"):
            waiting_cmds.setdefault(str(c["id"]), []).append(str(c.get("cmd") or ""))
    for t in tasks:
        st = t.get("state", "new")
        waits_for = waiting_deps(store, t, by_id) if st in ("new", "approved") else []
        usage, cost, _ = priced(task_usage(t), prices)
        add_usage(project_usage, task_usage(t))
        cur = {}
        for role in ("worker", "planner"):
            lst = (t.get("sessions") or {}).get(role) or []
            if lst:
                e = lst[-1]
                live = (sessions or {}).get(e["id"]) or {}
                cur = {"role": role, "id": e["id"], "state": live.get("state"), "waiting": live.get("waitingFor")}
                break
        # все сессии задачи по порядку запуска: панель показывает любую для чтения (aiflow_ui /api/transcript)
        every = sorted(((role, n, e) for role in ("planner", "worker")
                        for n, e in enumerate((t.get("sessions") or {}).get(role) or [], 1)
                        if isinstance(e, dict) and e.get("id") and e.get("session_id")),
                       key=lambda x: str(x[2].get("started_at") or ""))
        listed = [{"role": role, "n": n, "id": e["id"], "started_at": e.get("started_at"), "model": e.get("model"),
                   "purpose": session_purpose(t, n, e),
                   "state": ((sessions or {}).get(e["id"]) or {}).get("state")} for role, n, e in every]
        listed = sorted(listed + reviewer_sessions(store, t["id"]), key=lambda s: str(s.get("started_at") or ""))
        review = store.review(t["id"]) or {}
        pr = t.get("pr")
        needs = None
        # Планировщик дорабатывает план: вы ответили на его вопросы или написали в его чат. Ждёт сейчас не
        # вас — пункт «Ждут вас» вернётся, когда он обновит план. Так было: ответили по кнопке «Ответить»,
        # а пункт с ней висел все восемь минут, пока планировщик вносил ответ в план.
        reworking = (st == "plan_review" and cur.get("role") == "planner" and cur.get("state") == "working"
                     and not unplanned_amendments(t))
        if st == "plan_review" and t.get("approve_hold"):
            needs = None  # одобрено: ждём, пока планировщик закончит доработку
        elif reworking:
            needs = None
        elif st == "plan_review" and not t.get("plan_approved") and unplanned_amendments(t):
            # в плане ещё нет дополнения пользователя: одобрять нечего. Ждать тут должен он, только если
            # планировщик не работает и дополнение до него не доходит
            waits = unplanned_amendments(t)
            oldest = min((a.get("at") or "" for a in waits), default="")
            if cur.get("state") != "working" and age_minutes(oldest) > 10:
                nums = amendment_numbers(waits)
                needs = L(f"дополнение {nums} не попало в план: планировщик не работает — откройте его сессию",
                          f"addition {nums} is not in the plan: the planner is not working — open its session")
        elif st == "plan_review" and not t.get("plan_approved"):
            needs = L("обсудить и одобрить план", "discuss and approve the plan")
            if t.get("plan_questions"):
                n = len(t["plan_questions"])
                needs = L(f"ответить на вопросы планировщика ({n}): пока они открыты, план не одобрить",
                          f"answer the planner's questions ({n}): the plan cannot be approved while they are open")
            if t.get("split_into"):  # задачу разбили: одобряется план только её части
                parts, rest = len(t["split_into"]) + 1, ", ".join(t["split_into"])
                needs += L(f" первой части (всего частей: {parts}; остальные: {rest})",
                           f" of the first part (parts in all: {parts}; the others: {rest})")
            elif t.get("split_of"):
                needs += L(f" этой части задачи {t['split_of']}", f" of this part of task {t['split_of']}")
        elif st == "needs_human":
            needs = short_reason(t.get("human_reason")) or L("нужен человек", "needs you")
        elif st == "in_progress" and is_interactive(t) and cur.get("state") in ("done", "blocked"):
            needs = L("интерактивная сессия ждёт вас — откройте её", "the interactive session needs you — open it")
        elif st == "discussing" and cur.get("state") in ("done", "blocked"):
            # ждёт вас разговор, чья сессия закончила ход. Сразу после запуска её состояния в `claude agents`
            # ещё нет — так вопрос висел в «Ждут вас», пока сессия читала задачу
            needs = (L("вопрос ждёт вас — откройте сессию", "the question is waiting for you — open the session")
                     if t.get("kind") == "ask"
                     else L("обсуждение ждёт вас — откройте сессию", "the discussion is waiting for you — open the session"))
        elif cur.get("state") == "blocked" and st not in TERMINAL and st != "new":
            # у задачи в очереди сессия осталась от прошлой попытки (планировщик остановился, задача ждёт
            # зависимость): её вопрос уже никого не ждёт, как и у завершённой задачи
            # у завершённой задачи сессия хранится, но её вопрос уже никого не ждёт
            # «blocked» у сессии — это и настоящий вопрос, и просто конец хода: сессия отчиталась и стоит, пока
            # очередь не разберёт отчёт. Так «сессия ждёт ответа (вопрос)» мелькало в «Ждут вас» на несколько
            # секунд после каждого плана. Ждёт ли сессия человека, известно в трёх случаях: Claude Code назвал,
            # чего она ждёт (waitingFor: разрешение, вопрос); очередь на своём проходе увидела, что отчёта нет,
            # и записала её вопрос (waits); планировщик отвечает на замечания ревью плана и остановился.
            recorded = t.get("waits") if (t.get("waits") or {}).get("sid") == cur.get("id") else None
            said = (recorded or {}).get("text") or ""
            answering = st == "plan_check" and (t.get("plan_check") or {}).get("phase") == "answering"
            if recorded is not None or cur.get("waiting") or answering:
                if said:
                    needs = L(f"сессия ждёт ответа: {said}", f"the session is waiting for your answer: {said}")
                else:
                    what = cur.get("waiting") or L("вопрос", "question")
                    needs = L(f"сессия ждёт ответа ({what})", f"the session is waiting for your answer ({what})")
        doing_self = st == "planning" and t.get("route") == "self"
        goal = goal_view(t, tasks, cfg) if t.get("kind") == "goal" else None
        stage, skipped = board_position(t, bool(pr), scripts_pending(t, cfg))
        out.append({
            "id": t["id"], "title": t.get("title", ""), "state": st,
            "label": L("планировщик делает сам", "the planner does it") if doing_self else
                     L("вопрос", "question") if st == "discussing" and t.get("kind") == "ask" else
                     L("интерактивная сессия", "interactive session") if st == "in_progress" and is_interactive(t) else
                     STAGE_LABEL.get(st, st),
            "kind": t.get("kind") or "task", "answer": (t.get("answer") or {}).get("summary") if st == "answered" else done_note(t) if st == "done" else None,
            "stage": stage, "skipped": skipped,
            "complexity": t.get("complexity"), "pr": pr,
            "pr_state": (("merged" if st == "merged" else t.get("pr_state")) or None) if pr else None,
            "pr_url": f"{repo_url}/pull/{pr}" if pr and repo_url else None,
            "rounds": review.get("round"), "max_rounds": int(cfg["max_rounds"]) + int(t.get("extra_rounds") or 0),
            "allowed_paths": t.get("allowed_protected_paths") or [],
            "tokens": task_tokens(t), "cycles": task_cycles(t), "steps": task_steps(t), "usage": usage, "cost": round(cost, 4), "session": cur, "sessions": listed, "pending": waiting_cmds.get(t["id"], []), "needs": needs,
            "action": t.get("human_action") if st == "needs_human" else None,
            "hold": t.get("hold") if st not in TERMINAL else None,
            "activity": hold_text(t) if t.get("hold") and st not in TERMINAL
                        else (L("планировщик делает сам, PR появится по готовности",
                           "the planner does it, the PR appears when it is ready")
                         + (L(f". Что делает: {t['route_note']}", f". Doing: {t['route_note']}") if t.get("route_note") else ""))
                        if doing_self
                        else limit_text(q) if t.get("limit_stopped") and st not in TERMINAL
                        else (L("ждёт задачу: ", "waits for task: ") + ", ".join(waits_for)) if waits_for
                        else plan_check_activity(t, store) if st == "plan_check"
                        else (L("планировщик вносит ваши ответы в план: одобрить или ответить снова можно после этого",
                                "the planner is putting your answers into the plan: approve or answer again after that")
                              if t.get("plan_questions") else
                              L("планировщик дорабатывает план: одобрить можно после этого",
                                "the planner is reworking the plan: approve it after that")) if reworking
                        else L(f"планировщик вносит в план дополнение {amendment_numbers(unplanned_amendments(t))}: "
                               "план будет готов после этого",
                               f"the planner is adding addition {amendment_numbers(unplanned_amendments(t))} to the plan: "
                               "the plan is ready after that") if st == "plan_review" and unplanned_amendments(t)
                        else L("ревью начнётся, когда базовая ветка позеленеет",
                               "the review starts when the base branch turns green") if st == "ready" and q.get("review_hold")
                        and not q.get("paused") and blocking_pauses(q.get("pauses"), t)
                        else review_activity(store, t, cur.get("state"), int(cfg["max_rounds"]) + int(t.get("extra_rounds") or 0)),
            "waits_for": waits_for,
            "serve": aiflow_serve.view(store, t["id"]) if st not in TERMINAL else [],
            "ci": t.get("ci") if st in ("ready", "in_review") else None,
            "ci_checks": t.get("ci_checks") or None,
            "step_scripts": step_scripts(t, cfg, store.runs), "scripts_pending": scripts_pending(t, cfg),
            "models": {f: t[f] for f in MODEL_FIELDS if t.get(f)},
            "reviewer_session": (reviewer_session(store, t["id"]) or {}).get("session"),
            "depends_on": t.get("depends_on") or [], "state_at": t.get("state_at"),
            "split_of": t.get("split_of"), "split_into": t.get("split_into") or [],
            "goal": t.get("goal"), "goal_round": t.get("goal_round") if t.get("goal") else None, "goal_info": goal,
            "created_at": t.get("created_at"), "updated_at": task_updated_at(t),
            "active_at": last_activity(store, t, cur.get("state")),
            "open_url": svc.task_open_url(project, t["id"], panel, app=app_links) if panel else None,
            "launching": bool(t.get("launching")), "review_lock": t["id"] in (q.get("review_locks") or []),
            "amendments": len(t.get("amendments") or []),
            "amend_pending": sum(1 for a in active_amendments(t) if not a.get("delivered_at")),
            # защищённые пути, которые задаче нужны и не разрешены: кнопка «Разрешить пути…» держится до разрешения
            "wants_paths": wanted_paths(t, review, cfg),
            # открытые вопросы планировщика из плана: панель показывает их вместо кнопки «Одобрить план»
            "questions": (t.get("plan_questions") or []) if st == "plan_review" else [],
            "asks_paths": bool(wanted_paths(t, review, cfg) or (t.get("path_asked") and st not in TERMINAL)
                               or (st == "needs_human" and PATH_ASK_RE.search(str(t.get("human_reason") or ""))
                                   and not DENIED_RE.search(str(t.get("human_reason") or "")))),
        })
        if goal and not out[-1]["activity"] and st in GOAL_STATES:
            out[-1]["activity"] = goal["text"]
        # Задача ждёт пользователя, а в её строке на доске пусто: точка стоит на шаге, и задача выглядит зависшей
        # (так план с вопросами планировщика полчаса ждал ответа). Блок «Ждут вас» вверху страницы это говорит,
        # но смотрят и на саму строку.
        if needs and not out[-1]["activity"]:
            out[-1]["activity"] = L("ждёт вас: ", "waiting for you: ") + needs
    coordinator = coordinator_state(store, prices)
    add_usage(project_usage, coordinator.pop("raw"))
    total_usage, total_cost, unpriced = priced(project_usage, prices)
    return {
        "version": BUILD, "lang": lang(), "repo": store.root.name, "repo_url": repo_url, "base": cfg["base_branch"],
        **({"base_ci": q["base_ci"]} if q.get("base_ci") else {}),  # CI/CD базовой ветки: нет данных — нет поля
        "paused": paused_state(q), "review_hold": review_hold_state(q, cfg, by_id), "review_lock": q.get("review_lock"), "concurrency": cfg["concurrency"],
        "monitor_pid": FileLock(store.runs / "monitor.lock").owner(),
        "tick_error": read_json(store.runs / "tick_error.json", None),  # проход очереди падает: пишет служба
        "usage": total_usage, "cost": round(total_cost, 4), "unpriced": unpriced,
        "coordinator": coordinator,  # чаты «Дать задачу»: входят в итог проекта, но не относятся ни к одной задаче
        "tasks": out, "events": list(reversed(store.events(40))), "now": iso(),
        "stats": build_stats(store, STATS_DAYS, tasks),
    }


def last_activity(store: Store, t: dict, session_state: str | None) -> str | None:
    """Когда по незаконченной задаче последний раз шла работа: сессия писала в свой транскрипт или ревью
    обновляло свою фазу (ревьюер читает PR, пока сессия исполнителя молчит). None — сейчас никто не работает.
    Так было: «обновлена» — время смены стадии, и задача, которая час шла по раундам ревью, выглядела зависшей."""
    if t.get("state") in TERMINAL:
        return None
    marks = []
    if session_state == "working":
        for role in ("worker", "planner"):
            lst = (t.get("sessions") or {}).get(role) or []
            if lst:
                marks.append(transcript_written_at(lst[-1].get("session_id")))
                break
    ph = read_json(store.runs / t["id"] / "phase.json", {}) or {}
    if ph and owner_alive(ph):
        marks.append(ph.get("at"))
    times = [(d, m) for d, m in ((parse_iso(m), m) for m in marks) if d]
    return max(times)[1] if times else None


def task_updated_at(t: dict) -> str | None:
    """Когда с задачей последний раз что-то произошло: смена стадии, пробуждение сессии, дополнение."""
    marks = [t.get("created_at"), t.get("state_at")]
    marks += [h.get("at") for h in t.get("history") or []]
    marks += [a.get("at") for a in t.get("amendments") or []]
    times = [(d, m) for d, m in ((parse_iso(m), m) for m in marks) if d]
    return max(times)[1] if times else None


def fmt_when(s: str | None) -> str:
    """Дата для таблицы статуса, в местном времени: сегодня — время, иначе день и месяц (и год, если не этот)."""
    d = parse_iso(s)
    if not d:
        return "—"
    d, today = d.astimezone(), dt.datetime.now().astimezone()
    if d.date() == today.date():
        return d.strftime("%H:%M")
    return d.strftime("%d.%m" if d.year == today.year else "%d.%m.%Y")


def fmt_tokens(n: int) -> str:
    return f"{n / 1_000_000:.1f}M" if n >= 1_000_000 else f"{n / 1000:.0f}k" if n >= 1000 else str(n)


def fmt_hit(models: dict | None) -> str:
    """Доля попаданий в кэш по расходу (словарь по моделям): сначала суммы, потом деление; нет входа — «—»."""
    total = {k: sum(int(u.get(k) or 0) for u in (models or {}).values()) for k in ("input", "cache_read", "cache_write")}
    rate = cache_hit_rate(total)
    return "—" if rate is None else f"{rate:.1f}%"


def print_status(state: dict) -> None:
    p = state["paused"]
    head = f"aiflow · {state['repo']} · " + L("база ", "base ") + state["base"]
    head += L(" · ПАУЗА", " · PAUSED") + f" ({', '.join(p.get('reasons') or [p.get('reason')])})" if p else ""
    hold = state.get("review_hold") or {}
    if hold:  # причина своя: красная ветка или упавшие раннеры, а не всегда «ветка красная»
        what = hold.get("title") or L("базовая ветка красная", "base branch is red")
        head += " · " + what + L(": ревью и мерж ждут", ": review and merge wait")
    head += "" if state["monitor_pid"] else L(" · монитор не запущен", " · monitor is not running")
    print(head)
    if not state["tasks"]:
        print(L("Задач нет. Добавьте их через /aiflow:intake.", "No tasks. Add them with /aiflow:intake."))
        return
    rows = [(L("задача", "task"), L("состояние", "state"), "PR", L("раунды", "rounds"), L("токены", "tokens"),
             L("кэш", "cache hit"), L("циклы", "cycles"), L("цена", "cost"), L("создана", "created"), L("обновлена", "updated"),
             L("сессия", "session"))]
    for t in state["tasks"]:
        s = t["session"]
        rows.append((t["id"], t["label"] + (" 🔒" if t["review_lock"] else "")
                     + (f" · {t['activity']}" if t.get("activity") and t["state"] == "in_review" else ""),
                     f"#{t['pr']}" if t["pr"] else "—",
                     f"{t['rounds']}/{t['max_rounds']}" if t["rounds"] else "—",
                     fmt_tokens(t["tokens"]), fmt_hit(t.get("usage")), str(sum((t.get("cycles") or {}).values()) or "—"),
                     f"${t['cost']:.2f}" if t.get("cost") else "—",
                     fmt_when(t.get("created_at")), fmt_when(t.get("updated_at")),
                     (f"{s.get('role')} {s.get('id')} {s.get('state') or ''}".strip()
                      + (L(f", работа в {fmt_when(t['active_at'])}", f", active at {fmt_when(t['active_at'])}")
                         if t.get("active_at") else "")) if s else "—"))
    widths = [max(len(str(r[i])) for r in rows) for i in range(len(rows[0]))]
    for r in rows:
        print("  ".join(str(c).ljust(w) for c, w in zip(r, widths, strict=True)))
    co = state.get("coordinator") or {}
    if co.get("tokens"):
        print(L(f"Координатор: {fmt_tokens(co['tokens'])} токенов", f"Coordinator: {fmt_tokens(co['tokens'])} tokens")
              + L(f", кэш {fmt_hit(co.get('usage'))}", f", cache hit {fmt_hit(co.get('usage'))}")
              + (f", ${co['cost']:.2f}" if co.get("cost") else ""))
    if state.get("cost"):
        print(L(f"Всего по проекту: ${state['cost']:.2f} по ценам API", f"Project total: ${state['cost']:.2f} at API prices")
              + (L(" (без цены: ", " (no price: ") + ", ".join(state["unpriced"]) + ")" if state.get("unpriced") else ""))
    waiting = [t for t in state["tasks"] if t["needs"]]
    if waiting:
        print(L("\nЖдут вас:", "\nWaiting for you:"))
        for t in waiting:
            print(f"  {t['id']}: {t['needs']}" + (f" — {t['pr_url']}" if t["pr_url"] else ""))
            if t.get("action"):
                print(L("    что сделать: ", "    what to do: ") + t["action"])


# ---------------------------------------------------------------- статистика

STATS_DAYS = 30
# стадии, время в которых показывает статистика, в порядке конвейера
STATS_STAGES = ("planning", "plan_check", "plan_review", "approved", "in_progress", "ready", "in_review", "needs_human")


def human_code(h: dict) -> str:
    """Код причины перехода в «нужен человек» (ключ HUMAN_CODES)."""
    if h.get("code") in HUMAN_CODES:
        return h["code"]
    note = str(h.get("note") or "").lower()
    return next((code for code, words in HUMAN_CODE_WORDS if any(w in note for w in words)), "other")


def median(values: list[float]) -> float | None:
    v = sorted(values)
    if not v:
        return None
    mid = len(v) // 2
    return v[mid] if len(v) % 2 else (v[mid - 1] + v[mid]) / 2


def percentile(values: list[float], q: float) -> float | None:
    """Значение, не больше которого доля q значений (ближайший ранг)."""
    v = sorted(values)
    return v[max(0, min(len(v) - 1, math.ceil(q * len(v)) - 1))] if v else None


def stage_hours(t: dict) -> dict[str, float]:
    """Сколько часов задача провела в каждой стадии — по истории переходов. Незаконченная стадия идущей
    задачи считается до текущего момента. История хранит последние HISTORY_KEEP переходов: у задачи,
    которая ходила по кругу дольше, начало не учитывается."""
    out: dict[str, float] = {}
    hist = sorted((h for h in t.get("history") or [] if parse_iso(h.get("at"))), key=lambda h: parse_iso(h["at"]))
    for i, h in enumerate(hist):
        start = parse_iso(h["at"])
        if i + 1 < len(hist):
            end = parse_iso(hist[i + 1]["at"])
        elif h.get("to") in TERMINAL:
            continue
        else:
            end = now()
        if h.get("to"):
            out[h["to"]] = out.get(h["to"], 0.0) + max(0.0, (end - start).total_seconds() / 3600)
    return out


def build_stats(store: Store, days: int = STATS_DAYS, tasks: list[dict] | None = None) -> dict:
    """Сводка по задачам проекта, созданным за последние days дней (0 — за всё время): сколько раз и почему
    задачи уходили к человеку, сколько раундов ревью, время по стадиям, цена. Вопросы и обсуждения
    (kind ask, discuss) не считаются: у них нет ни ревью, ни мержа."""
    since = now() - dt.timedelta(days=days) if days else None
    picked = []
    for t in tasks if tasks is not None else store.tasks():
        created = parse_iso(t.get("created_at"))
        if t.get("kind") in TALK_KINDS + ("session",) or (since and created and created < since):
            continue
        picked.append(t)
    prices = price_table()
    codes: dict[str, int] = {}
    asked, rounds, lead, costs = 0, {}, [], []
    cycles: dict[str, list[int]] = {}
    stages: dict[str, list[float]] = {}
    for t in picked:
        to_human = [h for h in t.get("history") or [] if h.get("to") == "needs_human"]
        asked += bool(to_human)
        for h in to_human:
            code = human_code(h)
            codes[code] = codes.get(code, 0) + 1
        for st, hours in stage_hours(t).items():
            if st in STATS_STAGES:
                stages.setdefault(st, []).append(hours)
        if t.get("state") not in FINISHED:
            continue
        rnd = (store.review(t["id"]) or {}).get("round")
        if t.get("state") == "merged" and isinstance(rnd, int) and rnd > 0:
            rounds[rnd] = rounds.get(rnd, 0) + 1
        done = [h.get("at") for h in t.get("history") or [] if h.get("to") in FINISHED] or [t.get("state_at")]
        a, b = parse_iso(t.get("created_at")), parse_iso(done[-1])
        if a and b:
            lead.append(max(0.0, (b - a).total_seconds() / 3600))
        cost = priced(task_usage(t), prices)[1]
        if cost:
            costs.append(cost)
        for role, n in task_cycles(t).items():
            cycles.setdefault(role, []).append(n)
    reviewed = sum(rounds.values())

    def r1(x: float | None) -> float | None:
        return None if x is None else round(x, 1)

    return {
        "days": days, "tasks": len(picked),
        "finished": sum(1 for t in picked if t.get("state") in FINISHED),
        "cancelled": sum(1 for t in picked if t.get("state") == "cancelled"),
        "active": sum(1 for t in picked if t.get("state") not in TERMINAL),
        "human": {"tasks": asked, "times": sum(codes.values()),
                  "codes": [{"code": c, "label": HUMAN_CODES[c], "n": n}
                            for c, n in sorted(codes.items(), key=lambda x: (-x[1], x[0]))]},
        "rounds": {"by_round": {str(k): rounds[k] for k in sorted(rounds)}, "reviewed": reviewed,
                   "average": r1(sum(k * n for k, n in rounds.items()) / reviewed) if reviewed else None},
        "hours": {"median": r1(median(lead)), "p90": r1(percentile(lead, 0.9)), "tasks": len(lead)},
        "stages": [{"state": st, "label": STAGE_LABEL.get(st, st), "tasks": len(stages[st]),
                    "median": round(median(stages[st]) or 0.0, 2), "total": r1(sum(stages[st]))}
                   for st in STATS_STAGES if stages.get(st)],
        "cost": {"total": round(sum(costs), 2), "median": None if not costs else round(median(costs) or 0.0, 2),
                 "tasks": len(costs)},
        # циклы модели на выполненную задачу, по ролям: где задача тратит время
        "cycles": [{"role": role, "label": label, "tasks": len(cycles[role]), "median": round(median(cycles[role]) or 0)}
                   for role, label in CYCLE_ROLES.items() if cycles.get(role)],
    }


DAILY_ROLES = ("planner", "worker", "reviewer", "coordinator")
DAILY_CACHE = ("cache", "cache_claude", "cache_reviewer")  # суммы токенов для доли попаданий в кэш: все, Claude, ревьюер


def local_day(at: str | None) -> str | None:
    """Дата по местному времени машины: «день» на графиках — день человека, а не UTC."""
    t = parse_iso(at)
    return t.astimezone().date().isoformat() if t else None


def build_daily(store: Store, days: int = 30, tasks: list[dict] | None = None) -> dict:
    """Статистика по дням за последние days дней: задачи (созданы, закончены, сняты), цена и токены по ролям
    (планировщик, исполнитель, ревьюер, координатор). Цена — по тарифам API, как в расходе токенов; токены —
    вход + выход + запись в кэш, как на доске."""
    today = dt.datetime.now().astimezone().date()
    first = today - dt.timedelta(days=max(1, days) - 1)
    dates = [(first + dt.timedelta(days=i)).isoformat() for i in range((today - first).days + 1)]
    rows = {d: {"date": d, "created": 0, "finished": 0, "cancelled": 0,
                "cost": dict.fromkeys(DAILY_ROLES, 0.0), "tokens": dict.fromkeys(DAILY_ROLES, 0),
                "finished_tokens": {"planner": 0, "worker": 0, "reviewer": 0},
                # для доли попаданий в кэш: суммы, не проценты. Всё вместе и отдельно сессии Claude (планировщик,
                # исполнитель, координатор) и ревьюер opencode: у него другая модель и свой кэш, а входа больше всех
                **{k: {"input": 0, "cache_read": 0, "cache_write": 0} for k in DAILY_CACHE},
                "lines": {"added": 0, "deleted": 0, "prs": 0}} for d in dates}
    prices = price_table()
    unpriced: set[str] = set()
    seen: set[str] = set()  # возобновлённая сессия копирует историю прошлой: сообщение считается один раз
    # журнал, не менявшийся с начала периода (с запасом на сутки — пояса), в период ничего не добавит
    since = dt.datetime.combine(first, dt.time()).astimezone().timestamp() - 86400

    def spend(role: str, day: str | None, model: str, u: dict, cost: float | None = None) -> None:
        r = rows.get(day or "")
        if not r:
            return
        if cost is None:
            cost = usage_cost(model, u, prices)
            if cost is None:
                unpriced.add(model)
                cost = 0.0
        r["cost"][role] += cost
        r["tokens"][role] += int(u.get("input") or 0) + int(u.get("output") or 0) + int(u.get("cache_write") or 0)
        for part in ("cache", "cache_reviewer" if role == "reviewer" else "cache_claude"):
            for k in r[part]:
                r[part][k] += int(u.get(k) or 0)

    for t in tasks if tasks is not None else store.tasks():
        r = rows.get(local_day(t.get("created_at")) or "")
        if r and t.get("kind") not in TALK_KINDS:
            r["created"] += 1
        end = next((h.get("at") for h in reversed(t.get("history") or []) if h.get("to") in TERMINAL), None)
        r = rows.get(local_day(end or (t.get("state_at") if t.get("state") in TERMINAL else None)) or "")
        if r and t.get("state") in TERMINAL and t.get("kind") not in TALK_KINDS:
            r["cancelled" if t.get("state") == "cancelled" else "finished"] += 1
            if t.get("state") != "cancelled":  # все токены задачи — в день её окончания
                for role, n in task_tokens_by_role(t).items():
                    r["finished_tokens"][role] += n
        # строки — в день мержа PR; вопрос или обсуждение, чей PR смержен, тоже меняли код
        pl = t.get("pr_lines") or {}
        r = rows.get(local_day(pl.get("merged_at")) or "")
        if (r and pl.get("pr") == t.get("pr")
                and isinstance(pl.get("additions"), int) and isinstance(pl.get("deletions"), int)):
            r["lines"]["added"] += pl["additions"]
            r["lines"]["deleted"] += pl["deletions"]
            r["lines"]["prs"] += 1
        for role, lst in (t.get("sessions") or {}).items():
            for e in lst or []:
                for mid, (model, u, at) in session_messages(e.get("session_id"), since).items():
                    if mid not in seen:
                        seen.add(mid)
                        spend("planner" if role == "planner" else "worker", local_day(at), model, message_usage(u))
        for run in reviewer_runs(store, t["id"]):
            # у ревьюера opencode цену считает он сам (0 — бесплатная модель)
            spend("reviewer", local_day(run.get("at")), str(run.get("model") or "opencode"), run,
                  float(run.get("cost") or 0))
    for session_id in coordinator_sessions(store):
        for mid, (model, u, at) in session_messages(session_id, since).items():
            if mid not in seen:
                seen.add(mid)
                spend("coordinator", local_day(at), model, message_usage(u))
    for r in rows.values():
        r["cost"] = {k: round(v, 4) for k, v in r["cost"].items()}
    return {"days": len(dates), "rows": [rows[d] for d in dates], "unpriced": sorted(unpriced)}


def fmt_hours(h: float | None) -> str:
    if h is None:
        return "—"
    if h < 1:
        return L(f"{h * 60:.0f} мин", f"{h * 60:.0f} min")
    return L(f"{h:.1f} ч", f"{h:.1f} h") if h < 48 else L(f"{h / 24:.1f} дн", f"{h / 24:.1f} d")


def print_stats(name: str, s: dict) -> None:
    span = (L(f"за {s['days']} дн", f"for {s['days']} days") if s["days"] else L("за всё время", "for all time"))
    print(f"aiflow · {name} · " + L("статистика ", "stats ") + span)
    if not s["tasks"]:
        print(L("Задач за это время нет.", "No tasks in this period."))
        return
    print(L(f"Задач: {s['tasks']} — выполнено {s['finished']}, снято {s['cancelled']}, идут {s['active']}",
            f"Tasks: {s['tasks']} — {s['finished']} done, {s['cancelled']} cancelled, {s['active']} active"))
    h = s["human"]
    share = h["tasks"] * 100 // s["tasks"]
    print(L(f"Уходили к человеку: {h['tasks']} из {s['tasks']} ({share}%), всего {h['times']} раз",
            f"Needed you: {h['tasks']} of {s['tasks']} ({share}%), {h['times']} times in all"))
    for c in h["codes"]:
        print(f"  {c['n']:3d}  {c['label']}")
    r = s["rounds"]
    if r["reviewed"]:
        print(L("Раундов ревью до одобрения: ", "Review rounds before approval: ")
              + ", ".join(f"{k} — {n}" for k, n in r["by_round"].items())
              + L(f" (в среднем {r['average']})", f" (average {r['average']})"))
    if s["hours"]["tasks"]:
        med, p90 = fmt_hours(s["hours"]["median"]), fmt_hours(s["hours"]["p90"])
        print(L(f"От постановки до готовности: медиана {med}, 90% задач — до {p90}",
                f"From queued to done: median {med}, 90% of tasks within {p90}"))
    if s["stages"]:
        print(L("Время в стадии (медиана по задачам, которые в ней были):",
                "Time in stage (median over the tasks that were in it):"))
        for st in s["stages"]:
            print(f"  {fmt_hours(st['median']):>8}  {st['label']} ({st['tasks']})")
    if s["cost"]["tasks"]:
        med, total = f"${s['cost']['median']:.2f}", f"${s['cost']['total']:.2f}"
        print(L(f"Цена выполненной задачи по тарифам API: медиана {med}, всего {total}",
                f"Cost of a done task at API prices: median {med}, total {total}"))
    if s.get("cycles"):
        print(L("Циклов модели на выполненную задачу (медиана): ", "Model cycles per done task (median): ")
              + ", ".join(f"{c['label']} — {c['median']}" for c in s["cycles"]))
