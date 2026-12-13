"""Действия над очередью проекта: один реестр для панели и для команд aiflow-server.

Действие — запись реестра `имя → (обработчик, можно ли удалённо, что нужно)`. Обработчик получает
(store, body, origin) и возвращает (HTTP-статус, JSON). origin — `panel` (локальная панель) или
`remote:<пользователь>` (команда, пришедшая через aiflow-server). Удалённый вызов действия без отметки
«можно удалённо» получает `local_only`. Здесь же — очищенный снимок проектов для сервера (remote_state).
"""
from __future__ import annotations

import os
import re
import secrets
import threading
from pathlib import Path

import aiflow
import aiflow_core as core
import aiflow_tools as tools
from aiflow import L

PANEL = "panel"
REMOTE_PREFIX = "remote:"


def remote_user(origin: str) -> str | None:
    """Пользователь сервера, от которого пришла команда; None — локальная панель."""
    return origin[len(REMOTE_PREFIX):] if origin.startswith(REMOTE_PREFIX) else None


def source(origin: str) -> tuple[str, str]:
    """Откуда действие — для текстов событий: (по-русски, по-английски)."""
    user = remote_user(origin)
    if user is None:
        return "из панели", "from the panel"
    return f"remote: {user}", f"remote: {user}"


def _by(origin: str) -> str:
    ru, en = source(origin)
    return L(ru, en)


def _unknown() -> tuple[int, dict]:
    return 400, {"error": L("неизвестное действие", "unknown action")}


# ---------------------------------------------------------------- id новой задачи

ID_MAX = 40


def task_id_for(store, title: str) -> str:
    """id задачи из названия: строчные латинские буквы и цифры, остальное — дефис, не длиннее 40.
    Ничего не осталось — task-<6 hex>. Занят — -2, -3…"""
    base = re.sub(r"[^a-z0-9]+", "-", str(title or "").lower()).strip("-")[:ID_MAX].strip("-")
    if not base:
        base = f"task-{secrets.token_hex(3)}"

    def taken(tid: str) -> bool:
        return bool(store.task(tid)) or (store.runs / tid).exists()

    if not taken(base):
        return base
    n = 2
    while True:
        tail = f"-{n}"
        tid = base[:ID_MAX - len(tail)].rstrip("-") + tail
        if not taken(tid):
            return tid
        n += 1


# ---------------------------------------------------------------- снимок для сервера

DROP_KEYS = {"root", "env", "test_command", "worktree_setup", "after_merge", "step_scripts", "scripts_pending", "panel_token", "token", "open_url"}
# события config, в тексте которых — значение команды тестов или подготовки рабочей копии
SECRET_CONFIG_RE = re.compile(r"^(команда тестов|test command|подготовка рабочей копии|worktree setup)\s*:", re.I)


def _path_re(root: Path | None) -> list[tuple[re.Pattern, str]]:
    pairs: list[tuple[str, str]] = []
    if root is not None:
        pairs += [(str(root), "<project>"), (str(root).replace("\\", "/"), "<project>")]
    home = str(Path.home())
    if len(home) > 1:
        pairs += [(home, "~"), (home.replace("\\", "/"), "~")]
    flags = re.I if os.name == "nt" else 0
    seen, out = set(), []
    for text, repl in sorted(pairs, key=lambda p: -len(p[0])):
        if text and text not in seen:
            seen.add(text)
            out.append((re.compile(re.escape(text), flags), repl))
    return out


def sanitize(value, root: Path | None = None, _subs=None):
    """Убрать из состояния то, что не уходит с машины: пути (корень проекта → <project>, домашняя папка → ~),
    ключи root, env, test_command, worktree_setup, panel_token, token на любой глубине и значения из событий
    config о команде тестов и подготовке рабочей копии."""
    subs = _subs if _subs is not None else _path_re(root)
    if isinstance(value, dict):
        out = {k: sanitize(v, root, subs) for k, v in value.items() if k not in DROP_KEYS}
        if out.get("kind") == "config" and isinstance(out.get("text"), str):
            m = SECRET_CONFIG_RE.match(out["text"])
            if m:
                out["text"] = m.group(1)
        return out
    if isinstance(value, list):
        return [sanitize(v, root, subs) for v in value]
    if isinstance(value, str):
        for rx, repl in subs:
            value = rx.sub(repl, value)
        return value
    return value


def remote_projects(stores: dict, project_state) -> list[dict]:
    """Проекты, которые видит сервер: без `"remote": false` в .aiflow/config.json."""
    out = []
    for key, st in stores.items():
        if st.initialized and st.config().get("remote", True) is False:
            continue
        out.append(sanitize(project_state(key, st), st.root))
    return out


def remote_state(stores: dict, project_state, seq: int) -> dict:
    """Снимок состояния ноды для PUT /node/v1/state."""
    return {"plugin_version": aiflow.VERSION, "lang": aiflow.lang(), "now": zulu(), "seq": int(seq),
            "projects": remote_projects(stores, project_state)}


def zulu(t=None) -> str:
    return (t or aiflow.now()).strftime("%Y-%m-%dT%H:%M:%SZ")


# ---------------------------------------------------------------- действия

NONE, STORE, INIT = "none", "store", "init"  # что нужно действию: ничего, проект, инициализированный проект


class Actions:
    """stores() → {ключ проекта: Store}; service — общая служба (ускорение прохода одного проекта)."""

    def __init__(self, stores, wake: threading.Event, service: bool = False, models: dict | None = None,
                 lock: threading.Lock | None = None):
        self.stores = stores
        self.wake = wake
        self.service = service
        self.models = models if models is not None else {}
        self.lock = lock or threading.Lock()

    def hurry(self, store) -> None:
        # общая панель службы: пройти этот проект сразу, не дожидаясь круга по остальным (svc.hurry)
        if self.service:
            import aiflow_service as svc
            svc.hurry(store.root, self.wake)
        else:
            self.wake.set()

    def model_list(self, store):
        import aiflow_service as svc
        import aiflow_ui
        with self.lock:
            return self.models.setdefault(svc.project_key(store.root), aiflow_ui._Models(store.root))

    def _store(self, body: dict, remote: bool):
        """→ (store, None) или (None, ответ с ошибкой)."""
        all_stores = self.stores()
        store = all_stores.get(body.get("project") or "")
        if remote:
            if store is None or not store.initialized or store.config().get("remote", True) is False:
                return None, (404, {"error": "unknown_project"})
            return store, None
        if store is None and len(all_stores) == 1 and not body.get("project"):
            store = next(iter(all_stores.values()))
        if store is None:
            return None, (400, {"error": L("не указан проект", "no project given")})
        return store, None

    def run(self, body, origin: str = PANEL) -> tuple[int, dict]:
        remote = origin != PANEL
        if not isinstance(body, dict):
            return (400, {"error": "bad_command"}) if remote else _unknown()
        action = body.get("action")
        entry = REGISTRY.get(action) if isinstance(action, str) else None
        if entry is None and remote:
            return 400, {"error": "bad_command"}
        if entry is not None and remote and not entry[1]:
            return 403, {"error": "local_only"}
        try:
            store = None
            need = entry[2] if entry else INIT
            if need != NONE or remote:  # сервер всегда называет проект, и он должен быть ему виден
                store, err = self._store(body, remote)
                if err:
                    return err
                if need == INIT and not store.initialized:
                    return 400, {"error": L("проект не инициализирован", "project is not initialized")}
            if entry is None:
                return _unknown()
            status, data = entry[0](self, store, body, origin)
            if status < 400 and action in HANDLES_TASK and self.service and store is not None and body.get("id"):
                import aiflow_service as svc
                svc.handled(svc.project_key(store.root), str(body["id"]))
            return status, data
        except (ValueError, OSError, aiflow.AiflowError) as e:
            return 400, {"error": str(e)}

    # -- обработчики: (store, body, origin) → (статус, JSON)

    def tick(self, store, body, origin):
        st = store or self.stores().get(body.get("project") or "") if self.service else None
        if st is not None:
            import aiflow_service as svc
            svc.hurry(st.root, self.wake)  # команду записал aiflow в терминале: этот проект — сразу
        else:
            self.wake.set()
        return 200, {"ok": True}

    def open_url(self, store, body, origin):
        import aiflow_ui
        if not aiflow_ui.open_url(str(body.get("value") or "")):
            return 400, {"error": L("ссылку не открыть", "cannot open the link")}
        return 200, {"ok": True}

    def open_folder(self, store, body, origin):
        # только корень проекта из реестра: путь из запроса не берётся
        import aiflow_ui
        if not aiflow_ui.open_folder(store.root):
            return 400, {"error": L("папку проекта не открыть", "cannot open the project folder")}
        return 200, {"ok": True}

    def set_lang(self, store, body, origin):
        # язык интерфейса — один на всю службу, не на проект
        import aiflow_service as svc
        svc.set_lang(str(body.get("value") or ""))
        return 200, {"ok": True, "lang": aiflow.lang()}

    def forget(self, store, body, origin):
        if not self.service:
            return 400, {"error": L("проекты убираются только из общей панели службы",
                                    "projects are removed only from the service panel")}
        import aiflow_service as svc
        svc.forget(store.root)
        return 200, {"ok": True}

    def _done(self, store):
        self.hurry(store)
        return 200, {"ok": True}

    def pause(self, store, body, origin):
        store.command({"cmd": "pause", "reason": _by(origin)})
        return self._done(store)

    def resume(self, store, body, origin):
        store.command({"cmd": "resume"})
        return self._done(store)

    def accept_red(self, store, body, origin):
        """Продолжить ревью и мерж при красной базовой ветке: её уже чинит другая задача."""
        if "integration_red" not in (store.queue().get("pauses") or {}):
            return 409, {"error": L("базовая ветка не держит ревью и мерж", "the base branch does not hold review and merge")}
        store.command({"cmd": "accept_red"})
        return self._done(store)

    def fix_base(self, store, body, origin):
        """Поставить задачу на починку красной базовой ветки (при base_fix "ask" очередь сама её не ставит)."""
        if "integration_red" not in (store.queue().get("pauses") or {}):
            return 409, {"error": L("базовая ветка не держит ревью и мерж", "the base branch does not hold review and merge")}
        store.command({"cmd": "fix_base"})
        return self._done(store)

    def retry(self, store, body, origin):
        tid = body.get("id")
        if not tid:
            return _unknown()
        return 200, {"ok": True, "undo": store.command({"cmd": "retry", "id": tid})}

    def approve(self, store, body, origin):
        tid = body.get("id")
        if not tid:
            return _unknown()
        if body.get("later"):
            # кнопка уведомления: одобрение выполнит проход очереди, до него его можно отменить (undo)
            aiflow.approve_plan(store, tid, check_only=True)  # отказ с причиной — сразу
            return 200, {"ok": True, "undo": store.command({"cmd": "approve", "id": tid})}
        aiflow.approve_plan(store, tid)  # с открытыми вопросами планировщика — отказ с их списком
        return self._done(store)

    def undo(self, store, body, origin):
        gone = store.drop_command(str(body.get("value") or ""))
        if not gone:
            return 409, {"error": L("очередь уже выполнила действие — отменять нечего",
                                    "the queue has already done it, there is nothing to cancel")}
        return 200, {"ok": True, "cmd": gone.get("cmd")}

    def open_session(self, store, body, origin):
        import aiflow_ui
        tid = body.get("id")
        if not tid:
            return _unknown()
        t = store.task(tid)
        want = body.get("sid")
        cwd, moved = None, {}
        if want:
            # конкретная сессия шага: она должна принадлежать задаче; живую открываем через attach, остановленную — resume
            entry = next((e for r in ("planner", "worker") for e in ((t or {}).get("sessions") or {}).get(r) or []
                          if e.get("id") == want), None)
            if not entry:
                return 400, {"error": L("такой сессии у задачи нет", "the task has no such session")}
            try:
                agents = aiflow.Claude(store.root).agents()
            except aiflow.AiflowError:
                agents = {}

            def alive(e: dict) -> bool:  # failed, stopped, unknown: not alive
                return (agents.get(str(e.get("id"))) or {}).get("state") in ("working", "done", "blocked")

            if not alive(entry):
                # разговор остановленной сессии продолжился в новой (очередь будила её): открываем новую. Страница
                # панели могла ещё не знать о новой и прислать id прежней
                last = aiflow_ui.continued_by(t, str(want)) or entry
                if last is not entry:
                    entry, moved = last, {"moved": str(last.get("id"))}
            sid = str(entry.get("id"))
            conversation = aiflow_ui._resume_id(t, sid)
            if not conversation and not alive(entry):
                conversation = str(entry.get("session_id") or "") or None
                if not conversation:
                    return 400, {"error": L("сессию нельзя открыть", "the session cannot be opened")}
                cwd = aiflow_ui.session_dir(store.root, t, entry)
        else:
            sid = aiflow_ui._task_session(t) if t else None
            if not sid:
                return 400, {"error": L("у задачи ещё нет сессии", "the task has no session yet")}
            conversation = aiflow_ui._resume_id(t, sid)
        title = aiflow_ui.task_tab_title(t, sid)
        if conversation:
            where = aiflow_ui.open_terminal(store.root, conversation, title, tool="resume", cwd=cwd)
            return 200, {"ok": True, "where": where, "command": f"claude --resume {conversation}", **moved}
        where = aiflow_ui.open_terminal(store.root, sid, title)
        return 200, {"ok": True, "where": where, "command": f"claude attach {sid}", **moved}

    def open_orchestrator(self, store, body, origin):
        # чат с координатором проекта: вкладка названа именем проекта
        import aiflow_ui
        sid, started = aiflow.open_orchestrator(store)
        title = aiflow_ui.session_title({"id": store.root.name}, sid)
        # Новый чат (после обновления плагина или смены модели) заменяет прежний с тем же заголовком вкладки.
        # Вкладка прежнего ещё открыта, пока её `claude attach` не заметил остановку сессии. Поиск вкладки по
        # заголовку нашёл бы её: она вышла бы вперёд и тут же закрылась, а новый чат открылся бы только со
        # второго нажатия.
        place = aiflow_ui.open_terminal(store.root, sid, title, exact=True, reuse=not started)
        return 200, {"ok": True, "where": place, "started": started, "command": f"claude attach {sid}"}

    def open_reviewer(self, store, body, origin):
        import aiflow_ui
        import aiflow_view
        tid = body.get("id")
        if not tid:
            return _unknown()
        t = store.task(tid)
        run = aiflow_view.reviewer_session(store, tid) if t else None
        want = body.get("sid")
        if want and t:
            # конкретная сессия ревьюера шага; каталог — прогона, где она шла
            if not any(s["id"] == want for s in aiflow_view.reviewer_sessions(store, tid)):
                return 400, {"error": L("такой сессии ревьюера у задачи нет", "the task has no such reviewer session")}
            dirs = [r.get("dir") for r in aiflow_view.reviewer_runs(store, tid) if r.get("session") == want and r.get("dir")]
            run = {"session": want, "dir": dirs[-1] if dirs else (run or {}).get("dir")}
        if not run:
            return 400, {"error": L("у задачи ещё нет сессии ревьюера", "the task has no reviewer session yet")}
        where = Path(str(run.get("dir") or ""))  # opencode ищет сессию по проекту, где она шла
        where = where if where.is_dir() else store.root
        title = L("ревьюер ", "reviewer ") + aiflow_ui.session_title(t, run["session"])
        place = aiflow_ui.open_terminal(where, run["session"], f"{title[:50]} · {str(run['session'])[-6:]}",
                                        tool="opencode")
        return 200, {"ok": True, "where": place, "command": f"opencode -s {run['session']}"}

    def cancel(self, store, body, origin):
        tid = body.get("id")
        if not tid:
            return _unknown()
        warnings = aiflow.cancel_tasks(store, [tid], note=_by(origin))
        self.hurry(store)
        return 200, {"ok": True, "warnings": warnings}

    def hold(self, store, body, origin):
        """Пауза одной задачи (hold) или её снятие (unhold): команда очереди, выполнит её проход."""
        tid = body.get("id")
        if not tid:
            return _unknown()
        t = store.task(tid)
        if not t or t.get("state") in aiflow.TERMINAL:
            return 400, {"error": L("задача уже завершена", "the task is already finished")}
        on = body.get("action") == "hold"
        store.command({"cmd": "hold" if on else "unhold", "id": tid, "reason": _by(origin) if on else ""})
        return self._done(store)

    def amend(self, store, body, origin):
        tid = body.get("id")
        if not tid:
            return _unknown()
        text = str(body.get("value") or "").strip()
        t = store.task(tid)
        if not t or t.get("state") in aiflow.TERMINAL:
            return 400, {"error": L("задача уже завершена — поставьте новую",
                                    "the task is already finished — give a new one")}
        if not text or len(text) > 20000:
            return 400, {"error": L("пустое или слишком длинное дополнение", "the amendment is empty or too long")}
        user = remote_user(origin)
        store.command({"cmd": "amend", "id": tid, "text": text, "source": "panel",
                       **({"author": f"remote: {user}"} if user is not None else {})})
        return self._done(store)

    def add_files(self, store, body, origin):
        """Файлы с компьютера пользователя — к задаче (aiflow.attach_files). value: {files: [{name, data}], note},
        data — содержимое в base64. Только локальная панель: файлы ложатся на диск этой машины."""
        import base64
        import binascii
        tid = body.get("id")
        if not tid:
            return _unknown()
        value = body.get("value") if isinstance(body.get("value"), dict) else {}
        items = value.get("files") if isinstance(value.get("files"), list) else []
        try:
            files = [(str(f.get("name") or "file"), base64.b64decode(str(f.get("data") or ""), validate=True))
                     for f in items if isinstance(f, dict)]
        except (binascii.Error, ValueError):
            return 400, {"error": L("файл повреждён при передаче", "a file was damaged in transfer")}
        paths = aiflow.attach_files(store, tid, files, str(value.get("note") or "")[:20000], source="panel")
        code, out = self._done(store)
        return code, {**out, "files": [p.name for p in paths]}

    def allow_paths(self, store, body, origin):
        tid = body.get("id")
        if not tid:
            return _unknown()
        value = body.get("value")
        paths = value if isinstance(value, list) else re.split(r"[,\n]+", str(value or ""))
        aiflow.allow_paths(store, tid, [p for p in paths if str(p).strip()])
        return self._done(store)

    def after(self, store, body, origin):
        tid = body.get("id")
        if not tid:
            return _unknown()
        value = str(body.get("value") or "").strip()
        if not value.lstrip("-").strip():
            return 400, {"error": L("впишите id задачи или проект/id", "enter a task id or project/id")}
        aiflow.set_after(store, tid, value.lstrip("-").strip(), remove=value.startswith("-"))
        return self._done(store)

    def set_description(self, store, body, origin):
        value = " ".join(str(body.get("value") or "").split())[:160]
        ru, en = source(origin)
        store.set_config("description", value)
        store.event("config", None, L("описание проекта: " + (value or "убрано") + f" ({ru})",
                                      "project description: " + (value or "removed") + f" ({en})"))
        return 200, {"ok": True, "description": value}

    def set_test_command(self, store, body, origin):
        value = " ".join(str(body.get("value") or "").split())[:1000]
        ru, en = source(origin)
        store.set_config("test_command", value)
        store.event("config", None, L("команда тестов: " + (value or "убрана — тесты как обычно") + f" ({ru})",
                                      "test command: " + (value or "removed — tests as usual") + f" ({en})"))
        self.hurry(store)  # список сессий для хука обновится на ближайшем проходе
        return 200, {"ok": True, "test_command": value}

    def set_explorer(self, store, body, origin):
        value = str(body.get("value") or "")
        if value not in aiflow.EXPLORERS:
            return 400, {"error": L("агент поиска: aiflow или project", "search agent: aiflow or project")}
        ru, en = source(origin)
        store.set_config("explorer", value)
        store.event("config", None, L("поиск по коду: " + ("агент проекта" if value == "project"
                                                            else "aiflow:explorer") + f" ({ru})",
                                      "code search: " + ("the project's agents" if value == "project"
                                                         else "aiflow:explorer") + f" ({en})"))
        return 200, {"ok": True, "explorer": value}

    def set_coordinator_model(self, store, body, origin):
        """Модель и effort чата «Дать задачу». Действует со следующего нажатия: открытый чат заменяется новым."""
        try:
            model = aiflow.check_model_field("coordinator_model", body.get("model"))
            effort = aiflow.check_model_field("coordinator_effort", body.get("effort"))
        except aiflow.AiflowError as e:
            return 400, {"error": str(e)}
        ru, en = source(origin)
        store.set_config("coordinator_model", model or "sonnet")
        store.set_config("coordinator_effort", effort or "")
        what = (model or "sonnet") + (f", effort {effort}" if effort else "")
        store.event("config", None, L(f"модель координатора: {what} ({ru})", f"coordinator model: {what} ({en})"))
        return 200, {"ok": True, "coordinator_model": model or "sonnet", "coordinator_effort": effort or ""}

    def set_reviewer_model(self, store, body, origin):
        import aiflow_ui
        value = body.get("value")
        value = value.strip() if isinstance(value, str) else None
        if value is None or len(value) > 200 or (value and not aiflow_ui.MODEL_RE.match(value)):
            return 400, {"error": L("модель указывается как provider/model, например deepseek/deepseek-chat",
                                    "give the model as provider/model, e.g. deepseek/deepseek-chat")}
        if value:
            # опечатка в имени стоит двух сорванных ревью: сверяем со списком opencode, если он есть
            note = aiflow.unknown_model_note(value, self.model_list(store).get()[0])
            if note:
                return 400, {"error": note}
        ru, en = source(origin)
        store.set_config("reviewer_model", value)
        store.event("config", None, L(f"модель ревьюера: {value or 'по умолчанию opencode'} ({ru})",
                                      f"reviewer model: {value or 'opencode default'} ({en})"))
        return 200, {"ok": True, "reviewer_model": value}

    def enqueue(self, store, body, origin):
        """value = {title, text}: новая задача с id из названия."""
        value = body.get("value")
        if not isinstance(value, dict):
            return 400, {"error": L("нужны название и текст задачи", "a task title and text are needed")}
        title = " ".join(str(value.get("title") or "").split())[:200]
        text = str(value.get("text") or "").strip()
        if not text or len(text) > 20000:
            return 400, {"error": L("пустой или слишком длинный текст задачи", "the task text is empty or too long")}
        lock = aiflow.FileLock(store.runs / "tick.lock", stale_minutes=15)
        if not lock.acquire(wait_seconds=120):
            return 400, {"error": L("очередь занята дольше 2 минут, повторите позже",
                                    "the queue is busy for more than 2 minutes, try again later")}
        try:
            tid = task_id_for(store, title or text.splitlines()[0])
            t = aiflow.normalize_task({"id": tid, "title": title or tid, "text": text})
            store.save_task(t)
            ru, en = source(origin)
            store.event("enqueued", tid, L(f"{tid}: поставлена в очередь ({ru})", f"{tid}: queued ({en})"))
        finally:
            lock.release()
        self.hurry(store)
        return 200, {"ok": True, "id": tid}

    def gh_for(self, store):
        return tools.GH(store.root)

    def rerun_ci(self, store, body, origin):
        """Перезапустить упавшие задания CI задачи: `gh run rerun <run> --failed` для каждой сборки с упавшим
        заданием. Только сборки PR, который очередь уже ведёт, — как «Повторить»."""
        tid = body.get("id")
        t = store.task(tid) if tid else None
        if not t:
            return _unknown()
        runs = []
        for j in (t.get("ci_checks") or {}).get("jobs") or []:
            if j.get("status") in core.CI_RERUN_STATUSES and j.get("run_id") and j["run_id"] not in runs:
                runs.append(j["run_id"])
        if not runs:
            return 409, {"error": L("нет упавших заданий, которые можно перезапустить",
                                    "no failed jobs that can be rerun")}
        gh = self.gh_for(store)
        for run_id in runs:
            p = gh.call("run", "rerun", str(run_id), "--failed")
            if p.returncode != 0:
                msg = (p.stderr or p.stdout or "").strip()[:300] or f"gh run rerun {run_id}"
                return 502, {"error": msg}
        self.hurry(store)
        return 200, {"ok": True, "runs": runs}

    def rerun_script(self, store, body, origin):
        """Повторить скрипты шага задачи с выбранного (сейчас — after_merge на шаге «Мерж»). Условия проверяются
        здесь, чтобы панель получила ответ, и ещё раз в проходе очереди, который применяет команду."""
        tid = body.get("id")
        t = store.task(tid) if tid else None
        if not t:
            return _unknown()
        if body.get("hook") != "after_merge":
            return 400, {"error": L("неизвестный скрипт шага", "unknown step script")}
        cmds = [str(c) for c in store.config().get("after_merge") or [] if str(c).strip()]
        why, _ = core.after_merge_rerun(t, cmds, body.get("index"))
        if why:
            return 409, {"error": {
                "state": L("повторить можно только после мержа, и только если заданы команды after_merge",
                           "a rerun is possible only after the merge, and only when after_merge commands are set"),
                "busy": L("команды after_merge уже ждут запуска или идут", "the after_merge commands are already wanted or running"),
                "index": L("нет скрипта с таким номером", "there is no script with this number")}[why]}
        store.command({"cmd": "rerun_script", "id": tid, "hook": "after_merge", "index": body.get("index")})
        return self._done(store)

    def get_settings(self, store, body, origin):
        """Настройки проекта для формы; команда тестов — только локальной панели."""
        items, error = self.model_list(store).get(bool(body.get("refresh")))
        cfg = store.config()
        out = {"reviewer_model": cfg.get("reviewer_model") or "", "explorer": aiflow.explorer_mode(cfg),
               "coordinator_model": cfg.get("coordinator_model") or "sonnet",
               "coordinator_effort": cfg.get("coordinator_effort") or "",
               "description": cfg.get("description") or ""}
        if origin == PANEL:
            out["test_command"] = aiflow.test_command(cfg)
            out["node"] = self._node_view()
        return 200, {**out, "models": items, "models_error": error, "version": self._version(origin)}

    @staticmethod
    def _node_view() -> dict:
        """Связь этой машины с aiflow-server для формы настроек: без путей и ключей."""
        import aiflow_node
        s = aiflow_node.status()
        nid = s.get("node_id")
        err = s.get("last_error") or {}
        return {"origin": s.get("origin"), "name": s.get("name"), "status": s["status"],
                "fingerprint": aiflow_node.fingerprint(nid) if nid else None,
                "error": str(err.get("message") or "")[:160] if aiflow_node._failing(s) else ""}

    def node_join(self, store, body, origin):
        """Войти в сервер: то же, что `aiflow node join`. Нода одна на машину, проект не нужен."""
        import aiflow_node
        name = " ".join(str(body.get("name") or "").split()) or None
        r = aiflow_node.enroll(str(body.get("value") or "").strip(), name)
        if r["code"] != 0:
            return 400, {"error": r["message"]}
        return 200, {"ok": True, "status": r["status"], "origin": r["origin"], "fingerprint": r["fingerprint"]}

    def node_leave(self, store, body, origin):
        import aiflow_node
        aiflow_node.leave(quiet=True)
        return 200, {"ok": True}

    def get_version(self, store, body, origin):
        """Версия плагина отдельно от настроек: без списка моделей (opencode models бывает долгим)."""
        return 200, {"version": self._version(origin)}

    @staticmethod
    def _version(origin):
        info = core.version_info()
        can = origin == PANEL and bool(info["repo"])
        reason = info["reason"] if origin == PANEL else L("обновление — только в локальной панели", "updating is only in the local panel")
        return {"build": info["build"], "commit_url": info["commit_url"], "marketplace": info["marketplace"],
                "can_update": can, "reason": "" if can else reason}

    def check_update(self, store, body, origin):
        """Есть ли в репозитории маркетплейса коммит новее установленного."""
        info = core.version_info()
        if not info["repo"]:
            return 400, {"error": info["reason"]}
        try:
            latest = tools.latest_commit(info["repo"])
        except aiflow.AiflowError as e:
            return 400, {"error": str(e)}
        build = info["build"]
        return 200, {"latest": latest, "current": build, "update": not (latest.startswith(build) or build.startswith(latest)),
                     "latest_url": f"https://github.com/{info['repo']}/commit/{latest}"}

    def update_plugin(self, store, body, origin):
        info = core.version_info()
        if not info["marketplace"]:
            return 400, {"error": info["reason"]}
        try:
            output = tools.update_plugin(info["marketplace"])
        except aiflow.AiflowError as e:
            return 400, {"error": str(e)}
        return 200, {"ok": True, "output": output}


# имя → (обработчик, можно ли удалённо, что нужно). Удалённый список — протокол v1 (§4.7)
# действия, которыми пользователь занялся задачей: её системные уведомления больше не нужны (aiflow_service.handled)
HANDLES_TASK = {"retry", "approve", "cancel", "hold", "amend", "add_files", "after", "open_session", "open_reviewer", "allow_paths"}

REGISTRY: dict[str, tuple] = {
    "tick": (Actions.tick, True, NONE),
    "pause": (Actions.pause, True, INIT),
    "resume": (Actions.resume, True, INIT),
    # ответ на вопрос о красной базовой ветке; в протоколе v1 их нет: только панель этой машины
    "accept_red": (Actions.accept_red, False, INIT),
    "fix_base": (Actions.fix_base, False, INIT),
    "retry": (Actions.retry, True, INIT),
    "approve": (Actions.approve, True, INIT),
    "undo": (Actions.undo, True, INIT),
    "rerun_ci": (Actions.rerun_ci, True, INIT),  # перезапускает CI PR, который очередь уже ведёт, как retry
    "rerun_script": (Actions.rerun_script, False, INIT),  # команды — локальный текст, возможно с путями: только панель
    "cancel": (Actions.cancel, True, INIT),
    "hold": (Actions.hold, True, INIT),
    "unhold": (Actions.hold, True, INIT),
    "amend": (Actions.amend, True, INIT),
    "after": (Actions.after, True, INIT),
    "set_description": (Actions.set_description, True, INIT),
    "set_explorer": (Actions.set_explorer, True, INIT),
    "set_reviewer_model": (Actions.set_reviewer_model, True, INIT),
    "set_coordinator_model": (Actions.set_coordinator_model, False, INIT),  # чат — только у локальной службы
    "enqueue": (Actions.enqueue, True, INIT),
    "get_settings": (Actions.get_settings, True, INIT),
    "get_version": (Actions.get_version, False, NONE),  # плагин этой машины: только локальная панель
    "open_url": (Actions.open_url, False, NONE),
    "open_folder": (Actions.open_folder, False, STORE),
    "set_lang": (Actions.set_lang, False, NONE),
    "forget": (Actions.forget, False, STORE),
    "open_session": (Actions.open_session, False, INIT),
    "open_orchestrator": (Actions.open_orchestrator, False, INIT),
    "open_reviewer": (Actions.open_reviewer, False, INIT),
    "allow_paths": (Actions.allow_paths, False, INIT),
    "add_files": (Actions.add_files, False, INIT),  # файлы — на диск этой машины: только локальная панель
    "set_test_command": (Actions.set_test_command, False, INIT),
    "node_join": (Actions.node_join, False, NONE),  # нода — одна на машину: удалённо не входит и не выходит
    "node_leave": (Actions.node_leave, False, NONE),
    "check_update": (Actions.check_update, False, NONE),  # плагин этой машины: только локальная панель
    "update_plugin": (Actions.update_plugin, False, NONE),
}

REMOTE_ACTIONS = frozenset(name for name, (_, ok, _) in REGISTRY.items() if ok)
