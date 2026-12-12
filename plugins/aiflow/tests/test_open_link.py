"""Ссылка на сессию задачи: помощник, вывод aiflow enqueue с ожиданием сессии, open_url в статусе и снимке."""
from __future__ import annotations

import argparse
import contextlib
import io
import json
import time
import unittest.mock

from helpers import ProjectCase

import aiflow
import aiflow_actions as act
import aiflow_service as svc
import aiflow_view

BASE = "http://127.0.0.1:8765/"


class OpenLinkTests(ProjectCase):
    def setUp(self):
        super().setUp()
        self.key = svc.project_key(self.root)
        self.hurried: list[tuple] = []
        # адрес aiflow:// не зарегистрирован, если тест не скажет иначе: на машине разработчика он есть в реестре
        patcher = unittest.mock.patch.object(svc, "protocol_registered", return_value=False)
        self.registered = patcher.start()
        self.addCleanup(patcher.stop)

    def start_session(self, tid: str) -> None:
        t = self.store.task(tid)
        t["sessions"] = {"planner": [{"id": f"bg-{tid}"}]}
        self.store.save_task(t)

    def fake_action(self, start=()):
        def action(base, name, tid, project, **extra):
            self.hurried.append((base, name, project))
            for i in start:
                self.start_session(i)
            return True, "", {"ok": True}
        return action

    def enqueue(self, items, url=BASE, start=(), **more) -> str:
        path = self.tmp / "tasks.json"
        path.write_text(json.dumps(items, ensure_ascii=False), encoding="utf-8")
        out = io.StringIO()
        args = argparse.Namespace(file=str(path), separate=True, project=None, then=None, **more)
        with contextlib.redirect_stdout(out), \
                unittest.mock.patch.object(svc, "panel_url", return_value=url), \
                unittest.mock.patch.object(svc, "panel_action", self.fake_action(start)), \
                unittest.mock.patch.object(aiflow, "ENQUEUE_WAIT_SECONDS", 0.05):
            aiflow.cmd_enqueue(args, self.root)
        return out.getvalue()

    def test_helper_builds_the_link_and_encodes_values(self):
        with unittest.mock.patch.object(svc, "panel_url", return_value=BASE):
            self.assertEqual(svc.task_open_url("k1", "fix-x"), BASE + "#open=fix-x&project=k1")
            self.assertEqual(svc.task_open_url("a b", "t&1"), BASE + "#open=t%261&project=a+b")
        with unittest.mock.patch.object(svc, "panel_url", return_value=""):
            self.assertEqual(svc.task_open_url("k1", "x"), "")
        self.assertEqual(svc.task_open_url("k1", "x", base=""), "")

    def test_registered_protocol_gives_an_app_link(self):
        # ссылка http://…/#open=… открывалась вкладкой браузера; aiflow://open открывает сессию службой
        self.registered.return_value = True
        self.assertEqual(svc.task_open_url("a b", "t&1", BASE), "aiflow://open?id=t%261&project=a+b")
        self.assertEqual(svc.task_open_url("k1", "x", BASE, app=False), BASE + "#open=x&project=k1")
        self.assertEqual(svc.task_open_url("k1", "x", ""), "")  # служба не запущена: ссылки нет
        self.add("t1")
        with unittest.mock.patch.object(svc, "panel_url", return_value=BASE):
            task = aiflow_view.build_state(self.store)["tasks"][0]
        self.assertEqual(task["open_url"], svc.task_open_url(self.key, "t1", BASE, app=True))
        self.assertTrue(task["open_url"].startswith("aiflow://open?id=t1&project="))

    def test_link_with_a_fragment_skips_the_installed_app_shortcut(self):
        # ярлык PWA не передаёт #open=…: панель не узнала бы, какую сессию ждать
        import aiflow_tray
        started: list[str] = []
        with unittest.mock.patch.object(aiflow_tray, "installed_app", return_value=self.tmp / "aiflow.lnk"), \
                unittest.mock.patch.object(svc.os, "startfile", started.append, create=True), \
                unittest.mock.patch.object(svc, "_browser", return_value=["browser"]), \
                unittest.mock.patch.object(svc.subprocess, "Popen") as popen:
            svc.open_window(BASE + "#open=a&project=p1")
            self.assertEqual(started, [])
            self.assertIn(f"--app={BASE}#open=a&project=p1", popen.call_args[0][0])
            svc.open_window(BASE)
            self.assertEqual(started, [str(self.tmp / "aiflow.lnk")])

    def test_enqueue_prints_a_link_line_per_task_and_keeps_the_summary(self):
        out = self.enqueue([{"id": "a", "text": "A"}, {"id": "b", "text": "B"}], start=("a", "b"))
        self.assertIn("В очереди: 2 — a, b", out)
        for i in ("a", "b"):
            self.assertIn(f"  {i}: {svc.task_open_url(self.key, i, BASE)} (сессия запущена)", out)
        self.assertEqual([h[1:] for h in self.hurried], [("tick", self.key)])

    def test_enqueue_without_a_panel_has_no_link_lines_and_no_hurry(self):
        out = self.enqueue([{"id": "a", "text": "A"}], url="")
        self.assertNotIn("#open=", out)
        self.assertEqual(self.hurried, [])

    def test_session_that_never_starts_gives_up_after_the_limit(self):
        t0 = time.monotonic()
        out = self.enqueue([{"id": "a", "text": "A"}])
        self.assertLess(time.monotonic() - t0, 5)
        self.assertIn("(сессия запустится позже)", out)

    def test_blocked_task_is_not_waited_for(self):
        self.add("base")
        self.enqueue([{"id": "late", "text": "L", "depends_on": ["base"]}])  # в пачке с ограничением 0.05 с
        t0 = time.monotonic()
        started = aiflow.wait_planner_sessions(self.root, ["late"], limit=30, poll=5)
        self.assertEqual(started, set())
        self.assertLess(time.monotonic() - t0, 2)

    def test_held_task_is_not_waited_for(self):
        self.add("h", hold={"reason": "x"})
        t0 = time.monotonic()
        self.assertEqual(aiflow.wait_planner_sessions(self.root, ["h"], limit=30, poll=5), set())
        self.assertLess(time.monotonic() - t0, 2)

    def test_full_queue_is_not_waited_for(self):
        self.set_config(concurrency=1)
        self.add("busy", state="in_progress")
        self.add("next")
        talk = self.add("chat", kind="discuss")
        t0 = time.monotonic()
        self.assertEqual(aiflow.wait_planner_sessions(self.root, ["next"], limit=30, poll=5), set())
        self.assertLess(time.monotonic() - t0, 2)
        # разговор слота не требует: его ждём, пока не кончится лимит
        sleeps: list[float] = []
        clock = iter([0, 0, 100])
        aiflow.wait_planner_sessions(self.root, [talk["id"]], limit=30, poll=5, sleep=sleeps.append, clock=lambda: next(clock))
        self.assertEqual(len(sleeps), 1)

    def test_task_that_takes_the_last_slot_keeps_being_waited_for(self):
        self.set_config(concurrency=1)
        self.add("mine", launching=True)  # сессия запускается в последний свободный слот
        sleeps: list[float] = []
        clock = iter([0, 0, 100])
        aiflow.wait_planner_sessions(self.root, ["mine"], limit=30, poll=5, sleep=sleeps.append, clock=lambda: next(clock))
        self.assertEqual(len(sleeps), 1)
        # слот занят другой задачей, своя не запускается: не ждём
        self.add("other", state="in_progress")
        self.add("queued")
        self.assertEqual(aiflow.wait_planner_sessions(self.root, ["queued"], limit=30, poll=5), set())

    def test_wait_returns_at_once_when_the_session_exists(self):
        self.add("s")
        self.start_session("s")
        sleeps: list[float] = []
        self.assertEqual(aiflow.wait_planner_sessions(self.root, ["s"], limit=30, poll=5, sleep=sleeps.append), {"s"})
        self.assertEqual(sleeps, [])

    def test_no_wait_does_not_hurry_and_does_not_wait(self):
        out = self.enqueue([{"id": "a", "text": "A"}], no_wait=True)
        self.assertEqual(self.hurried, [])
        self.assertIn("(сессия запустится позже)", out)

    def test_split_of_and_goal_print_no_links(self):
        self.add("parent")
        out = self.enqueue([{"id": "part", "text": "P"}], split_of="parent")
        self.assertNotIn("#open=", out)
        self.assertEqual(self.hurried, [])

    def test_status_state_has_open_url_only_with_a_port(self):
        self.add("t1")
        with unittest.mock.patch.object(svc, "panel_url", return_value=BASE):
            task = aiflow_view.build_state(self.store)["tasks"][0]
        self.assertEqual(task["open_url"], BASE + f"#open=t1&project={self.key}")
        with unittest.mock.patch.object(svc, "panel_url", return_value=""):
            self.assertIsNone(aiflow_view.build_state(self.store)["tasks"][0]["open_url"])

    def test_remote_snapshot_drops_open_url(self):
        self.add("t1")
        with unittest.mock.patch.object(svc, "panel_url", return_value=BASE):
            state = aiflow_view.build_state(self.store)
        self.assertIn("open_url", state["tasks"][0])
        self.assertNotIn("open_url", act.sanitize(state, self.root)["tasks"][0])


if __name__ == "__main__":
    unittest.main()
