"""Служба aiflow: один фоновый процесс на пользователя ведёт очереди всех зарегистрированных
проектов и держит общую панель. Не зависит от сессий Claude: её поднимает `aiflow up`,
монитор сессии оркестратора или автозапуск при входе в систему."""
from __future__ import annotations

import hashlib
import json
import os
import subprocess
import sys
import threading
import time
from pathlib import Path
from xml.sax.saxutils import escape as xml_escape

import aiflow
import aiflow_events
from aiflow import AiflowError, FileLock, L, Store, iso, pid_alive, read_json, write_json

DEFAULT_PORT = 8765
PANEL_RETRY_SECONDS = 30


def home() -> Path:
    return Path(os.environ.get("AIFLOW_HOME") or Path.home() / ".aiflow")


def norm(root) -> str:
    return str(Path(root).resolve())


def project_key(root) -> str:
    return hashlib.sha1(os.path.normcase(norm(root)).encode("utf-8")).hexdigest()[:10]


# ---------------------------------------------------------------- реестр проектов

def _registry_path() -> Path:
    return home() / "projects.json"


def _entries() -> list[dict]:
    data = read_json(_registry_path(), {}) or {}
    return [e for e in data.get("projects") or [] if isinstance(e, dict) and e.get("root")]


def projects() -> list[str]:
    out, seen = [], set()
    for e in _entries():
        k = project_key(e["root"])
        if k not in seen:
            seen.add(k)
            out.append(norm(e["root"]))
    return out


def _edit_registry(change) -> bool:
    """Изменить реестр под lock'ом: change(list[dict]) -> list[dict] | None (None — без изменений)."""
    home().mkdir(parents=True, exist_ok=True)
    lock = FileLock(home() / "projects.lock", stale_minutes=1)
    if not lock.acquire(wait_seconds=10):
        raise AiflowError(L("реестр проектов занят, повторите", "the project registry is busy, try again"))
    try:
        new = change(_entries())
        if new is None:
            return False
        write_json(_registry_path(), {"projects": new})
        return True
    finally:
        lock.release()


def register(root) -> bool:
    """Добавить проект в реестр службы. True, если его там не было."""
    key = project_key(root)
    return _edit_registry(lambda es: None if any(project_key(e["root"]) == key for e in es)
                          else es + [{"root": norm(root), "added_at": iso()}])


def forget(root) -> bool:
    key = project_key(root)

    def change(es):
        rest = [e for e in es if project_key(e["root"]) != key]
        return rest if len(rest) != len(es) else None
    return _edit_registry(change)


def panel_token() -> str:
    """Токен панели службы переживает её перезапуск: открытая страница не ловит forbidden."""
    return _token("panel.token")


def notify_token() -> str:
    """Токен приёма внешних событий (POST /api/notify). Отдельный от панели: он уходит в настройки чужих
    инструментов (адрес вебхука), и с ним нельзя ничего, кроме дополнения задачи."""
    return _token("notify.token")


def _token(name: str) -> str:
    import secrets
    p = home() / name
    try:
        tok = p.read_text(encoding="utf-8").strip()
        if len(tok) >= 24:
            return tok
    except (OSError, ValueError):
        pass
    tok = secrets.token_urlsafe(24)
    try:
        p.parent.mkdir(parents=True, exist_ok=True)
        tmp = p.with_name(f"{name}.{os.getpid()}")
        tmp.write_text(tok, encoding="utf-8")
        try:
            os.chmod(tmp, 0o600)
        except OSError:
            pass
        os.replace(tmp, p)
    except OSError:
        pass  # не записали — токен живёт до перезапуска, как раньше
    return tok


def global_config() -> dict:
    cfg = {"ui_port": DEFAULT_PORT}
    cfg.update(read_json(home() / "config.json", {}) or {})
    return cfg


def settle_lang() -> str:
    """Language for an installation made before the interface had a choice: it was Russian, so it stays
    Russian. A new installation (no projects yet) gets English. Written once to ~/.aiflow/config.json;
    the panel setting changes it."""
    path = home() / "config.json"
    cfg = read_json(path, {}) or {}
    if not isinstance(cfg, dict) or cfg.get("lang") in aiflow.LANGS:
        return aiflow.lang()
    cfg["lang"] = "ru" if _entries() else "en"
    try:
        write_json(path, cfg)
    except OSError:
        pass
    aiflow.forget_lang()
    return cfg["lang"]


def set_lang(value: str) -> None:
    """Change the interface language (panel setting)."""
    if value not in aiflow.LANGS:
        raise AiflowError(aiflow.L(f"неизвестный язык {value!r}: en или ru", f"unknown language {value!r}: en or ru"))
    path = home() / "config.json"
    cfg = read_json(path, {}) or {}
    cfg["lang"] = value
    path.parent.mkdir(parents=True, exist_ok=True)
    write_json(path, cfg)
    aiflow.forget_lang()


# ---------------------------------------------------------------- процесс службы

def _version_tuple(v) -> tuple:
    try:
        return tuple(int(x) for x in str(v).split("."))
    except ValueError:
        return (0,)


def newest_install(plugin_root: Path | None = None) -> tuple[str, Path]:
    """Самая новая установленная версия плагина и её aiflow.py. Версии лежат рядом:
    …/aiflow/<версия>/scripts/aiflow.py. Служба должна быть одна и самой новой, кто бы её ни поднимал:
    монитор старой сессии, оставшийся в памяти, иначе оживил бы службу своей давней версии."""
    root = Path(plugin_root or aiflow.PLUGIN_ROOT)
    own = (aiflow.VERSION, root / "scripts" / "aiflow.py")
    best = own
    for script in root.parent.glob("*/scripts/aiflow.py"):
        rank = aiflow.install_rank(script.parent.parent)
        if _version_tuple(rank) > _version_tuple(best[0]):
            best = (rank, script)
    return best


def build_of(data: dict | None) -> str:
    """Версия работающей службы для человека: SHA или номер. Служба до 0.3 пишет в lock только номер."""
    data = data or {}
    return str(data.get("build") or data.get("version") or "?")


def _lock() -> FileLock:
    return FileLock(home() / "service.lock", stale_minutes=0)


def info() -> dict | None:
    """Работающая служба: {pid, version, port, panel_error, ...} или None.
    Версия пишется в lock при старте; port появляется, когда служба подняла панель."""
    data = _lock().data()
    if not data:
        return None
    extra = read_json(home() / "service.json", {}) or {}
    if int(extra.get("pid") or 0) == int(data["pid"]):
        data = {**extra, **data}
    return data


def panel_url(data: dict | None = None) -> str:
    data = data if data is not None else info()
    port = (data or {}).get("port")
    if not port:
        return ""
    return f"http://127.0.0.1:{port}/"


def task_open_url(key: str, tid: str, base: str | None = None, app: bool | None = None) -> str:
    """Ссылка, по которой открывается сессия задачи; key — ключ проекта, который панель шлёт в действиях.
    "" — у службы нет порта панели. Токена в ссылке нет: открытие его не требует.
    app (None — посмотреть в реестре): адрес aiflow://open?… зарегистрирован в системе — сессию по клику открывает
    служба (open_url), без браузера. Так было: ссылка http://127.0.0.1:…/#open=… из ответа координатора
    открывалась вкладкой браузера с панелью вместо сессии. Иначе — адрес панели (#open=…, openFromLink в ui.html)."""
    from urllib.parse import urlencode
    base = panel_url() if base is None else base
    if not base:
        return ""
    if protocol_registered() if app is None else app:
        return f"{aiflow.APP_SCHEME}://open?" + urlencode({"id": tid, "project": key})
    return f"{base}#" + urlencode({"open": tid, "project": key})


def _toast_panel(store) -> dict | None:
    """Для системного уведомления: панель службы, проект события и то, что нужно его кнопкам."""
    url = panel_url()
    if not url:
        return None
    try:
        tasks = store.tasks()
        prs = {t["id"]: t["pr"] for t in tasks if t.get("pr")}
        questions = {t["id"]: len(t["plan_questions"]) for t in tasks if t.get("plan_questions")}
    except Exception:
        prs, questions = {}, {}
    repo = (read_json(home() / "repo_urls.json", {}) or {}).get(str(store.root)) or ""
    return {"url": url, "project": project_key(store.root), "token": panel_token(), "repo_url": repo, "prs": prs,
            "questions": questions, "app_links": protocol_registered()}


def _python(windowless: bool = False) -> str:
    py = Path(sys.executable)
    if windowless and os.name == "nt" and (py.parent / "pythonw.exe").is_file():
        return str(py.parent / "pythonw.exe")
    return str(py)


def _spawn_wmi() -> bool:
    """Windows: запустить службу через WMI (Win32_Process.Create). Процесс создаёт системная служба WMI,
    а не мы, поэтому он не попадает в job-объект того, кто его запросил. Приложение Claude держит свои
    сессии в job-объекте без права выхода: служба, поднятая из такой сессии обычным способом, погибала
    при закрытии приложения. Окружения WMI не передаёт — PATH несёт запускалка (как при автозапуске)."""
    import shutil
    ps = shutil.which("powershell.exe") or shutil.which("powershell")
    if not ps:
        return False
    try:
        launcher = _write_launcher()
        env = dict(os.environ, AIFLOW_SPAWN_CMD=f'"{_python(windowless=True)}" "{launcher}"', AIFLOW_SPAWN_CWD=str(home()))
        script = ("$r = Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments "
                  "@{CommandLine=$env:AIFLOW_SPAWN_CMD; CurrentDirectory=$env:AIFLOW_SPAWN_CWD}; exit [int]$r.ReturnValue")
        p = subprocess.run([ps, "-NoProfile", "-NonInteractive", "-Command", script], env=env, timeout=40,
                           stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                           creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
        return p.returncode == 0
    except (OSError, subprocess.SubprocessError):
        return False


def spawn(via_helper: bool = True) -> None:
    """Запустить службу отдельным процессом. Через промежуточный процесс, который сразу
    выходит: у службы не остаётся живого родителя, и завершение дерева процессов того,
    кто её запустил (например, инструмента Monitor), её не заденет."""
    home().mkdir(parents=True, exist_ok=True)
    if via_helper and os.name == "nt" and _spawn_wmi():
        return
    script = newest_install()[1] if via_helper else Path(aiflow.__file__)
    cmd = [_python(), "-X", "utf8", str(script.resolve()), "service"]
    if via_helper:
        cmd.append("--spawn")
    env = aiflow.claude_env()
    env["PYTHONUTF8"] = "1"
    with (home() / "service.log").open("ab") as log:
        kw: dict = {"cwd": str(home()), "stdin": subprocess.DEVNULL, "stdout": log, "stderr": log,
                    "close_fds": True, "env": env}
        if os.name == "nt":
            base = subprocess.DETACHED_PROCESS | subprocess.CREATE_NEW_PROCESS_GROUP
            try:  # выйти из job-объекта родителя, если он это позволяет
                subprocess.Popen(cmd, creationflags=base | subprocess.CREATE_BREAKAWAY_FROM_JOB, **kw)
            except OSError:
                subprocess.Popen(cmd, creationflags=base, **kw)
        else:
            subprocess.Popen(cmd, start_new_session=True, **kw)


def _down_marker() -> Path:
    return home() / "service.down"


def stopped_by_user() -> bool:
    return _down_marker().is_file()


def stop(mark_down: bool = True) -> bool:
    """Остановить службу. mark_down — пользователь остановил её сам: мониторы сессий
    не поднимают её снова, пока он не попросит (aiflow up, /aiflow:intake, /aiflow:resume)."""
    if mark_down:
        home().mkdir(parents=True, exist_ok=True)
        _down_marker().write_text(iso(), encoding="utf-8")
    data = info()
    if not data:
        return False
    pid = int(data["pid"])
    # Замена службы новой версией не должна убивать ревьюеров, которых запустила старая: ревью плана идёт
    # десятки минут, и его результат пропадал при каждом обновлении. Потомков гасит только остановка человеком.
    ok = aiflow._kill(pid, tree=mark_down)
    if ok:
        for name in ("service.json", "service.lock"):
            path = home() / name
            if int((read_json(path, {}) or {}).get("pid") or 0) == pid:  # не трогать файлы новой службы
                path.unlink(missing_ok=True)
    return ok


def outdated(data: dict | None) -> bool:
    """Работающая служба старше самой новой установленной версии плагина."""
    return bool(data and data.get("version")
                and _version_tuple(data["version"]) < _version_tuple(newest_install()[0]))


def ensure(wait: float = 20) -> dict:
    """Служба работает и не старше самой новой установленной версии плагина: иначе (пере)запустить.
    Явный запрос пользователя: снимает отметку «остановлена вручную»."""
    _down_marker().unlink(missing_ok=True)
    data = info()
    if data and outdated(data):
        stop(mark_down=False)
        data = None
    if not data:
        spawn()
    deadline = time.time() + wait
    while True:
        data = info()
        if data and data.get("version") and ("port" in data or time.time() >= deadline):
            return data  # port появляется, когда служба закончила старт (поднялась панель или нет)
        if time.time() >= deadline:
            raise AiflowError(L(f"служба aiflow не запустилась, см. {home() / 'service.log'}",
                                f"the aiflow service did not start, see {home() / 'service.log'}"))
        time.sleep(0.2)


def _foreign_monitor(store: Store) -> int:
    """pid монитора сессии старой версии, который держит проект, или 0."""
    pid = FileLock(store.runs / "monitor.lock").owner()
    svc = info()
    return pid if pid and pid != os.getpid() and (not svc or pid != int(svc["pid"])) else 0


def _warm_daily(days: int = 90) -> None:
    """Прочитать журналы сессий за период графиков, пока их никто не ждёт. Разобранные журналы служба держит
    в памяти, и после её перезапуска (каждое обновление плагина) первая вкладка «Статистика» ждала разбора
    тысячи журналов — 5–20 секунд. 90 дней — самый длинный период панели: короче берут те же журналы."""
    import aiflow_view
    for root in projects():
        try:
            st = Store(Path(root))
            if st.initialized:
                aiflow_view.build_daily(st, days)
        except Exception:  # прогрев — не работа: ошибка в нём ничего не должна ломать
            continue


class _Panel:
    def __init__(self, wake: threading.Event):
        self.wake = wake
        self.srv = None
        self.port = int(global_config().get("ui_port") or 0)
        self.error = ""
        self.tried = 0.0

    def ensure(self) -> None:
        if self.srv or not self.port or time.time() - self.tried < PANEL_RETRY_SECONDS:
            return
        self.tried = time.time()
        from aiflow_ui import start_server
        try:
            self.srv, _ = start_server(lambda: [Store(Path(r)) for r in projects()], self.port, self.wake, service=True)
            self.error = ""
            threading.Thread(target=_warm_daily, daemon=True, name="aiflow-warm-daily").start()
        except OSError as e:
            self.error = L(f"порт {self.port} занят ({e.strerror or e}); повтор через {PANEL_RETRY_SECONDS} с",
                           f"port {self.port} is busy ({e.strerror or e}); retry in {PANEL_RETRY_SECONDS} s")

    def shutdown(self) -> None:
        if self.srv:
            self.srv.shutdown()
            self.srv.server_close()


def _start_tray(panel: _Panel) -> bool:
    """Значок в области уведомлений Windows (tray: false в ~/.aiflow/config.json — без него)."""
    if os.name != "nt" or not panel.srv or global_config().get("tray", True) is False:
        return False
    import aiflow_tray
    return aiflow_tray.start_tray(f"http://127.0.0.1:{panel.port}", os.getpid(), home(), (_browser() or [""])[0],
                                  _python(windowless=True), Path(aiflow.__file__).resolve())


def app_installed() -> bool:
    import aiflow_tray
    return aiflow_tray.installed_app(home()) is not None


def drop_old_shortcut() -> bool:
    import aiflow_tray
    return aiflow_tray.drop_old_shortcut(home())


def _write_info(panel: _Panel) -> None:
    write_json(home() / "service.json", {
        "pid": os.getpid(), "version": aiflow.VERSION, "build": aiflow.BUILD, "script": str(Path(aiflow.__file__).resolve()),
        "port": panel.port if panel.srv else 0, "panel_error": panel.error, "started_at": iso()})


TICK_ERROR = "tick_error.json"  # сбой последнего прохода очереди: пишет служба, показывает панель
TICK_ERROR_NOTIFY_AFTER = 2  # уведомлять со второго сбоя подряд
WAKE_GAP = 120  # проход цикла занял больше (обычно ~5 с) — компьютер спал
WAKE_QUIET = 90  # столько после пробуждения уведомления копятся и потом приходят одним


# Сигнал «очередь изменилась» для панели (долгий опрос /api/wait): панель отставала от системного уведомления
# до 5 секунд, потому что узнавала о событии только своим опросом.
_CHANGES = threading.Condition()
_GEN = 0


def changed() -> None:
    """Состояние очереди изменилось (проход дал события): разбудить панели, ждущие в /api/wait."""
    global _GEN
    with _CHANGES:
        _GEN += 1
        _CHANGES.notify_all()


def wait_changed(gen: int, timeout: float) -> int:
    """Ждать, пока счётчик не станет отличаться от gen, но не дольше timeout; → текущий счётчик."""
    with _CHANGES:
        _CHANGES.wait_for(lambda: _GEN != gen, timeout=timeout)
        return _GEN


class Toasts:
    """Уведомления всех проектов за проход цикла службы показываются вместе: больше трёх — одно общее.
    После сна компьютера проходы всех проектов разом догоняют пропущенное, а сеть ещё не поднялась
    (проходы падают): уведомления копятся WAKE_QUIET секунд и приходят одним, а сбои проходов
    за это время не уведомляют вовсе — они обычно проходят сами, как только сеть вернётся."""

    def __init__(self, clock=time.time):
        self.clock = clock
        self.items: list[dict] = []
        self.quiet_until = 0.0
        self.last = clock()

    def loop(self) -> None:
        """Начало прохода цикла: долгий перерыв с прошлого — сон компьютера."""
        now = self.clock()
        if now - self.last > WAKE_GAP:
            self.quiet_until = now + WAKE_QUIET
        self.last = now

    def quiet(self) -> bool:
        return self.clock() < self.quiet_until

    def add(self, items: list[dict]) -> None:
        now = time.time()
        self.items += [dict(it, at=now) for it in items]

    def flush(self) -> None:
        if self.items and not self.quiet():
            # пока уведомление ждало конца круга (или тишины после сна), задачей уже занялись в панели — не показывать
            items, self.items = [it for it in self.items if not handled_since(it.get("tag"), it["at"])], []
            if items:
                changed()  # до показа: show_toasts запускает PowerShell, панель не должна идти позже уведомления
                aiflow.show_toasts(items)
                with _HANDLED_LOCK:
                    _SHOWN.update(it["tag"] for it in items if it.get("tag"))


# Синхронизация системных уведомлений с панелью: задачей, которой занялись в панели (одобрили план, открыли
# сессию, повторили…), уже не нужны её уведомления — ни показанные (их убирает clear_toasts), ни ждущие показа.
_HANDLED: dict[tuple[str, str], float] = {}  # метка уведомления (toast_tag) → когда задачей занялись в панели
_SHOWN: set[tuple[str, str]] = set()  # метки показанных уведомлений, которые ещё могут висеть в центре уведомлений
_HANDLED_LOCK = threading.Lock()
HANDLED_KEEP = 3600
# панель видит, что задача ждёт вас, раньше прохода очереди (ответа ждёт живая сессия): действие за столько секунд
# до события тоже снимает его уведомление
HANDLED_BEFORE = 90


def handled(project: str, task: str) -> None:
    """Пользователь занялся задачей в панели: убрать её уведомления и не показывать накопленные."""
    tag = aiflow.toast_tag(project, task)
    if not tag:
        return
    now = time.time()
    with _HANDLED_LOCK:
        for k in [k for k, at in _HANDLED.items() if now - at > HANDLED_KEEP]:
            _HANDLED.pop(k)
        _HANDLED[tag] = now
        shown = tag in _SHOWN
        _SHOWN.discard(tag)
    if shown:
        aiflow.clear_toasts(tag)


def handled_since(tag, at: float) -> bool:
    if not tag:
        return False
    with _HANDLED_LOCK:
        return _HANDLED.get(tuple(tag), 0) >= at - HANDLED_BEFORE


def _tick_project(root: str, held: dict, next_at: dict, errors: dict, warned: set, forced: bool, many: bool,
                  toasts: Toasts) -> bool:
    """→ True, если проход выполнен (и тогда, когда он кончился сбоем)."""
    k = project_key(root)
    store = Store(Path(root))
    if not store.initialized:
        return False
    if k not in held:
        lk = FileLock(store.runs / "monitor.lock", stale_minutes=0)
        if not lk.acquire():
            other = _foreign_monitor(store)
            if other and k not in warned:
                warned.add(k)
                store.event("error", None, L(f"проект ведёт монитор сессии старой версии (pid {other}), "
                                             "служба его не трогает: aiflow stop в каталоге проекта или перезапустите ту сессию",
                                             f"the project is run by a session monitor of an older version (pid {other}); "
                                             "the service leaves it alone: run aiflow stop in the project folder or restart that session"))
            return False
        held[k] = lk
        warned.discard(k)
    if not forced and time.time() < next_at.get(k, 0):
        return False
    cfg = aiflow.DEFAULT_CONFIG
    ran = True
    try:
        cfg = store.config()
        events = aiflow.run_tick_now(store, wait=0)
        errors.pop(k, None)
        # всегда, а не только когда сбой помнит эта служба: после перезапуска службы надпись иначе висела бы вечно
        (store.runs / TICK_ERROR).unlink(missing_ok=True)
        if events:
            changed()  # панель обновится сразу, не дожидаясь конца круга
        toasts.add(aiflow.toast_items(cfg, events, store.root.name if many else None, _toast_panel(store)))
    except aiflow.TickBusy:
        ran = False  # проход уже идёт (aiflow tick вручную) — в следующий раз
    except Exception as e:  # ошибка проекта не должна останавливать службу и другие проекты
        reason = str(e) if isinstance(e, AiflowError) else repr(e)
        text = L(f"сбой прохода очереди: {reason}", f"queue pass failed: {reason}")
        if isinstance(e, aiflow.TaskErrors):
            # проход дошёл до конца, упала обработка отдельных задач: события остальных показываем, как обычно,
            # а сбой висит на карточке проекта, пока задача не пройдёт
            text = reason
            if e.events:
                changed()
            toasts.add(aiflow.toast_items(cfg, e.events, store.root.name if many else None, _toast_panel(store)))
        prev = errors.get(k) or {}
        err = errors[k] = {"text": text, "count": int(prev.get("count") or 0) + 1, "since": prev.get("since") or aiflow.iso(),
                           "at": aiflow.iso(), "notified": bool(prev.get("notified"))}
        try:
            # панель показывает сбой на карточке проекта, пока проход не пройдёт: одного события внизу списка мало
            aiflow.write_json(store.runs / TICK_ERROR, err)
            if prev.get("text") != text:  # в журнал — один раз, пока ошибка не сменится
                store.event("error", None, text)
            changed()  # карточка проекта показывает сбой
            # уведомление — только если сбой повторился: разовое зависание gh проходит само на следующем проходе,
            # и уведомление вело в панель, где уже всё в порядке. Сразу после сна компьютера — не уведомлять:
            # сеть ещё поднимается, сбой пройдёт сам; не прошёл — уведомим, когда тишина кончится
            if err["count"] >= TICK_ERROR_NOTIFY_AFTER and not err["notified"] and not toasts.quiet():
                err["notified"] = True
                toasts.add(aiflow.toast_items(cfg, [{"kind": "error", "text": text}], store.root.name,
                                              _toast_panel(store)))
        except Exception:
            pass
    try:
        interval = max(10, int(cfg.get("tick_seconds", 45)))
    except (TypeError, ValueError):
        interval = 45
    next_at[k] = time.time() + interval
    return ran


def sources_config() -> list[dict]:
    """Источники внешних событий (aiflow_events): sources в ~/.aiflow/config.json, по умолчанию agentation.
    agentation_url — настройка 0.2.170: адрес сервера agentation, пустой — выключить."""
    cfg = global_config()
    if isinstance(cfg.get("sources"), list):
        return [x for x in cfg["sources"] if isinstance(x, dict) and x.get("type")]
    if "agentation_url" in cfg:
        return [{"type": "agentation", "url": cfg["agentation_url"]}] if cfg["agentation_url"] else []
    return [{"type": "agentation"}]


_URGENT: set[str] = set()
_URGENT_LOCK = threading.Lock()


def hurry(root, wake: threading.Event) -> None:
    """Пройти очередь проекта сразу: человек только что что-то в нём сделал (разрешил пути, снял задачу,
    дополнил её). Простого wake мало: служба проходит проекты по одному, и если этот проект в текущем круге уже
    пройден, команда ждала конца круга по всем проектам и ещё один проход — «два прохода» после клика."""
    with _URGENT_LOCK:
        _URGENT.add(project_key(root))
    wake.set()


def take_urgent() -> list[str]:
    with _URGENT_LOCK:
        keys = sorted(_URGENT)
        _URGENT.clear()
    return keys


def tick_round(roots: list[str], forced: bool, tick) -> list[str]:
    """Один круг службы по проектам: tick(root, forced). Проект из hurry проходит сразу, между проектами круга,
    а не после всех остальных; повторно в том же круге его обычный черёд не наступает. → ключи в порядке проходов."""
    by_key = {project_key(r): r for r in roots}
    done: list[str] = []

    def urgent() -> None:
        for k in take_urgent():
            if k in by_key:
                tick(by_key[k], True)
                done.append(k)

    for root in roots:
        urgent()
        k = project_key(root)
        if k not in done:
            tick(root, forced)
            done.append(k)
    urgent()
    return done


def poke(root) -> None:
    """Команду записали в очередь проекта, а проходы ведёт служба: попросить её пройти этот проект сразу
    (через панель, действие tick). Не вышло — команду возьмёт обычный проход."""
    try:
        base = panel_url(info())
        if base:
            panel_action(base, "tick", "", project_key(root))
    except Exception:
        pass


def submit_event(ev: dict, wake: threading.Event | None = None) -> dict:
    return aiflow_events.submit(projects(), ev, home(), wake.set if wake else None)


def _migrate_seen() -> None:
    """0.2.170 помнил доставленные аннотации agentation в agentation.json — теперь общий events-seen.json."""
    old = home() / "agentation.json"
    keys = (read_json(old, {}) or {}).get("seen") or {}
    if not keys:
        return
    f = home() / "events-seen.json"
    data = read_json(f, {}) or {}
    data["seen"] = {**{f"agentation:{k}": v for k, v in keys.items()}, **(data.get("seen") or {})}
    write_json(f, data)
    old.unlink(missing_ok=True)


def _start_sources(wake: threading.Event) -> list[str]:
    _migrate_seen()
    started = []
    known = aiflow_events.adapters()
    for cfg in sources_config():
        mod = known.get(cfg["type"])
        if not mod or not hasattr(mod, "run"):
            print(f"{iso()} источник событий {cfg['type']!r} неизвестен", flush=True)
            continue
        threading.Thread(target=mod.run, args=(cfg, projects, lambda ev: submit_event(ev, wake),
                                               lambda s: print(f"{iso()} {s}", flush=True)),
                         name=f"source-{cfg['type']}", daemon=True).start()
        started.append(cfg["type"])
    return started


UPGRADE_CHECK = 60


def newer_install(seen: dict) -> str | None:
    """Версия плагина новее этой службы, на которую пора перейти. Служба, поднятая автозапуском без сессий
    Claude, иначе работала бы на старой версии до перезагрузки. Новую версию ждём вторую проверку подряд:
    при первой обновление плагина могло ещё копироваться. Запуск — один раз на версию."""
    ver = newest_install()[0]
    if _version_tuple(ver) <= _version_tuple(aiflow.VERSION):
        seen.clear()
        return None
    if seen.get("version") != ver:
        seen["version"] = ver
        return None
    if seen.get("spawned") == ver:
        return None
    seen["spawned"] = ver
    return ver


def serve() -> int:
    """Цикл службы: проходы по всем проектам реестра и общая панель."""
    home().mkdir(parents=True, exist_ok=True)
    settle_lang()
    lock = _lock()
    if not lock.acquire(extra={"version": aiflow.VERSION, "build": aiflow.BUILD}):
        other = lock.data() or {}
        older = other.get("version") and _version_tuple(other["version"]) < _version_tuple(aiflow.VERSION)
        if older:
            # работает служба старой версии (её поднял монитор давней сессии): заменяем её собой
            print(f"{iso()} служба aiflow {build_of(other)} (pid {other.get('pid', '?')}) старше {aiflow.BUILD}: "
                  "останавливаю её и запускаюсь", flush=True)
            stop(mark_down=False)
        if not older or not lock.acquire(wait_seconds=10, extra={"version": aiflow.VERSION, "build": aiflow.BUILD}):
            other = lock.data() or other
            print(f"{iso()} служба aiflow уже работает (pid {other.get('pid', '?')}, версия {build_of(other)})",
                  flush=True)
            return 0
    import signal

    def _stop(*_):
        raise KeyboardInterrupt
    for sig in ("SIGTERM", "SIGHUP"):
        if hasattr(signal, sig):
            signal.signal(getattr(signal, sig), _stop)
    wake = threading.Event()
    panel = _Panel(wake)
    held: dict[str, FileLock] = {}
    next_at: dict[str, float] = {}
    errors: dict[str, dict] = {}
    warned: set[str] = set()
    toasts = Toasts()
    node = None
    try:
        panel.ensure()
        _write_info(panel)
        if os.name == "nt":
            drop_old_shortcut()
            try:
                # адреса aiflow://… — для кнопок уведомлений: http-адрес система отдала бы браузеру, а не приложению
                if register_protocol():
                    print(f"{iso()} адреса aiflow://… открывает эта служба (HKCU\\{PROTOCOL_KEY})", flush=True)
            except OSError as e:
                print(f"{iso()} адреса aiflow://… не зарегистрированы: {e}", flush=True)
        try:
            fresh = refresh_launchers()
            if fresh:
                print(f"{iso()} запускалки обновлены: {', '.join(fresh)}", flush=True)
        except OSError as e:
            print(f"{iso()} запускалки не обновлены: {e}", flush=True)
        try:
            healed = heal_autostart()
            if healed:
                print(f"{iso()} {healed}", flush=True)
        except (OSError, subprocess.SubprocessError) as e:
            print(f"{iso()} автозапуск не восстановлен: {e}", flush=True)
        tray = _start_tray(panel)
        _start_sources(wake)
        import aiflow_node
        started_at = iso()
        # клиент aiflow-server — свои потоки: проходы очереди сети не ждут; без node.json он только ждёт join
        node = aiflow_node.start(wake)
        print(f"{iso()} служба aiflow {aiflow.BUILD} запущена, панель: {panel_url(info()) or panel.error or 'выключена'}",
              flush=True)
        migrated: set[str] = set()
        upgrade: dict = {}
        checked = time.time()
        while True:
            if time.time() - checked >= UPGRADE_CHECK:
                checked = time.time()
                newer = newer_install(upgrade)
                if newer:
                    # новая служба остановит эту, когда займёт lock: перерыва в работе нет
                    shown = newest_install()[1].parent.parent.name  # имя папки установки: SHA или номер, а не ранг
                    print(f"{iso()} установлена версия {shown}: запускаю её вместо {aiflow.BUILD}", flush=True)
                    spawn()
            had_panel = bool(panel.srv)
            panel.ensure()
            if bool(panel.srv) != had_panel:
                _write_info(panel)
                tray = tray or _start_tray(panel)
            forced = wake.is_set()
            wake.clear()
            toasts.loop()
            roots = projects()
            keys = {project_key(r) for r in roots}
            for k in [k for k in held if k not in keys]:
                held.pop(k).release()
            many = len(roots) > 1

            def tick(root: str, force: bool, many: bool = many) -> None:
                if project_key(root) not in migrated:
                    migrated.add(project_key(root))
                    _migrate_config(root)
                if _tick_project(root, held, next_at, errors, warned, force, many, toasts):
                    try:
                        aiflow_node.record_pass(started_at)
                    except OSError:
                        pass
                    node.poke()

            tick_round(roots, forced, tick)
            toasts.flush()
            wake.wait(timeout=5)
    except KeyboardInterrupt:
        return 0
    finally:
        if node is not None:
            node.close()
        for lk in held.values():
            lk.release()
        panel.shutdown()
        if int((read_json(home() / "service.json", {}) or {}).get("pid") or 0) == os.getpid():
            (home() / "service.json").unlink(missing_ok=True)
        lock.release()


def _migrate_config(root) -> None:
    """Новые ключи настроек — в .aiflow/config.json проекта, один раз за запуск службы."""
    try:
        moved = aiflow.migrate_state_dir(Path(root))
        if moved:
            print(f"{iso()} {Path(root).name}: {moved}", flush=True)
    except Exception as e:
        print(f"{iso()} {Path(root).name}: папка runs/ не переименована в .aiflow/: {e}", flush=True)
    try:
        st = Store(Path(root))
        added = st.migrate_config()
        if added:
            st.event("config", None, L(f"aiflow {aiflow.BUILD}: в .aiflow/config.json добавлены настройки ",
                                       f"aiflow {aiflow.BUILD}: new settings added to .aiflow/config.json: ")
                     + ", ".join(added))
            print(f"{iso()} {Path(root).name}: в .aiflow/config.json добавлено {', '.join(added)}", flush=True)
        for text in st.new_advice().values():
            st.event("config", None, L("настройка из прежней версии — " + text + ". Поменять: .aiflow/config.json",
                                       "a setting from an earlier version: " + text + ". To change it: .aiflow/config.json"))
    except Exception as e:
        print(f"{iso()} {Path(root).name}: не удалось обновить .aiflow/config.json: {e}", flush=True)


# ---------------------------------------------------------------- события для сессии оркестратора

def relay_events(store: Store) -> int:
    """Монитор сессии: поднять службу и пересказывать события своего проекта в stdout.
    Сам ничего не решает. Если служба упала — поднимает снова; если её остановил
    пользователь (aiflow down) — сообщает и выходит."""
    events = store.runs / "events.jsonl"
    pos = events.stat().st_size if events.is_file() else 0
    owner = int(os.environ.get("CLAUDE_PID") or 0)
    session = os.environ.get("CLAUDE_CODE_SESSION_ID")
    if session:  # эта сессия — координатор проекта: кнопка «Дать задачу» в панели откроет её
        try:
            write_json(store.runs / "orchestrator.json", {"session_id": session, "pid": owner, "at": iso()})
        except OSError:
            pass
    register(store.root)
    other = _foreign_monitor(store)
    if other:  # монитор сессии старой версии держит проект — службе он больше не нужен
        aiflow._kill(other)
    try:
        data = ensure()
    except AiflowError as e:
        print(f"[aiflow] {e}", flush=True)
        return 1
    if aiflow.notify_status(store.config()):
        url = panel_url(data)
        note = L(f"; панель: {url}", f"; panel: {url}") if url else (
            L(f"; панель недоступна: {data['panel_error']}", f"; panel unavailable: {data['panel_error']}")
            if data.get("panel_error") else "")
        print(L(f"[aiflow] монитор запущен{note}", f"[aiflow] monitor started{note}"), flush=True)
    checked = time.time()
    while True:
        time.sleep(2)
        if owner and not pid_alive(owner):
            return 0
        if time.time() - checked > 60:
            # служба жива, но старше установленного плагина (обновили, пока эта сессия работала): заменить
            checked = time.time()
            if outdated(info()) and not stopped_by_user():
                try:
                    ensure()
                except AiflowError:
                    pass
        if not info():
            if stopped_by_user():
                if aiflow.notify_status(store.config()):
                    print(L("[aiflow] служба остановлена командой aiflow down; продолжить — aiflow up или /aiflow:resume",
                            "[aiflow] the service was stopped with aiflow down; to go on: aiflow up or /aiflow:resume"),
                          flush=True)
                return 0
            time.sleep(3)  # служба могла как раз перезапускаться с новой версией
            if not info():
                try:
                    ensure()
                except AiflowError as e:
                    if aiflow.notify_status(store.config()):
                        print(L(f"[aiflow] монитор остановился: {e}", f"[aiflow] monitor stopped: {e}"), flush=True)
                    return 1
        if not events.is_file():
            continue
        size = events.stat().st_size
        if size < pos:
            pos = 0  # файл событий пересоздан
        if size <= pos:
            continue
        with events.open("rb") as f:
            f.seek(pos)
            chunk = f.read()
        end = chunk.rfind(b"\n") + 1
        pos += end
        cfg = store.config()
        for line in chunk[:end].decode("utf-8", "replace").splitlines():
            try:
                ev = json.loads(line)
            except json.JSONDecodeError:
                continue
            if aiflow.should_notify(cfg, ev.get("kind", "")):
                print(f"[aiflow] {ev.get('text', '')}", flush=True)


# ---------------------------------------------------------------- окно панели и автозапуск

def _browser() -> list[str] | None:
    import shutil
    if os.name == "nt":
        cands = [shutil.which("msedge"), shutil.which("chrome")]
        for base in (os.environ.get("ProgramFiles(x86)"), os.environ.get("ProgramFiles"), os.environ.get("LOCALAPPDATA")):
            if base:
                cands += [str(Path(base) / "Microsoft/Edge/Application/msedge.exe"),
                          str(Path(base) / "Google/Chrome/Application/chrome.exe")]
        for c in cands:
            if c and Path(c).is_file():
                return [c]
        return None
    if sys.platform == "darwin":
        for app in ("Google Chrome", "Microsoft Edge", "Chromium"):
            if Path(f"/Applications/{app}.app").exists():
                return ["open", "-na", app, "--args"]
        return None
    for name in ("google-chrome", "chromium", "chromium-browser", "microsoft-edge"):
        exe = shutil.which(name)
        if exe:
            return [exe]
    return None


def open_window(url: str) -> str:
    """Открыть панель: установленное приложение (PWA), иначе отдельным окном (режим приложения Edge/Chrome),
    иначе — в браузере. Адрес с #… (#open=…) ярлык приложения не передаёт: он открывается окном браузера."""
    import aiflow_tray
    app = None if "#" in url else aiflow_tray.installed_app(home())
    if app:
        try:
            os.startfile(str(app))  # noqa: S606 — ярлык из меню «Пуск» пользователя
            return L("приложение aiflow", "the aiflow app")
        except OSError:
            pass
    b = _browser()
    if b:
        try:
            kw = {"creationflags": subprocess.DETACHED_PROCESS} if os.name == "nt" else {"start_new_session": True}
            subprocess.Popen([*b, f"--app={url}", "--window-size=1320,900"], stdin=subprocess.DEVNULL,
                             stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, **kw)
            return L("окно приложения", "an app window")
        except OSError:
            pass
    import aiflow_ui
    aiflow_ui.open_url(url)  # не webbrowser: он слушает BROWSER, а в сессии Claude Code там `true`
    return L("браузер", "the browser")


LAUNCHER = '''"""Автозапуск службы aiflow: самая новая версия плагина из того же маркетплейса."""
import os, subprocess, sys
from pathlib import Path

CACHE = Path({cache!r})
FALLBACK = {fallback!r}


def clean_path(path):
    # как dedupe_path в aiflow_tools: без повторов и пустых элементов, первое вхождение остаётся. Иначе PATH
    # рос на копию унаследованного при каждом перезапуске службы
    seen, out = set(), []
    for x in path.split(os.pathsep):
        key = os.path.normcase(x.strip().rstrip("\\\\/")) or x
        if x.strip() and key not in seen:
            seen.add(key)
            out.append(x)
    return os.pathsep.join(out)


def ver(p):
    # как install_rank в aiflow_core: папка с номером версии — по номеру; папка по SHA коммита — по времени установки
    d = p.parent.parent
    try:
        return tuple(int(x) for x in d.name.split("."))
    except ValueError:
        pass
    try:
        return (0, 3, int((d / ".claude-plugin" / "plugin.json").stat().st_mtime))
    except OSError:
        return (0,)


found = sorted(CACHE.glob("*/scripts/aiflow.py"), key=ver)
script = str(found[-1]) if found else FALLBACK
cli = sys.argv[1:2] == ["cli"]  # команда aiflow в терминале: обёртка из aiflow app
if not Path(script).is_file():
    sys.exit("aiflow: the plugin is not installed (claude plugin install aiflow)" if cli else 0)
home = Path(os.environ.get("AIFLOW_HOME") or Path.home() / ".aiflow")
home.mkdir(parents=True, exist_ok=True)
os.environ["PYTHONUTF8"] = "1"
os.environ["PATH"] = clean_path({path!r} + os.pathsep + os.environ.get("PATH", ""))
if cli:
    try:
        sys.exit(subprocess.call([sys.executable, "-X", "utf8", script, *sys.argv[2:]]))
    except KeyboardInterrupt:
        sys.exit(130)
import time
with open(home / "service.log", "ab") as log:
    stamp = time.strftime("%Y-%m-%dT%H:%M:%S%z")
    flags = 0x08000000 if os.name == "nt" else 0  # CREATE_NO_WINDOW
    if sys.argv[1:] == ["open"]:  # ярлык в меню «Пуск»: поднять службу, если её нет, и открыть окно панели
        sys.exit(subprocess.call([sys.executable, "-X", "utf8", script, "up", "--open"], cwd=str(home), stdout=log,
                                 stderr=log, stdin=subprocess.DEVNULL, creationflags=flags))
    if len(sys.argv) == 3 and sys.argv[1] == "url":  # адрес aiflow://… из системного уведомления
        sys.exit(subprocess.call([sys.executable, "-X", "utf8", script, "url", sys.argv[2]], cwd=str(home), stdout=log,
                                 stderr=log, stdin=subprocess.DEVNULL, creationflags=flags))
    log.write(f"{{stamp}} автозапуск: {{script}}\\n".encode("utf-8"))
    log.flush()
    sys.exit(subprocess.call([sys.executable, "-X", "utf8", script, "service"], stdout=log, stderr=log))
'''

RUN_KEY = r"Software\Microsoft\Windows\CurrentVersion\Run"
PROTOCOL_KEY = r"Software\Classes\aiflow"  # в HKCU: вид адреса aiflow://… для текущего пользователя


def protocol_command() -> str:
    """Что система запускает для адреса aiflow://…: тот же launcher.py, что у автозапуска, — он находит
    самую новую версию плагина и передаёт адрес команде `aiflow url`."""
    return f'"{_python(windowless=True)}" "{home() / "launcher.py"}" url "%1"'


def protocol_registered() -> bool:
    """Адреса aiflow://… открывает эта установка aiflow. Только Windows: в других системах уведомление
    не имеет ни кнопок, ни адреса по клику."""
    if os.name != "nt":
        return False
    try:
        import winreg
        with winreg.OpenKey(winreg.HKEY_CURRENT_USER, PROTOCOL_KEY + r"\shell\open\command") as k:
            return winreg.QueryValueEx(k, "")[0] == protocol_command()
    except OSError:
        return False


def register_protocol(enable: bool = True) -> bool:
    """Записать (или убрать) вид адреса aiflow://… в реестр текущего пользователя. True — что-то изменилось.
    Так было: кнопки уведомления вели на http://127.0.0.1:…/#approve=…, а такой адрес система отдаёт браузеру
    по умолчанию — панель открывалась вкладкой браузера, хотя установлена приложением."""
    if os.name != "nt":
        return False
    import winreg
    if not enable:
        if not protocol_registered():
            return False  # адрес не наш (другая установка) или его нет: чужую запись не трогаем
        changed = False
        for sub in (r"\shell\open\command", r"\shell\open", r"\shell", ""):
            try:
                winreg.DeleteKey(winreg.HKEY_CURRENT_USER, PROTOCOL_KEY + sub)
                changed = True
            except OSError:
                pass
        return changed
    if protocol_registered():
        return False
    _write_launcher()
    with winreg.CreateKey(winreg.HKEY_CURRENT_USER, PROTOCOL_KEY) as k:
        winreg.SetValueEx(k, "", 0, winreg.REG_SZ, "URL:aiflow")
        winreg.SetValueEx(k, "URL Protocol", 0, winreg.REG_SZ, "")
    with winreg.CreateKey(winreg.HKEY_CURRENT_USER, PROTOCOL_KEY + r"\shell\open\command") as k:
        winreg.SetValueEx(k, "", 0, winreg.REG_SZ, protocol_command())
    return True


def panel_action(base: str, action: str, tid: str, project: str, **extra) -> tuple[bool, str, dict]:
    """Действие панели (одобрить план, повторить, открыть сессию, отменить) от имени пользователя этой машины:
    тот же запрос, что шлёт страница панели. → (получилось ли, текст ошибки, ответ панели)."""
    import urllib.error
    import urllib.request
    body = json.dumps({"action": action, "id": tid, "project": project, **extra}).encode("utf-8")
    req = urllib.request.Request(base.rstrip("/") + "/api/action", data=body, method="POST",
                                 headers={"Content-Type": "application/json", "X-Aiflow-Token": panel_token()})
    try:
        with urllib.request.urlopen(req, timeout=30) as r:
            data = json.loads(r.read() or b"{}")
    except urllib.error.HTTPError as e:
        try:
            data = json.loads(e.read() or b"{}")
        except ValueError:
            data = {}
        return False, str(data.get("error") or L(f"панель ответила {e.code}", f"the panel answered {e.code}")), data
    except (OSError, ValueError) as e:
        return False, L(f"панель не отвечает: {e}", f"the panel does not answer: {e}"), {}
    return (not data.get("error")), str(data.get("error") or ""), data


# действие панели и итог для уведомления (ru, en); пустой итог — уведомления нет. Одобрение и повтор
# выполняет ближайший проход очереди: до него уведомление с итогом даёт кнопку «Отменить» (aiflow://undo).
URL_ACTIONS = {"approve": ("approve", ("план будет одобрен на ближайшем проходе очереди",
                                       "the plan will be approved on the next queue pass")),
               "retry": ("retry", ("повтор поставлен в очередь", "retry queued")),
               "open": ("open_session", None), "undo": ("undo", None)}
# действия над проектом, а не над задачей: ответ на вопрос о красной базовой ветке
PROJECT_URL_ACTIONS = {"fixbase": ("fix_base", ("задача на починку базовой ветки будет поставлена на ближайшем проходе очереди",
                                                "the task that fixes the base branch is added on the next queue pass")),
                       "acceptred": ("accept_red", ("ревью и мерж продолжают, хотя базовая ветка красная",
                                                    "review and merge continue though the base branch is red"))}
UNDONE = {"approve": ("одобрение плана отменено", "plan approval cancelled"),
          "retry": ("повтор отменён", "retry cancelled")}


def open_url(url: str) -> int:
    """Адрес aiflow://… из системного уведомления. panel — открыть панель (установленным приложением, если оно
    есть); approve, retry, open — выполнить действие над задачей и сказать итог уведомлением: окно для этого
    не нужно. Одобрение и повтор — только с токеном панели (k): адрес такого вида может открыть и чужая
    страница, а токен знает только уведомление этой службы."""
    import hmac
    from urllib.parse import parse_qs, urlsplit
    u = urlsplit(str(url).strip())
    if u.scheme != aiflow.APP_SCHEME:
        return 2
    action = (u.netloc or u.path.strip("/")).lower()
    q = {k: v[0] for k, v in parse_qs(u.query).items() if v}
    # в журнал службы (вывод launcher.py идёт туда): что пришло из уведомления; токен не пишется
    print(f"{iso()} адрес из уведомления: {action or 'panel'}" + (f" {q['id']}" if q.get("id") else ""), flush=True)
    base = panel_url(ensure())
    if not base:
        return 1
    if action in ("", "panel"):
        open_window(base)
        return 0
    link = f"{aiflow.APP_SCHEME}://panel"
    if action in PROJECT_URL_ACTIONS:
        name, done = PROJECT_URL_ACTIONS[action]
        if not hmac.compare_digest(q.get("k", "").encode("utf-8"), panel_token().encode("utf-8")):
            aiflow._toast("aiflow", L("Кнопка уведомления устарела — действие не выполнено, сделайте его в панели",
                                      "This notification button is out of date: nothing was done, do it in the panel"), link)
            return 1
        ok, error, _data = panel_action(base, name, "", q.get("project", ""))
        aiflow._toast("aiflow", L(*done) if ok else L(f"не получилось — {error}", f"failed: {error}"), link)
        return 0 if ok else 1
    if action not in URL_ACTIONS or not q.get("id"):
        return 2
    name, done = URL_ACTIONS[action]
    tid = q["id"]
    if action != "open" and not hmac.compare_digest(q.get("k", "").encode("utf-8"), panel_token().encode("utf-8")):
        aiflow._toast("aiflow", L("Кнопка уведомления устарела — действие не выполнено, сделайте его в панели",
                                  "This notification button is out of date: nothing was done, do it in the panel"), link)
        return 1
    if action == "undo":
        ok, error, data = panel_action(base, name, tid, q.get("project", ""), value=q.get("cid", ""))
        if not ok:
            aiflow._toast("aiflow", L(f"{tid}: отменить не получилось — {error}", f"{tid}: could not cancel: {error}"), link)
            return 1
        aiflow._toast("aiflow", f"{tid}: {L(*UNDONE.get(data.get('cmd'), ('отменено', 'cancelled')))}", link)
        return 0
    extra = {"later": True} if action == "approve" else {}
    ok, error, data = panel_action(base, name, tid, q.get("project", ""), **extra)
    if not ok and action == "open":
        # сессии ещё нет (задача только поставлена): панель сама дождётся её и откроет (openFromLink в ui.html)
        open_window(task_open_url(q.get("project", ""), tid, base, app=False))
        return 0
    if not ok:
        aiflow._toast("aiflow", L(f"{tid}: не получилось — {error}", f"{tid}: failed: {error}"), link)
        return 1
    if done:
        undo = []
        if data.get("undo"):
            from urllib.parse import quote
            undo = [(L("Отменить", "Cancel"), f"{aiflow.APP_SCHEME}://undo?id={quote(tid, safe='')}"
                     f"&project={quote(q.get('project', ''), safe='')}&cid={quote(str(data['undo']), safe='')}"
                     f"&k={quote(panel_token(), safe='')}")]
        aiflow._toast("aiflow", f"{tid}: {L(*done)}", link, undo)
    return 0


def _write_launcher() -> Path:
    script = Path(aiflow.__file__).resolve()
    # .../plugins/cache/<маркетплейс>/aiflow/<версия>/scripts/aiflow.py → .../cache/<маркетплейс>/aiflow
    cache = script.parent.parent.parent
    env = aiflow.claude_env()
    path = aiflow.dedupe_path(next((v for k, v in env.items() if k.upper() == "PATH"), ""))
    launcher = home() / "launcher.py"
    home().mkdir(parents=True, exist_ok=True)
    launcher.write_text(LAUNCHER.format(cache=str(cache), fallback=str(script), path=path), encoding="utf-8")
    return launcher


STARTUP_LNK = "aiflow service.lnk"  # не aiflow.lnk: под этим именем браузер кладёт ярлык установленной панели


def startup_lnk() -> Path:
    """Ярлык автозапуска службы в папке «Автозагрузка» текущего пользователя (Windows)."""
    import aiflow_tray
    return aiflow_tray._programs() / "Startup" / STARTUP_LNK


def _run_value() -> str | None:
    """Команда автозапуска в HKCU\\…\\Run (Windows); None — записи нет."""
    import winreg
    try:
        with winreg.OpenKey(winreg.HKEY_CURRENT_USER, RUN_KEY) as k:
            return str(winreg.QueryValueEx(k, "aiflow")[0])
    except OSError:
        return None


def _write_startup_lnk(launcher: Path) -> None:
    """Ярлык pythonw launcher.py в «Автозагрузке»: через WScript.Shell, без сторонних пакетов. Значения идут
    через окружение — без экранирования путей в тексте команды."""
    import shutil
    ps = shutil.which("powershell.exe") or shutil.which("powershell")
    if not ps:
        raise OSError("powershell.exe not found")
    lnk = startup_lnk()
    lnk.parent.mkdir(parents=True, exist_ok=True)
    env = dict(os.environ, AIFLOW_LNK=str(lnk), AIFLOW_LNK_TARGET=_python(windowless=True),
               AIFLOW_LNK_ARGS=f'"{launcher}"', AIFLOW_LNK_DIR=str(home()))
    script = ("$s = (New-Object -ComObject WScript.Shell).CreateShortcut($env:AIFLOW_LNK); "
              "$s.TargetPath = $env:AIFLOW_LNK_TARGET; $s.Arguments = $env:AIFLOW_LNK_ARGS; "
              "$s.WorkingDirectory = $env:AIFLOW_LNK_DIR; $s.Description = 'aiflow service'; $s.Save()")
    p = subprocess.run([ps, "-NoProfile", "-NonInteractive", "-Command", script], env=env, timeout=40,
                       stdin=subprocess.DEVNULL, capture_output=True, text=True,
                       creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
    if p.returncode != 0 or not lnk.is_file():
        raise OSError((p.stderr or p.stdout or "").strip()[:300] or f"powershell exit {p.returncode}")


def _remember_autostart(enable: bool) -> None:
    """Выбор пользователя — в ~/.aiflow/config.json: по нему служба возвращает снятый кем-то автозапуск."""
    path = home() / "config.json"
    cfg = read_json(path, {}) or {}
    if not isinstance(cfg, dict) or cfg.get("autostart") is enable:
        return
    cfg["autostart"] = enable
    try:
        path.parent.mkdir(parents=True, exist_ok=True)
        write_json(path, cfg)
    except OSError:
        pass


def autostart(enable: bool) -> str:
    launcher = _write_launcher() if enable else home() / "launcher.py"
    _remember_autostart(enable)
    if os.name == "nt":
        # Два способа сразу: запись в HKCU\…\Run снимали посторонние программы при входе в систему (2026-12-04:
        # ключ изменён в момент входа, значения aiflow нет), ярлык в «Автозагрузке» живёт отдельно от неё.
        # Вторая запущенная служба видит lock первой и сразу выходит.
        import winreg
        with winreg.OpenKey(winreg.HKEY_CURRENT_USER, RUN_KEY, 0, winreg.KEY_SET_VALUE) as k:
            if enable:
                winreg.SetValueEx(k, "aiflow", 0, winreg.REG_SZ, f'"{_python(windowless=True)}" "{launcher}"')
            else:
                try:
                    winreg.DeleteValue(k, "aiflow")
                except FileNotFoundError:
                    pass
        if enable:
            _write_startup_lnk(launcher)
        else:
            startup_lnk().unlink(missing_ok=True)
        return f"HKCU\\{RUN_KEY} → aiflow; {startup_lnk()}"
    if sys.platform == "darwin":
        plist = Path.home() / "Library/LaunchAgents/dev.aiflow.service.plist"
        if enable:
            plist.parent.mkdir(parents=True, exist_ok=True)
            plist.write_text(f"""<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
<key>Label</key><string>dev.aiflow.service</string>
<key>ProgramArguments</key><array><string>{xml_escape(_python())}</string><string>{xml_escape(str(launcher))}</string></array>
<key>RunAtLoad</key><true/>
</dict></plist>
""", encoding="utf-8")
        else:
            plist.unlink(missing_ok=True)
        return str(plist)
    desktop = Path.home() / ".config/autostart/aiflow.desktop"
    if enable:
        def q(x: str) -> str:  # кавычки по спецификации Desktop Entry
            return '"' + x.replace("\\", "\\\\").replace('"', '\\"').replace("`", "\\`").replace("$", "\\$") + '"'
        desktop.parent.mkdir(parents=True, exist_ok=True)
        desktop.write_text(f"[Desktop Entry]\nType=Application\nName=aiflow\nExec={q(_python())} {q(str(launcher))}\n"
                           "X-GNOME-Autostart-enabled=true\nNoDisplay=true\n", encoding="utf-8")
    else:
        desktop.unlink(missing_ok=True)
    return str(desktop)


def autostart_missing() -> list[str]:
    """Каких частей включённого автозапуска нет (Windows: запись Run, ярлык в «Автозагрузке»)."""
    if os.name != "nt":
        return [] if autostart_enabled() else ["autostart"]
    missing = []
    if _run_value() is None:
        missing.append("HKCU\\" + RUN_KEY)
    if not startup_lnk().is_file():
        missing.append(str(startup_lnk()))
    return missing


def refresh_launchers() -> list[str]:
    """При старте службы: переписать запускалки в ~/.aiflow, если их шаблон с тех пор изменился. Они лежат вне
    плагина и сами по себе не обновляются: launcher.py выбирал бы самую новую установку по старому правилу.
    Пишем только те, что уже есть: их ставили автозапуск, команда aiflow и подключение к приложению Claude.
    → какие переписаны."""
    done = []
    launcher = home() / "launcher.py"
    if launcher.is_file() and aiflow.in_plugin_cache(Path(aiflow.__file__).resolve().parent.parent):
        old = launcher.read_text(encoding="utf-8")
        if _write_launcher().read_text(encoding="utf-8") != old:
            done.append(launcher.name)
    mcp = home() / "mcp_launcher.py"
    if mcp.is_file() and aiflow.in_plugin_cache(Path(aiflow.__file__).resolve().parent.parent):
        import aiflow_mcp
        old = mcp.read_text(encoding="utf-8")
        if aiflow_mcp.write_launcher().read_text(encoding="utf-8") != old:
            done.append(mcp.name)
    return done


def heal_autostart() -> str:
    """При старте службы: пользователь включал автозапуск (autostart: true в ~/.aiflow/config.json), а его
    часть пропала — вернуть. Пусто — менять нечего; иначе строка для журнала службы."""
    cfg = read_json(home() / "config.json", {}) or {}
    if not isinstance(cfg, dict):
        return ""
    want = cfg.get("autostart")
    if want is None and autostart_enabled():
        want = True  # включён до того, как выбор стал записываться: запоминаем его
        _remember_autostart(True)
    if want is not True:
        return ""
    missing = autostart_missing()
    if not missing:
        return ""
    autostart(True)
    return "автозапуск восстановлен, не было: " + ", ".join(missing)


def autostart_enabled() -> bool:
    if os.name == "nt":
        return _run_value() is not None or startup_lnk().is_file()
    if sys.platform == "darwin":
        return (Path.home() / "Library/LaunchAgents/dev.aiflow.service.plist").is_file()
    return (Path.home() / ".config/autostart/aiflow.desktop").is_file()


# ---------------------------------------------------------------- команда aiflow в терминале

CLI_MARK = "aiflow app"  # обёртка, которую написал aiflow app: только её aiflow app --remove и удаляет


def cli_path() -> Path:
    """Обёртка команды aiflow для обычного терминала. Команда из bin плагина есть в PATH только внутри
    сессий Claude Code. Windows — своя папка в PATH пользователя; другие системы — ~/.local/bin."""
    return home() / "bin" / "aiflow.cmd" if os.name == "nt" else Path.home() / ".local" / "bin" / "aiflow"


def _console_python() -> str:
    py = Path(_python())
    return str(py.with_name("python.exe")) if py.name.lower() == "pythonw.exe" and py.with_name("python.exe").is_file() \
        else str(py)


def install_cli(enable: bool) -> str | None:
    """Поставить (или убрать) обёртку команды aiflow. Она идёт через launcher.py, как автозапуск: самая
    новая версия плагина без переустановки обёртки. Возвращает путь, если что-то изменилось."""
    path = cli_path()
    ours = path.is_file() and CLI_MARK in path.read_text(encoding="utf-8", errors="replace")
    if not enable:
        if ours:
            path.unlink()
        if os.name == "nt":
            _user_path(path.parent, add=False)
        return str(path) if ours else None
    if path.exists() and not ours:
        return None  # чужая команда aiflow: не трогаем
    launcher = _write_launcher()
    if os.name == "nt":
        text = (f"@echo off\r\nrem {CLI_MARK}: aiflow from the newest installed plugin version\r\n"
                f'"{_console_python()}" "{launcher}" cli %*\r\nexit /b %ERRORLEVEL%\r\n')
    else:
        def q(x: str) -> str:
            return "'" + x.replace("'", "'\\''") + "'"
        text = (f"#!/bin/sh\n# {CLI_MARK}: aiflow from the newest installed plugin version\n"
                f'exec {q(_console_python())} {q(str(launcher))} cli "$@"\n')
    changed = not ours or path.read_text(encoding="utf-8") != text
    path.parent.mkdir(parents=True, exist_ok=True)
    if changed:
        path.write_text(text, encoding="utf-8", newline="")
        if os.name != "nt":
            path.chmod(0o755)
    if os.name == "nt" and _user_path(path.parent, add=True):
        changed = True
    return str(path) if changed else None


def cli_on_path() -> bool:
    d = os.path.normcase(str(cli_path().parent))
    return any(os.path.normcase(p.rstrip("\\/")) == d for p in os.environ.get("PATH", "").split(os.pathsep) if p)


def _user_path(folder: Path, add: bool) -> bool:
    """Windows: папка в PATH пользователя (HKCU\\Environment). True — PATH изменён. Новые окна терминала
    видят его сразу (WM_SETTINGCHANGE), уже открытые — после перезапуска."""
    import winreg
    with winreg.OpenKey(winreg.HKEY_CURRENT_USER, "Environment", 0, winreg.KEY_READ | winreg.KEY_SET_VALUE) as k:
        try:
            value, kind = winreg.QueryValueEx(k, "Path")
        except FileNotFoundError:
            value, kind = "", winreg.REG_EXPAND_SZ
        parts = [p for p in str(value).split(";") if p]
        same = [p for p in parts if os.path.normcase(os.path.expandvars(p).rstrip("\\")) == os.path.normcase(str(folder))]
        if add == bool(same):
            return False
        parts = parts + [str(folder)] if add else [p for p in parts if p not in same]
        winreg.SetValueEx(k, "Path", 0, kind, ";".join(parts))
    try:
        import ctypes
        result = ctypes.c_ulong()
        ctypes.windll.user32.SendMessageTimeoutW(0xFFFF, 0x001A, 0, "Environment", 0x0002, 5000,  # type: ignore[attr-defined]
                                                 ctypes.byref(result))
    except (OSError, AttributeError):
        pass
    return True
