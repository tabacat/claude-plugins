"""Внешние события → сессия задачи: общий механизм для интеграций.

Событие — словарь: text (что получит сессия) и признаки задачи. Признаки, по старшинству:
  task (+ project, если id не уникален), path (файл или папка внутри worktree задачи), branch (ai/<id>),
  port (порт слушает `aiflow serve` задачи). Ничего не совпало — единственная идущая интерактивная задача
  (fallback: false — не искать её). source — откуда событие, key — его id в источнике: повтор с тем же
  source и key не доставляется; aliases — другие id того же события (прежний формат ключа, id в другом входе). created (мс, с или ISO) — событие старше задачи ей не отдаётся.

Событие становится дополнением задачи (команда amend), а дальше — обычная доставка: работающей сессии хуком,
закончившей ход — пробуждением. Входы: `aiflow notify`, POST /api/notify службы и адаптеры источников
(SOURCES), которые служба держит в своих потоках.
"""
from __future__ import annotations

import threading
from pathlib import Path
from typing import Callable, Iterable

import aiflow_serve
from aiflow_core import TERMINAL, is_interactive, iso, parse_iso, read_json, write_json
from aiflow_store import FileLock, Store

SEEN_KEEP = 5000
_seen_mx = threading.Lock()


def adapters() -> dict:
    """Адаптеры источников: type → модуль с run(cfg, submit, log) и/или webhook(body) → список событий."""
    import aiflow_agentation
    return {"agentation": aiflow_agentation}


def created_ts(v) -> float | None:
    if isinstance(v, (int, float)) and not isinstance(v, bool) and v > 0:
        return v / 1000 if v > 1e11 else float(v)
    d = parse_iso(v) if isinstance(v, str) else None
    return d.timestamp() if d else None


def task_dirs(store: Store, t: dict) -> list[Path]:
    dirs = [store.root / ".claude" / "worktrees" / t["id"]]
    for lst in (t.get("sessions") or {}).values():
        dirs += [Path(e["cwd"]) for e in lst if e.get("cwd")]
    return dirs


def _inside(p: Path, d: Path) -> bool:
    try:
        p.resolve().relative_to(d.resolve())
        return True
    except (ValueError, OSError):
        return False


def _same(a: Path, b: Path) -> bool:
    try:
        return a.resolve() == b.resolve()
    except OSError:
        return False


def route(roots: Iterable[str], ev: dict) -> tuple[Store, dict] | None:
    born_limit = created_ts(ev.get("created"))
    want_project = str(ev.get("project") or "")
    tid = str(ev.get("task") or "")
    branch = str(ev.get("branch") or "")
    if not tid and branch.startswith("ai/"):
        tid = branch[3:]
    path = Path(str(ev["path"])) if ev.get("path") else None
    if path and not path.is_absolute():
        path = None  # относительный путь (src/App.tsx) не скажет, чей это worktree
    try:
        port = int(ev["port"]) if ev.get("port") not in (None, "") else None
    except (TypeError, ValueError):
        port = None
    by = {"task": [], "path": [], "port": []}
    live = []
    for root in roots:
        store = Store(Path(root))
        if not store.initialized:
            continue
        if want_project and not (_inside(store.root, Path(want_project)) and _inside(Path(want_project), store.root)) \
                and store.root.name != want_project:
            continue
        for t in store.tasks():
            if t.get("state") in TERMINAL:
                continue
            born = parse_iso(t.get("created_at"))
            if born_limit and born and born_limit < born.timestamp():
                continue
            if tid and t["id"] == tid:
                by["task"].append((store, t))
            if path and any(_inside(path, d) for d in task_dirs(store, t)):
                by["path"].append((store, t))
            if port and port in {e.get("port") for e in aiflow_serve.entries(store, t["id"]).values()}:
                by["port"].append((store, t))
            if is_interactive(t):
                live.append((store, t))
    for k in ("task", "path", "port"):
        if by[k]:
            return sorted(by[k], key=lambda x: not is_interactive(x[1]))[0]
    if tid or ev.get("fallback") is False:
        return None
    return live[0] if len(live) == 1 else None


def seen_key(ev: dict) -> str | None:
    key = ev.get("key")
    return f"{ev.get('source') or 'notify'}:{key}" if key not in (None, "") else None


def _seen_file(home: Path) -> Path:
    return home / "events-seen.json"


def was_seen(home: Path, key: str) -> bool:
    return key in ((read_json(_seen_file(home), {}) or {}).get("seen") or {})


def _mark(home: Path, key: str) -> None:
    f = _seen_file(home)
    seen = dict((read_json(f, {}) or {}).get("seen") or {})
    seen[key] = iso()
    if len(seen) > SEEN_KEEP:
        for k in sorted(seen, key=lambda k: seen[k])[:len(seen) - SEEN_KEEP]:
            seen.pop(k)
    write_json(f, {"seen": seen})


def submit(roots: Iterable[str], ev: dict, home: Path, wake: Callable[[], None] | None = None) -> dict:
    """Доставить событие. → {ok, project, task} | {ok: True, duplicate: True} | {ok: False, error}."""
    text = str(ev.get("text") or "").strip()
    if not text:
        return {"ok": False, "error": "empty text"}
    key = seen_key(ev)
    lock = FileLock(home / "events-seen.lock", stale_minutes=1)
    with _seen_mx:
        if not lock.acquire(wait_seconds=10):
            return {"ok": False, "error": "events-seen.json is busy"}
        try:
            keys = [key] + [f"{ev.get('source') or 'notify'}:{a}" for a in ev.get("aliases") or []] if key else []
            if any(was_seen(home, k) for k in keys):
                return {"ok": True, "duplicate": True}
            found = route(roots, ev)
            if not found:
                return {"ok": False, "error": "no task matches the event"}
            store, t = found
            store.command({"cmd": "amend", "id": t["id"], "text": text, "source": str(ev.get("source") or "notify"),
                           "author": ev.get("author") or ev.get("source")})
            for k in keys:
                _mark(home, k)
        finally:
            lock.release()
    if wake:
        wake()
    return {"ok": True, "project": str(store.root), "task": t["id"]}
