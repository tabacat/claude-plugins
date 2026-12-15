"""Общее для тестов aiflow: подделки `claude` и `gh`, временный проект, сдвиг времени.

Тесты не запускают ни Claude Code, ни GitHub: Dispatcher получает подделки через конструктор.
Запуск: python -m unittest discover -s plugins/aiflow/tests
"""
from __future__ import annotations

import datetime as dt
import os
import shutil
import subprocess
import sys
import tempfile
import time
import unittest
from pathlib import Path
from types import SimpleNamespace

sys.path.insert(0, str(Path(__file__).resolve().parent.parent / "scripts"))
# Тесты проверяют русские тексты интерфейса; английские — отдельные тесты (test_lang.py) с AIFLOW_LANG=en.
os.environ["AIFLOW_LANG"] = "ru"
import aiflow  # noqa: E402

# Тесты не доходят до настоящих claude, gh и opencode: для них этих программ нет, как на машине CI.
# Так было: тест команды запускал настоящий проход очереди, на машине разработчика с claude в PATH проходил,
# а в CI падал («claude не найден в PATH») — и base-ветка краснела уже после мержа. Теперь такой тест
# падает одинаково везде. Тесту нужен инструмент — он подменяет его сам: подделки Dispatcher (ProjectCase.tick),
# mock.patch на shutil.which или на вызов.
REAL_TOOLS = {"claude", "gh", "opencode", "opencode-cli"}


def _tool_name(cmd) -> str:
    """Имя программы из команды: первый аргумент списка или первое слово строки, без папки и расширения."""
    line = isinstance(cmd, (str, bytes))  # строка — командная строка для оболочки либо путь к программе
    if not isinstance(cmd, (str, bytes, os.PathLike)):
        cmd = cmd[0] if cmd else ""
    first = os.fsdecode(cmd).strip()
    if line and first.startswith('"') and first.count('"') > 1:
        first = first.split('"')[1]
    elif line and not os.path.exists(first):
        first = first.split(" ")[0]
    name = first.replace("\\", "/").rsplit("/", 1)[-1].lower()
    return name.rsplit(".", 1)[0] if name.endswith((".exe", ".cmd", ".bat")) else name


_which = shutil.which
_Popen = subprocess.Popen


def _which_without_real_tools(cmd, *args, **kw):
    return None if _tool_name(cmd) in REAL_TOOLS else _which(cmd, *args, **kw)


class _PopenWithoutRealTools(_Popen):
    def __init__(self, args, *rest, **kw):
        name = _tool_name(args)
        if name in REAL_TOOLS:
            raise FileNotFoundError(f"тест запускает настоящий {name}: подмените его (см. tests/helpers.py, REAL_TOOLS)")
        super().__init__(args, *rest, **kw)


shutil.which = _which_without_real_tools
subprocess.Popen = _PopenWithoutRealTools

PLAN ="<!-- ai-plan v1 -->\n## Цель и границы\nплан"


def ago(minutes: float) -> str:
    return aiflow.iso(aiflow.now() - dt.timedelta(minutes=minutes))


class FakeClaude:
    """Фоновые сессии: launch создаёт работающую, resume будит по sessionId."""

    def __init__(self):
        self.sessions: dict[str, dict] = {}
        self.launched: list[dict] = []
        self.resumed: list[dict] = []
        self.removed: list[str] = []
        self.stopped: list[str] = []
        self.log_text = ""
        self.fail_launch = False
        self.fail_resume = False
        self.fork_on_resume = False  # живую сессию claude --resume --bg не продолжает, а копирует
        self.attached_ids: set[str] = set()  # сессии, открытые во вкладке терминала (claude attach)

    def agents(self) -> dict:
        return {k: dict(v) for k, v in self.sessions.items()}

    def launch(self, agent, name, prompt, **kw):
        if self.fail_launch:
            return None, "launch failed"
        sid = f"s{len(self.sessions) + 1}"
        self.sessions[sid] = {"id": sid, "name": name, "state": "working", "sessionId": f"uuid-{sid}",
                              "updatedAt": aiflow.iso()}
        self.launched.append({"agent": agent, "name": name, "prompt": prompt, "sid": sid, **kw})
        return sid, ""

    def resume(self, session_id, prompt, mode=None, cwd=None, model=None, effort=None, window=0, name=None):
        if self.fail_resume:
            return None, "resume failed"
        for sid, s in list(self.sessions.items()):
            if s["sessionId"] == session_id:
                if self.fork_on_resume and s.get("pid"):
                    sid = f"s{len(self.sessions) + 1}"
                    s = self.sessions[sid] = {**s, "id": sid, "sessionId": f"uuid-{sid}", "pid": 9000 + len(self.sessions)}
                s["state"] = "working"
                self.resumed.append({"sid": sid, "prompt": prompt, "model": model, "effort": effort})
                return sid, ""
        return None, "no such session"

    def logs(self, sid):
        return self.log_text

    def stop(self, sid):
        if sid in self.sessions:
            self.sessions[sid]["state"] = "stopped"
            self.sessions[sid].pop("pid", None)
            self.stopped.append(sid)
        return True

    def rm(self, sid):
        self.removed.append(sid)
        return True

    def attached(self, sid):
        return sid in self.attached_ids

    def finish_turn(self, sid: str, state: str = "done", minutes_ago: float = 0) -> None:
        self.sessions[sid].update(state=state, updatedAt=ago(minutes_ago))


class FakeGH:
    """PR в памяти в том виде, в каком их отдаёт gh pr view --json."""

    def __init__(self):
        self.prs: dict[int, dict] = {}
        self.files: dict[int, set | None] = {}
        self.push_run: dict | None = None
        self.runs: list[dict] = []  # push_runs: последний прогон каждого workflow, запускаемого на push
        self.runs_down = False  # gh run list не ответил
        self.infra: str | None = None
        self.infra_names: list[str] = []  # infra_jobs: задания, упавшие без шага (пока infra задан)
        self.runner_state = None
        self.outage_state: list | None = []  # сбой GitHub по githubstatus.com; None — статус не прочитать
        self.calls: list[tuple] = []
        self.batches: list[list[int]] = []  # запросы добора строк (lines_batch)
        self.down = False  # GitHub не отвечает
        self.call_rc = 0  # код возврата gh-вызовов через call()
        self.behind_by: int | None = None  # на сколько ветки PR отстают от базовой; None — неизвестно
        self.reruns: list = []  # сборки, упавшие задания которых перезапущены
        self.rerun_ok = True
        self.fail_log = "FAIL Tests.Login_is_limited"

    def add_pr(self, n: int, tid: str, *, body: str = PLAN, draft: bool = False, state: str = "OPEN",
               branch: str | None = None, files=()) -> dict:
        self.prs[n] = {"state": state, "isDraft": draft, "headRefName": branch or f"ai/{tid}", "headRefOid": f"sha{n}",
                       "body": body, "labels": [], "comments": [], "statusCheckRollup": []}
        self.files[n] = set(files)
        return self.prs[n]

    def prefetch(self, numbers) -> None:
        pass

    def forget(self, n) -> None:
        pass

    def lines_batch(self, numbers):
        """Пакетный запрос добора строк: {номер: PR} или {номер: None} (нет такого PR); при сбое — пусто."""
        nums = sorted({int(n) for n in numbers})
        self.batches.append(nums)
        return {} if self.down else {n: self.prs.get(n) for n in nums}

    def seen(self, n):
        return None if self.down else self.prs.get(int(n))

    def pr(self, n, fields):
        if self.down or int(n) not in self.prs:
            raise aiflow.AiflowError(f"gh pr view {n}: нет ответа")
        return self.prs[int(n)]

    def pr_files(self, n):
        return self.files.get(int(n))

    def behind(self, base, head):
        return self.behind_by

    def add_label(self, n, label):
        self.prs[int(n)]["labels"].append({"name": label})

    def remove_label(self, n, label):
        pr = self.prs[int(n)]
        pr["labels"] = [x for x in pr["labels"] if x["name"] != label]

    def call(self, *args, timeout=60):
        self.calls.append(args)
        return SimpleNamespace(returncode=self.call_rc, stdout="", stderr="gh failed" if self.call_rc else "")

    def push_runs(self, branch):
        """Последние push-прогоны по workflow'ам (как gh.push_runs); None — gh не ответил."""
        self.calls.append(("run", "list", branch))
        return None if self.runs_down else self.runs

    def last_push_run(self, branch, runs=None):
        return self.push_run

    def rerun_failed(self, run_id):
        if self.rerun_ok:
            self.reruns.append(run_id)
        return self.rerun_ok

    def failed_log(self, run_id, budget=3000):
        return self.fail_log

    def outage(self):
        self.calls.append(("outage",))
        return self.outage_state

    def runners(self):
        return self.runner_state  # None — самохостящихся раннеров нет; (онлайн, [офлайн])

    def infra_failure(self, run_id):
        return self.infra  # None — упал код; строка — раннер или сеть

    def infra_jobs(self, run_id):
        self.calls.append(("infra_jobs", run_id))
        return list(self.infra_names) if self.infra else None  # имена заданий без раннера

    def repo_url(self):
        return "https://example.test/o/r"

    def labels(self, n) -> set:
        return {x["name"] for x in self.prs[int(n)]["labels"]}


class ProjectCase(unittest.TestCase):
    """Временный проект с .aiflow/config.json и подделками вместо claude и gh."""

    config: dict = {}

    def set_config(self, **values) -> None:
        """Поменять настройки проекта, не трогая остальные."""
        path = self.root / ".aiflow" / "config.json"
        aiflow.write_json(path, {**(aiflow.read_json(path, {}) or {}), **values})

    def setUp(self):
        self.tmp = Path(tempfile.mkdtemp(prefix="aiflow-test-"))
        self.addCleanup(shutil.rmtree, self.tmp, ignore_errors=True)
        self.root = self.tmp / "repo"
        (self.root / ".aiflow").mkdir(parents=True)
        self._env = {k: os.environ.get(k) for k in ("AIFLOW_HOME", "CLAUDE_CONFIG_DIR")}
        os.environ["AIFLOW_HOME"] = str(self.tmp / "home")
        os.environ["CLAUDE_CONFIG_DIR"] = str(self.tmp / "claude")
        self.addCleanup(self._restore_env)
        self.store = aiflow.Store(self.root)
        aiflow.write_json(self.root / ".aiflow" / "config.json", {"watch_integration": True, "plan_check": "off", "base_fix": "off", **self.config})
        aiflow._BASE_SEEN[(str(self.root), "master")] = (time.time(), True)  # без git ls-remote
        self.claude = FakeClaude()
        self.gh = FakeGH()
        self.spawned: list[dict] = []  # запуски aiflow review самим aiflow
        self.spawn_pid: int | None = os.getpid()
        self.plan_checks: list[dict] = []  # запуски aiflow review-plan
        self.setups: list[dict] = []  # запуски aiflow setup-worktree
        self.drops: list[dict] = []  # запуски aiflow drop-worktree
        self.after_merges: list[str] = []  # запуски aiflow after-merge
        self.tabs: list[dict] = []  # вкладки терминала, открытые для сессий задач

    def _restore_env(self):
        for k, v in self._env.items():
            if v is None:
                os.environ.pop(k, None)
            else:
                os.environ[k] = v

    # -- действия
    def add(self, tid: str, **fields) -> dict:
        t = aiflow.normalize_task({"id": tid, "text": f"сделать {tid}", **{k: v for k, v in fields.items()
                                                                          if k in ("depends_on", "kind", "complexity")}})
        t.update({k: v for k, v in fields.items() if k not in ("depends_on", "kind", "complexity")})
        self.store.save_task(t)
        return t

    def spawn(self, store, t, cwd):
        self.spawned.append({"task": t["id"], "pr": t["pr"], "cwd": cwd})
        return self.spawn_pid

    def spawn_plan(self, store, t, cwd):
        self.plan_checks.append({"task": t["id"], "pr": t["pr"], "cwd": cwd})
        return self.spawn_pid

    def spawn_setup(self, store, t, cwd):
        self.setups.append({"task": t["id"], "cwd": cwd})
        return self.spawn_pid

    def open_tab(self, root, t, sid):
        self.tabs.append({"task": t["id"], "sid": sid})

    def spawn_drop(self, store, t, path):
        self.drops.append({"task": t["id"], "dir": path})
        return self.spawn_pid

    def spawn_after_merge(self, store, t):
        self.after_merges.append(t["id"])
        return self.spawn_pid

    def tick(self) -> list[dict]:
        return aiflow.Dispatcher(self.store, self.claude, self.gh, spawn_review=self.spawn,
                                 spawn_plan_check=self.spawn_plan, spawn_setup=self.spawn_setup,
                                 spawn_drop=self.spawn_drop, open_tab=self.open_tab,
                                 spawn_after_merge=self.spawn_after_merge).tick()

    def report(self, tid: str, role: str, status: str, pr: int | None = None, **kw) -> None:
        aiflow.write_report(self.root, tid, role, status, pr, kw.get("summary", ""), kw.get("details", ""),
                            kw.get("complexity"))

    def task(self, tid: str) -> dict:
        return self.store.task(tid)

    def state(self, tid: str) -> str:
        return self.task(tid)["state"]

    def patch(self, tid: str, **fields) -> None:
        t = self.task(tid)
        t.update(fields)
        self.store.save_task(t)

    def sid(self, tid: str, role: str) -> str:
        return self.task(tid)["sessions"][role][-1]["id"]

    def age(self, tid: str, minutes: float, role: str | None = None) -> None:
        """Состарить задачу (и последнюю сессию роли): отсчёты «закончил ход» и «только что разбудили»."""
        t = self.task(tid)
        t["state_at"] = ago(minutes)
        for lst in (t.get("sessions") or {}).values():
            for e in lst:
                if e.get("resumed_at"):
                    e["resumed_at"] = ago(minutes)
        self.store.save_task(t)
        if role:
            self.claude.sessions[self.sid(tid, role)]["updatedAt"] = ago(minutes)

    def kinds(self, events: list[dict]) -> list[str]:
        return [e["kind"] for e in events]

    # -- готовые положения
    def to_plan_review(self, tid: str, pr: int, files=()) -> None:
        """Задача с планом, который ждёт одобрения."""
        self.add(tid)
        self.tick()
        self.gh.add_pr(pr, tid, files=files)
        self.report(tid, "planner", "plan_ready", pr, complexity="complex")
        self.claude.finish_turn(self.sid(tid, "planner"))
        self.tick()

    def to_ready(self, tid: str, pr: int, files=(), ready_minutes_ago: float = 0) -> None:
        """Задача, PR которой ждёт очереди ревью (исполнитель закончил ход)."""
        t = self.add(tid)
        self.gh.add_pr(pr, tid, files=files)
        self.claude.sessions[f"w-{tid}"] = {"id": f"w-{tid}", "name": f"worker: {tid}", "state": "done",
                                            "sessionId": f"uuid-w-{tid}", "updatedAt": aiflow.iso()}
        t.update(state="ready", pr=pr, plan_approved=True, ready_at=ago(ready_minutes_ago),
                 comments_seen_at=aiflow.iso(), comments_floor=aiflow.iso(),
                 sessions={"planner": [], "worker": [{"id": f"w-{tid}", "name": f"worker: {tid}",
                                                      "session_id": f"uuid-w-{tid}", "started_at": ago(30)}]})
        self.store.save_task(t)
