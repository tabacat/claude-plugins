"""Ограда записи: сессия задачи aiflow пишет только в своей рабочей копии и во временных папках (write_fence.py)."""
from __future__ import annotations

import io
import json
import os
import sys
import tempfile
import unittest
from pathlib import Path
from unittest import mock

from helpers import ProjectCase, aiflow

import search_guard
import write_fence


class WhereSessionsWrite(unittest.TestCase):
    def setUp(self):
        self.root = os.path.join(tempfile.gettempdir(), "..", "aiflow-fence", "repo", ".claude", "worktrees", "a")
        self.root = os.path.normpath(os.path.abspath(self.root))
        self.outside = os.path.normpath(os.path.join(self.root, "..", "..", "..", "..", "elsewhere.txt"))

    def write(self, path: str, tool: str = "Write") -> str | None:
        key = write_fence.WRITE_TOOLS[tool]
        return write_fence.offending(tool, {key: path}, self.root, self.root)

    def bash(self, command: str) -> str | None:
        return write_fence.offending("Bash", {"command": command}, self.root, self.root)

    def test_climbing_out_of_the_worktree_with_dots_is_refused(self):
        # так было: Write с путём <worktree>\..\..\..\..\..\..\..\..\tmp\placeholder создал C:\tmp\placeholder
        climb = self.root + "\\..\\..\\..\\..\\..\\..\\..\\..\\..\\..\\tmp\\placeholder"
        self.assertIsNotNone(self.write(climb))
        self.assertIsNotNone(self.write(self.outside, "Edit"))
        self.assertIsNotNone(self.write(self.outside, "NotebookEdit"))

    def test_the_worktree_and_temp_folders_are_fine(self):
        self.assertIsNone(self.write(os.path.join(self.root, "src", "a.cs")))
        self.assertIsNone(self.write("src/a.cs"))
        self.assertIsNone(self.write(os.path.join(tempfile.gettempdir(), "pr-body.md")))
        self.assertIsNone(self.write(str(Path.home() / ".claude" / "jobs" / "fb0b3669" / "tmp" / "pr-body.md")))

    def test_a_sibling_folder_with_the_same_prefix_is_outside(self):
        self.assertIsNotNone(self.write(self.root + "-other\\x.txt"))

    def test_bash_writes_outside_are_refused(self):
        out = self.outside.replace("\\", "/")
        for cmd in (f"echo x > {out}", f"echo x >>{out}", f"rm -f {out}", f"cp a.txt {out}", f"mkdir -p {out}",
                    f"cat a | tee {out}", f"sed -i 's/a/b/' {out}", f"cd {os.path.dirname(out)} && touch x",
                    "touch ../../../../../../../../x", f"dd if=a of={out}"):
            self.assertIsNotNone(self.bash(cmd), cmd)

    def test_bash_inside_temp_and_reads_are_fine(self):
        out = self.outside.replace("\\", "/")
        for cmd in ("echo x > build.log 2>&1", 'dotnet build > "$CLAUDE_JOB_DIR/tmp/build.log" 2>&1',
                    "echo x > /tmp/a.txt", "echo x > /dev/null", "rm -rf bin obj", f"cat {out}",
                    f"grep -n foo {out}", "git commit -m 'a > b'", "cat <<'EOF' > notes.md\nrm /etc/x\nEOF",
                    "cp $SRC $DST", "chmod +x scripts/run.sh", "ls 2>&1 | head"):
            self.assertIsNone(self.bash(cmd), cmd)


class Hook(ProjectCase):
    SID = "0f3c9a52-1111-4222-8333-444455556666"

    def run_hook(self, tool: str, tool_input: dict, **data) -> dict | None:
        payload = {"session_id": self.SID, "hook_event_name": "PreToolUse", "tool_name": tool,
                   "tool_input": tool_input, "cwd": str(self.wt), **data}
        out = io.BytesIO()
        with mock.patch.object(sys, "stdin", io.StringIO(json.dumps(payload))), \
                mock.patch.object(sys, "stdout", mock.Mock(buffer=out)):
            self.assertEqual(search_guard.main(), 0)
        return json.loads(out.getvalue().decode("utf-8")) if out.getvalue() else None

    def setUp(self):
        super().setUp()
        self.wt = self.root / ".claude" / "worktrees" / "a"
        aiflow.write_json(self.tmp / "home" / "guard" / f"{self.SID}.json",
                          {"project": str(self.root), "task": "a", "role": "worker", "mode": "off",
                           "explorer": "project", "root": str(self.wt)})
        # временный проект теста сам лежит во временной папке, а в неё писать можно: для теста она другая
        elsewhere = str(self.tmp / "system-temp")
        for p in (mock.patch.object(write_fence.tempfile, "gettempdir", return_value=elsewhere),
                  mock.patch.dict(os.environ, {v: elsewhere for v in write_fence.TEMP_VARS})):
            p.start()
            self.addCleanup(p.stop)

    def test_task_session_and_its_subagents_cannot_write_outside(self):
        for extra in ({}, {"agent_id": "sub1"}):
            out = self.run_hook("Write", {"file_path": str(self.root / "README.md"), "content": "x"}, **extra)
            self.assertEqual(out["hookSpecificOutput"]["permissionDecision"], "deny")
            self.assertIn("README.md", out["hookSpecificOutput"]["permissionDecisionReason"])
        self.assertIsNone(self.run_hook("Write", {"file_path": str(self.wt / "README.md"), "content": "x"}))

    def test_other_sessions_are_not_fenced(self):
        out = self.run_hook("Write", {"file_path": str(self.root / "README.md")}, session_id="ffffffff-0000-4000-8000-000000000000")
        self.assertIsNone(out)


class Registry(ProjectCase):
    def test_every_task_session_is_listed_with_its_worktree_even_with_the_search_guard_off(self):
        self.set_config(search_guard="off")
        wt = str(self.root / ".claude" / "worktrees" / "a")
        self.add("a", state="in_progress",
                 sessions={"worker": [{"id": "s1", "session_id": "1a24845c-704c-4d4d-b326-19b4e636e3d2", "cwd": wt}]})
        d = aiflow.Dispatcher(self.store, self.claude, self.gh)
        d.cfg = self.store.config()
        d.sync_search_guard(self.store.tasks())
        info = aiflow.read_json(self.tmp / "home" / "guard" / "1a24845c-704c-4d4d-b326-19b4e636e3d2.json", {})
        self.assertEqual((info["root"], info["mode"]), (wt, "off"))


if __name__ == "__main__":
    unittest.main()
