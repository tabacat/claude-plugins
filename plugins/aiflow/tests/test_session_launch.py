"""Команда запуска сессий очереди: claude --bg и claude --resume --bg."""
from __future__ import annotations

import json
import subprocess
import unittest
from pathlib import Path
from unittest import mock

import helpers  # noqa: F401 — путь к scripts и язык
import aiflow_tools


class Launch(unittest.TestCase):
    def setUp(self):
        self.calls: list[list[str]] = []

        def fake_run(cmd, **kw):
            self.calls.append(cmd)
            return subprocess.CompletedProcess(cmd, 0, "backgrounded · abc12345", "")

        patches = [mock.patch.object(aiflow_tools, "run", fake_run),
                   mock.patch.object(aiflow_tools, "need", lambda name: name)]
        for p in patches:
            p.start()
            self.addCleanup(p.stop)
        self.claude = aiflow_tools.Claude(Path("."))

    def settings(self, cmd: list[str]) -> dict:
        return json.loads(cmd[cmd.index("--settings") + 1])

    def test_new_and_resumed_sessions_do_not_fork(self):
        # форк наследует весь контекст и модель родителя (Opus): три форка дали половину циклов задачи
        sid, _ = self.claude.launch("aiflow:worker", "worker: a", "go", model="opus")
        self.assertEqual(sid, "abc12345")
        self.claude.resume("uuid-1", "continue", model="opus")
        self.assertEqual(len(self.calls), 2)
        for cmd in self.calls:
            self.assertEqual(self.settings(cmd), {"env": {"CLAUDE_CODE_FORK_SUBAGENT": "0"}})
        self.assertEqual(self.calls[1][:3], ["claude", "--resume", "uuid-1"])


if __name__ == "__main__":
    unittest.main()
