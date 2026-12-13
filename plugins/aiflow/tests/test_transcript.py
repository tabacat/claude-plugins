"""Переписка любой сессии задачи в панели — только чтение (/api/transcript)."""
from __future__ import annotations

import json
import os
import threading
import urllib.error
import urllib.request
from pathlib import Path
from unittest import mock

from helpers import ProjectCase, aiflow

import aiflow_usage

SID = "11111111-2222-3333-4444-555555555555"


def line(kind: str, content, **extra) -> str:
    return json.dumps({"type": kind, "timestamp": "2026-12-07T10:00:00Z",
                       "message": {"role": kind, "content": content}, **extra}, ensure_ascii=False)


class Transcript(ProjectCase):
    def setUp(self):
        super().setUp()
        self.claude_dir = self.root.parent / "claude-home"
        log = self.claude_dir / "projects" / "C--repo" / f"{SID}.jsonl"
        log.parent.mkdir(parents=True)
        log.write_text("\n".join([
            line("user", "aiflow task a: сделай вход"),
            line("user", "<system-reminder>служебное</system-reminder>", isMeta=True),
            line("assistant", [{"type": "thinking", "thinking": "секрет"},
                               {"type": "tool_use", "name": "Read", "input": {"file_path": "C:\\repo\\src\\app.py"}},
                               {"type": "tool_use", "name": "Bash", "input": {"command": "git status", "description": "Статус"}}]),
            line("user", [{"type": "tool_result", "content": "вывод команды"}]),
            line("assistant", [{"type": "text", "text": "Вопрос: какой провайдер?"}]),
            "не json",
            line("user", "Authelia"),
        ]) + "\n", encoding="utf-8")
        p = mock.patch.dict(os.environ, {"CLAUDE_CONFIG_DIR": str(self.claude_dir)})
        p.start()
        self.addCleanup(p.stop)

    def test_messages_without_thinking_and_tool_output(self):
        messages, total = aiflow_usage.transcript_messages(SID)
        self.assertEqual([(m["who"], m["text"]) for m in messages], [
            ("user", "aiflow task a: сделай вход"),
            ("tool", "Read: app.py"),
            ("tool", "Bash: Статус"),
            ("assistant", "Вопрос: какой провайдер?"),
            ("user", "Authelia"),
        ])
        self.assertEqual(total, 5)
        self.assertEqual(aiflow_usage.transcript_messages(SID, limit=2)[0][0]["text"], "Вопрос: какой провайдер?")
        self.assertEqual(aiflow_usage.transcript_messages("нет-такой"), ([], 0))

    def with_sessions(self) -> None:
        self.add("a")
        self.patch("a", sessions={
            "planner": [{"id": "p1", "session_id": SID, "started_at": "2026-12-07T10:00:00+00:00", "model": "opus"}],
            "worker": [{"id": "w1", "session_id": None, "started_at": "2026-12-07T11:00:00+00:00"},
                       {"id": "w2", "session_id": SID, "started_at": "2026-12-07T12:00:00+00:00"}]})

    def test_the_panel_lists_every_session_of_the_task(self):
        self.with_sessions()
        row = next(r for r in aiflow.build_state(self.store)["tasks"] if r["id"] == "a")
        # сессия без полного id (ещё не стартовала) не показывается: её журнала не найти
        self.assertEqual([(s["role"], s["n"], s["id"]) for s in row["sessions"]], [("planner", 1, "p1"), ("worker", 2, "w2")])

    def test_the_transcript_needs_the_panel_token_and_a_session_of_the_task(self):
        self.with_sessions()
        import aiflow_service as svc
        import aiflow_ui
        srv, _ = aiflow_ui.start_server(lambda: [self.store], 0, threading.Event(), service=True)
        self.addCleanup(srv.server_close)
        self.addCleanup(srv.shutdown)
        key = svc.project_key(self.store.root)
        base = f"http://127.0.0.1:{srv.server_address[1]}/api/transcript?project={key}&id=a&sid="

        def get(sid: str, token: str | None) -> tuple[int, dict]:
            req = urllib.request.Request(base + sid, headers={"X-Aiflow-Token": token} if token else {})
            try:
                with urllib.request.urlopen(req, timeout=10) as r:
                    return r.status, json.loads(r.read())
            except urllib.error.HTTPError as e:
                return e.code, json.loads(e.read() or b"{}")

        code, data = get("p1", svc.panel_token())
        self.assertEqual(code, 200)
        self.assertEqual(data["messages"][-1]["text"], "Authelia")
        self.assertEqual(get("p1", None)[0], 403)
        self.assertEqual(get("p1", "wrong")[0], 403)
        self.assertEqual(get("other", svc.panel_token())[0], 404)
        self.assertTrue(Path(aiflow_usage.transcript_path(SID) or "").is_file())

    def test_script_log_needs_the_panel_token(self):
        self.add("a")
        aiflow.write_json(self.root / ".aiflow" / "config.json", {"plan_check": "off", "after_merge": ["deploy", "notify"]})
        self.patch("a", state="merged", after_merge={"wanted": "x", "scripts": [
            {"cmd": "deploy", "status": "ok", "code": 0, "at": "x", "started": "x"},
            {"cmd": "notify", "status": "ok", "code": 0, "at": "x", "started": "x"}]})
        logs = self.store.runs / "a" / "after_merge"
        logs.mkdir(parents=True)
        (logs / "0.log").write_text("x" * 300_000 + "tail-end", encoding="utf-8")
        import aiflow_service as svc
        import aiflow_ui
        srv, _ = aiflow_ui.start_server(lambda: [self.store], 0, threading.Event(), service=True)
        self.addCleanup(srv.server_close)
        self.addCleanup(srv.shutdown)
        key = svc.project_key(self.store.root)

        def get(query: str, token: str | None) -> tuple[int, dict]:
            url = f"http://127.0.0.1:{srv.server_address[1]}/api/script_log?project={key}&id={query}"
            req = urllib.request.Request(url, headers={"X-Aiflow-Token": token} if token else {})
            try:
                with urllib.request.urlopen(req, timeout=10) as r:
                    return r.status, json.loads(r.read())
            except urllib.error.HTTPError as e:
                return e.code, json.loads(e.read() or b"{}")

        ok = "a&hook=after_merge&index="
        self.assertEqual(get(ok + "0", None)[0], 403)
        self.assertEqual(get(ok + "0", "wrong")[0], 403)
        code, data = get(ok + "0", svc.panel_token())
        self.assertEqual(code, 200)
        self.assertTrue(data["truncated"] and data["text"].endswith("tail-end"))
        self.assertEqual((len(data["text"]), data["size"], data["status"]), (200 * 1024, 300_008, "ok"))
        code, data = get(ok + "1", svc.panel_token())
        self.assertEqual((code, data["text"], data["missing"]), (200, "", True))
        self.assertEqual(get(ok + "5", svc.panel_token())[0], 404)
        self.assertEqual(get("zzz&hook=after_merge&index=0", svc.panel_token())[0], 404)
        self.assertEqual(get("a&hook=other&index=0", svc.panel_token())[0], 404)
