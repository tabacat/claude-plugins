"""Сессии в состоянии панели не отстают от прохода очереди: тост «план готов» и «Ждут вас» приходят вместе."""
from __future__ import annotations

import time
import unittest
from unittest import mock

from helpers import ProjectCase

import aiflow
import aiflow_tools
import aiflow_ui


class PanelSessions(ProjectCase):
    def setUp(self):
        super().setUp()
        aiflow_tools._AGENTS.clear()
        self.addCleanup(aiflow_tools._AGENTS.clear)
        # планировщик закончил план: очередь уже перевела задачу на одобрение и показала тост
        self.add("a", state="plan_review", sessions={"planner": [{"id": "s1", "session_id": "u1"}]})
        self.cache = aiflow_ui._Cache(self.store)
        # панель запомнила планировщика работающим
        self.cache.sessions, self.cache.loaded = {"s1": {"id": "s1", "state": "working"}}, True
        self.cache.sessions_at = time.time() - 5

    def needs(self) -> str | None:
        return next(t for t in self.cache.state()["tasks"] if t["id"] == "a")["needs"]

    def test_sessions_read_by_the_queue_pass_reach_the_panel_at_once(self):
        with mock.patch.object(aiflow_tools.Claude, "__init__", lambda self, root: self.__dict__.update(root=root, bin="claude", env={})), \
                mock.patch.object(aiflow_tools, "run", return_value=mock.Mock(
                    returncode=0, stdout='[{"id": "s1", "state": "done"}]', stderr="")):
            aiflow_tools.Claude(self.root).agents()  # проход очереди
        with mock.patch.object(aiflow, "Claude") as claude:
            self.assertEqual(self.needs(), "обсудить и одобрить план")
        claude.assert_not_called()  # своего `claude agents` панели не понадобилось

    def test_stale_sessions_are_refreshed_before_the_answer(self):
        self.cache.sessions_at = time.time() - self.cache.SESSIONS_TTL - 1
        fake = mock.Mock()
        fake.return_value.agents.side_effect = lambda: time.sleep(0.2) or {"s1": {"id": "s1", "state": "done"}}
        with mock.patch.object(aiflow, "Claude", fake), mock.patch.object(aiflow, "GH", **{"return_value.repo_url.return_value": ""}):
            self.assertEqual(self.needs(), "обсудить и одобрить план")

    def test_first_load_does_not_wait(self):
        cache = aiflow_ui._Cache(self.store)
        fake = mock.Mock()
        fake.return_value.agents.side_effect = lambda: time.sleep(1) or {}
        with mock.patch.object(aiflow, "Claude", fake), mock.patch.object(aiflow, "GH", **{"return_value.repo_url.return_value": ""}):
            started = time.time()
            self.assertTrue(cache.state()["sessions_loading"])
            self.assertLess(time.time() - started, 0.5)
            cache.done.wait(5)


if __name__ == "__main__":
    unittest.main()
