"""Английский интерфейс состояния панели и `aiflow status`: метки стадий, строки активности, «ждёт вас»,
таблицы текстов (LDict). Русский остаётся при AIFLOW_LANG=ru."""
from __future__ import annotations

import contextlib
import io
import json
import os
import unittest

from helpers import ProjectCase, aiflow, ago


class ViewLanguage(ProjectCase):
    def setUp(self):
        super().setUp()
        self.addCleanup(os.environ.__setitem__, "AIFLOW_LANG", os.environ.get("AIFLOW_LANG", "ru"))
        os.environ["AIFLOW_LANG"] = "en"

    def row(self, tid: str) -> dict:
        return next(r for r in aiflow.build_state(self.store)["tasks"] if r["id"] == tid)

    def test_stage_labels_and_activity_are_english(self):
        self.add("a")
        self.add("b", depends_on=["a"])
        row = self.row("a")
        self.assertEqual(row["label"], "queued")
        self.assertEqual(self.row("b")["activity"], "waits for task: a")
        self.patch("a", state="planning", route="self", route_note="moving the button")
        row = self.row("a")
        self.assertEqual(row["label"], "the planner does it")
        self.assertEqual(row["activity"], "the planner does it, the PR appears when it is ready. Doing: moving the button")
        self.assertEqual(aiflow.build_state(self.store)["lang"], "en")

    def test_needs_are_english(self):
        self.add("a", state="plan_review", pr=7)
        row = self.row("a")
        self.assertEqual(row["needs"], "discuss and approve the plan")
        self.assertEqual(row["activity"], "waiting for you: discuss and approve the plan")
        self.patch("a", plan_questions=["Which colour?"])
        self.assertEqual(self.row("a")["needs"],
                         "answer the planner's questions (1): the plan cannot be approved while they are open")
        self.add("q", kind="ask", state="discussing", sessions={"planner": [{"id": "p1", "session_id": "s1"}]})
        self.assertEqual(self.row("q")["label"], "question")
        # сразу после запуска состояния сессии ещё нет, а пока она работает, вопрос никого не ждёт
        self.assertIsNone(self.row("q")["needs"])
        def live(state):
            return next(r for r in aiflow.build_state(self.store, {"p1": {"state": state}})["tasks"] if r["id"] == "q")
        self.assertIsNone(live("working")["needs"])
        self.assertEqual(live("done")["needs"], "the question is waiting for you — open the session")
        self.assertEqual(live("blocked")["needs"], "the question is waiting for you — open the session")
        self.add("d", kind="discuss", state="discussing", sessions={"planner": [{"id": "p2", "session_id": "s2"}]})
        self.assertIsNone(self.row("d")["needs"])
        talk = next(r for r in aiflow.build_state(self.store, {"p2": {"state": "done"}})["tasks"] if r["id"] == "d")
        self.assertEqual(talk["needs"], "the discussion is waiting for you — open the session")
        self.add("h", state="needs_human")
        row = self.row("h")
        self.assertEqual((row["label"], row["needs"]), ("needs you", "needs you"))

    def test_plan_check_and_review_activity(self):
        self.add("a", state="plan_check", plan_check={"phase": "answering", "findings": 3})
        self.assertEqual(self.row("a")["activity"], "the planner is answering the reviewer's comments (3)")
        self.add("b", state="ready", pr=8, ci={"total": 3, "passed": 2, "failed": 1})
        self.assertEqual(self.row("b")["activity"], "queued for review; CI: 2 of 3 passed, 1 failed")
        self.add("c", state="in_review", pr=9, approved_sha="x")
        self.assertEqual(self.row("c")["activity"], "approved, waiting for merge")

    def test_pause_and_base_fix_texts(self):
        q = self.store.queue()
        q["pauses"] = {"base_missing": {"at": ago(1)}, "integration_red": {"at": ago(1), "note": "https://ci/1"}}
        self.store.save_queue(q)
        state = aiflow.build_state(self.store)
        self.assertEqual(state["paused"]["kept"][0]["lifts"], aiflow.PAUSE_LIFTS["base_missing"])
        self.assertTrue(state["paused"]["kept"][0]["lifts"].startswith("the pause lifts on its own"))
        self.assertEqual(state["review_hold"]["lifts"],
                         "review and merge resume on their own when the base branch build turns green: "
                         "fix the branch or rerun the failed build")
        self.assertEqual(aiflow.kept_pause_text(["base_missing"]).split(" — ")[0], "no base branch")
        note = aiflow.base_fix_note({"base_fix": {"reruns": 1, "failed": "test A.b"}}, {"base_fix": "auto"}, {})
        self.assertTrue(note.startswith("test A.b failed, aiflow reran the failed build jobs"), note)
        self.assertEqual(aiflow.failed_tests("FAILED t/a.py::one\nFAILED t/a.py::two\nFAILED t/b.py::three"),
                         "3 tests: t/a.py::one, t/a.py::two and 1 more")
        self.assertEqual(aiflow.failed_tests("  Failed Ns.Cls.Method [3 s]"), "test Cls.Method")

    def test_tables_follow_the_language_and_serialize(self):
        self.assertEqual(aiflow.STAGE_LABEL["merged"], "merged")
        self.assertEqual(aiflow.STAGE_LABEL.get("needs_human"), "needs you")
        self.assertEqual(aiflow.HUMAN_CODES["ci"], "CI could not be fixed")
        self.assertTrue(aiflow.WHAT_TO_DO["tool"].startswith("This is a tool failure"))
        self.assertEqual(aiflow.PAUSE_NAMES["integration_red"], "base branch is red")
        import aiflow_usage
        self.assertEqual(dict(aiflow_usage.CYCLE_ROLES.items())["worker"], "worker")
        for table in (aiflow.STAGE_LABEL, aiflow.HUMAN_CODES, aiflow.WHAT_TO_DO, aiflow.PAUSE_LIFTS, aiflow.PAUSE_NAMES):
            self.assertTrue(all(isinstance(v, str) for v in table.values()))
            json.dumps(dict(table.items()))
        os.environ["AIFLOW_LANG"] = "ru"
        self.assertEqual(aiflow.STAGE_LABEL["merged"], "смержено")
        self.assertEqual(aiflow.HUMAN_CODES["ci"], "CI не удалось починить")
        self.assertEqual(aiflow.PAUSE_NAMES["integration_red"], "базовая ветка красная")
        self.assertEqual(aiflow.ci_text({"total": 2, "passed": 1}), "прошло 1 из 2")

    def test_old_russian_records_still_get_their_code(self):
        self.assertEqual(aiflow.human_code({"note": "лимит раундов исчерпан"}), "rounds")
        self.assertEqual(aiflow.human_code({"note": "ревьюер не ответил"}), "tool")
        self.assertEqual(aiflow.human_code({"code": "ci", "note": "CI could not be fixed"}), "ci")

    def test_status_and_stats_print_english(self):
        self.add("a", state="plan_review", pr=7)
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            aiflow.print_status(aiflow.build_state(self.store))
            aiflow.print_stats("repo", aiflow.build_stats(self.store))
        text = out.getvalue()
        self.assertIn("base master", text)
        self.assertIn("task", text.splitlines()[1])
        self.assertIn("Waiting for you:", text)
        self.assertIn("Tasks: 1 — 0 done, 0 cancelled, 1 active", text)
        self.assertNotRegex(text, "[а-яё]")
        self.assertEqual(aiflow.fmt_hours(0.5), "30 min")
        self.assertEqual(aiflow.fmt_hours(3), "3.0 h")

    def test_russian_stays_when_ru(self):
        os.environ["AIFLOW_LANG"] = "ru"
        self.add("a", state="plan_review", pr=7)
        row = self.row("a")
        self.assertEqual((row["label"], row["needs"]), ("обсуждение плана", "обсудить и одобрить план"))
        self.assertEqual(row["activity"], "ждёт вас: обсудить и одобрить план")


if __name__ == "__main__":
    unittest.main()
