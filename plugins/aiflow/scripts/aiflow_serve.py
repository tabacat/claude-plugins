"""Долгие процессы задачи: dev-сервер, storybook, мок API — `aiflow serve`.

Сессия не может держать такой процесс сама. Фоновая команда Bash, которая долго молчит, для очереди —
зависшая (Dispatcher.hung_background), и сессию останавливают вместе с ней. Простаивающую сессию останавливает и
supervisor Claude Code. Поэтому процесс запускается отдельно от сессии, записывается в .aiflow/<id>/serve.json,
и за ним следит служба: перезапускает упавший и гасит все, когда задача закончилась.
"""
from __future__ import annotations

import os
import socket
import subprocess
import time
from pathlib import Path
from typing import Any

from aiflow_core import AiflowError, L, NO_WINDOW, age_minutes, iso, owner_alive, read_json, write_json
from aiflow_store import FileLock, Store

PORT_FIRST, PORT_LAST = 5173, 5299  # где искать свободный порт: от порта vite по умолчанию
RESTARTS_MAX = 3  # столько раз служба перезапускает упавший процесс, потом говорит о нём человеку
NAME_OK = set("abcdefghijklmnopqrstuvwxyz0123456789-_")


def serve_path(store: Store, tid: str) -> Path:
    return store.runs / tid / "serve.json"


def entries(store: Store, tid: str) -> dict[str, dict]:
    data = read_json(serve_path(store, tid), {}) or {}
    return {k: v for k, v in data.items() if isinstance(v, dict)}


def _lock(store: Store, tid: str) -> FileLock:
    (store.runs / tid).mkdir(parents=True, exist_ok=True)
    lock = FileLock(store.runs / tid / "serve.lock", stale_minutes=5)
    if not lock.acquire(wait_seconds=30):
        raise AiflowError(L("serve.json занят другим процессом дольше 30 с", "serve.json is busy for more than 30 s"))
    return lock


def alive(entry: dict) -> bool:
    return bool(owner_alive({"pid": entry.get("pid"), "at": entry.get("at")}))


def port_open(port: int) -> bool:
    """Кто-то слушает порт на этой машине. Проверяем оба адреса: node 17+ слушает «localhost» на ::1."""
    for family, host in ((socket.AF_INET, "127.0.0.1"), (socket.AF_INET6, "::1")):
        try:
            with socket.socket(family, socket.SOCK_STREAM) as s:
                s.settimeout(0.3)
                if s.connect_ex((host, port)) == 0:
                    return True
        except OSError:
            continue
    return False


def port_free(port: int) -> bool:
    if port_open(port):
        return False
    try:
        with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as s:
            s.bind(("127.0.0.1", port))
    except OSError:
        return False
    return True


def taken_ports(store: Store) -> set[int]:
    """Порты, записанные за процессами задач проекта: процесс может ещё не открыть свой порт."""
    out = set()
    for f in store.runs.glob("*/serve.json"):
        for e in (read_json(f, {}) or {}).values():
            if isinstance(e, dict) and e.get("port") and alive(e):
                out.add(int(e["port"]))
    return out


def free_port(store: Store) -> int:
    taken = taken_ports(store)
    for port in range(PORT_FIRST, PORT_LAST + 1):
        if port not in taken and port_free(port):
            return port
    raise AiflowError(L(f"нет свободного порта в {PORT_FIRST}–{PORT_LAST}", f"no free port in {PORT_FIRST}-{PORT_LAST}"))


def spawn(command: str, cwd: str, port: int, log: Path) -> int:
    """Запустить команду через оболочку, отдельно от вызвавшей сессии: свой процесс и группа процессов. В Windows
    сначала пробуем выйти и из задания (job) сессии — иначе её остановка убьёт и сервер; если задание выход не
    разрешает, служба перезапустит процесс сама (check)."""
    log.parent.mkdir(parents=True, exist_ok=True)
    env = dict(os.environ, PORT=str(port), PYTHONUTF8="1", BROWSER="none")
    with open(log, "ab") as out:
        out.write(f"\n{iso()} $ {command}\n".encode("utf-8"))
        out.flush()
        kw: dict[str, Any] = dict(shell=True, cwd=cwd, stdin=subprocess.DEVNULL, stdout=out, stderr=out, env=env)
        if os.name == "nt":
            base = 0x08000000 | 0x00000200  # CREATE_NO_WINDOW | CREATE_NEW_PROCESS_GROUP
            try:
                return subprocess.Popen(command, creationflags=base | 0x01000000, **kw).pid  # CREATE_BREAKAWAY_FROM_JOB
            except OSError:
                return subprocess.Popen(command, creationflags=base, **kw).pid
        return subprocess.Popen(command, start_new_session=True, **kw).pid


def port_pids(port: int) -> set[int]:
    """Кто слушает порт (Windows, netstat): потомок, переживший свою оболочку, держит порт сам."""
    if os.name != "nt":
        return set()
    try:
        out = subprocess.run(["netstat", "-ano", "-p", "TCP"], capture_output=True, text=True, timeout=15,
                             **NO_WINDOW).stdout
        out += subprocess.run(["netstat", "-ano", "-p", "TCPv6"], capture_output=True, text=True, timeout=15,
                              **NO_WINDOW).stdout
    except (OSError, subprocess.SubprocessError):
        return set()
    pids = set()
    for line in out.splitlines():
        parts = line.split()
        if len(parts) >= 5 and parts[3].upper() == "LISTENING" and parts[1].endswith(f":{port}"):
            if parts[4].isdigit() and int(parts[4]) not in (0, os.getpid()):
                pids.add(int(parts[4]))
    return pids


def parent_pids() -> dict[int, int]:
    """pid → pid родителя (Windows). Родитель записан в процессе и после выхода самого родителя."""
    if os.name != "nt":
        return {}
    import ctypes
    from ctypes import wintypes

    class Entry(ctypes.Structure):
        _fields_ = [("dwSize", wintypes.DWORD), ("cntUsage", wintypes.DWORD), ("th32ProcessID", wintypes.DWORD),
                    ("th32DefaultHeapID", ctypes.c_size_t), ("th32ModuleID", wintypes.DWORD),
                    ("cntThreads", wintypes.DWORD), ("th32ParentProcessID", wintypes.DWORD),
                    ("pcPriClassBase", ctypes.c_long), ("dwFlags", wintypes.DWORD), ("szExeFile", ctypes.c_char * 260)]

    k32 = ctypes.windll.kernel32  # type: ignore[attr-defined]
    k32.CreateToolhelp32Snapshot.restype = wintypes.HANDLE
    snap = k32.CreateToolhelp32Snapshot(0x2, 0)  # TH32CS_SNAPPROCESS
    if not snap or snap == wintypes.HANDLE(-1).value:
        return {}
    out: dict[int, int] = {}
    try:
        e = Entry()
        e.dwSize = ctypes.sizeof(Entry)
        ok = k32.Process32First(snap, ctypes.byref(e))
        while ok:
            out[int(e.th32ProcessID)] = int(e.th32ParentProcessID)
            ok = k32.Process32Next(snap, ctypes.byref(e))
    finally:
        k32.CloseHandle(snap)
    return out


def descends_from(pid: int, root: int, parents: dict[int, int]) -> bool:
    for _ in range(12):
        pid = parents.get(pid, 0)
        if not pid:
            return False
        if pid == root:
            return True
    return False


def kill(pid: int, port: int | None = None, leader_alive: bool = True) -> None:
    """Убить процесс с потомками. В POSIX — всю группу, даже если лидер (оболочка) уже вышел. В Windows — дерево
    через taskkill; сервер, переживший свою оболочку, taskkill по её pid не найдёт: его находим по порту, и
    только если он потомок этой оболочки (порт мог занять чужой процесс)."""
    try:
        if os.name == "nt":
            if pid and leader_alive:  # pid вышедшей оболочки мог достаться чужому процессу
                subprocess.run(["taskkill", "/PID", str(pid), "/T", "/F"], capture_output=True, timeout=30, **NO_WINDOW)
            owners = port_pids(port) if port and pid else set()
            parents = parent_pids() if owners else {}
            for other in owners:
                if descends_from(other, pid, parents):
                    subprocess.run(["taskkill", "/PID", str(other), "/T", "/F"], capture_output=True, timeout=30,
                                   **NO_WINDOW)
        elif pid and (leader_alive or (port and port_open(port))):
            import signal
            try:
                os.killpg(pid, signal.SIGTERM)
            except ProcessLookupError:
                return
            for _ in range(30):
                time.sleep(0.1)
                try:
                    os.killpg(pid, 0)
                except ProcessLookupError:
                    return
            os.killpg(pid, signal.SIGKILL)
    except (OSError, subprocess.SubprocessError):
        pass


def join_command(parts: list[str]) -> str:
    """Слова команды после «--» обратно в строку для оболочки, с кавычками там, где они нужны."""
    if os.name == "nt":
        return subprocess.list2cmdline(parts)
    import shlex
    return shlex.join(parts)


def log_tail(path: str | Path, lines: int = 15) -> str:
    try:
        text = Path(path).read_text(encoding="utf-8", errors="replace")
    except OSError:
        return ""
    return "\n".join(text.splitlines()[-lines:])


def check_name(name: str) -> str:
    name = (name or "dev").strip().lower()
    if not name or len(name) > 32 or not set(name) <= NAME_OK:
        raise AiflowError(L(f"имя процесса {name!r}: латиница, цифры, - и _", f"process name {name!r}: Latin letters, digits, - and _"))
    return name


def start(store: Store, tid: str, name: str, command: str, cwd: str, port: int | None = None) -> dict:
    """Запустить (или перезапустить) процесс задачи. {port} в команде заменяется портом; порт есть и в
    переменной PORT. Без --port порт подбирается свободный."""
    name = check_name(name)
    if not str(command or "").strip():
        raise AiflowError(L("нет команды: aiflow serve <id> -- <команда> или dev_server в .aiflow/config.json",
                            "no command: aiflow serve <id> -- <command>, or dev_server in .aiflow/config.json"))
    if not Path(cwd).is_dir():
        raise AiflowError(L(f"нет папки {cwd}", f"no folder {cwd}"))
    lock = _lock(store, tid)
    try:
        data = entries(store, tid)
        old = data.get(name)
        if old:
            kill(int(old["pid"]), int(old.get("port") or 0) or None, alive(old))
            if not port and old.get("port"):
                # перезапуск — на прежнем порту, чтобы адрес у пользователя не менялся; ждём, пока его отпустят
                for _ in range(20):
                    if port_free(int(old["port"])):
                        port = int(old["port"])
                        break
                    time.sleep(0.25)
        port = int(port or free_port(store))
        cmd = command.replace("{port}", str(port))
        log = store.runs / tid / f"serve-{name}.log"
        pid = spawn(cmd, cwd, port, log)
        entry = {"name": name, "command": command, "cmd": cmd, "cwd": str(cwd), "port": port,
                 "url": f"http://localhost:{port}/", "pid": pid, "at": iso(), "status": "running",
                 "log": str(log), "restarts": 0}
        data[name] = entry
        write_json(serve_path(store, tid), data)
    finally:
        lock.release()
    return entry


def wait_ready(entry: dict, seconds: float) -> str:
    """Ждать, пока процесс откроет порт. → ready | exited | timeout."""
    deadline = time.time() + max(0.0, seconds)
    while True:
        if port_open(int(entry["port"])):
            return "ready"
        if not alive(entry):
            return "exited"
        if time.time() >= deadline:
            return "timeout"
        time.sleep(0.5)


def stop(store: Store, tid: str, name: str | None = None) -> list[str]:
    """Остановить процессы задачи (все или один по имени) и убрать их из serve.json. → имена остановленных."""
    if not serve_path(store, tid).is_file():
        return []
    lock = _lock(store, tid)
    try:
        data = entries(store, tid)
        names = [n for n in data if name is None or n == name]
        for n in names:
            e = data.pop(n)
            kill(int(e["pid"]), int(e.get("port") or 0) or None, alive(e))
        if data:
            write_json(serve_path(store, tid), data)
        else:
            serve_path(store, tid).unlink(missing_ok=True)
    finally:
        lock.release()
    return names


def check(store: Store, tid: str, finished: bool) -> list[tuple[str, str]]:
    """Проход службы: у законченной задачи погасить всё; упавший процесс идущей задачи перезапустить (до
    RESTARTS_MAX раз). → события (kind, text)."""
    if not serve_path(store, tid).is_file():
        return []
    if finished:
        names = stop(store, tid)
        return [("serve", L(f"{tid}: задача закончена — остановлены {', '.join(names)}",
                            f"{tid}: the task is finished — stopped {', '.join(names)}"))] if names else []
    events = []
    lock = _lock(store, tid)
    try:
        data = entries(store, tid)
        changed = False
        for n, e in data.items():
            if e.get("status") != "running" or alive(e):
                continue
            if age_minutes(e.get("at")) < 2:
                continue  # только что запущен: aiflow serve ещё ждёт его порт и сам скажет, если он упал
            if port_open(int(e.get("port") or 0)):
                continue  # оболочка вышла, а сервер жив и держит порт: второй экземпляр на нём не поднимется
            changed = True
            if age_minutes(e.get("at")) > 30:
                e["restarts"] = 0  # проработал долго: прежние падения не в счёт
            if int(e.get("restarts") or 0) >= RESTARTS_MAX:
                e["status"] = "failed"
                events.append(("error", L(f"{tid}: процесс {n} падает раз за разом — больше не перезапускаю. "
                                          f"Журнал: {e.get('log')}",
                                          f"{tid}: the process {n} keeps exiting — no more restarts. Log: {e.get('log')}")))
                continue
            if not Path(e.get("cwd") or "").is_dir():
                e["status"] = "failed"
                events.append(("error", L(f"{tid}: процесс {n} остановился, а его папки {e.get('cwd')} уже нет — не "
                                          "перезапускаю", f"{tid}: the process {n} stopped, and its folder "
                                          f"{e.get('cwd')} is gone — not restarting")))
                continue
            e["pid"] = spawn(e["cmd"], e["cwd"], int(e["port"]), Path(e["log"]))
            e["at"] = iso()
            e["restarts"] = int(e.get("restarts") or 0) + 1
            events.append(("serve", L(f"{tid}: процесс {n} остановился — перезапущен ({e['url']})",
                                      f"{tid}: the process {n} stopped — restarted ({e['url']})")))
        if changed:
            write_json(serve_path(store, tid), data)
    finally:
        lock.release()
    return events


def view(store: Store, tid: str) -> list[dict]:
    """Для панели и status: имя, адрес, жив ли."""
    return [{"name": n, "url": e.get("url"), "port": e.get("port"), "alive": alive(e), "status": e.get("status")}
            for n, e in entries(store, tid).items()]


def cmd_serve(args, root: Path) -> int:
    store = Store(root)
    tid = args.id
    t = store.task(tid)
    if not t:
        raise AiflowError(L(f"нет задачи {tid}", f"no task {tid}"))
    if args.stop:
        names = stop(store, tid, args.name)
        print(L("Остановлены: ", "Stopped: ") + (", ".join(names) or L("ничего", "nothing")))
        if names:
            store.event("serve", tid, L(f"{tid}: остановлены {', '.join(names)}", f"{tid}: stopped {', '.join(names)}"))
        return 0
    if args.list:
        rows = view(store, tid)
        for r in rows:
            print(f"{r['name']}: {r['url']} " + (L("работает", "running") if r["alive"] else L("не работает", "not running")))
        if not rows:
            print(L("Процессов нет.", "No processes."))
        return 0
    if t.get("state") in ("merged", "done", "cancelled"):
        raise AiflowError(L(f"задача {tid} уже закончена", f"task {tid} is already finished"))
    parts = list(args.command or [])
    if parts and parts[0] == "--":
        parts = parts[1:]
    command = (parts[0] if len(parts) == 1 else join_command(parts)).strip()
    command = command or str(store.config().get("dev_server") or "").strip()
    entry = start(store, tid, args.name or "dev", command, args.dir or os.getcwd(), args.port)
    result = wait_ready(entry, args.wait)
    if result == "exited":
        stop(store, tid, entry["name"])
        print(L(f"Процесс завершился, не открыв порт {entry['port']}. Конец журнала {entry['log']}:",
                f"The process exited before it opened the port {entry['port']}. The end of the log {entry['log']}:"))
        print(log_tail(entry["log"]))
        return 1
    store.event("serve", tid, f"{tid}: {entry['name']} — {entry['url']}")
    print(f"{entry['name']}: {entry['url']} (pid {entry['pid']}, " + L("журнал", "log") + f" {entry['log']})")
    if result == "timeout":
        print(L(f"Порт {entry['port']} ещё не открыт за {int(args.wait)} с: процесс работает, проверьте журнал. Если "
                "команда слушает другой порт, задайте его: {port} в команде или --port.",
                f"The port {entry['port']} is not open yet after {int(args.wait)} s: the process runs, read the log. If "
                "the command listens on another port, set it: {port} in the command or --port."))
    return 0


def add_parser(sub) -> None:
    sv = sub.add_parser("serve", help=L("долгий процесс задачи (dev-сервер): запускает и держит служба",
                                        "a long-running process of a task (dev server), kept by the service"))
    sv.add_argument("id")
    sv.add_argument("--name", default=None, help=L("имя процесса (dev)", "process name (dev)"))
    sv.add_argument("--port", type=int, default=None)
    sv.add_argument("--dir", default=None, help=L("папка (по умолчанию текущая)", "folder (the current one by default)"))
    sv.add_argument("--wait", type=float, default=60.0)
    sv.add_argument("--stop", action="store_true")
    sv.add_argument("--list", action="store_true")
    # команда — после «--» (её отделяет aiflow.main); без «--» — слова без ключей
    sv.add_argument("command", nargs="*", help=L("-- <команда>; {port} — свободный порт", "-- <command>; {port} is a free port"))

