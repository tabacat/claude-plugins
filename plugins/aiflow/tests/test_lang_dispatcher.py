"""Queue events in English: with AIFLOW_LANG=en the dispatcher speaks English."""
from __future__ import annotations

import os
import unittest

from helpers import ProjectCase, ago, aiflow


class EnglishCase(ProjectCase):
    def setUp(self):
        super().setUp()
        self.addCleanup(os.environ.__setitem__, "AIFLOW_LANG", os.environ.get("AIFLOW_LANG", "ru"))
        os.environ["AIFLOW_LANG"] = "en"

    def texts(self, events: list[dict], kind: str) -> list[str]:
        return [e["text"] for e in events if e["kind"] == kind]


class EnglishEvents(EnglishCase):
    def test_plan_ready(self):
        self.add("a")
        self.tick()
        self.gh.add_pr(7, "a")
        self.report("a", "planner", "plan_ready", 7, complexity="complex")
        self.claude.finish_turn(self.sid("a", "planner"))
        events = self.tick()
        self.assertEqual(self.state("a"), "plan_review")
        self.assertEqual(self.texts(events, "plan_ready"), ["a: plan ready — PR #7"])

    def test_needs_human_with_a_reason(self):
        self.to_ready("a", 1, files=["a.py"])
        self.tick()
        self.report("a", "worker", "approved", 1)
        self.claude.finish_turn("w-a")
        self.tick()
        self.patch("a", approved_at=ago(61))
        events = self.tick()
        self.assertEqual(self.state("a"), "needs_human")
        self.assertEqual(self.task("a")["human_reason"], "PR #1 is approved but not merged within 60 min")
        [text] = self.texts(events, "needs_human")
        self.assertTrue(text.startswith("a: needs you — PR #1 is approved but not merged within 60 min."), text)
        self.assertNotIn("Что сделать", text)
        notes = [h.get("note") for h in self.task("a")["history"]]
        self.assertIn("PR #1 is approved but not merged within 60 min", notes)

    def test_merged(self):
        self.to_ready("a", 1, files=["a.py"])
        self.tick()
        self.gh.prs[1]["state"] = "MERGED"
        events = self.tick()
        self.assertEqual(self.state("a"), "merged")
        self.assertEqual(self.texts(events, "merged"), ["a: merged into master — PR #1"])

    def test_manual_pause_and_resume(self):
        self.store.command({"cmd": "pause"})
        events = self.tick()
        self.assertEqual(self.texts(events, "paused"), ["queue paused manually"])
        self.store.command({"cmd": "resume"})
        events = self.tick()
        self.assertEqual(self.texts(events, "unpaused"), ["queue resumed"])


class EnglishBaseFix(EnglishCase):
    config = {"base_fix": "auto"}

    def red(self, attempt: int = 1) -> None:
        self.gh.push_run = {"status": "completed", "conclusion": "failure", "url": "https://example.test/runs/7",
                            "headSha": "abc1234def5678", "databaseId": 7, "attempt": attempt, "displayTitle": "Merge ui"}

    def test_red_base_branch_is_rerun_then_gets_a_task(self):
        self.red()
        events = self.tick()
        [paused] = self.texts(events, "paused")
        self.assertTrue(paused.startswith("the branch master turned red after a merge: https://example.test/runs/7."),
                        paused)
        self.assertIn("I fix it myself", paused)
        [rerun] = self.texts(events, "base_fix")
        self.assertTrue(rerun.startswith("branch master: the build failed"), rerun)
        self.assertIn("reran the failed jobs https://example.test/runs/7", rerun)
        self.red(attempt=2)
        events = self.tick()
        [task] = self.texts(events, "base_fix")
        self.assertEqual(task, "fix-base-abc1234: branch master is red after the build rerun too — added a task to "
                               "fix it. Build: https://example.test/runs/7")
        self.assertEqual(self.task("fix-base-abc1234")["title"], "Fix master: CI red on abc1234")
        self.gh.push_run = {"status": "completed", "conclusion": "success", "headSha": "abc1234def5678", "attempt": 3}
        events = self.tick()
        self.assertEqual(self.texts(events, "unpaused"), ["the branch master is green again: review and merge continue"])


class RussianStaysRussian(ProjectCase):
    def test_merged_in_russian(self):
        self.assertEqual(aiflow.lang(), "ru")
        self.to_ready("a", 1, files=["a.py"])
        self.tick()
        self.gh.prs[1]["state"] = "MERGED"
        events = self.tick()
        self.assertEqual([e["text"] for e in events if e["kind"] == "merged"], ["a: смержено в master — PR #1"])


if __name__ == "__main__":
    unittest.main()
