"""Адаптер источника agentation для aiflow_events.

agentation — тулбар аннотаций в браузере и MCP-сервер `agentation-mcp server` с HTTP API и потоком SSE.
События приходят двумя путями, оба дают одни и те же события aiflow (повтор отсекается по id аннотации):
- run(): служба подписывается на SSE сервера agentation. Новые аннотации и ответы человека в треде.
  Адрес — url в настройке источника, иначе из конфигурации MCP agentation (--port / --http-url), иначе :4747;
- webhook(): вебхуки тулбара (настройка Webhook URL в тулбаре или проп webhookUrl) и сервера
  (AGENTATION_WEBHOOK_URL) на POST /api/notify?source=agentation службы. Работают и без сервера agentation.

Задача ищется по порту страницы (aiflow serve) и по пути sourceFile аннотации, если он абсолютный.
Агент отвечает в треде аннотации инструментами MCP agentation.
"""
from __future__ import annotations

import json
import os
import re
import time
import urllib.error
import urllib.request
from pathlib import Path
from typing import Callable
from urllib.parse import urlsplit

from aiflow_core import read_json

SOURCE = "agentation"
DEFAULT_URL = "http://localhost:4747"
RETRY_SECONDS = 20
READ_TIMEOUT = 90  # сервер шлёт ping каждые 30 с: молчание дольше — соединение умерло


def page_port(url: str) -> int | None:
    try:
        u = urlsplit(url or "")
        return u.port or {"http": 80, "https": 443}.get(u.scheme)
    except ValueError:
        return None


def _url_from_args(args: list) -> str | None:
    args = [str(a) for a in args or []]
    if not any("agentation-mcp" in a for a in args):
        return None
    for flag in ("--http-url", "--port"):
        if flag in args and args.index(flag) + 1 < len(args):
            v = args[args.index(flag) + 1]
            return v.rstrip("/") if flag == "--http-url" else f"http://localhost:{v}"
    return DEFAULT_URL


def discover_url(roots: list[str]) -> str:
    """Адрес сервера agentation из конфигурации MCP: ~/.claude.json (общие и проектные серверы) и .mcp.json
    проектов. Сервер, запущенный с --port N или с --http-url, слушает не :4747."""
    cfg_dir = os.environ.get("CLAUDE_CONFIG_DIR")
    files = [Path(cfg_dir) / ".claude.json"] if cfg_dir else []
    files.append(Path.home() / ".claude.json")
    servers: list[dict] = []
    for f in files:
        d = read_json(f, {}) or {}
        servers += list((d.get("mcpServers") or {}).values())
        for p in (d.get("projects") or {}).values():
            servers += list(((p or {}).get("mcpServers") or {}).values())
    for r in roots:
        servers += list(((read_json(Path(r) / ".mcp.json", {}) or {}).get("mcpServers") or {}).values())
    found = [u for s in servers if isinstance(s, dict)
             for u in [_url_from_args([s.get("command"), *(s.get("args") or [])])] if u]
    custom = [u for u in found if u != DEFAULT_URL]
    return custom[0] if custom else DEFAULT_URL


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


def _source_path(a: dict) -> str | None:
    f = re.sub(r"(:\d+){1,2}$", "", str(a.get("sourceFile") or "").strip())
    return f if f and Path(f).is_absolute() else None


def annotation_key(a: dict) -> str:
    """Одна аннотация приходит дважды: вебхуком тулбара с его id и из SSE сервера с другим id (сервер даёт
    свой). Общее у них — timestamp тулбара: сервер его сохраняет."""
    return f"a:t{a['timestamp']}" if a.get("timestamp") else f"a:{a.get('id')}"


def annotation_event(a: dict, page_url: str) -> dict | None:
    if not a.get("id") or a.get("status") not in (None, "pending"):
        return None
    return {"source": SOURCE, "key": annotation_key(a), "aliases": [f"a:{a['id']}"],  # ключ 0.2.170–0.2.172
            "text": annotation_text(a, page_url),
            "port": page_port(page_url), "path": _source_path(a), "created": a.get("timestamp")}


def reply_event(a: dict, message: dict, page_url: str) -> dict | None:
    if not message.get("id") or message.get("role") != "human":
        return None
    return {"source": SOURCE, "key": f"m:{message['id']}", "text": reply_text(a, message),
            "port": page_port(page_url), "path": _source_path(a), "created": message.get("timestamp")}


WEBHOOK_WAIT = 4.0  # тулбар шлёт вебхук и сохраняет аннотацию на сервере одновременно


def _server_copy(url: str, a: dict, wait: float, get_json: Callable[[str], dict]) -> dict | None:
    """Копия аннотации тулбара на сервере agentation (тот же timestamp и комментарий): у неё id, с которым
    работают agentation_reply и agentation_resolve. None — сервер не ответил; {} — копии нет."""
    deadline = time.time() + wait
    while True:
        try:
            items = (get_json(url + "/pending") or {}).get("annotations") or []
        except (OSError, ValueError, urllib.error.URLError):
            return None
        for x in items:
            if x.get("timestamp") == a.get("timestamp") and (x.get("comment") or "") == (a.get("comment") or ""):
                return x
        if time.time() >= deadline:
            return {}
        time.sleep(0.5)


def _get(url: str) -> dict:
    with urllib.request.urlopen(url, timeout=5) as r:
        return json.loads(r.read().decode("utf-8"))


def webhook(body: dict, query: dict | None = None, roots: Callable[[], list[str]] | None = None,
            wait: float = WEBHOOK_WAIT, get_json: Callable[[str], dict] | None = None) -> list[dict]:
    """Вебхук тулбара ({event, url, annotation | annotations}) или сервера ({sessionId, annotations, output}:
    кнопка «отправить агенту»). Изменение и удаление аннотации сессии не нужны.

    Работает сервер agentation — событие берёт его копию аннотации (её id нужен MCP agentation); копия ещё не
    появилась — ничего: её принесёт SSE. Сервера нет — событие из данных тулбара."""
    event = body.get("event")
    url = str(body.get("url") or (query or {}).get("url") or "")
    if event == "annotation.add" and isinstance(body.get("annotation"), dict):
        items = [body["annotation"]]
    elif event in ("submit", None) and isinstance(body.get("annotations"), list):
        items = [a for a in body["annotations"] if isinstance(a, dict)]
    else:
        return []
    server = discover_url(roots() if roots else [])
    out = []
    for a in items:
        if a.get("sessionId") is None and a.get("timestamp"):  # аннотация тулбара, а не сервера
            copy = _server_copy(server, a, wait, get_json or _get)
            if copy == {}:
                continue
            a = copy or a
        ev = annotation_event(a, url)
        if ev:
            out.append(ev)
    return out


class Watcher:
    """Подписка на SSE сервера agentation. handle() — одно событие SSE → события aiflow (в submit)."""

    def __init__(self, url: str | Callable[[], str], submit: Callable[[dict], dict],
                 log: Callable[[str], None] = print, get_json: Callable[[str], dict] | None = None):
        self.url_of = url if callable(url) else (lambda: url)
        self.url = self.url_of().rstrip("/")
        self.submit = submit
        self.log = log
        self.get_json = get_json or self._get_json
        self.sessions: dict[str, dict] = {}
        self.unmatched: set[str] = set()

    def _get_json(self, path: str) -> dict:
        with urllib.request.urlopen(self.url + path, timeout=15) as r:
            return json.loads(r.read().decode("utf-8"))

    def session(self, sid: str, fresh: bool = False) -> dict:
        if fresh or sid not in self.sessions:
            self.sessions[sid] = self.get_json(f"/sessions/{sid}") or {}
        return self.sessions[sid]

    def _send(self, sid: str, ev: dict | None) -> bool:
        if not ev:
            return False
        res = self.submit(ev)
        if res.get("ok") and not res.get("duplicate"):
            self.log(f"agentation: {ev['key']} → {Path(res['project']).name}/{res['task']}")
        elif not res.get("ok") and sid not in self.unmatched:
            self.unmatched.add(sid)
            self.log(f"agentation: {self.session(sid).get('url') or sid}: {res.get('error')}; the annotation waits")
        return bool(res.get("ok")) and not res.get("duplicate")

    def handle(self, ev: dict) -> bool:
        kind, sid, p = ev.get("type"), ev.get("sessionId"), ev.get("payload") or {}
        if not sid or not isinstance(p, dict):
            return False
        if kind == "annotation.created":
            return self._send(sid, annotation_event(p, self.session(sid).get("url") or ""))
        if kind == "thread.message" and p.get("role") == "human":
            ann = next((a for a in self.session(sid, fresh=True).get("annotations") or []
                        if any(m.get("id") == p.get("id") for m in a.get("thread") or [])), None)
            return self._send(sid, ann and reply_event(ann, p, self.session(sid).get("url") or ""))
        return False

    def stream(self) -> None:
        self.url = self.url_of().rstrip("/")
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
                    self.handle(ev)
                except (OSError, ValueError, urllib.error.URLError) as e:
                    self.log(f"agentation: event not handled: {e}")

    def run(self) -> None:
        down = ""
        while True:
            try:
                self.stream()
                down = ""
            except (OSError, urllib.error.URLError, ValueError) as e:
                if down != self.url:
                    self.log(f"agentation: {self.url} unavailable ({e}); retrying every {RETRY_SECONDS} s")
                    down = self.url
            time.sleep(RETRY_SECONDS)


def run(cfg: dict, roots: Callable[[], list[str]], submit: Callable[[dict], dict], log: Callable[[str], None]) -> None:
    url = cfg.get("url")
    Watcher((lambda: str(url)) if url else (lambda: discover_url(roots())), submit, log).run()
