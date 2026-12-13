"""Дополнение, вынесенное в другую задачу: пометка, бриф ревьюера, доставка, комментарии PR, панель."""
from __future__ import annotations

import unittest
from types import SimpleNamespace

from helpers import ProjectCase, aiflow

import aiflow_view
import review


def amendment(n: int, text: str, **extra) -> dict:
    return {"n": n, "at": "2026-12-13T08:00:00+00:00", "text": text, "source": "cli", "author": None,
            "delivered_at": None, **extra}


def moved_args(moved: str | None, to: str | None, text=None, file=None) -> SimpleNamespace:
    return SimpleNamespace(id="panel-x", moved=moved, to=to, text=text or [], file=file)


class MoveCommand(ProjectCase):
    def setUp(self):
        super().setUp()
        self.add("panel-x", state="in_progress", amendments=[amendment(1, "first"), amendment(2, "second")])
        self.add("panel-y")

    def run_amend(self, **kw) -> None:
        aiflow.cmd_amend(moved_args(**kw), self.root)

    def test_marks_amendment(self):
        self.run_amend(moved="1", to="panel-y")
        t = self.store.task("panel-x")
        self.assertEqual(t["amendments"][0]["moved_to"], "panel-y")
        self.assertTrue(t["amendments"][0]["moved_at"])
        self.assertNotIn("moved_to", t["amendments"][1])
        self.assertEqual(t["history"][-1]["event"], "amendment_moved")
        self.assertEqual(t["history"][-1]["n"], [1])
        self.assertEqual(t["history"][-1]["to"], "panel-y")

    def test_errors_change_nothing(self):
        cases = [dict(moved="3", to="panel-y"), dict(moved="1", to="panel-nope"), dict(moved="1", to="panel-x"),
                 dict(moved="1", to=None), dict(moved=None, to="panel-y"), dict(moved="1,3", to="panel-y"),
                 dict(moved="1", to="panel-y", text=["words"]), dict(moved="a", to="panel-y")]
        for kw in cases:
            with self.subTest(kw=kw), self.assertRaises(aiflow.AiflowError):
                self.run_amend(**kw)
        t = self.store.task("panel-x")
        self.assertFalse([a for a in t["amendments"] if a.get("moved_to")])

    def test_already_moved(self):
        self.run_amend(moved="1", to="panel-y")
        with self.assertRaises(aiflow.AiflowError):
            self.run_amend(moved="1", to="panel-y")

    def test_finished_task(self):
        t = self.store.task("panel-x")
        t["state"] = "merged"
        self.store.save_task(t)
        with self.assertRaises(aiflow.AiflowError):
            self.run_amend(moved="1", to="panel-y")


class MovedIsIgnored(ProjectCase):
    def sample(self) -> dict:
        return {"id": "panel-x", "state": "in_progress",
                "amendments": [amendment(1, "indicator\nmore", moved_to="panel-y", moved_at="2026-12-13T09:00:00+00:00"),
                               amendment(2, "keep it")]}

    def test_brief_sections(self):
        text = review.format_amendments(self.sample())
        active, moved = text.split("# Amendments moved to other tasks")
        self.assertIn("keep it", active)
        self.assertNotIn("indicator", active)
        self.assertIn("Amendment 1 → task panel-y: indicator", moved)
        self.assertNotIn("more", moved)
        self.assertNotIn("keep it", moved)

    def test_launch_and_unplanned(self):
        t = {"id": "panel-x", "amendments": [amendment(1, "moved one", moved_to="panel-y")]}
        self.assertEqual(aiflow.launch_amendments(t), "")
        self.assertEqual(aiflow.unplanned_amendments(t), [])
        t["amendments"].append(amendment(2, "active one"))
        self.assertIn("active one", aiflow.launch_amendments(t))
        self.assertNotIn("moved one", aiflow.launch_amendments(t))
        aiflow.mark_delivered(t, "launch")
        self.assertIsNone(t["amendments"][0]["delivered_at"])
        self.assertTrue(t["amendments"][1]["delivered_at"])

    def test_human_comments(self):
        task = self.sample()
        at = "2026-12-13T10:00:00+00:00"
        numbered = f"{review.HUMAN_MARKER}\n{aiflow.AMEND_MARKER}\n{aiflow.amend_marker(1)}\n**Addition**\n\nindicator"
        active = f"{review.HUMAN_MARKER}\n{aiflow.AMEND_MARKER}\n{aiflow.amend_marker(2)}\n**Addition**\n\nkeep it"
        plain_moved = f"{review.HUMAN_MARKER}\nindicator\nmore"
        plain_other = f"{review.HUMAN_MARKER}\nplease rename it"
        comments = [{"body": b, "createdAt": at, "author": {"login": "u"}} for b in (numbered, active, plain_moved, plain_other)]
        for head in ("**Addition to the task, #1**", "**Дополнение к задаче №1**"):  # формат до номера в маркере
            old = f"{review.HUMAN_MARKER}\n{aiflow.AMEND_MARKER}\n{head}\n\nindicator\nmore\n"
            comments.append({"body": old, "createdAt": at, "author": {"login": "u"}})
        got = review.human_comments(comments, [], None, task)
        self.assertEqual(len(got), 2)
        self.assertTrue(got[0]["text"].endswith("keep it"))
        self.assertTrue(got[1]["text"].endswith("rename it"))
        self.assertEqual(len(review.human_comments(comments, [], None)), 6)


class PanelCount(ProjectCase):
    def test_amend_pending_skips_moved(self):
        self.add("panel-x", state="in_progress",
                 amendments=[amendment(1, "a", moved_to="panel-y"), amendment(2, "b")])
        row = next(x for x in aiflow_view.build_state(self.store)["tasks"] if x["id"] == "panel-x")
        self.assertEqual(row["amend_pending"], 1)


if __name__ == "__main__":
    unittest.main()
