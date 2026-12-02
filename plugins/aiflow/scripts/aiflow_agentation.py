"""Аннотации agentation → дополнения задачи aiflow.

agentation (тулбар в браузере и MCP-сервер `agentation-mcp server`) держит HTTP-сервер на :4747 с потоком
событий SSE. Служба aiflow подписывается на него и каждую новую аннотацию (и ответ человека в её треде)
кладёт дополнением в задачу, чей dev-сервер (`aiflow serve`) отдаёт страницу с аннотацией. Дальше —
обычная доставка дополнений: работающей сессии хуком, закончившей ход — пробуждением. Агент отвечает в
тред аннотации инструментами MCP agentation. Так сессии не нужен цикл agentation_watch_annotations,
который держал её ход и не пускал сообщения пользователя.
"""
from __future__ import annotations

import json
import time
import urllib.error
import urllib.request
from pathlib import Path
from typing import Callable, Iterable
from urllib.parse import urlsplit

import aiflow_serve
from aiflow_core import TERMINAL, is_interactive, iso, parse_iso, read_json, write_json
from aiflow_store import Store

DEFAULT_URL = "http://localhost:4747"
RETRY_SECONDS = 20
READ_TIMEOUT = 90  # сервер шлёт ping каждые 30 с: молчание дольше — соединение умерло
SEEN_KEEP = 2000


def page_port(url: str) -> int | None:
    try:
        u = urlsplit(url or "")
        return u.port or {"http": 80, "https": 443}.get(u.scheme)
    except ValueError:
        return None


def find_task(roots: Iterable[str], page_url: str, created_ms: float | None = None) -> tuple[Store, dict] | None:
    """Задача, чей dev-сервер (aiflow serve) слушает порт страницы. Не нашлась — единственная идущая
    интерактивная задача (dev-сервер подняли не через aiflow serve). Аннотация старше задачи — не её:
    так при подключении сервер присылает все неразобранные аннотации, и старые с того же порта ушли бы
    в новую задачу."""
    port = page_port(page_url)
    by_port, live = [], []
    for root in roots:
        store = Store(Path(root))
        if not store.initialized:
            continue
        for t in store.tasks():
            if t.get("state") in TERMINAL:
                continue
            born = parse_iso(t.get("created_at"))
            if created_ms and born and created_ms / 1000 < born.timestamp():
                continue
            if is_interactive(t):
                live.append((store, t))
            if port and port in {e.get("port") for e in aiflow_serve.entries(store, t["id"]).values()}:
                by_port.append((store, t))
    if by_port:
        by_port.sort(key=lambda x: not is_interactive(x[1]))
        return by_port[0]
    return live[0] if len(live) == 1 else None


def _line(label: str, value) -> str:
    value = str(value or "").strip()
    return f"{label}: {value[:400]}\n" if value else ""


REPLY_RULES = (
    "Answer in the thread of this annotation with the agentation MCP tools, not only in this chat: "
    "agentation_reply(annotationId=\"{id}\") with what you changed and where to look, or with your question. "
    "agentation_resolve when the user accepts the change; agentation_dismiss with a reason if you will not do it. "
    "Do not start agentation_watch_annotations: aiflow brings new annotations and replies to you itself."
)


def annotation_text(a: dict, page_url: str) -> str:
    aid = a.get("id") or "?"
    kind = a.get("kind") or "feedback"
    text = f"Annotation {aid} from agentation on {page_url or '?'}"
    text += f" ({kind})" if kind != "feedback" else ""
    text += ":\n\n" + (str(a.get("comment") or "").strip() or "(no comment)") + "\n\n"
    text += (_line("Element", a.get("element")) + _line("Path", a.get("elementPath"))
             + _line("Selected text", a.get("selectedText")) + _line("React components", a.get("reactComponents"))
             + _line("Source file", a.get("sourceFile")) + _line("Nearby text", a.get("nearbyText")))
    if kind != "feedback":
        text += "The structured data of this annotation: agentation_get_session with its session.\n"
    return text + "\n" + REPLY_RULES.format(id=aid)


def reply_text(a: dict, message: dict) -> str:
    aid = a.get("id") or "?"
    comment = str(a.get("comment") or "").strip()
    return (f"The user replied in the thread of agentation annotation {aid}"
            + (f" (\"{comment[:200]}\")" if comment else "") + ":\n\n"
            + str(message.get("content") or "").strip() + "\n\n" + REPLY_RULES.format(id=aid))


class Watcher:
    """Подписка на SSE agentation. handle() — разбор одного события; run() — цикл с переподключением."""

    def __init__(self, url: str, roots: Callable[[], list[str]], seen_file: Path,
                 wake: Callable[[], None] = lambda: None, log: Callable[[str], None] = print,
                 get_json: Callable[[str], dict] | None = None):
        self.url = url.rstrip("/")
        self.roots = roots
        self.seen_file = seen_file
        self.wake = wake
        self.log = log
        self.get_json = get_json or self._get_json
        self.seen: dict[str, str] = dict((read_json(seen_file, {}) or {}).get("seen") or {})
        self.sessions: dict[str, dict] = {}
        self.unmatched: set[str] = set()

    def _get_json(self, path: str) -> dict:
        with urllib.request.urlopen(self.url + path, timeout=15) as r:
            return json.loads(r.read().decode("utf-8"))

    def _mark(self, key: str) -> None:
        self.seen[key] = iso()
        if len(self.seen) > SEEN_KEEP:
            for k in sorted(self.seen, key=lambda k: self.seen[k])[:len(self.seen) - SEEN_KEEP]:
                self.seen.pop(k)
        try:
            write_json(self.seen_file, {"seen": self.seen})
        except OSError:
            pass

    def session(self, sid: str, fresh: bool = False) -> dict:
        if fresh or sid not in self.sessions:
            self.sessions[sid] = self.get_json(f"/sessions/{sid}") or {}
        return self.sessions[sid]

    def deliver(self, sid: str, key: str, created_ms, make_text: Callable[[str], str]) -> bool:
        page = self.session(sid).get("url") or ""
        found = find_task(self.roots(), page, created_ms)
        if not found:
            if sid not in self.unmatched:
                self.unmatched.add(sid)
                self.log(f"agentation: no aiflow task serves {page or sid}; the annotation waits in agentation")
            return False
        store, t = found
        store.command({"cmd": "amend", "id": t["id"], "text": make_text(page), "source": "agentation",
                       "author": "agentation"})
        self._mark(key)
        self.log(f"agentation: {key} → {Path(store.root).name}/{t['id']}")
        self.wake()
        return True

    def handle(self, ev: dict) -> bool:
        kind, sid, p = ev.get("type"), ev.get("sessionId"), ev.get("payload") or {}
        if not sid or not isinstance(p, dict):
            return False
        if kind == "annotation.created":
            key = f"a:{p.get('id')}"
            if not p.get("id") or key in self.seen or p.get("status") not in (None, "pending"):
                return False
            return self.deliver(sid, key, p.get("timestamp"), lambda page: annotation_text(p, page))
        if kind == "thread.message" and p.get("role") == "human":
            key = f"m:{p.get('id')}"
            if not p.get("id") or key in self.seen:
                return False
            ann = next((a for a in self.session(sid, fresh=True).get("annotations") or []
                        if any(m.get("id") == p["id"] for m in a.get("thread") or [])), None)
            if not ann:
                return False
            return self.deliver(sid, key, p.get("timestamp"), lambda _page: reply_text(ann, p))
        return False

    def stream(self) -> None:
        req = urllib.request.Request(self.url + "/events?agent=true", headers={"Accept": "text/event-stream"})
        with urllib.request.urlopen(req, timeout=READ_TIMEOUT) as r:
            self.log(f"agentation: connected to {self.url}")
            self.unmatched.clear()
            for raw in r:
                line = raw.decode("utf-8", errors="replace").rstrip("\r\n")
                if not line.startswith("data: "):
                    continue
                try:
                    ev = json.loads(line[6:])
                except ValueError:
                    continue
                try:
                    self.handle(ev)
                except (OSError, ValueError, urllib.error.URLError) as e:
                    self.log(f"agentation: event {ev.get('type')} not handled: {e}")

    def run(self) -> None:
        down = False
        while True:
            try:
                self.stream()
                down = False
            except (OSError, urllib.error.URLError, ValueError) as e:
                if not down:
                    self.log(f"agentation: {self.url} unavailable ({e}); retrying every {RETRY_SECONDS} s")
                    down = True
            time.sleep(RETRY_SECONDS)
