"""Нода aiflow-server: ключ, вход (join), токен, снимки состояния и команды по протоколу v1 (plugins/aiflow/protocol).

Клиент — два потока внутри службы: снимки (PUT /node/v1/state) и команды (долгий опрос GET /node/v1/commands).
Проходы очереди сети не ждут. Файлы — в <AIFLOW_HOME>/node/: key.pem, node.json (пишет `aiflow node join`),
status.json (пишут поток и join), passes.json (пишет цикл службы), seen.json (результаты команд).
TLS — только ssl.create_default_context(): свой корневой сертификат — через SSL_CERT_FILE, отключить проверку нельзя.
"""
from __future__ import annotations

import base64
import datetime as dt
import gzip
import hashlib
import http.client
import ipaddress
import json
import os
import shutil
import socket
import ssl
import subprocess
import sys
import threading
import time
import urllib.error
import urllib.request
from pathlib import Path
from urllib.parse import urlsplit

import aiflow
from aiflow import L, AiflowError

PROTOCOL = "1"
TOKEN_MARGIN = 600  # токен обновляется, когда до конца меньше 10 минут
SEEN_MAX = 1000
STATUSES = ("not_joined", "pending", "approved", "revoked")


def env_seconds(name: str, default: float, cap: float | None = None) -> float:
    """Интервалы ноды из окружения (секунды): тест сервера укорачивает их."""
    try:
        value = float(os.environ.get(name) or default)
    except ValueError:
        value = default
    value = max(value, 0.05)
    return min(value, cap) if cap is not None else value


def heartbeat() -> float:
    return env_seconds("AIFLOW_NODE_HEARTBEAT", 60)


def pending_retry() -> float:
    return env_seconds("AIFLOW_NODE_PENDING_RETRY", 60)


def poll_wait() -> int:
    return max(0, int(env_seconds("AIFLOW_NODE_WAIT", 25, cap=30)))


def retry_start() -> float:
    return env_seconds("AIFLOW_NODE_RETRY", 5)


def log(text: str) -> None:
    print(f"{aiflow.iso()} node: {text}", flush=True)


# ---------------------------------------------------------------- файлы

def node_dir() -> Path:
    import aiflow_service as svc
    return svc.home() / "node"


def key_path() -> Path:
    return node_dir() / "key.pem"


def _file(name: str) -> Path:
    return node_dir() / name


def zulu(t: float | None = None) -> str:
    return dt.datetime.fromtimestamp(time.time() if t is None else t, dt.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


def parse_zulu(text) -> float | None:
    if not isinstance(text, str) or not text:
        return None
    try:
        t = dt.datetime.fromisoformat(text.replace("Z", "+00:00"))
    except ValueError:
        return None
    if t.tzinfo is None:
        t = t.replace(tzinfo=dt.timezone.utc)
    return t.timestamp()


def load_node() -> dict | None:
    """node.json: {origin, name, node_id, joined_at} или None — нода не входила в сервер."""
    data = aiflow.read_json(_file("node.json"), None)
    if isinstance(data, dict) and data.get("origin") and data.get("node_id"):
        return data
    return None


def load_status() -> dict:
    data = aiflow.read_json(_file("status.json"), {})
    return data if isinstance(data, dict) else {}


_STATUS_LOCK = threading.Lock()


def save_status(**changes) -> dict:
    with _STATUS_LOCK:
        data = {**load_status(), **changes}
        aiflow.write_json(_file("status.json"), data)
        return data


def record_error(message: str) -> None:
    save_status(last_error={"at": zulu(), "message": str(message)[:500]})


def next_seq() -> int:
    """seq снимка: строго растёт, и после перезапуска тоже (хранится до отправки)."""
    with _STATUS_LOCK:
        data = load_status()
        seq = max(int(data.get("seq") or 0) + 1, int(time.time() * 1000))
        data["seq"] = seq
        aiflow.write_json(_file("status.json"), data)
        return seq


def record_pass(started_at: str) -> None:
    """Цикл службы: проход проекта выполнен (и тот, что кончился сбоем)."""
    f = _file("passes.json")
    data = aiflow.read_json(f, {}) or {}
    if data.get("pid") != os.getpid() or data.get("started_at") != started_at:
        data = {"passes": 0, "started_at": started_at, "pid": os.getpid()}
    data["passes"] = int(data.get("passes") or 0) + 1
    data["last_pass_at"] = zulu()
    aiflow.write_json(f, data)


# ---------------------------------------------------------------- ключ и подпись

def b64u(data: bytes) -> str:
    return base64.urlsafe_b64encode(data).rstrip(b"=").decode("ascii")


def openssl() -> str:
    """openssl из PATH; на Windows — и тот, что лежит рядом с Git (usr/bin, mingw64/bin)."""
    found = shutil.which("openssl")
    if found:
        return found
    if os.name == "nt":
        git = shutil.which("git")
        if git:
            for base in list(Path(git).resolve().parents)[:3]:
                for rel in ("usr/bin/openssl.exe", "mingw64/bin/openssl.exe"):
                    if (base / rel).is_file():
                        return str(base / rel)
    raise AiflowError(L("нужен openssl: поставьте его или добавьте в PATH",
                        "openssl is needed: install it or add it to PATH"))


def _ossl(args: list[str], data: bytes | None = None) -> bytes:
    try:
        p = subprocess.run([openssl(), *args], input=data, capture_output=True, timeout=30, **aiflow.NO_WINDOW)
    except (OSError, subprocess.SubprocessError) as e:
        raise AiflowError(f"openssl {args[0]}: {e}") from e
    if p.returncode != 0:
        raise AiflowError(f"openssl {args[0]}: " + p.stderr.decode("utf-8", "replace").strip()[:300])
    return p.stdout


def _restrict(path: Path) -> None:
    """Ключ читает только владелец: 600 на POSIX; на Windows — без наследования прав, только текущий пользователь."""
    if os.name != "nt":
        os.chmod(path, 0o600)
        return
    user = os.environ.get("USERNAME")
    if not user:
        return
    p = subprocess.run(["icacls", str(path), "/inheritance:r", "/grant:r", f"{user}:F"], capture_output=True,
                       **aiflow.NO_WINDOW)
    if p.returncode != 0:
        log(L("права на ключ не ограничены (icacls): ", "key permissions were not restricted (icacls): ")
            + p.stdout.decode("utf-8", "replace").strip()[:200])


def write_key(pem: bytes) -> None:
    path = key_path()
    path.parent.mkdir(parents=True, exist_ok=True)
    tmp = path.with_name(".key.pem.tmp")
    tmp.unlink(missing_ok=True)
    # 600 с самого создания: ключ не бывает доступен другим даже мгновение
    fd = os.open(tmp, os.O_WRONLY | os.O_CREAT | os.O_EXCL | getattr(os, "O_BINARY", 0), 0o600)
    try:
        os.write(fd, pem)
    finally:
        os.close(fd)
    _restrict(tmp)
    os.replace(tmp, path)


def new_key() -> None:
    write_key(_ossl(["genpkey", "-algorithm", "EC", "-pkeyopt", "ec_paramgen_curve:P-256"]))


def public_der() -> bytes:
    return _ossl(["pkey", "-in", str(key_path()), "-pubout", "-outform", "DER"])


def public_pem() -> str:
    return _ossl(["pkey", "-in", str(key_path()), "-pubout"]).decode("ascii").replace("\r\n", "\n")


def node_id_of(der: bytes) -> str:
    return b64u(hashlib.sha256(der).digest())


def fingerprint(node_id: str) -> str:
    return " ".join(node_id[i:i + 4] for i in range(0, 20, 4))


def signing_string(purpose: str, origin: str, node_id: str, challenge: str) -> str:
    return "\n".join(["aiflow-node-v1", purpose, origin, node_id, challenge])


def sign(message: str) -> str:
    return b64u(_ossl(["dgst", "-sha256", "-sign", str(key_path())], message.encode("utf-8")))


# ---------------------------------------------------------------- HTTP

def _loopback(host: str) -> bool:
    if host == "localhost":
        return True
    try:
        return ipaddress.ip_address(host).is_loopback
    except ValueError:
        return False


def normalize_origin(text: str) -> str:
    """scheme://host[:port] без пути. https обязателен; http — только для адресов этой машины."""
    try:
        u = urlsplit(str(text or "").strip())
        port = u.port
    except ValueError as e:
        raise AiflowError(L(f"адрес сервера: {e}", f"server address: {e}")) from e
    scheme, host = (u.scheme or "").lower(), (u.hostname or "")
    if scheme not in ("https", "http") or not host:
        raise AiflowError(L("адрес сервера: нужен https://хост[:порт]", "server address: https://host[:port] is needed"))
    if scheme == "http" and not _loopback(host):
        raise AiflowError(L("адрес сервера: http — только для этой машины (localhost), иначе https",
                            "server address: http only for this machine (localhost), https otherwise"))
    if ":" in host:
        host = f"[{host}]"
    if port and port != (443 if scheme == "https" else 80):
        host = f"{host}:{port}"
    return f"{scheme}://{host}"


_CONTEXTS: dict = {}
_CONTEXTS_LOCK = threading.Lock()


def ssl_context() -> ssl.SSLContext:
    """Контекст по умолчанию: проверка сертификата и имени хоста. SSL_CERT_FILE / SSL_CERT_DIR он читает сам."""
    key = (os.environ.get("SSL_CERT_FILE"), os.environ.get("SSL_CERT_DIR"))
    with _CONTEXTS_LOCK:
        ctx = _CONTEXTS.get(key)
        if ctx is None:
            ctx = _CONTEXTS[key] = ssl.create_default_context()
        return ctx


class NetError(Exception):
    """Сервер недоступен: сеть, TLS, таймаут."""


def _parse(raw: bytes):
    if not raw:
        return None
    try:
        return json.loads(raw.decode("utf-8"))
    except ValueError:
        return {"raw": raw.decode("utf-8", "replace")[:300]}


def request(method: str, origin: str, path: str, body=None, token: str | None = None, compress: bool = False,
            timeout: float = 30) -> tuple[int, object]:
    """→ (HTTP-статус, разобранный JSON или None). Сеть и TLS — NetError."""
    headers = {"X-Aiflow-Protocol": PROTOCOL, "Accept": "application/json", "User-Agent": f"aiflow/{aiflow.BUILD}"}
    data = None
    if body is not None:
        data = json.dumps(body, ensure_ascii=False).encode("utf-8")
        headers["Content-Type"] = "application/json"
        if compress:
            data = gzip.compress(data)
            headers["Content-Encoding"] = "gzip"
    if token:
        headers["Authorization"] = f"Bearer {token}"
    req = urllib.request.Request(origin + path, data=data, method=method, headers=headers)
    try:
        with urllib.request.urlopen(req, timeout=timeout, context=ssl_context()) as r:
            return r.status, _parse(r.read())
    except urllib.error.HTTPError as e:
        try:
            raw = e.read()
        except (OSError, http.client.HTTPException):
            raw = b""
        return e.code, _parse(raw)
    except urllib.error.URLError as e:
        raise NetError(str(e.reason)) from e
    except (OSError, http.client.HTTPException, ValueError) as e:
        raise NetError(str(e) or type(e).__name__) from e


def _error_text(code: int, data) -> str:
    if isinstance(data, dict):
        return f"HTTP {code}: {data.get('error') or ''} {data.get('message') or data.get('raw') or ''}".strip()
    return f"HTTP {code}"


# ---------------------------------------------------------------- CLI

def _key_id() -> str | None:
    return node_id_of(public_der()) if key_path().is_file() else None


def enroll(origin: str, name: str | None = None, fresh: bool = False, announce=None) -> dict:
    """Войти в сервер без вывода в терминал. Возвращает {code, status, node_id, fingerprint, origin, message}:
    code 0 — ждёт одобрения или одобрена, 3 — отозвана, 2 — иной отказ сервера. Адрес не годится или сервер
    недоступен — AiflowError. announce(node_id, fingerprint) вызывается, как только ключ готов, до запросов."""
    origin = normalize_origin(origin)
    name = " ".join(str(name or socket.gethostname() or "node").split())[:64] or "node"
    node_dir().mkdir(parents=True, exist_ok=True)
    nid = _key_id()
    st = load_status()
    if fresh or nid is None or (st.get("status") == "revoked" and st.get("node_id") == nid):
        new_key()  # сервер отозвал этот ключ: с ним войти нельзя
        nid = _key_id()
    if not nid:
        raise AiflowError(L("ключ ноды не создан", "the node key was not made"))
    fp = fingerprint(nid)
    if announce:
        announce(nid, fp)
    out = {"node_id": nid, "fingerprint": fp, "origin": origin}
    try:
        code, data = request("POST", origin, "/node/v1/challenge", {"node_id": nid})
        if code != 200 or not isinstance(data, dict) or not data.get("challenge"):
            raise AiflowError(_error_text(code, data))
        challenge = str(data["challenge"])
        code, data = request("POST", origin, "/node/v1/enroll", {
            "public_key": public_pem(), "name": name, "plugin_version": aiflow.VERSION, "challenge": challenge,
            "signature": sign(signing_string("enroll", origin, nid, challenge))})
    except NetError as e:
        raise AiflowError(L(f"сервер {origin} недоступен: {e}", f"server {origin} is unreachable: {e}")) from e
    status = {202: "pending", 409: "approved"}.get(code)
    if status is None and code == 403 and isinstance(data, dict) and data.get("status") in STATUSES:
        status = str(data["status"])
    if code in (202, 409):
        prev = load_status()
        aiflow.write_json(_file("node.json"), {"origin": origin, "name": name, "node_id": nid, "joined_at": zulu()})
        save_status(node_id=nid, status=status, last_ok_at=zulu(), last_error=None,
                    last_state_at=prev.get("last_state_at") if prev.get("node_id") == nid else None,
                    seq=int(prev.get("seq") or 0))
        return {**out, "code": 0, "status": status,
                "message": L("нода ждёт одобрения на сервере" if status == "pending" else "нода уже одобрена на сервере",
                             "the node waits for approval on the server" if status == "pending" else "the node is already approved")}
    if status == "revoked":
        save_status(node_id=nid, status="revoked", last_error={"at": zulu(), "message": "revoked"})
        return {**out, "code": 3, "status": "revoked",
                "message": L("сервер отозвал эту ноду; следующий join создаст новый ключ",
                             "the server revoked this node; the next join makes a new key")}
    return {**out, "code": 2, "status": "failed", "message": L("вход не выполнен: ", "join failed: ") + _error_text(code, data)}


def join(origin: str, name: str | None = None, fresh: bool = False) -> int:
    def announce(nid: str, fp: str) -> None:
        print(f"node_id: {nid}")
        print(f"fingerprint: {fp}")

    r = enroll(origin, name, fresh, announce)
    print(r["message"], file=sys.stderr if r["code"] else sys.stdout)
    return r["code"]


def leave(quiet: bool = False) -> int:
    for f in (key_path(), _file("node.json"), _file("status.json")):
        f.unlink(missing_ok=True)
    if not quiet:
        print(L("нода вышла из сервера: ключ и настройки удалены", "the node left the server: the key and settings are removed"))
    return 0


def status() -> dict:
    import aiflow_service as svc
    node = load_node()
    st = load_status()
    passes = aiflow.read_json(_file("passes.json"), {}) or {}
    state = "not_joined"
    if node:
        state = st.get("status") if st.get("node_id") == node["node_id"] and st.get("status") in STATUSES else "pending"
    try:
        running = svc.info() is not None
    except Exception:  # noqa: BLE001 — сломанный lock не мешает показать статус
        running = False
    return {"node_id": (node or {}).get("node_id"), "origin": (node or {}).get("origin"),
            "name": (node or {}).get("name"), "status": state, "last_ok_at": st.get("last_ok_at"),
            "last_error": st.get("last_error") or None, "last_state_at": st.get("last_state_at"),
            "seq": int(st.get("seq") or 0), "last_pass_at": passes.get("last_pass_at"),
            "passes": int(passes.get("passes") or 0), "service_running": running}


STATUS_TEXT = {
    "not_joined": ("не в сервере: aiflow node join <адрес>", "not joined: aiflow node join <origin>"),
    "pending": ("ждёт одобрения", "waits for approval"),
    "approved": ("подключена", "connected"),
    "revoked": ("отозвана сервером", "revoked by the server"),
}


def _failing(s: dict) -> bool:
    err = s.get("last_error") or {}
    return bool(err) and (parse_zulu(err.get("at")) or 0) > (parse_zulu(s.get("last_ok_at")) or 0)


def status_line(s: dict | None = None) -> str | None:
    """Одна строка о связи с сервером (aiflow status, панель); None — нода не входила в сервер."""
    s = s or status()
    if not s["origin"]:
        return None
    text = state_text(s)
    return L(f"сервер {s['origin']}: {text}", f"server {s['origin']}: {text}")


def state_text(s: dict) -> str:
    """Состояние связи словами, без адреса: «ждёт одобрения», «подключена: ошибка — …»."""
    text = L(*STATUS_TEXT.get(s["status"], (s["status"], s["status"])))
    if _failing(s) and s["status"] != "revoked":
        text += L(": ошибка — ", ": error: ") + str(s["last_error"].get("message") or "")[:160]
    return text


def panel_info() -> dict | None:
    """Поле node в /api/state локальной панели."""
    try:
        s = status()
        line = status_line(s)
    except Exception:  # noqa: BLE001 — панель работает и без этого
        return None
    if not line:
        return None
    return {"origin": s["origin"], "status": s["status"], "error": _failing(s), "text": line, "state": state_text(s),
            "name": s["name"], "fingerprint": fingerprint(s["node_id"]) if s["node_id"] else None}


def cli(args) -> int:
    if args.node_cmd == "join":
        return join(args.origin, args.name, args.new_key)
    if args.node_cmd == "leave":
        return leave()
    s = status()
    if getattr(args, "json", False):
        print(json.dumps(s, ensure_ascii=False, indent=2))
        return 0
    print(status_line(s) or L(*STATUS_TEXT["not_joined"]))
    for k in ("node_id", "name", "last_ok_at", "last_state_at", "seq", "last_pass_at", "passes", "service_running"):
        print(f"  {k}: {s[k]}")
    if s["last_error"]:
        print(f"  last_error: {s['last_error'].get('at')} {s['last_error'].get('message')}")
    return 0


def add_parser(sub) -> None:
    n = sub.add_parser("node", help=L("нода aiflow-server: войти, статус, выйти", "aiflow-server node: join, status, leave"))
    ns = n.add_subparsers(dest="node_cmd", required=True)
    j = ns.add_parser("join", help=L("войти в сервер (ключ создаётся сам); выход 0 — ждёт одобрения или уже одобрена",
                                     "join a server (the key is made by itself); exit 0: waits for approval or approved"))
    j.add_argument("origin", help=L("адрес сервера, https://хост[:порт]", "server address, https://host[:port]"))
    j.add_argument("--name", help=L("имя ноды на сервере; по умолчанию имя компьютера", "node name on the server; the host name by default"))
    j.add_argument("--new-key", action="store_true", help=L("новый ключ (новая нода)", "a new key (a new node)"))
    s = ns.add_parser("status", help=L("связь с сервером", "the server link"))
    s.add_argument("--json", action="store_true")
    ns.add_parser("leave", help=L("выйти: удалить ключ и настройки ноды", "leave: delete the key and node settings"))


# ---------------------------------------------------------------- клиент в службе

class Blocked(Exception):
    """Сервер не выдаёт токен: нода ждёт одобрения, отозвана или неизвестна серверу."""

    def __init__(self, status: str):
        super().__init__(status)
        self.status = status


def _strip(value):
    """Без now (на любой глубине) и seq: по ним снимок меняется каждый раз."""
    if isinstance(value, dict):
        return {k: _strip(v) for k, v in value.items() if k not in ("now", "seq")}
    if isinstance(value, list):
        return [_strip(v) for v in value]
    return value


def snapshot_hash(snap: dict) -> str:
    return hashlib.sha256(json.dumps(_strip(snap), sort_keys=True, ensure_ascii=False, default=str)
                          .encode("utf-8")).hexdigest()


class Client:
    """Потоки ноды в службе. stores() → {ключ: Store}; actions — aiflow_actions.Actions службы."""

    def __init__(self, stores, actions, project_state):
        self.stores = stores
        self.actions = actions
        self.project_state = project_state
        self.stop = threading.Event()
        self.changed = threading.Event()
        self.lock = threading.Lock()
        self.ident: tuple | None = None
        self.token: str | None = None
        self.token_exp = 0.0
        self.blocked: tuple | None = None  # ident, для которого сервер токен не даёт (отозвана, неизвестна)
        self.pending_until = 0.0
        self.logged: dict[str, str] = {}
        self.seen = self._load_seen()

    # -- общее
    def poke(self) -> None:
        """Проход очереди закончился: снимок мог измениться."""
        self.changed.set()

    def _ident(self) -> tuple | None:
        node = load_node()
        ident = (node["origin"], node["node_id"], node.get("joined_at")) if node else None
        with self.lock:
            if ident != self.ident:
                self.ident, self.token, self.token_exp, self.pending_until = ident, None, 0.0, 0.0
                st = load_status()
                self.blocked = ident if ident and st.get("node_id") == ident[1] and \
                    st.get("status") in ("revoked", "not_joined") else None
                self.changed.set()
        return ident

    def ready(self) -> tuple | None:
        """ident ноды, если сейчас можно ходить на сервер."""
        ident = self._ident()
        if ident is None or self.blocked == ident or time.time() < self.pending_until:
            return None
        return ident

    def _log_once(self, where: str, text: str) -> None:
        if self.logged.get(where) != text:
            self.logged[where] = text
            log(f"{where}: {text}")

    def fail(self, where: str, e: Exception) -> None:
        text = str(e) or type(e).__name__
        record_error(text)
        self._log_once(where, text)

    def ok(self, where: str) -> None:
        self.logged.pop(where, None)
        save_status(last_ok_at=zulu())

    def get_token(self, ident: tuple, force: bool = False) -> str:
        with self.lock:
            if not force and self.token and time.time() < self.token_exp - TOKEN_MARGIN:
                return self.token
            origin, nid = ident[0], ident[1]
            code, data = request("POST", origin, "/node/v1/challenge", {"node_id": nid})
            if code != 200 or not isinstance(data, dict) or not data.get("challenge"):
                raise AiflowError(_error_text(code, data))
            challenge = str(data["challenge"])
            code, data = request("POST", origin, "/node/v1/token", {
                "node_id": nid, "challenge": challenge, "signature": sign(signing_string("token", origin, nid, challenge))})
            data = data if isinstance(data, dict) else {}
            if code == 200 and data.get("token"):
                self.token = str(data["token"])
                self.token_exp = min(parse_zulu(data.get("expires_at")) or time.time() + 3600, time.time() + 3600)
                save_status(node_id=nid, status="approved", last_ok_at=zulu())
                return self.token
            if code == 403 and data.get("status") in ("pending", "revoked"):
                save_status(node_id=nid, status=data["status"])
                if data["status"] == "pending":
                    self.pending_until = time.time() + pending_retry()
                else:
                    self.blocked = ident
                    record_error(L("сервер отозвал ноду: нужен новый aiflow node join",
                                   "the server revoked the node: a new aiflow node join is needed"))
                raise Blocked(data["status"])
            if code == 401 and data.get("error") == "unknown_node":
                self.blocked = ident
                save_status(node_id=nid, status="not_joined")
                record_error(L("сервер не знает эту ноду: войдите снова — aiflow node join",
                               "the server does not know this node: join again with aiflow node join"))
                raise Blocked("not_joined")
            raise AiflowError(_error_text(code, data))

    def authed(self, ident: tuple, method: str, path: str, body=None, compress: bool = False,
               timeout: float = 30) -> tuple[int, object]:
        token = self.get_token(ident)
        code, data = request(method, ident[0], path, body, token, compress, timeout)
        if code == 401:  # токен отозван или истёк раньше времени: один раз заново
            token = self.get_token(ident, force=True)
            code, data = request(method, ident[0], path, body, token, compress, timeout)
        return code, data

    # -- снимки
    def snapshot(self, seq: int = 0) -> dict:
        import aiflow_actions
        return aiflow_actions.remote_state(self.stores(), self.project_state, seq)

    def state_loop(self) -> None:
        last_hash, last_sent, retry_at, backoff, dirty = None, 0.0, 0.0, retry_start(), True
        while not self.stop.is_set():
            if self.changed.is_set():
                self.changed.clear()
                dirty = True
            ident = self.ready()
            now = time.time()
            if ident is None or now < retry_at:
                self.changed.wait(2.0 if ident is None else min(2.0, retry_at - now))
                continue
            due = now - last_sent >= heartbeat()
            if not dirty and not due:
                self.changed.wait(min(2.0, last_sent + heartbeat() - now))
                continue
            try:
                snap = self.snapshot()
                h = snapshot_hash(snap)
                if h == last_hash and not due:
                    dirty = False
                    continue
                snap["seq"] = next_seq()
                code, data = self.authed(ident, "PUT", "/node/v1/state", snap, compress=True)
                if code not in (200, 202, 204):
                    raise AiflowError(_error_text(code, data))
                last_hash, last_sent, dirty, backoff = h, time.time(), False, retry_start()
                save_status(last_state_at=zulu())
                self.ok("state")
            except Blocked:
                continue
            except Exception as e:  # noqa: BLE001 — поток не падает: сеть, сервер, сломанный проект
                self.fail("state", e)
                retry_at, backoff = time.time() + backoff, min(backoff * 2, 60)

    # -- команды
    def _load_seen(self) -> dict:
        f = _file("seen.json")
        if not f.exists():
            return {}
        try:
            data = json.loads(f.read_text(encoding="utf-8"))
            return {str(k): v for k, v in data["results"]}
        except (OSError, ValueError, KeyError, TypeError) as e:
            log(L(f"seen.json испорчен, начинаю с пустого: {e}", f"seen.json is corrupt, starting empty: {e}"))
            return {}

    def _save_seen(self) -> None:
        items = list(self.seen.items())[-SEEN_MAX:]
        self.seen = dict(items)
        aiflow.write_json(_file("seen.json"), {"results": [[k, v] for k, v in items]})

    def execute(self, cmd: dict) -> dict:
        exp = parse_zulu(cmd.get("expires_at"))
        if exp is not None and exp < time.time():
            return {"ok": False, "data": None, "error": "expired"}
        action = cmd.get("action")
        if not isinstance(action, str) or not action:
            return {"ok": False, "data": None, "error": "bad_command"}
        body = {"action": action, "project": cmd.get("project"), "id": cmd.get("task"), "value": cmd.get("value"),
                "later": bool(cmd.get("later"))}
        import aiflow_actions
        try:
            code, data = self.actions.run(body, origin=aiflow_actions.REMOTE_PREFIX + str(cmd.get("issued_by") or "?"))
        except Exception as e:  # noqa: BLE001 — сбой действия — ответ серверу, а не падение потока
            code, data = 500, {"error": str(e) or type(e).__name__}
        if code == 200:
            return {"ok": True, "data": data, "error": None}
        err = data.get("error") if isinstance(data, dict) else None
        return {"ok": False, "data": data, "error": str(err or f"HTTP {code}")}

    def handle(self, ident: tuple, cmd) -> None:
        if not isinstance(cmd, dict) or not cmd.get("id"):
            return
        cid = str(cmd["id"])
        result = self.seen.get(cid)
        if result is None:  # повтор доставки — сохранённый ответ, без второго выполнения
            result = self.execute(cmd)
            self.seen[cid] = result
            self._save_seen()
        code, data = self.authed(ident, "POST", f"/node/v1/commands/{cid}/result", result)
        if code not in (200, 202, 204):
            raise AiflowError(_error_text(code, data))

    def commands_loop(self) -> None:
        retry_at, backoff = 0.0, retry_start()
        while not self.stop.is_set():
            ident = self.ready()
            if ident is None:  # не входила, ждёт одобрения или отозвана: проверять раз в 2 с
                self.stop.wait(2.0)
                continue
            if time.time() < retry_at:
                self.stop.wait(min(2.0, max(0.05, retry_at - time.time())))
                continue
            try:
                wait = poll_wait()
                code, data = self.authed(ident, "GET", f"/node/v1/commands?wait={wait}", timeout=wait + 15)
                if code == 200:
                    commands = data.get("commands") if isinstance(data, dict) else None
                    for cmd in commands if isinstance(commands, list) else []:
                        self.handle(ident, cmd)
                elif code != 204:
                    raise AiflowError(_error_text(code, data))
                backoff = retry_start()
                self.ok("commands")
            except Blocked:
                continue
            except Exception as e:  # noqa: BLE001
                self.fail("commands", e)
                retry_at, backoff = time.time() + backoff, min(backoff * 2, 60)

    def start(self) -> Client:
        self.threads = [threading.Thread(target=target, name=name, daemon=True)
                        for name, target in (("node-state", self.state_loop), ("node-commands", self.commands_loop))]
        for th in self.threads:
            th.start()
        return self

    def close(self, wait: float = 0) -> None:
        """Остановить потоки; wait — подождать их (долгий опрос кончится не позже своего wait)."""
        self.stop.set()
        self.changed.set()
        if wait:
            for th in getattr(self, "threads", []):
                th.join(timeout=wait)


def start(wake: threading.Event) -> Client:
    """Клиент ноды в службе: проекты службы, её действия (wake/hurry) и свой кэш состояния."""
    import aiflow_actions
    import aiflow_service as svc
    import aiflow_ui
    caches: dict = {}
    lock = threading.Lock()

    def stores() -> dict:
        return {svc.project_key(r): aiflow.Store(Path(r)) for r in svc.projects()}

    def cache(key, store):
        with lock:
            if key not in caches:
                caches[key] = aiflow_ui._Cache(store)
            return caches[key]

    def project_state(key, store):
        return aiflow_ui.build_project_state(key, store, cache)

    return Client(stores, aiflow_actions.Actions(stores, wake, service=True), project_state).start()
