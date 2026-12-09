"""Системные уведомления и панель: задачей занялись в панели — её уведомления не показываются и убираются."""
from __future__ import annotations

import threading
import unittest
from unittest import mock

from helpers import ProjectCase

import aiflow
import aiflow_actions as act
import aiflow_service as svc


def item(task, project="p1"):
    return {"title": "aiflow", "text": f"{task}: план готов", "link": None, "actions": [], "loud": True,
            "tag": aiflow.toast_tag(project, task)}


class ToastSync(unittest.TestCase):
    def setUp(self):
        svc._HANDLED.clear()
        svc._SHOWN.clear()
        self.addCleanup(svc._HANDLED.clear)
        self.addCleanup(svc._SHOWN.clear)
        self.shown, self.cleared = [], []
        for name, fn in (("show_toasts", self.shown.append), ("clear_toasts", self.cleared.append)):
            p = mock.patch.object(aiflow, name, fn)
            p.start()
            self.addCleanup(p.stop)

    def test_task_handled_in_the_panel_before_the_flush_gets_no_toast(self):
        toasts = svc.Toasts()
        toasts.add([item("a"), item("b")])
        svc.handled("p1", "a")
        toasts.flush()
        self.assertEqual([[it["text"] for it in batch] for batch in self.shown], [["b: план готов"]])
        self.assertEqual(self.cleared, [])  # показано не было — убирать нечего

    def test_action_shortly_before_the_event_counts_and_an_old_one_does_not(self):
        toasts = svc.Toasts()
        with mock.patch.object(svc.time, "time", return_value=1000.0):
            svc.handled("p1", "a")
            svc.handled("p1", "b")
        with mock.patch.object(svc.time, "time", return_value=1000.0 + svc.HANDLED_BEFORE - 10):
            toasts.add([item("a")])
        with mock.patch.object(svc.time, "time", return_value=1000.0 + svc.HANDLED_BEFORE + 60):
            toasts.add([item("b")])
        toasts.flush()
        self.assertEqual([it["text"] for it in self.shown[0]], ["b: план готов"])

    def test_shown_toast_is_cleared_once_the_task_is_handled(self):
        toasts = svc.Toasts()
        toasts.add([item("a"), {**item("x"), "tag": None}])
        toasts.flush()
        svc.handled("p2", "a")  # та же задача в другом проекте — не она
        svc.handled("p1", "a")
        svc.handled("p1", "a")
        self.assertEqual(self.cleared, [("a", "p1")])

    def test_tag_fits_windows_limits(self):
        self.assertIsNone(aiflow.toast_tag("p", None))
        tag = aiflow.toast_tag("p", "x" * 100)
        self.assertEqual(len(tag[0]), 64)
        items = aiflow.toast_items({}, [{"kind": "plan_ready", "task": "a", "text": "a"}, {"kind": "paused", "text": "п"}],
                                   panel={"url": "http://127.0.0.1:1/", "project": "k"})
        self.assertEqual([it["tag"] for it in items], [("a", "k"), None])


class PanelActionsHandleTheTask(ProjectCase):
    def test_task_action_of_the_service_panel_marks_the_task(self):
        key = svc.project_key(self.root)
        actions = act.Actions(lambda: {key: self.store}, threading.Event(), service=True)
        self.add("a")
        with mock.patch.object(svc, "handled") as handled:
            actions.run({"project": key, "action": "hold", "id": "a"}, origin=act.PANEL)
            actions.run({"project": key, "action": "get_settings", "id": "a"}, origin=act.PANEL)
            self.patch("a", state="merged")
            actions.run({"project": key, "action": "hold", "id": "a"}, origin=act.PANEL)  # отказ — не считается
        handled.assert_called_once_with(key, "a")


if __name__ == "__main__":
    unittest.main()
