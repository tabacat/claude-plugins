"""Статистика по дням для графиков панели (aiflow_view.build_daily, /api/daily)."""
from __future__ import annotations

import datetime as dt
import json
import os
import threading
import urllib.request
from unittest import mock

from helpers import ProjectCase, aiflow

import aiflow_view


def at(days_ago: int, hour: int = 12) -> str:
    """Время days_ago дней назад в полдень по местному времени — в UTC, как пишет Claude Code."""
    local = dt.datetime.now().astimezone().replace(hour=hour, minute=0, second=0, microsecond=0) - dt.timedelta(days=days_ago)
    return local.astimezone(dt.timezone.utc).isoformat().replace("+00:00", "Z")


def message(mid: str, when: str, model: str = "claude-sonnet-5-5", inp: int = 1000, out: int = 500) -> str:
    return json.dumps({"type": "assistant", "timestamp": when, "message": {
        "id": mid, "model": model, "role": "assistant", "content": [],
        "usage": {"input_tokens": inp, "output_tokens": out, "cache_read_input_tokens": 0,
                  "cache_creation_input_tokens": 0}}})


class Daily(ProjectCase):
    def setUp(self):
        super().setUp()
        self.claude_dir = self.root.parent / "claude-home"
        p = mock.patch.dict(os.environ, {"CLAUDE_CONFIG_DIR": str(self.claude_dir)})
        p.start()
        self.addCleanup(p.stop)

    def transcript(self, sid: str, *lines: str) -> None:
        f = self.claude_dir / "projects" / "C--repo" / f"{sid}.jsonl"
        f.parent.mkdir(parents=True, exist_ok=True)
        f.write_text("\n".join(lines) + "\n", encoding="utf-8")

    def row(self, d: dict, days_ago: int) -> dict:
        want = (dt.datetime.now().astimezone().date() - dt.timedelta(days=days_ago)).isoformat()
        return next(r for r in d["rows"] if r["date"] == want)

    def test_tasks_cost_and_tokens_by_day(self):
        self.add("a")
        self.add("b")
        self.add("q", kind="ask")  # вопрос — не задача: в счёт задач не идёт
        self.patch("a", created_at=at(2), state="merged",
                   history=[{"at": at(2), "to": "planning"}, {"at": at(1), "to": "merged"}],
                   sessions={"planner": [{"id": "p", "session_id": "s-plan"}],
                             "worker": [{"id": "w", "session_id": "s-work"}, {"id": "w2", "session_id": "s-work2"}]})
        self.patch("b", created_at=at(1), state="cancelled", history=[{"at": at(0), "to": "cancelled"}])
        self.transcript("s-plan", message("m1", at(2)))
        self.transcript("s-work", message("m2", at(1), inp=2000, out=1000))
        # возобновлённая сессия копирует историю прошлой: m2 не считается дважды
        self.transcript("s-work2", message("m2", at(1), inp=2000, out=1000), message("m3", at(0), inp=10, out=10))
        aiflow.write_json(aiflow.state_dir(self.root) / "a" / "reviewer.json",
                          {"runs": [{"at": at(1), "model": "opencode/x", "input": 300, "output": 30, "cache_write": 0, "cost": 0.5}]})
        d = aiflow_view.build_daily(self.store, 7)
        self.assertEqual(len(d["rows"]), 7)
        two, one, today = self.row(d, 2), self.row(d, 1), self.row(d, 0)
        self.assertEqual((two["created"], one["created"], today["created"]), (1, 1, 0))
        self.assertEqual((one["finished"], today["cancelled"]), (1, 1))
        self.assertEqual(two["tokens"]["planner"], 1500)
        self.assertEqual(one["tokens"]["worker"], 3000)
        self.assertEqual(today["tokens"]["worker"], 20)
        self.assertEqual(one["tokens"]["reviewer"], 330)
        self.assertEqual(one["cost"]["reviewer"], 0.5)  # цену ревьюера считает opencode
        self.assertGreater(one["cost"]["worker"], 0)
        self.assertEqual(sum(r["created"] for r in d["rows"]), 2)

    def finished_task(self, tid: str, days_ago: int, usage: dict, **extra) -> None:
        self.add(tid, **({"kind": extra.pop("kind")} if "kind" in extra else {}))
        self.patch(tid, state=extra.pop("state", "merged"), history=[{"at": at(days_ago), "to": extra.get("to", "merged")}],
                   usage=usage)

    def test_finished_tokens_by_role(self):
        tok = lambda i, o, c=0: {"input": i, "output": o, "cache_read": 5, "cache_write": c}  # noqa: E731
        self.finished_task("a", 1, {
            "s1": {"role": "planner", **tok(100, 10, 5)},
            "s2": {"role": "worker", "models": {"m": tok(1000, 100), "n": tok(10, 1)}},
            "reviewer": {"role": "reviewer", "models": {"o": tok(300, 30)}}})
        self.finished_task("b", 1, {"s3": {"role": "session", **tok(50, 5)}})
        self.finished_task("c", 2, {"s4": {"role": "worker", **tok(7000, 0)}})  # другой день
        self.finished_task("d", 1, {"s5": {"role": "worker", **tok(9000, 0)}}, state="cancelled", to="cancelled")
        self.finished_task("q", 1, {"s6": {"role": "worker", **tok(9000, 0)}}, kind="ask")
        d = aiflow_view.build_daily(self.store, 7)
        one = self.row(d, 1)
        self.assertEqual(one["finished"], 2)
        self.assertEqual(one["finished_tokens"], {"planner": 115, "worker": 1111 + 55, "reviewer": 330})
        self.assertEqual(self.row(d, 2)["finished_tokens"]["worker"], 7000)
        from aiflow_usage import task_tokens, task_tokens_by_role
        t = self.task("a")
        self.assertEqual(sum(task_tokens_by_role(t).values()), task_tokens(t))

    def test_lines_by_the_day_of_the_merge(self):
        lines = lambda n, a, d, day: {"pr": n, "additions": a, "deletions": d, "merged_at": at(day)}  # noqa: E731
        self.add("a")
        self.patch("a", pr=7, state="merged", pr_lines=lines(7, 10, 4, 1))
        self.add("b")
        self.patch("b", pr=8, state="merged", pr_lines=lines(8, 5, 1, 1))
        self.add("c")
        self.patch("c", pr=9, state="merged", pr_lines=lines(3, 100, 100, 1))  # чужой PR: не считается
        self.add("d")
        self.patch("d", pr=10, state="done", pr_lines={"pr": 10, "none": "closed", "at": at(1)})
        self.add("e")
        self.patch("e", pr=11, state="merged", pr_lines=lines(11, 7, 7, 40))  # вне периода
        self.add("q", kind="ask")  # вопрос, чей PR смержен: его строки считаются
        self.patch("q", pr=12, state="merged", pr_lines=lines(12, 9, 9, 1))
        d = aiflow_view.build_daily(self.store, 7)
        self.assertEqual(self.row(d, 1)["lines"], {"added": 24, "deleted": 14, "prs": 3})
        self.assertEqual(self.row(d, 0)["lines"], {"added": 0, "deleted": 0, "prs": 0})
        self.assertEqual(sum(r["lines"]["prs"] for r in d["rows"]), 3)

    def test_the_panel_sums_the_projects(self):
        self.add("a")
        self.patch("a", created_at=at(0), state="merged", history=[{"at": at(0), "to": "merged"}], pr=7,
                   pr_lines={"pr": 7, "additions": 3, "deletions": 1, "merged_at": at(0)},
                   usage={"s": {"role": "worker", "input": 40, "output": 2, "cache_write": 0}})
        other = self.root.parent / "other"
        import shutil
        shutil.copytree(self.root, other)
        second = aiflow.Store(other)
        import aiflow_ui
        srv, _ = aiflow_ui.start_server(lambda: [self.store, second], 0, threading.Event(), service=False)
        self.addCleanup(srv.server_close)
        self.addCleanup(srv.shutdown)
        base = f"http://127.0.0.1:{srv.server_address[1]}/api/daily?days=3"
        with urllib.request.urlopen(base, timeout=30) as r:
            d = json.loads(r.read())
        self.assertEqual(len(d["rows"]), 3)
        self.assertEqual(d["rows"][-1]["created"], 2)
        self.assertEqual(d["rows"][-1]["finished_tokens"]["worker"], 84)
        self.assertEqual(len(d["projects"]), 2)
        key = d["projects"][0]["key"]
        with urllib.request.urlopen(base + "&project=" + key, timeout=30) as r:
            one = json.loads(r.read())["rows"][-1]
        self.assertEqual((one["created"], one["finished_tokens"]["worker"]), (1, 42))
        self.assertEqual(d["rows"][-1]["lines"], {"added": 6, "deleted": 2, "prs": 2})
        self.assertEqual(one["lines"], {"added": 3, "deleted": 1, "prs": 1})
