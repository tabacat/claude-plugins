"""Заглушка aiflow-server для тестов клиента ноды: протокол v1 на 127.0.0.1, порт 0, только stdlib.

Подпись enroll и token проверяется через openssl (как на сервере). Состояние ноды, ответы и очередь команд
тест меняет напрямую: stub.nodes[node_id]["status"], stub.commands, stub.token_ttl.
"""
from __future__ import annotations

import base64
import datetime as dt
import gzip
import hashlib
import json
import secrets
import ssl
import subprocess
import tempfile
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from urllib.parse import parse_qs, urlsplit


def b64u_decode(text: str) -> bytes:
    return base64.urlsafe_b64decode(text + "=" * (-len(text) % 4))


def zulu(seconds_from_now: float = 0) -> str:
    t = dt.datetime.now(dt.timezone.utc) + dt.timedelta(seconds=seconds_from_now)
    return t.strftime("%Y-%m-%dT%H:%M:%SZ")


class Stub:
    def __init__(self, openssl: str, enroll_status: str = "pending", tls: tuple[str, str] | None = None):
        self.openssl = openssl
        self.enroll_status = enroll_status  # статус новой ноды после enroll
        self.lock = threading.Condition()
        self.nodes: dict[str, dict] = {}
        self.challenges: set[str] = set()
        self.tokens: set[str] = set()
        self.token_ttl = 3600
        self.tokens_issued = 0
        self.token_requests = 0
        self.states: list[dict] = []
        self.commands: list[dict] = []
        self.results: list[tuple[str, dict]] = []
        self.requests: list[tuple[str, str, str | None]] = []  # метод, путь, X-Aiflow-Protocol
        self.srv = ThreadingHTTPServer(("127.0.0.1", 0), self._handler())
        self.srv.daemon_threads = True
        scheme = "http"
        if tls:
            ctx = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
            ctx.load_cert_chain(*tls)
            self.srv.socket = ctx.wrap_socket(self.srv.socket, server_side=True)
            scheme = "https"
        self.origin = f"{scheme}://127.0.0.1:{self.srv.server_address[1]}"
        threading.Thread(target=self.srv.serve_forever, daemon=True).start()

    def close(self) -> None:
        self.srv.shutdown()
        self.srv.server_close()

    # -- для тестов
    def add_command(self, **fields) -> dict:
        cmd = {"id": fields.pop("id", None) or self._uuid(), "project": "", "action": "tick", "task": None,
               "value": None, "later": False, "created_at": zulu(), "expires_at": zulu(600), "issued_by": "admin",
               **fields}
        with self.lock:
            self.commands.append(cmd)
            self.lock.notify_all()
        return cmd

    def wait_for(self, check, timeout: float = 10.0):
        end = time.time() + timeout
        while time.time() < end:
            with self.lock:
                value = check()
            if value:
                return value
            time.sleep(0.05)
        raise AssertionError("the stub did not get the expected request")

    @staticmethod
    def _uuid() -> str:
        h = secrets.token_hex(16)
        return f"{h[:8]}-{h[8:12]}-{h[12:16]}-{h[16:20]}-{h[20:]}"

    def verify(self, pem: str, message: str, signature: str) -> bool:
        with tempfile.TemporaryDirectory() as tmp:
            d = Path(tmp)
            (d / "pub.pem").write_text(pem, encoding="ascii")
            (d / "msg").write_bytes(message.encode("utf-8"))
            (d / "sig").write_bytes(b64u_decode(signature))
            p = subprocess.run([self.openssl, "dgst", "-sha256", "-verify", str(d / "pub.pem"), "-signature",
                                str(d / "sig"), str(d / "msg")], capture_output=True)
            return p.returncode == 0

    # -- сервер
    def _handler(self):
        stub = self

        class Handler(BaseHTTPRequestHandler):
            def log_message(self, *a):
                pass

            def _json(self, code: int, data=None) -> None:
                body = b"" if data is None else json.dumps(data).encode("utf-8")
                self.send_response(code)
                if data is not None:
                    self.send_header("Content-Type", "application/json")
                self.send_header("Content-Length", str(len(body)))
                self.end_headers()
                self.wfile.write(body)

            def _body(self):
                raw = self.rfile.read(int(self.headers.get("Content-Length") or 0))
                if self.headers.get("Content-Encoding") == "gzip":
                    raw = gzip.decompress(raw)
                return json.loads(raw or b"null")

            def _authed(self) -> bool:
                auth = self.headers.get("Authorization") or ""
                with stub.lock:
                    return auth.startswith("Bearer ") and auth[7:] in stub.tokens

            def _origin(self) -> str:
                return stub.origin

            def _log(self):
                with stub.lock:
                    stub.requests.append((self.command, self.path, self.headers.get("X-Aiflow-Protocol")))

            def do_POST(self):
                self._log()
                path = urlsplit(self.path).path
                body = self._body()
                if path == "/node/v1/challenge":
                    ch = base64.urlsafe_b64encode(secrets.token_bytes(32)).rstrip(b"=").decode()
                    with stub.lock:
                        stub.challenges.add(ch)
                    return self._json(200, {"challenge": ch, "expires_at": zulu(60)})
                if path == "/node/v1/enroll":
                    with stub.lock:
                        if body["challenge"] not in stub.challenges:
                            return self._json(400, {"error": "invalid_challenge", "message": "x"})
                        stub.challenges.discard(body["challenge"])
                    der = subprocess.run([stub.openssl, "pkey", "-pubin", "-outform", "DER"],
                                         input=body["public_key"].encode(), capture_output=True).stdout
                    nid =base64.urlsafe_b64encode(hashlib.sha256(der).digest()).rstrip(b"=").decode()
                    msg = "\n".join(["aiflow-node-v1", "enroll", self._origin(), nid, body["challenge"]])
                    if not stub.verify(body["public_key"], msg, body["signature"]):
                        return self._json(400, {"error": "invalid_signature", "message": "x"})
                    with stub.lock:
                        node = stub.nodes.setdefault(nid, {"pem": body["public_key"], "status": stub.enroll_status,
                                                           "name": body["name"]})
                        status = node["status"]
                    if status == "approved":
                        return self._json(409, {"status": "approved"})
                    if status == "revoked":
                        return self._json(403, {"status": "revoked"})
                    return self._json(202, {"node_id": nid, "status": "pending"})
                if path == "/node/v1/token":
                    with stub.lock:
                        stub.token_requests += 1
                        node = stub.nodes.get(body["node_id"])
                        known = body["challenge"] in stub.challenges
                        stub.challenges.discard(body["challenge"])
                    if node is None:
                        return self._json(401, {"error": "unknown_node", "message": "x"})
                    msg = "\n".join(["aiflow-node-v1", "token", self._origin(), body["node_id"], body["challenge"]])
                    if not known or not stub.verify(node["pem"], msg, body["signature"]):
                        return self._json(400, {"error": "invalid_signature", "message": "x"})
                    if node["status"] != "approved":
                        return self._json(403, {"status": node["status"]})
                    token = base64.urlsafe_b64encode(secrets.token_bytes(32)).rstrip(b"=").decode()
                    with stub.lock:
                        stub.tokens.add(token)
                        stub.tokens_issued += 1
                    return self._json(200, {"token": token, "expires_at": zulu(stub.token_ttl)})
                if path.startswith("/node/v1/commands/") and path.endswith("/result"):
                    if not self._authed():
                        return self._json(401, {"error": "invalid_token", "message": "x"})
                    with stub.lock:
                        stub.results.append((path.split("/")[4], body))
                    return self._json(204)
                return self._json(404, {"error": "bad_request", "message": "x"})

            def do_PUT(self):
                self._log()
                if not self._authed():
                    return self._json(401, {"error": "invalid_token", "message": "x"})
                body = self._body()
                with stub.lock:
                    stub.states.append(body)
                return self._json(204)

            def do_GET(self):
                self._log()
                url = urlsplit(self.path)
                if url.path != "/node/v1/commands":
                    return self._json(404, {"error": "bad_request", "message": "x"})
                if not self._authed():
                    return self._json(401, {"error": "invalid_token", "message": "x"})
                wait = min(float((parse_qs(url.query).get("wait") or ["0"])[0]), 30)
                end = time.time() + wait
                with stub.lock:
                    while not stub.commands and time.time() < end:
                        stub.lock.wait(min(0.1, max(0.0, end - time.time())))
                    taken, stub.commands = stub.commands, []
                if not taken:
                    return self._json(204)
                return self._json(200, {"commands": taken})

        return Handler
