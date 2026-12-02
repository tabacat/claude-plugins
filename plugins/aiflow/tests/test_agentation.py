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
        self.assertTrue(self.w.handle(self.created()))
        replay = self.created()
        replay["sequence"] = 0  # при переподключении сервер присылает неразобранные аннотации снова
        self.assertFalse(self.w.handle(replay))

    def test_webhook_and_sse_of_one_annotation_come_once(self):
        self.live_session()
        self.serve("live", 5175)
        evs = ag.webhook({"event": "annotation.add", "url": "http://localhost:5175/x", "annotation": self.annotation()})
        self.assertTrue(self.submit(evs[0])["ok"])
        self.assertFalse(self.w.handle(self.created()))
        self.tick()
        self.assertEqual(len(self.task("live")["amendments"]), 1)

    def test_webhook_submit_brings_every_pending_annotation(self):
        body = {"event": "submit", "url": "http://localhost:5175/", "output": "…",
                "annotations": [self.annotation("A1"), self.annotation("A2"), self.annotation("A3", status="resolved")]}
        self.assertEqual([e["key"] for e in ag.webhook(body)], ["a:A1", "a:A2"])
        server = {"sessionId": "S1", "output": "…", "annotations": [self.annotation("A4")]}  # вебхук сервера
        self.assertEqual([e["key"] for e in ag.webhook(server)], ["a:A4"])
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
