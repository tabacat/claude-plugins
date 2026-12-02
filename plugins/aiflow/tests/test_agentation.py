"""Адаптер agentation (aiflow_agentation): SSE сервера и вебхуки тулбара → события aiflow_events."""
from __future__ import annotations

import time
import unittest
from pathlib import Path

from helpers import ProjectCase, aiflow

import aiflow_agentation as ag
import aiflow_events
import aiflow_serve


def now_ms(shift: float = 1) -> float:
    return (time.time() + shift) * 1000


class Agentation(ProjectCase):
    def setUp(self):
        super().setUp()
        self.home = self.tmp / "home"
        self.pages = {"S1": {"id": "S1", "url": "http://localhost:5175/entries", "annotations": []}}
        self.w = ag.Watcher("http://localhost:4747", self.submit, log=lambda _s: None, get_json=self._get)

    def submit(self, ev):
        return aiflow_events.submit([str(self.root)], ev, self.home)

    def _get(self, path):
        return self.pages[path.rsplit("/", 1)[-1]]

    def serve(self, tid: str, port: int) -> None:
        aiflow.write_json(aiflow_serve.serve_path(self.store, tid), {"web": {"name": "web", "port": port}})

    def annotation(self, aid: str = "A1", **extra) -> dict:
        return {"id": aid, "comment": "кнопка синяя", "element": "button.save", "status": "pending",
                "timestamp": now_ms(), **extra}

    def created(self, **extra) -> dict:
        return {"type": "annotation.created", "sessionId": "S1", "sequence": 5, "payload": self.annotation(**extra)}

    def live_session(self, tid: str = "live") -> None:
        self.add(tid, kind="session")
        self.tick()
        self.claude.finish_turn(self.sid(tid, "worker"))
        self.age(tid, 5, role="worker")

    def add_task_born_before_the_annotation(self):
        self.patch("live", created_at="2020-01-01T00:00:00+00:00")  # timestamp тулбара в тестах — фиксированный

    def test_annotation_wakes_the_session_that_serves_the_page(self):
        self.live_session()
        self.serve("live", 5175)
        self.assertTrue(self.w.handle(self.created()))
        self.tick()
        self.assertEqual(self.task("live")["amendments"][0]["source"], "agentation")
        prompt = self.claude.resumed[-1]["prompt"]
        self.assertIn("кнопка синяя", prompt)
        self.assertIn('agentation_reply(annotationId="A1")', prompt)
        self.assertIn("button.save", prompt)
        self.assertIn("next step of the session", prompt)

    def test_no_pr_comment_for_an_annotation(self):
        self.live_session()
        self.patch("live", pr=7)
        self.serve("live", 5175)
        self.w.handle(self.created())
        self.tick()
        self.assertFalse(any(c[:2] == ("pr", "comment") for c in self.gh.calls))

    def test_replayed_annotation_comes_once(self):
        self.live_session()
        self.serve("live", 5175)
        first = self.created()
        self.assertTrue(self.w.handle(first))
        replay = {**first, "sequence": 0}  # при переподключении сервер присылает неразобранные аннотации снова
        self.assertFalse(self.w.handle(replay))

    def toolbar(self, **extra) -> dict:
        """Аннотация, как её шлёт вебхук тулбара: свой id, без sessionId."""
        return {"id": "1796218831653", "comment": "кнопка синяя", "element": "button.save", "timestamp": 1796218831653,
                **extra}

    def server_up(self, *items):
        return lambda path: {"annotations": list(items)}

    def server_down(self, path):
        raise OSError("connection refused")

    def test_webhook_takes_the_server_copy_and_sse_does_not_repeat_it(self):
        self.live_session()
        self.serve("live", 5175)
        self.add_task_born_before_the_annotation()
        copy = {**self.toolbar(), "id": "mx66", "sessionId": "S1", "status": "pending"}
        evs = ag.webhook({"event": "annotation.add", "url": "http://localhost:5175/x", "annotation": self.toolbar()},
                         wait=0, get_json=self.server_up(copy))
        self.assertIn('agentation_reply(annotationId="mx66")', evs[0]["text"])  # id сервера, а не тулбара
        self.assertTrue(self.submit(evs[0])["ok"])
        self.assertFalse(self.w.handle({"type": "annotation.created", "sessionId": "S1", "sequence": 7, "payload": copy}))
        self.tick()
        self.assertEqual(len(self.task("live")["amendments"]), 1)

    def test_sse_first_then_the_webhook_is_a_repeat(self):
        self.live_session()
        self.serve("live", 5175)
        self.add_task_born_before_the_annotation()
        copy = {**self.toolbar(), "id": "mx66", "sessionId": "S1", "status": "pending"}
        self.assertTrue(self.w.handle({"type": "annotation.created", "sessionId": "S1", "sequence": 7, "payload": copy}))
        evs = ag.webhook({"event": "annotation.add", "url": "http://localhost:5175/x", "annotation": self.toolbar()},
                         wait=0, get_json=self.server_up(copy))
        self.assertTrue(self.submit(evs[0]).get("duplicate"))

    def test_annotation_delivered_under_the_old_key_is_not_repeated(self):
        self.live_session()
        self.serve("live", 5175)
        aiflow.write_json(self.home / "events-seen.json", {"seen": {"agentation:a:A1": "2026-12-02T13:44:45+00:00"}})
        self.assertFalse(self.w.handle(self.created()))  # 0.2.172 помнил аннотацию по id, а не по timestamp

    def test_webhook_waits_for_sse_while_the_copy_is_not_on_the_server(self):
        body = {"event": "annotation.add", "url": "http://localhost:5175/", "annotation": self.toolbar()}
        self.assertEqual(ag.webhook(body, wait=0, get_json=self.server_up()), [])

    def test_without_the_server_the_webhook_brings_the_toolbar_annotation(self):
        body = {"event": "annotation.add", "url": "http://localhost:5175/", "annotation": self.toolbar()}
        evs = ag.webhook(body, wait=0, get_json=self.server_down)
        self.assertIn("1796218831653", evs[0]["text"])

    def test_webhook_submit_brings_every_pending_annotation(self):
        body = {"event": "submit", "url": "http://localhost:5175/", "output": "…",
                "annotations": [self.annotation("A1"), self.annotation("A2"), self.annotation("A3", status="resolved")]}
        self.assertEqual(len(ag.webhook(body, wait=0, get_json=self.server_down)), 2)
        server = {"sessionId": "S1", "output": "…", "annotations": [self.annotation("A4", sessionId="S1")]}
        self.assertIn("A4", ag.webhook(server, wait=0, get_json=self.server_up())[0]["text"])  # вебхук сервера
        self.assertEqual(ag.webhook({"event": "annotation.delete", "annotation": self.annotation()}), [])

    def test_absolute_source_file_finds_the_worktree(self):
        self.live_session("a")
        self.live_session("b")
        src = self.root / ".claude" / "worktrees" / "b" / "src" / "App.tsx"
        ev = ag.annotation_event(self.annotation(sourceFile=f"{src}:12:4"), "http://localhost:9999/")
        self.assertEqual(Path(ev["path"]), src)
        self.assertEqual(self.submit(ev)["task"], "b")
        rel = ag.annotation_event(self.annotation(sourceFile="src/App.tsx:12"), "http://localhost:9999/")
        self.assertIsNone(rel["path"])

    def test_human_reply_in_the_thread_comes_with_its_annotation(self):
        self.live_session()
        self.serve("live", 5175)
        msg = {"id": "M1", "role": "human", "content": "нет, темнее", "timestamp": now_ms()}
        self.pages["S1"]["annotations"] = [{"id": "A1", "comment": "кнопка синяя", "thread": [msg]}]
        self.assertTrue(self.w.handle({"type": "thread.message", "sessionId": "S1", "payload": msg}))
        self.tick()
        prompt = self.claude.resumed[-1]["prompt"]
        self.assertIn("replied in the thread of agentation annotation A1", prompt)
        self.assertIn("нет, темнее", prompt)

    def test_agent_reply_is_not_sent_back(self):
        self.live_session()
        msg = {"id": "M2", "role": "agent", "content": "сделал", "timestamp": now_ms()}
        self.assertFalse(self.w.handle({"type": "thread.message", "sessionId": "S1", "payload": msg}))

    def test_server_address_from_the_mcp_config(self):
        aiflow.write_json(self.root / ".mcp.json", {"mcpServers": {"agentation": {
            "command": "npx", "args": ["-y", "agentation-mcp", "server", "--port", "4800"]}}})
        self.assertEqual(ag.discover_url([str(self.root)]), "http://localhost:4800")
        aiflow.write_json(self.root / ".mcp.json", {"mcpServers": {"agentation": {
            "command": "npx", "args": ["agentation-mcp", "server", "--http-url", "http://127.0.0.1:5000/"]}}})
        self.assertEqual(ag.discover_url([str(self.root)]), "http://127.0.0.1:5000")


if __name__ == "__main__":
    unittest.main()
