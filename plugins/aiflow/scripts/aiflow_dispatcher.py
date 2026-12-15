"""Диспетчер очереди: один проход (tick) ведёт каждую задачу по стадиям — запускает и будит сессии,
читает их отчёты, ставит PR в очередь ревью, зовёт человека.
"""
from __future__ import annotations

import datetime as dt
import json
import os
import re
import subprocess
import sys
import time
import traceback
from pathlib import Path

from aiflow_core import (
    apply_allowed_paths, after_merge_rerun,
    AMEND_MARKER, AiflowError, ENTRY, FINISHED, HISTORY_KEEP, HUMAN_CODES, HUMAN_MARKER, IMPLEMENTING, L, LIMIT_HITS_MAX,
    DENIED_RE, LIMIT_LOG_TAIL, LIMIT_RE, MANUAL_PAUSES, MARKERS, PATH_ASK_RE, PAUSE_LIFTS, requested_paths, REVIEW_ACTIONS, STAGE_LABEL, STATION,
    TALK_KINDS, amendment_numbers, approve_plan, blocking_pauses, kept_pause_text, kept_pauses, plan_questions, queue_pauses,
    unplanned_amendments, active_amendments, amend_marker,
    TERMINAL, TaskErrors, WHAT_TO_DO, WORKER_STAGES, after, age_minutes, base_ci_summary, base_fix_mode, ci_checks, ci_summary, context_choice, inbox_dirs, is_direct,
    holds_no_slot, is_human_comment, is_interactive, iso, now, owner_alive, parse_iso, pid_alive, planner_choice, read_json, run, short_reason,
    aiflow_home, step_finder, visited_stations, worker_choice, write_json,
)
import aiflow_serve
from aiflow_store import (CI_INFRA_RERUNS, Store, bump_infra_reruns, exhausted_infra_jobs, forget_infra_reruns,
                          infra_reruns, normalize_task, sync_queue, tell_infra_jobs)
from aiflow_tools import Claude, GH, failed_tests
from aiflow_usage import (collect_coordinator_usage, last_words, limit_error, pending_background, reviewer_usage,
                          transient_api_error,
                          transcript_age_minutes, transcript_usage)
from aiflow_prompts import (
    base_fix_text,
    RESUME_FINISH, STAGE_ROLE, amend_prompt, ask_prompt, ci_fix_prompt, dep_task, direct_prompt, discuss_prompt,
    launch_amendments, mark_delivered, merge_workflows, plan_check_prompt, planner_prompt, resume_prompt,
    review_prompt, review_result_prompt, revise_prompt, session_prompt, split_dep, worker_prompt, explorer_mode,
    guard_mode, test_command, goal_prompt, goal_round_prompt, goal_rounds,
)


def spawn_plan_check_process(store: "Store", t: dict, cwd: str) -> int | None:
    """Запустить `aiflow review-plan --pr N` отдельным процессом. → pid или None."""
    return spawn_review_process(store, t, cwd, command="review-plan")


def spawn_review_process(store: "Store", t: dict, cwd: str, command: str = "review") -> int | None:
    """Запустить `aiflow review --pr N` отдельным процессом в рабочей копии задачи. → pid или None."""
    log = store.runs / t["id"] / "auto-review.log"
    try:
        out = open(log, "ab")
        flags = {"creationflags": 0x08000000 | 0x00000200} if os.name == "nt" else {"start_new_session": True}
        env = dict(os.environ, PYTHONUTF8="1")
        proc = subprocess.Popen([sys.executable, "-X", "utf8", str(ENTRY), command, "--pr", str(t["pr"])],
                                cwd=cwd, stdin=subprocess.DEVNULL, stdout=out, stderr=out, env=env, **flags)
        out.close()
        return proc.pid
    except OSError:
        return None


BASE_RERUN_WAIT = 10  # минут: столько ждём, пока GitHub покажет перезапущенную сборку как идущую
BASE_INFRA_RERUN_WAIT = 15  # минут между перезапусками сборки, упавшей из-за раннера или сети
BASE_CI_MINUTES = 2  # как часто читать CI/CD базовой ветки для заголовка проекта, пока ничего не идёт и watch_integration выключен
GITHUB_STATUS_MINUTES = 2  # как часто читать githubstatus.com, пока стоит пауза github_outage
RUNNERS_CHECK_MINUTES = 3  # как часто читать список раннеров CI, пока они в порядке
RUNNERS_OFFLINE_MINUTES = 5  # столько раннеры должны быть офлайн подряд, чтобы встала пауза runners_offline
API_RETRY_WAIT = 2  # минут после сбоя связи с API, прежде чем будить сессию
API_RETRY_MAX = 5  # подряд по одной сессии; новый отчёт сессии счёт сбрасывает
_BASE_SEEN: dict[tuple[str, str], tuple[float, bool]] = {}


# ---------------------------------------------------------------- dispatcher

def spawn_setup_process(store: "Store", t: dict, cwd: str) -> int | None:
    """Запустить `aiflow setup-worktree` отдельным процессом: он выполнит команды worktree_setup в папке cwd."""
    log = store.runs / t["id"] / "setup.log"
    try:
        log.parent.mkdir(parents=True, exist_ok=True)
        out = open(log, "ab")
        flags = {"creationflags": 0x08000000 | 0x00000200} if os.name == "nt" else {"start_new_session": True}
        proc = subprocess.Popen([sys.executable, "-X", "utf8", str(ENTRY), "setup-worktree", "--id", t["id"], "--dir", cwd],
                                cwd=str(store.root), stdin=subprocess.DEVNULL, stdout=out, stderr=out,
                                env=dict(os.environ, PYTHONUTF8="1"), **flags)
        out.close()
        return proc.pid
    except OSError:
        return None


def spawn_after_merge_process(store: "Store", t: dict) -> int | None:
    """Запустить `aiflow after-merge` отдельным процессом: он выполнит команды after_merge в папке проекта."""
    log = store.runs / t["id"] / "after_merge.log"
    try:
        log.parent.mkdir(parents=True, exist_ok=True)
        out = open(log, "ab")
        flags = {"creationflags": 0x08000000 | 0x00000200} if os.name == "nt" else {"start_new_session": True}
        proc = subprocess.Popen([sys.executable, "-X", "utf8", str(ENTRY), "after-merge", "--id", t["id"],
                                 "--from", str(int((t.get("after_merge") or {}).get("from") or 0))],
                                cwd=str(store.root), stdin=subprocess.DEVNULL, stdout=out, stderr=out,
                                env=dict(os.environ, PYTHONUTF8="1"), **flags)
        out.close()
        return proc.pid
    except OSError:
        return None


def open_tab_process(root: Path, t: dict, sid: str) -> None:
    """Открыть сессию задачи во вкладке терминала, как кнопка панели."""
    import aiflow_ui
    aiflow_ui.open_task_tab(root, t, sid)


def spawn_drop_process(store: "Store", t: dict, path: str) -> int | None:
    """Запустить `aiflow drop-worktree` отдельным процессом: удаление гигабайтов идёт минуты, проход очереди
    его не ждёт. Вывод — в .aiflow/<id>/worktree.log, итог — в .aiflow/<id>/worktree.json."""
    log = store.runs / t["id"] / "worktree.log"
    try:
        log.parent.mkdir(parents=True, exist_ok=True)
        out = open(log, "ab")
        flags = {"creationflags": 0x08000000 | 0x00000200} if os.name == "nt" else {"start_new_session": True}
        proc = subprocess.Popen([sys.executable, "-X", "utf8", str(ENTRY), "drop-worktree", "--id", t["id"], "--dir", path],
                                cwd=str(store.root), stdin=subprocess.DEVNULL, stdout=out, stderr=out,
                                env=dict(os.environ, PYTHONUTF8="1"), **flags)
        out.close()
        return proc.pid
    except OSError:
        return None


class MissingTool:
    """Вместо claude или gh, которых нет на машине: любой вызов — AiflowError с причиной. Проход очереди
    тогда выполняет только команды (пауза, продолжение, повтор, дополнение) и падает с этой причиной."""

    def __init__(self, error: AiflowError):
        self.error = error

    def __getattr__(self, name):
        def fail(*_a, **_kw):
            raise AiflowError(str(self.error))
        return fail


def _tool(cls, root):
    try:
        return cls(root)
    except AiflowError as e:
        return MissingTool(e)


_CRASHED: dict[tuple[str, str], str] = {}  # (проект, задача) → ошибка в коде aiflow, уже записанная в журнал задачи
DROP_TRIES = 3  # столько раз пробуем удалить рабочую копию (файлы бывают заняты процессами), потом сдаёмся


class Dispatcher:
    def __init__(self, store: Store, claude=None, gh=None, spawn_review=None, spawn_plan_check=None, spawn_setup=None,
                 spawn_drop=None, open_tab=None, spawn_after_merge=None):
        """claude, gh и запуск фоновых процессов можно подменить (тесты): по умолчанию — настоящие."""
        self.spawn_review = spawn_review or spawn_review_process
        self.spawn_plan_check = spawn_plan_check or spawn_plan_check_process
        self.spawn_setup = spawn_setup or spawn_setup_process
        self.spawn_drop = spawn_drop or spawn_drop_process
        self.open_tab = open_tab or open_tab_process
        self.spawn_after_merge = spawn_after_merge or spawn_after_merge_process
        self.after_merging = False  # в этом проекте уже идут команды after_merge: по одной задаче за раз
        self.dropping = False  # в этом проекте уже удаляется рабочая копия: по одной за раз
        self.store = store
        self.root = store.root
        self.claude = claude or _tool(Claude, self.root)
        self.gh = gh or _tool(GH, self.root)
        self.events: list[dict] = []
        self.cfg: dict = {}
        self.q: dict = {}
        self.sessions: dict[str, dict] = {}
        self.by_id: dict[str, dict] = {}
        self.tasks: list[dict] = []

    # -- helpers
    # события плана, которые зовут человека одобрять: у задачи цели план одобряет очередь, и ночью они только будили бы
    PLAN_CALLS = {"plan_ready", "plan_updated", "plan_questions", "approve_hold", "plan_wait"}

    def auto_approves(self, t: dict) -> bool:
        """План этой задачи одобряет очередь: задача цели при goal_auto_approve."""
        return bool(t.get("goal")) and bool(self.cfg.get("goal_auto_approve", True))

    def emit(self, t: dict | None, kind: str, text: str, key: str | None = None) -> None:
        if t is not None and kind in self.PLAN_CALLS and self.auto_approves(t):
            kind = "goal_plan"  # в ленте событий есть, системного уведомления нет
        if t is not None and key:
            sent = t.setdefault("notified", [])
            if key in sent:
                return
            sent.append(key)
            del sent[:-100]
        ev = self.store.event(kind, t["id"] if t else None, text)
        self.events.append(ev)

    def set_state(self, t: dict, state: str, note: str = "", code: str = "") -> None:
        """code — код причины перехода (ключ HUMAN_CODES): по нему считает статистика, note — текст для человека."""
        if t.get("state") != state:
            t.setdefault("history", []).append({"at": iso(), "from": t.get("state"), "to": state, "note": note,
                                                **({"code": code} if code else {})})
            seen = visited_stations(t) | {STATION[s] for s in (t.get("state"), state) if s in STATION and s != "done"}
            t["stations"] = sorted(seen)
            del t["history"][:-HISTORY_KEEP]
            t["state"] = state
            t["state_at"] = iso()

    def cur(self, t: dict, role: str) -> dict | None:
        lst = (t.get("sessions") or {}).get(role) or []
        return lst[-1] if lst else None

    def sess(self, entry: dict | None) -> dict | None:
        return self.sessions.get(entry["id"]) if entry and entry.get("id") else None

    def sstate(self, entry: dict | None) -> str | None:
        s = self.sess(entry)
        return s.get("state") if s else None

    def new_report(self, t: dict, role: str) -> dict | None:
        rep = self.store.report(t["id"])
        if not rep or rep.get("role") != role or rep.get("rid") == t.get("report_seen"):
            return None
        t["report_prev"] = t.get("report_seen")
        t["report_seen"] = rep.get("rid")
        # сессия продвинулась — счётчики автовозобновлений, напоминаний и пауз по лимиту заново
        (t.get("auto_resumed") or {}).pop(role, None)
        (t.get("nudged") or {}).pop(role, None)
        t.pop("limit_hits", None)
        t.pop("api_retries", None)
        if role == "planner" and rep.get("status") == "plan_ready":
            t["plan_at"] = rep.get("at") or iso()  # до этого момента планировщик видел дополнения (unplanned_amendments)
        return rep

    def early_pr(self, t: dict, rep: dict) -> None:
        """Задача без плана открывает черновой PR в начале работы: запомнить его, чтобы он был виден
        в панели сразу. Чужой или закрытый номер не берём — итоговый отчёт всё равно проверит verify_pr."""
        n = rep.get("pr")
        if not n or t.get("pr"):
            return
        try:
            pr = self.gh.pr(int(n), "state,headRefName")
        except AiflowError:
            return
        if pr.get("state") == "OPEN" and pr.get("headRefName") == f"ai/{t['id']}":
            t["pr"] = int(n)

    def verify_pr(self, t: dict, role: str, rep: dict, *, plan: bool) -> bool:
        """Отчёт называет PR — проверить, что это PR этой задачи, а не опечатка или чужой номер.
        Неверный отчёт возвращается сессии (до двух раз), потом — человеку."""
        n = int(rep["pr"])
        try:
            pr = self.gh.pr(n, "state,headRefName,isDraft,body")
        except AiflowError:
            t["report_seen"] = t.get("report_prev")  # GitHub не ответил: разберём отчёт в следующий проход
            raise
        want = f"ai/{t['id']}"
        problem = fix = ""  # problem — человеку (панель, событие), fix — сессии
        if pr.get("state") != "OPEN":
            problem = L(f"PR #{n} не открыт ({pr.get('state')})", f"PR #{n} is not open ({pr.get('state')})")
            fix = f"PR #{n} is not open ({pr.get('state')})"
        elif pr.get("headRefName") != want:
            problem = L(f"PR #{n} открыт из ветки {pr.get('headRefName')}, а ветка задачи — {want}",
                        f"PR #{n} is from the branch {pr.get('headRefName')}, but the task branch is {want}")
            fix = f"PR #{n} is from the branch {pr.get('headRefName')}, but the task branch is {want}"
        elif plan and "<!-- ai-plan" not in (pr.get("body") or ""):
            problem = L(f"в описании PR #{n} нет плана по шаблону (маркер <!-- ai-plan v1 -->)",
                        f"the description of PR #{n} has no plan by the template (marker <!-- ai-plan v1 -->)")
            fix = f"the description of PR #{n} has no plan by the template (marker <!-- ai-plan v1 -->)"
        elif not plan and pr.get("isDraft"):
            problem = L(f"PR #{n} ещё draft", f"PR #{n} is still a draft")
            fix = f"PR #{n} is still a draft: run gh pr ready {n}"
        if not problem:
            (t.get("bounced") or {}).pop(role, None)
            return True
        counts = t.setdefault("bounced", {})
        counts[role] = counts.get(role, 0) + 1
        self.store.log(t["id"], {"report_rejected": problem})
        text = (f"The report {rep.get('status')} for task {t['id']} was rejected: {fix}. Correct this and report "
                f"again with aiflow report {t['id']} --role {role} and the correct PR number.")
        if counts[role] > 2 or not self.wake(t, role, text, why="report"):
            self.to_human(t, L(f"отчёт {role} не принят: {problem}", f"the {role} report was rejected: {problem}"),
                          "report")
            return False
        self.touch(t, role)
        self.emit(t, "report_rejected", L(f"{t['id']}: отчёт {role} не принят — {problem}",
                                          f"{t['id']}: the {role} report was rejected — {problem}"),
                  key=f"rejected:{rep.get('rid')}")
        return False

    def touch(self, t: dict, role: str) -> None:
        """Сессию только что разбудили: её снимок в claude agents устарел, отсчёты — заново."""
        e = self.cur(t, role)
        if e:
            e["resumed_at"] = iso()
        t["state_at"] = iso()

    def fresh(self, e: dict | None) -> bool:
        return bool(e and e.get("resumed_at") and age_minutes(e["resumed_at"]) < 2)

    def nudge(self, t: dict, role: str, state: str, reason: str) -> None:
        """Сессия закончила ход без отчёта: один раз напомнить ей, и только потом звать человека."""
        e = self.cur(t, role)
        if self.fresh(e) or self.stopped_by_limit(t, role, e):
            return
        counts = t.setdefault("nudged", {})
        if counts.get(role, 0) < 1:
            text = (f"You ended your turn on task {t['id']} without a final report, so the queue does not know the "
                    "result. If the work is not complete, complete it. If you need a reply or a decision from a human, "
                    f"run aiflow report {t['id']} --role {role} --status blocked --summary \"<what you need>\". "
                    + RESUME_FINISH.get(state, "Report by your instructions.").format(id=t["id"], pr=t.get("pr")))
            if self.wake(t, role, text, why="nudge"):
                counts[role] = counts.get(role, 0) + 1
                self.touch(t, role)
                self.emit(t, "nudged", L(f"{t['id']}: {role} закончил ход без отчёта — напомнили",
                                         f"{t['id']}: {role} ended its turn without a report — reminded it"),
                          key=f"nudge:{role}:{iso()}")
                return
        self.to_human(t, reason, "silent")

    def forget_answered_wait(self, t: dict) -> None:
        """Записанный вопрос сессии (waits) снимается, когда она снова работает: ей ответили. Иначе, закончив
        потом ход, она снова показала бы в панели старый вопрос."""
        w = t.get("waits")
        if w and (self.sessions.get(w.get("sid")) or {}).get("state") == "working":
            t.pop("waits", None)

    def blocked(self, t: dict, role: str, e: dict) -> None:
        """Сессия ждёт ответа: сказать человеку всегда; заодно проверить, не лимит ли это."""
        if self.stopped_by_limit(t, role, e):
            return  # ход кончился ошибкой лимита: это не вопрос к человеку, сессию возобновит очередь
        asked_for = (self.sess(e) or {}).get("waitingFor")
        w = asked_for or L("ответ", "a reply")
        who = L("планировщик", "the planner") if role == "planner" else role
        # чего именно она ждёт — в её последнем сообщении: без него в панели только «сессия ждёт ответа»
        said = last_words(e.get("session_id") or (self.sess(e) or {}).get("sessionId"))
        t["waits"] = {"sid": e["id"], "text": said}
        self.note_path_ask(t, said)
        self.emit(t, "needs_input", L(f"{t['id']}: {who} ждёт вас в своей сессии ({w})",
                                      f"{t['id']}: {who} needs you in its session ({w})")
                  + (f": {short_reason(said, 200)}" if said else ""), key=f"blocked:{e['id']}:{asked_for or 'ответ'}")
        self.check_limit(e, t)

    def try_resume(self, t: dict, role: str, state: str, why: str, auto: bool) -> bool:
        """Возобновить ту же сессию роли. auto — монитор сам, не больше auto_resume раз подряд."""
        e = self.cur(t, role)
        if not e:
            return False
        counts = t.setdefault("auto_resumed", {})
        if auto:
            if counts.get(role, 0) >= int(self.cfg.get("auto_resume", 0) or 0):
                return False
            counts[role] = counts.get(role, 0) + 1
        if not self.wake(t, role, resume_prompt(t, state, why, self.cfg['base_branch']), why="resume"):
            return False
        e = self.cur(t, role)
        e["resumed_at"] = iso()
        verb = L("возобновлена автоматически", "resumed automatically") if auto else L("возобновлена", "resumed")
        self.emit(t, "resumed", L(f"{t['id']}: сессия {role} {verb} ({why})", f"{t['id']}: the {role} session {verb} ({why})"),
                  key=f"resumed:{role}:{iso()}")
        return True

    def lost(self, t: dict, role: str, state: str, why: str, reason: str) -> None:
        """Сессия остановилась или пропала: сначала автовозобновление, иначе — к человеку."""
        e = self.cur(t, role)
        if self.fresh(e):
            return  # только что возобновили: claude agents ещё может показывать старое состояние
        if self.stopped_by_limit(t, role, e):
            return
        if not self.try_resume(t, role, state, why, auto=True):
            self.to_human(t, reason, "session")

    def release_lock(self, t: dict) -> None:
        self.q["review_locks"] = [i for i in self.q.get("review_locks") or [] if i != t["id"]]

    def pause(self, reason: str, minutes: float | None, text: str, note: str = "") -> None:
        """Добавить причину паузы. Причины независимы: одна не затирает другую."""
        pauses = self.q.setdefault("pauses", {})
        if reason in pauses:
            return
        until = iso(now() + dt.timedelta(minutes=minutes)) if minutes else None
        pauses[reason] = {"at": iso(), "until": until, "note": note}
        sync_queue(self.q)
        self.emit(None, "paused", text)

    def unpause(self, reasons, text: str) -> None:
        """Снять причины паузы. Очередь продолжает, когда не осталось причин, которые держат её целиком."""
        pauses = self.q.setdefault("pauses", {})
        gone = [r for r in ([reasons] if isinstance(reasons, str) else reasons) if pauses.pop(r, None) is not None]
        if not gone:
            return
        sync_queue(self.q)
        if queue_pauses(pauses):
            self.emit(None, "pause_kept", L(f"{text}; очередь всё ещё на паузе: {', '.join(queue_pauses(pauses))}",
                                            f"{text}; the queue is still paused: {', '.join(queue_pauses(pauses))}"))
        else:
            self.emit(None, "unpaused", text + (L("; ревью и мерж ждут: базовая ветка красная",
                                                  "; review and merge wait: the base branch is red") if pauses else ""))

    def check_limit(self, entry: dict | None, t: dict | None = None) -> bool:
        """Сессия упёрлась в лимит использования? Тогда пауза очереди. Признак — текст в конце лога,
        поэтому одна и та же сессия без продвижения ставит паузу не больше LIMIT_HITS_MAX раз подряд:
        дальше это, скорее всего, слова из самой задачи, и сессию разбирают как обычно."""
        if not entry:
            return False
        text = self.claude.logs(entry["id"])[-LIMIT_LOG_TAIL:]
        s = self.sess(entry) or {}
        if not (LIMIT_RE.search(text) or LIMIT_RE.search(json.dumps(s, ensure_ascii=False))):
            return False
        if "rate_limit" in (self.q.get("pauses") or {}):
            return True
        if t is not None:
            if self.stopped_by_limit(t, self.role_of(t, entry), entry):
                return True
            hits = t.get("limit_hits") or {}
            n = hits.get("n", 0) + 1 if hits.get("sid") == entry["id"] else 1
            if n > LIMIT_HITS_MAX:
                return False
            t["limit_hits"] = {"sid": entry["id"], "n": n}
            t["limit_stopped"] = {"sid": entry["id"], "role": self.role_of(t, entry), "at": iso()}
        self.limit_pause(None)
        return True

    @staticmethod
    def role_of(t: dict, entry: dict) -> str:
        return next((role for role, lst in (t.get("sessions") or {}).items() if any(e.get("id") == entry.get("id")
                                                                                 for e in lst)), "worker")

    def stopped_by_limit(self, t: dict, role: str, e: dict | None) -> bool:
        """Ход сессии кончился ошибкой лимита использования (журнал сессии). Тогда это не «ход без отчёта», не
        вопрос и не пропажа: очередь ставит паузу до сброса лимита и запоминает сессию, а после сброса будит её
        сама (resume_after_limit). Так было бы без этого: Claude Code пишет «You've hit your session limit ·
        resets 1:50pm», шаблон aiflow этих слов не узнавал, и каждая остановленная сессия получала напоминание
        об отчёте (тоже в лимит), а потом уходила к человеку — после сброса никто не продолжал."""
        if not e:
            return False
        hit = limit_error(e.get("session_id") or (self.sess(e) or {}).get("sessionId"))
        if not hit:
            return self.stopped_by_api_error(t, role, e)
        if (t.get("limit_stopped") or {}).get("sid") != e["id"]:
            t["limit_stopped"] = {"sid": e["id"], "role": role, "at": hit["at"]}
            self.store.log(t["id"], {"limit": hit["text"][:200], "role": role})
        reset = hit.get("reset")
        if reset is None or reset > now():
            self.limit_pause(reset)
        return True

    def stopped_by_api_error(self, t: dict, role: str, e: dict) -> bool:
        """Ход кончился сбоем связи с API («No response from API», 5xx, перегрузка). Это не вопрос к человеку:
        через API_RETRY_WAIT минут очередь сама будит сессию — когда связь вернётся, она продолжит. Так было: пропал
        интернет, сессия закончила ход такой ошибкой, и задача встала с «планировщик ждёт вас». Подряд — не больше
        API_RETRY_MAX раз; потом — к человеку как обычно."""
        hit = transient_api_error(e.get("session_id") or (self.sess(e) or {}).get("sessionId"))
        if not hit:
            return False
        tries = t.setdefault("api_retries", {})
        mine = tries.get(e["id"]) or {}
        if mine.get("error_at") == hit["at"]:
            return True  # эту ошибку уже обработали: сессию разбудили, ждём её нового хода
        if int(mine.get("n") or 0) >= API_RETRY_MAX:
            return False
        if age_minutes(hit["at"]) < API_RETRY_WAIT:
            return True  # подождать: связь могла ещё не вернуться
        tries[e["id"]] = {"n": int(mine.get("n") or 0) + 1, "error_at": hit["at"]}
        self.store.log(t["id"], {"api_error": hit["text"][:200], "role": role})
        state = t.get("state", "in_progress")
        if self.try_resume(t, role, state, L("сбой связи с API: " + short_reason(hit["text"], 120),
                                             "API connection failure: " + short_reason(hit["text"], 120)), auto=False):
            self.touch(t, role)
            return True
        return False

    def limit_pause(self, reset: dt.datetime | None) -> None:
        """Пауза очереди до сброса лимита (и пара минут сверху); время сброса неизвестно — rate_limit_pause_minutes.
        Новая остановка с более поздним сбросом продлевает паузу."""
        if reset is not None:
            until = reset + dt.timedelta(minutes=2)
            local = until.astimezone().strftime("%H:%M")
            text = L(f"лимит использования: очередь на паузе до {local}, потом остановленные сессии продолжат",
                     f"usage limit: queue paused until {local}, then the stopped sessions continue")
        else:
            mins = float(self.cfg.get("rate_limit_pause_minutes") or 30)
            until = now() + dt.timedelta(minutes=mins)
            text = L(f"лимит использования: очередь на паузе на {mins:g} мин, потом остановленные сессии продолжат",
                     f"usage limit: queue paused for {mins:g} min, then the stopped sessions continue")
        pauses = self.q.setdefault("pauses", {})
        cur = pauses.get("rate_limit")
        if cur is None:
            self.pause("rate_limit", None, text)
            pauses["rate_limit"]["until"] = iso(until)
        elif cur.get("until") and (parse_iso(cur["until"]) or now()) < until:
            cur["until"] = iso(until)  # другой проект или сессия узнали более поздний сброс

    def resume_after_limit(self, tasks: list[dict]) -> None:
        """Пауза по лимиту снята (время прошло или «Продолжить очередь»): разбудить все сессии, которые на нём
        остановились. Без этого после сброса никто их не продолжал: пауза снималась, а сессии так и стояли."""
        if "rate_limit" in (self.q.get("pauses") or {}):
            return
        for t in tasks:
            ls = t.get("limit_stopped")
            if not ls or t.get("hold"):
                continue  # задача на паузе: её сессию разбудят после «Продолжить»
            t.pop("limit_stopped", None)
            e = self.cur(t, ls.get("role") or "worker")
            if t.get("state") in TERMINAL or not e or e.get("id") != ls.get("sid") or self.sstate(e) == "working":
                self.store.save_task(t)  # задача ушла дальше или сессию уже разбудили
                continue
            # limit_hits не сбрасываем: если «лимит» узнан по словам в выводе, а это слова самой задачи, сессия
            # снова остановится с ними — и после LIMIT_HITS_MAX раз это уже не лимит (сброс — только новый отчёт)
            state = t.get("state", "in_progress")
            if self.try_resume(t, ls.get("role") or "worker", state,
                               L("лимит использования восстановился", "the usage limit was reset"), auto=False):
                self.touch(t, ls.get("role") or "worker")
            else:
                self.to_human(t, L("после сброса лимита использования сессию не удалось возобновить",
                                   "the usage limit was reset, but the session could not be resumed"), "session")
            self.store.save_task(t)

    def to_human(self, t: dict, reason: str, action: str = "") -> None:
        """Задача ждёт человека. reason — что случилось, action — ключ WHAT_TO_DO: что от него нужно."""
        self.release_lock(t)
        full, reason = str(reason or ""), short_reason(reason) or L("нужен человек", "needs you")
        if DENIED_RE.search(full):
            action = "denied"  # Claude Code запретил действие: кнопка путей тут не поможет, даже если слово «protected» есть
        elif "защищ" in full.lower() or "protected" in full.lower():
            action = "paths"
            asked = requested_paths(full)
            if asked:  # панель подставит их в «Разрешить пути…»
                t["path_request"] = sorted(set((t.get("path_request") or []) + asked))
        t["human_reason"] = reason
        t["human_action"] = WHAT_TO_DO.get(action, "")
        role = STAGE_ROLE.get(t.get("state", ""))
        # Запоминаем, в каком состоянии была сессия: если человек ответит ей сам и она
        # снова заработает, задача вернётся в свою стадию (см. adv_needs_human).
        t["human_watch"] = {"role": role, "seen": self.sstate(self.cur(t, role)) if role else None,
                            "report": t.get("report_seen")}
        self.set_state(t, "needs_human", reason, code=action if action in HUMAN_CODES else "other")
        if t.get("pr"):
            try:  # метка — подсказка в GitHub; задача уже «нужен человек», и в панели это видно и без неё
                self.gh.add_label(t["pr"], self.cfg["labels"]["needs_human"])
            except AiflowError as e:
                self.store.log(t["id"], {"label_failed": str(e)[:300]})
        todo = L(f" Что сделать: {t['human_action']}", f" What to do: {t['human_action']}") if t["human_action"] else ""
        self.emit(t, "needs_human", L(f"{t['id']}: нужен человек — {reason}.{todo}", f"{t['id']}: needs you — {reason}.{todo}"),
                  key=f"human:{iso()[:16]}:{reason[:40]}")

    # -- launching
    def launch(self, t: dict, role: str, prompt: str, model=None, effort=None, agent: str | None = None) -> bool:
        """agent — агент плагина вместо одноимённого роли: интерактивная сессия — роль worker, агент session."""
        red = (self.q.get("pauses") or {}).get("integration_red")
        if red and role == "worker" and not t.get("base_fix"):
            # иначе исполнитель, увидев упавшие тесты базовой ветки, чинит их у себя: вторая починка того же
            prompt += (f"\nThe CI of the base branch {self.cfg['base_branch']} is red now"
                       + (f" ({red['note']})" if str(red.get("note") or "").startswith("http") else "")
                       + ". Its repair is a separate task or the user's decision: do not correct that failure in "
                         "your PR. Tests that fail on the base branch for the same cause are not your regression.")
        name = f"{role}: {t['id']}"
        t["launching"] = {"role": role, "name": name, "at": iso()}
        self.store.save_task(t)
        sid, out = self.claude.launch(f"aiflow:{agent or role}", name, prompt, model=model, effort=effort, worktree=t["id"],
                                      mode=self.cfg.get("permission_mode"),
                                      window=context_choice(self.cfg, t, role))
        if not sid:
            low = out.lower()
            if "not trusted" in low:
                self.pause("trust", None, L("папка репозитория не помечена как доверенная: "
                                            "откройте в ней claude интерактивно и примите доверие, затем aiflow resume",
                                            "the repository folder is not trusted: open claude in it interactively "
                                            "and accept the trust prompt, then run aiflow resume"))
            t.pop("launching", None)
            self.store.log(t["id"], {"launch_failed": out[-800:]})
            self.emit(t, "error", L(f"{t['id']}: не удалось запустить {role}: {out[-200:]}",
                                    f"{t['id']}: could not start the {role}: {out[-200:]}"),
                      key=f"launchfail:{role}:{out[-60:]}")
            return False
        first = not any((t.get("sessions") or {}).values())
        self.adopt(t, role, sid, name, model, effort)
        if first and [c for c in self.cfg.get("worktree_setup") or [] if str(c).strip()]:
            # Только у новой задачи: в копии идущей задачи исполнитель может как раз собирать проект, и
            # переустановка зависимостей под ним сломала бы сборку.
            t["setup"] = {"wanted": iso()}
            self.setup_worktree(t)  # сразу: пока сессия читает задание, пакеты успевают восстановиться
        return True

    def setup_worktree(self, t: dict) -> None:
        """Подготовить рабочую копию задачи командами worktree_setup — один раз, в фоне. Копию создаёт сам
        Claude Code при запуске первой сессии; если папки ещё нет, попробуем в следующий проход. Итог пишет
        `aiflow setup-worktree` в .aiflow/<id>/setup.json; о сбое говорим один раз: задача при этом идёт дальше,
        просто без подготовленной копии."""
        setup = t.get("setup")
        if not setup or setup.get("status"):
            return
        if "at" not in setup:  # подготовка нужна (launch), но ещё не запущена: ждём папку рабочей копии
            wt = self.root / ".claude" / "worktrees" / t["id"]
            if not wt.is_dir():
                if age_minutes(setup.get("wanted")) > 10:
                    t.pop("setup", None)  # копии так и нет: сессия работает не в .claude/worktrees
                return
            pid = self.spawn_setup(self.store, t, str(wt))
            setup.update(pid=pid, at=iso(), dir=str(wt))
            if not pid:
                setup["status"] = "failed"
                self.emit(t, "error", L(f"{t['id']}: подготовка рабочей копии не запустилась",
                                        f"{t['id']}: the worktree setup did not start"), key="setup")
            return
        res = read_json(self.store.runs / t["id"] / "setup.json", {}) or {}
        if res.get("status") and not after(setup.get("at"), res.get("at")):
            setup.update(status=res["status"], done_at=res.get("at"))
            if res["status"] != "done":
                self.emit(t, "error", L(f"{t['id']}: подготовка рабочей копии не удалась на команде "
                                        f"«{res.get('command') or '?'}» (код {res.get('code')}). Задача идёт дальше; журнал — "
                                        f".aiflow/{t['id']}/setup.log",
                                        f"{t['id']}: the worktree setup failed on the command "
                                        f"`{res.get('command') or '?'}` (exit code {res.get('code')}). The task goes on; "
                                        f"log: .aiflow/{t['id']}/setup.log"), key="setup")
        elif not owner_alive(setup) and age_minutes(setup.get("at")) > 1:
            setup["status"] = "lost"  # процесс исчез без итога (выключение машины): второй раз не запускаем

    def drop_files(self, t: dict) -> bool:
        """Удалить файлы, приложенные к задаче (.aiflow/<id>/files), через files_keep_days после её конца.
        Приложить файлы к законченной задаче нельзя: после удаления (или если их не было) проверять больше нечего.
        → изменилась ли задача."""
        if t.get("state") not in TERMINAL or t.get("files_dropped"):
            return False
        days = float(self.cfg.get("files_keep_days") or 0)
        folder = self.store.runs / t["id"] / "files"
        if not folder.is_dir():
            t["files_dropped"] = True
            return True
        if days <= 0 or age_minutes(t.get("state_at")) <= days * 24 * 60:
            return False
        import shutil
        shutil.rmtree(folder, ignore_errors=True)
        if folder.exists():
            return False  # файл занят: попробуем в следующий проход
        t["files_dropped"] = True
        self.store.log(t["id"], {"files_dropped": iso()})
        return True

    def after_merge_output(self, t: dict, am: dict, command=None) -> str:
        """Путь к файлу вывода упавшей команды after_merge (в тексте события): строка с этой командой, иначе первая
        упавшая; без списка скриптов — общий журнал."""
        rows = [(k, s) for k, s in enumerate(am.get("scripts") or []) if isinstance(s, dict) and s.get("status") == "fail"]
        i = next((k for k, s in rows if command and s.get("cmd") == command), rows[0][0] if rows else None)
        try:
            base = self.store.runs.relative_to(self.store.root).as_posix()
        except ValueError:
            base = ".aiflow"
        return f"{base}/{t['id']}/after_merge/{i}.log" if i is not None else f"{base}/{t['id']}/after_merge.log"

    def run_after_merge(self, t: dict) -> bool:
        """Команды after_merge для смерженной задачи — в фоне, по одной задаче за раз: две выкатки подряд не должны
        идти одновременно. Итог пишет `aiflow after-merge` в .aiflow/<id>/after_merge.json; о сбое говорим один раз.
        → изменилась ли задача."""
        am = t.get("after_merge")
        if not am or am.get("status"):
            return False
        key = f"after_merge:{am.get('wanted') or ''}"  # у каждого запуска (первого, повторного) свой ключ: о сбое — один раз
        if "at" not in am:
            if self.after_merging:
                return False
            pid = self.spawn_after_merge(self.store, t)
            am.update(pid=pid, at=iso())
            self.after_merging = True
            if not pid:
                am["status"] = "failed"
                self.after_merging = False
                self.emit(t, "after_merge_failed", L(f"{t['id']}: команды после мержа не запустились",
                                                     f"{t['id']}: the after-merge commands did not start"),
                          key=key)
            return True
        res = read_json(self.store.runs / t["id"] / "after_merge.json", {}) or {}
        mine = bool(res.get("at")) and not after(am.get("at"), res.get("at"))
        if mine and not res.get("status") and res.get("scripts") and res["scripts"] != am.get("scripts"):
            am["scripts"] = res["scripts"]  # промежуточный итог: скрипты идут по одному
            return True
        if res.get("status") and mine:
            if res.get("scripts"):
                am["scripts"] = res["scripts"]
            am.update(status=res["status"], done_at=res.get("at"))
            self.after_merging = False
            if res["status"] != "done":
                out = self.after_merge_output(t, am, res.get("command"))
                self.emit(t, "after_merge_failed", L(f"{t['id']}: команда после мержа «{res.get('command') or '?'}» не удалась "
                                        f"(код {res.get('code')}); вывод — {out}, кнопка «Вывод» в панели",
                                        f"{t['id']}: the after-merge command `{res.get('command') or '?'}` failed "
                                        f"(exit code {res.get('code')}); output: {out}, the \"Output\" button in the panel"),
                          key=key)
            return True
        if not owner_alive(am) and age_minutes(am.get("at")) > 1:
            am["status"] = "lost"  # процесс исчез без итога (выключение машины): второй раз не запускаем
            for s in am.get("scripts") or []:
                if s.get("status") == "run":
                    s["status"] = "fail"
            self.after_merging = False
            self.emit(t, "after_merge_failed", L(f"{t['id']}: команды после мержа прервались без итога; журнал — "
                                                 f".aiflow/{t['id']}/after_merge.log",
                                                 f"{t['id']}: the after-merge commands stopped without a result; "
                                                 f"log: .aiflow/{t['id']}/after_merge.log"), key=key)
            return True
        return False

    def drop_worktree(self, t: dict) -> bool:
        """Удалить рабочую копию законченной задачи (.claude/worktrees/<id>). Так было: 76 смерженных задач
        держали 95 ГБ — сборка и node_modules в каждой копии, а убиралась копия только вместе с сессиями через
        две недели, и не всегда (у снятой задачи — никогда). Теперь — через worktree_keep_hours после конца, когда
        ни одна сессия задачи не работает и ревью не идёт; фоновым процессом, по одной копии за раз в проекте.
        Ветка ai/<id> остаётся, незакоммиченное уходит в git stash. → изменилась ли задача."""
        job = t.get("worktree_drop")
        if job and job.get("at"):
            res = read_json(self.store.runs / t["id"] / "worktree.json", {}) or {}
            if res.get("status") in ("done", "failed") and not after(job.get("at"), res.get("at")):
                if res["status"] == "done":
                    t.pop("worktree_drop", None)
                    t["worktree_dropped"] = iso()
                    self.store.log(t["id"], {"worktree_dropped": res})
                    self.dropping = False  # следующая копия может начать удаляться в этот же проход
                    return True
                return self.drop_failed(t, res.get("error") or L("ошибка без текста", "error with no message"))
            if not owner_alive(job) and age_minutes(job.get("at")) > 2:
                return self.drop_failed(t, L("процесс удаления пропал без итога",
                                             "the removal process disappeared without a result"))
            self.dropping = True
            return False
        wt = self.root / ".claude" / "worktrees" / t["id"]
        if not wt.is_dir():
            t.pop("worktree_drop", None)
            t["worktree_dropped"] = iso()  # копии нет (задача шла без неё или её убрали руками)
            return True
        hours = self.cfg.get("worktree_keep_hours", 1)
        hours = 1.0 if hours is None else float(hours)
        if hours < 0 or self.dropping or age_minutes(t.get("state_at")) < hours * 60:
            return False
        if job and job.get("next_at") and not after(iso(), job["next_at"]):
            return False  # прошлая попытка не удалась: ждём, пока процессы отпустят файлы
        if any(self.sstate(e) == "working" for lst in (t.get("sessions") or {}).values() for e in lst):
            return False  # сессия ещё работает в копии: она в ней, и её файлы открыты
        holders = self.worktree_holders(t, wt)
        if any(s.get("state") == "working" for s in holders):
            return False  # в копии работает чужая сессия (форк, открытый человеком): ждём её
        if self.review_running(t) or owner_alive(t.get("auto_review") or {}):
            return False
        if holders:
            # Простаивающая сессия жива и держит копию своей текущей папкой: удаление падало с «файл занят»
            # (так было: планировщики смерженных задач и форк одного из них держали две копии сутки).
            # Остановка не стирает разговор — его открывают из панели (claude --resume); удаляем в следующий
            # проход, когда процессы уже вышли
            for s in holders:
                self.claude.stop(s["id"])
            return False
        pid = self.spawn_drop(self.store, t, str(wt))
        if not pid:
            return self.drop_failed(t, L("процесс удаления не запустился", "the removal process did not start"))
        t["worktree_drop"] = {**(job or {}), "pid": pid, "at": iso()}
        t["worktree_drop"].pop("next_at", None)
        self.dropping = True
        return True

    def check_serves(self, t: dict) -> None:
        """Долгие процессы задачи (aiflow serve): упавший — перезапустить, у законченной задачи — погасить.
        Гасим до удаления рабочей копии: сервер держит её файлы."""
        try:
            for kind, text in aiflow_serve.check(self.store, t["id"], t.get("state") in TERMINAL):
                self.emit(t, kind, text)
        except (AiflowError, OSError) as e:
            self.store.log(t["id"], {"serve_error": str(e)})

    def worktree_holders(self, t: dict, wt: Path) -> list[dict]:
        """Живые процессы сессий, которые сидят в рабочей копии: сессии задачи (claude --worktree запускает их
        из корня, а работают они в копии) и любые сессии с папкой внутри копии — форк, открытый человеком."""
        own = {e["id"] for lst in (t.get("sessions") or {}).values() for e in lst}
        base = os.path.normcase(os.path.normpath(str(wt)))
        out = []
        for sid, s in self.sessions.items():
            if not s.get("pid"):
                continue  # процесса нет — папку он не держит
            cwd = os.path.normcase(os.path.normpath(str(s.get("cwd") or ""))) if s.get("cwd") else ""
            if sid in own or (cwd and (cwd == base or cwd.startswith(base + os.sep))):
                out.append(s)
        return out

    def drop_failed(self, t: dict, why: str) -> bool:
        job = t.get("worktree_drop") or {}
        tries = int(job.get("tries") or 0) + 1
        if tries >= DROP_TRIES:
            t.pop("worktree_drop", None)
            t["worktree_dropped"] = "kept"  # больше не пробуем: копия остаётся, о ней сказано
            self.emit(t, "error", L(f"{t['id']}: рабочую копию .claude/worktrees/{t['id']} удалить не удалось "
                                    f"({short_reason(why, 160)}). Удалите её сами, когда закроете программы, которые держат её "
                                    f"файлы: git worktree remove --force .claude/worktrees/{t['id']}",
                                    f"{t['id']}: could not remove the worktree .claude/worktrees/{t['id']} "
                                    f"({short_reason(why, 160)}). Remove it yourself after you close the programs that "
                                    f"hold its files: git worktree remove --force .claude/worktrees/{t['id']}"),
                      key="worktree_drop")
        else:
            t["worktree_drop"] = {"tries": tries, "next_at": iso(now() + dt.timedelta(minutes=30 * tries)),
                                  "error": why}
        self.store.log(t["id"], {"worktree_drop_failed": why, "tries": tries})
        return True

    def adopt(self, t: dict, role: str, sid: str, name: str, model=None, effort=None) -> None:
        entry = {"id": sid, "name": name, "started_at": iso(), "session_id": None}
        if model:
            entry["model"] = model
        if effort:
            entry["effort"] = effort
        t.setdefault("sessions", {}).setdefault(role, []).append(entry)
        t.pop("launching", None)
        self.store.log(t["id"], {"launched": entry, "role": role})

    def retire_forks(self, t: dict) -> None:
        """Остановить прежние сессии роли, которые ещё живут и простаивают. wake продолжает разговор через
        claude --resume --bg, а это новая сессия с тем же именем; прежняя оставалась живым процессом. Так было:
        у интерактивной задачи после каждой аннотации agentation прибавлялась сессия «worker: <id>», семь штук,
        и человек писал не в ту. claude stop разговор не удаляет."""
        for role, lst in (t.get("sessions") or {}).items():
            for e in lst[:-1]:
                s = self.sess(e)
                if s and s.get("pid") and s.get("state") in ("blocked", "done") and self.claude.stop(e["id"]):
                    s["state"] = "stopped"
                    s.pop("pid", None)
                    self.store.log(t["id"], {"retired": e["id"], "role": role})

    def wake(self, t: dict, role: str, prompt: str, why: str | None = None) -> bool:
        """Продолжить разговор сессии роли новым ходом. why — зачем будим (WAKE_REASONS): попадает в запись новой
        сессии, и в списке сессий панели видно, какая из них правила по ревью, какая чинила CI."""
        entry = self.cur(t, role)
        sid_full = entry.get("session_id") if entry else None
        if entry and not sid_full:
            sid_full = (self.sess(entry) or {}).get("sessionId")
        if not sid_full:
            return False
        cwd = entry.get("cwd") or (self.sess(entry) or {}).get("cwd") if entry else None
        # Сессия открыта во вкладке терминала (claude attach). Живую сессию --resume не продолжает, а копирует,
        # прежнюю retire_forks останавливает — и вкладка закрывалась. Так было: аннотация agentation закрыла
        # вкладку, в которой человек вёл интерактивную задачу; а у обычной задачи человек отвечал планировщику
        # на вопросы, приложил файл — вкладка закрылась, и он открыл заново уже остановленную сессию. Поэтому
        # открываем вкладку новой сессии у любой задачи, но только если прежняя вкладка была открыта, и не
        # выводим терминал вперёд (open_task_tab): так было — он сам выскакивал при каждом пробуждении.
        watched = bool(entry) and self.claude.attached(entry["id"])
        model, effort = self.session_model(t, role, entry)
        new_id, out = self.claude.resume(sid_full, prompt, mode=self.cfg.get("permission_mode"), cwd=cwd,
                                         model=model, effort=effort,
                                         window=context_choice(self.cfg, t, role),
                                         name=entry.get("name") or f"{role}: {t['id']}")
        if new_id and new_id != entry["id"]:
            self.adopt(t, role, new_id, entry.get("name", f"{role}: {t['id']}"), model, effort)
            if cwd:
                self.cur(t, role)["cwd"] = cwd
            if why:
                self.cur(t, role)["why"] = why
            # новая сессия — копия разговора прежней: по этой записи панель открывает её вместо остановленной
            self.cur(t, role)["continues"] = entry["id"]
            self.retire_forks(t)
            if watched:
                try:
                    self.open_tab(self.root, t, new_id)
                    self.store.log(t["id"], {"tab_reopened": new_id})
                except Exception as e:  # вкладка — удобство, пробуждение уже состоялось
                    self.store.log(t["id"], {"tab_reopen_failed": str(e)[:300]})
        elif not new_id:
            self.store.log(t["id"], {"resume_failed": out[-800:]})
            return False
        self.store.log(t["id"], {"woke": role})
        return True

    def session_model(self, t: dict, role: str, entry: dict) -> tuple:
        """Модель и effort, с которыми сессия была запущена. У записей старых версий их нет — тогда
        по настройкам: сессию планировщика, который сделал задачу сам и ведёт её ревью, запускали как
        планировщика."""
        if entry.get("model"):
            return entry["model"], entry.get("effort")
        as_planner = role == "planner" or str(entry.get("name") or "").startswith("planner:")
        if as_planner:
            ask, talk = t.get("kind") == "ask", t.get("kind") in TALK_KINDS
            return planner_choice(self.cfg, t, (
                self.cfg.get("ask_model" if ask else "discuss_model") or ("sonnet" if ask else "opus"),
                self.cfg.get("ask_effort" if ask else "discuss_effort") or None) if talk else None)
        return worker_choice(self.cfg, t)

    def resolve_launching(self, t: dict) -> None:
        info = t.get("launching")
        if not info:
            return
        for sid, s in self.sessions.items():
            if s.get("name") == info.get("name"):
                self.adopt(t, info["role"], sid, info["name"], *self.session_model(t, info["role"], {}))
                return
        if age_minutes(info.get("at")) > 5:
            t.pop("launching", None)

    # -- tick
    def tick(self) -> list[dict]:
        self.events = []
        self.cfg = self.store.config()
        self.q = self.store.queue()
        missing = next((x.error for x in (self.claude, self.gh) if isinstance(x, MissingTool)), None)
        if missing is not None:
            # нет claude или gh (нода без Claude Code, проект без GitHub): команды из панели и с сервера
            # всё равно выполняются, а сбой прохода с причиной показывает служба
            tasks = self.tasks = self.store.tasks()
            self.by_id = {t["id"]: t for t in tasks}
            self.process_commands(self.by_id)
            self.check_pause_timer()
            self.store.save_queue(self.q)
            raise AiflowError(str(missing))
        try:
            self.sessions = self.claude.agents()
        except AiflowError as e:
            self.emit(None, "error", L(f"не удалось прочитать состояние сессий: {e}", f"could not read the session states: {e}"))
            self.store.save_queue(self.q)
            return self.events
        tasks = self.tasks = self.store.tasks()
        by_id = self.by_id = {t["id"]: t for t in tasks}
        self.gh.prefetch(t.get("pr") for t in tasks if t.get("state") not in TERMINAL)
        self.record_pr_states(tasks)
        self.backfill_lines(tasks)
        self.process_commands(by_id)
        self.check_pause_timer()
        self.resume_after_limit(tasks)
        self.check_base()
        self.check_base_ci()
        self.check_runners()
        self.check_github()
        self.dropping = any((t.get("worktree_drop") or {}).get("at") for t in tasks)
        self.after_merging = any((t.get("after_merge") or {}).get("at") and not (t.get("after_merge") or {}).get("status")
                                 for t in tasks)
        crashed: list[str] = []
        for t in tasks:
            try:
                self.tick_task(t)
            except Exception as e:  # ошибка в коде aiflow на одной задаче не останавливает остальные задачи проекта
                crashed.append(self.task_crashed(t, e))
        pauses = self.q.get("pauses") or {}
        if not queue_pauses(pauses):
            # Красная базовая ветка держит только ревью и мерж: планирование и реализация идут. Задачу,
            # которая чинит ветку, не держит и она.
            self.schedule(tasks, reviewable=[t for t in tasks if not blocking_pauses(pauses, t)])
        self.collect_usage(tasks)
        self.sync_search_guard(tasks)
        collect_coordinator_usage(self.store)
        self.check_batch_done(tasks)
        self.store.save_queue(self.q)
        if crashed:
            raise TaskErrors("; ".join(crashed), self.events)
        return self.events

    def tick_task(self, t: dict) -> None:
        """Одна задача в проходе: уборка после конца задачи и шаг по её стадии."""
        if self.run_after_merge(t) | self.drop_files(t):
            self.store.save_task(t)
        self.check_serves(t)  # до удаления рабочей копии: сервер держит её файлы
        if t.get("state") in TERMINAL and not t.get("worktree_dropped"):
            try:
                if self.drop_worktree(t):
                    self.store.save_task(t)
            except OSError as e:
                self.store.log(t["id"], {"worktree_drop_error": str(e)})
        if t.get("state") in TERMINAL and t.get("cleaned"):
            return
        try:
            self.fill_session_ids(t)
            self.resolve_launching(t)
            if t.get("hold") and t.get("state") not in TERMINAL:
                # задача на паузе: очередь её не двигает — отчёты, ревью, пробуждения ждут «Продолжить».
                # Смерженный PR — факт: задача становится merged и без «Продолжить»
                seen = self.gh.seen(t["pr"]) if t.get("pr") else None
                if seen and seen.get("state") == "MERGED":
                    self.finish_merged(t)
                self.store.save_task(t)
                return
            self.retire_forks(t)
            self.setup_worktree(t)
            self.forget_answered_wait(t)
            self.advance(t)
        except AiflowError as e:
            self.store.log(t["id"], {"error": str(e)})
            self.emit(t, "error", f"{t['id']}: {e}", key=f"err:{str(e)[:60]}")
        self.store.save_task(t)

    def task_crashed(self, t: dict, e: Exception) -> str:
        """Обработка задачи упала с ошибкой в коде aiflow (не AiflowError). → строка о сбое для итога прохода.
        Задача возвращается к состоянию на диске, как будто проход её не трогал: дальше проход (расписание,
        расход) работает с остальными задачами, а не с наполовину изменённой. Раньше такая ошибка обрывала
        проход: расписание и очередь не сохранялись, и из-за одной задачи стояли все задачи проекта."""
        tid = t.get("id") or "?"
        why = f"{type(e).__name__}: {e}"[:300]
        key = (str(self.root), tid)
        if _CRASHED.get(key) != why:  # трассировку — один раз на причину, а не каждый проход
            _CRASHED[key] = why
            try:
                self.store.log(tid, {"crash": why, "traceback": traceback.format_exc()[-4000:]})
            except Exception:
                pass
        try:
            saved = self.store.task(tid)
        except Exception:
            saved = None
        if saved:
            t.clear()
            t.update(saved)
        return L(f"задача {tid}: ошибка в коде aiflow ({why}); остальные задачи идут, трассировка — "
                 f".aiflow/{tid}/log.jsonl", f"task {tid}: an error in the aiflow code ({why}); the other tasks go "
                 f"on, the traceback is in .aiflow/{tid}/log.jsonl")

    def fill_session_ids(self, t: dict) -> None:
        for lst in (t.get("sessions") or {}).values():
            for e in lst:
                s = self.sessions.get(e["id"])
                if s and not e.get("session_id") and s.get("sessionId"):
                    e["session_id"] = s["sessionId"]
                if s and s.get("cwd") and not e.get("cwd"):
                    e["cwd"] = s["cwd"]  # для пробуждения в той же рабочей копии (запоминается один раз)

    def hold(self, t: dict, on: bool, reason: str = "") -> None:
        """Пауза одной задачи (кнопка «Пауза» в панели, aiflow hold): очередь не запускает и не будит её сессии и не
        разбирает её отчёты и ревью; идущий ход сессии доработает. «Продолжить» (aiflow unhold) — всё с того же места."""
        if t.get("state") in TERMINAL:
            return
        if on and not t.get("hold"):
            t["hold"] = {"at": iso(), **({"reason": reason} if reason else {})}
            self.emit(t, "held", L(f"{t['id']}: задача на паузе", f"{t['id']}: task paused") + (f" — {reason}" if reason else ""))
            self.store.save_task(t)  # пауза видна aiflow review сразу, до медленного вызова gh
            if t.get("pr") and t.get("pr_state") not in ("draft", "merged", "closed"):
                # автомерж, включённый раньше, иначе смержил бы PR на GitHub, пока задача на паузе
                try:
                    p = self.gh.call("pr", "merge", str(t["pr"]), "--disable-auto")
                    if p.returncode != 0:
                        self.store.log(t["id"], {"disable_auto_failed": ((p.stderr or p.stdout or "").strip())[:300]})
                except (AiflowError, OSError) as e:
                    self.store.log(t["id"], {"disable_auto_failed": str(e)[:300]})
        elif not on and t.pop("hold", None):
            self.emit(t, "unheld", L(f"{t['id']}: задача продолжает", f"{t['id']}: task resumed"))
        self.store.save_task(t)

    def process_commands(self, by_id: dict[str, dict]) -> None:
        for c in self.store.take_commands():
            kind = c.get("cmd")
            if kind == "pause":
                self.pause("manual", None, L("очередь поставлена на паузу вручную", "queue paused manually"),
                           note=c.get("reason", ""))
            elif kind == "resume":
                # паузы «нет базовой ветки» и «красная ветка» снимает только их условие
                kept = [r for r in kept_pauses(self.q.get("pauses")) if r in queue_pauses(self.q.get("pauses"))]
                if kept and not any(r in MANUAL_PAUSES for r in self.q.get("pauses") or {}):
                    # снимать нечего, а очередь стоит: молча проглоченное «продолжить» выглядит как сбой
                    self.emit(None, "pause_kept", L("«Продолжить очередь» эту паузу не снимает: ",
                                                    '"Resume queue" does not lift this pause: ') + kept_pause_text(kept))
                self.unpause(MANUAL_PAUSES, L("очередь возобновлена", "queue resumed"))
            elif kind == "accept_red":
                self.accept_red()
            elif kind == "fix_base":
                self.want_base_fix()
            elif kind == "amend" and c.get("id") in by_id:
                t = by_id[c["id"]]
                if t.get("state") in TERMINAL:
                    self.emit(t, "error", L(f"{t['id']}: задача уже завершена — дополнение не принято, поставьте новую задачу",
                                            f"{t['id']}: the task is already finished — the addition was not accepted; "
                                            "add a new task"))
                elif (c.get("text") or "").strip():
                    item = self.add_amendment(t, c["text"], c.get("source") or "cli", author=c.get("author"))
                    try:
                        if item["source"] in ("cli", "panel"):  # внешние события (aiflow_events) — история в их источнике
                            self.post_amendment(t, item)
                    except (AiflowError, OSError) as e:
                        self.store.log(t["id"], {"amend_comment_failed": str(e)[:300]})
                    self.store.save_task(t)
            elif kind == "retry" and c.get("id") in by_id:
                t = by_id[c["id"]]
                t["retry_requested"] = True
                self.store.save_task(t)
            elif kind in ("hold", "unhold") and c.get("id") in by_id:
                self.hold(by_id[c["id"]], kind == "hold", c.get("reason") or "")
            elif kind == "approve" and c.get("id") in by_id:
                # одобрение кнопкой уведомления: отложено до прохода очереди, чтобы его можно было отменить
                t = by_id[c["id"]]
                try:
                    approve_plan(self.store, t["id"], self.gh)
                except AiflowError as e:
                    self.emit(t, "error", L(f"{t['id']}: план не одобрен — {e}", f"{t['id']}: the plan is not approved: {e}"))
            elif kind == "allow_paths" and c.get("id") in by_id:
                # разрешение из панели, пока шёл проход очереди: применяется здесь, под замком прохода
                t = by_id[c["id"]]
                paths = [str(p) for p in c.get("paths") or [] if str(p).strip()]
                if t.get("state") in TERMINAL or not paths:
                    continue
                if apply_allowed_paths(self.store, t, paths):
                    t["retry_requested"] = True
                    self.store.save_task(t)
                else:
                    self.paths_allowed(t, paths)
            elif kind == "rerun_script" and c.get("id") in by_id:
                # повтор скриптов шага из панели: условия проверяются ещё раз под замком прохода
                t = by_id[c["id"]]
                why, am = after_merge_rerun(t, [str(x) for x in self.cfg.get("after_merge") or [] if str(x).strip()],
                                            c.get("index"))
                if not why:
                    t["after_merge"] = am
                    self.store.save_task(t)
            elif kind == "paths_allowed" and c.get("id") in by_id:
                self.paths_allowed(by_id[c["id"]], c.get("paths") or [])

    def paths_allowed(self, t: dict, paths: list[str]) -> None:
        """Задача не в «нужен человек»: её сессия спросила разрешение и ждёт ответа в чате — сказать ей."""
        role = "worker" if self.cur(t, "worker") else "planner"
        if t.get("state") not in TERMINAL and self.sstate(self.cur(t, role)) != "working":
            self.wake(t, role, f"The user allowed these protected paths for task {t['id']}: "
                      + ", ".join(paths) + ". You can change them now. Continue the work.", why="paths")
            t.pop("waits", None)
            self.store.save_task(t)

    def check_pause_timer(self) -> None:
        due = [r for r, p in (self.q.get("pauses") or {}).items()
               if p.get("until") and now() >= (parse_iso(p["until"]) or now())]
        if due:
            self.unpause(due, L("пауза по лимиту закончилась, очередь продолжает", "the limit pause is over, the queue continues"))

    def check_base(self) -> None:
        """Нет базовой ветки на origin — пауза, а не сессии, которые упрутся в это."""
        base = self.cfg["base_branch"]
        key = (str(self.root), base)
        cached = _BASE_SEEN.get(key)
        # Есть ветка — проверять раз в 10 минут; нет или не удалось проверить — раз в минуту.
        if cached is None or time.time() - cached[0] > (600 if cached[1] else 60):
            try:
                p = run(["git", "ls-remote", "--heads", "origin", base], cwd=self.root, timeout=30)
                found = bool(p.stdout.strip()) if p.returncode == 0 else None
            except AiflowError:
                found = None
            cached = _BASE_SEEN[key] = (time.time(), found)
        if cached[1] is None:
            return  # сеть или доступ: не повод останавливать очередь
        if not cached[1]:
            self.pause("base_missing", None, L(f"базовой ветки {base} нет на origin: поправьте base_branch "
                                               "в .aiflow/config.json либо создайте ветку",
                                               f"the base branch {base} is not on origin: fix base_branch "
                                               "in .aiflow/config.json or create the branch"))
        else:
            self.unpause("base_missing", L(f"базовая ветка {base} есть на origin, очередь продолжает",
                                           f"the base branch {base} is on origin, the queue continues"))

    def check_runners(self) -> None:
        """Все самохостящиеся раннеры офлайн: ревью и мерж ждут (пауза runners_offline), планирование и код идут.
        Так было: раннеры падали дважды за ночь, сборки PR по часу стояли в очереди GitHub, ревью ждали CI до
        таймаута, а задачи уходили к человеку с «CI не завершился». Пауза встаёт, только если раннеры офлайн
        RUNNERS_OFFLINE_MINUTES подряд. Так было: единственный раннер на старте сборок после мержа на минуту-две
        пропадал для GitHub, и очередь вставала на паузу, которая сама снималась. Список раннеров читается раз в
        RUNNERS_CHECK_MINUTES; пока раннеры офлайн или пауза стоит — каждый проход, чтобы поставить или снять её сразу."""
        q = self.q
        paused = "runners_offline" in (q.get("pauses") or {})
        if (not paused and not q.get("runners_offline_since")
                and age_minutes(q.get("runners_checked_at")) < RUNNERS_CHECK_MINUTES):
            return
        q["runners_checked_at"] = iso()
        state = self.gh.runners()
        if state is None:
            return
        online, offline = state
        if online:
            q.pop("runners_offline_since", None)
        elif not paused:
            q.setdefault("runners_offline_since", iso())
        if online == 0 and not paused and age_minutes(q["runners_offline_since"]) >= RUNNERS_OFFLINE_MINUTES:
            names = ", ".join(offline)
            self.pause("runners_offline", None, L(f"все раннеры CI офлайн ({names}): ревью и мерж ждут, задачи "
                                                  f"планируются и пишутся как обычно; {PAUSE_LIFTS['runners_offline']}",
                                                  f"all CI runners are offline ({names}): review and merge wait, tasks "
                                                  f"are planned and written as usual; {PAUSE_LIFTS['runners_offline']}"))
        elif online and paused:
            self.unpause("runners_offline", L(f"раннеры CI снова онлайн ({online}): ревью и мерж продолжают",
                                              f"CI runners are online again ({online}): review and merge continue"))

    def check_github(self, force: bool = False) -> bool:
        """Сбой GitHub (Actions, вебхуки): ревью и мерж ждут (пауза github_outage), а не уходят к человеку. Так было:
        у GitHub был сбой Actions, на открытый PR не пришло ни одной сборки, и задача ушла к человеку с «проверки CI
        не появились». Статус читается, только когда CI не появился (force) и пока пауза стоит. Пауза снята —
        задачи, ушедшие к человеку без CI, повторяются сами. True — сбой есть."""
        q = self.q
        paused = "github_outage" in (q.get("pauses") or {})
        if not (paused or force):
            return False
        if not force and age_minutes(q.get("github_checked_at")) < GITHUB_STATUS_MINUTES:
            return paused
        q["github_checked_at"] = iso()
        down = self.gh.outage()
        if down is None:
            return paused  # статус не прочитать: остаётся как было
        if down:
            if not paused:
                self.pause("github_outage", None, L(
                    f"сбой GitHub ({', '.join(down)}): сборки CI не запускаются, ревью и мерж ждут; задачи планируются "
                    f"и пишутся как обычно; {PAUSE_LIFTS['github_outage']}",
                    f"GitHub outage ({', '.join(down)}): CI builds do not start, review and merge wait; tasks are "
                    f"planned and written as usual; {PAUSE_LIFTS['github_outage']}"))
            return True
        if paused:
            self.unpause("github_outage", L("GitHub снова работает: ревью и мерж продолжают",
                                            "GitHub works again: review and merge continue"))
            for t in self.tasks:
                if t.get("state") == "needs_human" and ((t.get("history") or [{}])[-1].get("code") == "noci"):
                    t["retry_requested"] = True
                    self.store.save_task(t)
        return False

    def check_base_ci(self) -> None:
        """CI/CD базовой ветки для заголовка проекта (q["base_ci"]) и, при watch_integration, для паузы
        integration_red: один gh run list на проход кормит оба. Без watch_integration читаем не чаще раза в
        BASE_CI_MINUTES, а пока что-то идёт — каждый проход. Сбой gh прежнее значение не трогает."""
        q, branch = self.q, self.cfg["base_branch"]
        cur = q.get("base_ci")
        if cur and cur.get("branch") != branch:  # базовую ветку переименовали: старое значение не про неё
            q.pop("base_ci", None)
            q.pop("base_ci_read_at", None)
            cur = None
        watch = bool(self.cfg.get("watch_integration"))
        if not watch and not (cur and cur.get("state") == "run") and age_minutes(q.get("base_ci_read_at")) < BASE_CI_MINUTES:
            return
        q["base_ci_read_at"] = iso()
        try:
            runs = self.gh.push_runs(branch)
        except (AiflowError, OSError):
            runs = None
        if runs is None:
            return
        summary = base_ci_summary(branch, runs, iso())
        if summary:
            q["base_ci"] = summary
        else:
            q.pop("base_ci", None)
        if watch:
            self.check_integration(self.gh.last_push_run(branch, runs))

    def check_integration(self, r: dict | None) -> None:
        if not r or r.get("status") != "completed":
            return
        if r.get("conclusion") in ("failure", "timed_out", "startup_failure"):
            mode = base_fix_mode(self.cfg)
            sha = str(r.get("headSha") or r.get("url") or "")
            self.q["base_red"] = {"sha": sha, "url": r.get("url") or ""}
            # адрес сборки — запасной ключ: решение могло быть принято, когда коммит ещё не был записан
            if (self.q.get("base_red_ok") or {}).get("sha") in (sha, r.get("url") or sha):
                return  # пользователь продолжил ревью и мерж поверх этой красной сборки (accept_red)
            self.q.pop("base_red_ok", None)  # красный уже другой коммит: прежнее «продолжить» не про него
            fixing = mode != "off" or bool((self.q.get("base_fix") or {}).get("wanted"))
            fix = self.base_fix_for(r) if fixing else {}
            if mode != "off" and self.runner_never_comes(r, fix):
                return  # раннер для упавших заданий не приходит: пауза ничего не дождётся, человеку уже сказано
            # note — адрес красной сборки: панель ведёт на неё ссылкой
            self.pause("integration_red", None, L(f"ветка {self.cfg['base_branch']} покраснела после мержа: "
                                                  f"{r.get('url', '')}. Задачи планируются и пишутся как обычно; "
                                                  f"{PAUSE_LIFTS['integration_red']}",
                                                  f"the branch {self.cfg['base_branch']} turned red after a merge: "
                                                  f"{r.get('url', '')}. Tasks are planned and written as usual; "
                                                  f"{PAUSE_LIFTS['integration_red']}")
                       + {"auto": L(". Чиню сам: перезапускаю упавшие задания, а если упадут снова — ставлю задачу на починку",
                                    ". I fix it myself: I rerun the failed jobs, and if they fail again, I add a task to fix it"),
                          "ask": L(". Перезапускаю упавшие задания, а если упадут снова — спрошу вас, что делать",
                                   ". I rerun the failed jobs, and if they fail again, I ask you what to do")}.get(mode, ""),
                       note=r.get("url") or "")
            if fixing:
                self.fix_base(r, fix)
        else:
            for key in ("base_fix", "base_red", "base_red_ok"):
                self.q.pop(key, None)
            if r.get("conclusion") == "success":
                forget_infra_reruns(self.store.root)  # все задания прошли: счёт перезапусков без раннера заново
            self.unpause("integration_red", L(f"ветка {self.cfg['base_branch']} снова зелёная: ревью и мерж продолжают",
                                              f"the branch {self.cfg['base_branch']} is green again: review and merge continue"))

    def red_build(self) -> dict:
        """Красная сборка базовой ветки, которая держит ревью и мерж: {sha, url}. Запись base_red появляется на
        проверке сборки; до неё (очередь записана прежней версией) — из base_fix или из адреса в паузе."""
        red = self.q.get("base_red") or {}
        if red.get("sha"):
            return red
        fix = self.q.get("base_fix") or {}
        note = str(((self.q.get("pauses") or {}).get("integration_red") or {}).get("note") or "")
        return {"sha": fix.get("sha") or note, "url": fix.get("url") or (note if note.startswith("http") else "")}

    def accept_red(self) -> None:
        """Пользователь продолжил ревью и мерж при красной базовой ветке: её уже чинит другая задача, или сборка
        падает не из-за кода. Решение — про этот коммит: покраснеет следующий — пауза вернётся."""
        base = self.cfg["base_branch"]
        if "integration_red" not in (self.q.get("pauses") or {}):
            self.emit(None, "pause_kept", L(f"ветка {base} не держит ревью и мерж: продолжать нечего",
                                            f"branch {base} does not hold review and merge: nothing to continue"))
            return
        self.q["base_red_ok"] = {"sha": self.red_build()["sha"], "at": iso()}
        self.unpause("integration_red", L(f"ревью и мерж продолжены вручную, хотя ветка {base} красная. Покраснеет "
                                          "следующий коммит — пауза вернётся",
                                          f"review and merge continue by hand, though the branch {base} is red. If the "
                                          "next commit turns red, the pause returns"))

    def want_base_fix(self) -> None:
        """Пользователь попросил задачу на починку красной базовой ветки. Её поставит ближайшая проверка сборки
        (fix_base): ей нужна сама сборка, а здесь её нет."""
        base, red = self.cfg["base_branch"], self.red_build()
        if "integration_red" not in (self.q.get("pauses") or {}) or not red.get("sha"):
            self.emit(None, "pause_kept", L(f"ветка {base} сейчас не держит ревью и мерж: чинить нечего",
                                            f"branch {base} does not hold review and merge now: nothing to fix"))
            return
        fix = self.q.get("base_fix") or {}
        if fix.get("sha") != red["sha"]:
            fix = {"sha": red["sha"], "url": red.get("url") or "", "reruns": 0}
        busy = next((t for t in self.tasks if t.get("base_fix") and t.get("state") not in TERMINAL), None)
        if busy:
            self.emit(None, "pause_kept", L(f"ветку {base} уже чинит задача {busy['id']}: вторую не ставлю",
                                            f"the task {busy['id']} already fixes the branch {base}: no second task"))
            return
        fix["wanted"] = True
        self.q["base_fix"] = fix

    def base_fix_for(self, r: dict) -> dict:
        """Запись base_fix для этой красной сборки: sha, reruns, task. Покраснел другой коммит — запись заново."""
        sha = str(r.get("headSha") or r.get("url") or "")
        fix = self.q.get("base_fix") or {}
        if fix.get("sha") != sha:
            fix = {"sha": sha, "url": r.get("url") or "", "reruns": 0}
        self.q["base_fix"] = fix
        return fix

    def fix_task_busy(self, fix: dict) -> bool:
        """Сборку уже чинит задача. Снятая (cancelled) не в счёт; кончившаяся — не в счёт, если пользователь
        попросил новую."""
        state = (self.by_id.get(fix.get("task")) or {}).get("state") if fix.get("task") else None
        return bool(fix.get("task")) and state != "cancelled" and not (fix.get("wanted") and state in TERMINAL)

    def read_base_infra(self, r: dict, fix: dict) -> None:
        """Причина падения сборки: раннер или код. Читается раз на попытку: каждая попытка — своя причина, раннер мог
        упасть на повторе, а мог вернуться и упасть уже код. infra — текст для человека, infra_jobs — имена заданий."""
        attempt = int(r.get("attempt") or 1)
        if not r.get("databaseId") or fix.get("infra_attempt") == attempt:
            return
        infra = self.gh.infra_failure(r["databaseId"]) or ""
        jobs = (self.gh.infra_jobs(r["databaseId"]) or []) if infra else []
        fix.update(infra=infra, infra_jobs=jobs, infra_attempt=attempt)

    def runner_never_comes(self, r: dict, fix: dict) -> bool:
        """Сборка упала без раннера, и одно из её заданий перезапускалось уже CI_INFRA_RERUNS раз (запись на
        проект, общая с ревью). Тогда пауза integration_red ничего не дождётся: её нет (или она снимается), а
        человеку один раз говорится, что раннер не приходит. Задачу, о которой попросил пользователь, это не
        останавливает."""
        if fix.get("wanted") or self.fix_task_busy(fix):
            return False
        self.read_base_infra(r, fix)
        jobs = fix.get("infra_jobs") or []
        if not fix.get("infra") or not jobs:
            return False
        spent = exhausted_infra_jobs(infra_reruns(self.store.root), jobs)
        if not spent:
            return False
        base, what = self.cfg["base_branch"], ", ".join(spent)
        self.unpause("integration_red", L(f"ветка {base}: раннер для заданий {what} не приходит — ревью и мерж его "
                                          "больше не ждут",
                                          f"branch {base}: no runner comes for the jobs {what}; review and merge do not "
                                          "wait for it any longer"))
        new = tell_infra_jobs(self.store.root, spent)
        if new:
            n = ", ".join(new)
            self.emit(None, "ci_no_runner", L(
                f"ветка {base}: задания {n} не получили раннер и после {CI_INFRA_RERUNS} перезапусков. Больше их не "
                "перезапускаю, а ревью и мерж из-за них не держу. Почините раннер или уберите задание из workflow. "
                f"Сборка: {fix.get('url') or r.get('url') or ''}",
                f"branch {base}: the jobs {n} got no runner after {CI_INFRA_RERUNS} reruns. I do not rerun them again "
                "and do not hold review and merge for them. Fix the runner or remove the job from the workflow. "
                f"Build: {fix.get('url') or r.get('url') or ''}"))
        return True

    def fix_base(self, r: dict, fix: dict) -> None:
        """Красная базовая ветка чинится без человека. Сначала перезапускаются упавшие задания сборки:
        нестабильный тест второй раз обычно проходит, и это не стоит ни токена. Упали снова — ставится задача
        на починку. Что уже сделано для этой сборки, помнит queue.json (base_fix): sha, reruns, task."""
        # задачу на починку сняли: вторую на ту же сборку не ставим, но сбой раннера перезапускать продолжаем
        state = (self.by_id.get(fix.get("task")) or {}).get("state") if fix.get("task") else None
        dropped = state == "cancelled"
        wanted = bool(fix.get("wanted"))  # пользователь сам попросил задачу на починку (fix_base)
        if self.fix_task_busy(fix):
            return
        base, attempt = self.cfg["base_branch"], int(r.get("attempt") or 1)
        if fix.get("rerun_attempt") == attempt and age_minutes(fix.get("rerun_at")) < BASE_RERUN_WAIT:
            return  # перезапуск запрошен, но GitHub ещё показывает прежнюю, упавшую попытку
        if wanted:
            self.read_base_infra(r, fix)  # без просьбы пользователя её уже прочитал runner_never_comes
        if fix.get("infra") and not wanted:
            # код ни при чём: задачу не ставим, а перезапускаем упавшие задания раз в BASE_INFRA_RERUN_WAIT минут —
            # пока раннер или сеть не вернутся. Перезапуск, который стоит в очереди GitHub, сюда не доходит:
            # check_integration смотрит только завершённые сборки
            if age_minutes(fix.get("rerun_at")) < BASE_INFRA_RERUN_WAIT:
                return
            if self.gh.rerun_failed(r["databaseId"]):
                first = not fix.get("rerun_at")
                fix.update(rerun_at=iso(), rerun_attempt=attempt)
                # счёт на проект: новый коммит базы и PR его не обнуляют, а предел останавливает перезапуски
                bump_infra_reruns(self.store.root, fix.get("infra_jobs") or [], fix.get("url") or r.get("url") or "")
                if first:
                    self.emit(None, "base_fix", L(f"ветка {base}: {fix['infra']}. Задачу на починку не ставлю: "
                                                  f"перезапускаю упавшие задания раз в {BASE_INFRA_RERUN_WAIT} мин, "
                                                  f"пока сборка не пройдёт. Раннеры офлайн — поднимите их. {fix['url']}",
                                                  f"branch {base}: {fix['infra']}. No fix task: I rerun the failed jobs "
                                                  f"every {BASE_INFRA_RERUN_WAIT} min until the build passes. If the "
                                                  f"runners are offline, bring them back. {fix['url']}"))
            return
        if dropped and not wanted:
            return
        try:
            limit = int(self.cfg.get("base_fix_reruns") or 0)
        except (TypeError, ValueError):
            limit = 0
        if not wanted and fix["reruns"] < limit and r.get("databaseId") and fix.get("rerun_attempt") != attempt:
            # что упало — до перезапуска: потом GitHub отдаёт лог новой, ещё идущей попытки
            failed = failed_tests(self.gh.failed_log(r["databaseId"]))
            if self.gh.rerun_failed(r["databaseId"]):
                fix.update(reruns=fix["reruns"] + 1, rerun_at=iso(), rerun_attempt=attempt, failed=failed)
                self.emit(None, "base_fix", L(f"ветка {base}: в сборке упал{'и' if failed[:1].isdigit() else ''} "
                                              f"{failed or 'задания'} — перезапустил упавшие задания {fix['url']}: случайный сбой "
                                              "второй раз обычно проходит. Упадут снова — "
                                              + ("поставлю задачу на починку" if base_fix_mode(self.cfg) == "auto"
                                                 else "спрошу вас, что делать"),
                                              f"branch {base}: the build failed" + (f" ({failed})" if failed else "")
                                              + f" — reran the failed jobs {fix['url']}: a random failure usually passes "
                                              "the second time. If they fail again, "
                                              + ("I will add a task to fix it" if base_fix_mode(self.cfg) == "auto"
                                                 else "I will ask you what to do")))
                return
        if base_fix_mode(self.cfg) == "ask" and not wanted:
            # Задачу не ставим сами: ветку может уже чинить другая задача, а сборка — падать не из-за кода.
            # Так было: исполнитель перезапустил вчерашнюю сборку базовой ветки, она упала из-за раннера, и
            # очередь поставила вторую починку того, что он уже чинил в своём PR.
            if not fix.get("asked"):
                fix["asked"] = iso()
                rerun = fix.get("reruns")
                self.emit(None, "base_red", L(
                    f"ветка {base} красная" + (" и после перезапуска сборки" if rerun else "") + ": ревью и мерж ждут. "
                    "Решите в панели: поставить задачу на починку (aiflow fix-base) или продолжить ревью и мерж "
                    f"(aiflow resume --red), если её уже чинит другая задача. Сборка: {fix['url']}",
                    f"branch {base} is red" + (" after the build rerun too" if rerun else "") + ": review and merge wait. "
                    "Decide in the panel: add a task to fix it (aiflow fix-base) or continue review and merge "
                    f"(aiflow resume --red) if another task already fixes it. Build: {fix['url']}"))
            return
        fix.pop("wanted", None)
        fix["task"] = self.enqueue_base_fix(r, fix)

    def enqueue_base_fix(self, r: dict, fix: dict) -> str:
        """Поставить задачу на починку базовой ветки. Плана у неё нет: исполнитель начинает сразу, а пауза
        «ветка красная» её не останавливает (blocking_pauses)."""
        base, sha = self.cfg["base_branch"], str(r.get("headSha") or "")
        # базу уже чинят: пользователь поставил задачу сам ("base_fix": true) или осталась прошлая fix-base.
        # Так было: «поправь CI» встало за 17 секунд до fix-base-<sha>, и две сессии чинили одно и то же
        busy = next((t for t in self.tasks if t.get("base_fix") and t.get("state") not in TERMINAL), None)
        if busy:
            self.emit(busy, "base_fix", L(f"ветка {base} красная — её уже чинит задача {busy['id']}, новую не ставлю. "
                                          f"Сборка: {r.get('url', '')}",
                                          f"branch {base} is red; the task {busy['id']} already fixes it, no new task. "
                                          f"Build: {r.get('url', '')}"))
            return busy["id"]
        tid = "fix-base-" +(sha[:7].lower() if re.fullmatch(r"[0-9a-fA-F]{7,}", sha) else now().strftime("%m%d%H%M"))
        old = self.store.task(tid)
        if old and old.get("state") not in TERMINAL:
            return tid  # задача для этого коммита уже есть (queue.json потерял запись о ней)
        if old:  # прежнюю починку этого коммита сняли, а пользователь попросил новую: у неё свой номер
            n = next(i for i in range(2, 100) if not self.store.task(f"{tid}-{i}"))
            tid = f"{tid}-{n}"
        recent = sorted((t for t in self.by_id.values() if t.get("state") == "merged" and t.get("pr")),
                        key=lambda t: t.get("state_at") or "", reverse=True)[:3]
        log = self.gh.failed_log(r["databaseId"]) if r.get("databaseId") else ""
        title = L(f"Починить {base}: CI красный на {sha[:7] or 'последнем коммите'}",
                  f"Fix {base}: CI red on {sha[:7] or 'the last commit'}")
        t = normalize_task({"id": tid, "title": title,
                            "text": base_fix_text(base, r, log, recent, fix.get("reruns") or 0)})
        t.update(direct=True, complexity="complex", base_fix=True)
        self.store.save_task(t)
        self.store.log(tid, {"created": "base_fix", "run": r.get("url")})
        self.by_id[tid] = t
        self.tasks.append(t)
        rerun = fix.get("reruns")
        self.emit(t, "base_fix", L(f"{tid}: ветка {base} красная" + (" и после перезапуска сборки" if rerun else "")
                                   + f" — поставил задачу на починку. Сборка: {r.get('url', '')}",
                                   f"{tid}: branch {base} is red" + (" after the build rerun too" if rerun else "")
                                   + f" — added a task to fix it. Build: {r.get('url', '')}"))
        return tid

    def advance(self, t: dict) -> None:
        st = t.get("state", "new")
        if t.get("retry_requested") and st == "needs_human":
            return self.do_retry(t)
        if self.handle_amendments(t):
            return  # сессию только что разбудили с дополнением: её снимок в этом проходе устарел
        getattr(self, f"adv_{st}", lambda _t: None)(t)

    # -- дополнения пользователя к идущей задаче
    def add_amendment(self, t: dict, text: str, source: str, at: str | None = None, author: str | None = None) -> dict:
        am = t.setdefault("amendments", [])
        item = {"n": len(am) + 1, "at": at or iso(), "text": text.strip(), "source": source, "author": author,
                "delivered_at": None}
        am.append(item)
        self.store.log(t["id"], {"amendment": item})
        self.emit(t, "amended", L(f"{t['id']}: дополнение №{item['n']} принято"
                                  + (f" (комментарий {author} в PR #{t['pr']})" if source == "comment" else ""),
                                  f"{t['id']}: addition #{item['n']} accepted"
                                  + (f" (comment by {author} in PR #{t['pr']})" if source == "comment" else "")),
                  key=f"amend:{item['n']}")
        return item

    def post_amendment(self, t: dict, item: dict) -> None:
        """Дополнение из панели или CLI — ещё и комментарием в PR: для истории и для проверки в aiflow review."""
        if not t.get("pr"):
            return
        tmp = self.store.runs / t["id"] / f"amend-{item['n']}.md"
        head = L(f"**Дополнение к задаче №{item['n']}**", f"**Addition to the task, #{item['n']}**")
        tmp.write_text(f"{HUMAN_MARKER}\n{AMEND_MARKER}\n{amend_marker(item['n'])}\n{head}\n\n{item['text']}\n", encoding="utf-8")
        self.gh.call("pr", "comment", str(t["pr"]), "--body-file", str(tmp))
        tmp.unlink(missing_ok=True)

    def scan_comments(self, t: dict) -> None:
        """Комментарии человека в PR после начала реализации — дополнения к задаче."""
        if not t.get("pr") or not (t.get("state") in WORKER_STAGES or t.get("state") == "approved"
                                   or t.get("plan_approved")):
            return
        seen = t.setdefault("comments_seen_at", t.get("plan_seen_at") or iso())
        comments = self.gh.pr(t["pr"], "comments").get("comments") or []
        fresh = sorted((c for c in comments if is_human_comment(c) and after(c.get("createdAt"), seen)),
                       key=lambda c: parse_iso(c.get("createdAt")))
        for c in fresh:
            self.add_amendment(t, c.get("body") or "", "comment", at=c.get("createdAt"),
                               author=(c.get("author") or {}).get("login"))
        if fresh:
            t["comments_seen_at"] = fresh[-1]["createdAt"]

    def sync_inbox(self, t: dict) -> None:
        """Отметить дополнения, которые хук уже отдал работающей сессии."""
        _, done = inbox_dirs()
        if not done.is_dir():
            return
        for f in done.glob("*.json"):
            d = read_json(f, {}) or {}
            if d.get("project") != str(self.root) or d.get("task") != t["id"]:
                continue
            ns = set(d.get("ns") or [])
            for a in t.get("amendments") or []:
                if a["n"] in ns and not a.get("delivered_at"):
                    a["delivered_at"], a["via"] = d.get("at") or iso(), "hook"
            f.unlink(missing_ok=True)

    def session_uuid(self, e: dict | None) -> str | None:
        return (e or {}).get("session_id") or (self.sess(e) or {}).get("sessionId")

    def drop_inbox(self, t: dict) -> None:
        inbox, _ = inbox_dirs()
        if not inbox.is_dir():
            return
        for lst in (t.get("sessions") or {}).values():
            for e in lst:
                sid = self.session_uuid(e)
                if sid:
                    (inbox / f"{sid}.json").unlink(missing_ok=True)

    def handle_amendments(self, t: dict) -> bool:
        st = t.get("state")
        if st in TERMINAL or st == "needs_human":
            if t.get("amendments"):
                self.drop_inbox(t)  # непустые входящие заставляют хук запускать Python в каждой сессии
            return False
        try:
            self.scan_comments(t)
        except AiflowError as e:
            self.store.log(t["id"], {"scan_comments_failed": str(e)[:300]})
        self.sync_inbox(t)
        pending = [a for a in active_amendments(t) if not a.get("delivered_at")]
        if not pending and t.get("amendments"):
            self.drop_inbox(t)
        if not pending or st in ("new", "approved"):
            return False  # уйдут в промпт запуска сессии
        role = "worker" if st in WORKER_STAGES else "planner"
        e = self.cur(t, role)
        s = self.sstate(e)
        inbox, _ = inbox_dirs()
        sid = self.session_uuid(e)
        # Ящик забирает хук — только у сессии, которая работает. Ждущая ответа (blocked) свой ход уже закончила:
        # так было — ответ пользователя лежал в ящике, а сессия так и ждала его. Её будим, как законченную.
        if s == "working":
            if sid:
                data = {"project": str(self.root), "task": t["id"], "ns": [a["n"] for a in pending],
                        "text": amend_prompt(t, role, st, pending, live=True)}
                f = inbox / f"{sid}.json"
                if (read_json(f, {}) or {}).get("ns") != data["ns"]:
                    write_json(f, data)
            return False
        if s not in ("done", "blocked"):
            return False  # failed/stopped/пропала — доставим, когда сессию возобновят
        if sid:
            (inbox / f"{sid}.json").unlink(missing_ok=True)
        if not self.wake(t, role, amend_prompt(t, role, st, pending, live=False), why="amend"):
            return False
        mark_delivered(t, "wake")
        if role == "planner":
            t["revising"] = True
            if st == "answered":
                self.set_state(t, "discussing", L("продолжение вопроса", "the question goes on"))
        else:
            if st == "in_review" and t.get("pr"):
                self.gh.call("pr", "merge", str(t["pr"]), "--disable-auto")
            t.pop("approved_sha", None)
            t.pop("approved_at", None)
            self.store.approved_path(t["id"]).unlink(missing_ok=True)  # прежнее одобрение дополнения не видело
            self.release_lock(t)
            self.set_state(t, "in_progress", L("дополнение пользователя", "addition from the user"))
        t["state_at"] = iso()  # отсчёт «закончил ход без отчёта» — заново: сессию только что разбудили
        self.emit(t, "amend_delivered", L(f"{t['id']}: дополнение передано {'планировщику' if role == 'planner' else 'исполнителю'}",
                                          f"{t['id']}: addition passed to the {'planner' if role == 'planner' else 'worker'}"),
                  key=f"amend_delivered:{pending[-1]['n']}")
        return True

    def to_session(self, t: dict, rep: dict) -> None:
        """Планировщик (или сессия вопроса, обсуждения) решил, что это работа вместе с пользователем вживую:
        задача становится интерактивной сессией. Модель — из отчёта (пользователь назвал её планировщику; intake
        старой версии клал её только в текст), иначе названная для исполнителя, иначе для планировщика.
        Планировщик останавливается: дальше говорят в сессии исполнителя."""
        t.update(kind="session", direct=True, interactive=True)
        for role_field in ("model", "effort"):
            if rep.get(role_field):
                t[f"worker_{role_field}"] = rep[role_field]
            elif not t.get(f"worker_{role_field}") and t.get(f"planner_{role_field}"):
                t[f"worker_{role_field}"] = t[f"planner_{role_field}"]
        notes = "\n\n".join(x for x in (rep.get("summary"), rep.get("details")) if str(x or "").strip())
        if notes:
            t["brief"] = notes
        for k in ("route", "route_note", "answer", "revising"):
            t.pop(k, None)
        e = self.cur(t, "planner")
        if e and self.sstate(e) in ("working", "done", "blocked") and self.claude.stop(e["id"]):
            self.sessions.get(e["id"], {})["state"] = "stopped"
        self.set_state(t, "new", L("в интерактивную сессию", "to an interactive session"))
        self.emit(t, "session", L(f"{t['id']}: переведена в интерактивную сессию — она скоро начнётся",
                                  f"{t['id']}: moved to an interactive session — it starts shortly"), key=f"to_session:{rep['rid']}")

    def adv_discussing(self, t: dict) -> None:
        rep = self.new_report(t, "planner")
        if rep:
            st = rep.get("status")
            if st == "session":
                return self.to_session(t, rep)
            if st == "plan_ready" and rep.get("pr"):
                if not self.verify_pr(t, "planner", rep, plan=True):
                    return
                t["pr"] = int(rep["pr"])
                if rep.get("complexity") in ("simple", "complex"):
                    t["complexity"] = rep["complexity"]
                self.save_notes(t, rep)
                t["plan_seen_at"] = iso()
                if self.start_plan_check(t):
                    return
                self.set_state(t, "plan_review", L("обсуждение: договорились, план готов", "discussion: agreed, plan ready"))
                self.announce_plan(t, L(f"{t['id']}: обсуждение завершено, план готов — PR #{t['pr']}",
                                        f"{t['id']}: discussion finished, plan ready — PR #{t['pr']}"), f"plan:{rep['rid']}")
                return
            if st == "answered":
                t["answer"] = {"summary": rep.get("summary") or "", "details": rep.get("details") or "", "at": iso()}
                self.set_state(t, "answered", L("ответ дан", "answered"))
                t["state_at"] = iso()
                self.emit(t, "answered", f"{t['id']}: {rep.get('summary') or L('ответ в сессии', 'the answer is in the session')}",
                          key=f"answered:{rep['rid']}")
                return
            if st == "done":
                self.set_state(t, "done", rep.get("summary") or L("обсуждение завершено", "discussion finished"))
                self.emit(t, "done", L(f"{t['id']}: обсуждение завершено — {rep.get('summary') or 'без задачи'}",
                                       f"{t['id']}: discussion finished — {rep.get('summary') or 'no task'}"), key="done")
                return
            if st in ("error", "blocked"):
                return self.to_human(t, rep.get("summary") or L("сессия обсуждения сообщила о проблеме",
                                                                "the discussion session reported a problem"), "asks")
        e = self.cur(t, "planner")
        st = self.sstate(e)
        if st in ("failed", "stopped"):
            if not self.check_limit(e, t):
                self.lost(t, "planner", "discussing", L(f"сессия {st}", f"session {st}"),
                          L("сессия обсуждения остановилась", "the discussion session stopped"))
        elif st in ("done", "blocked"):
            # ход закончен — ждём ответа пользователя в сессии; напоминаем один раз на каждый ход
            mark = (self.sess(e) or {}).get("updatedAt") or e["id"]
            if t.get("kind") == "ask":
                what = L("вопрос", "the question")
            else:
                what = L("обсуждение", "the discussion")
            self.emit(t, "needs_input", L(f"{t['id']}: {what} ждёт вас — откройте сессию (панель или "
                                          f"claude attach {e['id']})",
                                          f"{t['id']}: {what} needs you — open the session (panel or "
                                          f"claude attach {e['id']})"), key=f"discuss:{e['id']}:{mark}")
        elif e and st is None and age_minutes(e.get("resumed_at") or e.get("started_at")) > 10:
            self.lost(t, "planner", "discussing", L("сессия пропала", "session gone"),
                      L("сессия обсуждения пропала из claude agents", "the discussion session is gone from claude agents"))

    # -- цель (kind: goal): её сессия кругами ставит задачи, пока не достигнет результата
    def goal_children(self, t: dict, round_no: int | None = None) -> list[dict]:
        return [c for c in self.tasks if c.get("goal") == t["id"]
                and (round_no is None or int(c.get("goal_round") or 0) == round_no)]

    def goal_report(self, t: dict, rep: dict) -> None:
        """Отчёт сессии цели: круг поставлен, цель достигнута или нужен человек."""
        st = rep.get("status")
        notes = (rep.get("details") or "").strip()
        if notes:
            path = self.store.runs / t["id"] / "goal-notes.md"
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_text(notes + "\n", encoding="utf-8")
        summary = rep.get("summary") or ""
        if st == "round":
            n = int(t.get("goal_round") or 0) + (0 if t.get("state") == "goal_waiting" else 1)
            queued = [c for c in self.goal_children(t, n) if c.get("state") not in TERMINAL]
            if not queued:
                # отчитался кругом, а задач нет: напомнить один раз, потом — к человеку
                return self.nudge(t, "planner", "goal_working",
                                  L("сессия цели отчиталась о круге, но не поставила задач",
                                    "the goal session reported a round but queued no tasks"))
            t["goal_round"] = n
            t.setdefault("goal_log", []).append({"round": n, "at": iso(), "summary": summary,
                                                 "tasks": [c["id"] for c in queued]})
            t.pop("nudged", None)
            self.set_state(t, "goal_waiting", L(f"круг {n}", f"round {n}"))
            self.emit(t, "goal_round", L(f"{t['id']}: круг {n} — {', '.join(c['id'] for c in queued)}",
                                         f"{t['id']}: round {n}: {', '.join(c['id'] for c in queued)}")
                      + (f". {summary}" if summary else ""), key=f"goal_round:{rep['rid']}")
            return
        if st == "done":
            t["answer"] = {"summary": summary, "details": notes, "at": iso()}
            self.set_state(t, "done", summary or L("цель достигнута", "goal reached"))
            self.emit(t, "goal_done", L(f"{t['id']}: цель достигнута — {summary or 'итог в сессии цели'}",
                                        f"{t['id']}: goal reached: {summary or 'the result is in the goal session'}"),
                      key="goal_done")
            return
        if st in ("error", "blocked"):
            return self.to_human(t, summary or L("сессия цели не может продолжать без вас",
                                                 "the goal session cannot go on without you"), "asks")

    def adv_goal_working(self, t: dict) -> None:
        """Сессия цели решает круг: ждём её отчёт; остановилась или замолчала — как у планировщика."""
        rep = self.new_report(t, "planner")
        if rep:
            return self.goal_report(t, rep)
        e = self.cur(t, "planner")
        st = self.sstate(e)
        if st in ("failed", "stopped"):
            if not self.check_limit(e, t):
                self.lost(t, "planner", "goal_working", L(f"сессия {st}", f"session {st}"),
                          L("сессия цели остановилась", "the goal session stopped"))
        elif st == "done" and age_minutes((self.sess(e) or {}).get("updatedAt") or t.get("state_at")) > 2:
            self.nudge(t, "planner", "goal_working", L("сессия цели закончила ход без aiflow report",
                                                       "the goal session ended its turn without aiflow report"))
        elif st == "blocked":
            self.blocked(t, "planner", e)
        elif e and st is None and age_minutes(e.get("resumed_at") or e.get("started_at")) > 10:
            self.lost(t, "planner", "goal_working", L("сессия пропала", "session gone"),
                      L("сессия цели пропала из claude agents", "the goal session is gone from claude agents"))

    def adv_goal_waiting(self, t: dict) -> None:
        """Идёт круг задач цели. Когда все его задачи закончены (или ждут человека), будим сессию цели с итогом."""
        rep = self.new_report(t, "planner")
        if rep:  # сессию будили дополнением пользователя, и она что-то решила
            return self.goal_report(t, rep)
        n = int(t.get("goal_round") or 0)
        children = self.goal_children(t, n)
        if any(c.get("state") not in TERMINAL and c.get("state") != "needs_human" for c in children):
            return
        if self.sstate(self.cur(t, "planner")) == "working":
            return  # сессия ещё работает (дополнение пользователя): итог круга подождёт конца её хода
        if n >= goal_rounds(t, self.cfg):
            return self.to_human(t, L(f"цель прошла все {n} кругов и не отчиталась о результате. «Повторить» даст ещё "
                                      f"{goal_rounds({}, self.cfg)}",
                                      f"the goal went through all {n} rounds and did not report a result. "
                                      f"Retry gives {goal_rounds({}, self.cfg)} more"), "goal_rounds")
        t.pop("nudged", None)
        t.pop("auto_resumed", None)
        if self.wake(t, "planner", goal_round_prompt(self.store, t, self.cfg, children), why="goal_round"):
            self.set_state(t, "goal_working", L(f"круг {n} закончен", f"round {n} finished"))
            t["state_at"] = iso()

    def adv_answered(self, t: dict) -> None:
        """Ответ дан. Пользователь может продолжить в сессии (тогда она отчитается план или новый ответ)
        или промолчать — тогда вопрос закрывается без плана."""
        rep = self.new_report(t, "planner")
        if rep:
            t["report_seen"] = None  # пусть adv_discussing разберёт тот же отчёт
            self.set_state(t, "discussing", L("продолжение вопроса", "the question goes on"))
            return self.adv_discussing(t)
        e = self.cur(t, "planner")
        if self.sstate(e) == "working":
            self.set_state(t, "discussing", L("продолжение вопроса", "the question goes on"))
            return
        ttl = float(self.cfg.get("answered_ttl_hours") or 24)
        if age_minutes(t.get("state_at")) > ttl * 60:
            self.set_state(t, "done", L("вопрос закрыт: продолжения не было", "question closed: no follow-up"))
            self.adv_merged(t)

    def save_notes(self, t: dict, rep: dict) -> None:
        """Заметки планировщика из отчёта plan_ready — в файл задачи: отчёт перезапишут следующие отчёты,
        а исполнителю заметки нужны при запуске. Отчёт без заметок прежние не стирает."""
        notes = (rep.get("details") or "").strip()
        if notes:
            path = self.store.notes_path(t["id"])
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_text(notes + "\n", encoding="utf-8")

    def adv_planning(self, t: dict) -> None:
        rep = self.new_report(t, "planner")
        if rep:
            st = rep.get("status")
            if st == "session" and not t.get("pr"):
                return self.to_session(t, rep)
            if st == "self_execute":
                # планировщик оценил задачу как простую и делает её сам: это уже не планирование, а работа.
                # Стадия та же (итог придёт отчётом ready_for_review или done), но панель показывает её как реализацию.
                t["route"], t["complexity"] = "self", "simple"
                t["route_note"] = short_reason(rep.get("summary") or "", 160)
                self.early_pr(t, rep)
                self.emit(t, "self_start", L(f"{t['id']}: простая — планировщик делает сам",
                                             f"{t['id']}: simple — the planner does it itself")
                          + (f": {t['route_note']}" if t["route_note"] else ""), key=f"selfstart:{rep['rid']}")
                return
            if st == "delegate":
                # trivial — лёгкая задача: исполнитель на самой дешёвой модели (worker_model.trivial)
                t["complexity"] = "trivial" if rep.get("complexity") == "trivial" else "simple"
                t["direct"] = True
                t["brief"] = rep.get("details") or rep.get("summary") or ""
                note = rep.get("summary") or ""
                self.emit(t, "delegated", L(f"{t['id']}: {'лёгкая' if t['complexity'] == 'trivial' else 'простая'}"
                                            " — планировщик поручил исполнителю",
                                            f"{t['id']}: {'trivial' if t['complexity'] == 'trivial' else 'simple'}"
                                            " — the planner handed it to the worker")
                          + (f": {note}" if note else ""), key=f"delegated:{rep['rid']}")
                if not self.start_direct(t):
                    self.set_state(t, "new", L("поручено исполнителю, ждёт запуска", "handed to the worker, waits to start"))
                return
            if st == "ready_for_review":
                if not rep.get("pr"):
                    return self.to_human(t, L("планировщик отчитался ready_for_review без номера PR",
                                              "the planner reported ready_for_review without a PR number"), "report")
                if not self.verify_pr(t, "planner", rep, plan=False):
                    return
                # планировщик сделал задачу сам: его сессия становится сессией исполнителя для ревью
                t["pr"], t["complexity"], t["self_executed"] = int(rep["pr"]), "simple", True
                e = self.cur(t, "planner")
                if e:
                    t.setdefault("sessions", {}).setdefault("worker", []).append(dict(e))
                t.setdefault("comments_seen_at", iso())
                t.setdefault("comments_floor", iso())
                t["ready_at"] = iso()
                self.set_state(t, "ready", L("планировщик сделал задачу сам", "the planner did the task itself"))
                self.emit(t, "self_done", L(f"{t['id']}: простая — планировщик сделал сам, PR #{t['pr']} в очереди "
                                            "на ревью",
                                            f"{t['id']}: simple — the planner did it itself, PR #{t['pr']} is in the "
                                            "review queue"), key=f"self:{rep['rid']}")
                return
            if st == "done" and (not t.get("pr") or t.get("route") == "self"):
                # менять репозиторий не пришлось: ранний черновой PR планировщик закрыл сам
                t.pop("pr", None)
                t["complexity"] = t.get("complexity") or "simple"
                self.set_state(t, "done", rep.get("summary") or L("выполнено", "done"))
                self.emit(t, "done", L(f"{t['id']}: выполнено — {rep.get('summary') or 'без изменений в репозитории'}",
                                       f"{t['id']}: done — {rep.get('summary') or 'no changes in the repository'}"),
                          key="done")
                return
            if st == "plan_ready" and rep.get("pr"):
                if not self.verify_pr(t, "planner", rep, plan=True):
                    return
                t["pr"] = int(rep["pr"])
                # trivial у задачи с планом не бывает: это признак задачи без плана (is_direct)
                cx = rep.get("complexity") or t.get("complexity") or "complex"
                t["complexity"] = cx if cx in ("simple", "complex") else "simple"
                self.save_notes(t, rep)
                t["plan_seen_at"] = iso()
                if self.start_plan_check(t):
                    return
                self.set_state(t, "plan_review")
                self.announce_plan(t, L(f"{t['id']}: план готов к обсуждению — PR #{t['pr']}",
                                        f"{t['id']}: plan ready — PR #{t['pr']}"), f"plan:{rep['rid']}")
                return
            if rep.get("status") == "blocked" and self.wait_for_deps(t, L("планировщик остановился", "the planner stopped")):
                return
            if rep.get("status") in ("error", "blocked"):
                return self.to_human(t, rep.get("summary") or L("планировщик сообщил о проблеме",
                                                                "the planner reported a problem"), "asks")
        e = self.cur(t, "planner")
        st = self.sstate(e)
        if st in ("failed", "stopped"):
            if not self.check_limit(e, t):
                self.lost(t, "planner", "planning", L(f"сессия {st}", f"session {st}"),
                          L("сессия планировщика завершилась без плана", "the planner session ended without a plan"))
        elif st == "done" and age_minutes((self.sess(e) or {}).get("updatedAt") or t.get("state_at")) > 2:
            self.nudge(t, "planner", "planning", L("планировщик закончил ход без aiflow report",
                                                   "the planner ended its turn without aiflow report"))
        elif st == "blocked":
            self.blocked(t, "planner", e)
        elif e and st is None and age_minutes(e.get("resumed_at") or e.get("started_at")) > 10:
            self.lost(t, "planner", "planning", L("сессия пропала", "session gone"),
                      L("сессия планировщика пропала из claude agents", "the planner session is gone from claude agents"))

    def adv_new(self, t: dict) -> None:
        """Задача в очереди: зависимость, которую сняли, сама не выполнится — сказать об этом."""
        self.deps_broken(t)

    def dep_status(self, t: dict, d: str, by_id: dict[str, dict] | None = None) -> tuple[str, str]:
        """Готова ли зависимость: ("ok" | "wait" | "gone" | "failed", пояснение). Задача соседнего проекта готова,
        когда смержена и завершились workflow на коммите мержа (там публикуется пакет)."""
        other_store, other = dep_task(self.store, d, self.by_id if by_id is None else by_id)
        st = (other or {}).get("state")
        if st in (None, "cancelled"):
            return "gone", ""
        if st not in FINISHED:
            return "wait", ""
        if not split_dep(d)[0] or st == "done" or not other.get("pr") or d in (t.get("deps_published") or []):
            return "ok", ""
        if not other_store.config().get("wait_workflows", True):
            return "ok", ""
        last = (t.get("deps_checked") or {}).get(d)
        if last and age_minutes(last.get("at")) < 1:
            return last.get("status") or "wait", last.get("note") or ""
        status, note = merge_workflows(other_store.root, other)
        if status == "ok":
            t.setdefault("deps_published", []).append(d)
            (t.get("deps_checked") or {}).pop(d, None)
        else:
            t.setdefault("deps_checked", {})[d] = {"at": iso(), "status": status, "note": note}
        self.store.save_task(t)
        return status, note

    def deps_broken(self, t: dict) -> bool:
        """Зависимость, которая сама не выполнится (снята) или чья публикация упала, — к человеку."""
        found = [(d, *self.dep_status(t, d)) for d in t.get("depends_on") or []]
        gone = [d for d, st, _ in found if st == "gone"]
        failed = [f"{d}: {note}" for d, st, note in found if st == "failed"]
        if gone:
            self.to_human(t, L(f"зависимость снята или не найдена: {', '.join(gone)}",
                               f"dependency cancelled or not found: {', '.join(gone)}"), "deps")
        elif failed:
            self.to_human(t, "; ".join(failed) + L(" — пакет мог не опубликоваться",
                                                   " — the package may not have been published"), "deps")
        return bool(gone or failed)

    def start_plan_check(self, t: dict) -> bool:
        """План готов: сначала его смотрит ревьюер (plan_check в конфиге), пользователь — после."""
        if str(self.cfg.get("plan_check") or "off").lower() == "off":
            return False
        t["plan_check"] = {"phase": "queued", "runs": 0}
        self.set_state(t, "plan_check", L("план готов: ревью плана", "plan ready: plan review"))
        return True

    def plan_checked(self, t: dict, note: str) -> None:
        """Ревью плана закончено (или не удалось): план идёт к пользователю в любом случае."""
        pc = t.setdefault("plan_check", {})
        pc.update(phase="done", note=note)
        pc.pop("pid", None)
        self.set_state(t, "plan_review", L(f"ревью плана: {note}", f"plan review: {note}"))
        self.announce_plan(t, L(f"{t['id']}: план готов к обсуждению — PR #{t['pr']}. Ревью плана: {note}",
                                f"{t['id']}: plan ready — PR #{t['pr']}. Plan review: {note}"),
                           f"plan:check:{pc.get('started_at') or iso()}")

    def adv_plan_check(self, t: dict) -> None:
        """Ревью плана до пользователя. queued → reviewing (ревьюер opencode) → answering (планировщик
        отвечает на замечания, один ход) → plan_review. Советующее: любой сбой ведёт к plan_review."""
        pc = t.setdefault("plan_check", {})
        state = self.gh.pr(t["pr"], "state").get("state")
        if state in ("CLOSED", "MERGED"):
            self.set_state(t, "cancelled", L("PR закрыт на стадии плана", "PR closed at the plan stage"))
            self.emit(t, "cancelled", L(f"{t['id']}: PR с планом закрыт, задача снята",
                                        f"{t['id']}: the plan PR is closed, task cancelled"), key="cancelled")
            return
        e = self.cur(t, "planner")
        path = self.store.plan_review_path(t["id"])
        phase = pc.get("phase") or "queued"
        if phase == "queued":
            if self.sstate(e) == "working":
                return  # планировщик ещё дописывает план: ревьюер прочитал бы незаконченный текст
            path.unlink(missing_ok=True)
            cwd = (e or {}).get("cwd") or (self.sess(e) or {}).get("cwd")
            pid = self.spawn_plan_check(self.store, t, cwd if cwd and Path(cwd).is_dir() else str(self.root))
            if not pid:
                return self.plan_checked(t, L("не удалось запустить ревьюера", "could not start the reviewer"))
            pc.update(phase="reviewing", pid=pid, started_at=iso(), runs=int(pc.get("runs") or 0) + 1)
            return
        if phase == "reviewing":
            res = read_json(path, None)
            if not isinstance(res, dict):
                if pid_alive(int(pc.get("pid") or 0)) and age_minutes(pc.get("started_at")) < 60:
                    return
                return self.plan_checked(t, L("ревьюер не дал ответа", "the reviewer gave no answer"))
            findings = [f for f in res.get("findings") or [] if isinstance(f, dict)]
            if res.get("status") == "error":
                return self.plan_checked(t, L("не удалось — ", "failed — ")
                                         + short_reason(res.get("message") or L("ошибка ревьюера", "reviewer error"), 160))
            if not findings:
                return self.plan_checked(t, L("замечаний нет", "no findings"))
            pc["findings"] = len(findings)
            if self.sstate(e) == "working":
                return
            # отчёт, пришедший во время ревью (дополнение), — не ответ на замечания
            if (self.new_report(t, "planner") or {}).get("status") == "plan_ready":
                t["revising"] = False
            again = int(pc.get("runs") or 0) < int(self.cfg.get("plan_check_rounds") or 1)
            if not self.wake(t, "planner", plan_check_prompt(t, res, again), why="plan_check"):
                return self.plan_checked(t, L(f"замечаний: {len(findings)}, планировщика разбудить не удалось — "
                                              "они в комментарии к PR",
                                              f"findings: {len(findings)}, could not wake the planner — "
                                              "they are in a PR comment"))
            pc.update(phase="answering", asked_at=iso())
            return
        if phase == "answering":
            n = pc.get("findings") or 0
            rep = self.new_report(t, "planner")
            if rep and rep.get("status") == "plan_ready":
                # Отчёт забирает эта стадия, а «revising» снимает только стадия обсуждения плана: так было — планировщика
                # разбудили с дополнением во время ревью плана, флаг остался, и план задачи цели очередь не одобряла.
                t["revising"] = False
                if rep.get("complexity") in ("simple", "complex"):
                    t["complexity"] = rep["complexity"]
                self.save_notes(t, rep)
                if int(pc.get("runs") or 0) < int(self.cfg.get("plan_check_rounds") or 1):
                    pc["phase"] = "queued"  # ревьюер смотрит исправленный план ещё раз
                    return
                return self.plan_checked(t, L(f"замечаний: {n}, планировщик ответил на них в PR",
                                              f"findings: {n}, the planner answered them in the PR"))
            if rep and rep.get("status") in ("error", "blocked"):
                return self.to_human(t, rep.get("summary") or L("планировщик сообщил о проблеме",
                                                                "the planner reported a problem"), "asks")
            wait = float(self.cfg.get("plan_check_wait_minutes") or 20)
            if self.sstate(e) != "working" and not self.fresh(e) and age_minutes(pc.get("asked_at")) > wait:
                return self.plan_checked(t, L(f"замечаний: {n}, планировщик не ответил — они в комментарии к PR",
                                              f"findings: {n}, the planner did not answer — they are in a PR comment"))
            return
        self.plan_checked(t, pc.get("note") or L("завершено", "finished"))

    def read_questions(self, t: dict, pr: dict | None = None) -> list[str]:
        """Открытые вопросы планировщика из плана (раздел «Open questions» описания PR). Запоминаются
        в задаче: по ним панель показывает вопросы вместо кнопки одобрения."""
        try:
            body = (pr if pr is not None and "body" in pr else self.gh.pr(t["pr"], "body")).get("body") or ""
        except AiflowError:
            return t.get("plan_questions") or []  # GitHub не ответил: что знали, то и остаётся
        qs = plan_questions(body)
        if qs:
            t["plan_questions"] = qs
        else:
            t.pop("plan_questions", None)
        return qs

    def note_path_ask(self, t: dict, said: str) -> None:
        """Сессия просит разрешить защищённый путь: запомнить, панель покажет кнопку «Разрешить пути…».
        Пути — из команды `aiflow allow-path <задача> <путь>` и из `…` с косой чертой; пусто — кнопка всё равно будет."""
        if not said or not PATH_ASK_RE.search(said) or DENIED_RE.search(said):
            return
        asked = re.findall(r"allow-path\s+[\w.\-]+\s+[`\"']?([^`\"'\s]+)", said)
        quoted = [re.sub(r"^(\./)+", "", m) for m in re.findall(r"[`\"']([^`\"'\s]+/[^`\"'\s]*)[`\"']", said)]
        asked += [p for p in quoted if p and not p.endswith("/")]  # папку целиком без ** не предлагаем: только файлы
        asked = [p for p in asked if p and "allow-path" not in p]
        t["path_request"] = sorted(set((t.get("path_request") or []) + asked))
        t["path_asked"] = True

    def announce_plan(self, t: dict, text: str, key: str) -> None:
        """Сказать пользователю «план готов». Если в плане ещё нет его дополнения, не говорим: одобрять пока
        нечего, план вот-вот изменится. Скажем, когда планировщик отчитается уже с дополнением (adv_plan_review)."""
        # Так было: план менял .github/, планировщик попросил разрешение в последнем сообщении и отчитался
        # plan_ready. Просьбу искали только у сессии, которая ждёт ответа, и кнопки «Разрешить пути…» не было.
        e = self.cur(t, "planner")
        if e:
            self.note_path_ask(t, last_words(e.get("session_id") or (self.sess(e) or {}).get("sessionId"), 2000))
        waits = unplanned_amendments(t)
        if waits:
            t["plan_owed"] = True
            self.emit(t, "plan_wait", L(f"{t['id']}: план написан, но в нём ещё нет дополнения {amendment_numbers(waits)} — "
                                        "планировщик вносит его. Сообщу, когда план будет готов",
                                        f"{t['id']}: the plan is written, but addition {amendment_numbers(waits)} is not "
                                        "in it yet — the planner is adding it. I will tell you when the plan is ready"),
                      key=key + ":wait")
            return
        t.pop("plan_owed", None)
        self.emit(t, "plan_ready", text + self.questions_note(t), key=key)

    def questions_note(self, t: dict) -> str:
        """Хвост сообщения «план готов»: с открытыми вопросами плана его не одобрить."""
        qs = self.read_questions(t)
        return L(f". У планировщика вопросов к вам: {len(qs)}. Пока вы на них не ответили (в PR или в чате задачи), "
                 "план одобрить нельзя",
                 f". The planner has questions for you: {len(qs)}. Until you answer them (in the PR or in the task "
                 "chat), the plan cannot be approved") if qs else ""

    def adv_plan_review(self, t: dict) -> None:
        pr = self.gh.pr(t["pr"], "state,labels,comments,body")
        if pr.get("state") in ("CLOSED", "MERGED"):
            self.set_state(t, "cancelled", L("PR закрыт на стадии плана", "PR closed at the plan stage"))
            self.emit(t, "cancelled", L(f"{t['id']}: PR с планом закрыт, задача снята",
                                        f"{t['id']}: the plan PR is closed, task cancelled"), key="cancelled")
            return
        labels = {lb.get("name") for lb in pr.get("labels") or []}
        approved = self.cfg["labels"]["approved"] in labels or bool(t.get("plan_approved"))
        qs = self.read_questions(t, pr)
        if "plan_at" not in t:
            # задача начата до того, как очередь стала помнить время отчёта о плане: берём его из последнего отчёта
            last = self.store.report(t["id"]) or {}
            t["plan_at"] = last.get("at") if last.get("role") == "planner" and last.get("status") == "plan_ready" \
                else t.get("state_at") or iso()
        waits = unplanned_amendments(t)
        if not approved and self.auto_approves(t) and not is_direct(t) and not waits:
            approved = self.goal_approve(t, qs)
        if approved and (qs or waits) and not is_direct(t):
            # В плане открытые вопросы к пользователю, или в нём ещё нет его дополнения. Принять одобрение —
            # значит дать планировщику решить самому либо отдать исполнителю план, который сейчас изменится:
            # одобрение снимается, пользователю говорят почему.
            if self.cfg["labels"]["approved"] in labels:
                self.gh.remove_label(t["pr"], self.cfg["labels"]["approved"])
            t["plan_approved"] = False
            t.pop("approve_hold", None)
            if waits:
                why = L(f"в нём ещё нет вашего дополнения {amendment_numbers(waits)}: планировщик вносит его. Одобрите, "
                        "когда придёт сообщение, что план готов",
                        f"your addition {amendment_numbers(waits)} is not in it yet: the planner is adding it. Approve "
                        "when you get the message that the plan is ready")
            else:
                why = L(f"у планировщика вопросов к вам: {len(qs)}. Ответьте в PR #{t['pr']} или в чате задачи; когда "
                        "планировщик внесёт ответы в план, одобрите снова",
                        f"the planner has questions for you: {len(qs)}. Answer in PR #{t['pr']} or in the task chat; "
                        "once the planner puts the answers into the plan, approve it again")
            self.emit(t, "plan_questions", L(f"{t['id']}: план не одобрен — {why}", f"{t['id']}: plan not approved — {why}"),
                      key=f"questions:{iso()[:16]}")
            approved = False
        if approved or is_direct(t):
            # plan_approved и задача без плана в этой стадии — записи старой версии: то же «ждёт исполнителя»
            if not is_direct(t):
                held = t.get("approve_hold")
                # дольше 20 минут не ждём: зависший планировщик не должен держать одобренный план вечно
                if self.sstate(self.cur(t, "planner")) == "working" and not (held and age_minutes(held) > 20):
                    # План одобрили, пока планировщик его дорабатывает (ответ в его чате, комментарий в PR).
                    # Исполнитель, запущенный сейчас, взял бы план, который через минуту изменится: ждём конца хода.
                    if not held:
                        t["approve_hold"] = iso()
                        self.emit(t, "approve_hold", L(f"{t['id']}: план одобрен, но планировщик ещё дорабатывает его — "
                                                       "жду конца его хода",
                                                       f"{t['id']}: plan approved, but the planner is still revising it — "
                                                       "waiting for its turn to end"), key=f"hold:{iso()[:16]}")
                    return
                rep = self.new_report(t, "planner")
                if rep and rep.get("status") == "plan_ready":
                    if rep.get("complexity") in ("simple", "complex"):
                        t["complexity"] = rep["complexity"]
                    self.save_notes(t, rep)
                    if t.pop("approve_hold", None):
                        # одобрен был прежний текст: новый план пользователь ещё не видел
                        self.gh.remove_label(t["pr"], self.cfg["labels"]["approved"])
                        t["plan_approved"] = False
                        t["revising"] = False
                        self.emit(t, "plan_updated", L(f"{t['id']}: план изменён после одобрения — посмотрите и одобрите "
                                                       f"снова, PR #{t['pr']}",
                                                       f"{t['id']}: the plan changed after approval — review it and "
                                                       f"approve again, PR #{t['pr']}"), key=f"plan:{rep['rid']}")
                        return
                t.pop("approve_hold", None)
                t["plan_approved"] = True
                self.settle(t, ("planner",))  # планировщик закончил ход вопросом «одобрите план» — он решён
            self.set_state(t, "approved", L("план одобрен", "plan approved"))
            return
        rep = self.new_report(t, "planner")
        if rep and rep.get("status") == "plan_ready":
            t["revising"] = False
            if rep.get("complexity") in ("simple", "complex"):
                t["complexity"] = rep["complexity"]
            self.save_notes(t, rep)
            if t.get("plan_owed"):
                # «план готов» ещё не говорили: в плане не было дополнения. Теперь оно внесено — говорим
                self.announce_plan(t, L(f"{t['id']}: план готов к обсуждению — PR #{t['pr']}, ваше дополнение в нём",
                                        f"{t['id']}: plan ready — PR #{t['pr']}, your addition is in it"),
                                   f"plan:{rep['rid']}")
            else:
                self.emit(t, "plan_updated", L(f"{t['id']}: план обновлён — PR #{t['pr']}"
                                               + (f". Вопросов к вам осталось: {len(qs)}" if qs else ""),
                                               f"{t['id']}: plan updated — PR #{t['pr']}"
                                               + (f". Questions left for you: {len(qs)}" if qs else "")),
                          key=f"plan:{rep['rid']}")
        seen = parse_iso(t.get("plan_seen_at")) or now()
        fresh = [c for c in pr.get("comments") or []
                 if not any(m in (c.get("body") or "") for m in MARKERS)
                 and (parse_iso(c.get("createdAt")) or seen) > seen]
        e = self.cur(t, "planner")
        if fresh and self.sstate(e) != "working":
            if self.wake(t, "planner", revise_prompt(t, fresh), why="plan_comments"):
                t["plan_seen_at"] = max(c["createdAt"] for c in fresh)
                t["revising"] = True

    GOAL_QUESTION_WAKES = 2  # столько раз будим планировщика задачи цели решить вопросы самому, потом — человек

    def goal_approve(self, t: dict, qs: list[str]) -> bool:
        """План задачи цели: человека нет, одобряет очередь. Вопросы в плане — планировщик решает их сам.
        → True, если план одобрен сейчас."""
        e = self.cur(t, "planner")
        if self.sstate(e) == "working" or t.get("revising"):
            return False  # планировщик дорабатывает план: одобрять будем то, что он отчитает
        if qs:
            wakes = int(t.get("goal_question_wakes") or 0)
            if wakes >= self.GOAL_QUESTION_WAKES:
                if not t.get("goal_questions_left"):
                    t["goal_questions_left"] = True
                    self.to_human(t, L(f"планировщик задачи цели оставил в плане вопросы ({len(qs)}), хотя решить их "
                                       "должен был сам", f"the planner of a goal task left questions in the plan "
                                       f"({len(qs)}) though it had to decide them itself"), "asks")
                return False
            text = (f"Nobody will answer the Open questions of the plan of task {t['id']}: it is a step of the goal "
                    f"{t['goal']}, which runs unattended, and aiflow approves its plan by itself. Decide each question "
                    "yourself: take the option you recommend, record the decision and its reason in \"Options "
                    "considered\", and leave the section \"Open questions\" empty. Update the PR description "
                    f"(gh pr edit {t['pr']} --body-file <file>), then run aiflow report {t['id']} --role planner "
                    f"--status plan_ready --pr {t['pr']} and end your turn. The questions:\n"
                    + "\n".join(f"{i}. {q}" for i, q in enumerate(qs, 1)))
            if self.wake(t, "planner", text, why="goal_questions"):
                t["goal_question_wakes"] = wakes + 1
                t["revising"] = True
            return False
        try:
            approve_plan(self.store, t["id"], self.gh)
        except AiflowError as ex:
            self.store.log(t["id"], {"goal_approve_failed": str(ex)[:300]})
            return False
        t["plan_approved"] = True
        self.emit(t, "goal_plan", L(f"{t['id']}: план одобрен очередью (задача цели {t['goal']}) — PR #{t['pr']}",
                                    f"{t['id']}: plan approved by the queue (a task of the goal {t['goal']}): PR #{t['pr']}"),
                  key=f"goal_approved:{t['pr']}")
        return True

    def adv_approved(self, t: dict) -> None:
        """Ждёт слот исполнителя (запускает schedule). Пока ждёт, PR могли закрыть."""
        if self.deps_broken(t):
            return
        if not t.get("pr"):
            return self.set_state(t, "new", L("нет PR: задача начинается заново", "no PR: the task starts over"))
        self.pr_gone(t)

    def pr_gone(self, t: dict) -> bool:
        """PR задачи смержен (задача закрывается как смерженная) или закрыт (снимается). True — задача закончена."""
        state = self.gh.pr(t["pr"], "state").get("state")
        if state == "MERGED":
            self.finish_merged(t)
        elif state == "CLOSED":
            self.set_state(t, "cancelled", L("PR закрыт", "PR closed"))
            self.emit(t, "cancelled", L(f"{t['id']}: PR #{t['pr']} закрыт, задача снята",
                                        f"{t['id']}: PR #{t['pr']} closed, task cancelled"), key="cancelled")
        return state in ("MERGED", "CLOSED")

    def adv_in_progress(self, t: dict) -> None:
        rep = self.new_report(t, "worker")
        if rep:
            if rep.get("status") == "started":
                self.early_pr(t, rep)  # исполнитель задачи без плана открыл черновой PR и работает дальше
                return
            if rep.get("status") in ("done", "approved", "ready_for_review") and t.get("pr") and not is_interactive(t):
                # Так было: исполнитель сам прогнал aiflow review, ревью одобрило и смержило PR (отчёт approved),
                # а задача оставалась «в реализации». approved и done у задачи с PR не разбирались, ready_for_review
                # отклонялся («PR не открыт»), ход считался законченным без отчёта, и исполнителя будили снова —
                # шесть раз подряд.
                if self.pr_gone(t):
                    return
                if rep.get("status") in ("done", "approved"):
                    rep = {**rep, "status": "ready_for_review"}  # PR ещё открыт: дальше обычное ревью очереди
            if rep.get("status") == "done" and (not t.get("pr") or is_interactive(t)):
                if rep.get("pr") and is_interactive(t):
                    t["pr"] = int(rep["pr"])  # интерактивная сессия оставила PR пользователю: без ревью и мержа
                self.set_state(t, "done", rep.get("summary") or L("выполнено", "done"))
                self.emit(t, "done", L(f"{t['id']}: выполнено — {rep.get('summary') or 'без изменений в репозитории'}",
                                       f"{t['id']}: done — {rep.get('summary') or 'no changes in the repository'}"),
                          key="done")
                return
            if rep.get("status") == "ready_for_review":
                n = t.get("pr") or rep.get("pr")
                if not n:
                    return self.to_human(t, L("worker отчитался ready_for_review без номера PR",
                                              "the worker reported ready_for_review without a PR number"), "report")
                if not self.verify_pr(t, "worker", {**rep, "pr": n}, plan=False):
                    return
                t["pr"] = int(n)
                t["ready_at"] = iso()
                self.set_state(t, "ready", L("реализация готова", "implementation ready"))
                self.emit(t, "ready", L(f"{t['id']}: реализация готова — PR #{t['pr']} в очереди на ревью",
                                        f"{t['id']}: implementation ready — PR #{t['pr']} is queued for review"),
                          key=f"ready:{rep.get('rid')}")
                return
            if rep.get("status") in ("error", "blocked", "limit_reached"):
                return self.to_human(t, rep.get("summary") or f"worker: {rep.get('status')}", "asks")
        self.watch_session(t, "worker", L("сессия worker'а завершилась до готовности PR",
                                          "the worker session ended before the PR was ready"))

    def watch_session(self, t: dict, role: str, dead_reason: str) -> None:
        e = self.cur(t, role)
        st = self.sstate(e)
        if st in ("failed", "stopped"):
            if not self.check_limit(e, t):
                self.lost(t, role, t.get("state", "in_progress"), L(f"сессия {st}", f"session {st}"), dead_reason)
        elif st == "done" and t.get("state") == "in_progress" and is_interactive(t):
            # конец хода интерактивной сессии — её обычное состояние: она ждёт пользователя. Сказать об этом
            # один раз на сессию: дальше пользователь в ней и так работает
            if not self.stopped_by_limit(t, role, e):
                srv = [s["url"] for s in aiflow_serve.view(self.store, t["id"]) if s["alive"]]
                self.emit(t, "needs_input", L(f"{t['id']}: интерактивная сессия ждёт вас — откройте её (панель или "
                                              f"claude attach {e['id']})", f"{t['id']}: the interactive session needs "
                                              f"you — open it (panel or claude attach {e['id']})")
                          + (" · " + ", ".join(srv) if srv else ""), key=f"interactive:{e['id']}")
        elif st == "blocked":
            self.blocked(t, role, e)
        elif st == "done" and age_minutes(t.get("state_at")) > 2 and t.get("state") == "in_progress":
            self.nudge(t, role, "in_progress", L(f"{role} закончил ход без aiflow report",
                                                 f"{role} ended its turn without aiflow report"))
        elif e and st is None and age_minutes(e.get("resumed_at") or e.get("started_at")) > 10:
            self.lost(t, role, t.get("state", "in_progress"), L("сессия пропала", "session gone"),
                      L(f"сессия {role} пропала из claude agents", f"the {role} session is gone from claude agents"))
        elif st == "working":
            self.hung_background(t, role)

    def hung_background(self, t: dict, role: str) -> bool:
        """Сессия «занята», но только потому, что закончила ход и ждёт фоновую команду, а та зависла. Так было в
        жизни: `tools/check.sh` ушёл в фон, vitest не кончался (компонент падал в бесконечный перезапуск), и
        исполнитель ждал уведомления 45 минут, а для очереди задача просто «в работе». Признаки: сессия молчит
        и вывод фоновой команды не меняется дольше background_idle_minutes. Тогда сессия останавливается
        (с ней — её фоновые команды) и продолжается с объяснением; второй раз с той же командой — к человеку.
        True — разобрались (остановили или позвали человека)."""
        limit = float(self.cfg.get("background_idle_minutes", 30) or 0)
        e = self.cur(t, role)
        if not limit or not e or self.fresh(e):
            return False
        uuid = self.session_uuid(e)
        quiet = transcript_age_minutes(uuid)
        if quiet is None or quiet < limit:
            return False
        stuck = []
        for job in pending_background(uuid):
            try:
                written = (time.time() - os.path.getmtime(job["output"])) / 60
            except OSError:
                written = quiet  # файла нет: команда так ничего и не написала
            if written >= limit:
                stuck.append(job)
        if not stuck:
            return False
        job = stuck[-1]
        cmd = " ".join(str(job.get("command") or "").split())
        short = (cmd[:80] + "…") if len(cmd) > 80 else cmd
        handled = t.setdefault("hung_jobs", [])
        if job["id"] in handled or len(handled) >= 3:
            self.to_human(t, L(f"{role} ждёт фоновую команду, которая молчит {int(quiet)} мин: {short or job['id']}",
                               f"{role} waits for a background command that has been silent for {int(quiet)} min: "
                               f"{short or job['id']}"), "stall")
            return True
        handled.append(job["id"])
        if not self.claude.stop(e["id"]):
            self.to_human(t, L(f"{role} ждёт зависшую фоновую команду, а остановить сессию не удалось: {short}",
                               f"{role} waits for a hung background command, and the session could not be stopped: "
                               f"{short}"), "stall")
            return True
        self.sessions.get(e["id"], {})["state"] = "stopped"
        why = (f"your background command {job['id']} had no new output for {int(quiet)} minutes and you were waiting "
               f"for it, so it hung. The queue stopped your session and the command with it. The command: {cmd[:600]}\n"
               f"Its output so far is in {job['output']}. Find why it did not finish (a test that never ends, a "
               "watcher, a prompt waiting for input) and fix the cause if it is in your change. Run long checks "
               "with a time limit, for example `timeout 20m <command>`")
        if not self.wake(t, role, resume_prompt(t, t.get("state", "in_progress"), why, self.cfg["base_branch"]),
                         why="resume"):
            self.to_human(t, L(f"{role} ждал зависшую фоновую команду; сессию остановили, но продолжить не удалось",
                               f"{role} was waiting for a hung background command; the session was stopped, but it "
                               "could not be continued"), "session")
            return True
        self.touch(t, role)
        self.emit(t, "resumed", L(f"{t['id']}: {role} {int(quiet)} мин ждал зависшую фоновую команду ({short}) — "
                                  "сессию остановили и продолжили",
                                  f"{t['id']}: {role} waited {int(quiet)} min for a hung background command ({short}) — "
                                  "the session was stopped and continued"), key=f"hung:{job['id']}")
        return True

    def record_pr_states(self, tasks: list[dict]) -> None:
        """Последнее увиденное состояние PR задачи (pr_state) — для цвета кнопки PR в панели. Берётся из ответа
        prefetch, новых вызовов GitHub нет; пишется только при смене."""
        for t in tasks:
            if not t.get("pr") or t.get("state") in TERMINAL:
                continue
            pr = self.gh.seen(t["pr"])
            if not pr:
                continue
            state = {"MERGED": "merged", "CLOSED": "closed"}.get(pr.get("state") or "")
            if state is None and pr.get("state") == "OPEN":
                state = "draft" if pr.get("isDraft") else "open"
            changed = self.record_lines(t, pr)
            if state and t.get("pr_state") != state:
                t["pr_state"] = state
                changed = True
            if changed:
                self.store.save_task(t)

    @staticmethod
    def lines_known(t: dict) -> bool:
        """У задачи есть итог по строкам её нынешнего PR: числа или пометка «чисел не будет»."""
        pl = t.get("pr_lines") or {}
        return pl.get("pr") == t.get("pr") and ("additions" in pl or bool(pl.get("none")))

    def record_lines(self, t: dict, pr: dict | None) -> bool:
        """Строки смерженного PR (additions, deletions, mergedAt) → t["pr_lines"]. True — поле изменилось."""
        if not pr or pr.get("state") != "MERGED" or not t.get("pr"):
            return False
        add, dele, at = pr.get("additions"), pr.get("deletions"), pr.get("mergedAt")
        if not isinstance(add, int) or not isinstance(dele, int) or not at:
            return False
        new = {"pr": int(t["pr"]), "additions": add, "deletions": dele, "merged_at": at}
        if t.get("pr_lines") == new:
            return False
        t["pr_lines"] = new
        return True

    def backfill_lines(self, tasks: list[dict]) -> None:
        """Строки кода для законченных задач с PR, у которых pr_lines нет: смерженные до появления поля и «done»
        с PR, который пользователь смержил позже. Свой пакетный запрос (до 3 по 20 PR за проход), кэш прохода
        не трогает. Сбой запроса ничего не помечает. Ещё открытый PR спрашивается не чаще раза в час."""
        todo = []
        for t in tasks:
            if t.get("state") not in TERMINAL or not t.get("pr") or self.lines_known(t):
                continue
            pl = t.get("pr_lines") or {}
            if pl.get("pr") == t["pr"] and pl.get("open") and age_minutes(pl.get("at")) < 60:
                continue
            todo.append(t)
        for i in range(0, min(len(todo), 60), 20):
            part = todo[i:i + 20]
            res = self.gh.lines_batch(t["pr"] for t in part)
            if not res:
                return
            for t in part:
                n = int(t["pr"])
                if n not in res:
                    continue
                pr = res[n]
                if pr is None:
                    t["pr_lines"] = {"pr": n, "none": "not_found", "at": iso()}
                elif pr.get("state") == "MERGED":
                    if not self.record_lines(t, pr):
                        continue
                elif pr.get("state") == "CLOSED":
                    t["pr_lines"] = {"pr": n, "none": "closed", "at": iso()}
                else:
                    t["pr_lines"] = {"pr": n, "open": True, "at": iso()}
                self.store.save_task(t)

    def record_ci(self, t: dict, pr: dict) -> None:
        """Сводка CI (ci) и задания по одному (ci_checks, для окна проверок). ci_checks остаётся и после ревью:
        по нему на пройденном шаге рисуется точка CI. Проверок ещё не было — поля нет."""
        rollup = pr.get("statusCheckRollup")
        t["ci"] = ci_summary(rollup, pr.get("headRefOid"))
        if not rollup:  # проверок в этот проход нет: прежние (если были) остаются
            return
        base = self.gh.repo_url()
        t["ci_checks"] = ci_checks(rollup, pr.get("headRefOid"), f"{base}/pull/{t['pr']}/checks" if base else None)

    def adv_ready(self, t: dict) -> None:
        pr = self.gh.pr(t["pr"], "state,headRefOid,statusCheckRollup")
        self.record_ci(t, pr)
        if pr.get("state") == "MERGED":
            self.finish_merged(t)
        elif pr.get("state") == "CLOSED":
            self.set_state(t, "cancelled", L("PR закрыт", "PR closed"))
            self.emit(t, "cancelled", L(f"{t['id']}: PR #{t['pr']} закрыт, задача снята",
                                        f"{t['id']}: PR #{t['pr']} closed, task cancelled"), key="cancelled")
        elif self.review_running(t):
            # Ревью уже идёт: исполнитель запустил его сам (после сбоя не стал ждать, пока его разбудят).
            # Иначе задача числится «ждёт ревью», пока ревьюер работает, и итог раунда разбирать некому.
            locks = self.q.setdefault("review_locks", [])
            if t["id"] not in locks:
                locks.append(t["id"])
            t.pop("review_wait", None)
            self.set_state(t, "in_review", L("ревью запустил исполнитель", "the worker started the review"))

    def review_running(self, t: dict) -> bool:
        """Идёт ли сейчас `aiflow review` этой задачи: он пишет свою фазу в phase.json, пока работает."""
        ph = read_json(self.store.runs / t["id"] / "phase.json", {}) or {}
        return bool(ph) and bool(owner_alive(ph))

    def adv_in_review(self, t: dict) -> None:
        pr = self.gh.pr(t["pr"], "state,labels,headRefOid,statusCheckRollup")
        self.record_ci(t, pr)
        # Шаг доски «Мерж»: ревьюер одобрил ровно этот коммит, и его CI не красный. approved_sha для этого мало:
        # он остаётся и тогда, когда после одобрения упал CI и исполнитель снова правит код.
        t.pop("awaiting_merge", None)
        if pr.get("state") == "MERGED":
            return self.finish_merged(t)
        if pr.get("state") == "CLOSED":
            self.release_lock(t)
            self.set_state(t, "cancelled", L("PR закрыт", "PR closed"))
            self.emit(t, "cancelled", L(f"{t['id']}: PR #{t['pr']} закрыт, задача снята",
                                        f"{t['id']}: PR #{t['pr']} closed, task cancelled"), key="cancelled")
            return
        labels = {lb.get("name") for lb in pr.get("labels") or []}
        self.note_review_round(t)
        if self.watch_auto_review(t):
            return
        rep = self.new_report(t, "worker")
        if rep:
            st = rep.get("status")
            if st != "error":
                t.pop("review_retried", None)  # раунд прошёл: следующий сбой снова повторяется сам
            if st == "approved":
                t["approved_sha"] = pr.get("headRefOid")
                t["approved_at"] = iso()
            elif st == "paused":
                # очередь на паузе: мерж отложен. PR возвращается в очередь ревью на своё место; после паузы
                # исполнителя разбудят снова, и одобренный дифф второй раз не ревьюится
                self.release_lock(t)
                t.pop("approved_sha", None)
                t.pop("approved_at", None)
                if "task_hold" in ((self.store.review(t["id"]) or {}).get("reasons") or []):  # причины — в review.json
                    self.set_state(t, "ready", L("ревью отложено: задача была на паузе", "review postponed: the task was on hold"))
                else:
                    self.set_state(t, "ready", L("ревью отложено: очередь на паузе", "review postponed: queue paused"))
                return
            elif st == "ci_rerun":
                # CI упал на раннере, а не на коде: ревью перезапустило упавшие задания. Исполнителя не будим —
                # PR возвращается в очередь ревью, и следующее ревью дождётся новой сборки
                self.release_lock(t)
                self.set_state(t, "ready", L("CI упал из-за раннера: задания перезапущены, ревью повторится",
                                             "CI failed on the runner: jobs rerun, the review runs again"))
                self.emit(t, "retry", short_reason(rep.get("summary") or "", 300) or L("CI перезапущен", "CI rerun"),
                          key=f"cirerun:{rep.get('rid')}")
                return
            elif st == "error" and not t.get("review_retried"):
                # сбой инструмента (ревьюер не ответил, его прервали выключением), а не кода: один раз
                # повторяем сами, и только второй сбой подряд идёт к человеку
                t["review_retried"] = True
                t.pop("auto_review", None)
                self.release_lock(t)
                self.set_state(t, "ready", L("сбой ревью: повтор", "review failed: retry"))
                self.emit(t, "retry", L(f"{t['id']}: сбой ревью ({short_reason(rep.get('summary') or 'ошибка', 80)}) — "
                                        "повторяю сам",
                                        f"{t['id']}: review failed ({short_reason(rep.get('summary') or 'error', 80)}) — "
                                        "retrying it myself"), key=f"autoretry:{rep.get('rid')}")
                return
            elif st == "no_ci" and self.check_github(force=True):
                # сборок нет из-за сбоя GitHub, а не из-за CI проекта: ревью ждёт конца сбоя на своём месте в очереди
                self.release_lock(t)
                self.set_state(t, "ready", L("ревью отложено: сбой GitHub", "review postponed: GitHub outage"))
                return
            elif st in ("limit_reached", "error", "no_ci", "already_closed", "blocked"):
                action = "ci" if st == "limit_reached" and "CI" in (rep.get("summary") or "") else REVIEW_ACTIONS[st]
                return self.to_human(t, rep.get("summary") or L(f"ревью: {st}", f"review: {st}"), action)
        if self.cfg["labels"]["needs_human"] in labels:
            return self.to_human(t, L("PR помечен needs-human", "the PR has the needs-human label"), "label")
        if t.get("approved_sha") and t["approved_sha"] == pr.get("headRefOid"):
            failed = [c.get("name") or c.get("context") for c in pr.get("statusCheckRollup") or []
                      if (c.get("conclusion") or c.get("state") or "").upper() in ("FAILURE", "ERROR", "TIMED_OUT", "CANCELLED")]
            if not failed:
                t["awaiting_merge"] = True
            if failed and t.get("ci_wake") != pr.get("headRefOid"):
                t["ci_wake"] = pr.get("headRefOid")
                if not self.wake(t, "worker", ci_fix_prompt(t, failed), why="ci"):
                    self.to_human(t, L("после одобрения упал CI, а сессию worker'а не удалось разбудить",
                                       "CI went red after approval, and the worker session could not be woken"), "session")
            elif age_minutes(t.get("approved_at") or t.get("state_at")) > float(
                    self.cfg.get("merge_wait_minutes") or 60):
                # одобрен, но не мержится (автомерж выключен, защита ветки ждёт одобрения): не держим очередь
                # ревью. Когда PR смержат, задача закроется сама из «нужен человек».
                wait = self.cfg.get('merge_wait_minutes') or 60
                self.to_human(t, L(f"PR #{t['pr']} одобрен, но не смержен за {wait} мин",
                                   f"PR #{t['pr']} is approved but not merged within {wait} min"), "merge")
            return
        e = self.cur(t, "worker")
        last_review = (self.store.review(t["id"]) or {}).get("at") or t.get("state_at")
        if self.sstate(e) in ("failed", "stopped"):
            if not self.check_limit(e, t):
                self.lost(t, "worker", "in_review", L(f"сессия {self.sstate(e)}", f"session {self.sstate(e)}"),
                          L("сессия worker'а завершилась во время ревью", "the worker session ended during the review"))
        elif e and self.sstate(e) is None and age_minutes(e.get("resumed_at") or e.get("started_at")) > 10 \
                and age_minutes(last_review) > 10:
            self.lost(t, "worker", "in_review", L("сессия пропала", "session gone"),
                      L("сессия worker'а пропала из claude agents во время ревью",
                        "the worker session is gone from claude agents during the review"))
        elif self.sstate(e) == "done" and age_minutes(last_review) > 5 and age_minutes(t.get("state_at")) > 5:
            self.nudge(t, "worker", "in_review", L("worker закончил ход, не доведя ревью до итогового статуса",
                                                   "the worker ended its turn before the review reached a final status"))
        elif self.sstate(e) == "blocked":
            self.blocked(t, "worker", e)
        elif self.sstate(e) == "working" and not self.fresh(e) and not self.hung_background(t, "worker"):
            # Сессия «занята», но это ещё не значит, что ревью идёт: она могла закончить ход и ждать фоновую
            # команду, которая зависла. Самый долгий честный простой — ожидание CI плюс три попытки ревьюера.
            limit = float(self.cfg.get("ci_timeout_minutes") or 45) + 60
            quiet = [age_minutes(last_review), age_minutes(t.get("state_at"))]
            written = transcript_age_minutes(self.session_uuid(e))
            if written is not None:
                quiet.append(written)
            if min(quiet) > limit:
                self.to_human(t, L(f"ревью не двигается {int(min(quiet))} мин, хотя сессия числится занятой",
                                   f"the review has not moved for {int(min(quiet))} min, though the session is marked busy"),
                              "stall")

    def note_review_round(self, t: dict) -> None:
        """Событие в ленту об итоге захода ревью: красная сборка PR, замечания ревьюера, одобрение. Так было:
        между «план одобрен» и «смержено» лента молчала час и больше, и задача, которая шла по раундам ревью,
        выглядела зависшей. Итог, после которого задача уходит к человеку или ревью повторяется само, пишет
        своё событие (needs_human, retry). Без системного уведомления: от пользователя тут ничего не нужно."""
        rv = self.store.review(t["id"]) or {}
        at, status = rv.get("at"), rv.get("status")
        if not at or not after(at, t.get("state_at")):
            return  # итог прошлого захода в ревью: задача с тех пор возвращалась в очередь
        tid, pr, rnd = t["id"], t.get("pr"), rv.get("round")
        ru, en = (f", раунд {rnd}", f", round {rnd}") if rnd else ("", "")
        if status == "changes_requested":
            comments = [c for c in rv.get("comments") or [] if isinstance(c, dict)]
            blocking = sum(1 for c in comments if c.get("severity") == "blocking")
            text = L(f"{tid}: ревью{ru}: замечаний {len(comments)}, из них блокирующих {blocking} — исполнитель правит",
                     f"{tid}: review{en}: {len(comments)} findings, {blocking} of them blocking — the worker corrects them")
        elif status == "ci_failed":
            failed = ", ".join(str(n) for n in (rv.get("failed") or [])[:3] if n)
            ru, en = (f" ({failed})", f" ({failed})") if failed else ("", "")
            text = L(f"{tid}: сборка PR #{pr} красная{ru} — исполнитель чинит",
                     f"{tid}: the build of PR #{pr} is red{en} — the worker corrects it")
        elif status == "merge_conflict":
            text = L(f"{tid}: PR #{pr} конфликтует с базовой веткой — исполнитель обновляет ветку",
                     f"{tid}: PR #{pr} conflicts with the base branch — the worker updates the branch")
        elif status == "human_input":
            text = L(f"{tid}: в PR #{pr} комментарий человека — исполнитель отвечает на него",
                     f"{tid}: PR #{pr} has a comment from a human — the worker answers it")
        elif status == "approved":
            text = L(f"{tid}: ревьюер одобрил PR #{pr}{ru}", f"{tid}: the reviewer approved PR #{pr}{en}")
        else:
            return
        self.emit(t, "review", text, key=f"review:{at}")

    def adv_needs_human(self, t: dict) -> None:
        if self.continued_by_human(t):
            return
        if not t.get("pr"):
            return
        pr = self.gh.pr(t["pr"], "state,labels")
        if pr.get("state") == "MERGED":
            return self.finish_merged(t)
        labels = {lb.get("name") for lb in pr.get("labels") or []}
        if self.cfg["labels"]["retry"] in labels:
            t["retry_requested"] = True
            self.do_retry(t)

    def add_reviewer_usage(self, t: dict) -> None:
        u = reviewer_usage(self.store, t["id"], step_finder(t))
        if u:
            t.setdefault("usage", {})["reviewer"] = u

    def settle(self, t: dict, roles: tuple = ("planner", "worker")) -> None:
        """Закрыть ожидание сессий, чей вопрос уже никого не ждёт: план одобрен, задача закончена.
        Иначе они остаются в списке «Needs input» у claude agents, пока их хранят. claude stop разговор
        не удаляет: сессию по-прежнему можно открыть и продолжить."""
        for role in roles:
            for e in (t.get("sessions") or {}).get(role) or []:
                if self.sstate(e) == "blocked" and self.claude.stop(e["id"]):
                    self.sessions.get(e["id"], {})["state"] = "stopped"
                    self.store.log(t["id"], {"settled": e["id"]})

    def adv_merged(self, t: dict) -> None:
        self.add_reviewer_usage(t)  # последний раунд ревью заканчивается мержем: забрать его расход до уборки
        self.tell_lost_amendments(t)
        if t.get("cleaned"):
            return
        self.settle(t)
        # Сессии законченной задачи сразу не удаляем: в них ход работы и итог (у задачи без PR — только там),
        # их читают и в них продолжают разговор. claude rm удаляет и рабочую копию, поэтому срок всё же есть.
        days = float(self.cfg.get("session_keep_days") or 0)
        mine = [e["id"] for lst in (t.get("sessions") or {}).values() for e in lst if e["id"] in self.sessions]
        if not mine:
            t["cleaned"] = True  # сессий уже нет (удалены вручную): следить больше не за чем
        elif days > 0 and age_minutes(t.get("state_at")) > days * 24 * 60:
            for sid in mine:
                self.claude.rm(sid)
            t["cleaned"] = True

    adv_done = adv_merged  # задача без PR: итог в событии, в report.json и в её сессии

    def tell_lost_amendments(self, t: dict) -> None:
        """Задача закончилась раньше, чем дошли дополнения: одно событие с их текстами, чтобы они не пропали молча."""
        lost = [a for a in active_amendments(t) if not a.get("delivered_at")]
        if not lost or t.get("amend_lost_told"):
            return
        t["amend_lost_told"] = True
        self.emit(t, "amend_lost", L(f"{t['id']}: задача закончилась раньше, чем дошли дополнения "
                                     f"{', '.join('№' + str(a['n']) for a in lost)} — поставьте их новой задачей",
                                     f"{t['id']}: finished before additions {', '.join('#' + str(a['n']) for a in lost)} "
                                     "reached it — add them as a new task")
                  + " | " + " | ".join(f"№{a['n']}: {short_reason(a.get('text') or '', 300)}" for a in lost))

    def adv_cancelled(self, t: dict) -> None:
        self.tell_lost_amendments(t)
        self.release_lock(t)
        t["cleaned"] = True

    def continued_by_human(self, t: dict) -> bool:
        """Человек ответил сессии напрямую (дал доступ, «всё норм»), и она продолжила работу:
        вернуть задачу в прежнюю стадию без «Повторить»."""
        w = t.get("human_watch") or {}
        role = w.get("role")
        prev = next((h.get("from") for h in reversed(t.get("history") or []) if h.get("to") == "needs_human"), None)
        if not role or STAGE_ROLE.get(prev or "") != role:
            return False
        st = self.sstate(self.cur(t, role))
        rep = self.store.report(t["id"]) or {}
        new_report = rep.get("role") == role and rep.get("rid") not in (None, w.get("report"))
        woke = st == "working" and w.get("seen") != "working"
        if st != w.get("seen"):
            w["seen"] = st
        if not (woke or new_report):
            return False
        if prev == "in_review":
            locks = self.q.setdefault("review_locks", [])
            if t["id"] not in locks:
                if not self.review_free(t, locks):
                    return False  # ревью занято — вернём, когда освободится
                locks.append(t["id"])
        t["human_reason"] = None
        t.pop("human_action", None)
        t.pop("human_watch", None)
        t.pop("auto_resumed", None)
        if t.get("pr"):
            self.gh.remove_label(t["pr"], self.cfg["labels"]["needs_human"])
        self.set_state(t, prev, L("сессия продолжила работу после ответа человека",
                                  "the session went on after the human's reply"))
        label = STAGE_LABEL.get(prev, prev)
        self.emit(t, "continued", L(f"{t['id']}: {role} продолжил работу — задача снова в стадии «{label}»",
                                    f"{t['id']}: {role} went on with the work — the task is back at the stage: {label}"),
                  key=f"continued:{iso()}")
        return True

    def lift_review_limit(self, t: dict) -> None:
        """Повтор после исчерпанного лимита ревью. Так было в жизни: «Повторить» запускал ревью, оно считало те же
        пять раундов из пяти и через минуту возвращало задачу человеку — кнопка ничего не давала. Теперь повтор
        после лимита раундов даёт ещё retry_rounds раундов сверх уже прошедших, а после красного CI подряд
        (max_ci_fixes) начинает счёт заново."""
        rv = self.store.review(t["id"]) or {}
        if rv.get("status") != "limit_reached":
            return
        if rv.get("rounds_done") is None:
            (self.store.runs / t["id"] / "review_state.json").unlink(missing_ok=True)
            return
        more = max(1, int(self.cfg.get("retry_rounds") or 2))
        extra = int(rv["rounds_done"]) + more - int(self.cfg["max_rounds"])
        if extra > int(t.get("extra_rounds") or 0):
            t["extra_rounds"] = extra
            self.emit(t, "retry", L(f"{t['id']}: лимит раундов ревью был исчерпан — повтор даёт ещё {more}",
                                    f"{t['id']}: the review round limit was used up — the retry gives {more} more"),
                      key=f"retry_rounds:{extra}")

    def do_retry(self, t: dict) -> None:
        t["retry_requested"] = False
        self.lift_review_limit(t)
        # Всё, что сессия сообщила до этого момента, человек уже видел. Иначе отчёт об ошибке, записанный,
        # пока задача ждала человека, сработал бы как новый и сразу вернул её в «нужен человек».
        stale = self.store.report(t["id"])
        if stale:
            t["report_seen"] = stale.get("rid")
        reason = t.get("human_reason") or L("нужен человек", "needs you")
        note = t.pop("retry_note", None)
        if note:
            reason += L(f"»; {note}; «продолжай", f'"; {note}; "continue')
        t["human_reason"] = None
        t.pop("human_action", None)
        t.pop("human_watch", None)
        t.pop("deps_checked", None)
        if t.get("pr"):
            self.gh.remove_label(t["pr"], self.cfg["labels"]["needs_human"])
            self.gh.remove_label(t["pr"], self.cfg["labels"]["retry"])
        self.release_lock(t)
        t.pop("auto_resumed", None)
        t.pop("nudged", None)
        t.pop("bounced", None)
        t.pop("limit_hits", None)
        t.pop("api_retries", None)
        t.pop("approved_sha", None)
        t.pop("approved_at", None)
        t.pop("auto_review", None)
        t.pop("review_retried", None)
        # Сначала — та же сессия с её контекстом и рабочим каталогом, в той же стадии.
        prev = next((h.get("from") for h in reversed(t.get("history") or []) if h.get("to") == "needs_human"), None)
        locks = self.q.setdefault("review_locks", [])
        if prev == "in_review" and self.sstate(self.cur(t, "worker")) == "working" and self.review_free(t, locks):
            # Сессия исполнителя не останавливалась и уже ведёт ревью: будить её нечем и незачем.
            # Задача сразу занимает своё место в ревью, а не числится в очереди без него.
            locks.append(t["id"])
            self.touch(t, "worker")
            self.set_state(t, "in_review", L("повтор: сессия уже ведёт ревью", "retry: the session is already running the review"))
            self.emit(t, "retry", L(f"{t['id']}: повтор — сессия уже ведёт ревью",
                                    f"{t['id']}: retry — the session is already running the review"), key=f"retry:{iso()[:16]}")
            return
        if prev == "in_review" and self.cur(t, "worker"):
            # Ревью идёт строго по одному: задача снова встаёт в очередь ревью, и монитор будит
            # эту же сессию worker'а (с её контекстом), когда освободится lock.
            self.set_state(t, "ready", L("повтор: ревью той же сессией", "retry: review by the same session"))
            self.emit(t, "retry", L(f"{t['id']}: повтор — снова в очереди на ревью", f"{t['id']}: retry — back in the review queue"),
                      key=f"retry:{iso()[:16]}")
            return
        if prev in ("planning", "new", None) and self.wait_for_deps(t, L("повтор", "retry")):
            return  # будить планировщика рано: он снова скажет, что ждёт ту задачу
        if t.get("kind") == "goal":
            # цель: исчерпаны круги — ещё столько же; остановилась сессия — та же сессия, иначе итог круга заново
            if t.get("goal_round") and int(t["goal_round"]) >= goal_rounds(t, self.cfg):
                t["goal_extra_rounds"] = int(t.get("goal_extra_rounds") or 0) + goal_rounds({}, self.cfg)
            if prev == "goal_working" and self.try_resume(t, "planner", prev, L(f"повтор после «{reason}»",
                                                                                f'retry after "{reason}"'), auto=False):
                self.set_state(t, prev, L("повтор: та же сессия", "retry: the same session"))
            elif t.get("goal_round") or prev == "goal_waiting":
                self.set_state(t, "goal_waiting", L("повтор: итог круга сессии цели", "retry: the round result to the goal session"))
            else:
                self.set_state(t, "new", L("повтор", "retry"))
            self.emit(t, "retry", L(f"{t['id']}: цель продолжает", f"{t['id']}: the goal goes on"), key=f"retry:{iso()[:16]}")
            return
        role = {"planning": "planner", "discussing": "planner", "in_progress": "worker"}.get(prev or "")
        if role and self.try_resume(t, role, prev, L(f"повтор после «{reason}»", f'retry after "{reason}"'), auto=False):
            self.set_state(t, prev, L("повтор: та же сессия", "retry: the same session"))
            return
        # Сессию не вернуть — новая. Куда встаёт задача:
        #   нет PR                           → new: планировщик (или исполнитель, если задача без плана) с начала;
        #   есть PR, план одобрен или не нужен → approved: новый исполнитель на той же ветке;
        #   есть PR, план ещё не одобрен      → plan_review: ждёт одобрения, как и до сбоя.
        t["retry_pending"] = True
        if not t.get("pr"):
            self.set_state(t, "new", L("повтор", "retry"))
        elif t.get("plan_approved") or is_direct(t) or t.get("route") == "self":
            if t.get("route") == "self":
                t["direct"] = True  # планировщик делал сам и уже открыл PR: новый исполнитель продолжит в нём
            self.set_state(t, "approved", L("повтор: новый исполнитель", "retry: a new worker"))
        else:
            self.set_state(t, "plan_review", L("повтор", "retry"))
        self.emit(t, "retry", L(f"{t['id']}: повтор поставлен в очередь", f"{t['id']}: retry queued"), key=f"retry:{iso()[:16]}")

    def finish_merged(self, t: dict) -> None:
        self.release_lock(t)
        self.set_state(t, "merged")
        t["pr_state"] = "merged"
        if t.get("pr") and not self.lines_known(t):
            pr = self.gh.seen(t["pr"])
            if not pr or pr.get("additions") is None:
                try:
                    pr = self.gh.pr(t["pr"], "state,additions,deletions,mergedAt")
                except AiflowError:
                    pr = None  # не вышло — доберёт backfill_lines
            self.record_lines(t, pr)
        cmds = [str(c) for c in self.cfg.get("after_merge") or [] if str(c).strip()]
        if cmds:
            # запустит run_after_merge, когда до задачи дойдёт черёд; список scripts — метка задачи новой версии
            t["after_merge"] = {"wanted": iso(), "scripts": [
                {"cmd": c, "status": "wait", "code": None, "at": None, "started": None} for c in cmds]}
        self.emit(t, "merged", L(f"{t['id']}: смержено в {self.cfg['base_branch']} — PR #{t['pr']}",
                                 f"{t['id']}: merged into {self.cfg['base_branch']} — PR #{t['pr']}"), key="merged")
        self.adv_merged(t)

    def start_direct(self, t: dict) -> bool:
        """Исполнитель для задачи без плана: сразу делает её по тексту и указаниям планировщика."""
        retry = bool(t.pop("retry_pending", False))
        model, effort = worker_choice(self.cfg, t)
        session = t.get("kind") == "session"
        prompt = (session_prompt if session else direct_prompt)(self.store, t, self.cfg) + launch_amendments(t)
        t.setdefault("comments_seen_at", iso())
        t.setdefault("comments_floor", iso())
        if t.get("pr") and is_interactive(t):
            prompt += (f"\nThe task already has PR #{t['pr']} from the branch ai/{t['id']}: work in this branch "
                       f"(git fetch origin; git switch ai/{t['id']}) and do not open a new PR. Use --pr {t['pr']} in "
                       "the report when the user decides how to finish.")
        elif t.get("pr"):
            prompt += (f"\nThe task already has PR #{t['pr']} from the branch ai/{t['id']}: work in this branch "
                       f"(git fetch origin; git switch ai/{t['id']}). Do not open a new PR. Complete the work and "
                       f"report ready_for_review with --pr {t['pr']}.")
        if retry:
            prompt += ("\nThis is a new attempt after a stop. The last report: "
                       + json.dumps(self.store.report(t["id"]) or {}, ensure_ascii=False))
        if not self.launch(t, "worker", prompt, model=model, effort=effort, agent="session" if session else None):
            if retry:
                t["retry_pending"] = True
            return False
        mark_delivered(t, "launch")
        self.set_state(t, "in_progress")
        return True

    def deps_ok(self, t: dict, by_id: dict[str, dict]) -> bool:
        return all(self.dep_status(t, d, by_id)[0] == "ok" for d in t.get("depends_on") or [])

    def wait_for_deps(self, t: dict, why: str) -> bool:
        """Задача без PR, у которой есть невыполненная зависимость, возвращается в очередь и ждёт её; планировщик
        начнёт заново, когда зависимость смержится. True — вернули. Так было в жизни: зависимость добавили задаче,
        чей планировщик уже остановился как заблокированный; «Повторить» будил ту же сессию, она снова отвечала
        «жду тот PR», и задача возвращалась к человеку, хотя ждать её должна очередь."""
        waits = [d for d in t.get("depends_on") or [] if self.dep_status(t, d)[0] == "wait"]
        if t.get("pr") or not waits:
            return False
        t["human_reason"] = None
        t.pop("human_action", None)
        t.pop("human_watch", None)
        self.set_state(t, "new", L(f"{why}: ждёт {', '.join(waits)}", f"{why}: waits for {', '.join(waits)}"))
        self.settle(t, ("planner",))  # вопрос остановившегося планировщика больше никого не ждёт
        published = any(split_dep(d)[0] for d in waits)
        self.emit(t, "deps", L(f"{t['id']}: ждёт задачу {', '.join(waits)} — начнётся после её мержа"
                               + (" и публикации" if published else ""),
                               f"{t['id']}: waits for the task {', '.join(waits)} — starts after it is merged"
                               + (" and published" if published else "")), key=f"deps_wait:{','.join(waits)}")
        return True

    def schedule(self, tasks: list[dict], reviewable: list[dict] | None = None) -> None:
        """Запустить сессии задач, которым пора, и начать ревью готовых PR. reviewable — чьи PR можно
        ревьюить сейчас; None — всех."""
        by_id = {t["id"]: t for t in tasks}
        conc = int(self.cfg["concurrency"])
        # интерактивная задача ждёт человека, а не модель: слот concurrency не держит
        active = sum(1 for t in tasks if (t.get("state") in IMPLEMENTING or t.get("launching")) and not holds_no_slot(t)
                     and not t.get("hold"))  # задача на паузе слот не держит
        for t in tasks:
            if active >= conc and t.get("kind") not in TALK_KINDS + ("goal",) and not holds_no_slot(t):
                continue
            if t.get("launching") or t.get("hold"):
                continue
            st = t.get("state")
            if st == "new" and self.deps_ok(t, by_id) and t.get("kind") == "goal":
                # сессия цели думает между кругами и ждёт их задачи: слот concurrency не занимает
                model, effort = planner_choice(self.cfg, t, (self.cfg.get("goal_model") or "opus",
                                                             self.cfg.get("goal_effort") or None))
                if self.launch(t, "planner", goal_prompt(self.store, t, self.cfg) + launch_amendments(t),
                               model=model, effort=effort):
                    mark_delivered(t, "launch")
                    self.set_state(t, "goal_working")
                self.store.save_task(t)
                continue
            if st == "new" and self.deps_ok(t, by_id) and t.get("kind") in TALK_KINDS:
                # разговор ждёт человека, а не модель: слот concurrency не занимает
                ask = t.get("kind") == "ask"
                prompt = (ask_prompt if ask else discuss_prompt)(self.store, t, self.cfg) + launch_amendments(t)
                model, effort = planner_choice(self.cfg, t, (
                    self.cfg.get("ask_model" if ask else "discuss_model") or ("sonnet" if ask else "opus"),
                    self.cfg.get("ask_effort" if ask else "discuss_effort") or None))
                ok = self.launch(t, "planner", prompt, model=model, effort=effort)
                if ok:
                    mark_delivered(t, "launch")
                    self.set_state(t, "discussing")
                self.store.save_task(t)
                continue
            if st == "new" and self.deps_ok(t, by_id) and is_direct(t):
                if self.start_direct(t) and not holds_no_slot(t):
                    active += 1
                self.store.save_task(t)
            elif st == "new" and self.deps_ok(t, by_id):
                model, effort = planner_choice(self.cfg, t)
                ok = self.launch(t, "planner", planner_prompt(self.store, t, self.cfg) + launch_amendments(t),
                                 model=model, effort=effort)
                if ok:
                    t.pop("retry_pending", None)
                    mark_delivered(t, "launch")
                    self.set_state(t, "planning")
                    active += 1
                self.store.save_task(t)
            elif st == "approved" and not self.deps_ok(t, by_id):
                pass  # зависимость добавили после плана (задача в соседнем проекте): исполнитель ждёт её
            elif st == "approved" and is_direct(t):
                if self.start_direct(t) and not holds_no_slot(t):
                    active += 1
                self.store.save_task(t)
            elif st == "approved":
                retry = bool(t.pop("retry_pending", False))
                model, effort = worker_choice(self.cfg, t)
                t.setdefault("comments_floor", iso())
                ok = self.launch(t, "worker", worker_prompt(self.store, t, self.cfg, retry=retry) + launch_amendments(t),
                                 model=model, effort=effort)
                if ok:
                    mark_delivered(t, "launch")
                    self.set_state(t, "in_progress")
                    active += 0 if holds_no_slot(t) else 1
                elif retry:
                    t["retry_pending"] = True
                self.store.save_task(t)
        self.schedule_reviews(tasks if reviewable is None else reviewable, by_id)

    def changed_files(self, t: dict) -> set[str] | None:
        """Файлы PR задачи (с кэшем по коммиту); None — узнать не удалось."""
        try:
            sha = self.gh.pr(t["pr"], "headRefOid").get("headRefOid")
        except AiflowError:
            return None
        cached = t.get("files_cache") or {}
        if sha and cached.get("sha") == sha:
            return set(cached.get("files") or [])
        files = self.gh.pr_files(t["pr"])
        if files is not None and sha:
            t["files_cache"] = {"sha": sha, "files": sorted(files)}
        return files

    def shared_files_in_turn(self) -> bool:
        """PR с общими файлами ревьюятся по одному (review_shared_files: in_turn), а не одновременно."""
        return self.cfg.get("review_shared_files") == "in_turn"

    def review_free(self, t: dict, locks: list[str], waiting: tuple = ()) -> bool:
        """Можно ли взять PR на ревью сейчас. Свободно — да. Иначе — если есть место (review_concurrency).
        При review_shared_files: in_turn ещё и только если у PR нет общих файлов ни с PR на ревью, ни с теми,
        кто ждёт в очереди раньше него: такие PR не конфликтуют при мерже, а порядок очереди сохраняется.
        По умолчанию общие файлы ревью не держат. Так было в жизни: PR 17 минут ждал, пока чужой PR с общими
        файлами пройдёт три раунда, — а потом всё равно вливал базовую ветку и ждал CI. Одновременное ревью
        стоит того же слияния после мержа первого, но ревьюер к этому времени уже отработал."""
        others = [self.by_id[i] for i in locks if i in self.by_id and i != t["id"]] + list(waiting)
        if not others:
            return True
        if len(locks) >= max(1, int(self.cfg.get("review_concurrency") or 1)):
            return False
        if not self.shared_files_in_turn():
            return True
        mine = self.changed_files(t)
        if mine is None:
            return False  # не знаем файлов — считаем, что пересекаются
        for o in others:
            theirs = self.changed_files(o) if o.get("pr") else None
            if theirs is None or mine & theirs:
                return False
        return True

    def review_blocker(self, t: dict, locks: list[str], waiting: tuple = ()) -> str | None:
        """Задача, из-за общих файлов с которой PR ждёт ревью, хотя место есть. Места нет — None."""
        if len(locks) >= max(1, int(self.cfg.get("review_concurrency") or 1)) or not self.shared_files_in_turn():
            return None
        mine = self.changed_files(t)
        for o in [self.by_id[i] for i in locks if i in self.by_id and i != t["id"]] + list(waiting):
            theirs = self.changed_files(o) if o.get("pr") else None
            if mine is None or theirs is None or mine & theirs:
                return o["id"]
        return None

    def schedule_reviews(self, tasks: list[dict], by_id: dict[str, dict]) -> None:
        """Очередь ревью: по порядку готовности, до review_concurrency сразу (при review_shared_files:
        in_turn одновременно — только PR без общих файлов)."""
        locks = self.q["review_locks"] = [i for i in self.q.get("review_locks") or []
                                          if (by_id.get(i) or {}).get("state") == "in_review"]
        limit = max(1, int(self.cfg.get("review_concurrency") or 1))
        ready = sorted((t for t in tasks if t.get("state") == "ready" and not t.get("hold")), key=lambda t: t.get("ready_at") or "")
        skipped: list[dict] = []
        for t in ready:
            if len(locks) >= limit:
                break
            if self.sstate(self.cur(t, "worker")) == "working" or not self.review_free(t, locks, tuple(skipped)):
                # сессия ещё не закончила ход либо PR пересекается с идущим ревью: панель скажет, кого он ждёт
                wait = self.review_blocker(t, locks, tuple(skipped))
                if t.get("review_wait") != wait:
                    t["review_wait"] = wait
                    self.store.save_task(t)
                skipped.append(t)
                continue
            woke = self.start_auto_review(t) or self.wake_for_review(t, review_prompt(t, self.cfg), "review")
            if woke:
                t.pop("review_wait", None)
                locks.append(t["id"])
                if not t.get("auto_review"):
                    self.touch(t, "worker")
                self.set_state(t, "in_review")
            else:
                skipped.append(t)
            self.store.save_task(t)

    def wake_for_review(self, t: dict, prompt: str, why: str) -> bool:
        """Разбудить исполнителя на ревью; не вышло — запустить нового с контекстом задачи."""
        if self.wake(t, "worker", prompt, why=why):
            return True
        model, effort = worker_choice(self.cfg, t)
        if not self.launch(t, "worker", prompt + "\n\nTask context: " + worker_prompt(self.store, t, self.cfg),
                           model=model, effort=effort):
            return False
        e = self.cur(t, "worker")
        if e:
            e["why"] = why
        return True

    def start_auto_review(self, t: dict) -> bool:
        """Запустить aiflow review самому, не будя модель. Только когда ветка PR не отстаёт от базовой:
        тогда rebase и прогон тестов перед ревью не нужны (CI их и так гоняет), и ход исполнителя сводится
        к одной команде. Отстаёт или не удалось узнать — будим исполнителя, как раньше."""
        if not self.cfg.get("auto_review", True):
            return False
        e = self.cur(t, "worker")
        cwd = (e or {}).get("cwd") or (self.sess(e) or {}).get("cwd")
        if not cwd or not Path(cwd).is_dir():
            return False  # ревью читает код из рабочей копии задачи
        try:
            head = self.gh.pr(t["pr"], "headRefOid").get("headRefOid")
        except AiflowError:
            return False
        if not head or self.gh.behind(self.cfg["base_branch"], head) != 0:
            return False
        pid = self.spawn_review(self.store, t, cwd)
        if not pid:
            return False
        t["auto_review"] = {"pid": pid, "at": iso(), "head": head}
        self.store.log(t["id"], {"auto_review": t["auto_review"]})
        return True

    def watch_auto_review(self, t: dict) -> bool:
        """Ревью, запущенное самим aiflow. True — оно ещё идёт или его итог только что разобран."""
        info = t.get("auto_review")
        if not info:
            return False
        rv = self.store.review(t["id"]) or {}
        finished = after(rv.get("at"), info.get("at")) or (rv.get("at") == info.get("at") and rv.get("status"))
        if not finished:
            if owner_alive(info) or age_minutes(info.get("at")) < 1:
                return True  # идёт: сессия исполнителя при этом простаивает, и это нормально
            t.pop("auto_review", None)  # процесс исчез без результата — пусть ревью ведёт исполнитель
            self.store.log(t["id"], {"auto_review_lost": info})
            if not self.wake_for_review(t, review_prompt(t, self.cfg), "review"):
                self.to_human(t, L("ревью не запустилось, а исполнителя не удалось разбудить",
                                   "the review did not start, and the worker could not be woken"), "session")
            else:
                self.touch(t, "worker")
            return True
        t.pop("auto_review", None)
        status = rv.get("status")
        if status in ("changes_requested", "ci_failed", "merge_conflict", "human_input"):
            # нужна работа модели: будим исполнителя с готовым результатом, дальше цикл ведёт он
            why = {"ci_failed": "ci", "merge_conflict": "conflict"}.get(status, "review_fix")
            if self.wake_for_review(t, review_result_prompt(self.store, t, self.cfg, status), why):
                self.touch(t, "worker")
            else:
                self.to_human(t, L(f"ревью: {status}, а исполнителя не удалось разбудить",
                                   f"review: {status}, and the worker could not be woken"), "session")
            return True
        return False  # итоговые статусы пришли отчётом — их разберёт обычная ветка

    def sync_search_guard(self, tasks: list[dict]) -> None:
        """Список сессий задач для хука поиска (scripts/search_guard.py): ~/.aiflow/guard/<id разговора>.json.
        Хук срабатывает во всех сессиях Claude Code на машине и по этому списку узнаёт основную сессию задачи
        aiflow, режим (search_guard: note или deny) и корень рабочей копии, вне которого сессии писать нельзя.
        Файлы законченных задач убираются."""
        folder = aiflow_home() / "guard"
        mine = str(self.store.root)
        mode = guard_mode(self.cfg)
        tests = test_command(self.cfg)
        want: dict[str, dict] = {}
        # список нужен всегда: по нему же хук не даёт сессии задачи писать вне её рабочей копии (write_fence.py)
        for t in tasks:
            if t.get("state") in TERMINAL:
                continue
            for role in ("planner", "worker"):
                entry = self.cur(t, role)
                sid = self.session_uuid(entry)
                if sid and re.fullmatch(r"[0-9A-Za-z-]{8,64}", sid):
                    root = (entry or {}).get("cwd") or (self.sess(entry) or {}).get("cwd") or mine
                    want[sid] = {"project": mine, "task": t["id"], "role": role, "mode": mode,
                                 "explorer": explorer_mode(self.cfg), "root": str(root)}
                    if tests:
                        want[sid]["test_command"] = tests
        try:
            have = {p.stem: read_json(p, {}) or {} for p in folder.glob("*.json")} if folder.is_dir() else {}
            for sid, info in have.items():
                if info.get("project") == mine and sid not in want:
                    (folder / f"{sid}.json").unlink(missing_ok=True)
                    (folder / f"{sid}.count").unlink(missing_ok=True)
            for sid, info in want.items():
                if have.get(sid) != info:
                    folder.mkdir(parents=True, exist_ok=True)
                    write_json(folder / f"{sid}.json", info)
        except OSError:
            pass  # список — подсказка хуку: без него работа идёт как раньше

    def collect_usage(self, tasks: list[dict]) -> None:
        for t in tasks:
            if t.get("cleaned"):
                continue
            entries = sorted(((e.get("started_at") or "", role, e) for role, lst in (t.get("sessions") or {}).items()
                              for e in lst if e.get("session_id")), key=lambda x: x[0])
            seen: set[str] = set()
            counted: set[str] = set()
            step = step_finder(t)  # на каком шаге доски задача была в момент цикла: циклы раскладываются по шагам
            for _, role, e in entries:  # по времени: общая история достаётся сессии, где она появилась
                if e["session_id"] in counted:
                    continue  # одна сессия в двух ролях (планировщик сделал задачу сам): считаем один раз
                counted.add(e["session_id"])
                u = transcript_usage(e["session_id"], seen, step)
                if u:
                    t.setdefault("usage", {})[e["session_id"]] = {"role": role, **u}
            self.add_reviewer_usage(t)
            self.store.save_task(t)

    def check_batch_done(self, tasks: list[dict]) -> None:
        live = [t for t in tasks if t.get("state") not in TERMINAL and t.get("state") not in ("needs_human", "answered")
                and t.get("kind") not in TALK_KINDS + ("session",)]
        merged_unannounced = [t for t in tasks if t.get("state") in FINISHED and not t.get("batch_announced")]
        if not live and merged_unannounced:
            for t in merged_unannounced:
                t["batch_announced"] = True
                self.store.save_task(t)
            human = [t["id"] for t in tasks if t.get("state") == "needs_human"]
            n_merged = sum(1 for t in merged_unannounced if t.get("state") == "merged")
            parts = [L(f"смержено {n_merged}", f"merged {n_merged}")] if n_merged else []
            if len(merged_unannounced) > n_merged:
                n_done = len(merged_unannounced) - n_merged
                parts.append(L(f"выполнено без PR {n_done}", f"done without a PR {n_done}"))
            text = L("пачка завершена: ", "batch finished: ") + ", ".join(parts)
            if human:
                text += L(f", ждут вас: {', '.join(human)}", f", need you: {', '.join(human)}")
            self.emit(None, "batch_done", text)
