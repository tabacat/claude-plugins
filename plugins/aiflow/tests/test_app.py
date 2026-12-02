"""aiflow как приложение: команда aiflow в терминале и переход службы на новую версию плагина."""
from __future__ import annotations

import os
import subprocess
import sys
import unittest
import unittest.mock
from pathlib import Path

from helpers import ProjectCase

import aiflow_service as svc


class Cli(ProjectCase):
    def setUp(self):
        super().setUp()
        self.path = self.tmp / "bin" / ("aiflow.cmd" if os.name == "nt" else "aiflow")
        self.user_path: list = []
        for name, fake in (("cli_path", lambda: self.path),
                           ("_user_path", lambda folder, add: self.user_path.append((Path(folder), add)) or True)):
            p = unittest.mock.patch.object(svc, name, fake)
            p.start()
            self.addCleanup(p.stop)

    def test_wrapper_goes_through_the_launcher_and_is_removed(self):
        self.assertEqual(svc.install_cli(True), str(self.path))
        text = self.path.read_text(encoding="utf-8")
        self.assertIn(str(svc.home() / "launcher.py"), text)
        self.assertIn(" cli ", text)
        if os.name == "nt":
            self.assertEqual(self.user_path, [(self.path.parent, True)])
        self.assertEqual(svc.install_cli(False), str(self.path))
        self.assertFalse(self.path.exists())

    def test_someone_elses_aiflow_command_is_left_alone(self):
        self.path.parent.mkdir(parents=True)
        self.path.write_text("pip aiflow", encoding="utf-8")
        self.assertIsNone(svc.install_cli(True))
        self.assertIsNone(svc.install_cli(False))
        self.assertEqual(self.path.read_text(encoding="utf-8"), "pip aiflow")

    def test_launcher_runs_a_command_of_the_newest_plugin(self):
        launcher = svc._write_launcher()
        p = subprocess.run([sys.executable, str(launcher), "cli", "--help"], capture_output=True, timeout=60,
                           stdin=subprocess.DEVNULL)
        self.assertEqual(p.returncode, 0, p.stderr.decode("utf-8", "replace"))
        self.assertIn(b"usage", p.stdout.lower())


class Upgrade(unittest.TestCase):
    def test_newer_version_is_started_once_on_the_second_look(self):
        seen: dict = {}
        with unittest.mock.patch.object(svc, "newest_install", return_value=("999.0.0", Path("x"))):
            self.assertIsNone(svc.newer_install(seen))  # плагин мог ещё копироваться
            self.assertEqual(svc.newer_install(seen), "999.0.0")
            self.assertIsNone(svc.newer_install(seen))
        with unittest.mock.patch.object(svc, "newest_install", return_value=(svc.aiflow.VERSION, Path("x"))):
            self.assertIsNone(svc.newer_install(seen))
            self.assertEqual(seen, {})


if __name__ == "__main__":
    unittest.main()
