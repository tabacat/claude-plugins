"""Переходы очереди: Dispatcher на подделках claude и gh."""
from __future__ import annotations

import argparse
import contextlib
import datetime as dt
import io
import json
import os
import subprocess
import sys
import threading
import time
import unittest
import unittest.mock
from pathlib import Path
from unittest import mock

from helpers import PLAN, ProjectCase, ago, aiflow

import aiflow_core
import aiflow_dispatcher
import aiflow_prompts
import aiflow_tools
import aiflow_view


class Planning(ProjectCase):
    def test_new_task_gets_a_planner_within_concurrency(self):
        for tid in ("a", "b", "c"):
            self.add(tid)
        self.tick()
        self.assertEqual([self.state(x) for x in ("a", "b", "c")], ["planning", "planning", "new"])
        self.assertEqual([x["agent"] for x in self.claude.launched], ["aiflow:planner"] * 2)

    def test_plan_ready_then_label_then_worker(self):
        self.to_plan_review("a", 7)
        self.assertEqual(self.state("a"), "plan_review")
        self.gh.add_label(7, "plan-approved")
        self.tick()
        self.assertEqual(self.state("a"), "in_progress")  # одобрено → «ждёт исполнителя» → слот свободен
        self.assertEqual(self.claude.launched[-1]["agent"], "aiflow:worker")
        history = [h.get("to") for h in self.task("a")["history"]]
        self.assertIn("approved", history)

    def test_approved_waits_for_a_slot(self):
        self.to_plan_review("a", 7)
        self.add("b")
        self.add("c")
        self.tick()  # b и c заняли оба слота планированием
        self.gh.add_label(7, "plan-approved")
        self.tick()
        self.assertEqual(self.state("a"), "approved")
        self.report("b", "planner", "done", summary="готово")
        self.tick()
        self.assertEqual(self.state("a"), "in_progress")

    def test_delegate_starts_a_worker_without_a_plan(self):
        self.add("a")
        self.tick()
        self.report("a", "planner", "delegate", summary="мелочь", details="поправь README.md:3")
        self.tick()
        self.assertEqual(self.state("a"), "in_progress")
        self.assertIn("поправь README.md:3", self.claude.launched[-1]["prompt"])

    def test_delegated_trivial_task_goes_to_the_cheapest_worker(self):
        self.add("a")
        self.tick()
        self.report("a", "planner", "delegate", summary="опечатка", details="README.md:3", complexity="trivial")
        self.tick()
        self.assertEqual(self.task("a")["complexity"], "trivial")
        last = self.claude.launched[-1]
        self.assertEqual((last["agent"], last["model"], last["effort"]), ("aiflow:worker", "haiku", "high"))

    def test_delegated_task_without_a_level_goes_to_sonnet(self):
        self.add("a")
        self.tick()
        self.report("a", "planner", "delegate", summary="мелочь", details="указания")
        self.tick()
        last = self.claude.launched[-1]
        self.assertEqual((last["model"], last["effort"]), ("sonnet", "medium"))

    def test_complex_plan_goes_to_opus_and_simple_plan_to_sonnet(self):
        for tid, pr, cx, want in (("a", 7, "complex", ("opus", "medium")), ("b", 8, "simple", ("sonnet", "medium"))):
            self.add(tid)
            self.tick()
            self.gh.add_pr(pr, tid, body=PLAN)
            self.report(tid, "planner", "plan_ready", pr=pr, complexity=cx)
            self.claude.finish_turn(self.sid(tid, "planner"))
            self.tick()
            self.gh.add_label(pr, "plan-approved")
            self.tick()
            last = self.claude.launched[-1]
            self.assertEqual((last["agent"], last["model"], last["effort"]), ("aiflow:worker", *want), tid)

    def test_trivial_is_not_a_level_for_a_task_with_a_plan(self):
        self.add("a")
        self.tick()
        self.gh.add_pr(7, "a", body=PLAN)
        self.report("a", "planner", "plan_ready", pr=7, complexity="trivial")
        self.tick()
        self.assertEqual(self.task("a")["complexity"], "simple")
        self.assertFalse(aiflow.is_direct(self.task("a")))

    def test_planner_notes_reach_the_worker_and_survive_a_report_without_notes(self):
        self.add("a")
        self.tick()
        self.gh.add_pr(7, "a", body=PLAN)
        self.report("a", "planner", "plan_ready", pr=7, complexity="simple", details="Base commit: abc\n## Code map")
        self.tick()
        notes = self.store.notes_path("a")
        self.assertIn("## Code map", notes.read_text(encoding="utf-8"))
        self.report("a", "planner", "plan_ready", pr=7)  # доработка плана без новых заметок
        self.tick()
        self.assertIn("## Code map", notes.read_text(encoding="utf-8"))
        self.claude.finish_turn(self.sid("a", "planner"))
        self.gh.add_label(7, "plan-approved")
        self.tick()
        self.assertIn(str(notes), self.claude.launched[-1]["prompt"])

    def test_worker_prompt_has_no_notes_line_without_notes(self):
        self.to_plan_review("a", 7)
        self.gh.add_label(7, "plan-approved")
        self.tick()
        self.assertNotIn("notes", self.claude.launched[-1]["prompt"])

    def test_planner_doing_the_task_itself_is_shown_as_work_not_planning(self):
        self.add("a")
        self.tick()
        row = aiflow.build_state(self.store)["tasks"][0]
        self.assertEqual((row["label"], row["stage"]), ("планирование", aiflow.STAGES.index("planning")))
        self.report("a", "planner", "self_execute", summary="переношу кнопку влево")
        events = self.tick()
        self.assertEqual(self.state("a"), "planning")  # итог придёт отчётом ready_for_review
        self.assertIn("self_start", self.kinds(events))
        row = aiflow.build_state(self.store)["tasks"][0]
        self.assertEqual(row["label"], "планировщик делает сам")
        self.assertEqual(row["stage"], aiflow.STAGES.index("in_progress"))
        self.assertEqual(row["activity"], "планировщик делает сам, PR появится по готовности. Что делает: переношу кнопку влево")
        self.gh.add_pr(7, "a", body="Что сделано")
        self.report("a", "planner", "ready_for_review", 7)
        self.claude.finish_turn(self.sid("a", "planner"))
        self.tick()
        self.assertEqual(self.state("a"), "in_review")
        self.assertNotEqual(aiflow.build_state(self.store)["tasks"][0]["label"], "планировщик делает сам")

    def test_planner_that_announced_and_went_silent_is_still_reminded(self):
        self.add("a")
        self.tick()
        self.report("a", "planner", "self_execute", summary="делаю")
        self.tick()
        self.claude.finish_turn(self.sid("a", "planner"), minutes_ago=5)
        self.age("a", 5)
        self.tick()
        self.assertEqual(len(self.claude.resumed), 1)
        self.assertEqual(self.state("a"), "planning")

    def test_old_hidden_state_becomes_approved(self):
        """Запись старой версии: plan_review с флагом plan_approved."""
        self.to_plan_review("a", 7)
        self.patch("a", plan_approved=True)
        self.claude.fail_launch = True
        self.tick()
        self.assertEqual(self.state("a"), "approved")

    def test_closed_pr_while_waiting_for_worker_cancels(self):
        self.to_plan_review("a", 7)
        self.claude.fail_launch = True
        self.gh.add_label(7, "plan-approved")
        self.tick()
        self.gh.prs[7]["state"] = "CLOSED"
        self.tick()
        self.assertEqual(self.state("a"), "cancelled")


class ReportChecks(ProjectCase):
    def start(self):
        self.add("a")
        self.tick()

    def implementing(self, n: int = 7) -> None:
        self.to_plan_review("a", n)
        self.gh.add_label(n, "plan-approved")
        self.tick()
        self.assertEqual(self.state("a"), "in_progress")

    def test_done_after_the_pr_was_merged_finishes_the_task(self):
        # так было: PR смержили, пока задача снова была у исполнителя; ready_for_review отклонялся («PR не
        # открыт»), done у задачи с PR не разбирался, и исполнителя будили снова и снова
        self.implementing()
        self.gh.prs[7]["state"] = "MERGED"
        self.report("a", "worker", "done")
        self.tick()
        self.assertEqual(self.state("a"), "merged")

    def test_approved_review_that_merged_the_pr_finishes_the_task(self):
        # исполнитель сам прогнал aiflow review: ревью одобрило PR, смержило его и записало отчёт approved
        self.implementing()
        self.gh.prs[7]["state"] = "MERGED"
        self.report("a", "worker", "approved", 7)
        self.tick()
        self.assertEqual(self.state("a"), "merged")

    def test_ready_after_the_pr_was_merged_finishes_the_task(self):
        self.implementing()
        self.gh.prs[7]["state"] = "MERGED"
        self.report("a", "worker", "ready_for_review", 7)
        self.tick()
        self.assertEqual(self.state("a"), "merged")

    def pr_state(self) -> str | None:
        return self.store.task("a").get("pr_state")

    def test_pr_state_follows_the_pull_request(self):
        self.implementing()
        self.assertEqual(self.pr_state(), "open")
        self.gh.prs[7]["isDraft"] = True
        self.tick()
        self.assertEqual(self.pr_state(), "draft")
        self.assertEqual(aiflow.build_state(self.store)["tasks"][0]["pr_state"], "draft")
        self.gh.prs[7]["isDraft"] = False
        self.gh.prs[7]["state"] = "CLOSED"
        self.tick()
        self.assertEqual(self.pr_state(), "closed")

    def test_merge_sets_pr_state_merged_and_the_view_shows_merged_without_it(self):
        self.implementing()
        self.gh.prs[7]["state"] = "MERGED"
        self.report("a", "worker", "done")
        self.tick()
        self.assertEqual(self.pr_state(), "merged")
        self.patch("a", pr_state=None)
        self.assertEqual(aiflow.build_state(self.store)["tasks"][0]["pr_state"], "merged")

    def finished_with_pr(self, tid: str, n: int, state: str = "merged", pr_state: str = "MERGED", **fields) -> dict:
        self.add(tid)
        self.patch(tid, pr=n, state=state)
        pr = self.gh.add_pr(n, tid, state=pr_state)
        pr.update(additions=30, deletions=8, mergedAt="2026-12-10T09:00:00Z", **fields)
        return pr

    def lines(self, tid: str) -> dict | None:
        return self.store.task(tid).get("pr_lines")

    def test_merge_records_the_lines_of_the_pr(self):
        self.implementing()
        self.gh.prs[7].update(state="MERGED", additions=12, deletions=3, mergedAt="2026-12-11T10:00:00Z")
        self.tick()
        self.assertEqual(self.lines("a"), {"pr": 7, "additions": 12, "deletions": 3, "merged_at": "2026-12-11T10:00:00Z"})
        self.assertEqual(self.gh.batches, [])  # числа из обычного прохода, без добора

    def test_backfill_fills_old_merged_and_done_tasks(self):
        self.finished_with_pr("old", 21)
        self.finished_with_pr("later", 22, state="done")  # интерактивная сессия оставила PR, его смержили позже
        self.tick()
        for tid, n in (("old", 21), ("later", 22)):
            self.assertEqual(self.lines(tid), {"pr": n, "additions": 30, "deletions": 8, "merged_at": "2026-12-10T09:00:00Z"})
        self.tick()
        self.assertEqual(len(self.gh.batches), 1)  # итог есть — больше не спрашивается

    def test_backfill_failed_batch_marks_nothing(self):
        self.finished_with_pr("old", 21)
        self.gh.down = True
        self.tick()
        self.assertIsNone(self.lines("old"))
        self.gh.down = False
        self.tick()
        self.assertEqual(self.lines("old")["additions"], 30)

    def test_backfill_marks_missing_and_closed_prs_final(self):
        self.add("gone")
        self.patch("gone", pr=31, state="merged")  # PR в GitHub нет
        self.finished_with_pr("shut", 32, state="cancelled", pr_state="CLOSED")
        self.tick()
        self.assertEqual(self.lines("gone")["none"], "not_found")
        self.assertEqual(self.lines("shut")["none"], "closed")
        self.tick()
        self.assertEqual(len(self.gh.batches), 1)

    def test_backfill_asks_an_open_pr_again_after_an_hour(self):
        self.finished_with_pr("later", 22, state="done", pr_state="OPEN")
        self.tick()
        self.assertTrue(self.lines("later")["open"])
        self.tick()
        self.assertEqual(len(self.gh.batches), 1)
        self.patch("later", pr_lines={"pr": 22, "open": True, "at": ago(61)})
        self.gh.prs[22]["state"] = "MERGED"
        self.tick()
        self.assertEqual(len(self.gh.batches), 2)
        self.assertEqual(self.lines("later")["additions"], 30)

    def test_backfill_captures_a_changed_pr_again(self):
        self.finished_with_pr("old", 21)
        self.patch("old", pr_lines={"pr": 5, "additions": 1, "deletions": 1, "merged_at": "2026-12-01T09:00:00Z"})
        self.tick()
        self.assertEqual(self.lines("old")["pr"], 21)
        self.assertEqual(self.lines("old")["additions"], 30)

    def test_backfill_takes_at_most_three_batches_a_tick(self):
        for i in range(70):
            self.finished_with_pr(f"t{i}", 100 + i)
        self.tick()
        self.assertEqual([len(b) for b in self.gh.batches], [20, 20, 20])
        self.tick()
        self.assertEqual(sum(len(b) for b in self.gh.batches), 70)

    def test_pr_state_is_null_without_a_pr(self):
        self.start()
        self.assertIsNone(aiflow.build_state(self.store)["tasks"][0]["pr_state"])

    def test_report_after_the_pr_was_closed_cancels_the_task(self):
        self.implementing()
        self.gh.prs[7]["state"] = "CLOSED"
        self.report("a", "worker", "done")
        self.tick()
        self.assertEqual(self.state("a"), "cancelled")

    def test_done_with_an_open_pr_means_ready_for_review(self):
        self.implementing()
        self.report("a", "worker", "done")
        self.tick()
        self.assertEqual(self.state("a"), "ready")

    def test_ready_implementation_is_told_in_the_feed(self):
        # так было: между «план одобрен» и «смержено» лента молчала, и задача выглядела зависшей
        self.implementing()
        self.report("a", "worker", "ready_for_review", 7)
        events = self.tick()
        self.assertEqual([e["text"] for e in events if e["kind"] == "ready"],
                         ["a: реализация готова — PR #7 в очереди на ревью"])
        self.assertNotIn("ready", aiflow_core.NOTIFY_KINDS)  # в ленте есть, системного уведомления нет

    def test_last_activity_is_the_last_write_of_a_working_session(self):
        self.implementing()
        row = lambda: aiflow.build_state(self.store, self.claude.agents())["tasks"][0]  # noqa: E731
        self.assertIsNone(row()["active_at"])  # транскрипта ещё нет
        e = self.task("a")["sessions"]["worker"][-1]
        e["session_id"] = e.get("session_id") or "uuid-worker-a"
        self.patch("a", sessions=self.task("a")["sessions"] | {"worker": [e]})
        f = Path(os.environ["CLAUDE_CONFIG_DIR"]) / "projects" / "C--repo" / f"{e['session_id']}.jsonl"
        f.parent.mkdir(parents=True, exist_ok=True)
        f.write_text("{}\n", encoding="utf-8")
        os.utime(f, (time.time() - 240, time.time() - 240))
        self.claude.sessions[e["id"]]["state"] = "working"
        self.assertAlmostEqual(aiflow.age_minutes(row()["active_at"]), 4, delta=0.5)
        self.claude.sessions[e["id"]]["state"] = "done"
        self.assertIsNone(row()["active_at"])  # сессия закончила ход: работа не идёт
        # ревьюер читает PR, пока сессия молчит: работа — его последний шаг
        aiflow.write_json(self.store.runs / "a" / "phase.json", {"pid": os.getpid(), "at": ago(1), "phase": "reviewer"})
        with mock.patch.object(aiflow_view, "owner_alive", lambda ph: True):
            self.assertAlmostEqual(aiflow.age_minutes(row()["active_at"]), 1, delta=0.5)

    def test_pr_of_another_branch_is_sent_back_then_to_human(self):
        self.start()
        self.gh.add_pr(7, "a", branch="ai/other")
        for attempt in (1, 2):
            self.report("a", "planner", "plan_ready", 7)
            self.claude.finish_turn(self.sid("a", "planner"))
            events = self.tick()
            self.assertEqual(self.state("a"), "planning", attempt)
            self.assertIn("report_rejected", self.kinds(events))
            self.assertIn("ai/other", self.claude.resumed[-1]["prompt"])
        self.report("a", "planner", "plan_ready", 7)
        self.tick()
        self.assertEqual(self.state("a"), "needs_human")
        self.assertIsNone(self.task("a")["pr"])

    def test_plan_without_marker_is_rejected(self):
        self.start()
        self.gh.add_pr(7, "a", body="просто текст")
        self.report("a", "planner", "plan_ready", 7)
        self.claude.finish_turn(self.sid("a", "planner"))
        self.tick()
        self.assertEqual(self.state("a"), "planning")
        self.assertIn("ai-plan", self.claude.resumed[-1]["prompt"])

    def test_correct_report_after_rejection_is_accepted(self):
        self.start()
        self.gh.add_pr(7, "a", body="нет плана")
        self.report("a", "planner", "plan_ready", 7)
        self.claude.finish_turn(self.sid("a", "planner"))
        self.tick()
        self.gh.prs[7]["body"] = PLAN
        self.report("a", "planner", "plan_ready", 7)
        self.tick()
        self.assertEqual(self.state("a"), "plan_review")

    def test_report_survives_github_outage(self):
        self.start()
        self.gh.add_pr(7, "a")
        self.report("a", "planner", "plan_ready", 7)
        self.gh.down = True
        events = self.tick()
        self.assertEqual(self.state("a"), "planning")
        self.assertIn("error", self.kinds(events))
        self.gh.down = False
        self.tick()
        self.assertEqual(self.state("a"), "plan_review")

    def test_worker_report_for_draft_pr_is_rejected(self):
        self.to_plan_review("a", 7)
        self.gh.add_label(7, "plan-approved")
        self.tick()
        self.gh.prs[7]["isDraft"] = True
        self.report("a", "worker", "ready_for_review", 7)
        self.claude.finish_turn(self.sid("a", "worker"))
        self.tick()
        self.assertEqual(self.state("a"), "in_progress")
        self.assertIn("gh pr ready", self.claude.resumed[-1]["prompt"])
        self.gh.prs[7]["isDraft"] = False
        self.report("a", "worker", "ready_for_review", 7)
        self.tick()
        self.assertIn(self.state("a"), ("ready", "in_review"))


class TurnWithoutReport(ProjectCase):
    def test_planner_is_reminded_once_then_human(self):
        self.add("a")
        self.tick()
        sid = self.sid("a", "planner")
        self.claude.finish_turn(sid, minutes_ago=5)
        events = self.tick()
        self.assertEqual(self.state("a"), "planning")
        self.assertIn("nudged", self.kinds(events))
        self.assertIn("aiflow report a --role planner", self.claude.resumed[-1]["prompt"])
        # снимок сессии ещё старый: сразу к человеку не уходим
        self.claude.finish_turn(sid, minutes_ago=5)
        self.tick()
        self.assertEqual(self.state("a"), "planning")
        self.age("a", 5, "planner")
        self.tick()
        self.assertEqual(self.state("a"), "needs_human")
        self.assertEqual(len(self.claude.resumed), 1)

    def test_report_resets_the_reminder(self):
        self.to_plan_review("a", 7)
        self.gh.add_label(7, "plan-approved")
        self.tick()
        sid = self.sid("a", "worker")
        self.claude.finish_turn(sid, minutes_ago=5)
        self.age("a", 5)
        self.tick()
        self.assertEqual(len(self.claude.resumed), 1)
        self.report("a", "worker", "ready_for_review", 7)
        self.tick()
        self.assertNotIn("worker", self.task("a").get("nudged") or {})

    def test_worker_that_cannot_be_woken_goes_to_human(self):
        self.to_plan_review("a", 7)
        self.gh.add_label(7, "plan-approved")
        self.tick()
        self.claude.finish_turn(self.sid("a", "worker"), minutes_ago=5)
        self.age("a", 5)
        self.claude.fail_resume = True
        self.tick()
        self.assertEqual(self.state("a"), "needs_human")


class HungBackground(ProjectCase):
    """Исполнитель закончил ход и ждёт фоновую команду, а та зависла: для claude agents сессия «занята»."""

    def worker_waits(self, minutes: float = 45, output_age: float = 45, finished: bool = False) -> str:
        self.to_plan_review("a", 7)
        self.gh.add_label(7, "plan-approved")
        self.tick()
        sid = self.sid("a", "worker")
        self.assertEqual(self.claude.sessions[sid]["state"], "working")
        out = self.tmp / "tasks" / "bg1.output"
        out.parent.mkdir(parents=True, exist_ok=True)
        out.write_text("", encoding="utf-8")
        rows = [
            {"type": "assistant", "message": {"content": [
                {"type": "tool_use", "id": "toolu_1", "name": "Bash", "input": {"command": "bash tools/check.sh"}}]}},
            {"type": "user", "message": {"content": [{"type": "tool_result", "tool_use_id": "toolu_1", "content":
                "Command did not complete within its 120s timeout and was moved to the background (ID: bg1). "
                f"Output is being written to: {out}. You will be notified when it completes."}]}},
            {"type": "assistant", "message": {"content": [{"type": "text", "text": "The check runs in the background."}]}},
        ]
        if finished:
            rows.append({"type": "user", "message": {"content":
                "<task-notification>\n<task-id>bg1</task-id>\n<status>completed</status>\n</task-notification>"}})
        folder = self.tmp / "claude" / "projects" / "p"
        folder.mkdir(parents=True, exist_ok=True)
        path = folder / f"uuid-{sid}.jsonl"
        path.write_text("".join(json.dumps(r) + "\n" for r in rows), encoding="utf-8")
        os.utime(path, (time.time() - minutes * 60,) * 2)
        os.utime(out, (time.time() - output_age * 60,) * 2)
        self.age("a", minutes)
        return sid

    def test_hung_command_stops_the_session_and_continues_it_with_the_reason(self):
        sid = self.worker_waits()
        events = self.tick()
        self.assertEqual(self.state("a"), "in_progress")
        self.assertEqual(len(self.claude.resumed), 1)
        prompt = self.claude.resumed[-1]["prompt"]
        self.assertIn("background command bg1", prompt)
        self.assertIn("bash tools/check.sh", prompt)
        self.assertIn("timeout 20m", prompt)
        self.assertIn("resumed", self.kinds(events))
        self.assertEqual(self.claude.sessions[sid]["state"], "working")  # продолжена

    def test_command_that_still_writes_output_is_left_alone(self):
        self.worker_waits(output_age=3)
        self.tick()
        self.assertEqual(self.state("a"), "in_progress")
        self.assertEqual(self.claude.resumed, [])

    def test_finished_command_is_not_taken_for_a_hung_one(self):
        self.worker_waits(finished=True)
        self.tick()
        self.assertEqual(self.claude.resumed, [])

    def test_quiet_session_shorter_than_the_limit_is_left_alone(self):
        self.worker_waits(minutes=20, output_age=20)
        self.tick()
        self.assertEqual(self.claude.resumed, [])

    def test_the_same_command_hung_again_goes_to_human(self):
        self.worker_waits()
        self.tick()
        t = self.task("a")
        self.assertEqual(t["hung_jobs"], ["bg1"])
        sid = self.sid("a", "worker")
        os.utime(self.tmp / "claude" / "projects" / "p" / f"uuid-{sid}.jsonl", (time.time() - 45 * 60,) * 2)
        self.age("a", 45)
        self.tick()
        self.assertEqual(self.state("a"), "needs_human")
        self.assertIn("фоновую команду", self.task("a")["human_reason"])
        self.assertEqual(len(self.claude.resumed), 1)

    def test_watching_can_be_turned_off(self):
        self.set_config(background_idle_minutes=0)
        self.worker_waits()
        self.tick()
        self.assertEqual(self.claude.resumed, [])


class ReviewQueue(ProjectCase):
    def in_review(self) -> list[str]:
        return sorted(t["id"] for t in self.store.tasks() if t["state"] == "in_review")

    def test_disjoint_prs_are_reviewed_together(self):
        self.to_ready("a", 1, files=["src/a.py"], ready_minutes_ago=3)
        self.to_ready("b", 2, files=["src/b.py"], ready_minutes_ago=2)
        self.tick()
        self.assertEqual(self.in_review(), ["a", "b"])
        self.assertEqual(self.store.queue()["review_locks"], ["a", "b"])

    def test_prs_with_shared_files_are_reviewed_together(self):
        # так было в жизни: PR 17 минут ждал, пока чужой PR с общими файлами пройдёт три раунда ревью, —
        # а потом всё равно вливал базовую ветку и ждал CI
        self.to_ready("a", 1, files=["src/a.py", "src/shared.py"], ready_minutes_ago=3)
        self.to_ready("b", 2, files=["src/shared.py"], ready_minutes_ago=2)
        self.tick()
        self.assertEqual(self.in_review(), ["a", "b"])
        self.assertNotIn("review_wait", self.task("b"))

    def test_shared_files_do_not_lift_the_limit_of_reviews(self):
        for n, tid in enumerate("abc", 1):
            self.to_ready(tid, n, files=["src/shared.py"], ready_minutes_ago=5 - n)
        self.tick()
        self.assertEqual(self.in_review(), ["a", "b"])  # review_concurrency: 2
        row = next(r for r in aiflow.build_state(self.store)["tasks"] if r["id"] == "c")
        self.assertEqual(row["activity"], "в очереди на ревью")  # ждёт места, а не чужих файлов
        self.gh.prs[1]["state"] = "MERGED"
        self.tick()
        self.assertEqual(self.in_review(), ["b", "c"])

    def test_unknown_files_do_not_hold_a_review(self):
        self.to_ready("a", 1, files=["a.py"], ready_minutes_ago=3)
        self.to_ready("b", 2, files=["b.py"], ready_minutes_ago=2)
        self.gh.files[2] = None
        self.tick()
        self.assertEqual(self.in_review(), ["a", "b"])

    def test_overlapping_prs_go_one_by_one(self):
        self.set_config(review_shared_files="in_turn")
        self.to_ready("a", 1, files=["src/a.py", "src/shared.py"], ready_minutes_ago=3)
        self.to_ready("b", 2, files=["src/shared.py"], ready_minutes_ago=2)
        self.tick()
        self.assertEqual(self.in_review(), ["a"])
        self.gh.prs[1]["state"] = "MERGED"
        self.tick()
        self.assertEqual(self.state("a"), "merged")
        self.assertEqual(self.in_review(), ["b"])

    def test_unknown_files_mean_overlap(self):
        self.set_config(review_shared_files="in_turn")
        self.to_ready("a", 1, files=["a.py"], ready_minutes_ago=3)
        self.to_ready("b", 2, files=["b.py"], ready_minutes_ago=2)
        self.gh.files[2] = None
        self.tick()
        self.assertEqual(self.in_review(), ["a"])

    def test_limit_of_one_keeps_strict_order(self):
        aiflow.write_json(self.root / ".aiflow" / "config.json", {"review_concurrency": 1})
        self.to_ready("a", 1, files=["a.py"], ready_minutes_ago=3)
        self.to_ready("b", 2, files=["b.py"], ready_minutes_ago=2)
        self.tick()
        self.assertEqual(self.in_review(), ["a"])

    def test_later_pr_does_not_jump_over_an_earlier_one_it_touches(self):
        aiflow.write_json(self.root / ".aiflow" / "config.json", {"review_concurrency": 3, "review_shared_files": "in_turn"})
        self.to_ready("a", 1, files=["a.py"], ready_minutes_ago=5)
        self.to_ready("b", 2, files=["a.py", "b.py"], ready_minutes_ago=4)  # ждёт a
        self.to_ready("c", 3, files=["b.py"], ready_minutes_ago=3)  # не задевает a, но задевает b
        self.to_ready("d", 4, files=["d.py"], ready_minutes_ago=2)
        self.tick()
        self.assertEqual(self.in_review(), ["a", "d"])

    def test_session_still_working_is_not_woken(self):
        self.to_ready("a", 1, files=["a.py"])
        self.claude.sessions["w-a"]["state"] = "working"
        self.tick()
        self.assertEqual(self.state("a"), "ready")
        self.assertEqual(self.claude.resumed, [])

    def test_paused_queue_takes_nothing(self):
        self.to_ready("a", 1, files=["a.py"])
        self.store.command({"cmd": "pause"})
        self.tick()
        self.assertEqual(self.state("a"), "ready")

    def test_held_task_is_not_moved_until_resumed(self):
        self.to_ready("a", 1, files=["a.py"])
        self.store.command({"cmd": "hold", "id": "a", "reason": "из панели"})
        events = self.tick()
        self.assertEqual(self.state("a"), "ready")  # ревью не начато
        self.assertIn("held", [e["kind"] for e in events])
        row = aiflow.build_state(self.store, self.claude.agents())["tasks"][0]
        self.assertTrue(row["hold"])
        self.assertIn("на паузе (из панели)", row["activity"])
        self.store.command({"cmd": "unhold", "id": "a"})
        self.tick()
        self.assertEqual(self.state("a"), "in_review")
        self.assertNotIn("hold", self.task("a"))

    def test_hold_turns_auto_merge_off(self):
        self.to_ready("a", 1, files=["a.py"])
        self.store.command({"cmd": "hold", "id": "a"})
        self.tick()
        self.assertIn(("pr", "merge", "1", "--disable-auto"), self.gh.calls)

    def test_review_postponed_by_a_task_hold_is_noted_as_such(self):
        self.to_ready("a", 1, files=["a.py"])
        self.tick()
        self.assertEqual(self.state("a"), "in_review")
        aiflow.write_json(self.store.runs / "a" / "review.json", {"status": "paused", "reasons": ["task_hold"]})
        self.report("a", "worker", "paused", 1)
        self.tick()
        self.assertEqual(self.state("a"), "ready")
        self.assertIn("задача была на паузе", self.task("a")["history"][-1]["note"])

    def test_failed_disable_auto_is_logged_and_hold_still_holds(self):
        self.to_ready("a", 1, files=["a.py"])
        self.gh.call_rc = 1
        self.store.command({"cmd": "hold", "id": "a"})
        self.tick()
        self.assertTrue(self.task("a").get("hold"))
        log = (self.store.runs / "a" / "log.jsonl").read_text(encoding="utf-8")
        self.assertIn("disable_auto_failed", log)
        self.assertIn("gh failed", log)

    def test_cancelled_task_names_its_undelivered_amendments(self):
        self.to_ready("a", 1, files=["a.py"])
        t = self.task("a")
        t["amendments"] = [{"n": 1, "at": aiflow.iso(), "text": "добавить тест", "source": "panel",
                            "author": None, "delivered_at": None}]
        self.store.save_task(t)
        d = aiflow.Dispatcher(self.store, self.claude, self.gh, spawn_review=self.spawn)
        d.events = []
        d.cfg = self.store.config()
        d.q = self.store.queue()
        d.adv_cancelled(self.task("a"))
        self.assertIn("добавить тест", "".join(e["text"] for e in d.events if e["kind"] == "amend_lost"))

    def test_held_task_whose_pr_is_merged_becomes_merged_and_resume_is_not_needed(self):
        self.to_ready("a", 1, files=["a.py"])
        self.tick()
        self.assertEqual(self.state("a"), "in_review")
        t = self.task("a")
        t["amendments"] = [{"n": 1, "at": aiflow.iso(), "text": "поправить шапку", "source": "panel",
                            "author": None, "delivered_at": None}]
        self.store.save_task(t)
        self.store.command({"cmd": "hold", "id": "a"})
        self.tick()
        self.assertEqual(self.state("a"), "in_review")
        self.gh.prs[1]["state"] = "MERGED"
        events = self.tick()
        self.assertEqual(self.state("a"), "merged")
        self.assertIn("merged", [e["kind"] for e in events])
        lost = [e for e in events if e["kind"] == "amend_lost"]
        self.assertEqual(len(lost), 1)
        self.assertIn("поправить шапку", lost[0]["text"] if "text" in lost[0] else str(lost[0]))

    def test_held_task_with_a_closed_pr_stays_until_resumed(self):
        self.to_ready("a", 1, files=["a.py"])
        self.tick()
        self.store.command({"cmd": "hold", "id": "a"})
        self.tick()
        self.gh.prs[1]["state"] = "CLOSED"
        self.tick()
        self.assertEqual(self.state("a"), "in_review")
        self.assertTrue(self.task("a").get("hold"))

    def test_resume_of_a_held_task_with_a_merged_pr_goes_through_the_actions_chain(self):
        # цепочка из панели: Actions.hold (action «unhold») → store.command → take_commands → Dispatcher.hold
        from aiflow_actions import Actions
        self.to_ready("a", 1, files=["a.py"])
        self.tick()
        t = self.task("a")
        t["hold"] = {"at": aiflow.iso()}
        t["pr_state"] = "merged"
        self.store.save_task(t)
        self.gh.prs[1]["state"] = "MERGED"
        import threading
        status, body = Actions({}, threading.Event()).hold(self.store, {"action": "unhold", "id": "a"}, "panel")
        self.assertEqual(status, 200, body)
        self.tick()
        self.assertEqual(self.state("a"), "merged")
        self.assertNotIn("hold", self.task("a"))

    def test_held_new_task_starts_no_planner_and_keeps_no_slot(self):
        self.add("a")
        self.store.command({"cmd": "hold", "id": "a"})
        self.tick()
        self.assertEqual(self.state("a"), "new")
        self.assertEqual(self.claude.launched, [])
        self.store.command({"cmd": "unhold", "id": "a"})
        self.tick()
        self.assertEqual(self.state("a"), "planning")


class InReview(ProjectCase):
    def start(self) -> None:
        self.to_ready("a", 1, files=["a.py"])
        self.tick()
        self.assertEqual(self.state("a"), "in_review")

    def test_merged_pr_finishes_the_task(self):
        self.start()
        self.gh.prs[1]["state"] = "MERGED"
        events = self.tick()
        self.assertEqual(self.state("a"), "merged")
        self.assertIn("merged", self.kinds(events))
        self.assertEqual(self.store.queue()["review_locks"], [])

    def test_approved_but_not_merged_frees_the_queue(self):
        self.start()
        self.to_ready("b", 2, files=["a.py"])
        self.report("a", "worker", "approved", 1)
        self.claude.finish_turn("w-a")
        self.tick()
        self.assertEqual(self.state("a"), "in_review")  # ждём мержа
        self.patch("a", approved_at=ago(61))
        self.tick()
        self.assertEqual(self.state("a"), "needs_human")
        self.assertIn("одобрен, но не смержен", self.task("a")["human_reason"])
        self.assertEqual(self.state("b"), "in_review")  # очередь ревью пошла дальше
        self.gh.prs[1]["state"] = "MERGED"
        self.tick()
        self.assertEqual(self.state("a"), "merged")

    def test_board_step_follows_the_approval_the_ci_and_the_head_commit(self):
        review, merge = aiflow.STAGES.index("in_review"), aiflow.STAGES.index("merged")

        def stage():
            return next(r for r in aiflow.build_state(self.store)["tasks"] if r["id"] == "a")["stage"]

        self.start()
        self.tick()
        self.assertEqual(stage(), review)
        self.report("a", "worker", "approved", 1)
        self.claude.finish_turn("w-a")
        self.tick()
        self.assertEqual(stage(), merge)  # одобрен, ждёт мержа
        self.gh.prs[1]["statusCheckRollup"] = [{"name": "build", "conclusion": "FAILURE"}]
        self.tick()
        self.assertEqual(stage(), review)  # после одобрения упал CI: исполнитель снова правит
        self.gh.prs[1]["statusCheckRollup"] = []
        self.gh.prs[1]["headRefOid"] = "new-commit"
        self.tick()
        self.assertEqual(stage(), review)  # новый коммит ревьюер ещё не одобрял
        self.report("a", "worker", "approved", 1)
        self.tick()
        self.assertEqual(stage(), merge)

    def test_failed_ci_after_approval_wakes_the_worker_once(self):
        self.start()
        self.report("a", "worker", "approved", 1)
        self.claude.finish_turn("w-a")
        self.gh.prs[1]["statusCheckRollup"] = [{"name": "build", "conclusion": "FAILURE"}]
        self.tick()
        self.tick()
        fixes = [r for r in self.claude.resumed if "CI checks failed" in r["prompt"]]
        self.assertEqual(len(fixes), 1)

    def test_paused_review_returns_to_the_queue(self):
        self.start()
        self.store.command({"cmd": "pause"})
        self.report("a", "worker", "paused", 1, summary="очередь на паузе")
        self.claude.finish_turn("w-a")
        self.tick()
        self.assertEqual(self.state("a"), "ready")
        self.assertEqual(self.store.queue()["review_locks"], [])
        self.store.command({"cmd": "resume"})
        self.tick()
        self.assertEqual(self.state("a"), "in_review")

    def test_ci_failed_on_the_runner_returns_to_the_queue_without_waking_the_worker(self):
        self.start()
        self.report("a", "worker", "ci_rerun", 1, summary="CI упал не из-за кода: задания перезапущены")
        self.claude.finish_turn("w-a")
        before = len(self.claude.resumed)
        events = self.tick()
        self.assertIn("retry", self.kinds(events))
        self.assertIn(self.state("a"), ("ready", "in_review"))  # PR снова в очереди ревью, следующее ждёт новую сборку
        self.assertEqual([r for r in self.claude.resumed[before:] if "CI" in r["prompt"]], [])  # раннер не «чинят»

    def activity(self, tid: str = "a") -> str | None:
        sessions = self.claude.agents()
        # фаза в тестах «записана» раньше, чем стартовал сам тест: не считаем её из-за этого чужой
        with mock.patch.object(aiflow_core, "process_start", lambda pid: None):
            return self._activity(tid, sessions)

    def _activity(self, tid: str, sessions: dict) -> str | None:
        return next(t for t in aiflow.build_state(self.store, sessions)["tasks"] if t["id"] == tid)["activity"]

    def phase(self, kind: str, minutes_ago: float = 0, **detail) -> None:
        import os
        # как пишет aiflow review: at — когда файл записан (сейчас), since — когда началась фаза.
        # at в прошлом раньше старта процесса-владельца означало бы чужой pid, и фаза не показывалась бы
        aiflow.write_json(self.root / ".aiflow" / "a" / "phase.json",
                          {"pid": os.getpid(), "at": aiflow.iso(), "since": ago(minutes_ago), "phase": kind, **detail})

    def test_ci_checks_are_stored_with_the_summary_and_kept_after_the_review(self):
        self.to_ready("a", 1, files=["a.py"])
        self.gh.prs[1]["statusCheckRollup"] = [
            {"name": "unit", "conclusion": "FAILURE", "status": "COMPLETED", "startedAt": "2026-12-12T10:00:00Z",
             "detailsUrl": "https://example.test/o/r/actions/runs/77/job/5", "workflowName": "ci"},
            {"context": "lint", "state": "SUCCESS"}]
        self.tick()
        t = self.task("a")
        self.assertEqual((t["ci"]["failed"], t["ci"]["passed"]), (1, 1))
        self.assertEqual(t["ci_checks"]["sha"], "sha1")
        self.assertEqual(t["ci_checks"]["url"], "https://example.test/o/r/pull/1/checks")
        self.assertEqual([(j["name"], j["status"], j["run_id"]) for j in t["ci_checks"]["jobs"]],
                         [("unit", "failure", 77), ("lint", "success", None)])
        shown = next(x for x in aiflow.build_state(self.store, [])["tasks"] if x["id"] == "a")
        self.assertEqual(shown["ci_checks"]["jobs"][0]["name"], "unit")
        # проход без проверок (gh ответил пусто) не стирает последние известные задания
        self.gh.prs[1]["statusCheckRollup"] = []
        self.tick()
        self.assertEqual([j["name"] for j in self.task("a")["ci_checks"]["jobs"]], ["unit", "lint"])

    def test_task_without_any_checks_has_no_ci_checks(self):
        self.to_ready("a", 1, files=["a.py"])
        self.tick()
        self.assertNotIn("ci_checks", self.task("a"))

    def test_activity_tells_ci_from_the_reviewer(self):
        self.to_ready("a", 1, files=["a.py"])
        self.gh.prs[1]["statusCheckRollup"] = [{"name": "backend", "conclusion": "SUCCESS"},
                                               {"name": "frontend", "conclusion": "SUCCESS"},
                                               {"name": "analysis", "status": "IN_PROGRESS", "conclusion": None}]
        self.tick()
        self.assertEqual(self.state("a"), "in_review")
        self.assertEqual(self.task("a")["ci"]["passed"], 2)
        self.assertEqual(self.activity(), "исполнитель: слияние с базой, тесты или правки")  # aiflow review ещё не запущен
        self.phase("ci_appear")
        self.assertEqual(self.activity(), "ждёт, пока GitHub запустит CI")
        self.phase("ci", minutes_ago=4)
        self.assertEqual(self.activity(), "ждёт CI: прошло 2 из 3 (4 мин)")
        self.phase("reviewer", minutes_ago=7, round=2)
        self.assertEqual(self.activity(), "ревьюер opencode, раунд 2/5 (7 мин); CI: прошло 2 из 3")  # CI может ещё идти
        self.phase("merge")
        self.assertEqual(self.activity(), "мерж")

    def test_phase_of_a_dead_review_process_is_ignored(self):
        self.start()
        aiflow.write_json(self.root / ".aiflow" / "a" / "phase.json", {"pid": 0, "at": ago(1), "phase": "reviewer", "round": 1})
        self.assertEqual(self.activity(), "исполнитель: слияние с базой, тесты или правки")

    def test_activity_for_failed_ci_and_for_the_queue(self):
        self.set_config(review_shared_files="in_turn")
        self.to_ready("a", 1, files=["a.py"])
        self.to_ready("b", 2, files=["a.py"])
        self.gh.prs[1]["statusCheckRollup"] = [{"name": "backend", "conclusion": "FAILURE"}, {"context": "lint", "state": "SUCCESS"}]
        self.gh.prs[2]["statusCheckRollup"] = [{"name": "backend", "conclusion": "SUCCESS"}]
        self.tick()
        self.tick()
        self.phase("ci")
        self.assertEqual(self.activity("a"), "ждёт CI: прошло 1 из 2, упало 1")
        self.assertEqual(self.activity("b"), "ждёт ревью a: общие файлы; CI: прошло 1 из 1")
        self.assertEqual(aiflow.ci_summary(None)["total"], 0)

    def test_missing_ci_gets_its_own_advice(self):
        self.start()
        self.report("a", "worker", "no_ci", 1, summary="за 10 мин после push на PR не появилось ни одной проверки CI")
        self.tick()
        self.assertEqual(self.state("a"), "needs_human")
        self.assertIn("Actions", self.task("a")["human_action"])
        self.assertNotIn("opencode", self.task("a")["human_action"])

    def test_missing_ci_in_a_github_outage_waits_and_then_retries(self):
        self.start()
        self.gh.outage_state = ["Actions", "Webhooks"]
        self.report("a", "worker", "no_ci", 1, summary="за 10 мин после push на PR не появилось ни одной проверки CI")
        self.tick()
        self.assertEqual(self.state("a"), "ready")  # не к человеку: ждёт конца сбоя
        self.assertEqual(sorted(self.store.queue()["pauses"]), ["github_outage"])
        self.tick()
        self.assertEqual(self.state("a"), "ready")  # ревью стоит, пока GitHub не починят
        q = self.store.queue()
        q["github_checked_at"] = ago(5)
        self.store.save_queue(q)
        self.gh.outage_state = []
        self.tick()
        self.assertEqual(self.store.queue()["pauses"], {})

    def test_task_that_went_to_a_human_without_ci_is_retried_after_the_outage(self):
        self.start()
        self.gh.outage_state = None  # статус не прочитать: как раньше — к человеку
        self.report("a", "worker", "no_ci", 1, summary="за 10 мин после push на PR не появилось ни одной проверки CI")
        self.tick()
        self.assertEqual(self.state("a"), "needs_human")
        q = self.store.queue()
        q["pauses"]["github_outage"] = {"at": ago(10), "until": None, "note": ""}
        q["github_checked_at"] = ago(5)
        self.store.save_queue(q)
        self.gh.outage_state = []
        self.tick()
        self.assertNotEqual(self.state("a"), "needs_human")

    def test_github_status_is_not_read_without_a_reason(self):
        self.start()
        self.tick()
        self.assertNotIn(("outage",), self.gh.calls)

    def test_review_turn_without_result_is_reminded_first(self):
        self.start()
        self.claude.finish_turn("w-a", minutes_ago=10)
        self.age("a", 10)
        self.tick()
        self.assertEqual(self.state("a"), "in_review")
        self.assertIn("aiflow review --pr 1", self.claude.resumed[-1]["prompt"])

    def test_busy_session_without_progress_is_a_stall(self):
        """Сессия закончила ход и ждёт фоновую команду, которая зависла: числится занятой, ревью стоит."""
        self.start()
        self.assertEqual(self.claude.sessions["w-a"]["state"], "working")
        self.age("a", 90)
        self.tick()
        self.assertEqual(self.state("a"), "in_review")  # ожидание CI и ревьюера столько длиться может
        self.age("a", 106)
        self.to_ready("b", 2, files=["a.py"])
        self.tick()
        self.assertEqual(self.state("a"), "needs_human")
        self.assertIn("не двигается", self.task("a")["human_reason"])
        self.assertIn("зависла", self.task("a")["human_action"])
        self.assertEqual(self.state("b"), "in_review")  # очередь ревью освободилась

    def test_recent_transcript_activity_is_not_a_stall(self):
        self.start()
        self.age("a", 300)
        folder = self.tmp / "claude" / "projects" / "p"
        folder.mkdir(parents=True)
        (folder / "uuid-w-a.jsonl").write_text("{}\n", encoding="utf-8")  # сессия только что писала в транскрипт
        self.tick()
        self.assertEqual(self.state("a"), "in_review")

    def test_amendment_drops_the_stored_approval(self):
        self.start()
        self.claude.finish_turn("w-a")
        approved = self.store.approved_path("a")
        aiflow.write_json(approved, {"patch_id": "abc"})
        self.store.command({"cmd": "amend", "id": "a", "text": "ещё кнопку"})
        self.tick()
        self.assertEqual(self.state("a"), "in_progress")
        self.assertFalse(approved.exists())
        self.assertEqual(self.store.queue()["review_locks"], [])

    def test_amendment_wakes_a_session_that_waits_for_an_answer(self):
        # так было: исполнитель спросил «CI завис?», ответ лёг в ящик хука, а хук у ждущей сессии не срабатывает
        self.start()
        self.claude.finish_turn("w-a", "blocked")
        before = len(self.claude.resumed)
        self.store.command({"cmd": "amend", "id": "a", "text": "раннер освободился, повтори ревью"})
        self.tick()
        woke = self.claude.resumed[before:]
        self.assertEqual(len(woke), 1)
        self.assertIn("раннер освободился", woke[0]["prompt"])
        self.assertTrue(all(a.get("delivered_at") for a in self.task("a")["amendments"]))


class Retry(ProjectCase):
    def test_direct_task_with_pr_gets_a_new_worker_on_the_same_branch(self):
        self.add("a")
        self.tick()
        self.report("a", "planner", "delegate", summary="мелочь", details="указания")
        self.tick()
        self.gh.add_pr(5, "a", body="Что сделано")
        self.patch("a", pr=5)
        self.report("a", "worker", "blocked", summary="не могу")
        self.tick()
        self.assertEqual(self.state("a"), "needs_human")
        self.claude.fail_resume = True  # прежнюю сессию не вернуть
        self.store.command({"cmd": "retry", "id": "a"})
        events = self.tick()
        self.assertIn("retry", self.kinds(events))
        self.assertEqual(self.state("a"), "in_progress")
        prompt = self.claude.launched[-1]["prompt"]
        self.assertIn("already has PR #5", prompt)
        self.assertIn("There is no plan", prompt)
        self.assertNotIn("The plan is in the PR description", prompt)

    def test_retry_without_pr_starts_over(self):
        self.add("a")
        self.tick()
        self.report("a", "planner", "blocked", summary="нет доступа")
        self.tick()
        self.claude.fail_resume = True
        self.store.command({"cmd": "retry", "id": "a"})
        self.tick()
        self.assertEqual(self.state("a"), "planning")
        self.assertEqual(len(self.claude.launched), 2)

    def test_queued_retry_can_be_cancelled_until_the_queue_pass(self):
        self.add("a")
        self.tick()
        self.report("a", "planner", "blocked", summary="нет доступа")
        self.tick()
        cid = self.store.command({"cmd": "retry", "id": "a"})
        other = self.store.command({"cmd": "pause"})
        self.assertEqual(self.store.drop_command(cid)["cmd"], "retry")
        self.assertIsNone(self.store.drop_command(cid))  # второй раз — нечего
        self.assertEqual([c["cid"] for c in self.store.pending_commands()], [other])
        self.tick()
        self.assertEqual(self.state("a"), "needs_human")  # повтора не было
        late = self.store.command({"cmd": "retry", "id": "a"})
        self.tick()
        self.assertIsNone(self.store.drop_command(late))  # проход очереди уже забрал команду
        self.assertEqual(self.state("a"), "planning")

    def test_retry_resumes_the_same_session_when_possible(self):
        self.add("a")
        self.tick()
        self.report("a", "planner", "blocked", summary="нет доступа")
        self.tick()
        self.store.command({"cmd": "retry", "id": "a"})
        self.tick()
        self.assertEqual(self.state("a"), "planning")
        self.assertEqual(len(self.claude.launched), 1)
        self.assertEqual(len(self.claude.resumed), 1)


class NeedsHuman(ProjectCase):
    def test_report_written_while_waiting_does_not_fire_after_retry(self):
        """Сессия отчиталась об ошибке, пока задача ждала человека: после «Повторить» это не новость."""
        self.to_ready("a", 1, files=["a.py"])
        self.tick()
        self.patch("a", review_retried=True)
        self.report("a", "worker", "error", 1, summary="ревьюер не вернул валидный JSON")
        self.claude.finish_turn("w-a")
        self.tick()
        self.assertEqual(self.state("a"), "needs_human")
        self.report("a", "worker", "error", 1, summary="та же ошибка ещё раз")  # задача уже ждёт человека
        self.patch("a", human_watch=None)  # человек сессии не отвечал
        self.store.command({"cmd": "retry", "id": "a"})
        self.tick()
        self.assertEqual(self.state("a"), "in_review")
        self.tick()
        self.assertEqual(self.state("a"), "in_review")  # старый отчёт не вернул задачу к человеку
        self.patch("a", review_retried=True)  # иначе новый сбой aiflow сначала повторит сам
        self.report("a", "worker", "error", 1, summary="новая ошибка")
        self.tick()
        self.assertEqual(self.state("a"), "needs_human")
        self.assertEqual(self.task("a")["human_reason"], "новая ошибка")

    def to_human_with_working_session(self) -> None:
        """Задача на ревью ушла к человеку, а её сессия продолжает работать."""
        self.to_ready("a", 1, files=["a.py"])
        self.tick()
        self.patch("a", review_retried=True)
        self.report("a", "worker", "error", 1, summary="сбой ревьюера")
        self.tick()
        self.assertEqual(self.state("a"), "needs_human")
        self.assertEqual(self.claude.sessions["w-a"]["state"], "working")
        self.patch("a", human_watch=None)

    def test_retry_with_a_working_session_goes_straight_back_to_review(self):
        self.set_config(review_shared_files="in_turn")
        self.to_human_with_working_session()
        woken = len(self.claude.resumed)
        self.store.command({"cmd": "retry", "id": "a"})
        self.tick()
        self.assertEqual(self.state("a"), "in_review")
        self.assertEqual(self.store.queue()["review_locks"], ["a"])
        self.assertEqual(len(self.claude.resumed), woken)  # работающую сессию не будим
        self.to_ready("b", 2, files=["a.py"])  # PR с теми же файлами ждёт: место занято
        self.tick()
        self.assertEqual(self.state("b"), "ready")

    def test_retry_with_a_working_session_waits_when_review_is_taken(self):
        self.set_config(review_shared_files="in_turn")
        self.to_human_with_working_session()
        self.to_ready("b", 2, files=["a.py"])
        self.tick()
        self.assertEqual(self.state("b"), "in_review")
        self.store.command({"cmd": "retry", "id": "a"})
        self.tick()
        self.assertEqual(self.state("a"), "ready")  # те же файлы на ревью — в очередь
        self.assertEqual(self.store.queue()["review_locks"], ["b"])

    def test_panel_says_which_review_a_pr_with_shared_files_waits_for(self):
        self.set_config(review_shared_files="in_turn")
        self.to_ready("a", 1, files=["a.py", "x.py"])
        self.tick()
        self.to_ready("b", 2, files=["a.py"])
        self.tick()
        self.assertEqual(self.state("b"), "ready")
        row = next(r for r in aiflow.build_state(self.store)["tasks"] if r["id"] == "b")
        self.assertEqual(row["activity"], "ждёт ревью a: общие файлы")

    def test_review_tool_failure_is_retried_once_before_a_human(self):
        self.to_ready("a", 1, files=["a.py"])
        self.tick()
        self.report("a", "worker", "error", 1, summary="ревьюер не вернул валидный JSON")
        events = self.tick()
        self.assertEqual(self.state("a"), "ready")
        self.assertIn("retry", self.kinds(events))
        self.claude.finish_turn("w-a")
        self.tick()
        self.assertEqual(self.state("a"), "in_review")
        self.report("a", "worker", "error", 1, summary="ревьюер не вернул валидный JSON")
        self.tick()
        self.assertEqual(self.state("a"), "needs_human")

    def test_stale_shell_directory_is_not_passed_to_child_programs(self):
        self.assertNotIn("PWD", aiflow.os.environ)

    def test_reason_is_one_line_and_says_what_to_do(self):
        self.to_ready("a", 1, files=["a.py"])
        self.tick()
        self.patch("a", review_retried=True)
        self.report("a", "worker", "error", 1, summary="ревьюер не вернул валидный JSON. Конец вывода:\n(пусто)\n"
                                                       "stderr opencode: ! permission requested " + "x" * 400)
        events = self.tick()
        t = self.task("a")
        self.assertEqual(t["human_reason"], "ревьюер не вернул валидный JSON. Конец вывода:")
        self.assertIn("сбой инструмента", t["human_action"])
        text = next(e["text"] for e in events if e["kind"] == "needs_human")
        self.assertIn("Что сделать:", text)
        self.assertNotIn("permission requested", text)
        row = aiflow.build_state(self.store)["tasks"][0]
        self.assertEqual(row["action"], t["human_action"])

    def test_each_cause_has_its_own_advice(self):
        advice = {}
        for status, summary in (("limit_reached", "лимит раундов исчерпан"), ("limit_reached", "CI красный 5 раз подряд"),
                                ("blocked", "нужен доступ к базе")):
            tid = f"t{len(advice)}"
            self.to_ready(tid, 10 + len(advice), files=[f"{tid}.py"])
            self.tick()
            self.report(tid, "worker", status, 10 + len(advice), summary=summary)
            self.tick()
            advice[summary] = self.task(tid)["human_action"]
        self.assertEqual(len(set(advice.values())), 3)
        self.assertIn("не договорились", advice["лимит раундов исчерпан"])
        self.assertIn("CI", advice["CI красный 5 раз подряд"])
        self.assertIn("ответьте ей", advice["нужен доступ к базе"])

    def test_protected_path_reason_points_to_the_button(self):
        self.add("a")
        self.tick()
        self.report("a", "planner", "blocked", summary="нужно менять защищённый путь .github/workflows/ci.yml")
        self.tick()
        self.assertIn("Разрешить пути", self.task("a")["human_action"])

    def test_retry_clears_the_advice(self):
        self.add("a")
        self.tick()
        self.report("a", "planner", "blocked", summary="нет доступа")
        self.tick()
        self.assertTrue(self.task("a")["human_action"])
        self.store.command({"cmd": "retry", "id": "a"})
        self.tick()
        self.assertNotIn("human_action", self.task("a"))

    def test_short_reason(self):
        self.assertEqual(aiflow.short_reason("\n\n  первая строка \nвторая"), "первая строка")
        self.assertEqual(len(aiflow.short_reason("я" * 500)), 220)
        self.assertEqual(aiflow.short_reason(None), "")


class PlanCheck(ProjectCase):
    """Ревью плана другой моделью до того, как план увидит пользователь."""

    config = {"plan_check": "advisory"}

    def plan(self, tid: str = "a", pr: int = 7) -> None:
        self.add(tid)
        self.tick()
        self.gh.add_pr(pr, tid, body=PLAN)
        self.report(tid, "planner", "plan_ready", pr, complexity="complex")
        self.claude.finish_turn(self.sid(tid, "planner"))

    def result(self, tid: str = "a", **data) -> None:
        aiflow.write_json(self.store.plan_review_path(tid), {"at": aiflow.iso(), "pr": 7, **data})

    def finding(self, text: str = "функции parse_x нет в src/a.py", severity: str = "blocking") -> dict:
        return {"severity": severity, "section": "Files", "text": text}

    def test_plan_goes_to_the_reviewer_before_the_user(self):
        self.plan()
        events = self.tick()
        self.assertEqual(self.state("a"), "plan_check")
        self.assertNotIn("plan_ready", self.kinds(events))  # пользователю о плане ещё не сообщали
        self.tick()
        self.assertEqual([c["task"] for c in self.plan_checks], ["a"])
        row = aiflow.build_state(self.store)["tasks"][0]
        self.assertEqual((row["label"], row["activity"], row["needs"]),
                         ("ревью плана", "ревьюер проверяет план, одобрение — после ревью", None))
        aiflow.write_json(self.store.runs / "a" / "phase.json", {
            "phase": "plan_reviewer", "since": aiflow.iso(), "steps": 12, "tokens": 150000, "doing": "ищет parse_x"})
        self.assertRegex(aiflow.build_state(self.store)["tasks"][0]["activity"],
                         r"^ревьюер проверяет план: ищет parse_x, шаг 12, .* токенов; одобрение — после ревью$")
        (self.store.runs / "a" / "phase.json").unlink()
        # планировщик закончил ход и простаивает: это не вопрос к пользователю
        sid = self.sid("a", "planner")
        row = aiflow.build_state(self.store, {sid: {"state": "blocked"}})["tasks"][0]
        self.assertIsNone(row["needs"])
        row = aiflow.build_state(self.store, {sid: {"state": "blocked", "waitingFor": "разрешение на команду"}})["tasks"][0]
        self.assertIn("ждёт ответа", row["needs"])

    def test_clean_plan_goes_to_the_user_with_the_verdict(self):
        self.plan()
        self.tick()
        self.tick()
        self.result(status="ok", summary="план в порядке", findings=[])
        events = self.tick()
        self.assertEqual(self.state("a"), "plan_review")
        ready = [e for e in events if e["kind"] == "plan_ready"]
        self.assertEqual(len(ready), 1)
        self.assertIn("замечаний нет", ready[0]["text"])
        self.assertEqual(self.claude.resumed, [])  # планировщика не будили

    def test_findings_wake_the_planner_once_then_the_plan_goes_to_the_user(self):
        self.plan()
        self.tick()
        self.tick()
        self.result(status="findings", summary="есть ошибка", findings=[self.finding(), self.finding("а так?", "question")])
        events = self.tick()
        self.assertEqual(self.state("a"), "plan_check")
        self.assertNotIn("plan_ready", self.kinds(events))
        prompt = self.claude.resumed[-1]["prompt"]
        self.assertIn("функции parse_x нет", prompt)
        self.assertIn("[question]", prompt)
        # второго ревью не будет: планировщик не должен его обещать (так было: «план проверяет другая модель»,
        # а в панели уже «одобрить план»)
        self.assertIn("does not look at the plan again", prompt)
        self.assertIn("waits for the user's approval", prompt)
        self.assertEqual(aiflow.build_state(self.store)["tasks"][0]["activity"],
                         "планировщик отвечает на замечания ревьюера (2)")
        self.report("a", "planner", "plan_ready", 7, summary="исправил файл")
        self.claude.finish_turn(self.sid("a", "planner"))
        events = self.tick()
        self.assertEqual(self.state("a"), "plan_review")
        text = next(e["text"] for e in events if e["kind"] == "plan_ready")
        self.assertIn("замечаний: 2, планировщик ответил", text)
        self.assertEqual(len(self.plan_checks), 1)  # второй раз ревьюер план не смотрит
        self.assertEqual(len(self.claude.resumed), 1)

    def test_planner_is_told_what_comes_after_its_report(self):
        res = {"findings": [self.finding()]}
        t = {"id": "a", "pr": 7}
        self.assertIn("looks at the corrected plan again", aiflow.plan_check_prompt(t, res, again=True))
        self.assertNotIn("looks at the corrected plan again", aiflow.plan_check_prompt(t, res))
        self.add("b")
        on = aiflow.planner_prompt(self.store, self.task("b"), {**self.store.config(), "plan_check": "advisory"})
        off = aiflow.planner_prompt(self.store, self.task("b"), {**self.store.config(), "plan_check": "off"})
        self.assertNotIn("no plan check", on)
        self.assertIn("this project has no plan check", off)
        rules = (Path(__file__).resolve().parents[1] / "prompts" / "planner-plan.md").read_text(encoding="utf-8")
        self.assertIn("Do not promise a\n     second review", rules)
        self.assertNotIn("The same applies each time you report `plan_ready` again", rules)

    def test_second_round_when_configured(self):
        cfg = aiflow.read_json(self.root / ".aiflow" / "config.json")
        aiflow.write_json(self.root / ".aiflow" / "config.json", {**cfg, "plan_check_rounds": 2})
        self.plan()
        self.tick()
        self.tick()
        self.result(status="findings", findings=[self.finding()])
        self.tick()
        self.report("a", "planner", "plan_ready", 7, summary="исправил")
        self.claude.finish_turn(self.sid("a", "planner"))
        self.tick()
        self.assertEqual(self.state("a"), "plan_check")
        self.tick()
        self.assertEqual(len(self.plan_checks), 2)
        self.assertFalse(self.store.plan_review_path("a").exists())  # прежний итог убран перед новым прогоном
        self.result(status="ok", findings=[])
        self.tick()
        self.assertEqual(self.state("a"), "plan_review")

    def test_reviewer_failure_does_not_hold_the_plan(self):
        self.plan()
        self.tick()
        self.tick()
        self.result(status="error", message="нужны gh и opencode в PATH")
        events = self.tick()
        self.assertEqual(self.state("a"), "plan_review")
        self.assertIn("не удалось", next(e["text"] for e in events if e["kind"] == "plan_ready"))

    def test_reviewer_that_died_without_a_result_does_not_hold_the_plan(self):
        self.spawn_pid = 2 ** 22 + 12345  # такого процесса нет
        self.plan()
        self.tick()
        self.tick()
        self.tick()
        self.assertEqual(self.state("a"), "plan_review")

    def test_reviewer_that_cannot_start_does_not_hold_the_plan(self):
        self.spawn_pid = None
        self.plan()
        self.tick()
        self.tick()
        self.assertEqual(self.state("a"), "plan_review")

    def test_silent_planner_does_not_hold_the_plan(self):
        self.plan()
        self.tick()
        self.tick()
        self.result(status="findings", findings=[self.finding()])
        self.tick()
        self.claude.finish_turn(self.sid("a", "planner"))  # закончил ход без отчёта
        self.tick()
        self.assertEqual(self.state("a"), "plan_check")  # ещё ждём
        t = self.task("a")
        t["plan_check"]["asked_at"] = ago(30)
        for e in t["sessions"]["planner"]:
            e.pop("resumed_at", None)
        self.store.save_task(t)
        events = self.tick()
        self.assertEqual(self.state("a"), "plan_review")
        self.assertIn("планировщик не ответил", next(e["text"] for e in events if e["kind"] == "plan_ready"))

    def test_closed_pr_cancels_the_task(self):
        self.plan()
        self.tick()
        self.gh.prs[7]["state"] = "CLOSED"
        self.tick()
        self.assertEqual(self.state("a"), "cancelled")

    def test_off_skips_the_check(self):
        cfg = aiflow.read_json(self.root / ".aiflow" / "config.json")
        aiflow.write_json(self.root / ".aiflow" / "config.json", {**cfg, "plan_check": "off"})
        self.plan()
        events = self.tick()
        self.assertEqual(self.state("a"), "plan_review")
        self.assertIn("plan_ready", self.kinds(events))
        self.assertEqual(self.plan_checks, [])

    def test_approval_after_the_check_starts_the_worker(self):
        self.plan()
        self.tick()
        self.tick()
        self.result(status="ok", findings=[])
        self.tick()
        self.gh.add_label(7, "plan-approved")
        self.tick()
        self.assertEqual(self.state("a"), "in_progress")
        self.assertEqual(self.claude.launched[-1]["agent"], "aiflow:worker")


class TaskDates(ProjectCase):
    def test_state_gives_the_creation_time_and_the_last_change(self):
        self.add("a")
        self.patch("a", created_at=ago(120), state_at=ago(120), history=[{"at": ago(120), "event": "created"}])
        row = aiflow.build_state(self.store)["tasks"][0]
        self.assertEqual(row["created_at"], row["updated_at"])
        self.tick()  # задача ушла в планирование: обновление — сейчас, создание — прежнее
        row = aiflow.build_state(self.store)["tasks"][0]
        self.assertEqual(row["created_at"], self.task("a")["created_at"])
        self.assertGreater(aiflow.parse_iso(row["updated_at"]), aiflow.parse_iso(row["created_at"]))

    def test_an_amendment_counts_as_an_update(self):
        t = {"created_at": ago(60), "state_at": ago(50), "amendments": [{"at": ago(5)}]}
        self.assertEqual(aiflow.task_updated_at(t), t["amendments"][0]["at"])

    def test_status_table_shows_both_dates(self):
        self.add("a")
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            aiflow.print_status(aiflow.build_state(self.store))
        head = out.getvalue().splitlines()[1]
        self.assertIn("создана", head)
        self.assertIn("обновлена", head)
        self.assertEqual(aiflow.fmt_when(None), "—")


class Notify(unittest.TestCase):
    def test_default_tells_the_orchestrator_only_answers(self):
        cfg = aiflow.DEFAULT_CONFIG
        self.assertTrue(aiflow.should_notify(cfg, "answered"))
        for kind in ("plan_ready", "needs_human", "merged", "cancelled", "error"):
            self.assertFalse(aiflow.should_notify(cfg, kind), kind)
        self.assertFalse(aiflow.notify_status(cfg))

    def test_levels(self):
        self.assertTrue(aiflow.should_notify({"notify": "important"}, "needs_human"))
        self.assertFalse(aiflow.should_notify({"notify": "important"}, "started"))
        self.assertTrue(aiflow.notify_status({"notify": "important"}))
        self.assertTrue(aiflow.should_notify({"notify": "all"}, "started"))
        self.assertFalse(aiflow.should_notify({"notify": "none"}, "answered"))
        self.assertFalse(aiflow.notify_status({"notify": "none"}))
        self.assertEqual(aiflow.notify_level({"notify": "что-то"}), "answers")


class SessionTab(unittest.TestCase):
    def test_title_is_the_task_name_and_safe_for_the_terminal(self):
        import aiflow_ui
        title = aiflow_ui.session_title({"id": "csv-export", "title": "Экспорт; в \"CSV\" & <b>"}, "abc123")
        self.assertTrue(title.startswith("csv-export: Экспорт"))
        for ch in ';"&<>|':
            self.assertNotIn(ch, title)
        self.assertEqual(aiflow_ui.session_title({"id": "a", "title": "a"}, "s1"), "a")
        self.assertEqual(aiflow_ui.session_title(None, "s1"), "aiflow s1")
        self.assertLessEqual(len(aiflow_ui.session_title({"id": "a", "title": "я" * 200}, "s1")), 60)


class Pauses(ProjectCase):
    def pauses(self) -> list[str]:
        return sorted(self.store.queue()["pauses"])

    def test_reasons_do_not_overwrite_each_other(self):
        self.store.command({"cmd": "pause"})
        self.tick()
        self.add("a")
        self.tick()
        self.assertEqual(self.state("a"), "new")
        q = self.store.queue()
        q["pauses"]["rate_limit"] = {"at": ago(40), "until": ago(10), "note": ""}
        self.store.save_queue(q)
        events = self.tick()
        self.assertEqual(self.pauses(), ["manual"])  # лимит истёк — ручная пауза осталась
        self.assertNotIn("unpaused", self.kinds(events))
        self.assertEqual(self.state("a"), "new")

    def test_red_base_branch_holds_reviews_and_green_releases_them(self):
        self.gh.push_run = {"status": "completed", "conclusion": "failure", "url": "u"}
        self.add("a")
        events = self.tick()
        self.assertEqual(self.pauses(), ["integration_red"])
        self.assertIn("paused", self.kinds(events))
        self.assertEqual(self.state("a"), "planning")  # планировать красная ветка не мешает
        self.assertEqual(self.kinds(self.tick()).count("paused"), 0)  # не повторяем каждый проход
        self.store.command({"cmd": "resume"})
        self.tick()
        self.assertEqual(self.pauses(), ["integration_red"])  # ручное «продолжить» красную ветку не снимает
        self.assertEqual(self.store.queue()["pauses"]["integration_red"]["note"], "u")  # адрес сборки — для панели
        self.gh.push_run = {"status": "completed", "conclusion": "success"}
        events = self.tick()
        self.assertEqual(self.pauses(), [])
        self.assertIn("unpaused", self.kinds(events))

    def test_manual_resume_with_the_red_branch_left(self):
        self.gh.push_run = {"status": "completed", "conclusion": "failure"}
        self.store.command({"cmd": "pause"})
        self.add("a")
        self.tick()
        self.assertEqual(self.pauses(), ["integration_red", "manual"])
        self.assertEqual(self.state("a"), "new")  # ручная пауза держит всё
        self.store.command({"cmd": "resume"})
        events = self.tick()
        self.assertEqual(self.pauses(), ["integration_red"])
        text = next(e["text"] for e in events if e["kind"] == "unpaused")  # очередь пошла: это не «пауза осталась»
        self.assertIn("ревью и мерж ждут", text)
        self.assertEqual(self.state("a"), "planning")

    def test_queue_file_of_the_old_version(self):
        aiflow.write_json(self.root / ".aiflow" / "queue.json",
                          {"paused": {"reason": "manual", "at": ago(5), "until": None}, "review_lock": "x"})
        q = self.store.queue()
        self.assertEqual(sorted(q["pauses"]), ["manual"])
        self.assertEqual(q["review_locks"], ["x"])
        self.assertEqual(q["paused"]["reason"], "manual")

    def test_primary_pause_for_the_panel(self):
        q = aiflow.sync_queue({"pauses": {"rate_limit": {"at": ago(9), "until": ago(-20)},
                                          "manual": {"at": ago(1), "until": None}}, "review_locks": ["a", "b"]})
        self.assertEqual(q["paused"]["reason"], "manual")
        self.assertEqual(q["paused"]["reasons"], ["manual", "rate_limit"])
        self.assertEqual(q["review_lock"], "a")
        self.assertIsNone(aiflow.sync_queue({"pauses": {}})["paused"])


class RateLimit(ProjectCase):
    def start(self) -> str:
        self.add("a")
        self.tick()
        return self.sid("a", "planner")

    def test_stopped_session_with_limit_text_pauses_the_queue(self):
        sid = self.start()
        self.claude.log_text = "You've hit your usage limit. Resets at 5pm."
        self.claude.finish_turn(sid, "stopped")
        self.tick()
        self.assertIn("rate_limit", self.store.queue()["pauses"])
        self.assertEqual(self.state("a"), "planning")

    def test_blocked_session_still_tells_the_user(self):
        sid = self.start()
        self.claude.log_text = "the rate limit middleware returns 429"
        self.claude.sessions[sid].update(state="blocked", waitingFor="разрешение на команду")
        events = self.tick()
        self.assertIn("needs_input", self.kinds(events))

    def test_session_that_only_ended_its_turn_is_not_shown_as_waiting(self):
        # так было в жизни: планировщик отчитался о плане, его сессия стала «blocked», и до прохода очереди,
        # который разобрал отчёт, в «Ждут вас» на несколько секунд появлялось «сессия ждёт ответа (вопрос)»
        sid = self.start()
        row = aiflow.build_state(self.store, {sid: {"state": "blocked"}})["tasks"][0]
        self.assertIsNone(row["needs"])
        # отчёта нет, сессия стоит: проход очереди записывает её вопрос — теперь задача ждёт пользователя
        self.claude.sessions[sid]["state"] = "blocked"
        self.claude.log_text = "Which of the two layouts do you want?"
        with mock.patch.object(aiflow_dispatcher, "last_words", return_value="Which of the two layouts do you want?"):
            events = self.tick()
        self.assertIn("needs_input", self.kinds(events))
        row = aiflow.build_state(self.store, self.claude.agents())["tasks"][0]
        self.assertEqual(row["needs"], "сессия ждёт ответа: Which of the two layouts do you want?")

    def test_answered_question_is_not_shown_again_when_the_session_ends_its_next_turn(self):
        sid = self.start()
        self.claude.sessions[sid]["state"] = "blocked"
        with mock.patch.object(aiflow_dispatcher, "last_words", return_value="Which layout?"):
            self.tick()
        self.assertEqual(self.task("a")["waits"]["text"], "Which layout?")
        self.claude.sessions[sid]["state"] = "working"  # пользователь ответил, сессия пошла дальше
        self.tick()
        self.assertNotIn("waits", self.task("a"))
        row = aiflow.build_state(self.store, {sid: {"state": "blocked"}})["tasks"][0]
        self.assertIsNone(row["needs"])  # закончила следующий ход: старый вопрос не возвращается

    def test_blocked_session_of_a_finished_task_does_not_wait_for_the_user(self):
        sid = self.start()
        live = {sid: {"state": "blocked", "waitingFor": "ответ"}}
        self.assertIn("ждёт ответа", aiflow.build_state(self.store, live)["tasks"][0]["needs"])
        t = self.task("a")
        t["state"] = "merged"
        self.store.save_task(t)
        self.assertIsNone(aiflow.build_state(self.store, live)["tasks"][0]["needs"])

    def test_words_far_above_the_end_of_the_log_are_ignored(self):
        sid = self.start()
        self.claude.log_text = "реализуем rate limit для API\n" + "x" * 5000
        self.claude.finish_turn(sid, "stopped")
        self.tick()
        self.assertEqual(self.store.queue()["pauses"], {})
        self.assertEqual(len(self.claude.resumed), 1)  # обычное автовозобновление

    def test_same_session_cannot_pause_forever(self):
        # «лимит» узнан по словам в выводе, а это слова самой задачи: после пауз сессию будят, она снова
        # останавливается с теми же словами — после LIMIT_HITS_MAX раз это уже не лимит
        sid = self.start()
        self.claude.log_text = "rate limit"
        for n in range(aiflow.LIMIT_HITS_MAX):
            self.claude.finish_turn(sid, "stopped")
            self.tick()
            q = self.store.queue()
            self.assertIn("rate_limit", q["pauses"])
            q["pauses"] = {}
            self.store.save_queue(q)
            self.tick()
            self.assertEqual(len(self.claude.resumed), n + 1)  # пауза снята: сессию разбудили
        self.claude.finish_turn(sid, "stopped")
        t = self.task("a")
        t["sessions"]["planner"][-1]["resumed_at"] = ago(5)  # после последнего пробуждения прошло время
        self.store.save_task(t)
        self.tick()
        self.assertEqual(self.store.queue()["pauses"], {})
        self.assertEqual(len(self.claude.resumed), aiflow.LIMIT_HITS_MAX + 1)  # обычное автовозобновление

    def test_bare_number_is_not_a_limit(self):
        self.assertIsNone(aiflow.LIMIT_RE.search("порт 4290, код 429 в таблице"))
        self.assertIsNotNone(aiflow.LIMIT_RE.search("API Error: 429 too many"))
        self.assertIsNotNone(aiflow.LIMIT_RE.search("usage limit reached"))


class Dependencies(ProjectCase):
    def test_dependent_waits_for_merge(self):
        self.add("a")
        self.add("b", depends_on=["a"])
        self.tick()
        self.assertEqual(self.state("b"), "new")
        self.patch("a", state="merged", cleaned=True)
        self.tick()
        self.assertEqual(self.state("b"), "planning")

    def test_cancelled_dependency_is_reported(self):
        self.add("a")
        self.add("b", depends_on=["a"])
        self.patch("a", state="cancelled", cleaned=True)
        events = self.tick()
        self.assertEqual(self.state("b"), "needs_human")
        self.assertIn("needs_human", self.kinds(events))
        self.assertIn("a", self.task("b")["human_reason"])

    def test_cycle_detection(self):
        mk = lambda i, deps: {"id": i, "depends_on": deps}  # noqa: E731
        self.assertEqual(aiflow.dependency_cycle([mk("a", ["b"]), mk("b", ["c"]), mk("c", [])]), [])
        self.assertEqual(aiflow.dependency_cycle([mk("a", ["a"])]), ["a", "a"])
        cycle = aiflow.dependency_cycle([mk("a", ["b"]), mk("b", ["c"]), mk("c", ["a"]), mk("d", ["x"])])
        self.assertEqual(cycle[0], cycle[-1])
        self.assertEqual(set(cycle), {"a", "b", "c"})

    def enqueue(self, items, separate=True, **more) -> None:
        path = self.tmp / "tasks.json"
        path.write_text(json.dumps(items, ensure_ascii=False), encoding="utf-8")
        with contextlib.redirect_stdout(io.StringIO()):
            aiflow.cmd_enqueue(argparse.Namespace(file=str(path), separate=separate, **more), self.root)

    def test_only_one_task_fixes_the_base_branch(self):
        self.enqueue([{"id": "fix-ci", "text": "почини CI на master", "base_fix": True},
                      {"id": "talk", "text": "обсудим", "kind": "discuss", "base_fix": True},
                      {"id": "plain", "text": "обычная", "base_fix": "yes"}])
        self.assertTrue(self.store.task("fix-ci")["base_fix"])
        self.assertNotIn("base_fix", self.store.task("talk"))  # обсуждение ничего не чинит
        self.assertNotIn("base_fix", self.store.task("plain"))
        with self.assertRaisesRegex(aiflow.AiflowError, "fix-ci already fixes the red base branch"):
            self.enqueue([{"id": "fix-ci-2", "text": "поправь CI", "base_fix": True}])
        self.assertIsNone(self.store.task("fix-ci-2"))

    def test_idle_session_that_calls_itself_working_has_ended_its_turn(self):
        idle = aiflow.settled_session({"id": "s", "state": "working", "status": "idle"})
        self.assertEqual(idle["state"], "done")
        for live in ({"id": "s", "state": "working"}, {"id": "s", "state": "working", "status": "busy"},
                     {"id": "s", "state": "blocked", "status": "idle"}):
            self.assertEqual(aiflow.settled_session(live), live)

    def test_split_queues_the_other_parts_of_a_task(self):
        parts = [{"id": "p2", "text": "вторая часть", "depends_on": ["big"]},
                 {"id": "p3", "text": "третья часть", "depends_on": ["p2"]}]
        with self.assertRaisesRegex(aiflow.AiflowError, "no task big"):
            self.enqueue(parts, separate=False, split_of="big")
        self.assertEqual(self.store.tasks(), [])
        self.add("big")
        self.patch("big", ui="docs/design", worker_model="opus", pr=7)
        self.enqueue(parts, separate=False, split_of="big", title="Первая часть")  # флаг --separate частям не нужен
        p2, p3, big = self.store.task("p2"), self.store.task("p3"), self.store.task("big")
        self.assertEqual((p2["split_of"], p2["ui"], p2["worker_model"], p2["depends_on"]), ("big", "docs/design", "opus", ["big"]))
        self.assertEqual((p3["split_of"], p3["depends_on"]), ("big", ["p2"]))
        self.assertEqual((big["split_into"], big["title"]), (["p2", "p3"], "Первая часть"))
        self.patch("big", state="plan_review")
        self.patch("p2", state="plan_review", pr=8)
        needs = {r["id"]: r["needs"] for r in aiflow.build_state(self.store)["tasks"]}
        self.assertEqual(needs["big"], "обсудить и одобрить план первой части (всего частей: 3; остальные: p2, p3)")
        self.assertEqual(needs["p2"], "обсудить и одобрить план этой части задачи big")
        self.assertIn("part of task big", aiflow.planner_prompt(self.store, p2, self.store.config()))
        self.assertIn("PR #7", aiflow.split_note(self.store, p2))
        self.assertEqual(aiflow.split_note(self.store, big), "")
        row = {r["id"]: r for r in aiflow.build_state(self.store)["tasks"]}
        self.assertEqual((row["p2"]["split_of"], row["big"]["split_into"]), ("big", ["p2", "p3"]))
        self.patch("big", state="merged")
        with self.assertRaisesRegex(aiflow.AiflowError, "no task big"):
            self.enqueue([{"id": "p4", "text": "ещё"}], split_of="big")

    def test_several_tasks_in_one_call_need_the_separate_flag(self):
        two = [{"id": "x1", "text": "one"}, {"id": "x2", "text": "two"}]
        with self.assertRaisesRegex(aiflow.AiflowError, "numbered list"):
            self.enqueue(two, separate=False)
        self.assertIsNone(self.store.task("x1"))
        self.enqueue(two)
        self.assertIsNotNone(self.store.task("x2"))
        self.enqueue([{"id": "x3", "text": "alone"}], separate=False)
        self.assertIsNotNone(self.store.task("x3"))

    def test_enqueue_rejects_a_cycle_and_a_cancelled_dependency(self):
        with self.assertRaisesRegex(aiflow.AiflowError, "цикл"):
            self.enqueue([{"id": "a", "text": "t", "depends_on": ["b"]}, {"id": "b", "text": "t", "depends_on": ["a"]}])
        self.assertEqual(self.store.tasks(), [])
        self.add("old")
        self.patch("old", state="cancelled")
        with self.assertRaisesRegex(aiflow.AiflowError, "снята"):
            self.enqueue([{"id": "n", "text": "t", "depends_on": ["old"]}])
        self.enqueue([{"id": "x", "text": "t"}, {"id": "y", "text": "t", "depends_on": ["x"]}])
        self.assertEqual(sorted(t["id"] for t in self.store.tasks()), ["old", "x", "y"])


class Cost(ProjectCase):
    M = 1_000_000

    def test_price_depends_on_model_and_cache(self):
        table = aiflow.price_table()
        u = {"input": self.M, "output": self.M, "cache_read": self.M, "cache_write": self.M, "cache_write_1h": 0}
        # sonnet 5.5: вход 2, выход 10, чтение кэша 0.10, запись на 5 минут 2 × 1.25
        self.assertAlmostEqual(aiflow.usage_cost("claude-sonnet-5-5", u, table), 2 + 10 + 0.10 + 2.5)
        # opus 5.5: 4, 20, 0.20, запись 4 × 1.25
        self.assertAlmostEqual(aiflow.usage_cost("claude-opus-5-5", u, table), 4 + 20 + 0.20 + 5)
        hour = {**u, "cache_write_1h": self.M}  # вся запись — на час: × 2
        self.assertAlmostEqual(aiflow.usage_cost("claude-sonnet-5-5", hour, table), 2 + 10 + 0.10 + 4)
        half = {**u, "cache_write_1h": self.M // 2}
        self.assertAlmostEqual(aiflow.usage_cost("claude-sonnet-5-5", half, table), 2 + 10 + 0.10 + 1.25 + 2)

    def test_model_is_matched_by_the_longest_prefix(self):
        table = aiflow.price_table()
        self.assertEqual(aiflow.model_price("claude-opus-5-5", table)[0], 4.0)
        self.assertEqual(aiflow.model_price("claude-opus-5", table)[0], 5.0)
        self.assertEqual(aiflow.model_price("claude-sonnet-5-5[1m]", table)[0], 2.0)
        self.assertEqual(aiflow.model_price("claude-opus-4-8", table)[0], 5.0)
        self.assertIsNone(aiflow.model_price("deepseek-chat", table))
        self.assertIsNone(aiflow.usage_cost("?", {"input": 5}, table))

    def test_own_prices_from_the_global_config(self):
        aiflow.write_json(aiflow.aiflow_home() / "config.json",
                          {"prices": {"deepseek": {"input": 1, "output": 2}, "claude-opus-5-5": {"input": 40, "output": 0,
                                                                                                "cache_read": 0}, "bad": 5}})
        table = aiflow.price_table()
        self.assertEqual(table["deepseek"], (1.0, 2.0, 0.1))
        self.assertAlmostEqual(aiflow.usage_cost("claude-opus-5-5", {"input": self.M}, table), 40)
        self.assertNotIn("bad", table)

    def test_session_in_two_roles_is_counted_once(self):
        """Планировщик сделал задачу сам: его сессия записана и как исполнитель — расход не должен обнулиться."""
        folder = self.tmp / "claude" / "projects" / "p"
        folder.mkdir(parents=True)
        msg = {"message": {"id": "m1", "model": "claude-opus-5-5", "usage": {"input_tokens": 1000, "output_tokens": 500}}}
        (folder / "uuid-s1.jsonl").write_text(json.dumps(msg), encoding="utf-8")
        self.add("a")
        self.tick()
        self.gh.add_pr(7, "a", body="Что сделано")
        self.report("a", "planner", "ready_for_review", 7)
        self.claude.finish_turn(self.sid("a", "planner"))
        self.tick()
        self.tick()
        self.assertEqual(self.task("a")["sessions"]["worker"][-1]["id"], self.sid("a", "planner"))
        row = aiflow.build_state(self.store)["tasks"][0]
        self.assertEqual(row["usage"]["claude-opus-5-5"]["output"], 500)
        self.assertEqual(row["tokens"], 1500)

    def test_task_and_project_totals(self):
        new = {"input": self.M, "output": 0, "cache_read": 0, "cache_write": 0, "cache_write_1h": 0}
        old = {"input": 0, "output": 0, "cache_read": 0, "cache_write": self.M}  # запись старой версии, без разбивки
        self.add("a", usage={"s1": {"role": "worker", "model": "claude-sonnet-5-5",
                                    "models": {"claude-sonnet-5-5": new, "mystery-model": new}}})
        self.add("b", usage={"s2": {"role": "planner", "model": "claude-opus-5-5", "models": {"claude-opus-5-5": old}},
                             "s3": {"role": "worker", "model": "claude-sonnet-5-5", "models": {"claude-sonnet-5-5": new}}})
        st = aiflow.build_state(self.store)
        a, b = st["tasks"]
        self.assertAlmostEqual(a["cost"], 2.0)  # модель без цены в сумму не входит
        self.assertIsNone(a["usage"]["mystery-model"]["cost"])
        self.assertAlmostEqual(b["cost"], 8.0 + 2.0)  # старая запись кэша считается часовой: 4 × 2
        self.assertAlmostEqual(st["cost"], 12.0)
        self.assertEqual(st["unpriced"], ["mystery-model"])
        self.assertEqual(st["usage"]["claude-sonnet-5-5"]["input"], 2 * self.M)
        self.assertAlmostEqual(st["usage"]["claude-sonnet-5-5"]["cost"], 4.0)


class ReviewerUsage(ProjectCase):
    def run_of(self, **kw) -> dict:
        return {"session": "ses_1", "round": 1, "model": "opencode-go/deepseek", "input": 1000, "output": 200,
                "cache_read": 5000, "cache_write": 0, "cost": 0.02, **kw}

    def test_reviewer_spend_joins_the_task_and_project_totals(self):
        self.to_ready("a", 1, files=["a.py"])
        aiflow.write_json(self.root / ".aiflow" / "a" / "reviewer.json",
                          {"runs": [self.run_of(), self.run_of(session="ses_2", round=2, cost=0.03)]})
        self.tick()
        st = aiflow.build_state(self.store)
        task = st["tasks"][0]
        self.assertAlmostEqual(task["usage"]["opencode-go/deepseek"]["cost"], 0.05)  # цена — от opencode, не из прайса
        self.assertEqual(task["usage"]["opencode-go/deepseek"]["input"], 2000)
        self.assertAlmostEqual(task["cost"], 0.05)
        self.assertAlmostEqual(st["cost"], 0.05)
        self.assertEqual(st["unpriced"], [])
        self.assertEqual(task["reviewer_session"], "ses_2")

    def test_last_round_is_counted_when_the_pr_merges(self):
        self.to_ready("a", 1, files=["a.py"])
        self.tick()
        aiflow.write_json(self.root / ".aiflow" / "a" / "reviewer.json", {"runs": [self.run_of()]})
        self.gh.prs[1]["state"] = "MERGED"
        self.tick()
        self.assertEqual(self.state("a"), "merged")
        self.assertAlmostEqual(aiflow.build_state(self.store)["tasks"][0]["cost"], 0.02)

    def test_activity_shows_what_the_reviewer_is_doing(self):
        import os
        self.to_ready("a", 1, files=["a.py"])
        self.tick()
        aiflow.write_json(self.root / ".aiflow" / "a" / "phase.json",
                          {"pid": os.getpid(), "at": aiflow.iso(), "since": aiflow.iso(), "phase": "reviewer", "round": 2,
                           "doing": "читает Import.cs", "steps": 7, "tokens": 66000})
        task = aiflow.build_state(self.store, self.claude.agents())["tasks"][0]
        self.assertEqual(task["activity"], "ревьюер opencode, раунд 2/5: читает Import.cs, шаг 7, 66k токенов")


class SessionModel(ProjectCase):
    def test_woken_session_keeps_the_model_it_was_started_with(self):
        self.add("a")
        self.tick()
        entry = self.task("a")["sessions"]["planner"][-1]
        self.assertEqual((entry["model"], entry["effort"]), ("opus", "medium"))
        self.claude.finish_turn(self.sid("a", "planner"), minutes_ago=5)
        self.tick()  # напоминание об отчёте — это пробуждение
        self.assertEqual((self.claude.resumed[-1]["model"], self.claude.resumed[-1]["effort"]), ("opus", "medium"))

    def test_planner_that_did_the_task_reviews_on_its_own_model(self):
        """Иначе сессия Opus просыпается на ревью под моделью по умолчанию и заново кэширует весь диалог."""
        self.add("a")
        self.tick()
        self.gh.add_pr(7, "a", body="Что сделано")
        self.report("a", "planner", "ready_for_review", 7)
        self.claude.finish_turn(self.sid("a", "planner"))
        self.tick()
        self.assertEqual(self.state("a"), "in_review")
        self.assertEqual(self.claude.resumed[-1]["model"], "opus")

    def test_named_model_survives_a_wake(self):
        self.add("a", planner_model="fable", planner_effort="high")
        self.tick()
        self.claude.finish_turn(self.sid("a", "planner"), minutes_ago=5)
        self.tick()
        self.assertEqual((self.claude.resumed[-1]["model"], self.claude.resumed[-1]["effort"]), ("fable", "high"))

    def test_sessions_recorded_before_this_version_get_the_configured_model(self):
        self.to_ready("a", 1, files=["a.py"])  # запись исполнителя без поля model
        self.tick()
        self.assertEqual(self.claude.resumed[-1]["model"], "sonnet")
        self.to_ready("b", 2, files=["b.py"])
        t = self.task("b")
        t["self_executed"] = True
        t["sessions"]["worker"][-1]["name"] = "planner: b"  # сессия планировщика, который сделал задачу сам
        self.store.save_task(t)
        self.tick()
        self.assertEqual(self.claude.resumed[-1]["model"], "opus")


class AutoReview(ProjectCase):
    """Ревью без пробуждения модели, когда ветка PR не отстаёт от базовой."""

    def ready(self, tid: str = "a", pr: int = 1) -> None:
        self.to_ready(tid, pr, files=[f"{tid}.py"])
        t = self.task(tid)
        t["sessions"]["worker"][-1]["cwd"] = str(self.tmp)  # рабочая копия задачи
        self.store.save_task(t)

    def finish_review(self, status: str, tid: str = "a") -> None:
        aiflow.write_json(self.root / ".aiflow" / tid / "review.json", {"at": ago(-0.05), "pr": 1, "status": status})

    def test_up_to_date_branch_is_reviewed_without_waking_the_session(self):
        self.ready()
        self.gh.behind_by = 0
        self.tick()
        self.assertEqual(self.state("a"), "in_review")
        self.assertEqual(self.spawned, [{"task": "a", "pr": 1, "cwd": str(self.tmp)}])
        self.assertEqual(self.claude.resumed, [])
        self.assertEqual(self.store.queue()["review_locks"], ["a"])
        row = aiflow.build_state(self.store, self.claude.agents())["tasks"][0]
        self.assertEqual(row["activity"], "aiflow запускает ревью")

    def test_idle_session_during_auto_review_is_not_a_problem(self):
        self.ready()
        self.gh.behind_by = 0
        self.tick()
        self.age("a", 30)  # сессия давно «закончила ход» — так и должно быть, ревью ведёт aiflow
        self.patch("a", auto_review={**self.task("a")["auto_review"], "at": aiflow.iso()})
        with mock.patch.object(aiflow_core, "process_start", lambda pid: None):
            self.tick()
        self.assertEqual(self.state("a"), "in_review")
        self.assertEqual(self.claude.resumed, [])

    def test_approval_arrives_as_usual(self):
        self.ready()
        self.gh.behind_by = 0
        self.tick()
        self.finish_review("approved")
        self.report("a", "worker", "approved", 1)
        self.tick()
        t = self.task("a")
        self.assertEqual(t["approved_sha"], "sha1")
        self.assertNotIn("auto_review", t)
        self.assertEqual(self.claude.resumed, [])
        self.gh.prs[1]["state"] = "MERGED"
        self.tick()
        self.assertEqual(self.state("a"), "merged")

    def test_findings_wake_the_worker_with_the_result(self):
        self.ready()
        self.gh.behind_by = 0
        self.tick()
        self.finish_review("changes_requested")
        self.tick()
        self.assertEqual(self.state("a"), "in_review")
        self.assertEqual(len(self.claude.resumed), 1)
        prompt = self.claude.resumed[0]["prompt"]
        self.assertIn("changes_requested", prompt)
        self.assertIn("review.json", prompt)
        self.assertNotIn("auto_review", self.task("a"))
        self.tick()
        self.assertEqual(len(self.claude.resumed), 1)  # дальше цикл ведёт исполнитель

    def review_news(self, events: list[dict]) -> list[str]:
        return [e["text"] for e in events if e["kind"] == "review"]

    def test_each_review_result_is_told_in_the_feed_once(self):
        self.ready()
        self.gh.behind_by = 0
        self.tick()
        aiflow.write_json(self.root / ".aiflow" / "a" / "review.json", {
            "at": ago(-0.05), "pr": 1, "round": 1, "status": "changes_requested",
            "comments": [{"severity": "blocking", "text": "x"}, {"severity": "nit", "text": "y"}]})
        self.assertEqual(self.review_news(self.tick()),
                         ["a: ревью, раунд 1: замечаний 2, из них блокирующих 1 — исполнитель правит"])
        self.assertEqual(self.review_news(self.tick()), [])
        # второй заход ведёт исполнитель: его итог приходит тем же файлом
        aiflow.write_json(self.root / ".aiflow" / "a" / "review.json",
                          {"at": ago(-0.1), "pr": 1, "round": 2, "status": "approved"})
        self.report("a", "worker", "approved", 1)
        self.assertEqual(self.review_news(self.tick()), ["a: ревьюер одобрил PR #1, раунд 2"])
        self.assertNotIn("review", aiflow_core.NOTIFY_KINDS)

    def test_red_build_of_the_pr_is_told_in_the_feed(self):
        self.ready()
        self.gh.behind_by = 0
        self.tick()
        aiflow.write_json(self.root / ".aiflow" / "a" / "review.json",
                          {"at": ago(-0.05), "pr": 1, "round": 0, "status": "ci_failed", "failed": ["backend"]})
        self.assertEqual(self.review_news(self.tick()), ["a: сборка PR #1 красная (backend) — исполнитель чинит"])

    def test_result_of_an_earlier_review_visit_is_not_told(self):
        self.ready()
        self.gh.behind_by = 0
        aiflow.write_json(self.root / ".aiflow" / "a" / "review.json",
                          {"at": ago(10), "pr": 1, "round": 1, "status": "changes_requested", "comments": []})
        self.assertEqual(self.review_news(self.tick()) + self.review_news(self.tick()), [])

    def test_terminal_failure_goes_to_human_without_a_wake(self):
        self.ready()
        self.gh.behind_by = 0
        self.tick()
        self.finish_review("error")
        self.patch("a", review_retried=True)  # первый сбой aiflow уже повторил сам
        self.report("a", "worker", "error", 1, summary="ревьюер не вернул валидный JSON")
        self.tick()
        self.assertEqual(self.state("a"), "needs_human")
        self.assertEqual(self.claude.resumed, [])

    def test_branch_behind_base_wakes_the_worker_for_a_merge(self):
        self.ready()
        self.gh.behind_by = 2
        self.tick()
        self.assertEqual(self.spawned, [])
        self.assertIn("git merge origin/", self.claude.resumed[0]["prompt"])
        self.assertNotIn("force-with-lease", self.claude.resumed[0]["prompt"])
        self.assertEqual(self.state("a"), "in_review")

    def test_unknown_or_disabled_falls_back_to_the_worker(self):
        self.ready()
        self.gh.behind_by = None  # GitHub не сказал, отстаёт ли ветка
        self.tick()
        self.assertEqual((self.spawned, len(self.claude.resumed)), ([], 1))
        aiflow.write_json(self.root / ".aiflow" / "config.json", {"auto_review": False})
        self.ready("b", 2)
        self.gh.behind_by = 0
        self.tick()
        self.assertEqual(self.spawned, [])
        self.assertEqual(self.state("b"), "in_review")

    def test_review_process_that_died_hands_over_to_the_worker(self):
        self.ready()
        self.gh.behind_by = 0
        self.spawn_pid = 0x7FFFFFF0  # такого процесса нет
        self.tick()
        self.patch("a", auto_review={**self.task("a")["auto_review"], "at": ago(3)})
        self.tick()
        self.assertEqual(len(self.claude.resumed), 1)
        self.assertNotIn("auto_review", self.task("a"))
        self.assertEqual(self.state("a"), "in_review")

    def test_retry_forgets_a_stale_auto_review(self):
        self.ready()
        self.gh.behind_by = 0
        self.tick()
        self.finish_review("error")
        self.report("a", "worker", "error", 1, summary="сбой")
        self.tick()
        self.gh.behind_by = 3
        self.store.command({"cmd": "retry", "id": "a"})
        self.tick()
        self.assertNotIn("auto_review", self.task("a"))
        self.assertEqual(self.state("a"), "in_review")


class PlannerInstructions(ProjectCase):
    """Правила плана и разговора вынесены из planner.md в файлы, которые планировщик читает по надобности."""

    def test_parts_exist_and_launch_prompts_point_at_them(self):
        self.assertTrue(aiflow.PLANNER_PLAN_MD.is_file())
        self.assertTrue(aiflow.PLANNER_TALK_MD.is_file())
        t = self.add("a")
        cfg = self.store.config()
        task_prompt = aiflow.planner_prompt(self.store, t, cfg)
        self.assertIn(str(aiflow.PLANNER_PLAN_MD), task_prompt)
        self.assertIn(str(aiflow.WORKER_MD), task_prompt)
        self.assertNotIn(str(aiflow.PLANNER_TALK_MD), task_prompt)  # обычной задаче правила разговора не нужны
        for build in (aiflow.ask_prompt, aiflow.discuss_prompt):
            text = build(self.store, t, cfg)
            self.assertIn(str(aiflow.PLANNER_TALK_MD), text)
            self.assertIn(str(aiflow.PLANNER_PLAN_MD), text)

    def test_core_file_has_no_plan_template_and_parts_have_it(self):
        core = (aiflow.PLUGIN_ROOT / "agents" / "planner.md").read_text(encoding="utf-8")
        plan = aiflow.PLANNER_PLAN_MD.read_text(encoding="utf-8")
        talk = aiflow.PLANNER_TALK_MD.read_text(encoding="utf-8")
        self.assertNotIn("<!-- ai-plan v1 -->", core)
        self.assertNotIn("## Discussion mode", core)
        for needed in ("<!-- ai-plan v1 -->", "gh pr create --draft", "git switch --detach", "<!-- aiflow:planner -->"):
            self.assertIn(needed, plan)
        for needed in ("--status answered", "aiflow discussion", "aiflow enqueue"):
            self.assertIn(needed, talk)
        for needed in ("self_execute", "--status delegate", "Task assessment"):
            self.assertIn(needed, core)
        self.assertLess(len(core), 0.7 * (len(core) + len(plan) + len(talk)))

    def test_task_sessions_cannot_create_worktrees(self):
        for name in ("planner.md", "worker.md"):
            head = (aiflow.PLUGIN_ROOT / "agents" / name).read_text(encoding="utf-8").split("---")[1]
            self.assertIn("EnterWorktree", head, name)


class ServiceVersion(ProjectCase):
    """Служба одна и самой новой версии, кто бы её ни поднимал."""

    def install(self, *versions: str):
        import aiflow_service as svc
        cache = self.tmp / "cache" / "aiflow"
        for v in versions:
            (cache / v / "scripts").mkdir(parents=True)
            (cache / v / "scripts" / "aiflow.py").write_text("", encoding="utf-8")
        return svc, cache

    def test_newest_installed_version_is_found_next_to_this_one(self):
        svc, cache = self.install("0.2.9", "0.2.18", "0.2.46", "0.10.1", "not-a-version")
        with mock.patch.object(aiflow, "VERSION", "0.2.18"):
            version, script = svc.newest_install(cache / "0.2.18")
        self.assertEqual(version, "0.10.1")  # по числам, а не по алфавиту
        self.assertEqual(script, cache / "0.10.1" / "scripts" / "aiflow.py")

    def test_own_version_wins_when_nothing_newer_is_installed(self):
        svc, cache = self.install("0.2.18", "0.2.9")
        with mock.patch.object(aiflow, "VERSION", "0.2.18"):
            self.assertEqual(svc.newest_install(cache / "0.2.18")[0], "0.2.18")
        with mock.patch.object(aiflow, "VERSION", "0.3.0"):  # запуск из репозитория: соседних версий нет
            self.assertEqual(svc.newest_install(self.tmp / "repo" / "plugins" / "aiflow")[0], "0.3.0")

    def sha_install(self, cache: Path, name: str, at: float) -> Path:
        d = cache / name
        (d / "scripts").mkdir(parents=True)
        (d / "scripts" / "aiflow.py").write_text("", encoding="utf-8")
        (d / ".claude-plugin").mkdir()
        (d / ".claude-plugin" / "plugin.json").write_text('{"name": "aiflow"}', encoding="utf-8")
        os.utime(d / ".claude-plugin" / "plugin.json", (at, at))
        return d

    def test_installs_named_by_commit_are_ordered_by_install_time(self):
        svc, _ = self.install()
        cache = self.tmp / "plugins" / "cache" / "market" / "aiflow"
        old = self.sha_install(cache, "bbbbbbbbbbbb", 1_800_000_000)
        new = self.sha_install(cache, "aaaaaaaaaaaa", 1_800_000_600)
        (old / ".orphaned_at").write_text("", encoding="utf-8")  # папка старой установки меняется и после неё
        self.assertEqual(aiflow.install_rank(new), "0.3.1800000600")
        with mock.patch.object(aiflow, "VERSION", aiflow.install_rank(old)):
            version, script = svc.newest_install(old)
        self.assertEqual((version, script), ("0.3.1800000600", new / "scripts" / "aiflow.py"))

    def test_install_by_commit_is_newer_than_any_numbered_one(self):
        # служба 0.2.x не трогает службу без номера: для неё «0.3.…» новее, чем любая её установка
        svc, _ = self.install()
        cache = self.tmp / "plugins" / "cache" / "market" / "aiflow"
        (cache / "0.2.223" / "scripts").mkdir(parents=True)
        (cache / "0.2.223" / "scripts" / "aiflow.py").write_text("", encoding="utf-8")
        new = self.sha_install(cache, "aaaaaaaaaaaa", 1_800_000_000)
        with mock.patch.object(aiflow, "VERSION", "0.2.223"):
            self.assertEqual(svc.newest_install(cache / "0.2.223")[1], new / "scripts" / "aiflow.py")
        self.assertGreater(svc._version_tuple(aiflow.install_rank(new)), svc._version_tuple("0.2.223"))

    def test_checkout_without_a_version_is_never_newer(self):
        repo = self.tmp / "repo" / "plugins" / "aiflow"
        (repo / ".claude-plugin").mkdir(parents=True)
        (repo / ".claude-plugin" / "plugin.json").write_text('{"name": "aiflow"}', encoding="utf-8")
        self.assertEqual(aiflow.install_rank(repo), "0.0.0")

    def test_running_service_older_than_the_newest_install_is_outdated(self):
        svc, cache = self.install("0.2.18", "0.2.46")
        with mock.patch.object(aiflow, "VERSION", "0.2.18"), mock.patch.object(aiflow, "PLUGIN_ROOT", cache / "0.2.18"):
            self.assertTrue(svc.outdated({"version": "0.2.18"}))  # даже для монитора версии 0.2.18
            self.assertFalse(svc.outdated({"version": "0.2.46"}))
            self.assertFalse(svc.outdated(None))


class ProtectedNote(ProjectCase):
    """Исполнитель узнаёт защищённые пути из настройки проекта, а не из списка по умолчанию в своих правилах."""

    def worker_texts(self, t: dict, **cfg) -> list[str]:
        aiflow.write_json(self.root / ".aiflow" / "config.json", cfg)
        conf = self.store.config()
        return [aiflow.worker_prompt(self.store, {**t, "pr": 7}, conf), aiflow.direct_prompt(self.store, t, conf),
                aiflow_prompts.session_prompt(self.store, t, conf)]

    def test_empty_setting_allows_every_file(self):
        for text in self.worker_texts(self.add("a"), protected_paths=[]):
            self.assertIn("The project has no protected paths", text)

    def test_names_the_project_paths_and_the_allowed_ones(self):
        t = {**self.add("a"), "allowed_protected_paths": ["infra/**"]}
        for text in self.worker_texts(t, protected_paths=["infra/**", "db/**"]):
            self.assertIn("Protected paths of the project (protected_paths): infra/**, db/**.", text)
            self.assertIn("This task may change: infra/**.", text)


class SearchRule(ProjectCase):
    """Кто ищет по коду: подагент aiflow или сам проект — настройка explorer."""

    def prompts(self, **cfg) -> list[str]:
        aiflow.write_json(self.root / ".aiflow" / "config.json", cfg)
        conf = self.store.config()
        t = self.add("a")
        with_pr = {**t, "pr": 7}
        return [aiflow.planner_prompt(self.store, t, conf), aiflow.ask_prompt(self.store, t, conf),
                aiflow.discuss_prompt(self.store, t, conf), aiflow.worker_prompt(self.store, with_pr, conf),
                aiflow.direct_prompt(self.store, t, conf)]

    def test_rule_names_the_plugin_explorer_and_lsp_by_default(self):
        for text in self.prompts():
            self.assertIn("aiflow:explorer", text)
            self.assertIn("LSP", text)

    def test_rule_comes_right_after_the_task_file_line(self):
        """В конце длинного сообщения правило не замечали: сессия начинала искать раньше."""
        for text in self.prompts():
            lines = text.split("\n")
            at = next(i for i, ln in enumerate(lines) if aiflow.TASK_END in ln or "Task file" in ln)
            self.assertTrue(lines[at + 1].startswith("How to search the code"), lines[at + 1][:60])
            self.assertLess(text.index("How to search the code"), text.index("aiflow report"))

    def test_project_mode_points_to_the_project_rules(self):
        """Своего агента поиска aiflow не называет: иначе в сессии две инструкции о поиске, и они спорят. LSP — инструмент
        Claude Code, а не aiflow: он назван и здесь — без него исполнители искали символы grep'ом."""
        for text in self.prompts(explorer="project"):
            self.assertNotIn("aiflow:explorer", text)
            self.assertIn("LSP tool", text)
            self.assertIn("the project CLAUDE.md", text)
            self.assertIn("do not answer it with grep", text)

    def test_unknown_value_falls_back_to_the_plugin_agent(self):
        self.assertEqual(aiflow.explorer_mode({"explorer": "что-то"}), "aiflow")
        self.assertEqual(aiflow.explorer_mode({"explorer": "PROJECT"}), "project")
        self.assertEqual(aiflow.explorer_mode({}), "aiflow")

    def test_agent_files_do_not_hardcode_the_explorer(self):
        for rel in ("agents/planner.md", "agents/worker.md", "prompts/planner-talk.md"):
            self.assertNotIn("aiflow:explorer", (aiflow.PLUGIN_ROOT / rel).read_text(encoding="utf-8"), rel)

    def test_search_hook_is_the_guard_of_task_sessions(self):
        # прежний хук (любой текстовый поиск, во всех сессиях) убрали; нынешний — scripts/search_guard.py
        hooks = json.loads((aiflow.PLUGIN_ROOT / "hooks" / "hooks.json").read_text(encoding="utf-8"))["hooks"]
        for event in ("PreToolUse", "PostToolUse"):  # до команды — режим deny, после — напоминание (note)
            (entry,) = [e for e in hooks[event] if "aiflow-guard" in e["hooks"][0]["command"]]
            # до вызова ещё и ограда записи (write_fence.py): Write, Edit и их родня
            self.assertEqual(entry["matcher"], "Bash|Grep|Write|Edit|MultiEdit|NotebookEdit" if event == "PreToolUse"
                             else "Bash|Grep")
        self.assertTrue((aiflow.PLUGIN_ROOT / "bin" / "aiflow-guard").is_file())

    def test_worker_is_told_when_to_use_the_subagent_and_when_the_language_server(self):
        # так было в жизни: два вопроса сабагенту в начале, а потом 13 раз `git grep` с именем класса или функции
        text = " ".join((aiflow.PLUGIN_ROOT / "agents" / "worker.md").read_text(encoding="utf-8").split())
        for part in ("also when the search is limited to one directory",
                     "The name of a class, a method or a function is not a \"literal string\"",
                     "Send all of it in ONE message as parallel calls of the search subagent",
                     "One symbol in the middle of the work",
                     "load it one time with ToolSearch, `select:LSP`"):
            self.assertIn(part, text)

    def test_launched_session_gets_no_rule_in_project_mode(self):
        aiflow.write_json(self.root / ".aiflow" / "config.json", {"explorer": "project"})
        self.add("a")
        self.tick()
        self.assertNotIn("aiflow:explorer", self.claude.launched[-1]["prompt"])


class BoardSteps(ProjectCase):
    """Последний шаг доски — «Готово»: на нём стоит всякая законченная задача, пропущенные шаги бледные."""

    FINAL = aiflow.STAGES.index("done")

    def row(self, tid: str = "a") -> dict:
        return next(t for t in aiflow.build_state(self.store)["tasks"] if t["id"] == tid)

    def test_question_goes_from_the_plan_step_to_done(self):
        plan = aiflow.STAGES.index("planning")
        between = list(range(plan + 1, self.FINAL))
        self.add("a", kind="ask")
        self.assertEqual((self.row()["stage"], self.row()["skipped"]), (0, between))  # шаги после плана бледные заранее
        self.tick()
        self.assertEqual((self.row()["stage"], self.row()["skipped"]), (plan, between))
        self.report("a", "planner", "answered", summary="вот ответ")
        self.tick()
        self.assertEqual((self.row()["state"], self.row()["stage"], self.row()["skipped"]), ("answered", self.FINAL, between))
        self.patch("a", state="done")
        self.assertEqual((self.row()["stage"], self.row()["skipped"]), (self.FINAL, between))

    def test_question_that_became_a_plan_shows_the_whole_path(self):
        self.add("a", kind="ask")
        self.tick()
        self.gh.add_pr(7, "a")
        self.report("a", "planner", "plan_ready", 7, complexity="complex")
        self.tick()
        self.assertEqual(self.state("a"), "plan_review")
        self.assertEqual((self.row()["stage"], self.row()["skipped"]), (aiflow.STAGES.index("plan_review"), []))

    def test_ordinary_task_has_no_skipped_steps_until_it_skips_one(self):
        self.add("a")
        self.assertEqual(self.row()["skipped"], [])
        self.tick()
        self.assertEqual(self.row()["skipped"], [])

    def test_merged_task_stands_on_done_with_every_step_passed(self):
        self.to_plan_review("a", 7)
        self.gh.add_label(7, "plan-approved")
        self.tick()
        t = self.task("a")
        d = aiflow.Dispatcher(self.store, self.claude, self.gh)
        for st in ("ready", "in_review", "merged"):
            d.set_state(t, st)
        self.store.save_task(t)
        self.assertEqual((self.row()["stage"], self.row()["skipped"]), (self.FINAL, []))

    def test_delegated_task_skips_the_plan_discussion(self):
        self.add("a")
        self.tick()
        self.report("a", "planner", "delegate", summary="мелочь", details="указания")
        self.tick()
        self.assertEqual(self.state("a"), "in_progress")
        self.assertEqual(self.row()["skipped"], [aiflow.STAGES.index("plan_review")])

    def test_task_done_without_a_pr_skips_review_and_merge(self):
        self.add("a")
        self.tick()
        self.report("a", "planner", "done", summary="контейнер поднят")
        self.tick()
        self.assertEqual(self.state("a"), "done")
        self.assertEqual((self.row()["stage"], self.row()["skipped"]), (self.FINAL, [2, 3, 4, 5, 6]))

    def test_planner_that_did_the_task_itself_passed_the_implementation_step(self):
        t = {"state": "merged", "route": "self", "history": [
            {"from": None, "to": "new"}, {"from": "new", "to": "planning"}, {"from": "planning", "to": "ready"},
            {"from": "ready", "to": "in_review"}, {"from": "in_review", "to": "merged"}]}
        self.assertEqual(aiflow.board_position(t, True), (self.FINAL, [aiflow.STAGES.index("plan_review")]))

    def test_skipped_steps_survive_a_history_longer_than_it_is_kept(self):
        self.add("a")
        self.tick()
        self.report("a", "planner", "delegate", summary="мелочь", details="указания")
        self.tick()
        d = aiflow.Dispatcher(self.store, self.claude, self.gh)
        t = self.task("a")
        for _ in range(aiflow.HISTORY_KEEP):  # задача много раз ходит между реализацией и очередью ревью
            d.set_state(t, "ready")
            d.set_state(t, "in_progress")
        self.assertEqual(len(t["history"]), aiflow.HISTORY_KEEP)
        self.assertNotIn("planning", [h.get("to") for h in t["history"]])  # начало истории обрезано
        self.assertEqual(aiflow.board_position(t, True), (aiflow.STAGES.index("in_progress"), [aiflow.STAGES.index("plan_review")]))

    def test_task_of_an_older_version_with_a_cut_history_shows_early_steps_as_passed(self):
        t = {"state": "in_progress", "history": [{"from": "ready", "to": "in_progress"}] * aiflow.HISTORY_KEEP}
        self.assertEqual(aiflow.board_position(t, True), (aiflow.STAGES.index("in_progress"), []))

    def test_approved_pr_that_waits_for_the_merge_stands_on_the_merge_step(self):
        review, merge = aiflow.STAGES.index("in_review"), aiflow.STAGES.index("merged")
        t = {"state": "in_review", "stations": [0, 1, 2, 3, 4, 5]}
        self.assertEqual(aiflow.board_position(t, True), (review, []))
        t["approved_sha"] = "abc"  # одобрение само по себе шаг не двигает: коммит мог смениться, CI — упасть
        self.assertEqual(aiflow.board_position(t, True), (review, []))
        t["awaiting_merge"] = True
        self.assertEqual(aiflow.board_position(t, True), (merge, []))  # ревью пройдено, шаг «Ревью» — позади

    def test_cancelled_task_stays_where_it_stopped(self):
        t = {"state": "cancelled", "history": [{"from": "new", "to": "planning"}, {"from": "planning", "to": "cancelled"}]}
        self.assertEqual(aiflow.board_position(t, False), (aiflow.STAGES.index("planning"), []))


class Models(ProjectCase):
    def test_model_named_at_intake_is_used_for_the_planner(self):
        t = aiflow.normalize_task({"id": "a", "text": "t", "planner_model": "fable", "planner_effort": "high"})
        self.store.save_task(t)
        self.add("b")
        self.tick()
        by_name = {x["name"]: x for x in self.claude.launched}
        self.assertEqual((by_name["planner: a"]["model"], by_name["planner: a"]["effort"]), ("fable", "high"))
        self.assertEqual((by_name["planner: b"]["model"], by_name["planner: b"]["effort"]), ("opus", "medium"))

    def test_model_can_be_set_for_a_queued_task(self):
        self.store.command({"cmd": "pause"})
        self.tick()
        self.add("a")
        now_set, notes = aiflow.set_models(self.store, "a", {"planner_model": "fable", "worker_model": "claude-opus-5-5",
                                                             "worker_effort": "MAX"})
        self.assertEqual(notes, [])
        self.assertEqual(now_set["worker_effort"], "max")
        self.store.command({"cmd": "resume"})
        self.tick()
        self.assertEqual(self.claude.launched[-1]["model"], "fable")
        self.report("a", "planner", "delegate", summary="мелочь")
        self.tick()
        worker = self.claude.launched[-1]
        self.assertEqual((worker["agent"], worker["model"], worker["effort"]), ("aiflow:worker", "claude-opus-5-5", "max"))

    def test_setting_a_model_for_a_running_planner_warns(self):
        self.add("a")
        self.tick()
        now_set, notes = aiflow.set_models(self.store, "a", {"planner_model": "fable", "worker_model": "opus"})
        self.assertEqual(len(notes), 1)
        self.assertIn("планировщик", notes[0])
        self.assertEqual(self.task("a")["planner_model"], "fable")

    def test_default_returns_the_project_setting(self):
        self.add("a", planner_model="fable")
        aiflow.set_models(self.store, "a", {"planner_model": "default"})
        self.assertNotIn("planner_model", self.task("a"))
        self.tick()
        self.assertEqual(self.claude.launched[-1]["model"], "opus")

    def test_question_and_discussion_use_the_named_model_too(self):
        t = aiflow.normalize_task({"id": "q", "text": "где у нас экспорт?", "kind": "ask", "planner_model": "fable"})
        self.store.save_task(t)
        self.add("d", kind="discuss")
        self.tick()
        by_name = {x["name"]: x for x in self.claude.launched}
        self.assertEqual(by_name["planner: q"]["model"], "fable")
        self.assertEqual(by_name["planner: d"]["model"], "opus")  # discuss_model проекта

    def test_bad_values_are_rejected(self):
        with self.assertRaisesRegex(aiflow.AiflowError, "имя модели"):
            aiflow.normalize_task({"id": "a", "text": "t", "planner_model": "fable; rm -rf"})
        with self.assertRaisesRegex(aiflow.AiflowError, "effort"):
            aiflow.normalize_task({"id": "a", "text": "t", "worker_effort": "huge"})
        self.add("a")
        with self.assertRaisesRegex(aiflow.AiflowError, "укажите"):
            aiflow.set_models(self.store, "a", {})
        self.patch("a", state="merged")
        with self.assertRaisesRegex(aiflow.AiflowError, "завершена"):
            aiflow.set_models(self.store, "a", {"planner_model": "fable"})
        self.assertEqual(aiflow.check_model_field("worker_model", "claude-sonnet-5-5[1m]"), "claude-sonnet-5-5[1m]")

    def test_models_are_visible_in_the_state(self):
        self.add("a", planner_model="fable")
        self.assertEqual(aiflow.build_state(self.store)["tasks"][0]["models"], {"planner_model": "fable"})


class Coordinator(ProjectCase):
    def session(self, sid: str, name: str, state: str = "done", **extra) -> None:
        self.claude.sessions[sid] = {"id": sid, "name": name, "state": state, "sessionId": f"uuid-{sid}",
                                     "cwd": str(self.root), "startedAt": len(self.claude.sessions), **extra}

    def test_chat_started_for_tasks_is_reused_under_any_name(self):
        sid, started = aiflow.open_orchestrator(self.store, self.claude)
        self.assertTrue(started)
        self.assertEqual(self.claude.launched[-1]["agent"], "aiflow:orchestrator")
        # правила — в системном промпте, без первого сообщения: чат готов сразу, без хода модели
        self.assertIsNone(self.claude.launched[-1]["prompt"])
        self.assertIn("aiflow status --intake-rules", self.claude.launched[-1]["system"])
        self.assertIn("project repo", self.claude.launched[-1]["system"])
        self.claude.sessions[sid].update(name="db-schema-cache", state="done")  # имя Claude переименовал сам
        self.assertEqual(aiflow.open_orchestrator(self.store, self.claude), (sid, False))
        self.assertEqual(len(self.claude.launched), 1)

    def test_plain_or_old_sessions_are_replaced(self):
        self.session("plain", "webshop")  # обычный Claude, где набрали /aiflow:resume
        self.session("old", "aiflow")     # координатор прежних правил
        self.session("busy", "aiflow", state="working")
        self.session("far", "aiflow", cwd=str(self.tmp / "other-project"))
        aiflow.write_json(self.root / ".aiflow" / "orchestrator.json", {"session_id": "uuid-plain"})
        sid, started = aiflow.open_orchestrator(self.store, self.claude)
        self.assertTrue(started)
        self.assertNotIn(sid, ("plain", "old", "busy", "far"))
        states = {k: v["state"] for k, v in self.claude.sessions.items()}
        self.assertEqual((states["old"], states["plain"], states["busy"], states["far"]), ("stopped", "done", "working", "done"))

    def test_chat_of_older_rules_is_started_anew(self):
        sid, _ = aiflow.open_orchestrator(self.store, self.claude)
        self.claude.finish_turn(sid)
        mark = aiflow.read_json(self.root / ".aiflow" / "orchestrator_chat.json", {})
        aiflow.write_json(self.root / ".aiflow" / "orchestrator_chat.json", {**mark, "rev": 1})
        new, started = aiflow.open_orchestrator(self.store, self.claude)
        self.assertTrue(started)
        self.assertNotEqual(new, sid)
        self.assertEqual(self.claude.sessions[sid]["state"], "stopped")

    def test_chat_runs_on_the_project_model_and_restarts_when_it_changes(self):
        sid, _ = aiflow.open_orchestrator(self.store, self.claude)
        self.assertEqual(self.claude.launched[-1]["model"], "sonnet")
        self.claude.finish_turn(sid)
        self.store.set_config("coordinator_model", "opus")
        self.store.set_config("coordinator_effort", "high")
        new, started = aiflow.open_orchestrator(self.store, self.claude)
        self.assertTrue(started)
        self.assertEqual((self.claude.launched[-1]["model"], self.claude.launched[-1]["effort"]), ("opus", "high"))
        self.assertEqual(self.claude.sessions[sid]["state"], "stopped")
        self.assertEqual(aiflow.open_orchestrator(self.store, self.claude), (new, False))

    def test_chat_of_an_older_plugin_is_started_anew(self):
        sid, _ = aiflow.open_orchestrator(self.store, self.claude)
        self.claude.finish_turn(sid)
        mark = aiflow.read_json(self.root / ".aiflow" / "orchestrator_chat.json", {})
        self.assertEqual(mark["version"], aiflow.VERSION)
        aiflow.write_json(self.root / ".aiflow" / "orchestrator_chat.json", {**mark, "version": "0.2.118"})
        new, started = aiflow.open_orchestrator(self.store, self.claude)
        self.assertTrue(started)
        self.assertEqual(self.claude.sessions[sid]["state"], "stopped")

    def test_stopped_chat_is_started_anew(self):
        sid, _ = aiflow.open_orchestrator(self.store, self.claude)
        self.claude.stop(sid)
        new, started = aiflow.open_orchestrator(self.store, self.claude)
        self.assertTrue(started)
        self.assertNotEqual(new, sid)

    def test_launch_failure_is_reported(self):
        self.claude.fail_launch = True
        with self.assertRaisesRegex(aiflow.AiflowError, "координатора"):
            aiflow.open_orchestrator(self.store, self.claude)

    def test_tab_is_named_after_the_project(self):
        import aiflow_ui
        self.assertEqual(aiflow_ui.session_title({"id": "webshop"}, "abc"), "webshop")


class Misc(ProjectCase):
    def test_graphql_pr_matches_gh_pr_view_shape(self):
        node = {"state": "OPEN", "isDraft": False, "headRefOid": "abc", "headRefName": "ai/a", "body": None,
                "labels": {"nodes": [{"name": "plan-approved"}]},
                "comments": {"nodes": [{"author": {"login": "u"}, "body": "hi", "createdAt": "2026-01-01T00:00:00Z"}]},
                "commits": {"nodes": [{"commit": {"statusCheckRollup": {"contexts": {"nodes": [
                    {"__typename": "CheckRun", "name": "build", "conclusion": "FAILURE", "status": "COMPLETED"}]}}}}]}}
        pr = aiflow.pr_from_graphql(node)
        self.assertEqual(pr["labels"], [{"name": "plan-approved"}])
        self.assertEqual(pr["comments"][0]["author"]["login"], "u")
        self.assertEqual(pr["statusCheckRollup"][0]["conclusion"], "FAILURE")
        self.assertEqual(pr["body"], "")
        empty = aiflow.pr_from_graphql({"state": "MERGED", "commits": {"nodes": [{"commit": {"statusCheckRollup": None}}]}})
        self.assertEqual(empty["statusCheckRollup"], [])

    def test_task_keeps_the_number_of_its_items(self):
        self.assertEqual(aiflow.normalize_task({"id": "a", "text": "1. x\n2. y", "items": 2})["items"], 2)
        self.assertEqual(aiflow.normalize_task({"id": "a", "text": "t"})["items"], 1)
        with self.assertRaisesRegex(aiflow.AiflowError, "items"):
            aiflow.normalize_task({"id": "a", "text": "t", "items": "много"})

    def test_auto_approve_is_gone(self):
        t = aiflow.normalize_task({"id": "a", "text": "t", "complexity": "simple", "auto_approve_plan": True})
        self.assertNotIn("auto_approve_plan", t)

    def test_batch_done_is_announced_once(self):
        self.add("a")
        self.tick()
        self.report("a", "planner", "done", summary="сделано")
        self.assertIn("batch_done", self.kinds(self.tick()))
        self.assertNotIn("batch_done", self.kinds(self.tick()))

    def test_sessions_of_a_merged_task_stay_too(self):
        self.add("a", state="merged", pr=1, sessions={"planner": [{"id": "p-a"}], "worker": [{"id": "w-a"}]})
        self.claude.sessions.update({"p-a": {"state": "done"}, "w-a": {"state": "done"}})
        self.tick()
        self.assertEqual(self.claude.removed, [])
        self.assertFalse(self.task("a").get("cleaned"))
        self.patch("a", state_at=ago(15 * 24 * 60))
        self.tick()
        self.assertEqual(sorted(self.claude.removed), ["p-a", "w-a"])

    def test_keep_days_zero_never_removes_sessions(self):
        cfg = self.store.config()
        cfg["session_keep_days"] = 0
        aiflow.write_json(self.store.runs / "config.json", cfg)
        self.add("a", state="merged", pr=1, state_at=ago(400 * 24 * 60), sessions={"worker": [{"id": "w-a"}]})
        self.claude.sessions["w-a"] = {"state": "done"}
        self.tick()
        self.assertEqual(self.claude.removed, [])

    def test_session_of_a_task_done_without_pr_stays_to_be_read(self):
        """Итог такой задачи (обзор, ответ) — в самой сессии: её нельзя удалять, пока пользователь читает."""
        self.add("a")
        self.tick()
        sid = self.sid("a", "planner")
        self.report("a", "planner", "done", summary="обзор готов")
        self.tick()
        self.tick()
        self.assertEqual(self.state("a"), "done")
        self.assertEqual(self.claude.removed, [])
        row = aiflow.build_state(self.store)["tasks"][0]
        self.assertEqual(row["answer"], "обзор готов")
        self.patch("a", state_at=ago(15 * 24 * 60))
        self.tick()
        self.assertEqual(self.claude.removed, [sid])
        self.assertTrue(self.task("a")["cleaned"])


class ToastLink(unittest.TestCase):
    PANEL = {"url": "http://127.0.0.1:8765/", "project": "C:/p 1", "token": "tok",
             "repo_url": "https://github.com/o/r", "prs": {"a": 12}}

    def test_click_on_the_toast_opens_the_panel(self):
        self.assertEqual(aiflow.toast_link(self.PANEL), "http://127.0.0.1:8765/")
        self.assertIsNone(aiflow.toast_link(None))

    def test_plan_event_has_approve_chat_and_pr_buttons(self):
        acts = aiflow.toast_actions(self.PANEL, {"kind": "plan_ready", "task": "a", "text": "a: план готов"})
        self.assertEqual([label for label, _ in acts], ["Одобрить план", "Открыть чат", "Открыть PR"])
        self.assertEqual(acts[0][1], "http://127.0.0.1:8765/#approve=a&project=C%3A%2Fp%201&k=tok")
        self.assertEqual(acts[1][1], "http://127.0.0.1:8765/#open=a&project=C%3A%2Fp%201")
        self.assertEqual(acts[2][1], "https://github.com/o/r/pull/12")

    def test_with_the_app_address_buttons_do_not_go_through_the_browser(self):
        # так было: кнопки вели на http://127.0.0.1:…/#approve=…, такой адрес система отдаёт браузеру по
        # умолчанию — панель открывалась вкладкой браузера, хотя установлена приложением
        import xml.dom.minidom
        panel = dict(self.PANEL, app_links=True)
        self.assertEqual(aiflow.toast_link(panel), "aiflow://panel")
        acts = aiflow.toast_actions(panel, {"kind": "plan_ready", "task": "a"})
        self.assertEqual(acts, [("Одобрить план", "aiflow://approve?id=a&project=C%3A%2Fp%201&k=tok"),
                                ("Открыть чат", "aiflow://open?id=a&project=C%3A%2Fp%201"),
                                ("Открыть PR", "https://github.com/o/r/pull/12")])
        human = aiflow.toast_actions(panel, {"kind": "needs_human", "task": "a"})
        self.assertEqual(human[0], ("Повторить", "aiflow://retry?id=a&project=C%3A%2Fp%201&k=tok"))
        doc = xml.dom.minidom.parseString(aiflow.toast_xml("aiflow", "a: план готов", aiflow.toast_link(panel), acts))
        self.assertEqual(doc.documentElement.getAttribute("launch"), "aiflow://panel")
        self.assertEqual([n.getAttribute("arguments") for n in doc.getElementsByTagName("action")], [u for _, u in acts])

    def test_other_events_get_only_what_fits(self):
        human = aiflow.toast_actions(self.PANEL, {"kind": "needs_human", "task": "a"})
        self.assertEqual([label for label, _ in human], ["Повторить", "Открыть чат", "Открыть PR"])
        no_pr = aiflow.toast_actions(self.PANEL, {"kind": "needs_input", "task": "b"})
        self.assertEqual([label for label, _ in no_pr], ["Открыть чат"])
        self.assertEqual(aiflow.toast_actions(self.PANEL, {"kind": "paused", "text": "пауза"}), [])
        no_token = aiflow.toast_actions(dict(self.PANEL, token=""), {"kind": "plan_ready", "task": "a"})
        self.assertNotIn("Одобрить план", [label for label, _ in no_token])

    def test_toast_xml_is_valid_and_escapes_text(self):
        import xml.dom.minidom
        acts = aiflow.toast_actions(self.PANEL, {"kind": "plan_ready", "task": "a"})
        doc = xml.dom.minidom.parseString(aiflow.toast_xml("aiflow · p", 'a: <план> & "PR"', "http://x/", acts))
        self.assertEqual(doc.documentElement.getAttribute("launch"), "http://x/")
        got = [(n.getAttribute("content"), n.getAttribute("arguments")) for n in doc.getElementsByTagName("action")]
        self.assertEqual(got, acts)
        self.assertEqual(doc.getElementsByTagName("text")[1].firstChild.data, 'a: <план> & "PR"')

    def test_notify_passes_the_link_and_the_buttons(self):
        seen = []
        orig = aiflow._toast
        aiflow._toast = lambda title, text, link=None, actions=None, loud=False, tag=None: seen.append((link, actions))
        try:
            aiflow.desktop_notify({}, [{"kind": "plan_ready", "task": "a", "text": "x"}], panel=self.PANEL)
            aiflow.desktop_notify({}, [{"kind": "plan_ready", "task": "a", "text": "x"}])
        finally:
            aiflow._toast = orig
        self.assertEqual(seen[0][0], "http://127.0.0.1:8765/")
        self.assertEqual(len(seen[0][1]), 3)
        self.assertEqual(seen[1], (None, []))

    def test_sound_only_when_an_answer_is_awaited(self):
        # так было: звук у каждого уведомления — «смержено», «выполнено», «пауза» звучали так же, как «одобрите план»
        import xml.dom.minidom
        seen = []
        with mock.patch.object(aiflow, "_toast", lambda title, text, link=None, actions=None, loud=False, tag=None:
                               seen.append((text, loud))):
            aiflow.desktop_notify({}, [{"kind": "plan_ready", "task": "a", "text": "план"},
                                       {"kind": "merged", "task": "b", "text": "смержено"},
                                       {"kind": "needs_input", "task": "c", "text": "ждёт"}])
        self.assertEqual(seen, [("план", True), ("смержено", False), ("ждёт", True)])
        for kind in ("plan_updated", "plan_questions", "needs_human"):
            self.assertIn(kind, aiflow.LOUD_KINDS)
        for kind in ("answered", "merged", "done", "paused", "unpaused", "error", "batch_done", "amend_lost"):
            self.assertNotIn(kind, aiflow.LOUD_KINDS)
        silent = xml.dom.minidom.parseString(aiflow.toast_xml("aiflow", "x", None, None))
        self.assertEqual(silent.getElementsByTagName("audio")[0].getAttribute("silent"), "true")
        loud = xml.dom.minidom.parseString(aiflow.toast_xml("aiflow", "x", None, None, loud=True))
        self.assertEqual(loud.getElementsByTagName("audio"), [])

    def test_many_at_once_become_one_that_sounds_only_if_an_answer_is_awaited(self):
        seen = []
        with mock.patch.object(aiflow, "_toast", lambda title, text, link=None, actions=None, loud=False, tag=None:
                               seen.append((title, text, loud))):
            aiflow.desktop_notify({}, [{"kind": "done", "task": t, "text": t} for t in "abcd"], project="p")
            aiflow.desktop_notify({}, [{"kind": "done", "task": t, "text": t} for t in "abc"]
                                  + [{"kind": "plan_ready", "task": "d", "text": "d"}])
        self.assertEqual(seen[0], ("aiflow · p", "Событий: 4. Подробности в панели", False))
        self.assertEqual(seen[1], ("aiflow", "Событий: 4, из них ждут вашего ответа: 1. Подробности в панели", True))


class ContextWindow(ProjectCase):
    def test_window_is_set_for_each_role(self):
        cfg = dict(aiflow.DEFAULT_CONFIG, planner_context=200000, worker_context={"complex": 300000, "simple": 150000})
        self.assertEqual(aiflow.context_choice(cfg, {}, "planner"), 200000)
        self.assertEqual(aiflow.context_choice(cfg, {"complexity": "complex"}, "worker"), 300000)
        self.assertEqual(aiflow.context_choice(cfg, {}, "worker"), 150000)

    def test_zero_leaves_the_default_window_and_limits_apply(self):
        self.assertEqual(aiflow.context_choice({"planner_context": 0}, {}, "planner"), 0)
        self.assertEqual(aiflow.context_choice({}, {}, "worker"), 0)
        self.assertEqual(aiflow.context_choice({"worker_context": 5000}, {}, "worker"), 100000)

    def test_launch_passes_the_window(self):
        self.add("a")
        self.tick()
        self.assertEqual(self.claude.launched[0]["window"], 400000)  # первым запускается планировщик


class EarlyPr(ProjectCase):
    def test_planner_that_does_the_task_itself_shows_its_draft_pr_at_once(self):
        self.add("a")
        self.tick()
        self.gh.prs[7] = {"state": "OPEN", "headRefName": "ai/a", "isDraft": True, "body": "", "labels": []}
        self.report("a", "planner", "self_execute", 7, summary="делаю")
        self.tick()
        self.assertEqual((self.state("a"), self.task("a")["pr"]), ("planning", 7))
        self.assertEqual(aiflow.build_state(self.store)["tasks"][0]["pr"], 7)

    def test_pr_of_another_branch_is_not_taken(self):
        self.add("a")
        self.tick()
        self.gh.prs[7] = {"state": "OPEN", "headRefName": "ai/other", "isDraft": True, "body": "", "labels": []}
        self.report("a", "planner", "self_execute", 7, summary="делаю")
        self.tick()
        self.assertIsNone(self.task("a").get("pr"))

    def test_worker_without_a_plan_reports_its_draft_pr(self):
        self.add("a")
        self.tick()
        self.report("a", "planner", "delegate", summary="поручаю")
        self.tick()
        self.assertEqual(self.state("a"), "in_progress")
        self.gh.prs[8] = {"state": "OPEN", "headRefName": "ai/a", "isDraft": True, "body": "", "labels": []}
        self.report("a", "worker", "started", 8)
        self.tick()
        self.assertEqual((self.state("a"), self.task("a")["pr"]), ("in_progress", 8))


class McpServer(ProjectCase):
    def setUp(self):
        super().setUp()
        import aiflow_mcp
        self.mcp = aiflow_mcp
        self.orig = aiflow_mcp.load_projects
        aiflow_mcp.load_projects = lambda: [{**aiflow.build_state(self.store), "key": "k1", "name": "demo"}]

    def tearDown(self):
        self.mcp.load_projects = self.orig
        super().tearDown()

    def ask(self, method, params=None, mid=1):
        return self.mcp.handle({"jsonrpc": "2.0", "id": mid, "method": method, "params": params or {}})

    def test_handshake_tools_and_ui_resource(self):
        self.assertEqual(self.ask("initialize", {"protocolVersion": "2025-06-18"})["result"]["protocolVersion"], "2025-06-18")
        self.assertEqual(self.ask("server/discover")["error"]["code"], -32601)
        self.assertIsNone(self.mcp.handle({"jsonrpc": "2.0", "method": "notifications/initialized"}))
        tools = self.ask("tools/list")["result"]["tools"]
        self.assertEqual([t["name"] for t in tools], ["aiflow_tasks", "aiflow_usage"])
        self.assertTrue(all(t["_meta"]["ui"]["resourceUri"] == self.mcp.APP_URI for t in tools))
        page = self.ask("resources/read", {"uri": self.mcp.APP_URI})["result"]["contents"][0]
        self.assertEqual(page["mimeType"], "text/html;profile=mcp-app")
        self.assertIn("ui/initialize", page["text"])
        self.assertIn("error", self.ask("resources/read", {"uri": "ui://other"}))

    def test_tasks_tool_filters_by_project_and_returns_the_board(self):
        self.add("a")
        res = self.ask("tools/call", {"name": "aiflow_tasks", "arguments": {"project": "DEM"}})["result"]
        self.assertIn("demo: 1 in work", res["content"][0]["text"])
        board = res["structuredContent"]
        self.assertEqual((board["view"], board["projects"][0]["tasks"][0]["id"]), ("tasks", "a"))
        none = self.ask("tools/call", {"name": "aiflow_tasks", "arguments": {"project": "zzz"}})["result"]
        self.assertEqual(none["structuredContent"]["projects"], [])
        self.assertTrue(self.ask("tools/call", {"name": "nope"})["result"]["isError"])

    def test_usage_tool_sums_cost_by_day_and_model(self):
        self.mcp.load_projects = lambda: [{"name": "demo", "key": "k1", "tasks": [
            {"id": "a", "title": "t", "cost": 3.0, "tokens": 30, "updated_at": aiflow.iso(),
             "usage": {"claude-opus-5-5": {"input": 1, "output": 2, "cache_read": 20, "cache_write": 7, "cost": 2.5},
                       "opencode-go/deepseek": {"input": 0, "output": 0, "cache_read": 0, "cache_write": 0, "cost": 0.5}}},
            {"id": "old", "title": "t", "cost": 9.0, "tokens": 1, "updated_at": "2020-01-01T00:00:00+00:00",
             "usage": {"claude-sonnet-5-5": {"cost": 9.0}}}]}]
        use = self.ask("tools/call", {"name": "aiflow_usage", "arguments": {"days": 7}})["result"]["structuredContent"]
        self.assertEqual((use["total"], use["models"]), (3.0, ["Opus", "Ревьюер"]))
        self.assertEqual(use["by_day"][0]["Opus"], 2.5)
        self.assertEqual([t["id"] for t in use["top"]], ["a"])

    def test_stdio_loop_answers_line_by_line(self):
        src = io.BytesIO(b'{"jsonrpc":"2.0","id":7,"method":"ping"}' + b"\nnot json\n\n")
        out = io.BytesIO()
        self.mcp.serve(src, out)
        lines = [json.loads(x) for x in out.getvalue().decode("utf-8").splitlines()]
        self.assertEqual(lines[0], {"jsonrpc": "2.0", "id": 7, "result": {}})
        self.assertEqual(lines[1]["error"]["code"], -32700)


class ApproveWhilePlannerWorks(ProjectCase):
    def plan_review(self) -> str:
        self.add("a")
        self.tick()
        self.gh.prs[1] = {"state": "OPEN", "headRefName": "ai/a", "isDraft": True, "body": PLAN, "labels": [], "comments": []}
        self.report("a", "planner", "plan_ready", 1, complexity="complex")
        sid = self.task("a")["sessions"]["planner"][-1]["id"]
        self.claude.finish_turn(sid)
        self.tick()
        self.assertEqual(self.state("a"), "plan_review")
        return sid

    def test_approval_waits_for_the_end_of_the_planner_turn(self):
        sid = self.plan_review()
        self.claude.sessions[sid]["state"] = "working"  # пользователь ответил в чате планировщика
        self.gh.add_label(1, "plan-approved")
        self.tick()
        self.assertEqual(self.state("a"), "plan_review")
        self.assertTrue(self.task("a")["approve_hold"])
        self.assertIsNone(aiflow.build_state(self.store, self.claude.agents())["tasks"][0]["needs"])
        self.claude.finish_turn(sid)  # планировщик только ответил, план не менял
        self.tick()
        self.assertIn(self.state("a"), ("approved", "in_progress"))

    def test_plan_changed_after_the_approval_needs_a_new_approval(self):
        sid = self.plan_review()
        self.claude.sessions[sid]["state"] = "working"
        self.gh.add_label(1, "plan-approved")
        self.tick()
        self.report("a", "planner", "plan_ready", 1, complexity="complex")
        self.claude.finish_turn(sid)
        events = self.tick()
        self.assertEqual(self.state("a"), "plan_review")
        self.assertNotIn("plan-approved", self.gh.labels(1))
        self.assertIn("после одобрения", " ".join(e["text"] for e in events))
        self.assertEqual(aiflow.build_state(self.store)["tasks"][0]["needs"], "обсудить и одобрить план")


class BlockedSessionSaysWhy(ProjectCase):
    def start(self) -> str:
        self.add("a")
        self.tick()
        return self.sid("a", "planner")

    def test_last_words_reads_the_last_assistant_text(self):
        base = self.tmp / "claude"
        log = base / "projects" / "p" / "sess-1.jsonl"
        log.parent.mkdir(parents=True)
        rows = [{"type": "assistant", "message": {"content": [{"type": "text", "text": "first"}]}},
                {"type": "user", "message": {"content": "ok"}},
                {"type": "assistant", "message": {"content": [{"type": "tool_use", "name": "Bash", "input": {}}]}},
                {"type": "assistant", "message": {"content": [{"type": "text", "text": "Need the path\n.claude/x allowed. " + "y" * 600}]}}]
        log.write_text("\n".join(json.dumps(x) for x in rows), encoding="utf-8")
        with mock.patch.dict("os.environ", {"CLAUDE_CONFIG_DIR": str(base)}):
            said = aiflow.last_words("sess-1")
            self.assertTrue(said.startswith("Need the path .claude/x allowed."))
            self.assertLessEqual(len(said), 420)
            self.assertEqual(aiflow.last_words("nope"), "")

    def test_panel_shows_what_the_blocked_session_asks(self):
        sid = self.start()
        self.claude.sessions[sid].update(state="blocked", waitingFor="ответ")
        with mock.patch.object(aiflow_dispatcher, "last_words", return_value="Разрешите защищённый путь .claude/skills/x"):
            events = self.tick()
        self.assertIn("защищённый путь", " ".join(e["text"] for e in events))
        row = aiflow.build_state(self.store, self.claude.agents())["tasks"][0]
        self.assertEqual(row["needs"], "сессия ждёт ответа: Разрешите защищённый путь .claude/skills/x")

    def test_path_request_stays_until_the_path_is_allowed(self):
        sid = self.start()
        self.claude.sessions[sid].update(state="blocked", waitingFor="ответ")
        with mock.patch.object(aiflow_dispatcher, "last_words", return_value="Нужен защищённый путь `.claude/skills/x/SKILL.md`"):
            self.tick()
        row = aiflow.build_state(self.store, self.claude.agents())["tasks"][0]
        self.assertEqual((row["asks_paths"], row["wants_paths"]), (True, [".claude/skills/x/SKILL.md"]))
        # пользователь ответил в чате: сессия работает, вопроса в панели больше нет, а путь всё ещё нужен
        self.claude.sessions[sid].update(state="working", waitingFor=None)
        with mock.patch.object(aiflow_dispatcher, "last_words", return_value="Понял, жду"):
            self.tick()
        row = aiflow.build_state(self.store, self.claude.agents())["tasks"][0]
        self.assertIsNone(row["needs"])
        self.assertTrue(row["asks_paths"])
        with mock.patch.object(aiflow, "queue_or_apply"):
            aiflow.allow_paths(self.store, "a", [".claude/skills/x/SKILL.md"])
        row = aiflow.build_state(self.store, self.claude.agents())["tasks"][0]
        self.assertEqual((row["asks_paths"], row["wants_paths"]), (False, []))

    def test_blocked_report_with_a_protected_path_fills_the_allow_dialog(self):
        # так было: отчёт по инструкции — «protected path <glob>: зачем», без кавычек, и диалог открывался пустым
        self.start()
        self.report("a", "planner", "blocked", None,
                    summary="protected path .github/workflows/ci.yml: the plan needs the memory sampler in ci.yml")
        self.claude.finish_turn(self.sid("a", "planner"))
        self.tick()
        row = aiflow.build_state(self.store, self.claude.agents())["tasks"][0]
        self.assertEqual((row["asks_paths"], row["wants_paths"]), (True, [".github/workflows/ci.yml"]))

    def test_plan_that_asks_for_a_protected_path_shows_the_allow_button(self):
        # так было: план менял .github/, планировщик попросил разрешение последним сообщением и отчитался plan_ready —
        # сессия не ждала ответа, просьбу не заметили, и кнопки «Разрешить пути…» в панели не было
        said = ("До ревью нужно ещё одно действие от вас: разрешить задаче менять .github/. Разрешение может дать "
                "только человек, иначе ревью заблокирует PR:\naiflow allow-path a .github/**")
        with mock.patch.object(aiflow_dispatcher, "last_words", return_value=said):
            self.to_plan_review("a", 7)
        row = aiflow.build_state(self.store, self.claude.agents())["tasks"][0]
        self.assertEqual(row["state"], "plan_review")
        self.assertEqual((row["asks_paths"], row["wants_paths"]), (True, [".github/**"]))
        with mock.patch.object(aiflow, "queue_or_apply"):
            aiflow.allow_paths(self.store, "a", [".github/**"])
        row = aiflow.build_state(self.store, self.claude.agents())["tasks"][0]
        self.assertEqual((row["asks_paths"], row["wants_paths"]), (False, []))

    def test_report_wakes_the_service(self):
        # так было: планировщик снял вопрос из плана, а уведомление «план обновлён» ждало прохода службы до 45 с
        self.start()
        import aiflow_service as svc
        args = argparse.Namespace(id="a", role="planner", status="plan_ready", pr=1, summary="вопрос снят",
                                  details_file=None, complexity=None, model=None, effort=None)
        with mock.patch.object(svc, "poke") as poked:
            aiflow.cmd_report(args, self.root)
        poked.assert_not_called()  # службы нет: отчёт возьмёт проход из сессии
        service = aiflow.FileLock(self.store.runs / "monitor.lock")
        self.assertTrue(service.acquire())
        self.addCleanup(service.release)
        with mock.patch.object(svc, "poke") as poked:
            aiflow.cmd_report(args, self.root)
        poked.assert_called_once_with(self.root)

    def test_allow_paths_does_not_wait_for_a_running_pass(self):
        # так было: служба проходила проект, панель ждала замок прохода до 2 минут, и кнопка «ничего не делала»
        self.start()
        self.report("a", "planner", "blocked", None, summary="protected path .github/workflows/ci.yml: needed by the plan")
        self.claude.finish_turn(self.sid("a", "planner"))
        self.tick()
        self.assertEqual(self.task("a")["state"], "needs_human")
        service = aiflow.FileLock(self.store.runs / "monitor.lock")
        passing = aiflow.FileLock(self.store.runs / "tick.lock", stale_minutes=15)
        self.assertTrue(service.acquire() and passing.acquire())
        self.addCleanup(service.release)
        import aiflow_service as svc
        started = time.time()
        with mock.patch.object(svc, "poke") as poked:
            aiflow.allow_paths(self.store, "a", [".github/workflows/ci.yml"])
        self.assertLess(time.time() - started, 10)
        poked.assert_called_once()
        self.assertEqual(self.task("a").get("allowed_protected_paths") or [], [])  # ещё не применено: идёт проход
        row = aiflow.build_state(self.store, self.claude.agents())["tasks"][0]
        self.assertEqual(row["pending"], ["allow_paths"])  # панель держит кнопки выключенными и после перезагрузки
        passing.release()
        self.tick()
        t = self.task("a")
        self.assertEqual(t["allowed_protected_paths"], [".github/workflows/ci.yml"])
        self.assertNotEqual(t["state"], "needs_human")  # повтор пошёл в том же проходе
        self.assertEqual(aiflow.build_state(self.store, self.claude.agents())["tasks"][0]["pending"], [])

    def test_action_denied_by_claude_code_is_not_a_path_request(self):
        # так было: путь уже разрешён, а запись файла запретил классификатор автоматического режима Claude Code;
        # слово allowed_protected_paths в отчёте показало «Разрешить пути…», и диалог открывался пустым
        self.start()
        self.report("a", "planner", "blocked", None,
                    summary="Amendment 2 needs a new file .github/workflows/codeql.yml (listed in allowed_protected_paths), "
                            "but the Claude Code auto-mode classifier denied the Write (Undermining Oversight).")
        self.claude.finish_turn(self.sid("a", "planner"))
        self.tick()
        t = self.task("a")
        self.assertEqual(t["state"], "needs_human")
        self.assertIn("Claude Code", t["human_action"])
        row = aiflow.build_state(self.store, self.claude.agents())["tasks"][0]
        self.assertFalse(row["asks_paths"])

    def test_paths_are_read_from_the_request_text(self):
        for text, want in (("protected path src/Data/Migrations/*: new column", ["src/Data/Migrations/*"]),
                           ("protected paths frontend/eslint.config.js, src/a/b.cs: why", ["frontend/eslint.config.js", "src/a/b.cs"]),
                           ("нужен защищённый путь `.claude/skills/x/SKILL.md` — для навыка", [".claude/skills/x/SKILL.md"]),
                           ("protected path docs/x/: folder", []),
                           ("Изменение защищённого пути без явного разрешения", [])):
            with self.subTest(text):
                self.assertEqual(aiflow_core.requested_paths(text), want)

    def test_review_finding_on_a_protected_file_asks_for_the_path(self):
        t = {"id": "a", "state": "in_review", "allowed_protected_paths": []}
        review = {"comments": [{"file": ".claude/skills/x/SKILL.md"}, {"file": "src/a.py"}]}
        cfg = {"protected_paths": [".claude/**"]}
        self.assertEqual(aiflow.wanted_paths(t, review, cfg), [".claude/skills/x/SKILL.md"])
        t["allowed_protected_paths"] = [".claude/skills/**"]
        self.assertEqual(aiflow.wanted_paths(t, review, cfg), [])
        self.assertEqual(aiflow.wanted_paths({"id": "a", "state": "merged"}, review, cfg), [])

    def test_allowed_path_wakes_the_session_that_asked(self):
        sid = self.start()
        self.claude.sessions[sid].update(state="blocked", waitingFor="ответ")
        self.tick()
        self.store.command({"cmd": "paths_allowed", "id": "a", "paths": [".claude/skills/x/SKILL.md"]})
        self.tick()
        self.assertIn("allowed these protected paths", self.claude.resumed[-1]["prompt"])


class SettleWaitingSessions(ProjectCase):
    def test_planner_question_is_closed_when_the_plan_is_approved(self):
        self.to_plan_review("a", 1)
        sid = self.sid("a", "planner")
        self.claude.sessions[sid]["state"] = "blocked"  # закончил ход словами «одобрите план»
        self.gh.add_label(1, "plan-approved")
        self.tick()
        self.assertEqual(self.claude.sessions[sid]["state"], "stopped")
        self.assertEqual(self.claude.removed, [])  # разговор остаётся

    def test_waiting_sessions_of_a_finished_task_are_closed(self):
        self.to_plan_review("a", 1)
        sid = self.sid("a", "planner")
        self.claude.sessions[sid]["state"] = "blocked"
        t = self.task("a")
        t["state"] = "merged"
        self.store.save_task(t)
        self.tick()
        self.assertEqual(self.claude.sessions[sid]["state"], "stopped")


class ReviewerModelName(unittest.TestCase):
    KNOWN = ["opencode-go/deepseek-v4.1-flash", "opencode-go/deepseek-v4-pro", "opencode/deepseek-v4.1-flash"]

    def test_typo_in_the_model_name_is_explained(self):
        note = aiflow.unknown_model_note("opencode-gp/deepseek-v4.1-flash", self.KNOWN)
        self.assertIn("нет в списке opencode models", note)
        self.assertIn("opencode-go/deepseek-v4.1-flash", note)

    def test_known_model_and_unknown_list_give_no_note(self):
        self.assertEqual(aiflow.unknown_model_note("opencode-go/deepseek-v4-pro", self.KNOWN), "")
        self.assertEqual(aiflow.unknown_model_note("x/y", []), "")  # списка нет — не гадаем
        self.assertEqual(aiflow.unknown_model_note("", self.KNOWN), "")


if __name__ == "__main__":
    unittest.main()


class StateDir(ProjectCase):
    def legacy(self) -> Path:
        root = self.tmp / "old"
        (root / "runs").mkdir(parents=True)
        aiflow.write_json(root / "runs" / "config.json", {"protected_paths": [".github/**", "runs/**"]})
        (root / ".gitignore").write_text("bin/\nruns/\n", encoding="utf-8")
        return root

    def test_old_folder_works_until_the_project_moves(self):
        root = self.legacy()
        self.assertEqual(aiflow.Store(root).runs.name, "runs")
        self.assertEqual(self.store.runs.name, ".aiflow")

    def test_move_waits_for_running_tasks(self):
        root = self.legacy()
        st = aiflow.Store(root)
        t = aiflow.normalize_task({"id": "a", "text": "x"})
        st.save_task(t)
        self.assertIsNone(aiflow.migrate_state_dir(root))
        self.assertTrue((root / "runs").is_dir())
        t["state"] = "merged"
        st.save_task(t)
        self.assertTrue(aiflow.migrate_state_dir(root))
        self.assertFalse((root / "runs").exists())
        st = aiflow.Store(root)
        self.assertEqual(st.runs.name, ".aiflow")
        self.assertEqual(st.task("a")["state"], "merged")
        self.assertEqual((root / ".gitignore").read_text(encoding="utf-8"), "bin/\n.aiflow/\n")
        self.assertIn(".aiflow/**", st.config()["protected_paths"])
        self.assertNotIn("runs/**", st.config()["protected_paths"])
        self.assertIsNone(aiflow.migrate_state_dir(root))


class MergeWorkflows(unittest.TestCase):
    """Workflow на коммите мержа зависимости: упавший и потом починенный другим коммитом не держит задачу."""

    def gh(self, later: list[dict]):
        calls = []

        def fake(cmd, **kw):
            calls.append(cmd)
            if cmd[:3] == ["gh", "pr", "view"]:
                out = {"mergeCommit": {"oid": "abc"}, "mergedAt": "2026-12-12T10:00:00Z", "baseRefName": "main"}
            elif "--commit" in cmd:
                out = [{"status": "completed", "conclusion": "failure", "workflowName": "Publish",
                        "createdAt": "2026-12-12T10:00:05Z"},
                       {"status": "completed", "conclusion": "success", "workflowName": "CI",
                        "createdAt": "2026-12-12T10:00:05Z"}]
            else:
                out = later
            return subprocess.CompletedProcess(cmd, 0, stdout=json.dumps(out), stderr="")
        p = mock.patch.object(aiflow_prompts, "run", fake)
        p.start()
        self.addCleanup(p.stop)
        return calls

    def test_failed_publish_without_a_later_success_stays_failed(self):
        calls = self.gh([])
        status, note = aiflow_prompts.merge_workflows(Path("."), {"pr": 7})
        self.assertEqual(status, "failed")
        self.assertIn("Publish", note)
        later = calls[-1]
        self.assertEqual(later[later.index("--workflow") + 1], "Publish")
        self.assertEqual(later[later.index("--branch") + 1], "main")

    def test_publish_fixed_by_a_later_commit_is_ok(self):
        self.gh([{"createdAt": "2026-12-12T12:30:00Z"}])
        self.assertEqual(aiflow_prompts.merge_workflows(Path("."), {"pr": 7}), ("ok", ""))

    def test_success_older_than_the_failure_does_not_count(self):
        self.gh([{"createdAt": "2026-12-12T09:00:00Z"}])
        self.assertEqual(aiflow_prompts.merge_workflows(Path("."), {"pr": 7})[0], "failed")


class LinkedProjects(ProjectCase):
    def setUp(self):
        super().setUp()
        self.lib = self.tmp / "lib"
        (self.lib / ".aiflow").mkdir(parents=True)
        aiflow.write_json(self.lib / ".aiflow" / "config.json", {"description": "shared packages"})
        aiflow.write_json(self.tmp / "home" / "projects.json",
                          {"projects": [{"root": str(self.root)}, {"root": str(self.lib)}]})
        self.other = aiflow.Store(self.lib)
        self.flows = ("ok", "")
        self.asked = 0
        real = aiflow_dispatcher.merge_workflows  # подменяется там, где его вызывает очередь
        self.addCleanup(setattr, aiflow_dispatcher, "merge_workflows", real)

        def fake(root, task):
            self.asked += 1
            return self.flows
        aiflow_dispatcher.merge_workflows = fake

    def lib_task(self, tid: str, state: str, pr=None) -> None:
        t = aiflow.normalize_task({"id": tid, "text": "x", "title": "Static covers"})
        t.update(state=state, pr=pr)
        self.other.save_task(t)

    def test_task_waits_for_merge_and_publish_in_the_other_project(self):
        self.lib_task("x", "in_progress", pr=7)
        self.add("a", depends_on=["lib/x"])
        self.tick()
        self.assertEqual(self.state("a"), "new")
        self.assertEqual(self.asked, 0)
        self.lib_task("x", "merged", pr=7)
        self.flows = ("wait", "идёт Publish")
        self.tick()
        self.assertEqual(self.state("a"), "new")
        row = aiflow.build_state(self.store)["tasks"][0]
        self.assertEqual(row["waits_for"], ["lib/x (идёт Publish)"])
        self.assertIn("ждёт задачу", row["activity"])
        self.patch("a", deps_checked={})
        self.flows = ("ok", "")
        self.tick()
        self.assertEqual(self.state("a"), "planning")
        self.assertEqual(self.task("a")["deps_published"], ["lib/x"])
        self.assertIn("lib/x: Static covers (merged PR #7", self.claude.launched[-1]["prompt"])

    def test_failed_publish_goes_to_the_user(self):
        self.lib_task("x", "merged", pr=7)
        self.add("a", depends_on=["lib/x"])
        self.flows = ("failed", "после мержа упал workflow Publish")
        self.tick()
        self.assertEqual(self.state("a"), "needs_human")
        self.assertIn("Publish", self.task("a")["human_reason"])

    def test_cancelled_dependency_goes_to_the_user(self):
        self.lib_task("x", "cancelled")
        self.add("a", depends_on=["lib/x"])
        self.tick()
        self.assertEqual(self.state("a"), "needs_human")

    def test_after_command(self):
        self.lib_task("x", "new")
        self.add("a")
        self.add("b", depends_on=["a"])
        with self.assertRaisesRegex(aiflow.AiflowError, "круг"):
            aiflow.set_after(self.store, "a", "b")
        with self.assertRaisesRegex(aiflow.AiflowError, "нет проекта"):
            aiflow.set_after(self.store, "a", "nope/x")
        with self.assertRaisesRegex(aiflow.AiflowError, "нет задачи"):
            aiflow.set_after(self.store, "a", "lib/y")
        aiflow.set_after(self.store, "a", "lib/x")
        self.assertEqual(self.task("a")["depends_on"], ["lib/x"])
        aiflow.set_after(self.store, "a", "lib/x", remove=True)
        self.assertEqual(self.task("a")["depends_on"], [])

    def test_after_and_cancel_take_a_task_of_the_other_project(self):
        # так было: планировщик поставил задачу в соседний проект, а `aiflow after lib/x a` ответил «нет задачи lib/x»
        self.lib_task("x", "new")
        self.add("a")
        aiflow.cmd_after(argparse.Namespace(id="lib/x", dep="a", remove=False), self.root)
        self.assertEqual(self.other.task("x")["depends_on"], [f"{self.root.name}/a"])
        aiflow.cmd_after(argparse.Namespace(id="lib/x", dep=f"{self.root.name}/a", remove=True), self.root)
        self.assertEqual(self.other.task("x")["depends_on"], [])
        with self.assertRaisesRegex(aiflow.AiflowError, "нет проекта"):
            aiflow.cmd_after(argparse.Namespace(id="nope/x", dep="a", remove=False), self.root)
        aiflow.cmd_cancel(argparse.Namespace(ids=["lib/x"], keep_pr=False), self.root)
        self.assertEqual(self.other.task("x")["state"], "cancelled")
        self.assertEqual(self.state("a"), "new")

    def test_amend_retry_and_status_take_the_other_project(self):
        # так было: координатор не мог дополнить задачу соседнего проекта и просил человека вставить текст в панели
        self.lib_task("x", "planning")
        # проход после команды идёт с подставными claude и gh: на CI настоящего claude в PATH нет
        tick = lambda store, wait=60: aiflow.Dispatcher(store, self.claude, self.gh).tick()  # noqa: E731
        with mock.patch.object(aiflow, "run_tick_now", tick), contextlib.redirect_stdout(io.StringIO()):
            aiflow.cmd_amend(argparse.Namespace(id="lib/x", file=None, text=["serve", "the", "fonts", "folder"]), self.root)
        self.assertIn("serve the fonts folder", json.dumps(self.other.task("x"), ensure_ascii=False))
        with self.assertRaisesRegex(aiflow.AiflowError, "не найдена"):
            aiflow.cmd_amend(argparse.Namespace(id="lib/nope", file=None, text=["x"]), self.root)
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            aiflow.cmd_status(argparse.Namespace(json=True, project="lib", intake_rules=False), self.root)
        self.assertEqual([t["id"] for t in json.loads(out.getvalue())["tasks"]], ["x"])
        with self.assertRaisesRegex(aiflow.AiflowError, "нет проекта"):
            aiflow.cmd_status(argparse.Namespace(json=True, project="nope", intake_rules=False), self.root)

    def test_worker_waits_for_a_dependency_added_after_the_plan(self):
        self.lib_task("x", "in_progress", pr=7)
        self.add("a", state="approved", pr=3, plan_approved=True)
        aiflow.set_after(self.store, "a", "lib/x")
        self.tick()
        self.assertEqual(self.state("a"), "approved")
        self.lib_task("x", "merged", pr=7)
        self.tick()
        self.assertEqual(self.state("a"), "in_progress")

    def test_enqueue_into_the_other_project(self):
        self.add("a", state="planning")
        path = self.tmp / "t.json"
        path.write_text(json.dumps({"id": "y", "text": "add an api"}), encoding="utf-8")
        with contextlib.redirect_stdout(io.StringIO()):
            aiflow.cmd_enqueue(argparse.Namespace(file=str(path), separate=False, project="lib", then="a"), self.root)
        self.assertEqual(self.other.task("y")["state"], "new")
        self.assertIsNone(self.store.task("y"))
        self.assertEqual(self.task("a")["depends_on"], ["lib/y"])
        with self.assertRaisesRegex(aiflow.AiflowError, "no project"):
            aiflow.cmd_enqueue(argparse.Namespace(file=str(path), separate=False, project="zzz", then=None), self.root)

    def enqueue(self, task: dict, **args) -> str:
        path = self.tmp / "t.json"
        path.write_text(json.dumps(task), encoding="utf-8")
        buf = io.StringIO()
        with contextlib.redirect_stdout(buf):
            aiflow.cmd_enqueue(argparse.Namespace(file=str(path), separate=False, **{"project": None, "then": None, **args}),
                               self.root)
        return buf.getvalue()

    def test_task_in_the_other_project_can_wait_for_this_one(self):
        # так было в жизни: планировщик поставил задачу в соседний репозиторий и написал в depends_on id своей
        # задачи; команда искала его только там, отказала — и задача ушла в работу без зависимости
        self.add("a", state="plan_review", pr=3)
        out = self.enqueue({"id": "y", "text": "use the new api", "depends_on": ["a"]}, project="lib")
        self.assertEqual(self.other.task("y")["depends_on"], ["repo/a"])
        self.assertIn("Зависимость a — задача проекта repo: записана как repo/a", out)
        aiflow.Dispatcher(self.other, self.claude, self.gh).tick()
        self.assertEqual(self.other.task("y")["state"], "new")  # ждёт, а не идёт к планировщику
        self.assertEqual(self.claude.launched, [])

    def test_dependency_with_the_project_name_is_taken_as_written(self):
        self.add("a", state="plan_review", pr=3)
        self.enqueue({"id": "y", "text": "x", "depends_on": ["repo/a"]}, project="lib")
        self.assertEqual(self.other.task("y")["depends_on"], ["repo/a"])

    def test_bare_id_of_a_task_in_another_project_is_found_from_the_project_itself(self):
        self.lib_task("x", "in_progress", pr=7)
        out = self.enqueue({"id": "b", "text": "x", "depends_on": ["x"]})  # команда в этом проекте, задача x — в lib
        self.assertEqual(self.task("b")["depends_on"], ["lib/x"])
        self.assertIn("записана как lib/x", out)

    def test_unknown_dependency_names_the_form_for_another_project(self):
        with self.assertRaisesRegex(aiflow.AiflowError, "нет ни в проекте lib, ни в соседних.*<проект>/<id>"):
            self.enqueue({"id": "y", "text": "x", "depends_on": ["nope"]}, project="lib")
        self.assertIsNone(self.other.task("y"))
        self.lib_task("gone", "cancelled")
        with self.assertRaisesRegex(aiflow.AiflowError, "неизвестная зависимость gone"):
            self.enqueue({"id": "b", "text": "x", "depends_on": ["gone"]})

    def test_two_tasks_cannot_wait_for_each_other_across_projects(self):
        self.add("a", state="planning")
        with self.assertRaisesRegex(aiflow.AiflowError, "получится круг"):
            self.enqueue({"id": "y", "text": "x", "depends_on": ["a"]}, project="lib", then="a")
        self.assertIsNone(self.other.task("y"))
        self.assertEqual(self.task("a")["depends_on"], [])

    def blocked_planner(self) -> None:
        """Планировщик задачи a начал и сразу остановился: то, что ей нужно, в соседнем проекте ещё не смержено."""
        self.lib_task("x", "in_progress", pr=7)
        self.add("a")
        self.tick()
        self.report("a", "planner", "blocked", summary="жду lib PR #7")

    def test_blocked_planner_of_a_task_with_an_open_dependency_is_not_a_call_for_the_user(self):
        self.blocked_planner()
        aiflow.set_after(self.store, "a", "lib/x")  # зависимость добавили, пока планировщик работал
        events = self.tick()
        self.assertEqual(self.state("a"), "new")
        self.assertNotIn("needs_human", self.kinds(events))
        self.assertIn("ждёт задачу lib/x — начнётся после её мержа и публикации", " ".join(e["text"] for e in events))
        launched = len(self.claude.launched)
        self.tick()
        self.assertEqual(len(self.claude.launched), launched)  # ждёт: планировщика не запускают
        self.lib_task("x", "merged", pr=7)
        self.tick()
        self.assertEqual(self.state("a"), "planning")
        self.assertEqual(len(self.claude.launched), launched + 1)

    def test_retry_of_a_task_with_an_open_dependency_waits_instead_of_waking_the_planner(self):
        # так было в жизни: задача ушла к человеку («жду тот PR»), ей добавили зависимость и нажали «Повторить» —
        # проснулась та же сессия, снова ответила «жду», и задача вернулась к человеку
        self.blocked_planner()
        self.tick()
        self.assertEqual(self.state("a"), "needs_human")
        aiflow.set_after(self.store, "a", "lib/x")
        resumed = len(self.claude.resumed)
        self.store.command({"cmd": "retry", "id": "a"})
        self.tick()
        self.assertEqual(self.state("a"), "new")
        self.assertEqual(len(self.claude.resumed), resumed)
        self.assertIsNone(self.task("a").get("human_reason"))
        row = aiflow.build_state(self.store)["tasks"][0]
        self.assertIn("ждёт задачу", row["activity"])
        # сессия планировщика, которая кончила ход вопросом, не делает задачу «ждёт вас»: она ждёт зависимость
        sid = self.sid("a", "planner")
        self.claude.sessions[sid]["state"] = "blocked"
        row = aiflow.build_state(self.store, self.claude.agents())["tasks"][0]
        self.assertIsNone(row["needs"])

    def test_blocked_planner_without_a_dependency_still_goes_to_the_user(self):
        self.blocked_planner()
        self.tick()
        self.assertEqual(self.state("a"), "needs_human")

    def test_planner_is_told_how_to_make_the_other_task_wait_for_this_one(self):
        self.add("a")
        prompt = aiflow.planner_prompt(self.store, self.task("a"), self.store.config())
        self.assertIn('"depends_on": ["repo/a"]', prompt)
        text = (Path(aiflow.__file__).resolve().parent.parent / "agents" / "planner.md").read_text(encoding="utf-8")
        self.assertIn('"depends_on": ["<this project>/<this task id>"]', text)

    def test_planner_sees_the_other_projects(self):
        self.add("a")
        prompt = aiflow.planner_prompt(self.store, self.task("a"), self.store.config())
        self.assertIn("lib (shared packages)", prompt)
        self.assertIn("aiflow enqueue --project <name> --then a", prompt)


class TrayAndApp(ProjectCase):
    def test_tray_command_names_the_panel_and_the_service(self):
        import aiflow_tray
        from pathlib import Path
        cmd = aiflow_tray.tray_command(Path("t.ps1"), "http://127.0.0.1:8765/", 42, Path("h"), "edge.exe", "pythonw", Path("a.py"))
        self.assertEqual(cmd[cmd.index("-Url") + 1], "http://127.0.0.1:8765")
        self.assertEqual(cmd[cmd.index("-ServicePid") + 1], "42")
        self.assertIn("/api/tray", aiflow_tray.TRAY_PS)

    def test_launcher_opens_the_panel_for_the_shortcut(self):
        import aiflow_service as svc
        text = svc._write_launcher().read_text(encoding="utf-8")
        compile(text, "launcher.py", "exec")
        self.assertIn('sys.argv[1:] == ["open"]', text)
        self.assertIn('"up", "--open"', text)

    def test_tray_summary_counts_waiting_tasks(self):
        import threading
        import urllib.request
        import aiflow_ui
        self.add("a", state="needs_human", human_reason="упал тест")
        self.add("b", state="in_progress")
        self.add("c", state="merged")
        self.add("d", state="answered")
        srv, url = aiflow_ui.start_server(lambda: [self.store], 0, threading.Event())
        self.addCleanup(srv.server_close)
        self.addCleanup(srv.shutdown)
        with urllib.request.urlopen(f"http://127.0.0.1:{srv.server_address[1]}/api/tray", timeout=10) as r:
            data = json.loads(r.read().decode("utf-8"))
        self.assertEqual([w["id"] for w in data["waiting"]], ["a"])
        self.assertEqual(data["active"], 1)
        self.assertEqual(data["projects"][0]["name"], "repo")

    def test_app_command_is_parsed(self):
        import aiflow_service as svc
        calls = []
        real = svc.autostart
        self.addCleanup(setattr, svc, "autostart", real)
        svc.autostart = lambda enable: calls.append(("autostart", enable)) or "x"
        real_cli = svc.install_cli
        self.addCleanup(setattr, svc, "install_cli", real_cli)
        svc.install_cli = lambda enable: calls.append(("cli", enable)) and None
        # не трогать настоящие адрес aiflow://… и меню «Пуск» того, кто запускает тесты
        for name in ("register_protocol", "drop_old_shortcut"):
            p = unittest.mock.patch.object(svc, name, lambda *a, **k: False)
            p.start()
            self.addCleanup(p.stop)
        with contextlib.redirect_stdout(io.StringIO()):
            self.assertEqual(aiflow.main(["app", "--remove"]), 0)
        self.assertIn(("autostart", False), calls)


class CoordinatorUsage(ProjectCase):
    def transcript(self, session_id: str, out: int) -> None:
        d = self.tmp / "claude" / "projects" / "p"
        d.mkdir(parents=True, exist_ok=True)
        msg = {"type": "assistant", "message": {"id": f"m-{session_id}-{out}", "model": "claude-sonnet-5-5",
                                                "usage": {"input_tokens": 100, "output_tokens": out}}}
        (d / f"{session_id}.jsonl").write_text(json.dumps(msg) + "\n", encoding="utf-8")

    def test_chat_tokens_are_counted_in_the_project_total(self):
        sid, _ = aiflow.open_orchestrator(self.store, self.claude)
        session_id = self.claude.sessions[sid]["sessionId"]
        self.transcript(session_id, 50)
        self.add("a", state="merged")
        self.tick()
        state = aiflow.build_state(self.store)
        co = state["coordinator"]
        self.assertEqual(co["tokens"], 150)
        self.assertEqual(co["usage"]["claude-sonnet-5-5"]["output"], 50)
        self.assertEqual(state["usage"]["claude-sonnet-5-5"]["output"], 50)
        self.assertEqual(len(co["chats"]), 1)
        self.assertNotIn("raw", co)

    def test_replaced_chat_keeps_its_usage(self):
        self.claude.sessions["old"] = {"id": "old", "name": "aiflow", "state": "done", "sessionId": "uuid-old",
                                       "cwd": str(self.root)}
        self.transcript("uuid-old", 70)
        aiflow.open_orchestrator(self.store, self.claude)
        self.tick()
        self.assertEqual(aiflow.build_state(self.store)["coordinator"]["tokens"], 170)


class InstallableApp(ProjectCase):
    def get(self, path: str):
        import threading
        import urllib.request
        import aiflow_ui
        if not hasattr(self, "srv"):
            self.srv, _ = aiflow_ui.start_server(lambda: [self.store], 0, threading.Event())
            self.addCleanup(self.srv.server_close)
            self.addCleanup(self.srv.shutdown)
        with urllib.request.urlopen(f"http://127.0.0.1:{self.srv.server_address[1]}{path}", timeout=10) as r:
            return r.headers.get("Content-Type"), r.read()

    def test_panel_serves_what_a_browser_needs_to_install_it(self):
        ctype, body = self.get("/manifest.webmanifest")
        self.assertIn("application/manifest+json", ctype)
        m = json.loads(body.decode("utf-8"))
        self.assertEqual((m["name"], m["start_url"], m["display"]), ("aiflow", "/", "standalone"))
        self.assertEqual({i["sizes"] for i in m["icons"]}, {"192x192", "512x512"})
        ctype, body = self.get("/icon-192.png")
        self.assertEqual(ctype, "image/png")
        self.assertEqual(body[:8], b"\x89PNG\r\n\x1a\n")
        self.assertEqual(body[16:24], (192).to_bytes(4, "big") * 2)
        ctype, body = self.get("/sw.js")
        self.assertIn("javascript", ctype)
        self.assertIn(b"/offline.html", body)
        self.assertIn("не запущена", self.get("/offline.html")[1].decode("utf-8"))
        page = self.get("/")[1].decode("utf-8")
        self.assertIn('rel="manifest"', page)
        self.assertIn("serviceWorker.register", page)

    def test_own_shortcut_is_not_taken_for_the_installed_app(self):
        import aiflow_tray
        home = self.tmp / "home"
        home.mkdir(exist_ok=True)
        (home / "aiflow.ico").write_bytes(b"x")
        self.assertIsNone(aiflow_tray.installed_app(home))


class Stats(ProjectCase):
    """Статистика: причины ухода к человеку, раунды ревью, время по стадиям."""

    def dispatcher(self):
        d = aiflow.Dispatcher(self.store, self.claude, self.gh)
        d.cfg, d.q = self.store.config(), self.store.queue()
        return d

    def history(self, *steps) -> list[dict]:
        """steps — (сколько минут назад, из какой стадии, в какую[, текст[, код]])."""
        out = []
        for minutes, src, dst, *rest in steps:
            h = {"at": ago(minutes), "from": src, "to": dst, "note": rest[0] if rest else ""}
            if len(rest) > 1:
                h["code"] = rest[1]
            out.append(h)
        return out

    def test_the_reason_code_is_written_to_the_history(self):
        d = self.dispatcher()
        t = self.add("a", state="in_review")
        d.to_human(t, "ревьюер не вернул валидный JSON", "tool")
        self.assertEqual(t["history"][-1]["code"], "tool")
        t = self.add("b", state="in_progress")
        d.to_human(t, "Blocked: src/x.ts is a protected path", "asks")
        self.assertEqual(t["history"][-1]["code"], "paths")  # защищённый путь важнее того, кто о нём сказал
        t = self.add("c", state="in_progress")
        d.to_human(t, "что-то ещё")
        self.assertEqual(t["history"][-1]["code"], "other")

    def test_every_advice_has_a_statistics_label(self):
        self.assertLessEqual(set(aiflow.WHAT_TO_DO), set(aiflow.HUMAN_CODES))
        self.assertLessEqual({c for c, _ in aiflow.HUMAN_CODE_WORDS}, set(aiflow.HUMAN_CODES))

    def test_old_records_without_a_code_are_read_by_their_text(self):
        for note, code in (("ревьюер не вернул валидный JSON. Конец вывода:", "tool"),
                           ("opencode не ответил за 900 с и был остановлен", "tool"),
                           ("на PR нет ни одной проверки CI, а без неё мержить нельзя", "noci"),
                           ("CI красный 5 раз подряд: починить не удаётся", "ci"),
                           ("лимит раундов исчерпан, PR помечен needs-human", "rounds"),
                           ("Изменение защищённого пути без разрешения", "paths"),
                           ("PR помечен needs-human", "label"),
                           ("сессия worker'а завершилась до готовности PR", "session"),
                           ("совсем другое", "other")):
            self.assertEqual(aiflow.human_code({"note": note}), code, note)
        self.assertEqual(aiflow.human_code({"note": "ревьюер", "code": "merge"}), "merge")

    def test_time_in_a_stage_comes_from_the_history(self):
        t = {"history": self.history((180, "new", "planning"), (120, "planning", "in_progress"),
                                     (90, "in_progress", "needs_human"), (60, "needs_human", "in_progress"),
                                     (30, "in_progress", "merged"))}
        hours = aiflow.stage_hours(t)
        self.assertAlmostEqual(hours["planning"], 1.0, places=2)
        self.assertAlmostEqual(hours["in_progress"], 1.0, places=2)  # два захода по полчаса
        self.assertAlmostEqual(hours["needs_human"], 0.5, places=2)
        self.assertNotIn("merged", hours)
        going = aiflow.stage_hours({"history": self.history((60, "new", "planning"))})
        self.assertAlmostEqual(going["planning"], 1.0, places=1)  # идущая стадия — до текущего момента

    def test_summary(self):
        self.add("m1", state="merged", created_at=ago(300), history=self.history(
            (290, "new", "planning"), (280, "planning", "in_review"),
            (270, "in_review", "needs_human", "ревьюер не вернул валидный JSON", "tool"),
            (260, "needs_human", "in_review"), (250, "in_review", "needs_human", "PR помечен needs-human"),
            (240, "needs_human", "in_review"), (180, "in_review", "merged")))
        aiflow.write_json(self.root / ".aiflow" / "m1" / "review.json", {"round": 3, "status": "approved"})
        self.add("m2", state="merged", created_at=ago(120), history=self.history((60, "in_review", "merged")))
        aiflow.write_json(self.root / ".aiflow" / "m2" / "review.json", {"round": 1, "status": "approved"})
        self.add("going", state="in_progress", created_at=ago(10))
        self.add("gone", state="cancelled", created_at=ago(10))
        self.add("question", kind="ask", state="done", created_at=ago(10))  # вопросы не считаются
        self.add("old", state="merged", created_at=ago(40 * 24 * 60))
        s = aiflow.build_stats(self.store, 30)
        self.assertEqual((s["tasks"], s["finished"], s["cancelled"], s["active"]), (4, 2, 1, 1))
        self.assertEqual((s["human"]["tasks"], s["human"]["times"]), (1, 2))
        self.assertEqual({c["code"]: c["n"] for c in s["human"]["codes"]}, {"tool": 1, "label": 1})
        self.assertEqual(s["rounds"], {"by_round": {"1": 1, "3": 1}, "reviewed": 2, "average": 2.0})
        self.assertEqual((s["hours"]["tasks"], s["hours"]["median"], s["hours"]["p90"]), (2, 1.5, 2.0))
        self.assertEqual(aiflow.build_stats(self.store, 0)["tasks"], 5)  # 0 — за всё время
        self.assertEqual(aiflow.build_state(self.store)["stats"]["tasks"], 4)  # панель получает ту же сводку

    def test_command_prints_the_summary(self):
        self.add("m1", state="merged", created_at=ago(90), history=self.history(
            (80, "new", "in_review"), (70, "in_review", "needs_human", "x", "ci"), (60, "needs_human", "in_review"),
            (30, "in_review", "merged")))
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            self.assertEqual(aiflow.cmd_stats(argparse.Namespace(days=30, json=False), self.root), 0)
        text = out.getvalue()
        self.assertIn("Уходили к человеку: 1 из 1 (100%), всего 1 раз", text)
        self.assertIn("CI не удалось починить", text)
        self.assertIn("От постановки до готовности: медиана 1.0 ч", text)
        self.assertIn("40 мин  ревью (1)", text)

    def test_median_and_percentile(self):
        self.assertEqual(aiflow.median([3, 1, 2]), 2)
        self.assertEqual(aiflow.median([1, 2, 3, 4]), 2.5)
        self.assertIsNone(aiflow.median([]))
        self.assertEqual(aiflow.percentile(list(range(1, 11)), 0.9), 9)
        self.assertEqual(aiflow.percentile([5], 0.9), 5)


class OldSettings(ProjectCase):
    """Умолчания прежних версий в настройках проекта: aiflow о них говорит, но сам не меняет."""

    def test_old_defaults_are_named(self):
        self.assertEqual(aiflow.stale_settings(aiflow.DEFAULT_CONFIG), {})
        notes = aiflow.stale_settings({"notify": "important", "worker_model": "sonnet",
                                       "protected_paths": [".github/**", "**/auth/**"]})
        self.assertEqual(set(notes), {"notify", "worker_model", "auth_path"})
        self.assertIn("0.2.47", notes["notify"])
        self.assertIn('"worker_model": "sonnet"', notes["worker_model"])

    def test_each_advice_is_given_once_and_the_settings_stay(self):
        path = self.root / ".aiflow" / "config.json"
        aiflow.write_json(path, {"notify": "important"})
        self.assertEqual(set(self.store.new_advice()), {"notify"})
        self.assertEqual(self.store.new_advice(), {})
        aiflow.write_json(path, {"notify": "important", "worker_model": "opus"})
        self.assertEqual(set(self.store.new_advice()), {"worker_model"})  # новый совет — только он
        self.assertEqual(set(self.store.advice()), {"notify", "worker_model"})  # doctor называет все
        self.assertEqual(aiflow.read_json(path)["notify"], "important")  # значение не тронуто

    def test_service_tells_about_them_in_the_panel_once(self):
        import aiflow_service
        aiflow.write_json(self.root / ".aiflow" / "config.json", {"notify": "important"})
        with contextlib.redirect_stdout(io.StringIO()):
            aiflow_service._migrate_config(self.root)
            aiflow_service._migrate_config(self.root)
        told = [e for e in self.store.events() if "настройка из прежней версии" in e["text"]]
        self.assertEqual(len(told), 1)
        self.assertIn("notify", told[0]["text"])


class TaskSchema(unittest.TestCase):
    """Опись ключей задачи (aiflow_task.Task) не расходится с кодом."""

    SCRIPTS = Path(aiflow.__file__).resolve().parent
    # модули, где переменная t или task — задача из task.json; в панели и MCP так же названа строка доски
    MODULES = ("aiflow", "aiflow_core", "aiflow_store", "aiflow_usage", "aiflow_prompts", "aiflow_dispatcher")

    def used_keys(self) -> dict[str, str]:
        import ast
        used = {}
        for name in self.MODULES:
            for node in ast.walk(ast.parse((self.SCRIPTS / f"{name}.py").read_text(encoding="utf-8"))):
                key = None
                if isinstance(node, ast.Subscript):
                    owner, arg = node.value, node.slice
                elif (isinstance(node, ast.Call) and isinstance(node.func, ast.Attribute)
                      and node.func.attr in ("get", "pop", "setdefault") and node.args):
                    owner, arg = node.func.value, node.args[0]
                else:
                    continue
                if isinstance(owner, ast.Name) and owner.id in ("t", "task") and isinstance(arg, ast.Constant) \
                        and isinstance(arg.value, str):
                    key = arg.value
                if key:
                    used.setdefault(key, f"{name}.py:{node.lineno}")
        return used

    def test_every_key_the_code_touches_is_described(self):
        import aiflow_task
        described = set(aiflow_task.Task.__annotations__)
        unknown = {k: where for k, where in self.used_keys().items() if k not in described}
        self.assertEqual(unknown, {}, "ключ задачи не описан в aiflow_task.Task")

    def test_every_described_key_is_in_the_code(self):
        import aiflow_task
        source = "".join(p.read_text(encoding="utf-8") for p in self.SCRIPTS.glob("*.py") if p.name != "aiflow_task.py")
        stale = [k for k in aiflow_task.Task.__annotations__ if f'"{k}"' not in source]
        self.assertEqual(stale, [], "ключ описан, но в коде его больше нет")

    def test_a_new_task_has_only_described_keys(self):
        import aiflow_task
        t = aiflow.normalize_task({"id": "a", "text": "x"})
        self.assertLessEqual(set(t), set(aiflow_task.Task.__annotations__))


class PauseTheButtonCannotLift(ProjectCase):
    """Нет базовой ветки: «Продолжить очередь» эту паузу не снимает, и об этом сказано прямо, а не «продолжает»."""

    def no_base(self, missing: bool = True) -> None:
        aiflow._BASE_SEEN[(str(self.root), "master")] = (time.time(), not missing)
        self.tick()

    def test_panel_knows_the_button_is_useless_and_what_to_do(self):
        self.no_base()
        paused = aiflow.build_state(self.store)["paused"]
        self.assertEqual(paused["reasons"], ["base_missing"])
        self.assertEqual([k["reason"] for k in paused["kept"]], ["base_missing"])
        self.assertIn("появится на origin", paused["kept"][0]["lifts"])

    def test_manual_pause_is_not_kept(self):
        self.store.command({"cmd": "pause"})
        self.tick()
        self.assertEqual(aiflow.build_state(self.store)["paused"]["kept"], [])
        self.assertIsNone(aiflow.paused_state({"paused": None}))

    def test_resume_says_why_the_queue_still_stands(self):
        self.no_base()
        self.store.command({"cmd": "resume"})
        events = self.tick()
        kept = [e for e in events if e["kind"] == "pause_kept"]
        self.assertEqual(len(kept), 1)
        self.assertIn("эту паузу не снимает", kept[0]["text"])
        self.assertIn("нет базовой ветки", kept[0]["text"])
        self.assertEqual(self.kinds(self.tick()).count("pause_kept"), 0)  # одно нажатие — одно сообщение

    def test_command_does_not_claim_the_queue_resumed(self):
        self.no_base()
        out = io.StringIO()
        with contextlib.redirect_stdout(out), mock.patch.object(aiflow, "queue_or_apply"):
            aiflow.cmd_resume(argparse.Namespace(), self.root)
        self.assertIn("всё ещё на паузе", out.getvalue())
        self.assertNotIn("Очередь возобновлена", out.getvalue())
        self.no_base(missing=False)
        out = io.StringIO()
        with contextlib.redirect_stdout(out), mock.patch.object(aiflow, "queue_or_apply"):
            aiflow.cmd_resume(argparse.Namespace(), self.root)
        self.assertIn("Очередь возобновлена", out.getvalue())


class BaseBranchCi(ProjectCase):
    """CI/CD базовой ветки в заголовке проекта: q["base_ci"]."""

    @staticmethod
    def run_of(name, conclusion="success", status="completed", url=None, at="2026-01-01T10:00:00Z"):
        return {"workflowName": name, "status": status, "conclusion": conclusion, "createdAt": at, "headSha": "abc1234def",
                "url": url or f"https://example.test/runs/{name}"}

    def list_calls(self) -> int:
        return sum(1 for c in self.gh.calls if c[:2] == ("run", "list"))

    def base_ci(self):
        return self.store.queue().get("base_ci")

    def test_red_workflow_makes_the_state_red_and_points_at_it(self):
        self.gh.runs = [self.run_of("ci"), self.run_of("deploy", "failure")]
        self.tick()
        b = self.base_ci()
        self.assertEqual((b["branch"], b["state"], b["url"]), ("master", "fail", "https://example.test/runs/deploy"))
        self.assertEqual([(w["name"], w["state"]) for w in b["workflows"]], [("ci", "ok"), ("deploy", "fail")])
        self.assertTrue(b["checked_at"])

    def test_running_workflow_and_green(self):
        self.gh.runs = [self.run_of("ci"), self.run_of("deploy", None, "in_progress")]
        self.tick()
        self.assertEqual(self.base_ci()["state"], "run")
        self.assertEqual(self.base_ci()["url"], "https://example.test/runs/deploy")
        self.gh.runs = [self.run_of("ci"), self.run_of("deploy", "cancelled")]
        self.tick()
        self.assertEqual(self.base_ci()["state"], "ok")

    def test_no_push_workflows_no_field(self):
        self.tick()
        self.assertNotIn("base_ci", self.store.queue())
        self.gh.runs = [self.run_of("ci")]
        self.tick()
        self.assertIsNotNone(self.base_ci())
        self.gh.runs = []
        self.tick()
        self.assertIsNone(self.base_ci())

    def test_gh_failure_keeps_the_last_value(self):
        self.gh.runs = [self.run_of("ci")]
        self.tick()
        checked = self.base_ci()["checked_at"]
        self.gh.runs_down = True
        self.tick()
        self.assertEqual(self.base_ci()["checked_at"], checked)
        self.assertEqual(self.base_ci()["state"], "ok")

    def test_watching_integration_reads_once_per_tick(self):
        self.gh.runs = [self.run_of("ci")]
        self.tick()
        self.tick()
        self.assertEqual(self.list_calls(), 2)

    def test_without_watching_the_green_state_is_read_at_most_every_two_minutes(self):
        self.set_config(watch_integration=False)
        self.gh.runs = [self.run_of("ci")]
        self.tick()
        self.tick()
        self.assertEqual(self.list_calls(), 1)
        q = self.store.queue()
        q["base_ci_read_at"] = ago(3)
        self.store.save_queue(q)
        self.tick()
        self.assertEqual(self.list_calls(), 2)

    def test_without_watching_a_running_state_is_read_every_tick(self):
        self.set_config(watch_integration=False)
        self.gh.runs = [self.run_of("ci", None, "in_progress")]
        self.tick()
        self.tick()
        self.assertEqual(self.list_calls(), 2)
        self.assertEqual(self.pauses_of_queue(), [])

    def pauses_of_queue(self):
        return sorted(self.store.queue().get("pauses") or {})

    def test_renamed_base_branch_drops_the_old_value(self):
        self.gh.runs = [self.run_of("ci")]
        self.tick()
        self.gh.runs_down = True
        self.set_config(base_branch="main")
        self.tick()
        self.assertIsNone(self.base_ci())

    def test_state_and_node_snapshot_carry_it(self):
        import aiflow_actions
        import aiflow_view
        self.assertNotIn("base_ci", aiflow_view.build_state(self.store))
        self.gh.runs = [self.run_of("ci", "failure")]
        self.tick()
        state = aiflow_view.build_state(self.store)
        self.assertEqual(state["base_ci"]["state"], "fail")
        self.assertEqual(aiflow_actions.sanitize(state, self.root)["base_ci"]["url"], "https://example.test/runs/ci")


class PushRunsFromGh(unittest.TestCase):
    """GH.push_runs и last_push_run на сыром ответе gh run list."""

    @staticmethod
    def gh(stdout: str, code: int = 0):
        gh = aiflow.GH.__new__(aiflow.GH)
        gh.call = lambda *a, **k: mock.Mock(returncode=code, stdout=stdout, stderr="")
        return gh

    RUNS = json.dumps([  # gh отдаёт от новых к старым
        {"workflowName": "pr-only", "event": "pull_request", "status": "completed", "conclusion": "failure", "createdAt": "5"},
        {"workflowName": "ci", "event": "workflow_dispatch", "status": "completed", "conclusion": "success", "createdAt": "4"},
        {"workflowName": "deploy", "event": "push", "status": "completed", "conclusion": "failure", "createdAt": "3", "url": "u3"},
        {"workflowName": "ci", "event": "push", "status": "completed", "conclusion": "failure", "createdAt": "2"},
    ])

    def test_only_push_workflows_and_their_newest_push_or_dispatch_run(self):
        runs = self.gh(self.RUNS).push_runs("master")
        self.assertEqual([(r["workflowName"], r["createdAt"]) for r in runs], [("ci", "4"), ("deploy", "3")])

    def test_pull_request_only_workflows_give_nothing(self):
        only = json.dumps([{"workflowName": "pr", "event": "pull_request", "status": "completed", "createdAt": "1"}])
        self.assertEqual(self.gh(only).push_runs("master"), [])
        self.assertIsNone(self.gh(only).last_push_run("master"))

    def test_failed_call_and_broken_json_give_none(self):
        self.assertIsNone(self.gh("", 1).push_runs("master"))
        self.assertIsNone(self.gh("{not json").push_runs("master"))

    def test_last_push_run_keeps_its_result_with_or_without_the_list(self):
        gh = self.gh(self.RUNS)
        red = gh.last_push_run("master")
        self.assertEqual((red["workflowName"], red["url"]), ("deploy", "u3"))
        self.assertEqual(gh.last_push_run("master", gh.push_runs("master")), red)
        running = [{"workflowName": "ci", "status": "in_progress"}]
        self.assertEqual(gh.last_push_run("master", running), {"status": "in_progress"})


class RedBaseHoldsOnlyReviews(ProjectCase):
    """Красная базовая ветка: задачи планируются и пишутся, ждут только ревью и мерж."""

    URL = "https://example.test/runs/1"

    def red(self) -> list[dict]:
        self.gh.push_run = {"status": "completed", "conclusion": "failure", "url": self.URL}
        return self.tick()

    def green(self) -> list[dict]:
        self.gh.push_run = {"status": "completed", "conclusion": "success"}
        return self.tick()

    def test_planning_and_implementation_go_on(self):
        self.add("a")
        self.to_plan_review("p", 3)
        self.gh.add_label(3, "plan-approved")
        self.red()
        self.tick()
        self.assertEqual(self.state("a"), "planning")
        self.assertEqual(self.state("p"), "in_progress")
        worker = next(x for x in self.claude.launched if x["agent"] == "aiflow:worker")
        self.assertIn("The CI of the base branch master is red now", worker["prompt"])  # чужую поломку не чинить
        self.assertIn(self.URL, worker["prompt"])
        planner = next(x for x in self.claude.launched if x["name"] == "planner: a")
        self.assertNotIn("is red now", planner["prompt"])

    def test_ready_pr_waits_for_the_green_branch(self):
        self.to_ready("a", 5)
        self.red()
        self.tick()
        self.assertEqual(self.state("a"), "ready")
        self.assertEqual(self.spawned, [])
        row = aiflow.build_state(self.store)["tasks"][0]
        self.assertEqual(row["activity"], "ревью начнётся, когда базовая ветка позеленеет")
        self.green()
        self.assertEqual(self.state("a"), "in_review")

    def test_queue_is_not_called_paused(self):
        events = self.red()
        text = next(e["text"] for e in events if e["kind"] == "paused")
        self.assertIn(self.URL, text)
        self.assertIn("Задачи планируются и пишутся как обычно", text)
        self.assertIn("продолжатся сами", text)
        state = aiflow.build_state(self.store)
        self.assertIsNone(state["paused"])  # значок, строка состояния и чат по нему говорят «пауза»
        hold = state["review_hold"]
        self.assertEqual((hold["reasons"], hold["url"]), (["integration_red"], self.URL))
        self.assertIn("почините ветку", hold["lifts"])  # в этих тестах aiflow сам не чинит (base_fix: off)
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            aiflow.print_status(state)
        self.assertIn("базовая ветка красная: ревью и мерж ждут", out.getvalue())
        self.assertNotIn("ПАУЗА", out.getvalue())
        self.assertIsNone(aiflow.build_state(self.store, {})["paused"])
        self.green()
        self.assertIsNone(aiflow.build_state(self.store)["review_hold"])

    def test_manual_pause_on_top_is_a_pause(self):
        self.red()
        self.store.command({"cmd": "pause"})
        self.tick()
        state = aiflow.build_state(self.store)
        self.assertEqual(state["paused"]["reasons"], ["manual"])
        self.assertEqual(state["review_hold"]["reasons"], ["integration_red"])
        out = io.StringIO()
        with contextlib.redirect_stdout(out), mock.patch.object(aiflow, "queue_or_apply"):
            aiflow.cmd_resume(argparse.Namespace(), self.root)
        self.assertIn("Очередь возобновлена. Ревью и мерж ждут: базовая ветка красная", out.getvalue())

    def test_resume_pressed_with_only_the_red_branch_says_nothing_false(self):
        self.red()
        self.store.command({"cmd": "resume"})
        self.assertEqual(self.kinds(self.tick()).count("pause_kept"), 0)  # очередь и так работает


class BaseFix(ProjectCase):
    """Базовая ветка покраснела после мержа: aiflow перезапускает упавшие задания, а если они падают снова —
    сам ставит задачу на починку, и она идёт несмотря на паузу."""

    config = {"base_fix": "auto"}
    SHA = "abc1234def5678"

    def red(self, attempt: int = 1) -> None:
        self.gh.push_run = {"status": "completed", "conclusion": "failure", "url": "https://example.test/runs/7",
                            "headSha": self.SHA, "databaseId": 7, "attempt": attempt, "displayTitle": "Merge ui"}

    def fix(self) -> dict:
        return self.store.queue().get("base_fix") or {}

    def pauses(self) -> list[str]:
        return sorted(self.store.queue().get("pauses") or {})

    def test_failed_jobs_are_run_again_first(self):
        self.red()
        events = self.tick()
        self.assertEqual(self.pauses(), ["integration_red"])
        self.assertEqual(self.gh.reruns, [7])
        self.assertIn("base_fix", self.kinds(events))
        self.assertEqual(self.fix()["reruns"], 1)
        self.assertNotIn("task", self.fix())
        self.tick()  # GitHub ещё показывает прежнюю, упавшую попытку: не перезапускаем снова и задачу не ставим
        self.assertEqual(self.gh.reruns, [7])
        self.assertEqual([t["id"] for t in self.store.tasks()], [])

    def test_green_rerun_resumes_the_queue_without_a_task(self):
        self.red()
        self.add("a")
        self.tick()
        self.gh.push_run = {"status": "in_progress"}
        self.tick()
        self.assertEqual(self.pauses(), ["integration_red"])
        self.gh.push_run = {"status": "completed", "conclusion": "success", "headSha": self.SHA, "attempt": 2}
        self.tick()
        self.assertEqual(self.pauses(), [])
        self.assertEqual(self.fix(), {})
        self.assertEqual([t["id"] for t in self.store.tasks()], ["a"])
        self.assertEqual(self.state("a"), "planning")

    def test_second_failure_gives_a_task_that_the_red_branch_does_not_hold(self):
        self.add("m1", state="merged", pr=11, title="UI kit", state_at=ago(20), cleaned=True)
        self.add("a")
        self.red()
        self.tick()
        self.red(attempt=2)
        events = self.tick()
        tid = "fix-base-abc1234"
        self.assertEqual(self.fix()["task"], tid)
        t = self.task(tid)
        self.assertTrue(t["base_fix"] and t["direct"])
        self.assertEqual(t["complexity"], "complex")
        for part in ("https://example.test/runs/7", self.SHA, "FAIL Tests.Login_is_limited", "m1: UI kit, PR #11",
                     "gh run view 7 --log-failed", "failed again"):
            self.assertIn(part, t["text"])
        self.assertIn(tid, " ".join(e["text"] for e in events if e["kind"] == "base_fix"))
        # исполнитель запущен сразу, без плана; обычная задача тоже идёт: красная ветка держит только ревью
        self.assertEqual(self.pauses(), ["integration_red"])
        self.assertEqual(t["state"], "in_progress")
        fixer = next(x for x in self.claude.launched if x["name"] == f"worker: {tid}")
        self.assertNotIn("Another task corrects it", fixer["prompt"])  # это и есть та задача
        self.assertEqual(self.state("a"), "planning")
        self.tick()
        self.assertEqual(len([x for x in self.store.tasks() if x.get("base_fix")]), 1)  # одна сборка — одна задача
        self.assertEqual(self.gh.reruns, [7])

    def test_offline_runners_hold_review_and_merge_until_one_is_back(self):
        # так было: раннеры падали дважды за ночь, сборки PR по часу стояли в очереди GitHub, а ревью ждали CI
        # до таймаута и уходили к человеку
        self.gh.runner_state = (0, ["home-server-2", "home-server-4"])
        self.add("a")
        self.tick()
        self.assertNotIn("runners_offline", self.store.queue().get("pauses") or {})  # минута офлайн — не повод
        q = self.store.queue()
        q["runners_offline_since"] = ago(aiflow_dispatcher.RUNNERS_OFFLINE_MINUTES + 1)
        self.store.save_queue(q)
        events = self.tick()
        self.assertIn("runners_offline", self.store.queue()["pauses"])
        self.assertIn("home-server-2", " ".join(e["text"] for e in events))
        self.assertEqual(self.state("a"), "planning")  # планирование идёт
        hold = aiflow.review_hold_state(self.store.queue(), {}, {})
        self.assertEqual(hold["title"], "все раннеры CI офлайн")
        self.assertIn("runners_offline", aiflow.blocking_pauses(self.store.queue()["pauses"], {"id": "a"}))
        self.gh.runner_state = (1, ["home-server-4"])
        self.tick()
        self.assertNotIn("runners_offline", self.store.queue().get("pauses") or {})

    def test_runner_that_drops_out_for_a_minute_does_not_pause_the_queue(self):
        # так было: единственный раннер на старте сборок после мержа на минуту-две пропадал для GitHub, и очередь
        # вставала на паузу «все раннеры CI офлайн», которая через минуту снималась сама
        self.gh.runner_state = (0, ["home-server-1"])
        self.tick()
        self.gh.runner_state = (1, [])
        self.tick()  # раннер вернулся: читается сразу, не через RUNNERS_CHECK_MINUTES
        q = self.store.queue()
        self.assertNotIn("runners_offline", q.get("pauses") or {})
        self.assertNotIn("runners_offline_since", q)
        q["runners_checked_at"] = ago(aiflow_dispatcher.RUNNERS_CHECK_MINUTES + 1)
        self.store.save_queue(q)
        self.gh.runner_state = (0, ["home-server-1"])
        self.tick()  # снова пропал: отсчёт с нуля, а не с первого раза
        self.assertNotIn("runners_offline", self.store.queue().get("pauses") or {})

    def test_runner_failure_is_rerun_every_few_minutes_and_gets_no_fix_task(self):
        # так было: пропала сеть на сервере с раннерами, задание упало без шагов и без лога, а очередь поставила
        # задачу чинить код
        self.gh.infra = "задания analysis упали без единого упавшего шага на раннере home-server-1"
        self.red()
        events = self.tick()
        self.assertEqual(self.gh.reruns, [7])
        self.assertIn("home-server-1", " ".join(e["text"] for e in events if e["kind"] == "base_fix"))
        self.red(attempt=2)
        self.tick()  # снова упала так же: задачу не ставим, и перезапуск не чаще раза в BASE_INFRA_RERUN_WAIT
        self.assertEqual(self.gh.reruns, [7])
        self.assertEqual([t["id"] for t in self.store.tasks()], [])
        self.assertIn("home-server-1", aiflow.base_fix_note(self.store.queue(), {"base_fix": "auto"}, {}))
        q = self.store.queue()
        q["base_fix"]["rerun_at"] = ago(aiflow_dispatcher.BASE_INFRA_RERUN_WAIT + 1)
        self.store.save_queue(q)
        self.tick()
        self.assertEqual(self.gh.reruns, [7, 7])
        self.gh.infra = None  # раннер вернулся, а упал уже код: обычный путь — перезапуск, потом задача
        self.red(attempt=3)
        self.tick()
        self.assertEqual(self.gh.reruns, [7, 7, 7])
        self.red(attempt=4)
        self.tick()
        self.assertTrue(any(t.get("base_fix") for t in self.store.tasks()))

    NO_RUNNER = "задания analysis упали без единого упавшего шага на раннере home-server-1"

    def no_runner(self, reruns: int = 0) -> None:
        self.gh.infra, self.gh.infra_names = self.NO_RUNNER, ["analysis"]
        for _ in range(reruns):
            aiflow.bump_infra_reruns(self.root, ["analysis"], "https://example.test/runs/1")

    def test_runner_reruns_are_counted_for_the_whole_project(self):
        self.no_runner()
        self.red()
        self.tick()
        self.assertEqual(self.pauses(), ["integration_red"])  # под пределом — как раньше
        self.assertEqual(self.gh.reruns, [7])
        self.assertEqual(aiflow.infra_reruns(self.root)["analysis"]["n"], 1)

    def test_job_without_a_runner_stops_at_the_limit_and_the_human_is_told_once(self):
        # так было: задание без раннера перезапускалось часами, а каждый мерж давал новый коммит и новую паузу
        self.no_runner(aiflow.CI_INFRA_RERUNS)
        self.red()
        events = self.tick()
        self.assertEqual(self.pauses(), [])
        self.assertEqual(self.gh.reruns, [])
        told = [e["text"] for e in events if e["kind"] == "ci_no_runner"]
        self.assertEqual(len(told), 1)
        self.assertIn("analysis", told[0])
        self.assertIn("https://example.test/runs/7", told[0])
        self.assertNotIn("base_red", self.kinds(events))
        self.assertEqual([t["id"] for t in self.store.tasks()], [])
        self.gh.push_run = dict(self.gh.push_run, headSha="fed9876cba5432", databaseId=8)  # следующий мерж
        events = self.tick()
        self.assertEqual((self.pauses(), self.gh.reruns), ([], []))
        self.assertNotIn("ci_no_runner", self.kinds(events))

    def test_pause_of_the_build_is_lifted_when_the_limit_is_reached(self):
        self.no_runner()
        self.red()
        self.tick()
        self.assertEqual(self.pauses(), ["integration_red"])
        for _ in range(aiflow.CI_INFRA_RERUNS - 1):  # ещё перезапуски — из ревью PR
            aiflow.bump_infra_reruns(self.root, ["analysis"], "https://example.test/runs/1")
        self.red(attempt=2)
        events = self.tick()
        self.assertEqual(self.pauses(), [])
        self.assertIn("unpaused", self.kinds(events))
        self.assertIn("ci_no_runner", self.kinds(events))
        self.assertEqual(self.gh.reruns, [7])

    def test_user_asked_fix_task_wins_over_the_limit(self):
        self.no_runner(aiflow.CI_INFRA_RERUNS)
        self.red()
        self.tick()
        q = self.store.queue()
        q["base_fix"]["wanted"] = True
        self.store.save_queue(q)
        self.tick()
        self.assertTrue(any(t.get("base_fix") for t in self.store.tasks()))

    def test_green_build_clears_the_runner_record(self):
        self.no_runner(2)
        self.gh.push_run = {"status": "completed", "conclusion": "success", "headSha": self.SHA, "attempt": 1}
        self.tick()
        self.assertEqual(aiflow.infra_reruns(self.root), {})

    def test_cancelled_fix_task_is_not_queued_again_but_a_runner_failure_is_still_rerun(self):
        self.red()
        self.tick()
        self.red(attempt=2)
        self.tick()
        tid = self.fix()["task"]
        self.patch(tid, state="cancelled")  # пользователь снял: упал раннер, а не код
        q = self.store.queue()
        q["base_fix"]["rerun_at"] = ago(aiflow_dispatcher.BASE_INFRA_RERUN_WAIT + 1)
        self.store.save_queue(q)
        self.gh.infra = "задания analysis упали без единого упавшего шага"
        self.red(attempt=3)
        self.tick()
        self.assertEqual(self.gh.reruns, [7, 7])
        self.assertEqual(len([t for t in self.store.tasks() if t.get("base_fix")]), 1)
        self.gh.infra = None
        self.red(attempt=4)
        self.tick()
        self.assertEqual(len([t for t in self.store.tasks() if t.get("base_fix")]), 1)  # вторую не ставим

    def test_task_the_user_gave_to_fix_the_base_is_used_instead_of_a_new_one(self):
        # так было: «поправь CI» встало за 17 секунд до fix-base-<sha>, и две сессии чинили одно и то же
        self.add("fix-ci")
        self.patch("fix-ci", base_fix=True)
        self.red()
        self.tick()
        self.red(attempt=2)
        events = self.tick()
        self.assertEqual(self.fix()["task"], "fix-ci")
        self.assertIsNone(self.store.task("fix-base-abc1234"))
        self.assertIn("fix-ci", " ".join(e["text"] for e in events if e["kind"] == "base_fix"))
        self.tick()
        self.assertEqual([x["id"] for x in self.store.tasks() if x.get("base_fix")], ["fix-ci"])

    def test_no_reruns_means_a_task_at_once(self):
        aiflow.write_json(self.root / ".aiflow" / "config.json", {"base_fix": "auto", "base_fix_reruns": 0})
        self.red()
        self.tick()
        self.assertEqual(self.gh.reruns, [])
        self.assertEqual(self.fix()["task"], "fix-base-abc1234")
        self.assertNotIn("failed again", self.task("fix-base-abc1234")["text"])

    def test_rerun_that_github_refused_gives_a_task(self):
        self.gh.rerun_ok = False
        self.red()
        self.tick()
        self.assertEqual(self.fix()["task"], "fix-base-abc1234")

    def test_rerun_that_never_started_gives_a_task_after_the_wait(self):
        self.red()
        self.tick()
        q = self.store.queue()
        q["base_fix"]["rerun_at"] = ago(aiflow_dispatcher.BASE_RERUN_WAIT + 1)
        self.store.save_queue(q)
        self.tick()
        self.assertEqual(self.gh.reruns, [7])
        self.assertEqual(self.fix()["task"], "fix-base-abc1234")

    def test_another_red_commit_starts_over(self):
        self.red()
        self.tick()
        self.gh.push_run = {**self.gh.push_run, "headSha": "fff0000aaa", "databaseId": 8, "url": "https://example.test/runs/8"}
        self.tick()
        self.assertEqual(self.gh.reruns, [7, 8])
        self.assertEqual(self.fix()["sha"], "fff0000aaa")

    def test_pr_of_the_fix_is_reviewed_through_the_pause(self):
        self.to_ready("fix-base-abc1234", 5)
        self.patch("fix-base-abc1234", base_fix=True, direct=True)
        self.to_ready("b", 6)
        q = self.store.queue()
        q["pauses"]["integration_red"] = {"at": aiflow.iso(), "until": None, "note": ""}
        q["base_fix"] = {"sha": self.SHA, "reruns": 1, "task": "fix-base-abc1234"}
        self.store.save_queue(q)
        self.red(attempt=2)
        self.tick()
        self.assertEqual(self.state("fix-base-abc1234"), "in_review")
        self.assertEqual(self.state("b"), "ready")

    def test_only_the_red_branch_pause_lets_the_fix_through(self):
        fix, usual = {"base_fix": True}, {"id": "a"}
        self.assertEqual(aiflow.blocking_pauses({"integration_red": {}}, fix), [])
        self.assertEqual(aiflow.blocking_pauses({"integration_red": {}, "manual": {}}, fix), ["manual"])
        self.assertEqual(aiflow.blocking_pauses({"integration_red": {}}, usual), ["integration_red"])
        self.assertEqual(aiflow.blocking_pauses({"integration_red": {}}, None), ["integration_red"])
        self.assertEqual(aiflow.blocking_pauses(None, fix), [])

    def test_manual_pause_stops_the_fix_too(self):
        self.store.command({"cmd": "pause"})
        aiflow.write_json(self.root / ".aiflow" / "config.json", {"base_fix": "auto", "base_fix_reruns": 0})
        self.red()
        self.tick()
        self.assertEqual(self.state("fix-base-abc1234"), "new")

    def test_panel_says_what_aiflow_does(self):
        def note() -> str:
            return aiflow.build_state(self.store)["review_hold"]["lifts"]

        self.red()
        events = self.tick()
        self.assertIn("перезапустил упавшие задания", note())
        self.assertIn("упал тест Tests.Login_is_limited", note())  # что упало, а не просто «ветка красная»
        self.assertTrue(aiflow.build_state(self.store)["review_hold"]["rerun"])
        self.assertIn("упал тест Tests.Login_is_limited", " ".join(e["text"] for e in events if e["kind"] == "base_fix"))
        self.red(attempt=2)
        self.tick()
        self.assertIn("чинит задача fix-base-abc1234", note())
        self.assertFalse(aiflow.build_state(self.store)["review_hold"]["rerun"])  # перезапуск кончился: ветка красная
        self.patch("fix-base-abc1234", state="needs_human")
        self.assertIn("ей нужны вы", note())
        self.patch("fix-base-abc1234", state="cancelled")
        self.assertIn("решите: поставить задачу на починку или продолжить ревью и мерж", note())  # задачу сняли: выбор за человеком
        self.assertTrue(aiflow.build_state(self.store)["review_hold"]["can_fix"])

    def test_off_means_only_the_pause(self):
        aiflow.write_json(self.root / ".aiflow" / "config.json", {"base_fix": "off"})
        self.red()
        events = self.tick()
        self.assertEqual(self.pauses(), ["integration_red"])
        self.assertEqual((self.gh.reruns, self.fix(), self.store.tasks()), ([], {}, []))
        self.assertNotIn("Чиню сам", next(e["text"] for e in events if e["kind"] == "paused"))


class FailedBuildLog(unittest.TestCase):
    """Конец лога упавшей сборки для чинящей задачи (GH.failed_log)."""

    LOG = "\n".join(f"backend\tRun dotnet test\t2026-11-21T15:52:{i:02d}.7085983Z {text}" for i, text in enumerate([
        "Passed!  - Failed:     0, Passed:    29, Skipped:     0, Total:    29 - A.Tests.dll",
        "[xUnit.net 00:00:21.03]     Api.Tests.RateLimitTests.Login_is_limited [FAIL]",
        "  Failed Api.Tests.RateLimitTests.Login_is_limited [15 s]",
        "  Error Message:",
        "   Shouldly.ShouldAssertException : response.StatusCode",
        "    should be",
        "HttpStatusCode.TooManyRequests",
        "Passed!  - Failed:     0, Passed:   277, Skipped:     0, Total:   277 - B.Tests.dll",
        "Failed!  - Failed:     1, Passed:   585, Skipped:     0, Total:   586 - Api.Tests.dll",
        "Passed!  - Failed:     0, Passed:   516, Skipped:     0, Total:   516 - C.Tests.dll",
        "##[error]Process completed with exit code 1.",
    ]))

    def gh(self, stdout: str, code: int = 0):
        gh = aiflow.GH.__new__(aiflow.GH)
        gh.call = lambda *a, **k: mock.Mock(returncode=code, stdout=stdout, stderr="")
        return gh

    def test_the_failed_test_is_taken_not_the_summaries_of_the_passed(self):
        log = self.gh(self.LOG).failed_log(7)
        self.assertIn("Login_is_limited [FAIL]", log)
        self.assertIn("HttpStatusCode.TooManyRequests", log)
        self.assertIn("Failed:     1", log)
        self.assertNotIn("A.Tests.dll", log)      # прошедшие сборки тестов место не занимают
        self.assertNotIn("backend", log)          # как и имя задания с шагом в каждой строке
        self.assertNotIn("2026-11-21T", log)

    def test_log_without_known_marks_gives_its_end(self):
        log = self.gh("job\tstep\t2026-11-21T15:52:21.1Z one\njob\tstep\t2026-11-21T15:52:22.1Z two").failed_log(7)
        self.assertEqual(log, "one\ntwo")

    def test_log_that_gh_did_not_give(self):
        self.assertEqual(self.gh("", code=1).failed_log(7), "")

    def test_failed_tests_are_named_shortly(self):
        log = self.gh(self.LOG).failed_log(7)
        self.assertEqual(aiflow.failed_tests(log), "тест RateLimitTests.Login_is_limited (ShouldAssertException)")
        timeout = ("  Failed Acme.Services.Graph.Tests.CycleTests.Two_calls_close_a_cycle [38 s]\n  Error Message:\n"
                   "   System.TimeoutException : Condition was not met in time.")
        self.assertEqual(aiflow.failed_tests(timeout), "тест CycleTests.Two_calls_close_a_cycle (TimeoutException)")
        many = "FAILED tests/test_a.py::test_one - AssertionError\nFAILED tests/test_a.py::test_two\n FAIL  src/x.test.ts > x"
        self.assertEqual(aiflow.failed_tests(many), "3 теста: tests/test_a.py::test_one, tests/test_a.py::test_two и ещё 1")
        self.assertEqual(aiflow.failed_tests("Passed!  - Failed:     0\nFailed!  - Failed: 1"), "")
        self.assertEqual(aiflow.failed_tests(""), "")

    # лог unittest с двух ОС: шум потоков до итогов, блок упавшего теста, итог «FAILED (errors=1)»
    UNITTEST = "\n".join(f"test ({os_})\tRun python -m unittest\t2026-12-12T10:30:{i:02d}.0127700Z {text}"
                         for os_ in ("windows-latest", "ubuntu-latest") for i, text in enumerate([
                             "..........Exception in thread aiflow-ui:",
                             "..Traceback (most recent call last):",
                             "    self.run()",
                             "======================================================================",
                             "ERROR: test_attach_copies_the_file (test_dispatcher.AttachTests.test_attach_copies_the_file)",
                             "----------------------------------------------------------------------",
                             "Traceback (most recent call last):",
                             f'  File "{os_}/tests/test_dispatcher.py", line 5551, in test_attach_copies_the_file',
                             "    code = aiflow.cmd_attach(args, self.root)",
                             "aiflow_core.AiflowError: 'claude' не найден в PATH",
                             "",
                             "----------------------------------------------------------------------",
                             "Ran 867 tests in 96.412s",
                             "",
                             "FAILED (errors=1, skipped=6)",
                             "##[error]Process completed with exit code 1.",
                         ]))

    def test_unittest_summary_is_not_a_test_name(self):
        log = self.gh(self.UNITTEST).failed_log(7)
        self.assertEqual(aiflow.failed_tests(log), "тест AttachTests.test_attach_copies_the_file (AiflowError)")
        self.assertEqual(aiflow.failed_tests("FAILED (errors=1, skipped=6)"), "")
        old = "FAIL: test_one (pkg.test_mod.Cases)\nERROR: test_two (pkg.test_mod.Cases.test_two)"  # до и после 3.11
        self.assertEqual(aiflow.failed_tests(old), "2 теста: Cases.test_one, Cases.test_two")

    def test_unittest_failure_goes_first_with_its_traceback(self):
        log = self.gh(self.UNITTEST).failed_log(7)
        self.assertTrue(log.startswith("ERROR: test_attach_copies_the_file"), log)
        self.assertIn("AiflowError: 'claude' не найден в PATH", log)
        self.assertEqual(log.count("ERROR: test_attach_copies_the_file"), 1)  # тот же тест на второй ОС — один раз
        self.assertLess(log.index("AiflowError"), log.index("Exception in thread"))
        long = "\n".join(["ERROR: test_x (m.C.test_x)", *(f"  frame {i}" for i in range(200)), "ValueError: the cause",
                          "Ran 1 test in 0.1s"])
        cut = aiflow_tools.failed_excerpt(long.splitlines())
        self.assertIn("ValueError: the cause", cut)  # причина — в конце трассировки: длинную режем в середине
        self.assertNotIn("frame 100", cut)


class EntryModuleNames(unittest.TestCase):
    """aiflow.py отдаёт имена из модулей aiflow_*: всё, что у него берут другие скрипты и тесты, в нём есть.
    После разбиения на модули review.py обращался к aiflow.dt, которого там уже не было, и падал бы на
    комментарии без даты: ни один тест этот путь не проходил."""

    def test_every_name_taken_from_aiflow_exists(self):
        import ast
        scripts = Path(aiflow.__file__).resolve().parent
        missing = []
        for path in [*scripts.glob("*.py"), *(scripts.parent / "tests").glob("*.py")]:
            tree = ast.parse(path.read_text(encoding="utf-8"))
            aliases = {"aiflow"} if path.name != "aiflow.py" else set()
            for node in ast.walk(tree):
                if isinstance(node, ast.Import):
                    aliases |= {a.asname or a.name for a in node.names if a.name == "aiflow"}
                elif isinstance(node, ast.ImportFrom) and node.module == "aiflow":
                    missing += [f"{path.name}: from aiflow import {a.name}" for a in node.names
                                if not hasattr(aiflow, a.name)]
            for node in ast.walk(tree):
                if isinstance(node, ast.Attribute) and isinstance(node.value, ast.Name) and node.value.id in aliases \
                        and isinstance(node.ctx, ast.Load) and not hasattr(aiflow, node.attr):
                    missing.append(f"{path.name}:{node.lineno}: aiflow.{node.attr}")
        self.assertEqual(missing, [])

    def test_comment_without_a_date_does_not_break_the_review(self):
        import review
        late = {"createdAt": "2026-11-21T10:00:00Z", "body": "поправь", "author": {"login": "me"}}
        got = review.human_comments([late], [{"submitted_at": ""}, {"submitted_at": "2026-11-20T10:00:00Z"}], None)
        self.assertEqual([c["text"] for c in got], ["поправь"])


class ReviewStartedByTheWorker(ProjectCase):
    """Исполнитель сам повторил `aiflow review` после сбоя: задача не должна числиться «ждёт ревью»."""

    def running(self, tid: str, pid: int) -> None:
        aiflow.write_json(self.root / ".aiflow" / tid / "phase.json",
                          {"pid": pid, "at": aiflow.iso(), "since": aiflow.iso(), "phase": "reviewer", "pr": 5})

    def test_running_review_moves_the_task_to_review(self):
        import os
        self.to_ready("a", 5)
        self.claude.sessions["w-a"]["state"] = "working"  # сессия занята: сама очередь ревью бы не начала
        self.tick()
        self.assertEqual(self.state("a"), "ready")
        self.running("a", os.getpid())
        self.tick()
        self.assertEqual(self.state("a"), "in_review")
        self.assertEqual(self.store.queue()["review_locks"], ["a"])
        self.assertEqual(self.spawned, [])  # второе ревью поверх идущего не запущено
        self.report("a", "worker", "approved", 5)  # итог раунда теперь разбирается
        self.tick()
        self.assertTrue(self.task("a").get("approved_sha"))

    def test_phase_file_of_a_dead_process_changes_nothing(self):
        self.to_ready("a", 5)
        self.claude.sessions["w-a"]["state"] = "working"
        self.running("a", 0)
        self.tick()
        self.assertEqual(self.state("a"), "ready")


class SkippedJobsInTheSummary(unittest.TestCase):
    def test_skipped_jobs_are_not_counted_as_passed(self):
        rollup = [{"conclusion": "SUCCESS"}, {"conclusion": "SKIPPED"}, {"conclusion": "SKIPPED"}, {"status": "IN_PROGRESS"}]
        self.assertEqual(aiflow.ci_text(aiflow.ci_summary(rollup)), "прошло 1 из 2")
        self.assertEqual(aiflow.ci_text(aiflow.ci_summary([{"conclusion": "SKIPPED"}])), "")


class WorktreeSetup(ProjectCase):
    """Новая рабочая копия задачи готовится командами worktree_setup: один раз, в фоне."""

    config = {"worktree_setup": ["restore", "install"]}

    def worktree(self, tid: str) -> Path:
        wt = self.root / ".claude" / "worktrees" / tid
        wt.mkdir(parents=True, exist_ok=True)
        return wt

    def test_setup_starts_once_when_the_worktree_appears(self):
        self.add("a")
        self.tick()  # сессия запущена, папки рабочей копии ещё нет
        self.assertEqual(self.setups, [])
        wt = self.worktree("a")
        self.tick()
        self.assertEqual(self.setups, [{"task": "a", "cwd": str(wt)}])
        self.tick()
        self.assertEqual(len(self.setups), 1)
        self.assertEqual(self.task("a")["setup"]["dir"], str(wt))

    def test_setup_starts_with_the_session_if_the_worktree_is_there(self):
        self.worktree("a")
        self.add("a")
        self.tick()
        self.assertEqual(len(self.setups), 1)

    def test_result_is_read_and_a_failure_is_told_once(self):
        self.worktree("a")
        self.add("a")
        self.tick()
        aiflow.write_json(self.root / ".aiflow" / "a" / "setup.json",
                          {"status": "failed", "at": aiflow.iso(), "command": "install", "code": 1})
        events = self.tick()
        self.assertEqual(self.task("a")["setup"]["status"], "failed")
        text = " ".join(e["text"] for e in events if e["kind"] == "error")
        self.assertIn("«install» (код 1)", text)
        self.assertIn("Задача идёт дальше", text)
        self.assertEqual(self.state("a"), "planning")  # задачу сбой подготовки не останавливает
        self.assertNotIn("error", self.kinds(self.tick()))
        self.assertEqual(len(self.setups), 1)

    def test_done_is_recorded(self):
        self.worktree("a")
        self.add("a")
        self.tick()
        aiflow.write_json(self.root / ".aiflow" / "a" / "setup.json", {"status": "done", "at": aiflow.iso()})
        self.tick()
        self.assertEqual(self.task("a")["setup"]["status"], "done")

    def test_task_that_already_runs_is_left_alone(self):
        # задача начата до включения настройки: в её копии исполнитель может как раз собирать проект
        self.to_ready("a", 5)
        self.worktree("a")
        self.claude.sessions["w-a"]["state"] = "working"
        self.tick()
        self.tick()
        self.assertEqual(self.setups, [])
        self.assertNotIn("setup", self.task("a"))

    def test_no_commands_no_setup(self):
        aiflow.write_json(self.root / ".aiflow" / "config.json", {"plan_check": "off"})
        self.worktree("a")
        self.add("a")
        self.tick()
        self.assertEqual(self.setups, [])
        self.assertNotIn("setup", self.task("a"))

    def test_command_waits_until_git_has_checked_out_the_worktree(self):
        # так было: подготовка стартовала через секунду после запуска сессии, папка уже была, а файлов ещё нет —
        # dotnet restore не нашёл Acme.slnx
        repo = self.tmp / "checkout-repo"
        repo.mkdir()
        git = lambda *a, cwd=repo: subprocess.run(["git", *a], cwd=cwd, capture_output=True, check=True)  # noqa: E731
        git("init", "-q", "-b", "master")
        (repo / "App.slnx").write_text("x", encoding="utf-8")
        git("add", "App.slnx")
        git("-c", "user.email=a@b", "-c", "user.name=t", "commit", "-q", "-m", "init")
        wt = repo / ".claude" / "worktrees" / "a"
        git("worktree", "add", "-q", "--no-checkout", "-b", "ai/a", str(wt))  # папка есть, файлов и индекса нет
        timer = threading.Timer(1.5, lambda: git("checkout", "-q", "-f", "ai/a", cwd=wt))
        timer.start()
        self.addCleanup(timer.cancel)
        py = shell_python()
        aiflow.write_json(self.root / ".aiflow" / "config.json",
                          {"worktree_setup": [f'{py} -c "open(\'App.slnx\').read()"']})
        with contextlib.redirect_stdout(io.StringIO()):
            code = aiflow.cmd_setup_worktree(argparse.Namespace(id="a", dir=str(wt)), self.root)
        self.assertEqual(code, 0)
        self.assertEqual(aiflow.read_json(self.root / ".aiflow" / "a" / "setup.json")["status"], "done")

    def test_command_runs_the_commands_in_the_worktree_and_stops_at_a_failure(self):
        self.addCleanup(setattr, aiflow, "SETUP_CHECKOUT_WAIT", aiflow.SETUP_CHECKOUT_WAIT)
        aiflow.SETUP_CHECKOUT_WAIT = 0  # здесь папка без git: ждать выкладки нечего
        wt = self.worktree("a")
        self.add("a")
        py = shell_python()
        cmds = [f'{py} -c "open(\'one.txt\', \'w\').write(\'1\')"', f'{py} -c "raise SystemExit(3)"',
                f'{py} -c "open(\'three.txt\', \'w\').write(\'3\')"']
        aiflow.write_json(self.root / ".aiflow" / "config.json", {"worktree_setup": cmds})
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            code = aiflow.cmd_setup_worktree(argparse.Namespace(id="a", dir=str(wt)), self.root)
        self.assertEqual(code, 1)
        self.assertTrue((wt / "one.txt").exists())      # выполнено в папке рабочей копии
        self.assertFalse((wt / "three.txt").exists())   # после сбоя дальше не идём
        res = aiflow.read_json(self.root / ".aiflow" / "a" / "setup.json")
        self.assertEqual((res["status"], res["code"]), ("failed", 3))
        aiflow.write_json(self.root / ".aiflow" / "config.json", {"worktree_setup": cmds[:1]})
        with contextlib.redirect_stdout(io.StringIO()):
            self.assertEqual(aiflow.cmd_setup_worktree(argparse.Namespace(id="a", dir=str(wt)), self.root), 0)
        self.assertEqual(aiflow.read_json(self.root / ".aiflow" / "a" / "setup.json")["status"], "done")


class LongChecksInTheInstructions(unittest.TestCase):
    """На настоящей задаче исполнитель семь раз запустил четырёхминутную проверку, из них четыре — чтобы
    посмотреть другую часть того же вывода: полчаса из часа с небольшим. Правила об этом — в инструкции."""

    def test_sessions_are_told_to_batch_calls_without_shell_chains(self):
        # так было: 65–85% ходов с одним вызовом, а Claude Code в рабочей копии отказывал составным командам
        # («too complex to verify») — 761 отказ в задачах одного проекта, каждый стоил хода
        agents = Path(aiflow.__file__).resolve().parent.parent / "agents"
        for name in ("worker.md", "planner.md"):
            text = " ".join((agents / name).read_text(encoding="utf-8").split())
            with self.subTest(name):
                for part in ("## Tool calls", "what else can I read, search or run now, without the result of this call?",
                             "do not start a command with `cd`", "Do not join commands with `&&` or `;`",
                             "One git command per call"):
                    self.assertIn(part, text)
                self.assertNotIn("as one Bash command with `;`", text)

    def test_worker_is_told_to_run_a_long_check_once(self):
        text = (Path(aiflow.__file__).resolve().parent.parent / "agents" / "worker.md").read_text(encoding="utf-8")
        for part in ("run it one time and keep its full output in a file",
                     "Do not run the check again to see another part of the same output",
                     # файл тестов шёл по 1,5–4 минуты и был запущен семь раз: при починке — только упавшие случаи
                     "run only the test cases that you write or that failed",
                     "Select them by name with the filter of the test runner",
                     "one run for each set of edits, not one run for each failure",
                     "Run the local checks before the push only if the merge had conflicts",
                     # пока PR на ревью, мержатся другие, в том числе с общими файлами: база вливается вместе с правкой
                     "Before each push in this turn, run `git fetch origin`",
                     # так было в жизни: правка по замечаниям ушла в PR после одних тестов по имени — CI упал на
                     # линтере; в другой задаче проверка назвала сбой линтера, но исполнитель прочитал только конец лога
                     "the linter and the type check for the files that you changed in this round",
                     "find every step that failed, not only the last one",
                     # так было в жизни: задача шла 75 минут, из них ~15 — линтер всего фронтенда (8,5 мин) и тесты
                     # трёх папок, запущенные одновременно; полный прогон повторял CI, который идёт вместе с ревью
                     "Never the whole test suite, a whole feature folder or the project's full check",
                     "not `npm run lint` on the whole project",
                     "one time before the push, after the last edit",
                     "One check at a time",
                     "Do not run the full suite: CI does"):
            self.assertIn(part, " ".join(text.split()))


ASKS = PLAN + """

## Open questions
- Фон берётся из баннера или из обложки? Варианты: баннер, обложка, оба. Рекомендую обложку.
- [ ] Настройка включена по умолчанию?
  Рекомендую: да.
- [x] Закрытый вопрос: решено в «Edge cases».

## Acceptance criteria
- [ ] готово
"""


class PlanQuestions(ProjectCase):
    """У планировщика есть вопросы к пользователю: план с ними не одобряется, иначе он решил бы сам."""

    def with_questions(self, tid: str = "a", pr: int = 3) -> None:
        self.add(tid)
        self.tick()
        self.gh.add_pr(pr, tid, body=ASKS)
        self.report(tid, "planner", "plan_ready", pr, complexity="complex")
        self.claude.finish_turn(self.sid(tid, "planner"))

    def test_questions_are_read_from_the_plan(self):
        self.assertEqual(aiflow.plan_questions(ASKS), [
            "Фон берётся из баннера или из обложки? Варианты: баннер, обложка, оба. Рекомендую обложку.",
            "Настройка включена по умолчанию? Рекомендую: да."])
        self.assertEqual(aiflow.plan_questions(PLAN), [])
        self.assertEqual(aiflow.plan_questions(None), [])
        self.assertEqual(aiflow.plan_questions("## Open questions\n\nNone.\n\n## Files\n- a.py"), [])
        self.assertEqual(aiflow.plan_questions("## Open questions\n- none\n"), [])
        self.assertEqual(aiflow.plan_questions("### open questions for the user\n1. Один?\n2) Два?\n"), ["Один?", "Два?"])
        # список другого раздела вопросами не считается
        self.assertEqual(aiflow.plan_questions("## Open questions\n## Files\n- a.py\n"), [])

    def test_plan_ready_says_that_the_plan_cannot_be_approved(self):
        self.with_questions()
        text = next(e["text"] for e in self.tick() if e["kind"] == "plan_ready")
        self.assertIn("вопросов к вам: 2", text)
        self.assertIn("одобрить нельзя", text)
        row = aiflow.build_state(self.store, self.claude.agents())["tasks"][0]
        self.assertEqual(len(row["questions"]), 2)
        self.assertIn("ответить на вопросы планировщика (2)", row["needs"])
        # и в самой строке задачи на доске: без этого задача с точкой на «Обсуждение» выглядит зависшей
        self.assertTrue(row["activity"].startswith("ждёт вас: ответить на вопросы планировщика (2)"))

    def test_answered_planner_is_not_waiting_for_you(self):
        # ответили в чате планировщика: пока он вносит ответ в план, в «Ждут вас» задачи нет
        self.with_questions()
        self.tick()
        self.claude.sessions[self.sid("a", "planner")]["state"] = "working"
        row = aiflow.build_state(self.store, self.claude.agents())["tasks"][0]
        self.assertIsNone(row["needs"])
        self.assertIn("вносит ваши ответы в план", row["activity"])
        self.claude.finish_turn(self.sid("a", "planner"))  # закончил, а план не обновил: вопросы снова ждут
        row = aiflow.build_state(self.store, self.claude.agents())["tasks"][0]
        self.assertIn("ответить на вопросы планировщика (2)", row["needs"])

    def test_approval_with_open_questions_is_taken_back(self):
        self.with_questions()
        self.tick()
        self.gh.add_label(3, "plan-approved")  # метку поставили в GitHub, мимо панели
        events = self.tick()
        self.assertEqual(self.state("a"), "plan_review")
        self.assertNotIn("plan-approved", self.gh.labels(3))
        self.assertFalse(self.task("a").get("plan_approved"))
        text = next(e["text"] for e in events if e["kind"] == "plan_questions")
        self.assertIn("план не одобрен", text)
        self.assertIn("вопросов к вам: 2", text)
        self.assertEqual([x for x in self.claude.launched if x["agent"] == "aiflow:worker"], [])

    def test_plan_is_approved_after_the_answers_are_in_it(self):
        self.with_questions()
        self.tick()
        self.gh.prs[3]["body"] = PLAN + "\n\n## Edge cases\n- фон из обложки (ответ пользователя)\n"
        self.report("a", "planner", "plan_ready", 3, complexity="complex")
        events = self.tick()
        self.assertNotIn("plan_questions", self.task("a"))
        self.assertNotIn("Вопросов к вам", next(e["text"] for e in events if e["kind"] == "plan_updated"))
        self.gh.add_label(3, "plan-approved")
        self.tick()
        self.tick()
        self.assertEqual(self.state("a"), "in_progress")

    def test_command_and_panel_refuse_with_the_questions(self):
        self.with_questions()
        self.tick()
        with self.assertRaises(aiflow.AiflowError) as cm:
            aiflow.approve_plan(self.store, "a", self.gh)
        self.assertIn("вопросы без ответа", str(cm.exception))
        self.assertIn("1. Фон берётся из баннера", str(cm.exception))
        self.assertNotIn("plan-approved", self.gh.labels(3))
        self.gh.prs[3]["body"] = PLAN
        self.assertEqual(aiflow.approve_plan(self.store, "a", self.gh), 3)
        self.assertIn("plan-approved", self.gh.labels(3))

    def test_approve_from_the_queue_and_its_refusal(self):
        self.with_questions()
        self.tick()
        self.store.command({"cmd": "approve", "id": "a"})
        events = self.tick()
        self.assertNotIn("plan-approved", self.gh.labels(3))
        self.assertTrue(any(e["kind"] == "error" and "план не одобрен" in e["text"] for e in events))
        self.gh.prs[3]["body"] = PLAN
        cid = self.store.command({"cmd": "approve", "id": "a"})
        self.assertIsNotNone(self.store.drop_command(cid))  # отменено до прохода
        self.tick()
        self.assertNotIn("plan-approved", self.gh.labels(3))
        self.store.command({"cmd": "approve", "id": "a"})
        self.tick()
        self.assertIn("plan-approved", self.gh.labels(3))

    def test_notification_has_no_approve_button(self):
        panel = {"url": "http://127.0.0.1:8765/", "project": "p", "token": "t", "repo_url": "", "prs": {"a": 3}}
        ev = {"kind": "plan_ready", "task": "a", "text": "x"}
        self.assertIn("Одобрить план", [a for a, _ in aiflow.toast_actions(panel, ev)])
        labels = [a for a, _ in aiflow.toast_actions({**panel, "questions": {"a": 2}}, ev)]
        self.assertNotIn("Одобрить план", labels)
        self.assertIn("Открыть чат", labels)

    def test_planner_is_told_where_to_put_the_questions(self):
        text = (Path(aiflow.__file__).resolve().parent.parent / "prompts" / "planner-plan.md").read_text(encoding="utf-8")
        self.assertIn("## Open questions", text)
        self.assertIn("aiflow does not accept the approval of the plan", " ".join(text.split()))


class AmendmentNotInThePlanYet(ProjectCase):
    """Так было в жизни: пользователь дополнил задачу, через секунду планировщик отчитался о плане, и «план
    готов» с кнопкой одобрения пришло раньше, чем дополнение дошло до планировщика."""

    def amend(self, tid: str = "a", delivered: str | None = None) -> None:
        self.patch(tid, amendments=[{"n": 1, "at": aiflow.iso(), "text": "ещё пункт", "source": "cli", "author": None,
                                     "delivered_at": delivered}])

    def plan_reported_before_the_amendment_arrives(self) -> list[dict]:
        self.add("a")
        self.tick()  # планировщик работает
        self.gh.add_pr(3, "a")
        self.amend()  # дополнение принято, но сессия занята: его отдаст хук в конце её хода
        self.report("a", "planner", "plan_ready", 3, complexity="complex")
        return self.tick()

    def deliver_and_report_again(self) -> list[dict]:
        t = self.task("a")
        t["amendments"][0].update(delivered_at=aiflow.iso(), via="hook")
        self.store.save_task(t)
        aiflow.time.sleep(1.1)  # отчёт позже доставки: время в отчётах — с точностью до секунды
        self.report("a", "planner", "plan_ready", 3, complexity="complex")
        self.claude.finish_turn(self.sid("a", "planner"))
        return self.tick()

    def test_plan_is_not_announced_until_the_amendment_is_in_it(self):
        events = self.plan_reported_before_the_amendment_arrives()
        self.assertEqual(self.state("a"), "plan_review")
        self.assertNotIn("plan_ready", self.kinds(events))  # уведомления с «Одобрить план» нет
        wait = next(e["text"] for e in events if e["kind"] == "plan_wait")
        self.assertIn("ещё нет дополнения №1", wait)
        self.assertNotIn("plan_wait", aiflow.NOTIFY_KINDS)
        row = aiflow.build_state(self.store, self.claude.agents())["tasks"][0]
        self.assertIsNone(row["needs"])  # в «Ждут вас» задачи нет: одобрять пока нечего
        self.assertIn("вносит в план дополнение №1", row["activity"])

        events = self.deliver_and_report_again()
        ready = next(e["text"] for e in events if e["kind"] == "plan_ready")
        self.assertIn("ваше дополнение в нём", ready)
        self.assertNotIn("plan_owed", self.task("a"))
        row = aiflow.build_state(self.store, self.claude.agents())["tasks"][0]
        self.assertEqual(row["needs"], "обсудить и одобрить план")
        self.assertEqual(row["activity"], "ждёт вас: обсудить и одобрить план")

    def test_approval_before_the_amendment_is_in_the_plan_is_taken_back(self):
        self.plan_reported_before_the_amendment_arrives()
        self.gh.add_label(3, "plan-approved")
        events = self.tick()
        self.assertEqual(self.state("a"), "plan_review")
        self.assertNotIn("plan-approved", self.gh.labels(3))
        self.assertIn("ещё нет вашего дополнения №1", next(e["text"] for e in events if e["kind"] == "plan_questions"))
        with self.assertRaises(aiflow.AiflowError) as cm:
            aiflow.approve_plan(self.store, "a", self.gh)
        self.assertIn("ещё нет вашего дополнения №1", str(cm.exception))

        self.deliver_and_report_again()
        self.assertEqual(aiflow.approve_plan(self.store, "a", self.gh), 3)
        self.tick()
        self.tick()
        self.assertEqual(self.state("a"), "in_progress")

    def test_amendment_the_planner_had_before_its_report_is_in_the_plan(self):
        self.add("a")
        self.tick()
        self.gh.add_pr(3, "a")
        self.amend(delivered=ago(2))  # хук отдал дополнение посреди работы, план написан уже с ним
        self.report("a", "planner", "plan_ready", 3, complexity="complex")
        self.claude.finish_turn(self.sid("a", "planner"))
        events = self.tick()
        self.assertIn("plan_ready", self.kinds(events))
        self.assertEqual(aiflow.unplanned_amendments(self.task("a")), [])

    def test_task_from_an_older_version_is_not_blocked(self):
        # у задачи, начатой до этой версии, времени отчёта о плане нет: берётся из самого отчёта
        self.to_plan_review("a", 3)
        t = self.task("a")
        t.pop("plan_at", None)
        t["amendments"] = [{"n": 1, "at": ago(30), "text": "x", "source": "cli", "author": None,
                            "delivered_at": ago(20), "via": "launch"}]
        self.store.save_task(t)
        self.tick()
        self.assertEqual(aiflow.unplanned_amendments(self.task("a")), [])
        self.assertEqual(aiflow.build_state(self.store, self.claude.agents())["tasks"][0]["needs"], "обсудить и одобрить план")

    def test_panel_calls_the_user_when_the_amendment_does_not_reach_the_planner(self):
        self.plan_reported_before_the_amendment_arrives()
        t = self.task("a")
        t["amendments"][0]["at"] = ago(15)
        self.store.save_task(t)
        self.claude.sessions[self.sid("a", "planner")]["state"] = "failed"
        row = aiflow.build_state(self.store, self.claude.agents())["tasks"][0]
        self.assertIn("не попало в план", row["needs"])


class RetryAfterTheReviewLimit(ProjectCase):
    """Так было в жизни: пять раундов из пяти, задача у человека, он жмёт «Повторить» — ревью считает те же пять
    раундов, и через минуту задача снова у человека. Кнопка ничего не давала."""

    def to_limit(self, review: dict) -> None:
        self.to_ready("a", 1, files=["a.py"])
        self.tick()
        aiflow.write_json(self.root / ".aiflow" / "a" / "review.json", {"at": aiflow.iso(), "pr": 1, **review})
        self.report("a", "worker", "limit_reached", 1, summary=review["message"])
        self.tick()
        self.assertEqual(self.state("a"), "needs_human")

    def retry(self) -> list[dict]:
        self.store.command({"cmd": "retry", "id": "a"})
        return self.tick()

    def test_retry_gives_more_review_rounds(self):
        self.to_limit({"status": "limit_reached", "rounds_done": 5, "max_rounds": 5, "message": "лимит раундов исчерпан"})
        events = self.retry()
        self.assertEqual(self.task("a")["extra_rounds"], 2)  # retry_rounds: ещё два раунда — шестой и седьмой
        self.assertIn("повтор даёт ещё 2", " ".join(e["text"] for e in events))
        row = aiflow.build_state(self.store, self.claude.agents())["tasks"][0]
        self.assertEqual(row["max_rounds"], 7)

    def test_second_retry_before_a_round_gives_nothing_more(self):
        self.to_limit({"status": "limit_reached", "rounds_done": 5, "max_rounds": 5, "message": "лимит раундов исчерпан"})
        self.retry()
        self.patch("a", state="needs_human", history=self.task("a")["history"])
        self.retry()
        self.assertEqual(self.task("a")["extra_rounds"], 2)

    def test_retry_after_the_added_rounds_gives_two_more(self):
        self.to_limit({"status": "limit_reached", "rounds_done": 7, "max_rounds": 7, "message": "лимит раундов исчерпан"})
        self.patch("a", extra_rounds=2)
        self.retry()
        self.assertEqual(self.task("a")["extra_rounds"], 4)

    def test_retry_after_red_ci_starts_the_count_again(self):
        streak = self.root / ".aiflow" / "a" / "review_state.json"
        self.to_limit({"status": "limit_reached", "failed": ["frontend"], "message": "CI красный 5 раз подряд"})
        aiflow.write_json(streak, {"status": "ci_failed", "key": "", "n": 6})
        self.retry()
        self.assertFalse(streak.exists())
        self.assertNotIn("extra_rounds", self.task("a"))

    def test_retry_for_another_reason_gives_no_rounds(self):
        self.to_ready("a", 1, files=["a.py"])
        self.tick()
        aiflow.write_json(self.root / ".aiflow" / "a" / "review.json", {"at": aiflow.iso(), "pr": 1, "status": "error", "message": "x"})
        self.patch("a", review_retried=True)
        self.report("a", "worker", "error", 1, summary="сбой ревьюера")
        self.tick()
        self.assertEqual(self.state("a"), "needs_human")
        self.retry()
        self.assertNotIn("extra_rounds", self.task("a"))


class ModelCycles(ProjectCase):
    """Цикл модели — один раз весь контекст ушёл на сервер и вернулся ответ. По числу циклов видно, где задача
    тратит время: сессия в 150 циклов идёт долго, даже если токенов немного."""

    def transcript(self, session_id: str, replies: list[tuple[str, str]], subagent: str | None = None) -> None:
        d = self.tmp / "claude" / "projects" / "p"
        path = d / session_id / "subagents" / f"{subagent}.jsonl" if subagent else d / f"{session_id}.jsonl"
        path.parent.mkdir(parents=True, exist_ok=True)
        lines = []
        for mid, model in replies:
            msg = {"type": "assistant", "message": {"id": mid, "model": model, "usage": {"input_tokens": 10, "output_tokens": 5}}}
            lines += [json.dumps(msg)] * 2  # один ответ пишется в журнал по записи на каждый блок: цикл всё равно один
        path.write_text("\n".join(lines) + "\n", encoding="utf-8")

    def first_session(self) -> str:
        """Полный id разговора первой сессии планировщика (в жизни его даёт claude agents)."""
        t = self.task("a")
        t["sessions"]["planner"][0]["session_id"] = "uuid-first"
        self.store.save_task(t)
        return "uuid-first"

    def test_cycles_are_counted_by_session_subagents_and_reviewer(self):
        self.add("a")
        self.tick()
        planner = self.first_session()
        self.transcript(planner, [("m1", "claude-opus-5-5"), ("m2", "claude-opus-5-5"), ("m3", "claude-opus-5-5")])
        self.transcript(planner, [("s1", "claude-haiku-5-5"), ("s2", "claude-haiku-5-5")], subagent="agent-1")
        aiflow.write_json(self.root / ".aiflow" / "a" / "reviewer.json", {"runs": [
            {"session": "ses_1", "round": 1, "pr": 1, "model": "m/deepseek", "steps": 40, "input": 1, "output": 1},
            {"session": "ses_1", "round": 2, "pr": 1, "model": "m/deepseek", "steps": 7, "input": 1, "output": 1}]})
        self.tick()
        t = self.task("a")
        self.assertEqual((t["usage"][planner]["cycles"], t["usage"][planner]["sub_cycles"]), (3, 2))
        self.assertEqual(aiflow.task_cycles(t), {"planner": 3, "reviewer": 47, "subagents": 2})
        row = aiflow.build_state(self.store, self.claude.agents())["tasks"][0]
        self.assertEqual(row["cycles"], {"planner": 3, "reviewer": 47, "subagents": 2})
        self.assertEqual({m: u["cycles"] for m, u in row["usage"].items()},
                         {"claude-opus-5-5": 3, "claude-haiku-5-5": 2, "m/deepseek": 47})  # столбец «Циклы» по моделям

    def test_resumed_session_does_not_count_the_copied_history_again(self):
        self.add("a")
        self.tick()
        first = self.first_session()
        t = self.task("a")
        t["sessions"]["planner"].append({"id": "p2", "name": "planner: a", "started_at": aiflow.iso(), "session_id": "uuid-second"})
        self.store.save_task(t)
        self.transcript(first, [("m1", "claude-opus-5-5"), ("m2", "claude-opus-5-5")])
        self.transcript("uuid-second", [("m1", "claude-opus-5-5"), ("m2", "claude-opus-5-5"), ("m3", "claude-opus-5-5")])
        self.tick()
        self.assertEqual(aiflow.task_cycles(self.task("a")), {"planner": 3})

    def test_task_from_an_older_version_has_no_cycles(self):
        self.add("a", state="merged", usage={"uuid": {"role": "worker", "model": "claude-sonnet-5-5", "input": 5, "output": 5,
                                                      "cache_read": 0, "cache_write": 0, "models": {}}})
        row = aiflow.build_state(self.store)["tasks"][0]
        self.assertEqual(row["cycles"], {})

    def test_stats_give_cycles_of_a_finished_task_by_role(self):
        for tid, n in (("a", 100), ("b", 200), ("c", 300)):
            self.add(tid, state="merged", usage={"u": {"role": "worker", "cycles": n, "sub_cycles": 10, "models": {}},
                                                 "reviewer": {"role": "reviewer", "cycles": 50, "models": {}}})
        self.add("d", usage={"u": {"role": "worker", "cycles": 9000, "models": {}}})  # не закончена: в медиану не входит
        stats = aiflow.build_stats(self.store)
        self.assertEqual([(c["role"], c["median"], c["tasks"]) for c in stats["cycles"]],
                         [("worker", 200, 3), ("reviewer", 50, 3), ("subagents", 10, 3)])
        buf = io.StringIO()
        with contextlib.redirect_stdout(buf):
            aiflow.print_stats("x", stats)
        self.assertIn("Циклов модели на выполненную задачу (медиана): исполнитель — 200, ревьюер — 50, сабагенты — 10", buf.getvalue())


class StepTimeAndCycles(ProjectCase):
    """Число циклов задачи целиком не говорит, где она тратит время. По шагам доски — говорит: сколько задача
    провела на шаге и сколько циклов модели там прошло. Панель показывает это по наведению на шаг."""

    DAY = "2026-03-01T"

    def history(self, *steps: tuple[str, str | None, str | None]) -> list[dict]:
        out = [{"at": self.DAY + "10:00:00+00:00", "event": "created", "by": "intake"}]
        return out + [{"at": self.DAY + at + "+00:00", "from": a, "to": b} for at, a, b in steps]

    def merged_task(self, **more) -> dict:
        self.add("a", **{"state": "merged", "pr": 1, **more}, history=self.history(
            ("10:05:00", "new", "planning"), ("10:20:00", "planning", "plan_review"),
            ("11:00:00", "plan_review", "approved"), ("11:00:30", "approved", "in_progress"),
            ("11:30:30", "in_progress", "needs_human"), ("11:50:30", "needs_human", "in_progress"),
            ("12:00:30", "in_progress", "ready"), ("12:10:30", "ready", "in_review"),
            ("12:40:30", "in_review", "merged")))
        return self.task("a")

    def test_time_is_counted_by_board_step(self):
        steps = {s["step"]: s for s in aiflow.task_steps(self.merged_task())}
        self.assertEqual({i: s["minutes"] for i, s in steps.items()}, {0: 5.0, 1: 15.0, 2: 40.5, 3: 60.0, 4: 10.0, 5: 30.0})
        # «нужен человек» — время шага, на котором задача остановилась, и отдельно: сколько из него ждали человека
        self.assertEqual(steps[3]["human_minutes"], 20.0)
        self.assertEqual(steps[5]["human_minutes"], 0.0)

    def test_entry_without_a_transition_does_not_cut_the_step(self):
        hist = self.history(("10:05:00", "new", "planning"))
        hist.append({"at": self.DAY + "10:10:00+00:00", "event": "split", "into": ["b"]})
        hist.append({"at": self.DAY + "10:25:00+00:00", "from": "planning", "to": "merged"})
        self.add("a", state="merged", history=hist)
        self.assertEqual([(s["step"], s["minutes"]) for s in aiflow.task_steps(self.task("a"))], [(0, 5.0), (1, 20.0)])

    def transcript(self, session_id: str, replies: list[tuple[str, str]], subagent: str | None = None) -> None:
        d = self.tmp / "claude" / "projects" / "p"
        path = d / session_id / "subagents" / f"{subagent}.jsonl" if subagent else d / f"{session_id}.jsonl"
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text("".join(json.dumps({"type": "assistant", "timestamp": self.DAY + at + ".000Z", "message": {
            "id": mid, "model": "claude-opus-5-5", "usage": {"input_tokens": 1, "output_tokens": 1}}}) + "\n"
            for mid, at in replies), encoding="utf-8")

    def test_cycles_are_put_on_the_step_the_task_was_at(self):
        t = self.merged_task(cleaned=False, state="in_review", sessions={
            "planner": [{"id": "p1", "name": "planner: a", "started_at": self.DAY + "10:05:00+00:00", "session_id": "uuid-p"}],
            "worker": [{"id": "w1", "name": "worker: a", "started_at": self.DAY + "11:00:30+00:00", "session_id": "uuid-w"}]})
        t["history"] = t["history"][:-1]  # ещё на ревью: расход законченной задачи очередь не пересчитывает
        self.store.save_task(t)
        self.gh.add_pr(1, "a")
        self.transcript("uuid-p", [("p1", "10:06:00"), ("p2", "10:07:00"), ("p3", "10:30:00")])  # третий — правка плана
        self.transcript("uuid-p", [("s1", "10:06:30")], subagent="agent-1")
        self.transcript("uuid-w", [("w1", "11:10:00"), ("w2", "11:55:00"), ("w3", "12:20:00"), ("w4", "09:00:00")])
        aiflow.write_json(self.root / ".aiflow" / "a" / "reviewer.json", {"runs": [
            {"session": "s", "round": 1, "pr": 1, "kind": "plan", "at": self.DAY + "10:15:00+00:00", "steps": 30, "model": "m/d"},
            {"session": "s", "round": 1, "pr": 1, "at": self.DAY + "12:11:00+00:00", "steps": 50, "model": "m/d"}]})
        aiflow.Dispatcher(self.store, self.claude, self.gh).collect_usage([self.task("a")])
        steps = {s["step"]: s["cycles"] for s in aiflow.task_steps(self.task("a"))}
        self.assertEqual(steps[1], {"planner": 2, "reviewer": 30, "subagents": 1})  # «План»: планировщик и ревью плана
        self.assertEqual(steps[2], {"planner": 1})                                  # «Обсуждение»: правка плана
        self.assertEqual(steps[3], {"worker": 2})                                   # «Реализация»
        self.assertEqual(steps[5], {"worker": 1, "reviewer": 50})                   # «Ревью»: правки и ревьюер
        # цикл вне истории задачи (w4) ни к одному шагу не относится, но в общем счёте остаётся
        self.assertEqual(aiflow.task_cycles(self.task("a"))["worker"], 4)
        row = aiflow.build_state(self.store, self.claude.agents())["tasks"][0]
        self.assertEqual(next(s for s in row["steps"] if s["step"] == 3)["cycles"], {"worker": 2})

    def test_task_from_an_older_version_has_time_but_no_cycles(self):
        t = self.merged_task(usage={"u": {"role": "worker", "cycles": 100, "models": {}}})
        self.assertTrue(all(s["cycles"] == {} for s in aiflow.task_steps(t)))

    def test_panel_shows_the_step_numbers_on_hover_only(self):
        html = (Path(aiflow.__file__).resolve().parent / "ui.html").read_text(encoding="utf-8")
        self.assertIn("data-tip=\"${spent}\"", html)   # время и циклы шага — в подсказке ячейки шага
        self.assertIn('closest("[data-tip]")', html)    # своя подсказка: появляется сразу, без задержки title
        self.assertNotIn(">циклов: ${", html)        # отдельной строки «циклов: N» в строке задачи нет


class AppAddress(ProjectCase):
    """Адрес aiflow://… из системного уведомления: действие выполняет служба, панель открывается приложением."""

    def setUp(self):
        super().setUp()
        import aiflow_service as svc
        self.svc = svc
        self.opened: list[str] = []
        self.actions: list[tuple] = []
        self.toasts: list[tuple] = []
        self.answer = (True, "", {})
        for target, name, fake in (
                (svc, "ensure", lambda: {"port": 8765, "pid": 1}),
                (svc, "panel_token", lambda: "tok"),
                (svc, "open_window", lambda url: self.opened.append(url) or "приложение aiflow"),
                (svc, "panel_action", lambda base, action, tid, project, **extra: self.actions.append((base, action, tid, project, extra)) or self.answer),
                (aiflow, "_toast", lambda title, text, link=None, actions=None: self.toasts.append((text, link, actions)))):
            self.addCleanup(setattr, target, name, getattr(target, name))
            setattr(target, name, fake)

    def test_click_on_the_notification_opens_the_panel(self):
        self.assertEqual(self.svc.open_url("aiflow://panel"), 0)
        self.assertEqual(self.opened, ["http://127.0.0.1:8765/"])  # open_window сам выбирает установленное приложение
        self.assertEqual((self.actions, self.toasts), ([], []))

    def test_approve_is_done_by_the_service_and_the_result_is_said(self):
        self.answer = (True, "", {"ok": True, "undo": "c1"})
        self.assertEqual(self.svc.open_url("aiflow://approve?id=a&project=p1&k=tok"), 0)
        self.assertEqual(self.actions, [("http://127.0.0.1:8765/", "approve", "a", "p1", {"later": True})])
        text, link, buttons = self.toasts[0]
        self.assertEqual((text, link), ("a: план будет одобрен на ближайшем проходе очереди", "aiflow://panel"))
        self.assertEqual(buttons, [("Отменить", "aiflow://undo?id=a&project=p1&cid=c1&k=tok")])
        self.assertEqual(self.opened, [])  # окно для этого не открывается
        self.svc.open_url("aiflow://retry?id=a&project=p1&k=tok")
        self.assertEqual(self.actions[-1][1], "retry")
        self.assertEqual(self.toasts[-1][0], "a: повтор поставлен в очередь")

    def test_undo_button_takes_the_action_back(self):
        self.answer = (True, "", {"ok": True, "cmd": "approve"})
        self.assertEqual(self.svc.open_url("aiflow://undo?id=a&project=p1&cid=c1&k=tok"), 0)
        self.assertEqual(self.actions, [("http://127.0.0.1:8765/", "undo", "a", "p1", {"value": "c1"})])
        self.assertEqual(self.toasts[-1][0], "a: одобрение плана отменено")
        self.answer = (False, "очередь уже выполнила действие — отменять нечего", {})
        self.assertEqual(self.svc.open_url("aiflow://undo?id=a&project=p1&cid=c1&k=tok"), 1)
        self.assertIn("отменить не получилось — очередь уже выполнила", self.toasts[-1][0])
        self.assertEqual(self.svc.open_url("aiflow://undo?id=a&project=p1&cid=c1&k=bad"), 1)  # без токена — нет
        self.assertEqual(len(self.actions), 2)

    def test_address_without_the_panel_token_does_nothing(self):
        # адрес такого вида может открыть и чужая страница: токен знает только уведомление этой службы
        for url in ("aiflow://approve?id=a&project=p1", "aiflow://retry?id=a&project=p1&k=wrong"):
            self.assertEqual(self.svc.open_url(url), 1)
        self.assertEqual(self.actions, [])
        self.assertIn("устарела", self.toasts[0][0])

    def test_open_chat_needs_no_token_and_says_nothing(self):
        self.assertEqual(self.svc.open_url("aiflow://open?id=a&project=p1"), 0)
        self.assertEqual(self.actions, [("http://127.0.0.1:8765/", "open_session", "a", "p1", {})])
        self.assertEqual(self.toasts, [])

    def test_open_chat_without_a_session_opens_the_panel_that_waits_for_it(self):
        self.answer = (False, "у задачи ещё нет сессии", {})
        self.assertEqual(self.svc.open_url("aiflow://open?id=a&project=p1"), 0)
        self.assertEqual(self.opened, ["http://127.0.0.1:8765/#open=a&project=p1"])
        self.assertEqual(self.toasts, [])

    def test_failure_is_said_with_the_reason(self):
        self.answer = (False, "у задачи есть открытые вопросы планировщика", {})
        self.assertEqual(self.svc.open_url("aiflow://approve?id=a&project=p1&k=tok"), 1)
        self.assertEqual(self.toasts, [("a: не получилось — у задачи есть открытые вопросы планировщика", "aiflow://panel", None)])

    def test_other_addresses_are_ignored(self):
        for url in ("http://127.0.0.1:8765/#approve=a", "aiflow://delete?id=a&k=tok", "aiflow://approve?k=tok", "file:///c:/x"):
            self.assertEqual(self.svc.open_url(url), 2, url)
        self.assertEqual((self.actions, self.opened, self.toasts), ([], [], []))

    def test_system_starts_the_launcher_with_the_address(self):
        command = self.svc.protocol_command()
        self.assertIn(str(self.tmp / "home" / "launcher.py"), command)
        self.assertTrue(command.endswith(' url "%1"'))
        text = self.svc._write_launcher().read_text(encoding="utf-8")
        compile(text, "launcher.py", "exec")
        self.assertIn('sys.argv[1] == "url"', text)
        self.assertIn('["url", sys.argv[2]]', text)
        self.assertEqual(aiflow.main(["url", "aiflow://panel"]), 0)  # команда, которую запускает launcher
        self.assertEqual(self.opened, ["http://127.0.0.1:8765/"])

    def test_registry_of_this_machine_is_not_touched_by_another_home(self):
        # домашняя папка тестов — не та, что записана в реестре: «наш ли адрес» — нет, и убирать нечего
        self.assertFalse(self.svc.protocol_registered())
        self.assertFalse(self.svc.register_protocol(False))


class PanelActionRequest(ProjectCase):
    def test_action_reaches_the_panel_like_a_click_in_it(self):
        import threading
        import aiflow_service as svc
        import aiflow_ui
        self.add("a", state="needs_human", human_reason="упал тест")
        srv, _ = aiflow_ui.start_server(lambda: [self.store], 0, threading.Event(), service=True)
        self.addCleanup(srv.server_close)
        self.addCleanup(srv.shutdown)
        base = f"http://127.0.0.1:{srv.server_address[1]}/"
        key = svc.project_key(self.root)
        # кнопка уведомления: повтор в очереди, до её прохода его можно отменить
        ok, error, data = svc.panel_action(base, "retry", "a", key)
        self.assertEqual((ok, error), (True, ""))
        self.assertEqual(svc.panel_action(base, "undo", "a", key, value=data["undo"]), (True, "", {"ok": True, "cmd": "retry"}))
        self.tick()
        self.assertEqual(self.state("a"), "needs_human")
        ok, error, data = svc.panel_action(base, "retry", "a", key)
        self.tick()
        self.assertNotEqual(self.state("a"), "needs_human")
        ok, error, _ = svc.panel_action(base, "undo", "a", key, value=data["undo"])  # очередь уже прошла
        self.assertEqual((ok, error), (False, "очередь уже выполнила действие — отменять нечего"))
        ok, error, _ = svc.panel_action(base, "retry", "a", "no-such-project")
        self.assertEqual((ok, error), (False, "не указан проект"))


class UsageLimitInTheJournal(ProjectCase):
    """5-часовой лимит. Так пишет Claude Code (из журнала настоящей сессии): «You've hit your session limit · resets
    1:50pm (America/New_York)», запись с isApiErrorMessage, error rate_limit, apiErrorStatus 429. Шаблон aiflow этих
    слов не узнавал: остановленная сессия получала напоминание об отчёте, потом уходила к человеку, и после сброса
    лимита её никто не продолжал."""

    def journal(self, session_id: str, lines: list[dict]) -> None:
        d = self.tmp / "claude" / "projects" / "p"
        d.mkdir(parents=True, exist_ok=True)
        (d / f"{session_id}.jsonl").write_text("".join(json.dumps(x) + "\n" for x in lines), encoding="utf-8")

    def limit_line(self, at: str, text: str = "You've hit your session limit · resets 1:50pm (America/New_York)") -> dict:
        return {"type": "assistant", "timestamp": at, "isApiErrorMessage": True, "error": "rate_limit",
                "apiErrorStatus": 429, "message": {"model": "<synthetic>", "role": "assistant",
                                                   "content": [{"type": "text", "text": text}]}}

    def start(self, tid: str = "a") -> str:
        self.add(tid)
        self.tick()
        return self.sid(tid, "planner")

    def stop_on_limit(self, sid: str, reset_in_minutes: float = 120, state: str = "done", said_minutes_ago: float = 1) -> None:
        at = aiflow.now() - dt.timedelta(minutes=said_minutes_ago)
        reset = (at + dt.timedelta(minutes=reset_in_minutes)).astimezone()
        hour = reset.strftime("%I").lstrip("0") + ":" + reset.strftime("%M") + reset.strftime("%p").lower()
        self.journal(self.claude.sessions[sid]["sessionId"], [
            {"type": "user", "timestamp": aiflow.iso(at - dt.timedelta(minutes=5)), "message": {"role": "user", "content": "go"}},
            self.limit_line(aiflow.iso(at), f"You've hit your session limit · resets {hour}")])
        self.claude.finish_turn(sid, state, minutes_ago=5)

    def test_reset_time_is_read_from_the_message(self):
        said = dt.datetime(2026, 6, 9, 17, 5, tzinfo=dt.timezone.utc)  # 13:05 в Нью-Йорке (летом UTC-4)
        got = aiflow.reset_time("You've hit your session limit · resets 1:50pm (America/New_York)", said)
        try:
            import zoneinfo
            zoneinfo.ZoneInfo("America/New_York")
            self.assertEqual(got, dt.datetime(2026, 6, 9, 17, 50, tzinfo=dt.timezone.utc))
        except Exception:
            self.assertIsNotNone(got)  # без базы поясов — местное время этой машины
        late = aiflow.reset_time("resets 9:50pm (Europe/Kiev)", dt.datetime(2026, 5, 18, 20, 0, tzinfo=dt.timezone.utc))
        self.assertIsNotNone(late)
        self.assertGreater(late, dt.datetime(2026, 5, 18, 20, 0, tzinfo=dt.timezone.utc))  # время без даты — ближайшее после
        self.assertIsNotNone(aiflow.reset_time("Weekly limit reached · resets Dec 3, 9am", said))
        self.assertIsNone(aiflow.reset_time("лимит раундов исчерпан", said))

    def test_journal_tells_the_limit_and_a_later_message_cancels_it(self):
        sid = self.start()
        uuid = self.claude.sessions[sid]["sessionId"]
        self.journal(uuid, [self.limit_line(aiflow.iso())])
        hit = aiflow.limit_error(uuid)
        self.assertIn("session limit", hit["text"])
        self.assertIsNotNone(hit["reset"])
        self.journal(uuid, [self.limit_line(aiflow.iso()), {"type": "user", "timestamp": aiflow.iso(),
                                                            "message": {"role": "user", "content": "continue"}}])
        self.assertIsNone(aiflow.limit_error(uuid))  # сессию уже разбудили
        self.journal(uuid, [{"type": "assistant", "timestamp": aiflow.iso(), "message": {"content": "rate limit"}}])
        self.assertIsNone(aiflow.limit_error(uuid))  # слова «rate limit» в ответе модели — не ошибка лимита
        self.assertTrue(aiflow.LIMIT_RE.search("You've hit your session limit · resets 1:50pm"))

    def test_queue_waits_until_the_reset_and_then_every_stopped_session_continues(self):
        a, b = self.start("a"), self.start("b")
        self.stop_on_limit(a, state="done")      # закончила ход ошибкой
        self.stop_on_limit(b, state="failed")    # или упала
        events = self.tick()
        q = self.store.queue()
        self.assertIn("rate_limit", q["pauses"])
        until = aiflow.parse_iso(q["pauses"]["rate_limit"]["until"])
        self.assertGreater(until, aiflow.now() + dt.timedelta(minutes=110))  # до сброса, а не на 30 минут
        self.assertIn("очередь на паузе до", " ".join(e["text"] for e in events))
        self.assertNotIn("nudged", self.kinds(events))          # не «ход без отчёта»
        self.assertNotIn("needs_human", self.kinds(events))
        self.assertEqual(self.claude.resumed, [])
        for tid in ("a", "b"):
            self.assertEqual(self.task(tid)["state"], "planning")
            self.assertIn("limit_stopped", self.task(tid))
        row = aiflow.build_state(self.store, self.claude.agents())["tasks"][0]
        self.assertIn("остановилась на лимите использования — продолжит сама в", row["activity"])
        self.assertIsNone(row["needs"])
        self.tick()  # пока пауза — ничего не будится
        self.assertEqual(self.claude.resumed, [])
        q["pauses"]["rate_limit"]["until"] = ago(1)  # время сброса прошло
        self.store.save_queue(q)
        events = self.tick()
        self.assertNotIn("rate_limit", self.store.queue()["pauses"])
        self.assertEqual(len(self.claude.resumed), 2)
        self.assertTrue(all("лимит использования восстановился" in r["prompt"] for r in self.claude.resumed))
        for tid in ("a", "b"):
            self.assertNotIn("limit_stopped", self.task(tid))
        self.assertIn("unpaused", self.kinds(events))

    def test_manual_resume_also_wakes_the_stopped_sessions(self):
        a = self.start()
        self.stop_on_limit(a)
        self.tick()
        self.store.command({"cmd": "resume"})
        self.tick()
        self.assertEqual(len(self.claude.resumed), 1)

    def test_blocked_session_on_the_limit_is_not_a_question(self):
        a = self.start()
        self.stop_on_limit(a, state="blocked")
        events = self.tick()
        self.assertNotIn("needs_input", self.kinds(events))
        self.assertIn("rate_limit", self.store.queue()["pauses"])

    def test_lost_connection_to_the_api_is_retried_not_asked(self):
        # так было: пропал интернет, ход кончился «API Error: No response from API», и задача встала с
        # «планировщик ждёт вас»
        a = self.start()

        def stop(minutes_ago: float) -> None:
            at = aiflow.iso(aiflow.now() - dt.timedelta(minutes=minutes_ago))
            self.journal(self.claude.sessions[a]["sessionId"], [
                {"type": "user", "timestamp": at, "message": {"role": "user", "content": "go"}},
                {"type": "assistant", "timestamp": at, "isApiErrorMessage": True, "error": "server_error",
                 "message": {"model": "<synthetic>", "role": "assistant", "content": [{"type": "text", "text":
                             "API Error: No response from API (waited 3m, then 10m on the retry)."}]}}])
            self.claude.finish_turn(a, "blocked", minutes_ago=minutes_ago)

        stop(minutes_ago=0.5)
        events = self.tick()
        self.assertNotIn("needs_input", self.kinds(events))
        self.assertEqual(self.claude.resumed, [])  # связь могла ещё не вернуться: ждём пару минут
        stop(minutes_ago=aiflow_dispatcher.API_RETRY_WAIT + 1)
        self.tick()
        self.assertEqual(len(self.claude.resumed), 1)
        self.tick()  # та же ошибка в журнале: второй раз не будим
        self.assertEqual(len(self.claude.resumed), 1)
        self.assertNotEqual(self.state("a"), "needs_human")

    def test_limit_that_already_reset_resumes_at_once(self):
        a = self.start()
        self.stop_on_limit(a, reset_in_minutes=60, said_minutes_ago=120)  # служба была выключена: сброс уже прошёл
        self.claude.sessions[a]["updatedAt"] = ago(5)
        self.tick()
        self.tick()
        self.assertNotIn("rate_limit", self.store.queue()["pauses"])
        self.assertEqual(len(self.claude.resumed), 1)

    def test_later_reset_extends_the_pause(self):
        a, b = self.start("a"), self.start("b")
        self.stop_on_limit(a, reset_in_minutes=60)
        self.tick()
        first = aiflow.parse_iso(self.store.queue()["pauses"]["rate_limit"]["until"])
        self.stop_on_limit(b, reset_in_minutes=180)
        self.tick()
        self.assertGreater(aiflow.parse_iso(self.store.queue()["pauses"]["rate_limit"]["until"]),
                           first + dt.timedelta(minutes=100))


class FailedQueuePass(ProjectCase):
    """Проход очереди упал (gh молчал минуту): так было — уведомление пришло, а в панели ничего, кроме строки
    в самом низу списка событий; следующий проход уже проходил."""

    def test_failure_is_shown_on_the_project_until_a_pass_succeeds_and_notified_only_when_repeated(self):
        import aiflow_service as svc
        notes, fail = [], [True]

        def tick(store, wait=0):
            if fail[0]:
                raise aiflow.AiflowError("таймаут 60 с: gh run list")
            return []

        held, next_at, errors, warned = {}, {}, {}, set()
        self.addCleanup(lambda: [lk.release() for lk in held.values()])
        toasts = svc.Toasts()
        with mock.patch.object(aiflow, "run_tick_now", tick), \
                mock.patch.object(aiflow, "show_toasts", notes.append):
            def run():
                svc._tick_project(str(self.root), held, next_at, errors, warned, True, False, toasts)
                toasts.flush()
            run()
            err = aiflow.build_state(self.store)["tick_error"]
            self.assertIn("gh run list", err["text"])
            self.assertEqual((err["count"], notes), (1, []))  # разовый сбой: без уведомления
            run()
            self.assertEqual(aiflow.build_state(self.store)["tick_error"]["count"], 2)
            self.assertEqual(len(notes), 1)  # повторился — уведомляем, один раз
            run()
            self.assertEqual(len(notes), 1)
            self.assertEqual(len([e for e in self.store.events(40) if e["kind"] == "error"]), 1)  # в журнал — один раз
            fail[0] = False
            run()
            self.assertIsNone(aiflow.build_state(self.store)["tick_error"])


class WakeFromSleep(ProjectCase):
    """Так было: после сна компьютера проходы всех проектов разом догоняли пропущенное, сеть ещё не поднялась —
    и приходил десяток уведомлений подряд: события каждого проекта и «сбой прохода очереди» по каждому."""

    def test_after_sleep_toasts_wait_and_come_as_one_and_failed_passes_do_not_notify(self):
        import aiflow_service as svc
        now = [1000.0]
        shown, fail = [], [True]
        toasts = svc.Toasts(clock=lambda: now[0])

        def tick(store, wait=0):
            if fail[0]:
                raise aiflow.AiflowError("gh: сеть недоступна")
            return [{"kind": "done", "task": t, "text": f"{t}: выполнено"} for t in "ab"] \
                + [{"kind": "plan_ready", "task": t, "text": f"{t}: план"} for t in "cd"]

        held, next_at, errors, warned = {}, {}, {}, set()
        self.addCleanup(lambda: [lk.release() for lk in held.values()])
        with mock.patch.object(aiflow, "run_tick_now", tick), mock.patch.object(aiflow, "show_toasts", shown.append):
            def loop(dt):
                now[0] += dt
                toasts.loop()
                svc._tick_project(str(self.root), held, next_at, errors, warned, True, False, toasts)
                toasts.flush()
            loop(3600)  # проснулись: проход падает — сеть ещё не поднялась
            loop(5)
            loop(5)
            self.assertEqual(errors[svc.project_key(str(self.root))]["count"], 3)
            self.assertEqual(shown, [])  # сбой после сна не уведомляет
            fail[0] = False
            loop(5)  # сеть вернулась: события копятся, пока не кончится тишина
            self.assertEqual(shown, [])
            fail[0] = True
            loop(5)
            fail[0] = False
            loop(svc.WAKE_QUIET)
            self.assertEqual(len(shown), 1)  # всё накопленное — одним показом
            self.assertEqual(len(shown[0]), 8)
            loop(5)  # дальше — как обычно
            self.assertEqual(len(shown), 2)

    def test_a_failure_that_outlives_the_quiet_is_notified_once(self):
        import aiflow_service as svc
        now = [1000.0]
        shown = []
        toasts = svc.Toasts(clock=lambda: now[0])

        def tick(store, wait=0):
            raise aiflow.AiflowError("gh: сеть недоступна")

        held, next_at, errors, warned = {}, {}, {}, set()
        self.addCleanup(lambda: [lk.release() for lk in held.values()])
        with mock.patch.object(aiflow, "run_tick_now", tick), mock.patch.object(aiflow, "show_toasts", shown.append):
            for step in (3600, 5, svc.WAKE_QUIET, 5, 5):
                now[0] += step
                toasts.loop()
                svc._tick_project(str(self.root), held, next_at, errors, warned, True, False, toasts)
                toasts.flush()
        self.assertEqual(len(shown), 1)
        self.assertEqual(shown[0][0]["loud"], False)


class UserMessageGoesWhole(ProjectCase):
    """Так было: координатор поставил задачу с конкретной формулировкой, отбросив большую часть сообщения
    пользователя, и планировщик видел только эту формулировку."""

    MESSAGE = ("Сделай экспорт в CSV. Ещё: даты пиши по ISO, а разделитель — точка с запятой, "
               "потому что Excel у бухгалтерии русский.")

    def hook(self, sid: str, prompt: str) -> None:
        import prompt_hook
        data = {"session_id": sid, "prompt": prompt, "cwd": str(self.root), "hook_event_name": "UserPromptSubmit"}
        with mock.patch.object(sys, "stdin", io.StringIO(json.dumps(data, ensure_ascii=False))):
            prompt_hook.main()

    def enqueue(self, items, sid="coord", separate=False) -> None:
        path = self.tmp / "tasks.json"
        path.write_text(json.dumps(items, ensure_ascii=False), encoding="utf-8")
        with mock.patch.dict(os.environ, {"CLAUDE_CODE_SESSION_ID": sid}), contextlib.redirect_stdout(io.StringIO()):
            aiflow.cmd_enqueue(argparse.Namespace(file=str(path), separate=separate, project=None, then=None), self.root)

    def setUp(self):
        super().setUp()
        aiflow.write_json(self.store.runs / "orchestrator_chat.json", {"session_id": "coord"})

    def test_the_users_message_is_attached_when_the_coordinator_retold_it(self):
        self.hook("coord", self.MESSAGE)
        self.enqueue([{"id": "csv", "text": "Экспорт в CSV"}])
        t = self.store.task("csv")
        self.assertEqual(t["user_message"], self.MESSAGE)
        self.assertFalse((self.store.runs / "user_prompts" / "coord.json").exists())  # к следующей задаче не идёт
        self.assertIn("user_message", aiflow.planner_prompt(self.store, t, self.store.config()))
        import review
        self.assertIn(self.MESSAGE, review.plan_brief(3, {"title": "x"}, "master", t, []))
        self.enqueue([{"id": "next", "text": "другое"}])
        self.assertNotIn("user_message", self.store.task("next"))

    def test_a_reply_to_the_coordinators_question_goes_too(self):
        self.hook("coord", self.MESSAGE)
        self.hook("coord", "Для всех отчётов")
        self.enqueue([{"id": "csv", "text": self.MESSAGE}])
        self.assertEqual(self.store.task("csv")["user_message"], self.MESSAGE + "\n\nДля всех отчётов")

    def test_nothing_is_attached_when_the_text_already_has_the_message(self):
        self.hook("coord", self.MESSAGE)
        self.enqueue([{"id": "csv", "text": self.MESSAGE + "\n\nУточнение: все отчёты."}])
        self.assertNotIn("user_message", self.store.task("csv"))
        self.assertNotIn("user_message", aiflow.planner_prompt(self.store, self.store.task("csv"), self.store.config()))

    def test_a_split_message_gives_each_task_only_its_part(self):
        self.hook("coord", self.MESSAGE)
        self.enqueue([{"id": "a", "text": "экспорт"}, {"id": "b", "text": "даты"}], separate=True)
        self.assertNotIn("user_message", self.store.task("a"))
        self.assertNotIn("user_message", self.store.task("b"))

    def test_only_the_coordinator_chat_and_intake_are_recorded(self):
        self.hook("other", "просто вопрос в обычной сессии")
        self.assertFalse((self.store.runs / "user_prompts" / "other.json").exists())
        self.hook("other", "/aiflow:intake " + self.MESSAGE)
        self.enqueue([{"id": "csv", "text": "Экспорт в CSV"}], sid="other")
        self.assertEqual(self.store.task("csv")["user_message"], self.MESSAGE)

    def test_old_messages_are_not_attached(self):
        aiflow.write_json(self.store.runs / "user_prompts" / "coord.json",
                          {"items": [{"at": "2020-01-01T00:00:00+00:00", "text": self.MESSAGE}]})
        self.enqueue([{"id": "csv", "text": "Экспорт в CSV"}])
        self.assertNotIn("user_message", self.store.task("csv"))

    def test_hook_is_registered(self):
        hooks = json.loads((aiflow.PLUGIN_ROOT / "hooks" / "hooks.json").read_text(encoding="utf-8"))["hooks"]
        self.assertIn("aiflow-prompt", hooks["UserPromptSubmit"][0]["hooks"][0]["command"])


class ServiceRound(unittest.TestCase):
    """Проект, где человек только что что-то сделал (разрешил пути и т. п.), служба проходит сразу, а не после
    круга по остальным проектам: прежде повтор после «Разрешить пути» ждал два прохода."""

    def setUp(self):
        import aiflow_service
        self.svc = aiflow_service
        self.svc.take_urgent()  # чужие отметки других тестов
        self.roots = [str(Path(p).resolve()) for p in ("proj-a", "proj-b", "proj-c")]
        self.key = {r: self.svc.project_key(r) for r in self.roots}
        self.wake = threading.Event()

    def test_a_hurried_project_goes_next_and_only_once(self):
        a, b, c = self.roots
        seen = []

        def tick(root, forced):
            seen.append((root, forced))
            if root == a:  # пока служба проходит a, человек нажал кнопку в c
                self.svc.hurry(c, self.wake)

        self.svc.tick_round(self.roots, False, tick)
        self.assertEqual(seen, [(a, False), (c, True), (b, False)])
        self.assertTrue(self.wake.is_set())

    def test_a_project_already_passed_this_round_is_passed_again(self):
        a, b, c = self.roots
        seen = []

        def tick(root, forced):
            seen.append(root)
            if root == c:  # кнопка в a, когда a в этом круге уже пройден
                self.svc.hurry(a, self.wake)

        self.svc.tick_round(self.roots, False, tick)
        self.assertEqual(seen, [a, b, c, a])

    def test_a_project_not_in_the_service_is_ignored(self):
        self.svc.hurry(str(Path("elsewhere").resolve()), self.wake)
        seen = []
        self.svc.tick_round(self.roots, False, lambda r, f: seen.append(r))
        self.assertEqual(seen, self.roots)


class PanelHurry(ProjectCase):
    """Действие панели над задачей и действие tick с проектом (его шлёт aiflow в терминале) будят этот проект."""

    def setUp(self):
        super().setUp()
        import aiflow_service
        import aiflow_ui
        self.svc = aiflow_service
        self.svc.take_urgent()
        self.wake = threading.Event()
        with mock.patch.object(self.svc, "panel_token", return_value="tok"):
            self.srv, self.url = aiflow_ui.start_server(lambda: [self.store], 0, self.wake, service=True)
        self.addCleanup(self.srv.shutdown)
        self.addCleanup(self.srv.server_close)
        self.url = f"http://127.0.0.1:{self.srv.server_address[1]}/"

    def post(self, body):
        import urllib.request
        req = urllib.request.Request(self.url + "api/action", data=json.dumps(body).encode("utf-8"), method="POST",
                                     headers={"Content-Type": "application/json", "X-Aiflow-Token": "tok"})
        with urllib.request.urlopen(req, timeout=10) as r:
            return json.loads(r.read())

    def test_tick_with_a_project_hurries_it(self):
        key = self.svc.project_key(self.root)
        self.assertTrue(self.post({"action": "tick", "project": key})["ok"])
        self.assertEqual(self.svc.take_urgent(), [key])
        self.assertTrue(self.wake.is_set())

    def test_allowing_paths_hurries_the_project(self):
        self.add("a", state="needs_human", pr=1)
        key = self.svc.project_key(self.root)
        # без службы allow_paths сразу проходит очередь: настоящий проход звал бы claude и gh, которых нет в CI
        with mock.patch.object(aiflow, "run_tick_now", return_value=[]) as tick:
            self.assertTrue(self.post({"action": "allow_paths", "project": key, "id": "a", "value": "docs/x.md"})["ok"])
        tick.assert_called_once()
        self.assertEqual(self.svc.take_urgent(), [key])


class AfterMerge(ProjectCase):
    """Команды after_merge идут после мержа задачи: в фоне, по одной задаче за раз в проекте."""

    config = {"after_merge": ["deploy"]}

    def merge(self, tid: str, pr: int) -> None:
        self.to_ready(tid, pr, files=[f"{tid}.py"])
        self.tick()
        self.gh.prs[pr]["state"] = "MERGED"
        self.tick()
        self.assertEqual(self.state(tid), "merged")

    def test_merge_creates_waiting_script_rows(self):
        self.merge("a", 1)
        scripts = self.task("a")["after_merge"]["scripts"]
        self.assertEqual([(s["cmd"], s["status"], s["code"], s["at"], s["started"]) for s in scripts],
                         [("deploy", "wait", None, None, None)])

    def test_runs_once_after_the_merge(self):
        self.merge("a", 1)
        self.tick()
        self.tick()
        self.assertEqual(self.after_merges, ["a"])

    def test_one_task_at_a_time(self):
        self.merge("a", 1)
        self.merge("b", 2)
        self.tick()
        self.assertEqual(self.after_merges, ["a"])
        aiflow.write_json(self.root / ".aiflow" / "a" / "after_merge.json", {"status": "done", "at": aiflow.iso()})
        self.tick()
        self.tick()
        self.assertEqual(self.after_merges, ["a", "b"])
        self.assertEqual(self.task("a")["after_merge"]["status"], "done")

    def test_failure_is_told_once(self):
        self.merge("a", 1)
        self.tick()  # запуск
        aiflow.write_json(self.root / ".aiflow" / "a" / "after_merge.json",
                          {"status": "failed", "at": aiflow.iso(), "command": "deploy", "code": 2,
                           "scripts": [{"cmd": "deploy", "status": "fail", "code": 2, "at": aiflow.iso()}]})
        events = self.tick()
        failed = [e for e in events if e["kind"] == "after_merge_failed"]
        self.assertIn("«deploy»", " ".join(e["text"] for e in failed))
        self.assertIn(".aiflow/a/after_merge/0.log", " ".join(e["text"] for e in failed))
        self.assertNotIn("after_merge_failed", self.kinds(self.tick()))
        self.assertEqual(self.after_merges, ["a"])
        # уведомление со звуком и без метки задачи: действие с задачей в панели его не убирает
        toast = aiflow.toast_items({}, failed)
        self.assertEqual([(x["loud"], x["tag"]) for x in toast], [(True, None)])

    def test_progress_file_updates_scripts_and_does_not_finish(self):
        self.merge("a", 1)
        self.tick()  # запуск
        scripts = [{"cmd": "deploy", "status": "run", "code": None, "at": aiflow.iso()}]
        aiflow.write_json(self.root / ".aiflow" / "a" / "after_merge.json", {"at": aiflow.iso(), "scripts": scripts})
        self.tick()
        am = self.task("a")["after_merge"]
        self.assertEqual(am["scripts"], scripts)
        self.assertNotIn("status", am)

    def test_failed_rerun_is_told_again(self):
        self.merge("a", 1)
        self.patch("a", after_merge={"wanted": "2020-01-01T00:00:00+00:00"})  # ключ запуска — время запроса, в секундах
        self.tick()
        failed = {"status": "failed", "at": aiflow.iso(), "command": "deploy", "code": 2}
        aiflow.write_json(self.root / ".aiflow" / "a" / "after_merge.json", failed)
        self.assertIn("after_merge_failed", self.kinds(self.tick()))
        t = self.task("a")
        why, am = aiflow_core.after_merge_rerun(t, ["deploy"], 0)
        self.assertEqual(why, "")
        t["after_merge"] = am
        self.store.save_task(t)
        self.tick()  # запуск повтора
        self.assertEqual(self.after_merges, ["a", "a"])
        aiflow.write_json(self.root / ".aiflow" / "a" / "after_merge.json", dict(failed, at=aiflow.iso()))
        self.assertIn("after_merge_failed", self.kinds(self.tick()))

    def test_lost_commands_are_told(self):
        self.merge("a", 1)
        self.tick()  # запуск
        with mock.patch.object(aiflow_dispatcher, "owner_alive", return_value=False), \
                mock.patch.object(aiflow_dispatcher, "age_minutes", return_value=5):
            events = self.tick()  # процесс исчез, итога нет
        self.assertEqual(self.task("a")["after_merge"]["status"], "lost")
        self.assertIn("after_merge_failed", self.kinds(events))

    def test_no_commands_nothing_runs(self):
        aiflow.write_json(self.root / ".aiflow" / "config.json", {"plan_check": "off"})
        self.merge("a", 1)
        self.tick()
        self.assertEqual(self.after_merges, [])
        self.assertNotIn("after_merge", self.task("a"))


class AfterMergeCommand(unittest.TestCase):
    def test_runs_in_the_project_with_the_task_in_env(self):
        import tempfile
        with tempfile.TemporaryDirectory() as d:
            root = Path(d)
            out = root / "out.txt"
            cmd = f'{shell_python()} -c "import os; open(r\'{out}\', \'w\').write(os.environ[\'AIFLOW_TASK\'] + os.getcwd())"'
            aiflow.write_json(root / ".aiflow" / "config.json", {"after_merge": [cmd]})
            args = type("A", (), {"id": "t1"})()
            self.assertEqual(aiflow.cmd_after_merge(args, root), 0)
            self.assertTrue(out.read_text().startswith("t1"))
            self.assertEqual(aiflow.read_json(root / ".aiflow" / "t1" / "after_merge.json", {})["status"], "done")
            aiflow.write_json(root / ".aiflow" / "config.json", {"after_merge": ["exit 3"]})
            self.assertEqual(aiflow.cmd_after_merge(args, root), 1)
            res = aiflow.read_json(root / ".aiflow" / "t1" / "after_merge.json", {})
            self.assertEqual((res["status"], res["command"], res["code"]), ("failed", "exit 3", 3))

    def test_result_per_script_and_from(self):
        import tempfile
        with tempfile.TemporaryDirectory() as d:
            root = Path(d)
            ok, bad = f'{shell_python()} -c "pass"', f'{shell_python()} -c "raise SystemExit(4)"'
            aiflow.write_json(root / ".aiflow" / "config.json", {"after_merge": [ok, bad, ok]})
            res_file = root / ".aiflow" / "t1" / "after_merge.json"
            args = type("A", (), {"id": "t1", "from_index": 0})()
            self.assertEqual(aiflow.cmd_after_merge(args, root), 1)
            scripts = aiflow.read_json(res_file, {})["scripts"]
            self.assertEqual([(s["status"], s["code"]) for s in scripts], [("ok", 0), ("fail", 4), ("skip", None)])
            # повтор с 1-го скрипта: 0-й не идёт и сохраняет итог
            fixed = f'{shell_python()} -c "pass"'
            aiflow.write_json(root / ".aiflow" / "config.json", {"after_merge": [ok, fixed, ok]})
            scripts[1]["cmd"] = fixed
            aiflow.write_json(root / ".aiflow" / "t1" / "task.json",
                              {"id": "t1", "state": "merged", "after_merge": {"scripts": scripts}})
            args.from_index = 1
            self.assertEqual(aiflow.cmd_after_merge(args, root), 0)
            res = aiflow.read_json(res_file, {})
            self.assertEqual(res["status"], "done")
            self.assertEqual([s["status"] for s in res["scripts"]], ["ok", "ok", "ok"])
            self.assertEqual(res["scripts"][0]["at"], scripts[0]["at"])  # скрипт до N не запускался

    def test_output_goes_to_a_file_per_command_and_a_rerun_rewrites_only_its_own(self):
        import tempfile
        with tempfile.TemporaryDirectory() as d:
            root = Path(d)
            py = shell_python()
            cmds = [f'{py} -c "print(\'first\')"', f'{py} -c "import sys; print(\'second\'); sys.stderr.write(\'err\')"']
            aiflow.write_json(root / ".aiflow" / "config.json", {"after_merge": cmds})
            args = type("A", (), {"id": "t1", "from_index": 0})()
            self.assertEqual(aiflow.cmd_after_merge(args, root), 0)
            logs = root / ".aiflow" / "t1" / "after_merge"
            self.assertIn("first", (logs / "0.log").read_text(encoding="utf-8", errors="replace"))
            second = (logs / "1.log").read_text(encoding="utf-8", errors="replace")
            self.assertTrue("second" in second and "err" in second)
            res = aiflow.read_json(root / ".aiflow" / "t1" / "after_merge.json", {})
            self.assertTrue(all(s["started"] for s in res["scripts"]))
            (logs / "0.log").write_text("kept", encoding="utf-8")
            aiflow.write_json(root / ".aiflow" / "t1" / "task.json",
                              {"id": "t1", "state": "merged", "after_merge": {"scripts": res["scripts"]}})
            args.from_index = 1
            self.assertEqual(aiflow.cmd_after_merge(args, root), 0)
            self.assertEqual((logs / "0.log").read_text(encoding="utf-8"), "kept")
            self.assertIn("second", (logs / "1.log").read_text(encoding="utf-8", errors="replace"))

    def test_from_skips_later_scripts_that_are_already_ok(self):
        import tempfile
        with tempfile.TemporaryDirectory() as d:
            root = Path(d)
            ok, bad = f'{shell_python()} -c "pass"', f'{shell_python()} -c "raise SystemExit(4)"'
            # третий скрипт упал бы, если бы его запустили: он уже ok и повторно не идёт
            aiflow.write_json(root / ".aiflow" / "config.json", {"after_merge": [ok, ok, bad]})
            prior = [{"cmd": ok, "status": "ok", "code": 0, "at": "A0"}, {"cmd": ok, "status": "fail", "code": 1, "at": "A1"},
                     {"cmd": bad, "status": "ok", "code": 0, "at": "A2"}]
            aiflow.write_json(root / ".aiflow" / "t1" / "task.json",
                              {"id": "t1", "state": "merged", "after_merge": {"scripts": prior}})
            args = type("A", (), {"id": "t1", "from_index": 1})()
            self.assertEqual(aiflow.cmd_after_merge(args, root), 0)
            res = aiflow.read_json(root / ".aiflow" / "t1" / "after_merge.json", {})
            self.assertEqual(res["status"], "done")
            self.assertEqual([(s["status"], s["at"] == p["at"]) for s, p in zip(res["scripts"], prior, strict=True)],
                             [("ok", True), ("ok", False), ("ok", True)])  # ran only the script 1
            # то же правило в повторе из панели
            why, am = aiflow_core.after_merge_rerun({"state": "merged", "after_merge": {"status": "failed", "scripts": prior}},
                                                    [ok, ok, bad], 1)
            self.assertEqual((why, [s["status"] for s in am["scripts"]]), ("", ["ok", "wait", "ok"]))


class StepScriptsView(unittest.TestCase):
    CFG = {"after_merge": ["a", "b"]}

    SCRIPTS = [{"cmd": "a", "status": "wait", "code": None, "at": None}, {"cmd": "b", "status": "wait", "code": None, "at": None}]

    def test_merged_with_pending_scripts_stays_on_merge(self):
        import aiflow_view
        t = {"id": "x", "state": "merged", "after_merge": {"wanted": aiflow.iso(), "status": "failed", "scripts": self.SCRIPTS}}
        merge, final = aiflow.STAGES.index("merged"), aiflow.STAGES.index("done")
        self.assertTrue(aiflow_view.scripts_pending(t, self.CFG))
        self.assertEqual(aiflow.board_position(t, True, True)[0], merge)
        self.assertEqual(aiflow.board_position(t, True)[0], final)
        for am, cfg in (({"status": "done", "scripts": self.SCRIPTS}, self.CFG), ({"status": "failed", "scripts": self.SCRIPTS}, {}),
                        (None, self.CFG)):
            self.assertFalse(aiflow_view.scripts_pending(dict(t, after_merge=am), cfg))

    def test_task_without_scripts_is_not_tracked(self):
        import aiflow_view
        t = {"id": "x", "state": "merged", "after_merge": {"wanted": aiflow.iso(), "status": "failed"}}
        self.assertFalse(aiflow_view.scripts_pending(t, self.CFG))
        self.assertEqual(aiflow_view.step_scripts(t, self.CFG), [])
        self.assertEqual(aiflow.board_position(t, True, aiflow_view.scripts_pending(t, self.CFG))[0], aiflow.STAGES.index("done"))

    def test_step_scripts_per_script_and_legacy(self):
        import tempfile
        import aiflow_view
        done = {"cmd": "a", "status": "ok", "code": 0, "at": "x", "started": "w"}
        am = {"status": "failed", "scripts": [done, {"cmd": "b", "status": "fail", "code": 2, "at": "y"}]}
        with tempfile.TemporaryDirectory() as d:
            runs = Path(d)
            (runs / "x" / "after_merge").mkdir(parents=True)
            (runs / "x" / "after_merge" / "0.log").write_text("out", encoding="utf-8")
            (runs / "x" / "after_merge" / "1.log").write_text("old", encoding="utf-8")
            t = {"id": "x", "state": "merged", "after_merge": am}
            [h] = aiflow_view.step_scripts(t, self.CFG, runs)
            self.assertEqual((h["hook"], h["status"], h["busy"]), ("after_merge", "fail", False))
            self.assertNotIn("legacy", h)
            self.assertEqual([s["status"] for s in h["scripts"]], ["ok", "fail"])
            self.assertEqual([(s["started"], s["log"]) for s in h["scripts"]], [("w", True), (None, True)])
            # команда на месте изменилась: результат и вывод старой команды не показываются
            [h] = aiflow_view.step_scripts(t, {"after_merge": ["a", "c"]}, runs)
            self.assertEqual([(s["status"], s["log"]) for s in h["scripts"]], [("ok", True), ("wait", False)])
            [h] = aiflow_view.step_scripts({"id": "x", "state": "merged", "after_merge": {"wanted": "x", "at": "y", "scripts": []}},
                                           self.CFG, runs)
            self.assertEqual((h["status"], h["busy"]), ("run", True))
            self.assertEqual([s["log"] for s in h["scripts"]], [False, False])
        self.assertEqual(aiflow_view.step_scripts({"id": "x", "state": "merged", "after_merge": {"status": "failed"}}, self.CFG), [])


def shell_python() -> str:
    """Python этого прогона в тексте команды пользователя. В Windows команды идут в PowerShell: программу по пути
    в кавычках там вызывают через &."""
    return ("& " if os.name == "nt" else "") + '"' + sys.executable + '"'


class RunCommands(unittest.TestCase):
    """Команды worktree_setup и after_merge: в Windows — в PowerShell, с настоящим кодом выхода."""

    def run_quiet(self, cmds, env=None) -> tuple[dict, str]:
        import tempfile
        out = io.StringIO()
        with tempfile.TemporaryDirectory() as d, contextlib.redirect_stdout(out):
            res = aiflow.run_commands(cmds, d, env)
        return res, out.getvalue()

    def test_exit_code_of_the_program_and_the_command_text_in_the_log(self):
        cmd = f'{shell_python()} -c "raise SystemExit(3)"'
        res, log = self.run_quiet([cmd, f'{shell_python()} -c "pass"'])
        self.assertEqual(res, {"status": "failed", "command": cmd, "code": 3})
        self.assertIn(f"$ {cmd}\n", log)
        self.assertEqual(log.count(" $ "), 1)  # после сбоя следующая не идёт
        self.assertEqual(self.run_quiet([f'{shell_python()} -c "pass"'])[0], {})

    @unittest.skipUnless(os.name == "nt", "Windows: команды идут в PowerShell")
    def test_powershell_on_windows(self):
        self.assertIn(Path(aiflow.powershell() or "").stem.lower(), ("pwsh", "powershell"))
        # сбой командлета без кода программы — 1, а не 0
        res, _ = self.run_quiet(["Get-Item -LiteralPath 'Z:\\no\\such\\aiflow-file' -ErrorAction Continue"])
        self.assertEqual(res.get("code"), 1)
        # успешная программа после упавшей в той же строке: итог — последней
        self.assertEqual(self.run_quiet([f'{shell_python()} -c "raise SystemExit(5)"; {shell_python()} -c "pass"'])[0], {})
        # упавшая программа и успешный командлет после неё: код программы, а не успех
        res, _ = self.run_quiet([f'{shell_python()} -c "raise SystemExit(5)"; Write-Output ok'])
        self.assertEqual(res.get("code"), 5)

    def run_in(self, d, cmd) -> tuple[dict, str]:
        """Команда в папке d; вывод процесса — из файла вывода команды."""
        out_file = Path(d) / "out" / "0.log"
        with contextlib.redirect_stdout(io.StringIO()):
            res = aiflow.run_commands([cmd], d, outputs=[out_file])
        return res, out_file.read_text(encoding="utf-8", errors="replace")

    @unittest.skipUnless(os.name == "nt", "Windows: команда cmd.exe запускается в cmd.exe")
    def test_cmd_command_that_powershell_cannot_parse_runs_in_cmd(self):
        import tempfile
        with tempfile.TemporaryDirectory() as d:
            (Path(d) / "y").mkdir()
            probe = subprocess.run(["cmd", "/c", "mklink", "/J", str(Path(d) / "probe"), str(Path(d) / "y")],
                                   capture_output=True)
            if probe.returncode != 0:
                self.skipTest("junction не создаётся")
            cmd = "if not exist x mklink /J x y"
            res, log = self.run_in(d, cmd)
            self.assertEqual(res, {}, log)
            self.assertTrue((Path(d) / "x").exists())
            self.assertIn("cmd.exe", log)
            self.assertEqual(self.run_in(d, cmd)[0], {})  # папка x уже есть — команда ничего не делает

    @unittest.skipUnless(os.name == "nt", "Windows: PowerShell и cmd.exe")
    def test_command_that_both_shells_reject_fails_with_the_error_in_the_log(self):
        import tempfile
        with tempfile.TemporaryDirectory() as d:
            res, log = self.run_in(d, "if (")
            self.assertEqual(res.get("status"), "failed")
            self.assertNotEqual(res.get("code"), 0)
            self.assertIn("cmd.exe", log)
            self.assertGreater(len(log.strip().splitlines()), 1)  # и пояснение, и текст ошибки cmd

    @unittest.skipUnless(os.name == "nt", "Windows: PowerShell")
    def test_no_ansi_codes_in_the_log(self):
        import tempfile
        with tempfile.TemporaryDirectory() as d:
            for cmd in ("Get-Item -LiteralPath 'Z:\\no\\such\\aiflow-file'", "if not exist x mklink /J x y"):
                self.assertNotIn("\x1b[", self.run_in(d, cmd)[1])

    @unittest.skipUnless(os.name == "nt", "Windows: cmd.exe не находил программы в длинном PATH")
    def test_python_is_found_with_a_long_repeated_path(self):
        # так было: PATH службы вырос до 14 тысяч символов из повторов, и `python` переставал находиться
        env = dict(os.environ)
        key = next(k for k in env if k.upper() == "PATH")
        env[key] = os.pathsep.join([str(Path(sys.executable).parent)] + [env[key]] * 15)
        self.assertEqual(self.run_quiet(['python -c "pass"'], env)[0], {})


class TaskFiles(ProjectCase):
    """Файлы, приложенные к задаче, удаляются через files_keep_days после её конца."""

    def test_files_are_dropped_after_the_keep_days(self):
        self.add("a", state="merged", state_at=ago(24 * 29 * 60))
        aiflow.save_task_files(self.store, "a", [("shot.png", b"png")])
        folder = self.root / ".aiflow" / "a" / "files"
        self.tick()
        self.assertTrue((folder / "shot.png").is_file())
        self.patch("a", state_at=ago(24 * 31 * 60))
        self.tick()
        self.assertFalse(folder.exists())
        self.assertTrue(self.task("a")["files_dropped"])

    def test_running_task_keeps_its_files_and_a_task_without_files_is_marked(self):
        self.add("a", state="planning")
        aiflow.save_task_files(self.store, "a", [("x.txt", b"x")])
        self.add("b", state="cancelled", state_at=ago(60))
        self.tick()
        self.assertTrue((self.root / ".aiflow" / "a" / "files" / "x.txt").is_file())
        self.assertTrue(self.task("b").get("files_dropped"))

    def test_attach_command_copies_the_files(self):
        self.add("a", state="planning")
        src = self.tmp / "report.txt"
        src.write_text("data", encoding="utf-8")
        out = io.StringIO()
        # проход после команды идёт с подставными claude и gh: на CI настоящего claude в PATH нет
        tick = lambda store, wait=60: aiflow.Dispatcher(store, self.claude, self.gh).tick()  # noqa: E731
        with mock.patch.object(aiflow, "run_tick_now", tick), contextlib.redirect_stdout(out):
            aiflow.cmd_attach(argparse.Namespace(id="a", files=[str(src)], note="read it"), self.root)
        self.assertEqual((self.root / ".aiflow" / "a" / "files" / "report.txt").read_text(encoding="utf-8"), "data")
        self.assertIn("report.txt", out.getvalue())
        with self.assertRaisesRegex(aiflow.AiflowError, "нет файла"):
            aiflow.cmd_attach(argparse.Namespace(id="a", files=[str(self.tmp / "nope")], note=None), self.root)

    def test_size_limit(self):
        self.add("a", state="planning")
        with mock.patch.object(aiflow, "FILE_MAX", 3):
            with self.assertRaisesRegex(aiflow.AiflowError, "big.bin"):
                aiflow.save_task_files(self.store, "a", [("big.bin", b"1234")])


class TaskCrash(ProjectCase):
    """Ошибка в коде aiflow на одной задаче не останавливает остальные задачи проекта. Так было: проход ловил
    только AiflowError, KeyError в обработке одной задачи обрывал его до расписания и сохранения очереди — и так
    каждый проход, пока задачу не снимут."""

    def crash_on(self, tid: str) -> None:
        real = aiflow.Dispatcher.advance

        def advance(d, t):
            if t["id"] == tid:
                t["title"] = "изменено наполовину"
                raise KeyError("pr")
            return real(d, t)

        p = mock.patch.object(aiflow.Dispatcher, "advance", advance)
        p.start()
        self.addCleanup(p.stop)

    def test_the_other_tasks_go_on_and_the_pass_reports_the_crash(self):
        self.add("a", title="как было")
        self.add("b")
        self.crash_on("a")
        for _ in range(2):
            with self.assertRaises(aiflow.TaskErrors) as cm:
                self.tick()
        self.assertIn("задача a: ошибка в коде aiflow (KeyError: 'pr')", str(cm.exception))
        self.assertIsInstance(cm.exception.events, list)
        self.assertEqual(self.state("b"), "planning")            # расписание до b дошло
        self.assertEqual(self.task("a")["title"], "как было")    # наполовину изменённая задача на диск не попала
        log = (self.store.runs / "a" / "log.jsonl").read_text(encoding="utf-8")
        self.assertEqual(log.count('"traceback"'), 1)            # трассировка — один раз на причину, не каждый проход
        self.assertIn("KeyError", log)

    def test_service_shows_the_crash_on_the_project_and_passes_the_events_on(self):
        import aiflow_service as svc
        self.add("a")
        self.add("b")
        self.crash_on("a")
        held, errors = {}, {}
        self.addCleanup(lambda: [lk.release() for lk in held.values()])
        with mock.patch.object(aiflow, "run_tick_now", lambda store, wait=0: self.tick()):
            for _ in range(2):
                self.assertTrue(svc._tick_project(str(self.root), held, {}, errors, set(), True, False, svc.Toasts()))
        shown = aiflow.read_json(self.store.runs / svc.TICK_ERROR)
        self.assertTrue(shown["text"].startswith("задача a: ошибка в коде aiflow"), shown)
        self.assertNotIn("сбой прохода", shown["text"])           # проход прошёл: упала одна задача
        self.assertEqual(shown["count"], 2)
        self.assertEqual(len([e for e in self.store.events() if e["kind"] == "error"]), 1)  # в ленте — один раз
        self.assertEqual(self.state("b"), "planning")
