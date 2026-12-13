"""Английский интерфейс: вывод команд aiflow, кнопки уведомлений и то, что ревью пишет в PR. Метки, которые
код потом ищет в комментариях (<!-- ai-review -->, <!-- aiflow:plan-review -->, **blocking**), не меняются."""
from __future__ import annotations

import argparse
import contextlib
import io
import os
import unittest
from pathlib import Path
from unittest import mock

from helpers import ProjectCase, aiflow
from test_review import FakeRunner

import review


class English(ProjectCase):
    def setUp(self):
        super().setUp()
        self.addCleanup(os.environ.__setitem__, "AIFLOW_LANG", os.environ.get("AIFLOW_LANG", "ru"))
        os.environ["AIFLOW_LANG"] = "en"

    def run_cli(self, *argv: str) -> tuple[int, str, str]:
        out, err = io.StringIO(), io.StringIO()
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(err), \
                mock.patch.object(aiflow, "repo_root", lambda *a, **k: self.root):
            code = aiflow.main(list(argv))
        return code, out.getvalue(), err.getvalue()

    def test_cli_errors_and_output(self):
        code, _, err = self.run_cli("retry", "nope")
        self.assertEqual((code, err.strip()), (1, "aiflow: no task nope"))
        self.add("a")
        with mock.patch.object(aiflow, "queue_or_apply"):
            code, out, _ = self.run_cli("retry", "a")
        self.assertEqual((code, out.strip()), (0, "Retry of a is queued."))
        with mock.patch.object(aiflow, "queue_or_apply"):
            code, out, _ = self.run_cli("pause")
        self.assertIn("The queue is paused", out)
        code, _, err = self.run_cli("amend", "a")
        self.assertIn("empty amendment", err)
        with mock.patch.object(aiflow, "GH", lambda root: self.gh):
            code, _, err = self.run_cli("approve", "a")
        self.assertIn("task a has no PR with a plan", err)

    def test_help_is_english(self):
        out = io.StringIO()
        with contextlib.redirect_stdout(out), self.assertRaises(SystemExit):
            aiflow.main(["--help"])
        self.assertIn("A task queue for background Claude Code sessions", out.getvalue())
        self.assertIn("approve the plan (label plan-approved)", out.getvalue())

    def test_statusline(self):
        t = self.add("a")
        t["state"] = "in_progress"
        self.store.save_task(t)
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            aiflow.cmd_statusline(argparse.Namespace(), self.root)
        self.assertEqual(out.getvalue().strip(), "aiflow: 1 in work, monitor stopped")

    def test_projects_do_not_count_answered_tasks(self):
        import aiflow_service as svc
        self.add("a", state="answered")
        self.add("b", state="merged")
        with mock.patch.object(svc, "projects", lambda: [str(self.root)]), \
                mock.patch.object(svc, "info", lambda: None), \
                mock.patch.object(svc, "autostart_enabled", lambda: False):
            _, out, _ = self.run_cli("projects")
            self.assertIn("tasks in work: 0", out)
            self.add("c", state="in_progress")
            _, out, _ = self.run_cli("projects")
            self.assertIn("tasks in work: 1", out)

    def test_queue_chip_uses_the_ended_rule(self):
        html = (Path(aiflow.__file__).parent / "ui.html").read_text(encoding="utf-8")
        chip = html[html.index("function queueChip"):]
        chip = chip[:chip.index("\n}\n")]
        self.assertIn("filter(t => !isEnded(t))", chip)

    def test_toast_buttons(self):
        panel = {"url": "http://127.0.0.1:8765/", "project": "p", "token": "tok",
                 "repo_url": "https://github.com/o/r", "prs": {"a": 12}}
        acts = aiflow.toast_actions(panel, {"kind": "plan_ready", "task": "a"})
        self.assertEqual([label for label, _ in acts], ["Approve plan", "Open chat", "Open PR"])
        acts = aiflow.toast_actions(panel, {"kind": "needs_human", "task": "a"})
        self.assertEqual([label for label, _ in acts], ["Retry", "Open chat", "Open PR"])

    def test_review_body_and_comments(self):
        r = FakeRunner(self)
        findings = [{"severity": "blocking", "file": "src/a.py", "line": 2, "text": "in the diff"},
                    {"severity": "blocking", "file": "src/a.py", "line": 640, "text": "outside the diff"},
                    {"severity": "nit", "file": "src/other.py", "line": 7, "text": "no such file in the PR"}]
        review.publish(r, 1, "sha1", "changes", 1, 5, "summary", findings, review.diff_lines(r.diff), self.tmp, "self")
        body = r.published[0]["body"]
        self.assertTrue(body.startswith(review.REVIEW_MARKER))
        self.assertIn("**AI review, round 1/5**: ❌ changes needed", body)
        self.assertIn("Findings in code threads: 2.", body)
        self.assertIn("### Nit (outside the PR files)", body)
        self.assertEqual(r.published[0]["comments"][0]["body"], "**blocking**: in the diff")
        filed = r.file_comments[0]["body"]
        self.assertEqual(filed, "**blocking**: (line 640, outside the diff) outside the diff")
        self.assertTrue(review.SEVERITY_TAG.match(filed))  # по метке ревьюер находит свой тред
        self.assertIn("✅ no findings", review.format_body(2, 5, "approve", "", [], 0))

    def test_plan_review_comment(self):
        body = review.format_plan_body([], "ok")
        self.assertTrue(body.startswith(review.PLAN_REVIEW_MARKER + "\n**AI plan review**: no findings"))
        body = review.format_plan_body([{"severity": "blocking", "section": "", "text": "x"}], "")
        self.assertIn("**AI plan review**: findings: 1", body)
        self.assertIn("you decide whether to approve the plan", body)
        os.environ["AIFLOW_LANG"] = "ru"
        self.assertIn("**AI-ревью плана**: замечаний нет", review.format_plan_body([], ""))


if __name__ == "__main__":
    unittest.main()
