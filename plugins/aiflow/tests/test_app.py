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


@unittest.skipUnless(os.name == "nt", "Windows: запись Run и ярлык в «Автозагрузке»")
class Autostart(ProjectCase):
    """Автозапуск службы на Windows: запись в HKCU\\…\\Run и ярлык в «Автозагрузке». Реестр — во временном
    подключе, «Автозагрузка» — во временной папке: настоящий автозапуск тесты не трогают."""

    def setUp(self):
        super().setUp()
        import uuid
        import winreg
        self.winreg = winreg
        self.key = rf"Software\aiflow-tests\{uuid.uuid4().hex}\Run"
        winreg.CreateKey(winreg.HKEY_CURRENT_USER, self.key).Close()
        self.addCleanup(self._drop_key)
        for p in (unittest.mock.patch.object(svc, "RUN_KEY", self.key),
                  unittest.mock.patch.dict(os.environ, {"APPDATA": str(self.tmp / "appdata")})):
            p.start()
            self.addCleanup(p.stop)

    def _drop_key(self):
        parts = self.key.split("\\")
        for n in range(len(parts), 1, -1):  # Software\aiflow-tests\<id>\Run → …\<id> → Software\aiflow-tests
            try:
                self.winreg.DeleteKey(self.winreg.HKEY_CURRENT_USER, "\\".join(parts[:n]))
            except OSError:
                pass

    def saved(self) -> dict:
        return svc.read_json(svc.home() / "config.json", {}) or {}

    def test_on_writes_both_parts_and_off_removes_them(self):
        svc.autostart(True)
        self.assertIn(str(svc.home() / "launcher.py"), svc._run_value() or "")
        self.assertTrue(svc.startup_lnk().is_file())
        self.assertEqual(svc.startup_lnk().parent, self.tmp / "appdata" / "Microsoft" / "Windows" / "Start Menu"
                         / "Programs" / "Startup")
        self.assertTrue(svc.autostart_enabled())
        self.assertEqual(svc.autostart_missing(), [])
        self.assertIs(self.saved().get("autostart"), True)
        svc.autostart(False)
        self.assertIsNone(svc._run_value())
        self.assertFalse(svc.startup_lnk().exists())
        self.assertFalse(svc.autostart_enabled())
        self.assertIs(self.saved().get("autostart"), False)

    def test_service_start_restores_what_someone_removed(self):
        svc.autostart(True)
        with self.winreg.OpenKey(self.winreg.HKEY_CURRENT_USER, self.key, 0, self.winreg.KEY_SET_VALUE) as k:
            self.winreg.DeleteValue(k, "aiflow")  # так её снимала посторонняя программа при входе в систему
        svc.startup_lnk().unlink()
        note = svc.heal_autostart()
        self.assertIn("восстановлен", note)
        self.assertIsNotNone(svc._run_value())
        self.assertTrue(svc.startup_lnk().is_file())
        self.assertEqual(svc.heal_autostart(), "")  # всё на месте — менять нечего

    def test_autostart_turned_off_by_the_user_stays_off(self):
        svc.autostart(False)
        self.assertEqual(svc.heal_autostart(), "")
        self.assertFalse(svc.autostart_enabled())

    def test_never_turned_on_is_not_turned_on(self):
        self.assertEqual(svc.heal_autostart(), "")
        self.assertFalse(svc.autostart_enabled())
        self.assertNotIn("autostart", self.saved())

    def test_autostart_from_an_earlier_version_is_completed_and_remembered(self):
        with self.winreg.OpenKey(self.winreg.HKEY_CURRENT_USER, self.key, 0, self.winreg.KEY_SET_VALUE) as k:
            self.winreg.SetValueEx(k, "aiflow", 0, self.winreg.REG_SZ, "old")  # только запись Run, выбор не записан
        self.assertIn("восстановлен", svc.heal_autostart())
        self.assertTrue(svc.startup_lnk().is_file())
        self.assertIs(self.saved().get("autostart"), True)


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


class Launchers(unittest.TestCase):
    """Запускалки в ~/.aiflow выбирают самую новую установку по тому же правилу, что служба."""

    def test_launcher_picks_the_install_by_commit_installed_last(self):
        import tempfile
        with tempfile.TemporaryDirectory() as d:
            cache = Path(d) / "cache" / "m" / "aiflow"
            for name, at in (("0.2.223", None), ("bbbbbbbbbbbb", 1_800_000_000), ("aaaaaaaaaaaa", 1_800_000_600)):
                (cache / name / "scripts").mkdir(parents=True)
                (cache / name / "scripts" / "aiflow.py").write_text("", encoding="utf-8")
                if at:
                    (cache / name / ".claude-plugin").mkdir()
                    pj = cache / name / ".claude-plugin" / "plugin.json"
                    pj.write_text("{}", encoding="utf-8")
                    os.utime(pj, (at, at))
            src = svc.LAUNCHER.format(cache=str(cache), fallback="x", path="")
            head = src.split("found = ")[0]
            ns: dict = {}
            exec(head, ns)
            found = sorted(cache.glob("*/scripts/aiflow.py"), key=ns["ver"])
            self.assertEqual(found[-1].parent.parent.name, "aaaaaaaaaaaa")


def joined(*parts: str) -> str:
    return os.pathsep.join(parts)


class PathRepeats(ProjectCase):
    """PATH службы не растёт: так было — launcher.py дописывал свой PATH к унаследованному при каждом перезапуске,
    PATH дорос до 333 элементов, и cmd.exe перестал находить python."""

    def test_dedupe_keeps_the_first_of_each_entry_in_order(self):
        sep = os.pathsep
        self.assertEqual(svc.aiflow.dedupe_path(joined("/a", "/b", "", "/a", "/c", "/b", "/c")), joined("/a", "/b", "/c"))
        self.assertEqual(svc.aiflow.dedupe_path(joined("/a/", "/a", "/b")), joined("/a/", "/b"))  # косая черта в конце
        self.assertEqual(svc.aiflow.dedupe_path(""), "")
        self.assertEqual(svc.aiflow.dedupe_path(sep + sep), "")
        if os.name == "nt":
            self.assertEqual(svc.aiflow.dedupe_path(r"C:\Tools;c:\tools\;D:\x"), r"C:\Tools;D:\x")

    def test_claude_env_gives_each_entry_once(self):
        block = joined("/opt/one", "/opt/two")
        with unittest.mock.patch.dict(os.environ, {"PATH": joined(block, block, block)}):
            env = svc.aiflow.claude_env()
        self.assertEqual(next(v for k, v in env.items() if k.upper() == "PATH"), block)

    def test_launcher_path_does_not_grow_on_restarts(self):
        import ast
        import re
        inherited = joined("/opt/one", "/opt/two")
        with unittest.mock.patch.dict(os.environ, {"PATH": joined(inherited, "/opt/extra", inherited)}):
            text = svc._write_launcher().read_text(encoding="utf-8")
        self.assertEqual(text.count("/opt/one"), 1)
        ns: dict = {}
        exec(text.split("found = ")[0], ns)
        baked = ast.literal_eval(re.search(r'clean_path\((.+?) \+ os\.pathsep', text).group(1))
        first = ns["clean_path"](baked + os.pathsep + inherited)  # что получает служба при запуске
        # перезапуск: служба переписывает launcher.py своим PATH и запускается снова с тем же унаследованным
        second = ns["clean_path"](svc.aiflow.dedupe_path(first) + os.pathsep + inherited)
        self.assertEqual(first, second)
        self.assertEqual(first, joined("/opt/one", "/opt/two", "/opt/extra"))
