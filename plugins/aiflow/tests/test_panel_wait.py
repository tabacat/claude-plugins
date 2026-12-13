"""Панель узнаёт об изменении очереди сразу (долгий опрос /api/wait), а не через 5 секунд своего опроса."""
from __future__ import annotations

import json
import threading
import time
import unittest
import urllib.request

import helpers  # noqa: F401  (путь к scripts/)
import aiflow_service as svc
import aiflow_ui


class WaitChanged(unittest.TestCase):
    def test_returns_at_once_after_changed_from_another_thread(self):
        gen = svc.wait_changed(-1, 0)
        threading.Timer(0.2, svc.changed).start()
        started = time.time()
        self.assertNotEqual(svc.wait_changed(gen, 10), gen)
        self.assertLess(time.time() - started, 3)

    def test_returns_after_timeout_without_change(self):
        gen = svc.wait_changed(-1, 0)
        started = time.time()
        self.assertEqual(svc.wait_changed(gen, 0.3), gen)
        self.assertGreaterEqual(time.time() - started, 0.25)

    def test_toasts_flush_wakes_the_panel_before_showing(self):
        from unittest import mock
        gen = svc.wait_changed(-1, 0)
        seen = []
        with mock.patch.object(svc.aiflow, "show_toasts", lambda items: seen.append(svc.wait_changed(gen, 0))):
            t = svc.Toasts()
            t.items = [{"text": "x", "at": time.time()}]
            t.flush()
        self.assertEqual(len(seen), 1)
        self.assertNotEqual(seen[0], gen)  # к показу уведомления счётчик уже сдвинут


class WaitEndpoint(unittest.TestCase):
    def setUp(self):
        self.srv, self.url = aiflow_ui.start_server(lambda: [], 0, threading.Event())
        self.url = f"http://127.0.0.1:{self.srv.server_address[1]}/"
        self.addCleanup(self.srv.shutdown)
        self.addCleanup(self.srv.server_close)

    def get(self, path: str) -> dict:
        with urllib.request.urlopen(self.url + path, timeout=10) as r:
            return json.loads(r.read())

    def test_without_gen_returns_at_once(self):
        started = time.time()
        self.assertIn("gen", self.get("api/wait"))
        self.assertLess(time.time() - started, 2)

    def test_with_current_gen_returns_new_gen_after_change(self):
        gen = self.get("api/wait")["gen"]
        threading.Timer(0.3, svc.changed).start()
        started = time.time()
        self.assertNotEqual(self.get(f"api/wait?gen={gen}")["gen"], gen)
        self.assertLess(time.time() - started, 5)


if __name__ == "__main__":
    unittest.main()
