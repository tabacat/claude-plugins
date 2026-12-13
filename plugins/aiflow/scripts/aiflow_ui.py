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
import aiflow_actions
import aiflow_events
import aiflow_tools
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


def continued_by(t: dict, sid: str) -> dict | None:
    """Запись сессии, которой продолжился разговор сессии sid, или она сама. Очередь будит сессию через
    `claude --resume`: это новая сессия с копией разговора, а прежняя остановлена. Писать в прежнюю нельзя: она
    не знает, что сделала новая. Так было: вкладку планировщика закрыло дополнение, человек открыл ту же
    сессию заново — ответ на вопросы ушёл в остановленную копию, запущенную к тому же в корне проекта.
    Записи без continues (сделаны прежней версией): продолжение — следующая сессия роли с причиной пробуждения."""
    for lst in (t.get("sessions") or {}).values():
        i = next((n for n, e in enumerate(lst) if e.get("id") == sid), None)
        if i is None:
            continue
        cur = lst[i]
        for e in lst[i + 1:]:
            if e.get("continues") == cur.get("id") or ("continues" not in e and e.get("why")):
                cur = e
            else:
                break
        return cur
    return None


def session_dir(root: Path, t: dict, entry: dict) -> Path:
    """Папка, в которой продолжать разговор сессии задачи: её рабочая копия, пока она есть, иначе корень."""
    for p in (entry.get("cwd"), root / ".claude" / "worktrees" / str(t.get("id") or "")):
        if p and Path(p).is_dir():
            return Path(p)
    return root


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
    hwnd = _win_find(lambda text: (text == title) if exact else (title in text), wait)
    if not hwnd:
        return False
    _win_raise(hwnd)
    return True


def _win_find(match, wait: float = 0.0, cls: str = "") -> int:
    """Windows: первое видимое окно верхнего уровня, чей заголовок подходит под match(заголовок), а класс —
    cls (пустой — любой). Ждёт его появления до wait секунд. 0 — окна нет."""
    import ctypes
    from ctypes import wintypes
    user32 = ctypes.windll.user32  # type: ignore[attr-defined]
    found: list[int] = []

    @ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)
    def each(hwnd, _):
        if user32.IsWindowVisible(hwnd):
            if cls:
                buf = ctypes.create_unicode_buffer(256)
                if not user32.GetClassNameW(hwnd, buf, 256) or buf.value != cls:
                    return True
            n = user32.GetWindowTextLengthW(hwnd)
            if n:
                buf = ctypes.create_unicode_buffer(n + 1)
                user32.GetWindowTextW(hwnd, buf, n + 1)
                if match(buf.value):
                    found.append(hwnd)
                    return False
        return True

    deadline = time.time() + wait
    while True:
        found.clear()
        user32.EnumWindows(each, 0)
        if found or time.time() >= deadline:
            break
        time.sleep(0.1)
    return found[0] if found else 0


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
                  focus: bool = True, reuse: bool = True, cwd: Path | None = None) -> str:
    """Открыть сессию в терминале: `claude attach <sid>` или, для ревьюера, `opencode -s <sid>`.
    В Windows Terminal — вкладкой общего окна aiflow с заголовком задачи. Если вкладка этой сессии уже
    на виду — вывести её окно на передний план. reuse=False — сессия только что запущена: вкладка с тем же
    заголовком принадлежит прежней сессии, и её не выводим, а открываем новую. Возвращает, где открыли."""
    if not re.fullmatch(r"[A-Za-z0-9][\w\-]{0,100}", sid):
        raise aiflow.AiflowError(L("некорректный id сессии", "invalid session id"))
    if tool == "opencode":
        exe = aiflow.opencode_exe()
        if not exe:
            raise aiflow.AiflowError(L("opencode не найден", "opencode is not found"))
        return _open_tab(root, [exe, "-s", sid], title or L(f"ревьюер {sid}", f"reviewer {sid}"), f"opencode -s {sid}")
    claude = shutil.which("claude") or "claude"
    if tool == "resume":  # разговор остановленной сессии; cwd — рабочая копия задачи, пока она есть
        return _open_tab(cwd or root, [claude, "--resume", sid], title or f"aiflow {sid}", f"claude --resume {sid}", exact)
    return _open_tab(root, [claude, "attach", sid], title or f"aiflow {sid}", f"claude attach {sid}", exact, focus, reuse)


def _open_tab(root: Path, command: list[str], title: str, manual: str, exact: bool = False, focus: bool = True,
              reuse: bool = True) -> str:
    """focus=False — открывает очередь, а не человек: передний план остаётся у окна, где человек работает.
    reuse=False — не искать открытую вкладку с этим заголовком: она от прежней сессии."""
    claude, sid = command[0], command[-1]
    attach = command[1:-1]
    if os.name == "nt":
        prev = 0
        if not focus:
            import ctypes
            prev = ctypes.windll.user32.GetForegroundWindow()  # type: ignore[attr-defined]
        elif reuse and _win_focus(title, exact=exact):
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
    # Устаревшие сессии запрос панели ждёт столько секунд (`claude agents` обычно отвечает за доли секунды).
    # Так было: запрос отдавал старые сессии и только запускал обновление — панель отставала на целый опрос,
    # а в фоновой вкладке, которую браузер будит раз в минуту, на минуты.
    STALE_WAIT = 3

    def __init__(self, store: aiflow.Store):
        self.store = store
        self.lock = threading.Lock()
        self.sessions: dict = {}
        self.sessions_at = 0.0
        self.loaded = False
        self.refreshing = False
        self.done = threading.Event()
        self.done.set()
        self.repo_url: str | None = _repo_urls().get(str(store.root))

    def _adopt(self) -> None:
        """Взять ответ `claude agents`, прочитанный позже нашего (проходом очереди). Под self.lock."""
        recent = aiflow_tools.recent_agents(self.store.root)
        if recent and recent[0] > self.sessions_at:
            self.sessions_at, self.sessions, self.loaded = recent[0], recent[1], True

    def refresh(self) -> None:
        """Обновить в фоне, если устарело; не больше одного обновления за раз."""
        with self.lock:
            self._adopt()
            if self.refreshing or time.time() - self.sessions_at <= self.SESSIONS_TTL:
                return
            self.refreshing = True
            self.done.clear()
        threading.Thread(target=self._refresh, daemon=True).start()

    def _refresh(self) -> None:
        try:
            try:
                sessions = aiflow.Claude(self.store.root).agents()
            except aiflow.AiflowError:
                sessions = self.sessions
            with self.lock:
                self.sessions, self.loaded = sessions, True
            self.done.set()  # запрос панели ждёт только сессии, адрес репозитория (gh) подождёт до следующего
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
            self.done.set()  # и при сбое: иначе каждый запрос панели ждал бы STALE_WAIT

    def state(self) -> dict:
        self.refresh()
        if self.loaded:  # первую загрузку не ждём: после загрузки системы `claude agents` идёт секунды
            self.done.wait(self.STALE_WAIT)
        with self.lock:
            sessions, loaded = self.sessions, self.loaded
        st = aiflow.build_state(self.store, sessions, self.repo_url or "")
        st["sessions_loading"] = not loaded
        return st


def build_project_state(key: str, store: aiflow.Store, cache) -> dict:
    """Проект в /api/state панели (и в снимке для aiflow-server); cache(key, store) → _Cache."""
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
<style>body{margin:0;padding:24px;font:14px "Mona Sans VF","Inter Variable",-apple-system,BlinkMacSystemFont,"Segoe UI","Noto Sans",Helvetica,Arial,sans-serif,"Apple Color Emoji","Segoe UI Emoji";background:#f4f4f1;color:#222}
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
    Открываются только адреса http и https. Не через webbrowser: он слушает переменную BROWSER. Так было: службу
    перезапустили из сессии Claude Code, где BROWSER=true, webbrowser.open запускал `true` и отвечал «открыто»,
    а ссылки PR в панели перестали открываться совсем."""
    if urlsplit(url).scheme not in ("http", "https"):
        return False
    try:
        if sys.platform == "win32":
            os.startfile(url)  # noqa: S606 — обработчик ссылок, выбранный в системе
        else:
            subprocess.Popen(["open" if sys.platform == "darwin" else "xdg-open", url],
                             stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    except OSError:
        return False
    return True


def open_folder(path) -> bool:
    """Папка проекта — в файловом менеджере системы. Путь не проходит через оболочку."""
    path = Path(path)
    if not path.is_dir():
        return False
    try:
        if sys.platform == "win32":
            os.startfile(str(path))  # noqa: S606
            threading.Thread(target=_raise_explorer, args=(path,), daemon=True).start()
        else:
            subprocess.Popen(["open" if sys.platform == "darwin" else "xdg-open", str(path)],
                             stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    except OSError:
        return False
    return True


def _explorer_title_matches(title: str, path: Path) -> bool:
    """Заголовок окна Проводника — имя папки или полный путь (настройка Проводника), в Windows 11 с хвостом
    « - Проводник» / « - File Explorer»."""
    title = title.strip().lower()
    for t in {(path.name or str(path)).lower(), str(path).lower()}:
        if title == t or any(title.startswith(t + sep) for sep in (" - ", " — ", " – ")):
            return True
    return False


def _raise_explorer(path: Path, wait: float = 5.0) -> None:
    """Окно Проводника с папкой — на передний план. Панель служит фоновый процесс: окно, которое открыл
    os.startfile, Windows оставляет за браузером и только мигает кнопкой на панели задач; уже открытая папка
    тоже не выходит вперёд. Окно ищется по классу и заголовку, пока не появится (до wait секунд), и выходит
    вперёд так же, как окна терминала (_win_raise)."""
    try:
        hwnd = _win_find(lambda text: _explorer_title_matches(text, path), wait, cls="CabinetWClass")
        if hwnd:
            _win_raise(hwnd)
    except (OSError, AttributeError, ValueError):
        return


FONT_DIR = Path(__file__).resolve().parent.parent / "web" / "fonts"


def font_file(name: str) -> bytes | None:
    """Файл шрифта из web/fonts по имени: только .woff2 прямо в этой папке."""
    if not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9._-]*\.woff2", name):
        return None
    p = FONT_DIR / name
    return p.read_bytes() if p.is_file() else None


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

    actions = aiflow_actions.Actions(stores, wake, service=service, models=models, lock=lock)

    def project_state(key: str, store: aiflow.Store) -> dict:
        return build_project_state(key, store, cache)

    class Handler(BaseHTTPRequestHandler):
        def log_message(self, *a):  # тишина в stdout монитора
            pass

        def _send(self, code: int, body: bytes, ctype: str, headers: dict | None = None,
                  cache_control: str = "no-store") -> None:
            self.send_response(code)
            self.send_header("Content-Type", ctype)
            for name, value in (headers or {}).items():
                self.send_header(name, value)
            self.send_header("Content-Length", str(len(body)))
            self.send_header("Cache-Control", cache_control)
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
            if url.path.startswith("/fonts/"):
                data = font_file(url.path[len("/fonts/"):])
                if data is None:
                    return self._send(404, b"not found", "text/plain")
                return self._send(200, data, "font/woff2", cache_control="public, max-age=86400")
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
                        elif t.get("state") not in aiflow.TERMINAL and t.get("state") != "answered":
                            active += 1
                return self._json(200, {"waiting": waiting, "projects": names, "active": active, "paused": paused})
            if url.path == "/api/wait":
                # долгий опрос: ответ приходит, как только служба сообщила об изменении очереди (или через 25 с)
                try:
                    gen = int(parse_qs(url.query).get("gen", [""])[-1])
                except ValueError:
                    return self._json(200, {"gen": svc.wait_changed(-1, 0)})
                return self._json(200, {"gen": svc.wait_changed(gen, 25)})
            if url.path == "/api/state":
                import aiflow_node
                return self._json(200, {"version": aiflow.BUILD, "lang": aiflow.lang(), "service": service, "now": aiflow.iso(),
                                        "node": aiflow_node.panel_info(),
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
                        for k, v in add["lines"].items():
                            into["lines"][k] += v
                        for k in ("cost", "tokens", "finished_tokens", *aiflow_view.DAILY_CACHE):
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
                import aiflow_usage
                if not entry and st and t:
                    import aiflow_view  # сессия ревьюера opencode: её переписка — в базе opencode
                    rv = next((s for s in aiflow_view.reviewer_sessions(st, t["id"]) if s["id"] == q.get("sid")), None)
                    if rv:
                        said, count, found = aiflow_usage.opencode_messages(rv["id"])
                        return self._json(200, {"id": rv["id"], "name": "reviewer", "model": rv.get("model"),
                                                "started_at": rv.get("started_at"), "messages": said,
                                                "total": count, "found": found})
                if not entry:
                    return self._json(404, {"error": L("нет такой сессии у задачи", "the task has no such session")})
                every = [e.get("session_id") for lst in ((t or {}).get("sessions") or {}).values() for e in lst
                         if isinstance(e, dict) and e.get("session_id")]
                if q.get("agent"):  # переписка сабагента (Explore и т. п.), вызванного этой сессией
                    said, count, found = aiflow_usage.subagent_messages(q["agent"], every)
                    return self._json(200, {"agent": q["agent"], "messages": said, "total": count, "found": found})
                messages, total = aiflow_usage.transcript_messages(entry.get("session_id"), related=every)
                return self._json(200, {"id": entry["id"], "name": entry.get("name") or "", "model": entry.get("model"),
                                        "started_at": entry.get("started_at"), "messages": messages, "total": total,
                                        "found": bool(aiflow_usage.transcript_path(entry.get("session_id")))})
            if url.path == "/api/script_log":
                # вывод команды after_merge: только локально, с токеном панели; в снимок для сервера не идёт
                if self.headers.get("X-Aiflow-Token") != token:
                    return self._json(403, {"error": "forbidden"})
                q = {k: v[-1] for k, v in parse_qs(url.query).items()}
                st = stores().get(q.get("project") or "")
                t = st.task(q.get("id") or "") if st else None
                am = (t or {}).get("after_merge")
                cmds = [str(c) for c in ((st.config() if st else {}).get("after_merge") or []) if str(c).strip()]
                idx = q.get("index") or ""
                if (not st or not t or not isinstance(am, dict) or q.get("hook") != "after_merge"
                        or not idx.isdigit() or int(idx) >= len(cmds)):
                    return self._json(404, {"error": L("нет такого скрипта у задачи", "the task has no such script")})
                i = int(idx)
                rows = am.get("scripts") or []
                status = rows[i].get("status") if i < len(rows) and isinstance(rows[i], dict) else None
                path = st.runs / t["id"] / "after_merge" / f"{i}.log"
                if not path.is_file():
                    return self._json(200, {"text": "", "truncated": False, "size": 0, "status": status, "missing": True})
                size = path.stat().st_size
                cap = 200 * 1024
                with open(path, "rb") as f:
                    if size > cap:
                        f.seek(size - cap)
                    data = f.read(cap)
                return self._json(200, {"text": data.decode("utf-8", errors="replace"), "truncated": size > cap,
                                        "size": size, "status": status})
            if url.path == "/api/settings":
                q = parse_qs(url.query)
                project = (q.get("project") or [""])[0]
                st = stores().get(project)
                if not st or not st.initialized:
                    return self._json(404, {"error": L("нет такого проекта", "no such project")})
                return self._json(*actions.run({"action": "get_settings", "project": project,
                                                "refresh": q.get("refresh") == ["1"]}, origin=aiflow_actions.PANEL))
            if url.path == "/api/version":
                return self._json(*actions.run({"action": "get_version"}, origin=aiflow_actions.PANEL))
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
            except (ValueError, OSError) as e:
                return self._json(400, {"error": str(e)})
            return self._json(*actions.run(body, origin=aiflow_actions.PANEL))

    srv = ThreadingHTTPServer(("127.0.0.1", port), Handler)
    srv.daemon_threads = True
    threading.Thread(target=srv.serve_forever, daemon=True, name="aiflow-ui").start()
    return srv, f"http://127.0.0.1:{port}/"
