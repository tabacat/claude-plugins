"""Локальная панель aiflow: http://127.0.0.1:<port>/ (только loopback, действия с токеном)."""
from __future__ import annotations

import json
import os
import re
import secrets
import shlex
import shutil
import subprocess
import sys
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from urllib.parse import parse_qs, urlsplit

import aiflow
import aiflow_events
from aiflow import L

PAGE = Path(__file__).resolve().parent / "ui.html"
# provider/model, как его печатает `opencode models`; пустая строка — модель по умолчанию из конфига opencode
MODEL_RE = re.compile(r"^[A-Za-z0-9][\w.\-]*/[\w.:@+\-/]+$")
ANSI_RE = re.compile(r"\x1b\[[0-9;]*m")
MODELS_TTL = 600


class _Models:
    """Список моделей opencode с кэшем: `opencode models` работает несколько секунд."""

    def __init__(self, root: Path):
        self.root = root
        self.lock = threading.Lock()
        self.items: list[str] = []
        self.error = ""
        self.at = 0.0

    def get(self, refresh: bool = False) -> tuple[list[str], str]:
        with self.lock:
            if refresh or not self.at or time.time() - self.at > MODELS_TTL:
                self.items, self.error = self._load()
                self.at = time.time()
            return self.items, self.error

    def _load(self) -> tuple[list[str], str]:
        exe = aiflow.opencode_exe()
        if not exe:
            return [], L("opencode не найден", "opencode is not found")
        try:
            p = aiflow.run([exe, "models"], cwd=self.root, timeout=90)
        except aiflow.AiflowError as e:
            return [], str(e)
        lines = [ANSI_RE.sub("", x).strip() for x in (p.stdout or "").splitlines()]
        items = sorted({x for x in lines if MODEL_RE.match(x)})
        if p.returncode != 0 and not items:
            tail = ANSI_RE.sub("", (p.stderr or p.stdout or "").strip())[-300:]
            return [], L(f"opencode models завершился с ошибкой: {tail}", f"opencode models failed: {tail}")
        return items, ""


def _task_session(t: dict) -> str | None:
    """Последняя сессия задачи: исполнитель, если он уже был, иначе планировщик."""
    for role in ("worker", "planner"):
        lst = (t.get("sessions") or {}).get(role) or []
        if lst and lst[-1].get("id"):
            return str(lst[-1]["id"])
    return None


def _resume_id(t: dict, sid: str) -> str | None:
    """Полный id разговора, если сессию задачи открывать через `claude --resume`, а не `claude attach`: рабочую
    копию законченной задачи aiflow удалил. Фоновая сессия числится за удалённой папкой, а разговор по полному id
    продолжается и из корня репозитория (проверено на настоящей сессии)."""
    dropped = t.get("worktree_dropped")
    if not dropped or dropped == "kept":
        return None
    for lst in (t.get("sessions") or {}).values():
        for e in lst:
            if e.get("id") == sid and e.get("session_id"):
                return str(e["session_id"])
    return None


def _win_focus(title: str, wait: float = 0.0, exact: bool = False) -> bool:
    """Windows: вывести на передний план окно, в заголовке которого есть title (exact — заголовок равен
    title: короткое имя вроде названия проекта встречается и в заголовках чужих окон).
    Служба — фоновый процесс, и Windows не даёт ему просто так забрать фокус: перед
    SetForegroundWindow нажимаем и отпускаем Alt — это снимает блокировку переднего плана."""
    import ctypes
    from ctypes import wintypes
    user32 = ctypes.windll.user32  # type: ignore[attr-defined]
    found: list[int] = []

    @ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)
    def each(hwnd, _):
        if user32.IsWindowVisible(hwnd):
            n = user32.GetWindowTextLengthW(hwnd)
            if n:
                buf = ctypes.create_unicode_buffer(n + 1)
                user32.GetWindowTextW(hwnd, buf, n + 1)
                if (buf.value == title) if exact else (title in buf.value):
                    found.append(hwnd)
                    return False
        return True

    deadline = time.time() + wait
    while True:
        found.clear()
        user32.EnumWindows(each, 0)
        if found or time.time() >= deadline:
            break
        time.sleep(0.25)
    if not found:
        return False
    _win_raise(found[0])
    return True


def _win_raise(hwnd: int) -> None:
    import ctypes
    user32 = ctypes.windll.user32  # type: ignore[attr-defined]
    if user32.IsIconic(hwnd):
        user32.ShowWindow(hwnd, 9)  # SW_RESTORE
    user32.keybd_event(0x12, 0, 0, 0)  # VK_MENU down
    user32.keybd_event(0x12, 0, 2, 0)  # VK_MENU up
    user32.SetForegroundWindow(hwnd)
    user32.BringWindowToTop(hwnd)


def _win_keep_focus(prev: int, title: str, wait: float = 8.0) -> None:
    """Вкладка открыта не по просьбе человека: Windows Terminal, открыв её, выходит на передний план.
    Как только окно вкладки появилось — вернуть передний план окну, где человек был до того."""
    import ctypes
    user32 = ctypes.windll.user32  # type: ignore[attr-defined]
    if not prev:
        return
    deadline = time.time() + wait
    while time.time() < deadline:
        time.sleep(0.25)
        fg = user32.GetForegroundWindow()
        if fg and fg != prev:
            n = user32.GetWindowTextLengthW(fg)
            buf = ctypes.create_unicode_buffer(n + 1)
            user32.GetWindowTextW(fg, buf, n + 1)
            if title in buf.value:
                break
    if user32.IsWindow(prev) and user32.GetForegroundWindow() != prev:
        _win_raise(prev)


WT_WINDOW = "aiflow"  # имя окна Windows Terminal: все сессии открываются в нём вкладками


def session_title(t: dict | None, sid: str) -> str:
    """Заголовок вкладки сессии: id задачи и её название. Без символов, которые терминал или
    командная строка поймут по-своему (`;` в wt разделяет команды)."""
    t = t or {}
    tid, name = str(t.get("id") or ""), str(t.get("title") or "")
    text = tid + (f": {name}" if name and name != tid else "") if tid else f"aiflow {sid}"
    text = re.sub(r"[^\w .,:()#№+\-—]", " ", text)
    text = re.sub(r"\s+", " ", text).strip()
    return (text if len(text) <= 60 else text[:59].rstrip() + "…") or f"aiflow {sid}"


def task_tab_title(t: dict, sid: str) -> str:
    """В заголовке — ещё и id сессии: у задачи их бывает несколько (исполнителя будят новой
    сессией), и по одному названию задачи находилась вкладка старой, уже законченной."""
    return f"{session_title(t, sid)[:52]} · {sid[:6]}"


def open_task_tab(root: Path, t: dict, sid: str) -> str:
    """Вкладка сессии задачи, открытая очередью, а не человеком: окно, где человек работает, остаётся на
    переднем плане. Так было: при пробуждении задачи терминал сам выходил вперёд с её вкладкой."""
    return open_terminal(root, sid, task_tab_title(t, sid), focus=False)


def open_terminal(root: Path, sid: str, title: str | None = None, tool: str = "claude", exact: bool = False,
                  focus: bool = True) -> str:
    """Открыть сессию в терминале: `claude attach <sid>` или, для ревьюера, `opencode -s <sid>`.
    В Windows Terminal — вкладкой общего окна aiflow с заголовком задачи. Если вкладка этой сессии уже
    на виду — вывести её окно на передний план. Возвращает, где открыли."""
    if not re.fullmatch(r"[A-Za-z0-9][\w\-]{0,100}", sid):
        raise aiflow.AiflowError(L("некорректный id сессии", "invalid session id"))
    if tool == "opencode":
        exe = aiflow.opencode_exe()
        if not exe:
            raise aiflow.AiflowError(L("opencode не найден", "opencode is not found"))
        return _open_tab(root, [exe, "-s", sid], title or L(f"ревьюер {sid}", f"reviewer {sid}"), f"opencode -s {sid}")
    claude = shutil.which("claude") or "claude"
    if tool == "resume":  # разговор законченной задачи, чьей рабочей копии уже нет
        return _open_tab(root, [claude, "--resume", sid], title or f"aiflow {sid}", f"claude --resume {sid}", exact)
    return _open_tab(root, [claude, "attach", sid], title or f"aiflow {sid}", f"claude attach {sid}", exact, focus)


def _open_tab(root: Path, command: list[str], title: str, manual: str, exact: bool = False, focus: bool = True) -> str:
    """focus=False — открывает очередь, а не человек: передний план остаётся у окна, где человек работает."""
    claude, sid = command[0], command[-1]
    attach = command[1:-1]
    if os.name == "nt":
        prev = 0
        if not focus:
            import ctypes
            prev = ctypes.windll.user32.GetForegroundWindow()  # type: ignore[attr-defined]
        elif _win_focus(title, exact=exact):
            return L("уже открытой вкладке", "the tab that was already open")
        flags = getattr(subprocess, "CREATE_NEW_CONSOLE", 0) | getattr(subprocess, "CREATE_NEW_PROCESS_GROUP", 0)
        wt = shutil.which("wt.exe") or shutil.which("wt")
        if wt:
            # -w aiflow: вкладка в окне с этим именем (нет окна — оно создаётся).
            # --suppressApplicationTitle: Claude Code меняет заголовок, а по нему вкладка ищется в следующий раз.
            subprocess.Popen([wt, "-w", WT_WINDOW, "new-tab", "-d", str(root), "--title", title,
                              "--suppressApplicationTitle", claude, *attach, sid],
                             cwd=root, creationflags=flags,
                             env=dict(aiflow.claude_env(), CLAUDE_CODE_DISABLE_TERMINAL_TITLE="1"))
            where = L("вкладке Windows Terminal", "a Windows Terminal tab")
        else:
            subprocess.Popen(["cmd", "/c", "start", title, "/D", str(root), claude, *attach, sid],
                             cwd=root, creationflags=flags, env=aiflow.claude_env())
            where = "cmd"
        if focus:
            threading.Thread(target=_win_focus, args=(title, 8.0, exact), daemon=True).start()
        else:
            threading.Thread(target=_win_keep_focus, args=(prev, title), daemon=True).start()
        return where
    cmd = f"cd {shlex.quote(str(root))} && {shlex.quote(claude)} {' '.join(attach)} {sid}"
    if sys.platform == "darwin":
        esc = cmd.replace("\\", "\\\\").replace('"', '\\"')
        subprocess.Popen(["osascript", "-e", f'tell application "Terminal" to do script "{esc}"',
                          *(["-e", 'tell application "Terminal" to activate'] if focus else [])], cwd=root)
        return "Terminal"
    for term, args in (("x-terminal-emulator", ["-e"]), ("gnome-terminal", ["--"]), ("konsole", ["-e"]), ("xterm", ["-e"])):
        exe = shutil.which(term)
        if exe:
            subprocess.Popen([exe, *args, "sh", "-c", cmd], cwd=root, start_new_session=True)
            return term
    raise aiflow.AiflowError(L("не нашёл терминал; выполните вручную: ", "no terminal found; run it yourself: ") + manual)


class _Cache:
    """Сессии и адрес репозитория одного проекта. `claude agents` и `gh repo view` дорогие (после
    загрузки системы — секунды), поэтому запрос панели их не ждёт: отдаёт задачи сразу, а сессии и
    адрес обновляет фоновый поток. Адрес репозитория хранится на диске между перезапусками."""

    SESSIONS_TTL = 15

    def __init__(self, store: aiflow.Store):
        self.store = store
        self.lock = threading.Lock()
        self.sessions: dict = {}
        self.sessions_at = 0.0
        self.loaded = False
        self.refreshing = False
        self.repo_url: str | None = _repo_urls().get(str(store.root))

    def refresh(self) -> None:
        """Обновить в фоне, если устарело; не больше одного обновления за раз."""
        with self.lock:
            if self.refreshing or time.time() - self.sessions_at <= self.SESSIONS_TTL:
                return
            self.refreshing = True
        threading.Thread(target=self._refresh, daemon=True).start()

    def _refresh(self) -> None:
        try:
            try:
                sessions = aiflow.Claude(self.store.root).agents()
            except aiflow.AiflowError:
                sessions = self.sessions
            with self.lock:
                self.sessions, self.loaded = sessions, True
            if not self.repo_url:
                try:
                    url = aiflow.GH(self.store.root).repo_url()
                except aiflow.AiflowError:
                    url = ""
                if url:
                    self.repo_url = url
                    _save_repo_url(str(self.store.root), url)
        finally:
            with self.lock:
                self.sessions_at = time.time()
                self.refreshing = False

    def state(self) -> dict:
        self.refresh()
        with self.lock:
            sessions, loaded = self.sessions, self.loaded
        st = aiflow.build_state(self.store, sessions, self.repo_url or "")
        st["sessions_loading"] = not loaded
        return st


def _repo_urls_path() -> Path:
    return aiflow.aiflow_home() / "repo_urls.json"


def _repo_urls() -> dict:
    return aiflow.read_json(_repo_urls_path(), {}) or {}


_REPO_URLS_LOCK = threading.Lock()


def _save_repo_url(root: str, url: str) -> None:
    with _REPO_URLS_LOCK:
        data = _repo_urls()
        if data.get(root) != url:
            data[root] = url
            aiflow.write_json(_repo_urls_path(), data)


APP_PREVIEW = """<!doctype html><html lang="__LANG__"><head><meta charset="utf-8"><title>__TITLE__</title>
<style>body{margin:0;padding:24px;font:14px system-ui,sans-serif;background:#f4f4f1;color:#222}
@media (prefers-color-scheme: dark){body{background:#111;color:#ddd}iframe{background:#1a1a19!important;border-color:#333!important}}
p{max-width:760px;margin:0 auto 12px;color:#777}iframe{display:block;width:100%;max-width:760px;margin:0 auto;border:1px solid #ddd;border-radius:12px;background:#fcfcfb}</style>
</head><body><p>__NOTE__</p><iframe id="f" sandbox="allow-scripts"></iframe>
<script>
const f = document.getElementById("f"), view = "__VIEW__", args = __ARGS__;
const data = () => fetch("/app-data?" + new URLSearchParams(Object.assign({view}, args)), {cache: "no-store"}).then(r => r.json());
const send = m => f.contentWindow.postMessage(Object.assign({jsonrpc: "2.0"}, m), "*");
window.addEventListener("message", async ev => {
  const m = ev.data;
  if (ev.source !== f.contentWindow || !m || m.jsonrpc !== "2.0") return;
  if (m.method === "ui/initialize") send({id: m.id, result: {protocolVersion: "2026-01-26", hostInfo: {name: "preview", version: "1"},
    hostCapabilities: {}, hostContext: {theme: matchMedia("(prefers-color-scheme: dark)").matches ? "dark" : "light"}}});
  else if (m.method === "ui/notifications/initialized") { send({method: "ui/notifications/tool-input", params: {arguments: args}});
    send({method: "ui/notifications/tool-result", params: await data()}); }
  else if (m.method === "ui/notifications/size-changed") f.style.height = (m.params.height + 2) + "px";
  else if (m.method === "tools/call") send({id: m.id, result: await data()});
  else if (m.method === "ui/open-link") { window.open(m.params.url, "_blank", "noopener"); send({id: m.id, result: {}}); }
  else if (m.id !== undefined) send({id: m.id, error: {code: -32601, message: "method not found"}});
});
f.srcdoc = __APP__;
</script></body></html>"""


def panel_csp(nonce: str, worker: bool = True) -> str:
    """CSP панели: та же, что ставит aiflow-server, плюс worker-src 'self' для service worker локальной панели
    (worker-src иначе берётся из script-src, а nonce к адресу воркера не подходит)."""
    return "; ".join(["default-src 'self'", f"script-src 'nonce-{nonce}'"] + (["worker-src 'self'"] if worker else [])
                     + ["style-src 'self' 'unsafe-inline'", "img-src 'self' data:", "connect-src 'self'",
                        "manifest-src 'self'", "object-src 'none'", "base-uri 'none'", "frame-ancestors 'none'"])


def open_url(url: str) -> bool:
    """Ссылка из панели — в браузере по умолчанию. Панель открыта окном приложения Edge или Chrome, и ссылка
    из него открылась бы в том же браузере. Так было: браузер по умолчанию Firefox, а PR открывались в Edge.
    Открываются только адреса http и https."""
    if urlsplit(url).scheme not in ("http", "https"):
        return False
    import webbrowser
    return bool(webbrowser.open(url))  # Windows: os.startfile — обработчик ссылок, выбранный в системе


def start_server(provider, port: int, wake: threading.Event, service: bool = False):
    """provider() — список Store проектов панели. service=True — общая панель службы."""
    import aiflow_service as svc
    token = svc.panel_token() if service else secrets.token_urlsafe(24)
    caches: dict[str, _Cache] = {}
    models: dict[str, _Models] = {}
    lock = threading.Lock()

    def stores() -> dict[str, aiflow.Store]:
        return {svc.project_key(st.root): st for st in provider()}

    def cache(key: str, store: aiflow.Store) -> _Cache:
        with lock:
            if key not in caches:
                caches[key] = _Cache(store)
            return caches[key]

    def warm() -> None:
        try:
            for k, st in stores().items():
                if st.initialized:
                    cache(k, st).refresh()
        except Exception:
            pass

    threading.Thread(target=warm, daemon=True).start()

    def hurry(store: aiflow.Store) -> None:
        # общая панель службы: пройти этот проект сразу, не дожидаясь круга по остальным (svc.hurry)
        if service:
            svc.hurry(store.root, wake)
        else:
            wake.set()

    def project_state(key: str, store: aiflow.Store) -> dict:
        base = {"key": key, "name": store.root.name, "root": str(store.root)}
        if not store.initialized:
            return {**base, "error": L("проект не инициализирован или удалён (нет .aiflow/config.json)",
                                       "project is not initialized or was removed (no .aiflow/config.json)"),
                    "tasks": [], "events": []}
        try:
            return {**cache(key, store).state(), **base}
        except Exception as e:  # один сломанный проект не должен ронять всю панель
            return {**base, "error": L(f"не удалось прочитать состояние: {e}", f"could not read the state: {e}"),
                    "tasks": [], "events": []}

    class Handler(BaseHTTPRequestHandler):
        def log_message(self, *a):  # тишина в stdout монитора
            pass

        def _send(self, code: int, body: bytes, ctype: str, headers: dict | None = None) -> None:
            self.send_response(code)
            self.send_header("Content-Type", ctype)
            for name, value in (headers or {}).items():
                self.send_header(name, value)
            self.send_header("Content-Length", str(len(body)))
            self.send_header("Cache-Control", "no-store")
            self.send_header("X-Content-Type-Options", "nosniff")
            self.send_header("Referrer-Policy", "no-referrer")
            self.end_headers()
            self.wfile.write(body)

        def _json(self, code: int, data) -> None:
            self._send(code, json.dumps(data, ensure_ascii=False).encode("utf-8"), "application/json; charset=utf-8")

        def _page(self) -> None:
            """Панель в режиме local под той же CSP, что у aiflow-server: нарушения видны каждый день, а не только
            на сервере. Nonce — новый на каждый ответ; без него заголовок не ставится, и страница всё равно работает."""
            try:
                nonce = secrets.token_urlsafe(16)
            except Exception:
                nonce = ""
            html = (PAGE.read_text(encoding="utf-8").replace("__AIFLOW_TOKEN__", token)
                    .replace("__AIFLOW_LANG__", aiflow.lang()).replace("__AIFLOW_MODE__", "local")
                    .replace("__AIFLOW_NONCE__", nonce))
            headers = {"Content-Security-Policy": panel_csp(nonce)} if nonce else None
            return self._send(200, html.encode("utf-8"), "text/html; charset=utf-8", headers)

        def _host_ok(self) -> bool:
            host = (self.headers.get("Host") or "").split(":")[0]
            return host in ("127.0.0.1", "localhost")

        def do_GET(self):
            if not self._host_ok():
                return self._send(403, b"forbidden", "text/plain")
            if self.path in ("/", "/index.html"):
                return self._page()
            url = urlsplit(self.path)
            if url.path in ("/manifest.webmanifest", "/sw.js", "/offline.html", "/icon-192.png", "/icon-512.png"):
                # панель как устанавливаемое приложение (PWA)
                import aiflow_pwa
                if url.path == "/manifest.webmanifest":
                    return self._send(200, aiflow_pwa.manifest_json(), "application/manifest+json; charset=utf-8")
                if url.path == "/sw.js":
                    return self._send(200, aiflow_pwa.SERVICE_WORKER.encode("utf-8"), "text/javascript; charset=utf-8")
                if url.path == "/offline.html":
                    return self._send(200, aiflow_pwa.offline_page().encode("utf-8"), "text/html; charset=utf-8")
                return self._send(200, aiflow_pwa.icon_png(192 if "192" in url.path else 512), "image/png")
            if url.path in ("/app-preview", "/app-data"):
                # Просмотр встроенного интерфейса для чата (MCP Apps) без приложения Claude: страница играет
                # роль чата — отдаёт интерфейсу результат инструмента и отвечает на его запросы.
                import aiflow_mcp
                q = parse_qs(url.query)
                view = "usage" if q.get("view") == ["usage"] else "tasks"
                args = {k: q[k][0] for k in ("project", "scope", "days") if q.get(k)}
                if url.path == "/app-data":
                    return self._json(200, aiflow_mcp.call_tool("aiflow_" + view, args))
                # «</» внутри строки закрыл бы тег <script> самой страницы просмотра
                app = json.dumps(aiflow_mcp.APP_PAGE.read_text(encoding="utf-8")).replace("</", "<\\/")
                page = APP_PREVIEW.replace("__LANG__", aiflow.lang()).replace(
                    "__TITLE__", L("aiflow · просмотр интерфейса для чата", "aiflow · chat interface preview")).replace(
                    "__NOTE__", L("Так интерфейс aiflow выглядит в чате Claude. Здесь страница заменяет чат.",
                                  "This is how the aiflow interface looks in the Claude chat. Here the page stands in for the chat."))
                page = page.replace("__APP__", app)
                page = page.replace("__VIEW__", view).replace("__ARGS__", json.dumps(args, ensure_ascii=False))
                return self._send(200, page.encode("utf-8"), "text/html; charset=utf-8")
            if url.path == "/api/tray":
                # короткая сводка для значка в области уведомлений: кто ждёт человека и сколько задач идёт
                waiting, names, active, paused = [], [], 0, False
                for k, st in stores().items():
                    ps = project_state(k, st)
                    names.append({"key": k, "name": ps["name"]})
                    paused = paused or bool(ps.get("paused"))
                    for t in ps.get("tasks") or []:
                        if t.get("needs"):
                            waiting.append({"key": k, "project": ps["name"], "id": t["id"], "title": t.get("title") or "",
                                            "needs": str(t["needs"])[:160]})
                        elif t.get("state") not in aiflow.TERMINAL:
                            active += 1
                return self._json(200, {"waiting": waiting, "projects": names, "active": active, "paused": paused})
            if url.path == "/api/state":
                return self._json(200, {"version": aiflow.VERSION, "lang": aiflow.lang(), "service": service, "now": aiflow.iso(),
                                        "projects": [project_state(k, st) for k, st in stores().items()]})
            if url.path == "/api/daily":
                # статистика по дням для графиков: один проект или все проекты службы
                import aiflow_view
                q = {k: v[-1] for k, v in parse_qs(url.query).items()}
                try:
                    days = min(max(int(q.get("days") or 30), 1), 365)
                except ValueError:
                    days = 30
                every = {k: st for k, st in stores().items() if st.initialized}
                picked = {k: st for k, st in every.items() if not q.get("project") or k == q["project"]}
                total: dict | None = None
                unpriced: set[str] = set()
                for st in picked.values():
                    try:
                        d = aiflow_view.build_daily(st, days)
                    except Exception:  # noqa: BLE001 — один сломанный проект не роняет графики
                        continue
                    unpriced.update(d["unpriced"])
                    if total is None:
                        total = d
                        continue
                    by_date = {r["date"]: r for r in total["rows"]}  # по дате: полночь могла пройти между проектами
                    for add in d["rows"]:
                        into = by_date.get(add["date"])
                        if into is None:
                            continue
                        for k in ("created", "finished", "cancelled"):
                            into[k] += add[k]
                        for k in ("cost", "tokens"):
                            for role, v in add[k].items():
                                into[k][role] = round(into[k][role] + v, 4)
                if total is None:
                    total = {"rows": []}
                return self._json(200, {"days": days, "rows": total["rows"], "unpriced": sorted(unpriced),
                                        "projects": [{"key": k, "name": st.root.name} for k, st in every.items()]})
            if url.path == "/api/transcript":
                # переписка сессии задачи для чтения; с токеном панели: в ней код и вывод команд
                if self.headers.get("X-Aiflow-Token") != token:
                    return self._json(403, {"error": "forbidden"})
                q = {k: v[-1] for k, v in parse_qs(url.query).items()}
                st = stores().get(q.get("project") or "")
                t = st.task(q.get("id") or "") if st else None
                entry = next((e for lst in ((t or {}).get("sessions") or {}).values() for e in lst
                              if isinstance(e, dict) and e.get("id") and e.get("id") == q.get("sid")), None)
                if not entry:
                    return self._json(404, {"error": L("нет такой сессии у задачи", "the task has no such session")})
                import aiflow_usage
                messages, total = aiflow_usage.transcript_messages(entry.get("session_id"))
                return self._json(200, {"id": entry["id"], "name": entry.get("name") or "", "model": entry.get("model"),
                                        "started_at": entry.get("started_at"), "messages": messages, "total": total,
                                        "found": bool(aiflow_usage.transcript_path(entry.get("session_id")))})
            if url.path == "/api/settings":
                q = parse_qs(url.query)
                st = stores().get((q.get("project") or [""])[0])
                if not st or not st.initialized:
                    return self._json(404, {"error": L("нет такого проекта", "no such project")})
                key = svc.project_key(st.root)
                with lock:
                    m = models.setdefault(key, _Models(st.root))
                items, error = m.get(q.get("refresh") == ["1"])
                return self._json(200, {"reviewer_model": st.config().get("reviewer_model") or "",
                                        "explorer": aiflow.explorer_mode(st.config()),
                                        "description": st.config().get("description") or "",
                                        "test_command": aiflow.test_command(st.config()),
                                        "models": items, "models_error": error})
            self._send(404, b"not found", "text/plain")

        def _cors(self) -> None:
            self.send_header("Access-Control-Allow-Origin", "*")
            self.send_header("Access-Control-Allow-Methods", "POST, OPTIONS")
            self.send_header("Access-Control-Allow-Headers", "Content-Type, X-Aiflow-Token")
            self.send_header("Access-Control-Allow-Private-Network", "true")

        def do_OPTIONS(self):
            # вебхук из страницы в браузере (тулбар agentation): fetch с JSON сначала спрашивает CORS
            if not service or urlsplit(self.path).path != "/api/notify":
                return self._json(404, {"error": "not found"})
            self.send_response(204)
            self.send_header("Content-Length", "0")
            self.end_headers()

        def _notify(self):
            """Внешнее событие → дополнение задачи (aiflow_events). Токен — notify.token, заголовком или
            ?token= (вебхук чужого инструмента заголовков не ставит). ?source=<адаптер> — тело в формате
            вебхука этого источника; иначе событие aiflow или их список."""
            q = {k: v[-1] for k, v in parse_qs(urlsplit(self.path).query).items()}
            given = self.headers.get("X-Aiflow-Token") or q.get("token") or ""
            if not self._host_ok() or not secrets.compare_digest(given, svc.notify_token()):
                return self._forbid()
            try:
                n = int(self.headers.get("Content-Length") or 0)
                body = json.loads(self.rfile.read(n) or b"{}")
            except (ValueError, OSError) as e:
                return self._json(400, {"error": str(e)})
            src = q.get("source")
            mod = aiflow_events.adapters().get(src or "")
            if src and mod is not None and hasattr(mod, "webhook"):
                evs = mod.webhook(body if isinstance(body, dict) else {}, q, roots=svc.projects)
            else:
                evs = body if isinstance(body, list) else [body]
                evs = [{**{k: v for k, v in q.items() if k != "token"}, **e} for e in evs if isinstance(e, dict)]
            results = [svc.submit_event(e, wake) for e in evs]
            return self._json(200, {"ok": all(r.get("ok") for r in results), "results": results})

        def _forbid(self):
            """403 на POST. Тело запроса дочитывается: если закрыть сокет с непрочитанными данными, Windows
            рвёт соединение (RST), и клиент вместо 403 получает ConnectionAbortedError."""
            try:
                n = min(int(self.headers.get("Content-Length") or 0), 1 << 20)
                if n > 0:
                    self.rfile.read(n)
            except (ValueError, OSError):
                pass
            return self._json(403, {"error": "forbidden"})

        def end_headers(self):
            if service and urlsplit(self.path).path == "/api/notify":
                self._cors()
            super().end_headers()

        def do_POST(self):
            if service and urlsplit(self.path).path == "/api/notify":
                return self._notify()
            if not self._host_ok() or self.headers.get("X-Aiflow-Token") != token:
                return self._forbid()
            if self.path != "/api/action":
                return self._json(404, {"error": "not found"})
            try:
                n = int(self.headers.get("Content-Length") or 0)
                body = json.loads(self.rfile.read(n) or b"{}")
                action, tid = body.get("action"), body.get("id")
                if action == "tick":
                    st = stores().get(body.get("project") or "") if service else None
                    if st is not None:
                        svc.hurry(st.root, wake)  # команду записал aiflow в терминале: этот проект — сразу
                    else:
                        wake.set()
                    return self._json(200, {"ok": True})
                if action == "open_url":
                    if not open_url(str(body.get("value") or "")):
                        return self._json(400, {"error": L("ссылку не открыть", "cannot open the link")})
                    return self._json(200, {"ok": True})
                if action == "set_lang":
                    # язык интерфейса — один на всю службу, не на проект
                    svc.set_lang(str(body.get("value") or ""))
                    return self._json(200, {"ok": True, "lang": aiflow.lang()})
                all_stores = stores()
                store = all_stores.get(body.get("project") or "")
                if store is None and len(all_stores) == 1 and not body.get("project"):
                    store = next(iter(all_stores.values()))
                if store is None:
                    return self._json(400, {"error": L("не указан проект", "no project given")})
                if action == "forget":
                    if not service:
                        return self._json(400, {"error": L("проекты убираются только из общей панели службы",
                                                           "projects are removed only from the service panel")})
                    svc.forget(store.root)
                    return self._json(200, {"ok": True})
                if not store.initialized:
                    return self._json(400, {"error": L("проект не инициализирован", "project is not initialized")})
                if action == "pause":
                    store.command({"cmd": "pause", "reason": L("из панели", "from the panel")})
                elif action == "resume":
                    store.command({"cmd": "resume"})
                elif action == "retry" and tid:
                    return self._json(200, {"ok": True, "undo": store.command({"cmd": "retry", "id": tid})})
                elif action == "approve" and tid and body.get("later"):
                    # кнопка уведомления: одобрение выполнит проход очереди, до него его можно отменить (undo)
                    aiflow.approve_plan(store, tid, check_only=True)  # отказ с причиной — сразу
                    return self._json(200, {"ok": True, "undo": store.command({"cmd": "approve", "id": tid})})
                elif action == "approve" and tid:
                    aiflow.approve_plan(store, tid)  # с открытыми вопросами планировщика — отказ с их списком
                elif action == "undo":
                    gone = store.drop_command(str(body.get("value") or ""))
                    if not gone:
                        return self._json(409, {"error": L("очередь уже выполнила действие — отменять нечего",
                                                           "the queue has already done it, there is nothing to cancel")})
                    return self._json(200, {"ok": True, "cmd": gone.get("cmd")})
                elif action == "open_session" and tid:
                    t = store.task(tid)
                    sid = _task_session(t) if t else None
                    if not sid:
                        return self._json(400, {"error": L("у задачи ещё нет сессии", "the task has no session yet")})
                    title = task_tab_title(t, sid)
                    conversation = _resume_id(t, sid)
                    if conversation:
                        where = open_terminal(store.root, conversation, title, tool="resume")
                        return self._json(200, {"ok": True, "where": where, "command": f"claude --resume {conversation}"})
                    where = open_terminal(store.root, sid, title)
                    return self._json(200, {"ok": True, "where": where, "command": f"claude attach {sid}"})
                elif action == "open_orchestrator":
                    # чат с координатором проекта: вкладка названа именем проекта
                    sid, started = aiflow.open_orchestrator(store)
                    title = session_title({"id": store.root.name}, sid)
                    place = open_terminal(store.root, sid, title, exact=True)
                    return self._json(200, {"ok": True, "where": place, "started": started,
                                            "command": f"claude attach {sid}"})
                elif action == "open_reviewer" and tid:
                    t = store.task(tid)
                    import aiflow_view
                    run = aiflow_view.reviewer_session(store, tid) if t else None
                    if not run:
                        return self._json(400, {"error": L("у задачи ещё нет сессии ревьюера",
                                                           "the task has no reviewer session yet")})
                    where = Path(str(run.get("dir") or ""))  # opencode ищет сессию по проекту, где она шла
                    where = where if where.is_dir() else store.root
                    title = L("ревьюер ", "reviewer ") + session_title(t, run["session"])
                    place = open_terminal(where, run["session"], f"{title[:50]} · {str(run['session'])[-6:]}", tool="opencode")
                    return self._json(200, {"ok": True, "where": place, "command": f"opencode -s {run['session']}"})
                elif action == "cancel" and tid:
                    warnings = aiflow.cancel_tasks(store, [tid], note=L("из панели", "from the panel"))
                    hurry(store)
                    return self._json(200, {"ok": True, "warnings": warnings})
                elif action == "amend" and tid:
                    text = str(body.get("value") or "").strip()
                    t = store.task(tid)
                    if not t or t.get("state") in aiflow.TERMINAL:
                        return self._json(400, {"error": L("задача уже завершена — поставьте новую",
                                                           "the task is already finished — give a new one")})
                    if not text or len(text) > 20000:
                        return self._json(400, {"error": L("пустое или слишком длинное дополнение",
                                                           "the amendment is empty or too long")})
                    store.command({"cmd": "amend", "id": tid, "text": text, "source": "panel"})
                    hurry(store)
                elif action == "allow_paths" and tid:
                    value = body.get("value")
                    paths = value if isinstance(value, list) else re.split(r"[,\n]+", str(value or ""))
                    aiflow.allow_paths(store, tid, [p for p in paths if str(p).strip()])
                elif action == "after" and tid:
                    value = str(body.get("value") or "").strip()
                    if not value.lstrip("-").strip():
                        return self._json(400, {"error": L("впишите id задачи или проект/id",
                                                           "enter a task id or project/id")})
                    aiflow.set_after(store, tid, value.lstrip("-").strip(), remove=value.startswith("-"))
                    hurry(store)
                elif action == "set_description":
                    value = " ".join(str(body.get("value") or "").split())[:160]
                    store.set_config("description", value)
                    store.event("config", None, L("описание проекта: " + (value or "убрано") + " (из панели)",
                                                  "project description: " + (value or "removed") + " (from the panel)"))
                    return self._json(200, {"ok": True, "description": value})
                elif action == "set_test_command":
                    value = " ".join(str(body.get("value") or "").split())[:1000]
                    store.set_config("test_command", value)
                    store.event("config", None, L("команда тестов: " + (value or "убрана — тесты как обычно")
                                                  + " (из панели)", "test command: " + (value or "removed — tests as usual")
                                                  + " (from the panel)"))
                    hurry(store)  # список сессий для хука обновится на ближайшем проходе
                    return self._json(200, {"ok": True, "test_command": value})
                elif action == "set_explorer":
                    value = str(body.get("value") or "")
                    if value not in aiflow.EXPLORERS:
                        return self._json(400, {"error": L("агент поиска: aiflow или project",
                                                           "search agent: aiflow or project")})
                    store.set_config("explorer", value)
                    store.event("config", None, L("поиск по коду: " + ("агент проекта" if value == "project"
                                                                        else "aiflow:explorer") + " (из панели)",
                                                  "code search: " + ("the project's agents" if value == "project"
                                                                     else "aiflow:explorer") + " (from the panel)"))
                    return self._json(200, {"ok": True, "explorer": value})
                elif action == "set_reviewer_model":
                    value = body.get("value")
                    value = value.strip() if isinstance(value, str) else None
                    if value is None or len(value) > 200 or (value and not MODEL_RE.match(value)):
                        return self._json(400, {"error": L("модель указывается как provider/model, например deepseek/deepseek-chat",
                                                           "give the model as provider/model, e.g. deepseek/deepseek-chat")})
                    if value:
                        # опечатка в имени стоит двух сорванных ревью: сверяем со списком opencode, если он есть
                        with lock:
                            known = models.setdefault(svc.project_key(store.root), _Models(store.root))
                        note = aiflow.unknown_model_note(value, known.get()[0])
                        if note:
                            return self._json(400, {"error": note})
                    store.set_config("reviewer_model", value)
                    store.event("config", None, L(f"модель ревьюера: {value or 'по умолчанию opencode'} (из панели)",
                                                  f"reviewer model: {value or 'opencode default'} (from the panel)"))
                    return self._json(200, {"ok": True, "reviewer_model": value})
                else:
                    return self._json(400, {"error": L("неизвестное действие", "unknown action")})
                hurry(store)
                return self._json(200, {"ok": True})
            except (ValueError, OSError, aiflow.AiflowError) as e:
                return self._json(400, {"error": str(e)})

    srv = ThreadingHTTPServer(("127.0.0.1", port), Handler)
    srv.daemon_threads = True
    threading.Thread(target=srv.serve_forever, daemon=True, name="aiflow-ui").start()
    return srv, f"http://127.0.0.1:{port}/"
