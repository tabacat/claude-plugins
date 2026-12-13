"""Интерактивная сессия (kind: session, interactive: true) и долгие процессы задачи (aiflow serve)."""
from __future__ import annotations

import contextlib
import io
import os
import socket
import subprocess
import sys
import time
import unittest
from types import SimpleNamespace

from helpers import ProjectCase, aiflow

import aiflow_prompts
import aiflow_serve
import aiflow_view


class InteractiveSession(ProjectCase):
    def test_session_starts_the_session_agent_without_the_planner(self):
        self.add("live", kind="session", worker_model="sonnet")
        self.tick()
        t = self.task("live")
        self.assertEqual(t["state"], "in_progress")
        self.assertTrue(t["direct"] and t["interactive"])
        run = self.claude.launched[-1]
        self.assertEqual(run["agent"], "aiflow:session")
        self.assertEqual(run["name"], "worker: live")
        self.assertEqual(run["model"], "sonnet")
        self.assertIn("aiflow serve live", run["prompt"])
        self.assertEqual(t["sessions"]["planner"], [])

    def test_session_takes_no_concurrency_slot(self):
        self.set_config(concurrency=1)
        self.add("live", kind="session")
        self.add("work")
        self.tick()
        names = [x["name"] for x in self.claude.launched]
        self.assertIn("worker: live", names)
        self.assertIn("planner: work", names)  # слот свободен: сессия его не держит

    def test_end_of_turn_waits_for_the_user_without_a_nudge(self):
        self.add("live", kind="session")
        self.tick()
        self.claude.finish_turn(self.sid("live", "worker"))
        self.age("live", 30, role="worker")
        events = self.tick()
        self.assertEqual(self.state("live"), "in_progress")
        self.assertEqual(self.claude.resumed, [])  # не напоминали отчитаться
        self.assertIn("needs_input", self.kinds(events))
        self.assertEqual(self.kinds(self.tick()).count("needs_input"), 0)  # один раз на сессию
        row = next(x for x in aiflow_view.build_state(self.store, self.claude.agents())["tasks"] if x["id"] == "live")
        self.assertIn("ждёт вас", row["needs"])
        self.assertEqual(row["label"], "интерактивная сессия")
        self.assertEqual(row["serve"], [])

    def test_ready_for_review_goes_to_the_usual_review(self):
        self.add("live", kind="session")
        self.tick()
        self.gh.add_pr(7, "live")
        self.report("live", "worker", "ready_for_review", 7)
        self.claude.finish_turn(self.sid("live", "worker"))
        self.tick()
        self.assertIn(self.state("live"), ("ready", "in_review"))
        self.assertEqual(self.task("live")["pr"], 7)

    def test_done_with_a_pr_leaves_the_pr_open(self):
        self.add("live", kind="session")
        self.tick()
        self.gh.add_pr(8, "live")
        self.report("live", "worker", "done", 8, summary="PR оставлен вам")
        self.claude.finish_turn(self.sid("live", "worker"))
        self.tick()
        t = self.task("live")
        self.assertEqual(t["state"], "done")
        self.assertEqual(t["pr"], 8)
        self.assertFalse(any(c[:2] == ("pr", "close") for c in self.gh.calls))

    def test_amendment_asks_for_the_next_step_not_a_report(self):
        self.add("live", kind="session")
        self.tick()
        self.claude.finish_turn(self.sid("live", "worker"))
        self.age("live", 5, role="worker")
        t = self.task("live")
        t["amendments"] = [{"n": 1, "text": "сделай кнопку синей", "at": aiflow.iso(), "source": "cli"}]
        self.store.save_task(t)
        self.tick()
        prompt = self.claude.resumed[-1]["prompt"]
        self.assertIn("next step of the session", prompt)
        self.assertNotIn("ready_for_review", prompt)
        self.assertEqual(self.state("live"), "in_progress")

    def test_woken_session_replaces_the_idle_one_it_continues(self):
        # claude --resume --bg продолжает разговор новой сессией: прежняя не должна жить рядом с ней
        self.add("live", kind="session")
        self.tick()
        old = self.sid("live", "worker")
        self.claude.finish_turn(old, state="blocked")
        self.claude.sessions[old]["pid"] = 4242
        self.claude.sessions["s9"] = {"id": "s9", "name": "worker: live", "state": "working", "sessionId": "uuid-s9",
                                      "updatedAt": aiflow.iso(), "pid": 4343}
        t = self.task("live")
        t["sessions"]["worker"].append({"id": "s9", "name": "worker: live", "started_at": aiflow.iso(), "session_id": None})
        self.store.save_task(t)
        self.tick()
        self.assertEqual(self.claude.stopped, [old])
        self.assertEqual(self.claude.sessions["s9"]["state"], "working")
        self.tick()
        self.assertEqual(self.claude.stopped, [old])  # остановленную не трогает снова

    def test_woken_session_reopens_the_tab_the_user_had_open(self):
        # Так было: аннотация agentation разбудила сессию, прежнюю остановили — и вкладка с
        # claude attach у человека закрылась. Теперь вкладка открывается для новой сессии.
        self.add("live", kind="session")
        self.tick()
        old = self.sid("live", "worker")
        self.claude.finish_turn(old)
        self.claude.sessions[old]["pid"] = 4242
        self.claude.fork_on_resume = True
        self.claude.attached_ids.add(old)
        self.age("live", 5, role="worker")
        t = self.task("live")
        t["amendments"] = [{"n": 1, "text": "сдвинь иконку", "at": aiflow.iso(), "source": "agentation"}]
        self.store.save_task(t)
        self.tick()
        new = self.sid("live", "worker")
        self.assertNotEqual(new, old)
        self.assertEqual(self.claude.stopped, [old])
        self.assertEqual(self.tabs, [{"task": "live", "sid": new}])

    def test_woken_session_opens_no_tab_nobody_watched(self):
        self.add("live", kind="session")
        self.tick()
        old = self.sid("live", "worker")
        self.claude.finish_turn(old)
        self.claude.sessions[old]["pid"] = 4242
        self.claude.fork_on_resume = True
        self.age("live", 5, role="worker")
        t = self.task("live")
        t["amendments"] = [{"n": 1, "text": "сдвинь иконку", "at": aiflow.iso(), "source": "agentation"}]
        self.store.save_task(t)
        self.tick()
        self.assertEqual(self.claude.stopped, [old])
        self.assertEqual(self.tabs, [])

    def test_woken_ordinary_task_reopens_the_tab_that_was_open(self):
        # так было: человек отвечал планировщику на вопросы, приложил файл — вкладка закрылась и не открылась
        self.add("plain")
        self.tick()
        old = self.sid("plain", "planner")
        self.claude.finish_turn(old)
        self.claude.sessions[old]["pid"] = 4242
        self.claude.fork_on_resume = True
        self.claude.attached_ids.add(old)
        self.age("plain", 5, role="planner")
        t = self.task("plain")
        t["amendments"] = [{"n": 1, "text": "и ещё README", "at": aiflow.iso(), "source": "cli"}]
        self.store.save_task(t)
        self.tick()
        new = self.sid("plain", "planner")
        self.assertNotEqual(new, old)  # пробуждение было
        self.assertEqual(self.tabs, [{"task": "plain", "sid": new}])
        self.assertEqual(self.task("plain")["sessions"]["planner"][-1]["continues"], old)

    def test_woken_ordinary_task_opens_no_tab_nobody_watched(self):
        # так было: вкладку, открытую раз, очередь открывала при каждом пробуждении, даже когда её уже закрыли
        self.add("plain")
        self.tick()
        old = self.sid("plain", "planner")
        self.claude.finish_turn(old)
        self.claude.sessions[old]["pid"] = 4242
        self.claude.fork_on_resume = True
        self.age("plain", 5, role="planner")
        t = self.task("plain")
        t["amendments"] = [{"n": 1, "text": "и ещё README", "at": aiflow.iso(), "source": "cli"}]
        self.store.save_task(t)
        self.tick()
        self.assertNotEqual(self.sid("plain", "planner"), old)
        self.assertEqual(self.tabs, [])

    def test_tab_the_queue_opens_leaves_the_foreground_to_the_user(self):
        # так было: при пробуждении задачи терминал сам выходил на передний план с её вкладкой
        import aiflow_ui
        seen = []
        real = aiflow_ui._open_tab
        aiflow_ui._open_tab = lambda root, command, title, manual, exact=False, focus=True, reuse=True: seen.append(focus) or "tab"
        self.addCleanup(setattr, aiflow_ui, "_open_tab", real)
        aiflow_ui.open_task_tab(self.store.root, {"id": "live", "title": "x"}, "abcdef12")
        aiflow_ui.open_terminal(self.store.root, "abcdef12", "x")  # кнопка панели — окно выходит вперёд
        self.assertEqual(seen, [False, True])

    def test_interactive_ordinary_task_tells_the_worker_to_wait(self):
        self.add("ui", complexity="trivial", interactive=True)
        self.tick()
        run = self.claude.launched[-1]
        self.assertEqual(run["agent"], "aiflow:worker")
        self.assertIn("This task is interactive", run["prompt"])

    def test_planner_of_an_interactive_task_holds_a_slot(self):
        self.set_config(concurrency=1)
        self.add("a", interactive=True)
        self.add("b", interactive=True)
        self.tick()
        self.assertEqual([x["name"] for x in self.claude.launched], ["planner: a"])
        self.assertIn("interactive", self.claude.launched[0]["prompt"])

    def test_new_attempt_continues_the_branch(self):
        self.add("live", kind="session")
        self.tick()
        prompt = self.claude.launched[-1]["prompt"]
        self.assertIn("git branch --list ai/live", prompt)
        self.assertIn("do not start the scenario again", prompt)

    def test_discussion_moves_to_a_session_with_the_named_model(self):
        self.add("ui", kind="discuss", planner_model="opus")
        self.tick()
        planner = self.sid("ui", "planner")
        self.report("ui", "planner", "session", summary="нужна живая правка UI", details="фронт: npm run dev")
        self.claude.finish_turn(planner)
        events = self.tick()
        t = self.task("ui")
        self.assertEqual((t["kind"], t["state"], t["worker_model"]), ("session", "in_progress", "opus"))
        self.assertIn(planner, self.claude.stopped)
        run = self.claude.launched[-1]
        self.assertEqual(run["agent"], "aiflow:session")
        self.assertEqual(run["model"], "opus")
        self.assertIn("npm run dev", run["prompt"])
        self.assertIn("session", self.kinds(events))

    def test_the_model_named_to_the_planner_goes_to_the_session(self):
        self.add("ui", kind="discuss")  # intake старой версии: модель только в тексте
        self.tick()
        self.assertIn("--model", self.claude.launched[-1]["prompt"])
        aiflow.write_report(self.root, "ui", "planner", "session", summary="живая правка", model="opus", effort="high")
        self.claude.finish_turn(self.sid("ui", "planner"))
        self.tick()
        t = self.task("ui")
        self.assertEqual((t["worker_model"], t["worker_effort"]), ("opus", "high"))
        run = self.claude.launched[-1]
        self.assertEqual((run["agent"], run["model"]), ("aiflow:session", "opus"))
        with self.assertRaisesRegex(aiflow.AiflowError, "effort"):
            aiflow.write_report(self.root, "ui", "planner", "session", effort="huge")

    def test_planner_moves_a_task_to_a_session(self):
        self.add("ui")
        self.tick()
        self.report("ui", "planner", "session")
        self.claude.finish_turn(self.sid("ui", "planner"))
        self.tick()
        self.assertEqual(self.task("ui")["kind"], "session")
        self.assertEqual(self.claude.launched[-1]["agent"], "aiflow:session")
        self.assertIn("--status session", self.claude.launched[0]["prompt"])

    def test_prompt_hook_drops_service_blocks(self):
        import prompt_hook
        text = ("Подними опуса, правки UI\n\n<task-notification>\n<summary>Monitor event</summary>\n"
                "</task-notification>")
        self.assertEqual(prompt_hook.SERVICE_RE.sub("", text).strip(), "Подними опуса, правки UI")

    def test_the_task_text_is_in_the_first_message(self):
        t = self.add("ui", kind="session")
        t["user_message"] = "подними опуса, правки UI"
        self.store.save_task(t)
        self.tick()
        prompt = self.claude.launched[-1]["prompt"]
        self.assertIn("сделать ui", prompt)
        self.assertIn("подними опуса, правки UI", prompt)
        self.assertNotIn("task.json", prompt)
        t["user_message"] = "сделать ui\n<task-notification>\n<summary>Monitor</summary>\n</task-notification>"
        self.assertNotIn("user_message", aiflow.task_text(self.store, t))  # служебное убрано, остальное есть в тексте
        self.assertLess(prompt.index(aiflow.TASK_END), prompt.index("How to search the code"))

    def test_a_very_long_task_goes_as_a_file(self):
        t = self.add("big")
        t["text"] = "x" * (aiflow_prompts.TASK_INLINE_MAX + 1)
        out = aiflow.task_text(self.store, t)
        self.assertIn("task.json", out)
        self.assertNotIn("xxxx", out)

    def test_kind_is_checked(self):
        with self.assertRaisesRegex(aiflow.AiflowError, "kind"):
            aiflow.normalize_task({"id": "a", "text": "t", "kind": "live"})
        t = aiflow.normalize_task({"id": "a", "text": "t", "interactive": True})
        self.assertTrue(t["interactive"])
        self.assertNotIn("direct", t)


def free_port() -> int:
    with socket.socket() as s:
        s.bind(("127.0.0.1", 0))
        return s.getsockname()[1]


SERVER = f'"{sys.executable}" -m http.server {{port}} --bind 127.0.0.1'


class Serve(ProjectCase):
    def setUp(self):
        super().setUp()
        self.add("live", kind="session")
        self.addCleanup(lambda: aiflow_serve.stop(self.store, "live"))

    def serve(self, *argv) -> int:
        with contextlib.redirect_stdout(io.StringIO()):
            return aiflow_serve.cmd_serve(self.args(*argv), self.root)

    def args(self, *argv):
        ns = SimpleNamespace(id="live", name=None, port=None, dir=str(self.root), wait=20.0, stop=False, list=False,
                             command=[])
        it = iter(argv)
        for a in it:
            if a == "--stop":
                ns.stop = True
            elif a == "--list":
                ns.list = True
            elif a == "--name":
                ns.name = next(it)
            elif a == "--port":
                ns.port = int(next(it))
            else:
                ns.command = [a, *it]
        return ns

    def test_start_list_and_stop(self):
        port = free_port()
        self.assertEqual(self.serve("--port", str(port), "--", SERVER), 0)
        e = aiflow_serve.entries(self.store, "live")["dev"]
        self.assertEqual(e["port"], port)
        self.assertEqual(e["url"], f"http://localhost:{port}/")
        self.assertTrue(aiflow_serve.port_open(port))
        self.assertEqual(aiflow_serve.view(self.store, "live")[0]["alive"], True)
        self.assertEqual(aiflow_serve.stop(self.store, "live"), ["dev"])
        time.sleep(0.5)
        self.assertFalse(aiflow_serve.port_open(port))
        self.assertFalse(aiflow_serve.serve_path(self.store, "live").exists())

    def test_free_port_skips_a_busy_one(self):
        with socket.socket() as s:
            s.bind(("127.0.0.1", aiflow_serve.PORT_FIRST))
            s.listen()
            self.assertNotEqual(aiflow_serve.free_port(self.store), aiflow_serve.PORT_FIRST)

    def test_a_command_that_exits_reports_the_log(self):
        code = self.serve("--", f'"{sys.executable}" -c "print(\'boom\')"')
        self.assertEqual(code, 1)
        self.assertEqual(aiflow_serve.entries(self.store, "live"), {})

    def test_dev_server_setting_is_the_default_command(self):
        self.set_config(dev_server=SERVER)
        self.assertEqual(self.serve(), 0)
        self.assertIn("http.server", aiflow_serve.entries(self.store, "live")["dev"]["cmd"])

    def test_the_service_restarts_a_dead_process_and_stops_all_at_the_end(self):
        port = free_port()
        self.assertEqual(self.serve("--port", str(port), "--", SERVER), 0)
        aiflow_serve.kill(aiflow_serve.entries(self.store, "live")["dev"]["pid"])
        time.sleep(0.5)
        self.assertEqual(self.tick(), [])  # только что запущен: перезапуск — не раньше чем через 2 минуты
        data = aiflow_serve.entries(self.store, "live")
        data["dev"]["at"] = aiflow.iso(aiflow.now() - __import__("datetime").timedelta(minutes=3))
        aiflow.write_json(aiflow_serve.serve_path(self.store, "live"), data)
        events = self.tick()
        self.assertTrue(any("перезапущен" in e["text"] for e in events))
        self.assertEqual(aiflow_serve.entries(self.store, "live")["dev"]["restarts"], 1)
        self.patch("live", state="cancelled")
        self.tick()
        self.assertEqual(aiflow_serve.entries(self.store, "live"), {})

    @unittest.skipIf(os.name == "nt", "зомби бывают только в POSIX")
    def test_an_exited_child_is_not_alive(self):
        proc = subprocess.Popen([sys.executable, "-c", "pass"])
        deadline = time.time() + 10
        while aiflow.pid_alive(proc.pid) and time.time() < deadline:
            time.sleep(0.05)
        self.assertFalse(aiflow.pid_alive(proc.pid))  # без waitpid зомби считался живым всегда
        proc.wait()

    def test_the_command_after_the_separator_keeps_its_own_options(self):
        seen = {}
        real = aiflow_serve.cmd_serve
        aiflow_serve.cmd_serve = lambda args, root: seen.update(vars(args)) or 0
        self.addCleanup(setattr, aiflow_serve, "cmd_serve", real)
        import aiflow as cli
        real_root = cli.repo_root
        cli.repo_root = lambda *a: self.root
        self.addCleanup(setattr, cli, "repo_root", real_root)
        self.assertEqual(cli.main(["serve", "live", "--name", "web", "--", "npm", "run", "dev", "--", "--port", "{port}"]), 0)
        self.assertEqual(seen["name"], "web")
        self.assertEqual(seen["command"], ["npm", "run", "dev", "--", "--port", "{port}"])

    def test_cancel_stops_the_processes(self):
        self.assertEqual(self.serve("--port", str(free_port()), "--", SERVER), 0)
        aiflow.cancel_tasks(self.store, ["live"], close_pr=False)
        self.assertEqual(aiflow_serve.entries(self.store, "live"), {})


if __name__ == "__main__":
    unittest.main()
