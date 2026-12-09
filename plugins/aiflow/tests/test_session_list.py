"""Список сессий задачи в панели: подписи пробуждений, сессии ревьюера opencode и чтение их переписки."""
import json
import os
import sqlite3
import sys
import tempfile
import types
import unittest
from pathlib import Path
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "scripts"))

import aiflow_usage  # noqa: E402
import aiflow_view  # noqa: E402


class Purpose(unittest.TestCase):
    def test_why_of_the_entry_names_the_session(self):
        self.assertEqual(str(aiflow_view.session_purpose({}, 3, {"why": "review_fix"})),
                         str(aiflow_view.wake_reasons()["review_fix"]))

    def test_first_session_has_no_label(self):
        self.assertIsNone(aiflow_view.session_purpose({}, 1, {"started_at": "2026-11-28T18:00:17+00:00"}))

    def test_old_entry_takes_the_state_it_was_woken_in(self):
        t = {"history": [{"at": "2026-11-28T18:25:00+00:00", "to": "ready"},
                         {"at": "2026-11-28T18:26:00+00:00", "to": "in_review"},
                         {"at": "2026-11-28T18:48:00+00:00", "to": "ready"}]}
        got = aiflow_view.session_purpose(t, 2, {"started_at": "2026-11-28T18:26:10+00:00"})
        self.assertEqual(str(got), str(aiflow_view.wake_reasons()["review_fix"]))


class ReviewerSessions(unittest.TestCase):
    def test_runs_are_grouped_by_session(self):
        with tempfile.TemporaryDirectory() as d:
            store = types.SimpleNamespace(runs=Path(d))
            (Path(d) / "t1").mkdir()
            runs = [{"session": "ses_a", "at": "2026-12-08T16:21:23+00:00", "kind": "plan", "model": "go/flash"},
                    {"session": "ses_b", "at": "2026-12-08T17:01:24+00:00", "model": "go/flash"},
                    {"session": "ses_b", "at": "2026-12-08T17:17:17+00:00", "model": "go/flash"}]
            (Path(d) / "t1" / "reviewer.json").write_text(json.dumps({"runs": runs}), encoding="utf-8")
            got = aiflow_view.reviewer_sessions(store, "t1")
        self.assertEqual([(s["id"], s["n"], s["rounds"], s["model"]) for s in got],
                         [("ses_a", 1, 1, "flash"), ("ses_b", 2, 2, "flash")])
        self.assertTrue(all(s["role"] == "reviewer" for s in got))


class OpencodeMessages(unittest.TestCase):
    def db(self, d: str, new: bool) -> None:
        path = Path(d) / "opencode" / "opencode.db"
        path.parent.mkdir()
        con = sqlite3.connect(path)
        if new:
            con.execute("create table session_message (id text, session_id text, type text, seq int, "
                        "time_created int, data text)")
            rows = [("user", {"text": "Review PR #1"}),
                    ("assistant", {"content": [{"type": "reasoning", "text": "hm"},
                                               {"type": "tool", "name": "execute",
                                                "state": {"input": {"code": "tools.shell({command: 'gh pr diff 1'})"}}},
                                               {"type": "text", "text": "{\"verdict\": \"ok\"}"}]}),
                    ("idle", {})]
            for i, (kind, data) in enumerate(rows):
                con.execute("insert into session_message values (?,?,?,?,?,?)",
                            (f"m{i}", "ses_x", kind, i, 1796749284988 + i, json.dumps(data)))
        else:
            con.execute("create table message (id text, session_id text, time_created int, data text)")
            con.execute("create table part (id text, message_id text, session_id text, time_created int, data text)")
            con.execute("insert into message values ('m1','ses_x',1,?)", (json.dumps({"role": "user"}),))
            con.execute("insert into message values ('m2','ses_x',2,?)", (json.dumps({"role": "assistant"}),))
            con.execute("insert into part values ('p1','m1','ses_x',1,?)", (json.dumps({"type": "text", "text": "Review"}),))
            con.execute("insert into part values ('p2','m2','ses_x',2,?)",
                        (json.dumps({"type": "tool", "tool": "bash", "state": {"input": {"command": "gh pr view 35"}}}),))
        con.commit()
        con.close()

    def read(self, new: bool):
        with tempfile.TemporaryDirectory() as d:
            self.db(d, new)
            with mock.patch.dict(os.environ, {"XDG_DATA_HOME": d}):
                return aiflow_usage.opencode_messages("ses_x")

    def test_new_format(self):
        msgs, total, found = self.read(True)
        self.assertTrue(found)
        self.assertEqual([m["who"] for m in msgs], ["user", "tool", "assistant"])
        self.assertIn("gh pr diff 1", msgs[1]["text"])
        self.assertEqual(total, 3)

    def test_old_format(self):
        msgs, _, found = self.read(False)
        self.assertTrue(found)
        self.assertEqual([(m["who"], m["text"]) for m in msgs], [("user", "Review"), ("tool", "bash: gh pr view 35")])

    def test_unknown_session(self):
        with tempfile.TemporaryDirectory() as d:
            self.db(d, True)
            with mock.patch.dict(os.environ, {"XDG_DATA_HOME": d}):
                self.assertEqual(aiflow_usage.opencode_messages("ses_none"), ([], 0, False))


class SubagentTranscript(unittest.TestCase):
    """Вызов агента в переписке сессии ведёт к журналу сабагента — и у возобновлённой сессии, чья копия истории
    ссылается на сабагента из папки прежней сессии."""

    def test_agent_call_links_to_the_subagent_log(self):
        with tempfile.TemporaryDirectory() as d:
            proj = Path(d) / "projects" / "C--repo"
            sub = proj / "s-old" / "subagents"
            sub.mkdir(parents=True)
            call = {"type": "assistant", "timestamp": "2026-12-08T16:17:00Z", "message": {"content": [
                {"type": "tool_use", "id": "toolu_1", "name": "Agent",
                 "input": {"subagent_type": "Explore", "description": "Find the HTTP path", "prompt": "where"}}]}}
            for name in ("s-old", "s-new"):  # новая сессия — копия истории прежней
                (proj / f"{name}.jsonl").write_text(json.dumps(call) + "\n", encoding="utf-8")
            (sub / "agent-a1b2c3d4.jsonl").write_text("\n".join(json.dumps(x) for x in [
                {"type": "user", "timestamp": "t", "message": {"content": "where is the HTTP path"}},
                {"type": "assistant", "timestamp": "t", "message": {"content": [
                    {"type": "tool_use", "id": "x", "name": "Grep", "input": {"pattern": "SendAsync"}},
                    {"type": "text", "text": "src/Http.cs:12"},
                    {"type": "tool_use", "id": "y", "name": "SubagentHandback", "input": {"message": "Found: Http.cs"}}]}}
            ]) + "\n", encoding="utf-8")
            (sub / "agent-a1b2c3d4.meta.json").write_text(json.dumps({"agentType": "Explore", "toolUseId": "toolu_1"}),
                                                          encoding="utf-8")
            with mock.patch.dict(os.environ, {"CLAUDE_CONFIG_DIR": d}):
                msgs, _ = aiflow_usage.transcript_messages("s-new", related=["s-old", "s-new"])
                self.assertEqual(msgs, [{"who": "tool", "at": "2026-12-08T16:17:00Z",
                                         "text": "Agent Explore: Find the HTTP path", "agent": "a1b2c3d4"}])
                said, total, found = aiflow_usage.subagent_messages("a1b2c3d4", ["s-old", "s-new"])
                self.assertTrue(found)
                self.assertEqual([m["text"] for m in said], ["where is the HTTP path", "Grep: SendAsync",
                                                             "src/Http.cs:12", "Found: Http.cs"])
                self.assertEqual(said[-1]["who"], "assistant")  # ответ сабагента — как ответ модели
                self.assertEqual(aiflow_usage.subagent_messages("../etc", ["s-old"]), ([], 0, False))


if __name__ == "__main__":
    unittest.main()
