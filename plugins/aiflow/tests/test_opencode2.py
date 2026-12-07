"""opencode 2: какой opencode зовёт aiflow, свой сервер (--standalone) и новые форматы событий."""
from __future__ import annotations

import os
import shutil
import tempfile
import unittest
from pathlib import Path
from unittest import mock

from helpers import aiflow

import aiflow_core
import review


class Pick(unittest.TestCase):
    def setUp(self):
        self.tmp = Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.tmp, True)
        self.home = self.tmp / "home"
        self.local = self.tmp / "local"
        env = {"AIFLOW_HOME": str(self.home), "LOCALAPPDATA": str(self.local)}
        p = mock.patch.dict(os.environ, env)
        p.start()
        self.addCleanup(p.stop)

    def desktop(self) -> Path:
        exe = self.local / "Programs" / "@opencode-aidesktop" / "resources" / "opencode-cli.exe"
        exe.parent.mkdir(parents=True)
        exe.write_text("")
        return exe

    def test_path_is_used_without_desktop(self):
        with mock.patch("shutil.which", return_value="/bin/opencode"):
            self.assertEqual(aiflow.opencode_exe(), "/bin/opencode")

    @unittest.skipUnless(os.name == "nt", "OpenCode Desktop ставит CLI так только в Windows")
    def test_desktop_cli_wins_over_path(self):
        # так было: в PATH стоял opencode 1.19.5 из npm и падал на базе, которую перевёл на новую схему Desktop 2.2
        exe = self.desktop()
        with mock.patch("shutil.which", return_value="C:/npm/opencode.cmd"):
            self.assertEqual(aiflow.opencode_exe(), str(exe))

    def test_explicit_path_in_the_config_wins(self):
        mine = self.tmp / "my-opencode.exe"
        mine.write_text("")
        aiflow.write_json(self.home / "config.json", {"opencode": str(mine)})
        if os.name == "nt":
            self.desktop()
        self.assertEqual(aiflow.opencode_exe(), str(mine))

    def test_private_server_only_for_opencode_2(self):
        for out, flags in (("1.19.5\n", []), ("opencode v2.2.0\n", ["--standalone"]), ("", [])):
            aiflow_core._OPENCODE_MAJOR.clear()
            done = mock.Mock(stdout=out)
            with mock.patch("subprocess.run", return_value=done):
                self.assertEqual(aiflow.opencode_private("oc"), flags, out)
        aiflow_core._OPENCODE_MAJOR.clear()


class Events(unittest.TestCase):
    def test_read_of_opencode_2_names_the_file(self):
        part = {"tool": "read", "state": {"input": {"path": "C:\\repo\\src\\app.py"}}}
        self.assertTrue(review.tool_note(part).endswith("app.py"))

    def test_error_of_opencode_2_is_shown(self):
        ev = {"type": "error", "error": {"type": "unknown", "message": 'Agent not found: "aiflow-reviewer"'}}
        why = review.reviewer_failure(mock.Mock(), "", [ev])
        self.assertIn("Agent not found", why)


if __name__ == "__main__":
    unittest.main()
