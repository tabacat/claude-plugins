"""Обёртки bin/: выбор движка (python или dotnet), загрузка, проверка и запуск .NET-сборки (lib/engine.sh,
lib/engine.cmd), и строка движка в aiflow doctor.

Обёртки запускаются по-настоящему: поддельный кэш плагинов во временной папке, поддельный AIFLOW_HOME и
поддельный релиз build-<sha> на локальном HTTP-сервере (каждый файл отвечает 302 на настоящий, как GitHub).
Поддельная .NET-сборка: на Linux и macOS — sh-скрипт, на Windows — копия findstr.exe (скрипт не может быть
aiflow.exe): `aiflow /v zzz` печатает свой stdin, так видно и аргументы, и вход.
"""
from __future__ import annotations

import hashlib
import http.server
import io
import json
import os
import platform
import shutil
import subprocess
import tarfile
import tempfile
import threading
import time
import unittest
import unittest.mock
import zipfile
from pathlib import Path

from helpers import ProjectCase

import aiflow

PLUGIN = Path(__file__).resolve().parent.parent
WINDOWS = os.name == "nt"
OLD = "0123456789ab"
NEW = "abcdef012345"
STDIN = "hello-stdin\n"
DOTNET_ARGS = ["/v", "zzz"] if WINDOWS else ["a1", "b2"]
EXE = "aiflow.exe" if WINDOWS else "aiflow"


def current_rid() -> str | None:
    if WINDOWS:
        return "win-x64"
    system, machine = platform.system(), platform.machine().lower()
    if system == "Linux":
        return {"x86_64": "linux-x64", "amd64": "linux-x64", "aarch64": "linux-arm64", "arm64": "linux-arm64"}.get(machine)
    return None


RID = current_rid()
ASSET = f"aiflow-{RID}.zip" if WINDOWS else f"aiflow-{RID}.tar.gz"


def git_for_windows() -> Path | None:
    """Папка Git for Windows: его bash, coreutils и curl. Не bash из System32 (WSL)."""
    git = shutil.which("git")
    candidates = [Path(git).resolve().parent] if git else []
    candidates.append(Path(os.environ.get("ProgramFiles", r"C:\Program Files")) / "Git" / "cmd")
    for start in candidates:
        for folder in (start, *start.parents):
            if (folder / "usr" / "bin" / "bash.exe").is_file():
                return folder
    return None


GIT = git_for_windows() if WINDOWS else None
if WINDOWS:
    SH = str(GIT / "usr" / "bin" / "bash.exe") if GIT else None
    POSIX_PATHS = [str(GIT / "usr" / "bin"), str(GIT / "mingw64" / "bin")] if GIT else []
else:
    SH = shutil.which("sh")
    POSIX_PATHS = []


def fake_binary() -> bytes:
    if WINDOWS:
        return (Path(os.environ.get("SystemRoot", r"C:\Windows")) / "System32" / "findstr.exe").read_bytes()
    return b'#!/bin/sh\necho "dotnet $*"\necho "root=$AIFLOW_PLUGIN_ROOT"\ncat\n'


def archive_bytes() -> bytes:
    buf = io.BytesIO()
    if WINDOWS:
        with zipfile.ZipFile(buf, "w") as z:
            z.writestr(EXE, fake_binary())
    else:
        data = fake_binary()
        with tarfile.open(fileobj=buf, mode="w:gz") as t:
            info = tarfile.TarInfo(EXE)
            info.size, info.mode = len(data), 0o755
            t.addfile(info, io.BytesIO(data))
    return buf.getvalue()


STUB_CLI = """import os, sys
from pathlib import Path
data = sys.stdin.read()
print("python", Path(__file__).resolve().parent.parent.name, " ".join(sys.argv[1:]),
      "dotnet_bin=" + os.environ.get("AIFLOW_DOTNET_BIN", ""))
print(data, end="")
"""
STUB_HOOK = """import sys
from pathlib import Path
sys.stdin.read()
print("python-hook", Path(__file__).name)
"""


# The fake binary on Windows is findstr: `aiflow doctor` prints the lines of stdin that contain "doctor".
DOCTOR_STDIN = "doctor-stdin\n"


def assert_doctor_ran_the_binary(case: unittest.TestCase, p: subprocess.CompletedProcess) -> None:
    """aiflow doctor under dotnet runs the .NET binary like any other command: no Python, no AIFLOW_DOTNET_BIN."""
    out = p.stdout.decode("utf-8", "replace")
    case.assertEqual(p.returncode, 0, p.stderr.decode("utf-8", "replace"))
    case.assertNotIn("python", out)
    case.assertIn("doctor-stdin", out)
    if not WINDOWS:
        case.assertIn("dotnet doctor", out)


class Release:
    """Поддельные релизы: GET /build-<sha>/<файл> — 302 на /files/…, оттуда файл; чего нет — 404."""

    def __init__(self, folder: Path):
        self.folder = folder
        self.hits: list[str] = []
        release = self

        class Handler(http.server.BaseHTTPRequestHandler):
            def do_GET(self):
                path = self.path.split("?")[0]
                if path.startswith("/files/"):
                    file = release.folder / path[len("/files/"):]
                    if file.is_file():
                        data = file.read_bytes()
                        self.send_response(200)
                        self.send_header("Content-Length", str(len(data)))
                        self.end_headers()
                        self.wfile.write(data)
                        return
                elif (release.folder / path.lstrip("/")).is_file():
                    release.hits.append(path)
                    self.send_response(302)
                    self.send_header("Location", "/files" + path)
                    self.send_header("Content-Length", "0")
                    self.end_headers()
                    return
                else:
                    release.hits.append(path)
                self.send_response(404)
                self.send_header("Content-Length", "0")
                self.end_headers()

            def log_message(self, *args):
                pass

        self.server = http.server.ThreadingHTTPServer(("127.0.0.1", 0), Handler)
        self.url = f"http://127.0.0.1:{self.server.server_address[1]}"
        threading.Thread(target=self.server.serve_forever, daemon=True).start()

    def close(self):
        self.server.shutdown()
        self.server.server_close()

    def publish(self, sha: str, good_sum: bool = True) -> None:
        folder = self.folder / f"build-{sha}"
        folder.mkdir(parents=True, exist_ok=True)
        data = archive_bytes()
        (folder / ASSET).write_bytes(data)
        digest = hashlib.sha256(data).hexdigest() if good_sum else "0" * 64
        (folder / "SHA256SUMS").write_text(f"{'1' * 64}  aiflow-other.tar.gz\n{digest}  {ASSET}\n", encoding="utf-8")


class WrapperCase(unittest.TestCase):
    """Кэш плагинов с двумя установками (OLD старее NEW по времени plugin.json), пустой AIFLOW_HOME, сервер релизов."""

    def setUp(self):
        if RID is None:
            self.skipTest(f"no .NET release for {platform.system()} {platform.machine()}")
        self.tmp = Path(tempfile.mkdtemp(prefix="aiflow-wrap-"))
        self.addCleanup(shutil.rmtree, self.tmp, ignore_errors=True)
        self.cache = self.tmp / "claude" / "plugins" / "cache" / "m" / "aiflow"
        self.home = self.tmp / "home"
        self.home.mkdir()
        now = time.time()
        self.old = self.install(self.cache / OLD, now - 1000)
        self.new = self.install(self.cache / NEW, now)
        self.release = Release(self.tmp / "releases")
        self.addCleanup(self.release.close)
        self.cwd = self.tmp / "cwd"
        self.cwd.mkdir()

    @staticmethod
    def install(root: Path, mtime: float | None = None) -> Path:
        shutil.copytree(PLUGIN / "bin", root / "bin")
        shutil.copytree(PLUGIN / "lib", root / "lib")
        (root / "scripts").mkdir(parents=True)
        (root / "scripts" / "aiflow.py").write_text(STUB_CLI, encoding="utf-8")
        for hook in ("search_guard.py", "prompt_hook.py", "inbox_hook.py"):
            (root / "scripts" / hook).write_text(STUB_HOOK, encoding="utf-8")
        manifest = root / ".claude-plugin" / "plugin.json"
        manifest.parent.mkdir()
        manifest.write_text('{"name": "aiflow"}', encoding="utf-8")
        if mtime is not None:
            os.utime(manifest, (mtime, mtime))
        return root

    def env(self, **extra) -> dict:
        env = {k: v for k, v in os.environ.items() if k not in ("AIFLOW_ENGINE", "AIFLOW_DOTNET_BIN", "AIFLOW_PLUGIN_ROOT")}
        env.update(AIFLOW_HOME=str(self.home), AIFLOW_LANG="en", AIFLOW_RELEASE_URL=self.release.url,
                   NO_PROXY="127.0.0.1", no_proxy="127.0.0.1", MSYS_NO_PATHCONV="1", MSYS2_ARG_CONV_EXCL="*")
        if POSIX_PATHS:
            env["PATH"] = os.pathsep.join(POSIX_PATHS + [env.get("PATH", "")])
        env.update(extra)
        return env

    def config(self, **values) -> None:
        (self.home / "config.json").write_text(json.dumps(values, indent=2), encoding="utf-8")

    def run_cmd(self, cmd: list, env: dict, input: str = STDIN, cwd: Path | None = None) -> subprocess.CompletedProcess:
        return subprocess.run(cmd, input=input.encode(), capture_output=True, env=env, cwd=str(cwd or self.cwd), timeout=120)

    @staticmethod
    def out(p: subprocess.CompletedProcess) -> str:
        return p.stdout.decode("utf-8", "replace").replace("\r\n", "\n")

    @staticmethod
    def err(p: subprocess.CompletedProcess) -> str:
        return p.stderr.decode("utf-8", "replace")

    def assert_python(self, p, version: str = NEW, args: str = "") -> None:
        self.assertEqual(p.returncode, 0, self.err(p))
        self.assertTrue(self.out(p).startswith(f"python {version} {args}"), self.out(p) + self.err(p))

    def assert_dotnet(self, p, root: Path | None = None) -> None:
        self.assertEqual(p.returncode, 0, self.err(p))
        out = self.out(p)
        self.assertNotIn("python", out)
        self.assertIn("hello-stdin", out)
        if not WINDOWS:
            self.assertIn("dotnet a1 b2", out)
            self.assertIn(f"root={(root or self.new).resolve()}", out)

    def installed(self, sha: str = NEW) -> Path:
        return self.home / "bin" / sha / EXE

    def leftovers(self) -> list:
        return [p.name for p in (self.home / "bin").glob(".tmp-*")] if (self.home / "bin").is_dir() else []


@unittest.skipUnless(SH, "no POSIX sh (on Windows: Git for Windows)")
class ShWrappers(WrapperCase):
    def sh(self, wrapper: str, *args, root: Path | None = None, **kw) -> subprocess.CompletedProcess:
        env = kw.pop("env", None) or self.env()
        path = (root or self.new) / "bin" / wrapper
        return self.run_cmd([SH, path.as_posix(), *args], env, **kw)

    def test_default_runs_dotnet_and_python_is_the_rollback(self):
        self.release.publish(NEW)
        self.assert_dotnet(self.sh("aiflow", *DOTNET_ARGS))
        self.config(lang="ru")
        self.assert_dotnet(self.sh("aiflow", *DOTNET_ARGS))
        hits = len(self.release.hits)
        self.config(engine="python")
        self.assert_python(self.sh("aiflow", "status", "-x"), args="status -x")
        self.config(engine="dotnet")
        self.assert_python(self.sh("aiflow", "status", env=self.env(AIFLOW_ENGINE="python")), args="status")
        self.assertEqual(len(self.release.hits), hits)

    def test_config_selects_the_engine_and_the_variable_beats_it(self):
        self.release.publish(NEW)
        self.config(engine="python")
        self.assert_python(self.sh("aiflow", "status"), args="status")
        self.assert_dotnet(self.sh("aiflow", *DOTNET_ARGS, env=self.env(AIFLOW_ENGINE="dotnet")))
        self.config(engine="dotnet")
        self.assert_dotnet(self.sh("aiflow", *DOTNET_ARGS))

    def test_unknown_engine_runs_dotnet_with_a_message(self):
        self.release.publish(NEW)
        p = self.sh("aiflow", *DOTNET_ARGS, env=self.env(AIFLOW_ENGINE="java"))
        self.assert_dotnet(p)
        self.assertIn('aiflow: unknown engine "java", using dotnet', self.err(p))
        self.config(lang="ru")
        p = self.sh("aiflow", *DOTNET_ARGS, env=self.env(AIFLOW_LANG="", AIFLOW_ENGINE="java"))
        self.assertIn('aiflow: неизвестный движок "java", работает dotnet', self.err(p))

    def test_download_checks_and_runs_the_binary_once_downloaded(self):
        self.release.publish(NEW)
        env = self.env(AIFLOW_ENGINE="dotnet")
        self.assert_dotnet(self.sh("aiflow", *DOTNET_ARGS, env=env))
        self.assertEqual(sorted(self.release.hits), sorted([f"/build-{NEW}/SHA256SUMS", f"/build-{NEW}/{ASSET}"]))
        self.assertTrue(self.installed().is_file())
        self.assertEqual(self.leftovers(), [])
        self.assert_dotnet(self.sh("aiflow", *DOTNET_ARGS, env=env))
        self.assertEqual(len(self.release.hits), 2)

    def test_wrong_checksum_runs_python_and_waits_before_the_next_try(self):
        self.release.publish(NEW, good_sum=False)
        env = self.env(AIFLOW_ENGINE="dotnet")
        p = self.sh("aiflow", "status", env=env)
        self.assert_python(p, args="status")
        self.assertIn(f"aiflow: checksum mismatch for {ASSET}, using Python", self.err(p))
        self.assertFalse((self.home / "bin" / NEW).exists())
        self.assertTrue((self.home / "bin" / f"{NEW}.failed").is_file())
        self.assertEqual(self.leftovers(), [])
        hits = len(self.release.hits)
        p = self.sh("aiflow", "status", env=env)
        self.assert_python(p, args="status")
        self.assertIn(f"aiflow: no .NET binary for {NEW}, using Python", self.err(p))
        self.assertEqual(len(self.release.hits), hits)
        # The marker older than 10 minutes: a new try, and a good release is taken.
        old = time.time() - 11 * 60
        os.utime(self.home / "bin" / f"{NEW}.failed", (old, old))
        self.release.publish(NEW)
        self.assert_dotnet(self.sh("aiflow", *DOTNET_ARGS, env=env))
        self.assertFalse((self.home / "bin" / f"{NEW}.failed").exists())

    def test_missing_release_runs_python(self):
        p = self.sh("aiflow", "status", env=self.env(AIFLOW_ENGINE="dotnet"))
        self.assert_python(p, args="status")
        self.assertIn(f"aiflow: download failed {self.release.url}/build-{NEW}/", self.err(p))
        self.assertFalse((self.home / "bin" / NEW).exists())

    def test_a_folder_name_that_is_no_sha_has_no_release(self):
        root = self.install(self.tmp / "claude" / "plugins" / "cache" / "x" / "aiflow" / "1.2.3")
        p = self.sh("aiflow", "status", root=root, env=self.env(AIFLOW_ENGINE="dotnet"))
        self.assert_python(p, version="1.2.3", args="status")
        self.assertIn("aiflow: no .NET binary for 1.2.3, using Python", self.err(p))
        self.assertEqual(self.release.hits, [])

    def test_newest_install_wins_for_both_engines(self):
        self.release.publish(NEW)
        self.release.publish(OLD)
        self.assert_python(self.sh("aiflow", "status", root=self.old, env=self.env(AIFLOW_ENGINE="python")), version=NEW, args="status")
        self.assert_dotnet(self.sh("aiflow", *DOTNET_ARGS, root=self.old, env=self.env(AIFLOW_ENGINE="dotnet")))
        self.assertTrue(self.installed(NEW).is_file())
        self.assertFalse((self.home / "bin" / OLD).exists())
        later = time.time() + 100
        os.utime(self.old / ".claude-plugin" / "plugin.json", (later, later))
        self.assert_python(self.sh("aiflow", "status", root=self.new, env=self.env(AIFLOW_ENGINE="python")), version=OLD, args="status")
        self.assert_dotnet(self.sh("aiflow", *DOTNET_ARGS, root=self.new, env=self.env(AIFLOW_ENGINE="dotnet")), root=self.old)
        self.assertTrue(self.installed(OLD).is_file())

    def test_hooks_exit_at_once_with_nothing_to_do(self):
        self.release.publish(NEW)
        (self.home / "guard").mkdir()
        env = self.env(AIFLOW_ENGINE="dotnet")
        for hook in ("aiflow-guard", "aiflow-prompt", "aiflow-inbox"):
            p = self.sh(hook, env=env, input='{"tool_name": "Bash"}')
            self.assertEqual((p.returncode, self.out(p), self.err(p)), (0, "", ""), hook)
        self.assertEqual(self.release.hits, [])
        self.assertFalse((self.home / "bin").exists())

    def test_hooks_run_python_and_never_fail(self):
        (self.home / "guard").mkdir()
        (self.home / "guard" / "t").write_text("x", encoding="utf-8")
        (self.home / "inbox").mkdir()
        (self.home / "inbox" / "t").write_text("x", encoding="utf-8")
        (self.cwd / ".aiflow").mkdir()
        (self.cwd / ".aiflow" / "config.json").write_text("{}", encoding="utf-8")
        for hook, script in (("aiflow-guard", "search_guard.py"), ("aiflow-prompt", "prompt_hook.py"),
                             ("aiflow-inbox", "inbox_hook.py")):
            p = self.sh(hook, env=self.env(AIFLOW_ENGINE="python"))
            self.assertEqual((p.returncode, self.out(p).strip()), (0, f"python-hook {script}"), self.err(p))
        # The dotnet engine, no release and no Python: the hooks still exit 0, the CLI says Python is missing.
        env = self.env(AIFLOW_ENGINE="dotnet", PATH=self.tools_without_python())
        for hook in ("aiflow-guard", "aiflow-prompt", "aiflow-inbox"):
            p = self.sh(hook, env=env)
            self.assertEqual((p.returncode, self.out(p)), (0, ""), hook + self.err(p))
        p = self.sh("aiflow", "status", env=env)
        self.assertEqual(p.returncode, 127, self.err(p))

    def tools_without_python(self) -> str:
        if WINDOWS:
            return os.pathsep.join(POSIX_PATHS)
        folder = self.tmp / "tools"
        folder.mkdir()
        for tool in ("sh", "dirname", "ls", "head", "sed", "cat", "find", "curl", "sha256sum", "shasum", "openssl",
                     "tar", "gzip", "mkdir", "mv", "rm", "chmod", "touch", "uname", "awk"):
            found = shutil.which(tool)
            if found:
                (folder / tool).symlink_to(found)
        return str(folder)

    def test_working_copy_runs_the_local_build(self):
        repo = self.tmp / "wc"
        root = self.install(repo / "plugins" / "aiflow")
        (repo / "dotnet" / "src" / "Aiflow").mkdir(parents=True)
        env = self.env(AIFLOW_ENGINE="dotnet")
        p = self.sh("aiflow", "status", root=root, env=env)
        self.assert_python(p, version="aiflow", args="status")
        self.assertIn(f"dotnet publish src/Aiflow -c Release -r {RID} -o artifacts/aiflow", self.err(p))
        build = repo / "dotnet" / "artifacts" / "aiflow" / EXE
        build.parent.mkdir(parents=True)
        build.write_bytes(fake_binary())
        build.chmod(0o755)
        self.assert_dotnet(self.sh("aiflow", *DOTNET_ARGS, root=root, env=env), root=root)
        self.assertEqual(self.release.hits, [])

    def test_doctor_runs_the_binary_like_any_command(self):
        self.release.publish(NEW)
        p = self.sh("aiflow", "doctor", env=self.env(AIFLOW_ENGINE="dotnet"), input=DOCTOR_STDIN)
        assert_doctor_ran_the_binary(self, p)
        # No binary to be had (no release of OLD, another home): Python runs, a stale AIFLOW_DOTNET_BIN is not passed on.
        (self.tmp / "home2").mkdir()
        later = time.time() + 100
        os.utime(self.old / ".claude-plugin" / "plugin.json", (later, later))
        p = self.sh("aiflow", "doctor", env=self.env(AIFLOW_ENGINE="dotnet", AIFLOW_DOTNET_BIN="x",
                                                     AIFLOW_HOME=str(self.tmp / "home2")))
        self.assert_python(p, version=OLD, args="doctor")
        self.assertIn("dotnet_bin=\n", self.out(p))


@unittest.skipUnless(WINDOWS, "aiflow.cmd: Windows only")
class CmdWrapper(WrapperCase):
    def cmd(self, *args, root: Path | None = None, env: dict | None = None, **kw) -> subprocess.CompletedProcess:
        return self.run_cmd([str((root or self.new) / "bin" / "aiflow.cmd"), *args], env or self.env(), **kw)

    def test_default_runs_dotnet_and_python_is_the_rollback(self):
        self.release.publish(NEW)
        self.assert_dotnet(self.cmd(*DOTNET_ARGS))
        hits = len(self.release.hits)
        self.config(engine="python")
        self.assert_python(self.cmd("status", "-x"), args="status -x")
        self.config(engine="dotnet")
        self.assert_python(self.cmd("status", env=self.env(AIFLOW_ENGINE="python")), args="status")
        self.assertEqual(len(self.release.hits), hits)

    def test_config_selects_the_engine_and_the_variable_beats_it(self):
        self.release.publish(NEW)
        self.config(engine="python", lang="en")
        self.assert_python(self.cmd("status"), args="status")
        self.assert_dotnet(self.cmd(*DOTNET_ARGS, env=self.env(AIFLOW_ENGINE="dotnet")))
        self.config(engine="dotnet")
        self.assert_dotnet(self.cmd(*DOTNET_ARGS))

    def test_unknown_engine_runs_dotnet_with_a_message(self):
        self.release.publish(NEW)
        self.config(engine="java")
        p = self.cmd(*DOTNET_ARGS)
        self.assert_dotnet(p)
        self.assertIn('aiflow: unknown engine "java", using dotnet', self.err(p))

    def test_download_checks_and_runs_the_binary_once_downloaded(self):
        self.release.publish(NEW)
        env = self.env(AIFLOW_ENGINE="dotnet")
        self.assert_dotnet(self.cmd(*DOTNET_ARGS, env=env))
        self.assertEqual(len(self.release.hits), 2)
        self.assertTrue(self.installed().is_file())
        self.assertEqual(self.leftovers(), [])
        self.assert_dotnet(self.cmd(*DOTNET_ARGS, env=env))
        self.assertEqual(len(self.release.hits), 2)

    def test_exit_code_passes_through(self):
        (self.new / "scripts" / "aiflow.py").write_text("import sys\nsys.exit(3)\n", encoding="utf-8")
        self.assertEqual(self.cmd("status", env=self.env(AIFLOW_ENGINE="python")).returncode, 3)

    def test_wrong_checksum_runs_python_and_waits_before_the_next_try(self):
        self.release.publish(NEW, good_sum=False)
        env = self.env(AIFLOW_ENGINE="dotnet")
        p = self.cmd("status", env=env)
        self.assert_python(p, args="status")
        self.assertIn(f"aiflow: checksum mismatch for {ASSET}, using Python", self.err(p))
        self.assertFalse((self.home / "bin" / NEW).exists())
        self.assertTrue((self.home / "bin" / f"{NEW}.failed").is_file())
        self.assertEqual(self.leftovers(), [])
        hits = len(self.release.hits)
        p = self.cmd("status", env=env)
        self.assert_python(p, args="status")
        self.assertIn(f"aiflow: no .NET binary for {NEW}, using Python", self.err(p))
        self.assertEqual(len(self.release.hits), hits)

    def test_missing_release_runs_python(self):
        p = self.cmd("status", env=self.env(AIFLOW_ENGINE="dotnet"))
        self.assert_python(p, args="status")
        self.assertIn(f"aiflow: download failed {self.release.url}/build-{NEW}/", self.err(p))
        self.assertFalse((self.home / "bin" / NEW).exists())

    def test_working_copy_runs_the_local_build(self):
        repo = self.tmp / "wc"
        root = self.install(repo / "plugins" / "aiflow")
        (repo / "dotnet" / "src" / "Aiflow").mkdir(parents=True)
        env = self.env(AIFLOW_ENGINE="dotnet")
        p = self.cmd("status", root=root, env=env)
        self.assert_python(p, version="aiflow", args="status")
        self.assertIn("dotnet publish src/Aiflow -c Release -r win-x64 -o artifacts/aiflow", self.err(p))
        build = repo / "dotnet" / "artifacts" / "aiflow" / EXE
        build.parent.mkdir(parents=True)
        build.write_bytes(fake_binary())
        self.assert_dotnet(self.cmd(*DOTNET_ARGS, root=root, env=env))
        self.assertEqual(self.release.hits, [])

    def test_doctor_runs_the_binary_like_any_command(self):
        self.release.publish(NEW)
        p = self.cmd("doctor", env=self.env(AIFLOW_ENGINE="dotnet"), input=DOCTOR_STDIN)
        assert_doctor_ran_the_binary(self, p)
        # No binary to be had (no release, another home): Python runs, a stale AIFLOW_DOTNET_BIN is not passed on.
        (self.tmp / "home2").mkdir()
        p = self.cmd("doctor", env=self.env(AIFLOW_ENGINE="dotnet", AIFLOW_DOTNET_BIN="x", AIFLOW_HOME=str(self.tmp / "home2"),
                                            AIFLOW_RELEASE_URL=self.release.url + "/none"))
        self.assert_python(p, args="doctor")
        self.assertIn("dotnet_bin=\n", self.out(p))


class DoctorEngineLine(ProjectCase):
    """Строка движка в aiflow doctor: python; dotnet со сборкой (её версия); dotnet без сборки."""

    def setUp(self):
        super().setUp()
        env = unittest.mock.patch.dict(os.environ)
        env.start()
        self.addCleanup(env.stop)
        for key in ("AIFLOW_ENGINE", "AIFLOW_DOTNET_BIN"):
            os.environ.pop(key, None)

    def fake_build(self) -> Path:
        """Печатает «aiflow <AIFLOW_PLUGIN_ROOT>»: видно, что корень плагина ей передан."""
        if WINDOWS:
            path = self.tmp / "fake.cmd"
            path.write_text("@echo aiflow %AIFLOW_PLUGIN_ROOT%\r\n", encoding="utf-8")
        else:
            path = self.tmp / "fake"
            path.write_text('#!/bin/sh\necho "aiflow $AIFLOW_PLUGIN_ROOT"\n', encoding="utf-8")
            path.chmod(0o755)
        return path

    def test_python(self):
        os.environ["AIFLOW_ENGINE"] = "python"
        self.assertEqual(aiflow.engine_check(), (True, "✓ движок: python"))
        os.environ["AIFLOW_LANG"] = "en"
        self.assertEqual(aiflow.engine_check(), (True, "✓ engine: python"))

    def test_a_missing_or_unknown_setting_is_dotnet(self):
        os.environ["AIFLOW_DOTNET_BIN"] = str(self.tmp / "missing")
        os.environ["AIFLOW_LANG"] = "en"
        self.assertEqual(aiflow.engine(), "dotnet")
        self.assertFalse(aiflow.engine_check()[0])
        os.environ["AIFLOW_ENGINE"] = "java"
        self.assertEqual(aiflow.engine(), "dotnet")
        self.assertFalse(aiflow.engine_check()[0])

    def test_dotnet_with_the_binary(self):
        path = self.fake_build()
        os.environ.update(AIFLOW_ENGINE="dotnet", AIFLOW_DOTNET_BIN=str(path))
        self.assertEqual(aiflow.engine_check(), (True, f"✓ движок: dotnet — {path} (aiflow {aiflow.PLUGIN_ROOT})"))
        os.environ["AIFLOW_LANG"] = "en"
        self.assertEqual(aiflow.engine_check(), (True, f"✓ engine: dotnet — {path} (aiflow {aiflow.PLUGIN_ROOT})"))

    def test_dotnet_from_the_config_without_the_binary(self):
        (self.tmp / "home").mkdir(exist_ok=True)
        (self.tmp / "home" / "config.json").write_text('{"engine": "dotnet"}', encoding="utf-8")
        os.environ["AIFLOW_DOTNET_BIN"] = str(self.tmp / "missing")
        expected = aiflow.dotnet_expected()
        self.assertEqual(aiflow.engine_check(), (False, f"✗ движок: dotnet — нет {expected}, работает Python"))
        os.environ["AIFLOW_LANG"] = "en"
        self.assertEqual(aiflow.engine_check(), (False, f"✗ engine: dotnet — {expected} not found, running Python"))
        os.environ["AIFLOW_ENGINE"] = "python"
        self.assertEqual(aiflow.engine_check(), (True, "✓ engine: python"))

    def test_expected_binary(self):
        exe = "aiflow.exe" if WINDOWS else "aiflow"
        install = self.tmp / "plugins" / "cache" / "m" / "aiflow" / NEW
        self.assertEqual(aiflow.dotnet_expected(install), self.tmp / "home" / "bin" / NEW / exe)
        repo = self.tmp / "wc"
        (repo / "dotnet" / "src" / "Aiflow").mkdir(parents=True)
        self.assertEqual(aiflow.dotnet_expected(repo / "plugins" / "aiflow"),
                         repo / "dotnet" / "artifacts" / "aiflow" / exe)

    def test_doctor_prints_the_line_but_the_hook_does_not(self):
        os.environ["AIFLOW_ENGINE"] = "python"
        lines = [m for _, m in aiflow.doctor_checks(None, quick=True, with_engine=True)]
        self.assertEqual(lines[1], "✓ движок: python")
        self.assertFalse(any("движок" in m for _, m in aiflow.doctor_checks(None, quick=True)))


if __name__ == "__main__":
    unittest.main()
