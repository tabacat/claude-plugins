"""Красная базовая ветка при base_fix "ask": очередь спрашивает пользователя, а не ставит задачу сама."""
from __future__ import annotations

import threading

from helpers import ProjectCase, aiflow

import aiflow_actions as act
import aiflow_service as svc


class RedBaseAsksTheUser(ProjectCase):
    config = {"base_fix": "ask"}
    SHA = "abc1234def5678"
    URL = "https://example.test/runs/7"

    def red(self, attempt: int = 1, sha: str | None = None) -> None:
        self.gh.push_run = {"status": "completed", "conclusion": "failure", "url": self.URL,
                            "headSha": sha or self.SHA, "databaseId": 7, "attempt": attempt, "displayTitle": "Merge ui"}

    def asked(self) -> list[dict]:
        """Две сборки подряд упали: перезапуск не помог, очередь спросила пользователя."""
        self.red()
        self.tick()
        self.red(attempt=2)
        return self.tick()

    def fix(self) -> dict:
        return self.store.queue().get("base_fix") or {}

    def pauses(self) -> list[str]:
        return sorted(self.store.queue().get("pauses") or {})

    def hold(self) -> dict:
        return aiflow.build_state(self.store)["review_hold"]

    def test_default_is_to_ask(self):
        self.assertEqual(aiflow.DEFAULT_CONFIG["base_fix"], "ask")
        self.assertEqual([aiflow_core_mode(v) for v in ("ask", "auto", "off", "", None, "yes")],
                         ["ask", "auto", "off", "off", "off", "ask"])

    def test_former_default_is_told_once(self):
        import aiflow_store
        self.assertIn("ask", aiflow_store.stale_settings({"base_fix": "auto"})["base_fix"])
        self.assertNotIn("base_fix", aiflow_store.stale_settings({"base_fix": "ask"}))

    def test_failed_jobs_are_run_again_and_then_the_user_is_asked(self):
        self.red()
        events = self.tick()
        self.assertEqual(self.gh.reruns, [7])
        self.assertIn("спрошу вас", " ".join(e["text"] for e in events))
        self.assertFalse(self.hold()["ask"])
        self.red(attempt=2)
        events = self.tick()
        self.assertEqual([t["id"] for t in self.store.tasks()], [])  # задачи нет: решает пользователь
        ask = [e for e in events if e["kind"] == "base_red"]
        self.assertEqual(len(ask), 1)
        for part in ("aiflow fix-base", "aiflow resume --red", self.URL, "после перезапуска"):
            self.assertIn(part, ask[0]["text"])
        self.assertIn("base_red", aiflow.LOUD_KINDS & aiflow.NOTIFY_KINDS)
        hold = self.hold()
        self.assertTrue(hold["ask"] and hold["can_fix"])
        self.assertFalse(hold["rerun"])
        self.assertIn("решите", hold["lifts"])
        self.assertEqual(self.kinds(self.tick()).count("base_red"), 0)  # вопрос задаётся один раз

    def test_user_asks_for_the_fix_task(self):
        self.asked()
        self.store.command({"cmd": "fix_base"})
        self.tick()
        tid = "fix-base-abc1234"
        self.assertEqual(self.fix()["task"], tid)
        self.assertNotIn("wanted", self.fix())
        self.assertTrue(self.task(tid)["base_fix"])
        hold = self.hold()
        self.assertFalse(hold["ask"] or hold["can_fix"])
        self.assertIn(tid, hold["lifts"])

    def test_user_continues_review_and_merge_on_the_red_branch(self):
        self.to_ready("a", 5)
        self.asked()
        self.assertEqual(self.state("a"), "ready")
        self.store.command({"cmd": "accept_red"})
        events = self.tick()
        self.assertEqual(self.pauses(), [])
        self.assertIn("продолжены вручную", " ".join(e["text"] for e in events if e["kind"] == "unpaused"))
        self.assertIsNone(aiflow.build_state(self.store)["review_hold"])
        self.tick()  # та же сборка всё ещё красная: пауза не возвращается, ревью идёт
        self.assertEqual(self.pauses(), [])
        self.assertEqual(self.state("a"), "in_review")

    def test_next_red_commit_brings_the_pause_back(self):
        self.asked()
        self.store.command({"cmd": "accept_red"})
        self.tick()
        self.red(sha="fff0000aaa1111")
        self.tick()
        self.assertEqual(self.pauses(), ["integration_red"])
        self.assertNotIn("base_red_ok", self.store.queue())

    def test_green_branch_forgets_the_decision(self):
        self.asked()
        self.store.command({"cmd": "accept_red"})
        self.tick()
        self.gh.push_run = {"status": "completed", "conclusion": "success", "headSha": "fff0000aaa1111"}
        self.tick()
        q = self.store.queue()
        self.assertEqual([k for k in ("base_fix", "base_red", "base_red_ok") if k in q], [])

    def test_decision_made_on_a_queue_of_an_earlier_version(self):
        # так было: пауза записана версией, которая не хранила красный коммит; «продолжить» должно сработать сразу
        q = self.store.queue()
        q["pauses"] = {"integration_red": {"at": aiflow.iso(), "until": None, "note": self.URL}}
        self.store.save_queue(q)
        self.red(attempt=3)
        self.store.command({"cmd": "accept_red"})
        self.tick()
        self.assertEqual(self.pauses(), [])
        self.tick()
        self.assertEqual(self.pauses(), [])

    def test_cancelled_fix_task_leaves_the_choice_to_the_user(self):
        # так было: задачу на починку сняли, потому что ветку уже чинил PR другой задачи, а ревью этого PR
        # ждало зелёной ветки — очередь стояла без выхода
        self.asked()
        self.store.command({"cmd": "fix_base"})
        self.tick()
        tid = "fix-base-abc1234"
        self.patch(tid, state="cancelled")
        self.tick()
        hold = self.hold()
        self.assertTrue(hold["can_fix"])
        self.assertIn("решите", hold["lifts"])
        self.store.command({"cmd": "fix_base"})
        self.tick()
        self.assertEqual(self.fix()["task"], tid + "-2")  # новая задача, а не снятая
        self.assertEqual(self.task(tid + "-2")["state"], "in_progress")

    def test_second_fix_task_is_not_added_while_one_works(self):
        self.asked()
        self.store.command({"cmd": "fix_base"})
        self.tick()
        self.store.command({"cmd": "fix_base"})
        events = self.tick()
        self.assertIn("уже чинит задача fix-base-abc1234", " ".join(e["text"] for e in events))
        self.assertEqual(len([t for t in self.store.tasks() if t.get("base_fix")]), 1)

    def test_commands_without_a_red_branch_do_nothing(self):
        self.store.command({"cmd": "accept_red"})
        self.store.command({"cmd": "fix_base"})
        events = self.tick()
        self.assertEqual(self.kinds(events).count("pause_kept"), 2)
        self.assertEqual(self.store.tasks(), [])

    def test_fix_task_can_be_asked_for_when_base_fix_is_off(self):
        aiflow.write_json(self.root / ".aiflow" / "config.json", {"base_fix": "off"})
        self.red()
        self.tick()
        self.assertEqual(self.gh.reruns, [])
        self.assertTrue(self.hold()["can_fix"])
        self.store.command({"cmd": "fix_base"})
        self.tick()  # команда записала просьбу; сборку читает проверка в том же проходе
        self.assertEqual(self.fix().get("task"), "fix-base-abc1234")

    def test_panel_actions_and_notification_buttons(self):
        key = svc.project_key(self.root)
        actions = act.Actions(lambda: {key: self.store}, threading.Event())
        for name in ("accept_red", "fix_base"):
            self.assertEqual(actions.run({"project": key, "action": name}, origin="panel")[0], 409)  # ветка не красная
            self.assertNotIn(name, act.REMOTE_ACTIONS)
        self.asked()
        self.assertEqual(actions.run({"project": key, "action": "fix_base"}, origin="panel")[0], 200)
        self.assertEqual(self.store.take_commands()[-1]["cmd"], "fix_base")
        panel = {"url": "http://127.0.0.1:8765/", "project": "C:/p 1", "token": "tok"}
        buttons = aiflow.toast_actions(panel, {"kind": "base_red", "text": "ветка красная"})
        self.assertEqual(buttons, [
            ("Поставить починку", "http://127.0.0.1:8765/#fixbase=1&project=C%3A%2Fp%201&k=tok"),
            ("Продолжить ревью", "http://127.0.0.1:8765/#acceptred=1&project=C%3A%2Fp%201&k=tok")])
        app = aiflow.toast_actions(dict(panel, app_links=True), {"kind": "base_red"})
        self.assertEqual(app[1][1], "aiflow://acceptred?project=C%3A%2Fp%201&k=tok")
        self.assertEqual(aiflow.toast_actions(dict(panel, token=""), {"kind": "base_red"}), [])

    def test_no_runner_notice_is_loud_and_has_no_buttons(self):
        # «починить» и «продолжить» здесь не к чему: паузы integration_red у такой сборки нет
        panel = {"url": "http://127.0.0.1:8765/", "project": "C:/p 1", "token": "tok"}
        ev = {"kind": "ci_no_runner", "text": "задания analysis не получили раннер"}
        self.assertEqual(aiflow.toast_actions(panel, ev), [])
        self.assertEqual(aiflow.toast_actions(dict(panel, app_links=True), ev), [])
        [item] = aiflow.toast_items({}, [ev], "p", panel)
        self.assertEqual((item["actions"], item["loud"]), ([], True))


def aiflow_core_mode(value) -> str:
    import aiflow_core
    return aiflow_core.base_fix_mode({"base_fix": value})


class RedBaseAddress(ProjectCase):
    """Кнопки уведомления о красной ветке в установленном приложении: действие выполняет служба."""

    def setUp(self):
        super().setUp()
        self.actions: list[tuple] = []
        self.toasts: list[str] = []
        self.answer = (True, "", {})
        for target, name, fake in (
                (svc, "ensure", lambda: {"port": 8765, "pid": 1}),
                (svc, "panel_token", lambda: "tok"),
                (svc, "panel_action", lambda base, action, tid, project, **extra: self.actions.append((action, tid, project)) or self.answer),
                (aiflow, "_toast", lambda title, text, link=None, actions=None: self.toasts.append(text))):
            self.addCleanup(setattr, target, name, getattr(target, name))
            setattr(target, name, fake)

    def test_answer_is_done_by_the_service(self):
        self.assertEqual(svc.open_url("aiflow://acceptred?project=p1&k=tok"), 0)
        self.assertEqual(svc.open_url("aiflow://fixbase?project=p1&k=tok"), 0)
        self.assertEqual(self.actions, [("accept_red", "", "p1"), ("fix_base", "", "p1")])
        self.assertIn("ревью и мерж продолжают", self.toasts[0])
        self.assertIn("задача на починку", self.toasts[1])

    def test_address_without_the_panel_token_does_nothing(self):
        self.assertEqual(svc.open_url("aiflow://acceptred?project=p1&k=bad"), 1)
        self.assertEqual(self.actions, [])
        self.answer = (False, "базовая ветка не держит ревью и мерж", {})
        self.assertEqual(svc.open_url("aiflow://fixbase?project=p1&k=tok"), 1)
        self.assertIn("не получилось", self.toasts[-1])
