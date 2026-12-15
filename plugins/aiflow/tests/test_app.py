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

    def test_written_launchers_have_lf_line_ends_and_compile(self):
        import tempfile
        import aiflow_mcp
        with tempfile.TemporaryDirectory() as d, unittest.mock.patch.dict(os.environ, {"AIFLOW_HOME": d}):
            for path in (svc._write_launcher(), aiflow_mcp.write_launcher()):
                data = path.read_bytes()
                self.assertNotIn(b"\r", data, path.name)
                compile(data.decode("utf-8"), path.name, "exec")


class Engine(ProjectCase):
    """Запускалка выбирает движок по правилу lib/engine.*: двоичный файл .NET, без него обёртка установки
    (только служба и ярлык) или Python."""

    EXE = "aiflow.exe" if os.name == "nt" else "aiflow"
    NO_WINDOW = 0x08000000 if os.name == "nt" else 0

    def setUp(self):
        super().setUp()
        self.cache = self.tmp / "plugins" / "cache" / "m" / "aiflow"
        self.root = self.cache / "abcdef123456"
        (self.root / "scripts").mkdir(parents=True)
        self.script = self.root / "scripts" / "aiflow.py"
        self.script.write_text("", encoding="utf-8")
        (self.root / "bin").mkdir()
        self.wrapper = self.root / "bin" / ("aiflow.cmd" if os.name == "nt" else "aiflow")
        self.wrapper.write_text("", encoding="utf-8")
        self.exe = svc.home() / "bin" / self.root.name / self.EXE
        self.text = svc.LAUNCHER.format(cache=str(self.cache), fallback="x", path="")
        p = unittest.mock.patch.dict(os.environ, {"AIFLOW_ENGINE": "dotnet"})
        p.start()
        self.addCleanup(p.stop)

    def run_launcher(self, *argv: str) -> tuple[list, int, str | None]:
        """→ (команда, флаги создания процесса, AIFLOW_PLUGIN_ROOT) — что запускалка запустила бы."""
        calls = []

        def call(cmd, **kw):
            calls.append((cmd, kw.get("creationflags", 0), os.environ.get("AIFLOW_PLUGIN_ROOT")))
            return 0
        with unittest.mock.patch("subprocess.call", call), unittest.mock.patch.object(sys, "argv", ["launcher.py", *argv]), \
                unittest.mock.patch.dict(os.environ, {}), self.assertRaises(SystemExit):
            exec(self.text, {"__name__": "__main__"})
        return calls[0]

    def test_dotnet_binary_runs_every_mode_and_only_the_terminal_keeps_its_console(self):
        self.exe.parent.mkdir(parents=True)
        self.exe.write_bytes(b"")
        for argv, args, flags in (([], ["service"], self.NO_WINDOW), (["open"], ["up", "--open"], self.NO_WINDOW),
                                  (["url", "aiflow://panel"], ["url", "aiflow://panel"], self.NO_WINDOW),
                                  (["cli", "status", "--json"], ["status", "--json"], 0)):
            self.assertEqual(self.run_launcher(*argv), ([str(self.exe), *args], flags, str(self.root)), argv)
        self.assertIn(f"(dotnet {self.exe})", (svc.home() / "service.log").read_text(encoding="utf-8"))

    def test_without_the_binary_the_wrapper_starts_the_service_and_python_the_rest(self):
        run = ["cmd", "/d", "/c", str(self.wrapper)] if os.name == "nt" else [str(self.wrapper)]
        self.assertEqual(self.run_launcher()[:2], ([*run, "service"], self.NO_WINDOW))
        self.assertEqual(self.run_launcher("open")[:2], ([*run, "up", "--open"], self.NO_WINDOW))
        python = [sys.executable, "-X", "utf8", str(self.script)]
        # адрес с & cmd разрезал бы, а команде в терминале нужны её аргументы как есть
        self.assertEqual(self.run_launcher("url", "aiflow://approve?id=a&k=t")[:2],
                         ([*python, "url", "aiflow://approve?id=a&k=t"], self.NO_WINDOW))
        self.assertEqual(self.run_launcher("cli", "status")[:2], ([*python, "status"], 0))

    def test_dotnet_engine_by_default_and_python_as_the_rollback(self):
        self.exe.parent.mkdir(parents=True)
        self.exe.write_bytes(b"")
        python = [sys.executable, "-X", "utf8", str(self.script), "service"]
        dotnet = [str(self.exe), "service"]
        for env, config, want in (("python", None, python), ("", None, dotnet), ("", {"engine": "python"}, python),
                                  ("", {"engine": "other"}, dotnet), ("", {"engine": "dotnet"}, dotnet),
                                  ("java", {"engine": "python"}, dotnet)):
            if config is not None:
                svc.write_json(svc.home() / "config.json", config)
            with unittest.mock.patch.dict(os.environ, {"AIFLOW_ENGINE": env}):
                self.assertEqual(self.run_launcher()[0], want, (env, config))

    def test_working_copy_uses_its_own_build(self):
        ns: dict = {}
        exec(self.text.split("found = ")[0], ns)
        root = self.tmp / "repo" / "plugins" / "aiflow"
        self.assertEqual(ns["binary"](root, svc.home()),
                         self.tmp / "repo" / "dotnet" / "artifacts" / "aiflow" / self.EXE)
        self.assertEqual(ns["binary"](self.root, svc.home()), self.exe)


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
