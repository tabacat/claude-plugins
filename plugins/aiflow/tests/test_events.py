"""Внешние события → сессия задачи (aiflow_events): маршрут, повторы, POST /api/notify и aiflow notify."""
from __future__ import annotations

import contextlib
import io
import json
import socket
import threading
import time
import unittest
import unittest.mock
import urllib.error
import urllib.request
from types import SimpleNamespace

from helpers import ProjectCase, aiflow

import aiflow_events as events
import aiflow_serve
import aiflow_service as svc


class Events(ProjectCase):
    def setUp(self):
        super().setUp()
        self.home = self.tmp / "home"

    def submit(self, **ev):
        return events.submit([str(self.root)], {"text": "сделай кнопку синей", **ev}, self.home)

    def test_task_branch_path_and_port_find_their_task(self):
        for tid in ("a", "b", "c", "d"):
            self.add(tid, kind="session")
        aiflow.write_json(aiflow_serve.serve_path(self.store, "d"), {"web": {"port": 5190}})
        self.assertEqual(self.submit(task="a")["task"], "a")
        self.assertEqual(self.submit(branch="ai/b")["task"], "b")
        self.assertEqual(self.submit(path=str(self.root / ".claude" / "worktrees" / "c" / "src"))["task"], "c")
        self.assertEqual(self.submit(port=5190)["task"], "d")
        self.assertFalse(self.submit(port=5191)["ok"])  # интерактивных четыре — гадать не из чего

    def test_single_interactive_task_is_the_fallback(self):
        self.add("live", kind="session")
        self.add("plain")
        self.assertEqual(self.submit(port=1234)["task"], "live")
        self.assertFalse(self.submit(port=1234, fallback=False)["ok"])
        self.assertFalse(self.submit(task="nope")["ok"])  # названная задача не подменяется другой

    def test_event_older_than_the_task_or_a_finished_task_gets_nothing(self):
        self.add("live", kind="session")
        self.assertFalse(self.submit(task="live", created=(time.time() - 3600) * 1000)["ok"])
        self.assertFalse(self.submit(task="live", created="2020-01-01T00:00:00+00:00")["ok"])
        self.patch("live", state="done")
        self.assertFalse(self.submit(task="live")["ok"])

    def test_repeat_of_a_key_is_not_delivered(self):
        self.add("live", kind="session")
        self.assertTrue(self.submit(task="live", source="ci", key="run-1")["ok"])
        self.assertTrue(self.submit(task="live", source="ci", key="run-1")["duplicate"])
        self.assertNotIn("duplicate", self.submit(task="live", source="lint", key="run-1"))
        self.tick()
        self.assertEqual([a["source"] for a in self.task("live")["amendments"]], ["ci", "lint"])

    def test_event_reaches_a_working_session_through_the_hook(self):
        self.add("live", kind="session")
        self.tick()
        self.submit(task="live", source="ci")
        self.tick()
        t = self.task("live")
        inbox = self.home / "inbox" / f"uuid-{self.sid('live', 'worker')}.json"
        self.assertIn("сделай кнопку синей", aiflow.read_json(inbox)["text"])
        self.assertIsNone(t["amendments"][0]["delivered_at"])

    def test_old_seen_file_of_agentation_is_kept(self):
        aiflow.write_json(self.home / "agentation.json", {"seen": {"a:A1": "2026-12-02T00:00:00+00:00"}})
        svc._migrate_seen()
        self.assertTrue(events.was_seen(self.home, "agentation:a:A1"))
        self.assertFalse((self.home / "agentation.json").exists())


class Endpoint(ProjectCase):
    def setUp(self):
        super().setUp()
        svc.register(self.root)
        self.add("live", kind="session")
        with socket.socket() as s:
            s.bind(("127.0.0.1", 0))
            self.port = s.getsockname()[1]
        import aiflow_ui
        self.wake = threading.Event()
        self.srv, _ = aiflow_ui.start_server(lambda: [self.store], self.port, self.wake, service=True)
        self.addCleanup(self.srv.server_close)
        self.addCleanup(self.srv.shutdown)

    def post(self, query: str, body, headers=None):
        req = urllib.request.Request(f"http://127.0.0.1:{self.port}/api/notify{query}", method="POST",
                                     data=json.dumps(body).encode("utf-8"),
                                     headers={"Content-Type": "application/json", **(headers or {})})
        try:
            with urllib.request.urlopen(req, timeout=10) as r:
                return r.status, json.loads(r.read()), r.headers
        except urllib.error.HTTPError as e:
            return e.code, json.loads(e.read() or b"{}"), e.headers

    def test_event_with_the_token_wakes_the_service(self):
        code, data, headers = self.post("", {"text": "проверь", "task": "live"}, {"X-Aiflow-Token": svc.notify_token()})
        self.assertEqual(code, 200)
        self.assertEqual(data["results"][0]["task"], "live")
        self.assertTrue(self.wake.is_set())
        self.assertEqual(headers["Access-Control-Allow-Origin"], "*")

    def test_without_the_notify_token_it_is_forbidden(self):
        self.assertEqual(self.post("", {"text": "x"})[0], 403)
        self.assertEqual(self.post("", {"text": "x"}, {"X-Aiflow-Token": svc.panel_token()})[0], 403)

    def test_webhook_of_a_source_with_the_token_in_the_address(self):
        body = {"event": "annotation.add", "url": "http://localhost:5175/", "timestamp": time.time() * 1000,
                "annotation": {"id": "A9", "comment": "шрифт крупнее", "timestamp": (time.time() + 1) * 1000}}
        with unittest.mock.patch("aiflow_agentation._get", side_effect=OSError("no agentation server")):
            code, data, _ = self.post(f"?source=agentation&token={svc.notify_token()}", body)
        self.assertEqual(code, 200)
        self.assertEqual(data["results"][0]["task"], "live")

    def test_cors_preflight(self):
        req = urllib.request.Request(f"http://127.0.0.1:{self.port}/api/notify", method="OPTIONS")
        with urllib.request.urlopen(req, timeout=10) as r:
            self.assertEqual(r.status, 204)
            self.assertIn("POST", r.headers["Access-Control-Allow-Methods"])


class NotifyCli(ProjectCase):
    def test_without_the_service_it_delivers_here(self):
        svc.register(self.root)
        self.add("live", kind="session")
        args = SimpleNamespace(text=["тест", "упал"], file=None, task="live", project=None, path=None, port=None,
                               branch=None, source="ci", key=None, no_fallback=False)
        out = io.StringIO()
        # без службы команда сама делает проход очереди — здесь он с подделками claude и gh
        with contextlib.redirect_stdout(out), unittest.mock.patch.object(svc, "panel_url", return_value=""),                 unittest.mock.patch.object(aiflow, "run_tick_now", lambda store: self.tick()):
            self.assertEqual(aiflow.cmd_notify(args, self.root), 0)
        self.assertIn("live", out.getvalue())
        self.assertEqual(self.task("live")["amendments"][0]["text"], "тест упал")


if __name__ == "__main__":
    unittest.main()
