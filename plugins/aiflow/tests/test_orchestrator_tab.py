"""«Дать задачу»: вкладка чата координатора. Новый чат не ищет вкладку прежнего с тем же заголовком."""
from __future__ import annotations

import threading
import unittest

from helpers import ProjectCase

import aiflow_actions as act
import aiflow_service as svc
import aiflow_ui


class OrchestratorTabTests(ProjectCase):
    def setUp(self):
        super().setUp()
        self.key = svc.project_key(self.root)
        self.actions = act.Actions(lambda: {self.key: self.store}, threading.Event())
        self.calls = []
        real_open, real_term = act.aiflow.open_orchestrator, aiflow_ui.open_terminal
        self.addCleanup(setattr, act.aiflow, "open_orchestrator", real_open)
        self.addCleanup(setattr, aiflow_ui, "open_terminal", real_term)
        aiflow_ui.open_terminal = lambda root, sid, title=None, **kw: self.calls.append((sid, kw)) or "tab"

    def open(self, started: bool):
        act.aiflow.open_orchestrator = lambda store: ("s1", started)
        return self.actions.run({"action": "open_orchestrator", "project": self.key}, origin="panel")

    def test_new_chat_opens_a_new_tab(self):
        code, data = self.open(started=True)
        self.assertEqual((code, data["started"]), (200, True))
        self.assertEqual(self.calls, [("s1", {"exact": True, "reuse": False})])

    def test_running_chat_reuses_its_tab(self):
        self.open(started=False)
        self.assertEqual(self.calls, [("s1", {"exact": True, "reuse": True})])


if __name__ == "__main__":
    unittest.main()
