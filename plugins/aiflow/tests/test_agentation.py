"""Аннотации agentation приходят в сессию задачи дополнениями (aiflow_agentation)."""
from __future__ import annotations

import time
import unittest

from helpers import ProjectCase, aiflow

import aiflow_agentation
import aiflow_serve


def now_ms(shift: float = 1) -> float:
    return (time.time() + shift) * 1000


class Agentation(ProjectCase):
    def setUp(self):
        super().setUp()
        self.pages = {"S1": {"id": "S1", "url": "http://localhost:5175/entries", "annotations": []}}
        self.woken = 0
        self.w = aiflow_agentation.Watcher("http://localhost:4747", lambda: [str(self.root)],
                                           self.tmp / "home" / "agentation.json", wake=self._wake,
                                           log=lambda s: None, get_json=self._get)

    def _wake(self):
        self.woken += 1

    def _get(self, path):
        return self.pages[path.rsplit("/", 1)[-1]]

    def serve(self, tid: str, port: int) -> None:
        aiflow.write_json(aiflow_serve.serve_path(self.store, tid), {"web": {"name": "web", "port": port}})

    def created(self, aid: str = "A1", comment: str = "кнопка синяя", **extra) -> dict:
        return {"type": "annotation.created", "sessionId": "S1", "sequence": 5,
                "payload": {"id": aid, "comment": comment, "element": "button.save", "status": "pending",
                            "timestamp": now_ms(), **extra}}

    def live_session(self, tid: str = "live") -> None:
        self.add(tid, kind="session")
        self.tick()
        self.claude.finish_turn(self.sid(tid, "worker"))
        self.age(tid, 5, role="worker")

    def test_annotation_wakes_the_session_that_serves_the_page(self):
        self.live_session()
        self.serve("live", 5175)
        self.assertTrue(self.w.handle(self.created()))
        self.assertEqual(self.woken, 1)
        self.tick()
        t = self.task("live")
        self.assertEqual(t["amendments"][0]["source"], "agentation")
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
        again = aiflow_agentation.Watcher("http://x", lambda: [str(self.root)], self.w.seen_file,
                                          log=lambda s: None, get_json=self._get)
        self.assertFalse(again.handle(replay))  # и после перезапуска службы

    def test_port_wins_over_another_interactive_task(self):
        self.live_session("a")
        self.live_session("b")
        self.serve("b", 5175)
        self.w.handle(self.created())
        self.tick()
        self.assertFalse(self.task("a").get("amendments"))
        self.assertTrue(self.task("b").get("amendments"))

    def test_single_interactive_task_takes_a_page_it_does_not_serve(self):
        self.live_session()
        self.assertTrue(self.w.handle(self.created()))

    def test_two_interactive_tasks_without_a_port_get_nothing(self):
        self.live_session("a")
        self.live_session("b")
        self.assertFalse(self.w.handle(self.created()))
        self.assertEqual(self.woken, 0)

    def test_annotation_older_than_the_task_is_not_its(self):
        self.live_session()
        self.serve("live", 5175)
        self.assertFalse(self.w.handle(self.created(timestamp=now_ms(-3600))))

    def test_finished_task_gets_nothing(self):
        self.live_session()
        self.serve("live", 5175)
        self.patch("live", state="done")
        self.assertFalse(self.w.handle(self.created()))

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


if __name__ == "__main__":
    unittest.main()
