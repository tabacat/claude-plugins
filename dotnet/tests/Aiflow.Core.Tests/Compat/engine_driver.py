"""Runs one operation of the Python engine for EngineCompatTests.

    python engine_driver.py <command> [args...]

The folder of the engine scripts is in AIFLOW_SCRIPTS. JSON arguments come as text; the result goes to stdout as
one line of ASCII JSON. The test compares the files and results of both engines.
"""
import json
import os
import sys
from pathlib import Path

sys.path.insert(0, os.environ["AIFLOW_SCRIPTS"])

import aiflow_events  # noqa: E402
from aiflow_core import DEFAULT_CONFIG, write_json  # noqa: E402
from aiflow_store import FileLock, Store, normalize_task, write_report  # noqa: E402


def out(value) -> None:
    print(json.dumps(value))
    sys.stdout.flush()


def main(argv: list[str]) -> None:
    cmd, args = argv[0], argv[1:]
    if cmd == "default-config":
        out(DEFAULT_CONFIG)
    elif cmd == "write-json":
        write_json(Path(args[0]), json.loads(args[1]))
        out(True)
    elif cmd == "task-new":
        t = normalize_task(json.loads(args[1]))
        Store(Path(args[0])).save_task(t)
        out(t)
    elif cmd == "task":
        out(Store(Path(args[0])).task(args[1]))
    elif cmd == "resave-task":
        store = Store(Path(args[0]))
        store.save_task(store.task(args[1]))
        out(True)
    elif cmd == "resave-queue":
        store = Store(Path(args[0]))
        store.save_queue(store.queue())
        out(True)
    elif cmd == "config":
        out(Store(Path(args[0])).config())
    elif cmd == "config-migrate":
        out(Store(Path(args[0])).migrate_config())
    elif cmd == "event":
        e = json.loads(args[1])
        out(Store(Path(args[0])).event(e["kind"], e.get("task"), e["text"]))
    elif cmd == "events":
        out(Store(Path(args[0])).events())
    elif cmd == "command":
        out(Store(Path(args[0])).command(json.loads(args[1])))
    elif cmd == "pending":
        out(Store(Path(args[0])).pending_commands())
    elif cmd == "take":
        out(Store(Path(args[0])).take_commands())
    elif cmd == "drop":
        out(Store(Path(args[0])).drop_command(args[1]))
    elif cmd == "report":
        r = json.loads(args[1])
        out(write_report(Path(args[0]), r["tid"], r["role"], r["status"], r.get("pr"), r.get("summary", ""),
                         r.get("details", ""), r.get("complexity"), r.get("model"), r.get("effort")))
    elif cmd == "lock-try":
        lock = FileLock(Path(args[0]))
        held = lock.acquire(0)
        lock.release()
        out(held)
    elif cmd == "lock-owner":
        out(FileLock(Path(args[0])).owner())
    elif cmd == "lock-hold":
        # takes the lock, says so and holds it until stdin closes
        lock = FileLock(Path(args[0]))
        if not lock.acquire(10):
            out("busy")
            return
        out("held")
        sys.stdin.read()
        lock.release()
    elif cmd == "lock-exit":
        # takes the lock and dies without releasing it: the file keeps a dead pid
        FileLock(Path(args[0])).acquire(0)
        os._exit(0)
    elif cmd == "events-submit":
        out(aiflow_events.submit(json.loads(args[0]), json.loads(args[1]), Path(args[2])))
    elif cmd == "events-seen":
        out(aiflow_events.was_seen(Path(args[0]), args[1]))
    elif cmd == "events-lock-hold":
        # holds the lock of events-seen.json as submit takes it, until stdin closes
        lock = FileLock(Path(args[0]) / "events-seen.lock", stale_minutes=1)
        if not lock.acquire(10):
            out("busy")
            return
        out("held")
        sys.stdin.read()
        lock.release()
    else:
        raise SystemExit(f"unknown command: {cmd}")


if __name__ == "__main__":
    main(sys.argv[1:])
