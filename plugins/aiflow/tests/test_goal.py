"""Цель (kind: goal): её сессия кругами ставит задачи, очередь сама одобряет их планы, итог круга будит сессию цели."""
from __future__ import annotations

import argparse
import contextlib
import io
import json

from helpers import PLAN, ProjectCase, aiflow

QUESTIONS = PLAN + "\n## Open questions\n- Postgres или SQLite?\n## Acceptance criteria\n- [ ] работает\n"


class Goal(ProjectCase):
    def enqueue(self, items, **more) -> None:
        path = self.tmp / "tasks.json"
        path.write_text(json.dumps(items, ensure_ascii=False), encoding="utf-8")
        args = {"separate": False, "project": None, "then": None, "split_of": None, "goal": None, **more}
        with contextlib.redirect_stdout(io.StringIO()):
            aiflow.cmd_enqueue(argparse.Namespace(file=str(path), **args), self.root)

    def start_goal(self, **fields) -> str:
        self.add("g", kind="goal", title="Приложение заметок", **fields)
        self.tick()
        return self.sid("g", "planner")

    def queue_round(self, ids=("a", "b")) -> None:
        self.enqueue([{"id": i, "title": i, "text": f"сделать {i}"} for i in ids], goal="g")
        self.report("g", "planner", "round", summary="каркас", details="критерии: 1) собирается")
        self.claude.finish_turn(self.sid("g", "planner"))

    def plan(self, tid: str, pr: int, body: str = PLAN) -> None:
        """Планировщик задачи цели написал план и закончил ход."""
        self.gh.add_pr(pr, tid, body=body)
        self.report(tid, "planner", "plan_ready", pr, complexity="complex")
        self.claude.finish_turn(self.sid(tid, "planner"))

    def test_goal_session_starts_without_a_slot_and_gets_the_goal_brief(self):
        self.set_config(concurrency=1)
        self.add("busy")
        self.tick()  # обычная задача заняла единственный слот
        self.start_goal()
        self.assertEqual(self.state("g"), "goal_working")
        launched = self.claude.launched[-1]
        self.assertEqual((launched["agent"], launched["name"]), ("aiflow:planner", "planner: g"))
        self.assertEqual(launched["model"], "opus")
        for part in ("aiflow enqueue --goal g", "--status round", "--status done", "at most 10 rounds"):
            self.assertIn(part, launched["prompt"])

    def test_round_is_queued_and_the_goal_waits_for_it(self):
        self.start_goal()
        self.queue_round()
        events = self.tick()
        self.assertEqual(self.state("g"), "goal_waiting")
        self.assertEqual([(self.task(i)["goal"], self.task(i)["goal_round"]) for i in "ab"], [("g", 1), ("g", 1)])
        self.assertIn("goal_round", self.kinds(events))
        self.assertEqual(self.task("g")["goal_log"][0]["tasks"], ["a", "b"])
        self.assertIn("критерии", (self.store.runs / "g" / "goal-notes.md").read_text(encoding="utf-8"))
        # задачи цели — обычные задачи: их планировщики уже работают
        self.assertEqual({self.state("a"), self.state("b")}, {"planning"})
        self.assertIn("step of the goal g", self.claude.launched[-1]["prompt"])

    def test_plan_of_a_goal_task_is_approved_by_the_queue_and_wakes_nobody(self):
        self.start_goal()
        self.queue_round(("a",))
        self.tick()
        self.plan("a", 11)
        events = self.tick()  # план готов
        events += self.tick()  # и одобрен очередью
        self.assertIn(self.state("a"), ("approved", "in_progress"))
        self.assertIn("plan-approved", self.gh.labels(11))
        kinds = self.kinds(events)
        self.assertNotIn("plan_ready", kinds)  # ночью звать некого: событие есть, системного уведомления нет
        self.assertIn("goal_plan", kinds)
        self.assertEqual(aiflow.toast_items({}, events), [])

    def test_open_questions_are_decided_by_the_planner_itself(self):
        self.start_goal()
        self.queue_round(("a",))
        self.tick()
        self.plan("a", 12, body=QUESTIONS)
        self.tick()
        self.tick()
        self.assertEqual(self.state("a"), "plan_review")
        woke = self.claude.resumed[-1]["prompt"]
        self.assertIn("Nobody will answer the Open questions", woke)
        self.assertIn("Postgres или SQLite?", woke)
        # планировщик решил сам и убрал вопросы из плана
        self.gh.prs[12]["body"] = PLAN
        self.report("a", "planner", "plan_ready", 12, complexity="complex")
        self.claude.finish_turn(self.sid("a", "planner"))
        self.tick()
        self.tick()
        self.assertIn(self.state("a"), ("approved", "in_progress"))

    def test_plan_revised_during_the_plan_check_is_still_approved_by_the_queue(self):
        """Так было: планировщика разбудили с дополнением во время ревью плана, его «план готов» забрала стадия ревью,
        флаг «дорабатывает план» остался, и план задачи цели ждал человека."""
        self.set_config(plan_check="advisory")
        self.start_goal()
        self.queue_round(("a",))
        self.tick()
        self.plan("a", 14)
        self.tick()
        self.tick()
        aiflow.write_json(self.store.plan_review_path("a"), {
            "at": aiflow.iso(), "pr": 14, "status": "findings",
            "findings": [{"severity": "blocking", "section": "Files", "text": "нет такого файла"}]})
        self.tick()  # планировщик отвечает на замечания
        t = self.task("a")
        t["revising"] = True  # его же разбудили с дополнением
        self.store.save_task(t)
        self.report("a", "planner", "plan_ready", 14, complexity="complex")
        self.claude.finish_turn(self.sid("a", "planner"))
        self.tick()
        self.tick()
        self.assertIn(self.state("a"), ("approved", "in_progress"))

    def test_questions_left_twice_go_to_a_human(self):
        self.start_goal()
        self.queue_round(("a",))
        self.tick()
        self.plan("a", 13, body=QUESTIONS)
        for _ in range(3):
            self.tick()
            self.tick()
            self.report("a", "planner", "plan_ready", 13, complexity="complex")
            self.claude.finish_turn(self.sid("a", "planner"))
        self.tick()
        self.tick()
        self.assertEqual(self.state("a"), "needs_human")

    def test_finished_round_wakes_the_goal_session_with_its_result(self):
        sid = self.start_goal()
        self.queue_round()
        self.tick()
        self.patch("a", state="merged", pr=21)
        self.tick()
        self.assertEqual(self.state("g"), "goal_waiting")  # b ещё идёт
        self.patch("b", state="needs_human", human_reason="нет доступа к базе")
        self.tick()
        self.assertEqual(self.state("g"), "goal_working")
        woke = [r for r in self.claude.resumed if r["sid"] == sid][-1]["prompt"]
        for part in ("Round 1 of the goal g is finished", "- a (a): merged, PR #21", "нет доступа к базе",
                     "aiflow cancel", "Rounds left: 9", "goal-notes.md"):
            self.assertIn(part, woke)

    def test_goal_reached(self):
        self.start_goal()
        self.queue_round(("a",))
        self.tick()
        self.patch("a", state="merged", pr=21)
        self.tick()
        self.report("g", "planner", "done", summary="заметки работают", details="как запустить: npm start")
        events = self.tick()
        self.assertEqual(self.state("g"), "done")
        self.assertIn("goal_done", self.kinds(events))
        self.assertIn("заметки работают", [x["text"] for x in aiflow.toast_items({}, events)][0])
        self.assertIn("batch_done", self.kinds(events))  # пачка кончилась, когда кончилась цель

    def test_no_batch_done_between_rounds(self):
        self.start_goal()
        self.queue_round(("a",))
        self.tick()
        self.patch("a", state="merged", pr=21)
        self.assertNotIn("batch_done", self.kinds(self.tick()))

    def test_rounds_run_out_then_retry_gives_more(self):
        sid = self.start_goal(goal_max_rounds=1)
        self.queue_round(("a",))
        self.tick()
        self.patch("a", state="merged", pr=21)
        self.tick()
        self.assertEqual(self.state("g"), "needs_human")
        self.assertIn("«Повторить» даст ещё кругов", self.task("g")["human_action"])
        self.patch("g", retry_requested=True)
        before = len(self.claude.resumed)
        self.tick()
        self.tick()
        self.assertEqual(self.state("g"), "goal_working")
        self.assertGreater(len(self.claude.resumed), before)
        self.assertIn("Rounds left: 10", [r for r in self.claude.resumed if r["sid"] == sid][-1]["prompt"])

    def test_round_without_tasks_is_not_accepted(self):
        self.start_goal()
        self.report("g", "planner", "round", summary="ничего")
        self.claude.finish_turn(self.sid("g", "planner"))
        self.tick()
        self.assertEqual(self.state("g"), "goal_working")
        self.assertIn("without a final report", self.claude.resumed[-1]["prompt"])

    def test_enqueue_checks_the_goal_and_split_parts_stay_in_its_round(self):
        with self.assertRaises(aiflow.AiflowError):
            self.enqueue([{"id": "x", "text": "x"}], goal="nope")
        self.start_goal()
        self.queue_round(("a",))
        self.tick()
        self.enqueue([{"id": "a2", "text": "вторая часть"}], split_of="a")
        self.assertEqual((self.task("a2")["goal"], self.task("a2")["goal_round"]), ("g", 1))
        with self.assertRaises(aiflow.AiflowError):
            self.enqueue([{"id": "talk", "text": "x", "kind": "discuss"}], goal="g")

    def test_goal_amendment_changes_the_course(self):
        self.start_goal()
        self.queue_round(("a",))
        self.tick()
        text = aiflow.amend_prompt(self.task("g"), "planner", "goal_waiting",
                                   [{"n": 1, "at": aiflow.iso(), "text": "без логина"}], live=False)
        self.assertIn("course of the goal", text)
        self.assertIn("aiflow enqueue --goal g", text)

    def test_panel_shows_the_round(self):
        self.start_goal()
        self.queue_round()
        self.tick()
        st = aiflow.build_state(self.store, self.claude.agents())
        g = next(t for t in st["tasks"] if t["id"] == "g")
        self.assertEqual((g["goal_info"]["round"], g["goal_info"]["tasks"]), (1, 2))
        self.assertIn("круг 1 из 10", g["activity"])
        a = next(t for t in st["tasks"] if t["id"] == "a")
        self.assertEqual((a["goal"], a["goal_round"]), ("g", 1))

    def test_goal_task_kind_and_rounds_in_intake(self):
        t = aiflow.normalize_task({"id": "g", "text": "цель", "kind": "goal", "goal_rounds": 3})
        self.assertEqual(t["goal_max_rounds"], 3)
        rules = (aiflow.PLUGIN_ROOT / "skills" / "intake" / "SKILL.md").read_text(encoding="utf-8")
        self.assertIn('"kind": "goal"', rules)
