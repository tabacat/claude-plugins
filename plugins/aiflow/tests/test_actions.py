"""Реестр действий (aiflow_actions): удалённые и локальные действия, enqueue, настройки, очищенный снимок."""
from __future__ import annotations

import threading
import unittest
from pathlib import Path
from unittest import mock

from helpers import ProjectCase

import aiflow
import aiflow_actions as act
import aiflow_service as svc
import aiflow_store

REMOTE = {"tick", "pause", "resume", "retry", "approve", "undo", "cancel", "hold", "unhold", "amend", "after", "set_description",
          "set_explorer", "set_reviewer_model", "enqueue", "get_settings", "rerun_ci"}


class FakeModels:
    def get(self, refresh: bool = False):
        return ["deepseek/deepseek-chat"], None


class ActionsTests(ProjectCase):
    def setUp(self):
        super().setUp()
        self.key = svc.project_key(self.root)
        self.actions = act.Actions(lambda: {self.key: self.store}, threading.Event(), models={self.key: FakeModels()})

    def run_action(self, origin: str = "remote:bob", **body):
        return self.actions.run({"project": self.key, **body}, origin=origin)

    def test_remote_list_is_the_protocol_list(self):
        self.assertEqual(set(act.REMOTE_ACTIONS), REMOTE)

    def test_open_folder_opens_the_project_root_and_is_local_only(self):
        import aiflow_ui
        self.assertNotIn("open_folder", act.REMOTE_ACTIONS)
        opened = []
        real = aiflow_ui.open_folder
        aiflow_ui.open_folder = lambda path: opened.append(Path(path)) or True
        self.addCleanup(setattr, aiflow_ui, "open_folder", real)
        self.assertEqual(self.run_action(origin="panel", action="open_folder", value="/elsewhere"), (200, {"ok": True}))
        self.assertEqual(opened, [self.store.root])
        aiflow_ui.open_folder = lambda path: False
        code, data = self.run_action(origin="panel", action="open_folder")
        self.assertEqual(code, 400)
        self.assertIn("error", data)

    def _open_terminal_calls(self):
        import aiflow_ui
        calls = []
        real = aiflow_ui.open_terminal
        aiflow_ui.open_terminal = lambda root, sid, title, **kw: calls.append((sid, kw.get("tool"))) or "tab"
        self.addCleanup(setattr, aiflow_ui, "open_terminal", real)
        return calls

    def _agents(self, agents: dict) -> None:
        class FakeClaude:  # без настоящего claude: на CI его нет
            def __init__(self, root):
                pass

            def agents(self):
                return agents
        real = aiflow.Claude
        aiflow.Claude = FakeClaude
        self.addCleanup(setattr, aiflow, "Claude", real)

    def test_stopped_session_opens_the_session_that_continues_it(self):
        # так было: дополнение разбудило планировщика новой сессией, прежнюю очередь остановила; страница панели
        # прислала id прежней, и ответ человека ушёл в остановленную копию разговора
        calls = self._open_terminal_calls()
        self.add("a", state="plan_review", sessions={"planner": [
            {"id": "p1", "session_id": "uuid-p1"},
            {"id": "p2", "session_id": "uuid-p2", "why": "plan_check"},  # запись прежней версии: без continues
            {"id": "p3", "session_id": "uuid-p3", "why": "amend", "continues": "p2"}]})
        self._agents({"p1": {"state": "stopped"}, "p2": {"state": "stopped"}, "p3": {"state": "done"}})
        code, data = self.run_action(origin="panel", action="open_session", id="a", sid="p2")
        self.assertEqual((code, data["moved"], data["command"]), (200, "p3", "claude attach p3"))
        self.assertEqual(self.run_action(origin="panel", action="open_session", id="a", sid="p1")[1]["moved"], "p3")
        self.assertNotIn("moved", self.run_action(origin="panel", action="open_session", id="a", sid="p3")[1])
        self.assertEqual(calls, [("p3", None)] * 3)

    def test_session_that_nothing_continues_is_resumed_in_the_task_worktree(self):
        import aiflow_ui
        seen = []
        real = aiflow_ui.open_terminal
        aiflow_ui.open_terminal = lambda root, sid, title, **kw: seen.append((sid, kw.get("tool"), kw.get("cwd"))) or "tab"
        self.addCleanup(setattr, aiflow_ui, "open_terminal", real)
        self.add("a", state="in_progress", sessions={
            "planner": [{"id": "p1", "session_id": "uuid-p1"}],
            "worker": [{"id": "w1", "session_id": "uuid-w1"},
                       {"id": "w2", "session_id": "uuid-w2"}]})  # запущен заново, а не разбужен: другой разговор
        self._agents({})
        tree = self.root / ".claude" / "worktrees" / "a"
        self.run_action(origin="panel", action="open_session", id="a", sid="w1")
        self.assertEqual(seen[-1], ("uuid-w1", "resume", self.root))  # рабочей копии нет: из корня проекта
        tree.mkdir(parents=True)
        self.run_action(origin="panel", action="open_session", id="a", sid="w1")
        self.assertEqual(seen[-1], ("uuid-w1", "resume", tree))
        self.assertEqual(aiflow_ui.continued_by(self.task("a"), "w1")["id"], "w1")
        self.assertIsNone(aiflow_ui.continued_by(self.task("a"), "zzz"))

    def test_open_session_with_sid_attaches_alive_and_resumes_stopped(self):
        calls = self._open_terminal_calls()
        self.add("a", state="in_review", sessions={
            "planner": [{"id": "p1", "name": "planner: a", "session_id": "uuid-p1"}],
            "worker": [{"id": "w1", "name": "worker: a", "session_id": "uuid-w1"}]})
        agents = {"w1": {"state": "working"}, "p1": {"state": "failed"}}  # a crashed session is resumed, like a stopped one
        class FakeClaude:  # без настоящего claude: на CI его нет
            def __init__(self, root):
                pass

            def agents(self):
                return agents
        real = aiflow.Claude
        aiflow.Claude = FakeClaude
        self.addCleanup(setattr, aiflow, "Claude", real)
        self.assertEqual(self.run_action(origin="panel", action="open_session", id="a", sid="w1")[0], 200)
        self.assertEqual(self.run_action(origin="panel", action="open_session", id="a", sid="p1")[0], 200)
        self.assertEqual(calls, [("w1", None), ("uuid-p1", "resume")])
        self.assertEqual(self.run_action(origin="panel", action="open_session", id="a")[0], 200)  # без sid — как раньше
        self.assertEqual(calls[-1], ("w1", None))

    def test_open_session_with_a_foreign_sid_opens_nothing(self):
        calls = self._open_terminal_calls()
        self.add("a", state="in_review", sessions={"worker": [{"id": "w1", "name": "worker: a"}]})
        code, data = self.run_action(origin="panel", action="open_session", id="a", sid="other")
        self.assertEqual(code, 400)
        self.assertIn("error", data)
        self.assertEqual(calls, [])

    def test_open_reviewer_with_sid(self):
        import aiflow_view
        calls = self._open_terminal_calls()
        self.add("a", state="in_review")
        real = (aiflow_view.reviewer_sessions, aiflow_view.reviewer_runs, aiflow_view.reviewer_session)
        aiflow_view.reviewer_sessions = lambda store, tid: [{"id": "r1"}, {"id": "r2"}]
        aiflow_view.reviewer_runs = lambda store, tid: [{"session": "r1", "dir": str(self.root)}, {"session": "r2", "dir": str(self.root)}]
        aiflow_view.reviewer_session = lambda store, tid: {"session": "r2", "dir": str(self.root)}
        self.addCleanup(lambda: (setattr(aiflow_view, "reviewer_sessions", real[0]), setattr(aiflow_view, "reviewer_runs", real[1]),
                                 setattr(aiflow_view, "reviewer_session", real[2])))
        self.assertEqual(self.run_action(origin="panel", action="open_reviewer", id="a", sid="r1")[0], 200)
        self.assertEqual(calls, [("r1", "opencode")])
        self.assertEqual(self.run_action(origin="panel", action="open_reviewer", id="a", sid="zzz")[0], 400)
        self.assertEqual(len(calls), 1)

    def test_explorer_window_is_found_by_folder_name_or_full_path(self):
        import aiflow_ui
        p = Path("C:/work/web-shop")
        for title in ("web-shop", "web-shop - File Explorer", "Web-Shop — Проводник", str(p), f"{p} - File Explorer"):
            self.assertTrue(aiflow_ui._explorer_title_matches(title, p), title)
        for title in ("web", "web-shop2", "web-shop-old - File Explorer", "Downloads - File Explorer"):
            self.assertFalse(aiflow_ui._explorer_title_matches(title, p), title)

    def test_local_only_actions_refuse_remote_calls(self):
        for name in sorted(set(act.REGISTRY) - REMOTE):
            with self.subTest(name):
                self.assertEqual(self.run_action(action=name, id="x"), (403, {"error": "local_only"}))

    def test_unknown_action_and_project(self):
        self.assertEqual(self.run_action(action="nope"), (400, {"error": "bad_command"}))
        self.assertEqual(self.run_action(action=["pause"]), (400, {"error": "bad_command"}))
        self.assertEqual(self.run_action(origin="panel", action=["pause"])[0], 400)
        for name in ("pause", "tick"):
            with self.subTest(name):
                self.assertEqual(self.actions.run({"action": name, "project": "0123456789"}, origin="remote:bob"),
                                 (404, {"error": "unknown_project"}))
        self.assertEqual(self.run_action(action="tick"), (200, {"ok": True}))
        self.assertTrue(self.actions.wake.is_set())
        self.actions.wake.clear()
        self.set_config(remote=False)
        self.assertEqual(self.run_action(action="pause"), (404, {"error": "unknown_project"}))
        self.assertEqual(self.run_action(action="tick"), (404, {"error": "unknown_project"}))
        self.assertFalse(self.actions.wake.is_set())
        self.assertEqual(self.run_action(origin="panel", action="pause"), (200, {"ok": True}))  # панели можно

    def test_remote_pause_names_the_user(self):
        self.assertEqual(self.run_action(origin="remote:alice", action="pause"), (200, {"ok": True}))
        self.assertEqual(self.store.take_commands()[0]["reason"], "remote: alice")
        self.run_action(origin="panel", action="set_description", value="магазин")
        self.run_action(origin="remote:alice", action="set_description", value="витрина")
        texts = [e["text"] for e in self.store.events() if e["kind"] == "config"]
        self.assertTrue(texts[-2].endswith("(из панели)"), texts)
        self.assertTrue(texts[-1].endswith("(remote: alice)"), texts)

    def fake_gh(self, code=0, stderr=""):
        from types import SimpleNamespace
        calls = []
        self.actions.gh_for = lambda store: SimpleNamespace(
            call=lambda *args, timeout=60: calls.append(args) or SimpleNamespace(returncode=code, stdout="", stderr=stderr))
        return calls

    def checks(self, *jobs):
        return {"sha": "s", "url": "u", "started_at": None, "jobs": [
            {"name": n, "status": st, "run_id": run, "workflow": "ci.yml", "event": "pull_request", "note": ""}
            for n, st, run in jobs]}

    def test_rerun_ci_reruns_each_failed_run_once(self):
        self.add("a", ci_checks=self.checks(("unit", "failure", 7), ("e2e", "timed_out", 7), ("build", "startup_failure", 8),
                                            ("lint", "success", 9), ("ext", "failure", None)))
        calls = self.fake_gh()
        self.assertEqual(self.run_action(action="rerun_ci", id="a"), (200, {"ok": True, "runs": [7, 8]}))
        self.assertEqual(calls, [("run", "rerun", "7", "--failed"), ("run", "rerun", "8", "--failed")])

    def test_rerun_ci_without_failed_jobs_is_a_conflict(self):
        self.add("a", ci_checks=self.checks(("unit", "success", 7), ("ext", "failure", None), ("x", "cancelled", 7)))
        self.add("b")
        calls = self.fake_gh()
        for tid in ("a", "b"):
            code, data = self.run_action(action="rerun_ci", id=tid)
            self.assertEqual(code, 409, tid)
            self.assertIn("error", data)
        self.assertEqual(calls, [])

    def test_rerun_ci_reports_the_gh_message(self):
        self.add("a", ci_checks=self.checks(("unit", "failure", 7)))
        self.fake_gh(code=1, stderr="run 7 cannot be rerun; it is still in progress\n")
        self.assertEqual(self.run_action(origin="panel", action="rerun_ci", id="a"),
                         (502, {"error": "run 7 cannot be rerun; it is still in progress"}))

    def test_rerun_script_queues_a_command_and_checks_conditions(self):
        self.store.set_config("after_merge", ["x", "y"])
        am = {"wanted": "w", "status": "failed", "scripts": []}
        self.add("a", state="merged", after_merge=am)
        self.add("b", state="in_review")
        self.add("c", state="merged", after_merge={"wanted": "w"})  # ещё идёт

        def run(tid, index):
            return self.run_action(origin="panel", action="rerun_script", id=tid, hook="after_merge", index=index)

        self.assertEqual(run("a", 1), (200, {"ok": True}))
        self.assertEqual([(c["cmd"], c["id"], c["index"]) for c in self.store.take_commands()], [("rerun_script", "a", 1)])
        for tid, index in (("a", 2), ("a", -1), ("b", 0), ("c", 0)):
            self.assertEqual(run(tid, index)[0], 409, (tid, index))
        self.assertEqual(self.store.take_commands(), [])

    def test_rerun_script_is_not_remote_and_step_scripts_are_not_sent(self):
        self.assertFalse(act.REGISTRY["rerun_script"][1])
        out = act.sanitize({"tasks": [{"id": "a", "step_scripts": [{"scripts": [{"cmd": "x"}]}], "scripts_pending": True}]})
        self.assertEqual(out, {"tasks": [{"id": "a"}]})

    def test_hold_and_unhold_queue_a_command(self):
        self.add("a")
        self.assertEqual(self.run_action(origin="panel", action="hold", id="a"), (200, {"ok": True}))
        self.assertEqual(self.run_action(origin="remote:alice", action="unhold", id="a"), (200, {"ok": True}))
        self.assertEqual([(c["cmd"], c["id"], c["reason"]) for c in self.store.take_commands()],
                         [("hold", "a", "из панели"), ("unhold", "a", "")])
        self.patch("a", state="merged")
        self.assertEqual(self.run_action(origin="panel", action="hold", id="a")[0], 400)

    def test_add_files_saves_them_and_amends_the_task_with_their_paths(self):
        import base64
        self.add("a")
        b64 = base64.b64encode(b"log line").decode()
        files = [{"name": "../build.log", "data": b64}, {"name": "build.log", "data": b64}]
        code, out = self.run_action(origin="panel", action="add_files", id="a", value={"files": files, "note": "see the error"})
        self.assertEqual((code, out["files"]), (200, ["build.log", "build (2).log"]))
        folder = self.root / ".aiflow" / "a" / "files"
        self.assertEqual((folder / "build.log").read_bytes(), b"log line")
        cmd = self.store.take_commands()[0]
        self.assertEqual((cmd["cmd"], cmd["id"], cmd["source"]), ("amend", "a", "panel"))
        self.assertIn(str(folder / "build (2).log"), cmd["text"])
        self.assertIn("see the error", cmd["text"])
        self.assertIn("30", cmd["text"])  # срок хранения
        bad = self.run_action(origin="panel", action="add_files", id="a", value={"files": [{"name": "x", "data": "%%%"}]})
        self.assertEqual(bad[0], 400)
        self.patch("a", state="merged")
        self.assertEqual(self.run_action(origin="panel", action="add_files", id="a", value={"files": files})[0], 400)

    def test_enqueue_ids(self):
        def enqueue(title):
            code, data = self.run_action(action="enqueue", value={"title": title, "text": "сделать"})
            self.assertEqual(code, 200, data)
            return data["id"]

        self.assertEqual(enqueue("Fix the Cart total!"), "fix-the-cart-total")
        self.assertEqual(enqueue("Fix the cart total"), "fix-the-cart-total-2")
        self.assertRegex(enqueue("Починить корзину"), r"^task-[0-9a-f]{6}$")
        long_id = enqueue("word " * 30)
        self.assertLessEqual(len(long_id), 40)
        self.assertFalse(long_id.endswith("-"))
        self.assertEqual(self.task("fix-the-cart-total")["text"], "сделать")
        self.assertIn("remote: bob", [e for e in self.store.events() if e["kind"] == "enqueued"][-1]["text"])
        self.assertEqual(self.run_action(action="enqueue", value={"title": "x", "text": " "})[0], 400)

    def test_get_settings_hides_the_test_command_from_remote(self):
        self.set_config(test_command="pytest -q")
        code, remote = self.run_action(action="get_settings")
        self.assertEqual(code, 200)
        self.assertNotIn("test_command", remote)
        self.assertEqual(remote["models"], ["deepseek/deepseek-chat"])
        code, local = self.run_action(origin="panel", action="get_settings")
        self.assertEqual(local["test_command"], "pytest -q")

    def test_sanitize(self):
        root = self.root
        home = str(Path.home())
        data = {"root": str(root), "name": "repo", "env": {"A": "1"},
                "tasks": [{"id": "a", "worktree": f"{root}/wt", "log": f"{home}/x.log", "token": "t"}],
                "events": [{"kind": "config", "text": "команда тестов: pytest --secret (из панели)"},
                           {"kind": "config", "text": "test command: make check (remote: bob)"},
                           {"kind": "config", "text": "описание проекта: магазин (из панели)"}]}
        out = act.sanitize(data, root)
        self.assertNotIn("root", out)
        self.assertNotIn("env", out)
        self.assertEqual(out["tasks"][0], {"id": "a", "worktree": "<project>/wt", "log": "~/x.log"})
        self.assertEqual([e["text"] for e in out["events"]],
                         ["команда тестов", "test command", "описание проекта: магазин (из панели)"])


class BusyCommandsFile(ProjectCase):
    """Windows не удаляет commands.jsonl, пока его читает другой поток (панель, снимок для сервера)."""

    def busy(self, times: int):
        real, left = Path.unlink, [times]

        def unlink(path, missing_ok=False):
            if path.name == "commands.jsonl" and left[0] > 0:
                left[0] -= 1
                raise PermissionError(32, "The process cannot access the file because it is being used by another process")
            return real(path, missing_ok=missing_ok)

        return mock.patch.object(Path, "unlink", unlink), mock.patch.object(aiflow_store.time, "sleep", lambda s: None)

    def test_a_file_that_is_read_for_a_moment_is_taken_after_a_retry(self):
        self.store.command({"cmd": "pause", "reason": "x"})
        a, b = self.busy(3)
        with a, b:
            self.assertEqual([c["cmd"] for c in self.store.take_commands()], ["pause"])
        self.assertEqual(self.store.pending_commands(), [])

    def test_a_file_that_stays_busy_keeps_its_commands_for_the_next_pass(self):
        self.store.command({"cmd": "pause", "reason": "x"})
        a, b = self.busy(1000)
        with a, b:
            self.assertEqual(self.store.take_commands(), [])  # не PermissionError на весь проход и не команда дважды
        self.assertEqual([c["cmd"] for c in self.store.take_commands()], ["pause"])


if __name__ == "__main__":
    unittest.main()
