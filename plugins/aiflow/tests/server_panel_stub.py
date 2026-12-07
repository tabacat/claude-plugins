"""Заглушка API панели aiflow-server: ui.html в режиме server на выдуманных данных.

Для ручной проверки в браузере (DevTools: в консоли не должно быть нарушений CSP) и для smoke-теста.
    python -X utf8 plugins/aiflow/tests/server_panel_stub.py [--port 18766] [--lang ru|en]
Две ноды (одна офлайн), три проекта, задачи; действия отвечают 202 и проходят queued → delivered → done.
Текст действия "fail" даёт failed, "expire" — expired. «Выйти» → страница входа, /login — обратно.
"""
from __future__ import annotations

import argparse
import datetime as dt
import json
import secrets
import sys
import threading
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from urllib.parse import parse_qs, unquote, urlsplit

HERE = Path(__file__).resolve().parent
SCRIPTS = HERE.parent / "scripts"
WEB = HERE.parent / "web"
sys.path.insert(0, str(SCRIPTS))

TOKEN = "stub-token"


def _iso(minutes_ago: float = 0) -> str:
    return (dt.datetime.now(dt.timezone.utc) - dt.timedelta(minutes=minutes_ago)).isoformat(timespec="seconds")


def _task(tid: str, title: str, state: str, stage: int, label: str, **extra) -> dict:
    return {"id": tid, "title": title, "state": state, "stage": stage, "label": label, "needs": "",
            "created_at": _iso(300), "updated_at": _iso(5), "allowed_paths": [], "pending": [], **extra}


def _project(key: str, name: str, node: dict, tasks: list[dict]) -> dict:
    return {"key": key, "name": name, "root": f"/home/dev/{name}", "base": "main", "concurrency": 2, "monitor_pid": 1,
            "repo_url": f"https://example.com/acme/{name}", "paused": None, "node": node, "tasks": tasks,
            "events": [{"at": _iso(3), "kind": "plan_ready", "text": f"{name}: план готов"}]}


class Stub:
    """Состояние заглушки: ноды, журнал и команды. Один экземпляр на сервер."""

    def __init__(self, lang: str = "ru"):
        self.lang = lang
        self.lock = threading.Lock()
        self.signed_out = False
        self.nodes = [
            {"id": "n1", "name": "desk", "fingerprint": "SHA256:4f2a9c1e7b0d", "status": "approved", "online": True,
             "last_seen": _iso(0.2), "plugin_version": "0.2.204", "created_at": _iso(9000),
             "approved_at": _iso(8990), "approved_by": "admin"},
            {"id": "n2", "name": "laptop", "fingerprint": "SHA256:9b3e55d1aa70", "status": "approved", "online": False,
             "last_seen": _iso(600), "plugin_version": "0.2.200", "created_at": _iso(5000),
             "approved_at": _iso(4990), "approved_by": "admin"},
            {"id": "n3", "name": "build-box", "fingerprint": "SHA256:01c7e2f4b8aa", "status": "pending", "online": False,
             "last_seen": None, "plugin_version": "0.2.204", "created_at": _iso(10), "approved_at": None,
             "approved_by": None},
        ]
        self.audit = [{"at": _iso(i * 7), "actor": "admin", "ip": "10.0.0.5", "action": "action",
                       "details": {"action": "approve", "project": "n1/webshop", "id": f"task-{i}"}} for i in range(120)]
        self.commands: dict[str, dict] = {}

    def node(self, nid: str) -> dict:
        n = next(x for x in self.nodes if x["id"] == nid)
        return {k: n[k] for k in ("id", "name", "online", "last_seen", "plugin_version")}

    def state(self) -> dict:
        n1, n2 = self.node("n1"), self.node("n2")
        waiting = _task("add-cart", "Корзина: кнопка «Очистить»", "plan_review", 1, "План ждёт одобрения",
                        needs="план готов: одобрите или дополните", pr=12, pr_url="https://example.com/acme/webshop/pull/12")
        moving = _task("fix-tax", "Округление налога", "coding", 3, "Реализация", activity="правит src/App/tax.py",
                       tokens=120000, cost=1.2)
        done = _task("docs", "README", "merged", 7, "Смержено")
        return {"version": "0.2.204", "lang": self.lang, "service": True, "now": _iso(), "projects": [
            _project("n1/webshop", "webshop", n1, [waiting, moving, done]),
            _project("n1/shared-lib", "shared-lib", n1, []),
            _project("n2/webshop", "webshop", n2, [dict(moving, id="slow-page")]),
        ]}

    def enqueue(self, body: dict) -> str:
        cid = secrets.token_hex(4)
        value = body.get("value")
        fate = value if value in ("fail", "expire") else "done"
        result: dict = {"ok": True}
        action = str(body.get("action") or "")
        if action.startswith("set_"):  # как у службы: set_reviewer_model → {"reviewer_model": …}
            result[action[4:]] = value
        self.commands[cid] = {"polls": 0, "fate": fate, "result": result}
        return cid

    def command(self, cid: str) -> dict | None:
        c = self.commands.get(cid)
        if not c:
            return None
        c["polls"] += 1
        status = "queued" if c["polls"] == 1 else "delivered" if c["polls"] == 2 else {
            "done": "done", "fail": "failed", "expire": "expired"}[c["fate"]]
        return {"id": cid, "status": status, "result": c["result"] if status == "done" else None,
                "error": {"error": "failed", "message": "нода ответила ошибкой"} if status == "failed" else None}


def panel_page(nonce: str, lang: str) -> str:
    return ((SCRIPTS / "ui.html").read_text(encoding="utf-8").replace("__AIFLOW_TOKEN__", TOKEN)
            .replace("__AIFLOW_LANG__", lang).replace("__AIFLOW_MODE__", "server").replace("__AIFLOW_NONCE__", nonce))


def make_server(port: int = 0, lang: str = "ru") -> ThreadingHTTPServer:
    import aiflow_ui
    stub = Stub(lang)

    class Handler(BaseHTTPRequestHandler):
        def log_message(self, *a):
            pass

        def _send(self, code: int, body: bytes, ctype: str, headers: dict | None = None) -> None:
            self.send_response(code)
            self.send_header("Content-Type", ctype)
            self.send_header("Content-Length", str(len(body)))
            self.send_header("Cache-Control", "no-store")
            for k, v in (headers or {}).items():
                self.send_header(k, v)
            self.end_headers()
            self.wfile.write(body)

        def _json(self, code: int, data) -> None:
            self._send(code, json.dumps(data, ensure_ascii=False).encode("utf-8"), "application/json; charset=utf-8")

        def _body(self) -> dict:
            n = int(self.headers.get("Content-Length") or 0)
            try:
                return json.loads(self.rfile.read(n) or b"{}")
            except ValueError:
                return {}

        def do_GET(self):
            url = urlsplit(self.path)
            q = {k: v[-1] for k, v in parse_qs(url.query).items()}
            if url.path == "/login":
                stub.signed_out = False
                self.send_response(302)
                self.send_header("Location", "/")
                self.send_header("Content-Length", "0")
                return self.end_headers()
            if url.path in ("/", "/index.html"):
                if stub.signed_out:
                    return self._send(200, '<!doctype html><meta charset="utf-8"><a href="/login">Войти / Sign in</a>'
                                      .encode("utf-8"), "text/html; charset=utf-8")
                nonce = secrets.token_urlsafe(16)
                return self._send(200, panel_page(nonce, stub.lang).encode("utf-8"), "text/html; charset=utf-8",
                                  {"Content-Security-Policy": aiflow_ui.panel_csp(nonce, worker=False)})
            if url.path == "/manifest.webmanifest":
                return self._send(200, (WEB / f"manifest.{stub.lang}.webmanifest").read_bytes(), "application/manifest+json")
            if url.path in ("/icon-192.png", "/icon-512.png"):
                return self._send(200, (WEB / url.path.lstrip("/")).read_bytes(), "image/png")
            if not url.path.startswith("/api/"):
                return self._send(404, b"not found", "text/plain")
            if stub.signed_out:
                return self._json(401, {"error": "unauthorized", "message": "войдите заново"})
            with stub.lock:
                if url.path == "/api/state":
                    return self._json(200, stub.state())
                if url.path == "/api/nodes":
                    return self._json(200, {"nodes": stub.nodes})
                if url.path == "/api/audit":
                    limit = max(1, min(int(q.get("limit") or 50), 200))
                    start = int(q.get("before") or 0)
                    rows = stub.audit[start:start + limit]
                    nxt = start + limit if start + limit < len(stub.audit) else None
                    return self._json(200, {"rows": rows, "next": nxt})
                if url.path.startswith("/api/commands/"):
                    c = stub.command(unquote(url.path.rsplit("/", 1)[1]))
                    return self._json(200, c) if c else self._json(404, {"error": "not_found", "message": "нет такой команды"})
                if url.path == "/api/settings":
                    return self._json(200, {"reviewer_model": "", "explorer": "aiflow", "description": "",
                                            "test_command": "", "models": ["opencode/big-pickle"], "models_error": None})
            return self._json(404, {"error": "not_found", "message": "нет такого адреса"})

        def do_POST(self):
            url = urlsplit(self.path)
            body = self._body()
            if stub.signed_out:
                return self._json(401, {"error": "unauthorized", "message": "войдите заново"})
            if self.headers.get("X-Aiflow-Token") != TOKEN:
                return self._json(403, {"error": "forbidden", "message": "нет доступа"})
            with stub.lock:
                if url.path == "/api/logout":
                    stub.signed_out = True
                    return self._json(200, {"ok": True})
                if url.path == "/api/action":
                    return self._json(202, {"queued": True, "command": stub.enqueue(body)})
                parts = url.path.strip("/").split("/")
                if len(parts) == 4 and parts[:2] == ["api", "nodes"] and parts[3] in ("approve", "revoke", "rename"):
                    n = next((x for x in stub.nodes if x["id"] == unquote(parts[2])), None)
                    if not n:
                        return self._json(404, {"error": "not_found", "message": "нет такой ноды"})
                    if parts[3] == "rename":
                        name = str(body.get("name") or "").strip()
                        if not 1 <= len(name) <= 64:
                            return self._json(400, {"error": "bad_name", "message": "имя — от 1 до 64 символов"})
                        n["name"] = name
                    else:
                        n["status"] = "approved" if parts[3] == "approve" else "revoked"
                        n["approved_at"], n["approved_by"] = (_iso(), "admin") if parts[3] == "approve" else (
                            n["approved_at"], n["approved_by"])
                    return self._json(200, {"ok": True})
            return self._json(404, {"error": "not_found", "message": "нет такого адреса"})

    return ThreadingHTTPServer(("127.0.0.1", port), Handler)


def main() -> None:
    ap = argparse.ArgumentParser(description=(__doc__ or "").splitlines()[0])
    ap.add_argument("--port", type=int, default=18766)  # не порт службы: на Windows второй сервер делил бы его
    ap.add_argument("--lang", choices=("ru", "en"), default="ru")
    args = ap.parse_args()
    srv = make_server(args.port, args.lang)
    print(f"http://127.0.0.1:{srv.server_address[1]}/")
    try:
        srv.serve_forever()
    except KeyboardInterrupt:
        pass


if __name__ == "__main__":
    main()
