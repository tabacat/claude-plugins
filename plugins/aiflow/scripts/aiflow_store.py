"""Состояние очереди на диске: папка .aiflow проекта (Store), настройки, отчёты сессий, файловый lock.
"""
from __future__ import annotations

import json
import os
import time
import uuid
from pathlib import Path

from aiflow_core import (
    AiflowError, COMPLEXITIES, DEFAULT_CONFIG, KINDS, MODEL_FIELDS, REVIEW_PAUSES, TASK_ID_RE, TERMINAL,
    L, check_model_field, iso,
    owner_alive, read_json, write_json,
)

# ---------------------------------------------------------------- storage

def sync_queue(q: dict) -> dict:
    """Пересчитать производные поля очереди: paused — главная из причин, по которым очередь стоит целиком
    (сначала бессрочные); review_hold — причины, которые держат только ревью и мерж (красная базовая ветка);
    review_lock — первый PR на ревью."""
    every = q.get("pauses") or {}
    pauses = {r: p for r, p in every.items() if r not in REVIEW_PAUSES}
    if pauses:
        reason = sorted(pauses, key=lambda r: (bool(pauses[r].get("until")), pauses[r].get("at") or ""))[0]
        q["paused"] = {**pauses[reason], "reason": reason, "reasons": sorted(pauses)}
    else:
        q["paused"] = None
    hold = sorted(r for r in every if r in REVIEW_PAUSES)
    q["review_hold"] = {**every[hold[0]], "reasons": hold} if hold else None
    locks = q.get("review_locks") or []
    q["review_lock"] = locks[0] if locks else None
    return q


STATE_DIR = ".aiflow"
LEGACY_STATE_DIR = "runs"  # так папка называлась до 0.2.85


def state_dir(root: Path) -> Path:
    """Папка состояния очереди в репозитории. Старая runs/ действует, пока проект не переехал."""
    new, old = Path(root) / STATE_DIR, Path(root) / LEGACY_STATE_DIR
    if not new.exists() and (old / "config.json").is_file():
        return old
    return new


def migrate_state_dir(root: Path) -> str | None:
    """Переезд runs/ → .aiflow/. Только когда нет идущих задач: у живых сессий старые пути уже в промптах.
    Возвращает строку для журнала или None, если переезжать нечего или пока нельзя."""
    root = Path(root)
    new, old = root / STATE_DIR, root / LEGACY_STATE_DIR
    if new.exists() or not (old / "config.json").is_file():
        return None
    store = Store(root)
    if any(t.get("state") not in TERMINAL for t in store.tasks()):
        return None
    os.rename(old, new)
    store = Store(root)
    cfg = read_json(new / "config.json", None)
    if isinstance(cfg, dict) and isinstance(cfg.get("protected_paths"), list) and "runs/**" in cfg["protected_paths"]:
        cfg["protected_paths"] = [".aiflow/**" if x == "runs/**" else x for x in cfg["protected_paths"]]
        write_json(new / "config.json", cfg)
    gi = root / ".gitignore"
    if gi.exists():
        raw = gi.read_bytes().decode("utf-8")
        eol = "\r\n" if "\r\n" in raw else "\n"
        lines = raw.splitlines()
        if ".aiflow/" not in lines:
            lines = [".aiflow/" if x.strip() in ("runs/", "runs", "/runs/", "/runs") else x for x in lines]
            if ".aiflow/" not in lines:
                lines.append(".aiflow/")
            gi.write_bytes((eol.join(lines) + eol).encode("utf-8"))
    store.event("config", None, L("папка состояния переименована: runs/ → .aiflow/",
                                  "state folder renamed: runs/ → .aiflow/"))
    return "runs/ → .aiflow/"


# Перезапуски заданий CI, упавших без единого упавшего шага (раннер не пришёл или пропал), — одна запись на проект:
# {имя задания: {n, at, url, told}}. Её ведут и раунд ревью (свой процесс), и проверка базовой ветки. Так было:
# счётчик жил в задаче и сбрасывался другим исходом раунда, а у новой задачи и нового коммита базы начинался с
# нуля, и одно и то же задание без раннера перезапускалось часами.
CI_INFRA_FILE = "ci_infra_reruns.json"
CI_INFRA_RERUNS = 3  # перезапусков одного задания: дальше это не разовый сбой раннера, а повод звать человека


def _reruns(v) -> int:
    try:
        return int((v or {}).get("n") or 0)
    except (TypeError, ValueError, AttributeError):
        return 0


def infra_reruns(root: Path) -> dict[str, dict]:
    """Запись перезапусков. Нет файла или он испорчен — запись пустая."""
    data = read_json(state_dir(root) / CI_INFRA_FILE, {})
    if not isinstance(data, dict):
        return {}
    return {str(k): v for k, v in data.items() if isinstance(v, dict)}


def _save_infra_reruns(root: Path, rec: dict) -> None:
    path = state_dir(root) / CI_INFRA_FILE
    if rec:
        write_json(path, rec)  # атомарно: два писателя теряют разве что одно увеличение, но не портят файл
    else:
        path.unlink(missing_ok=True)


def bump_infra_reruns(root: Path, jobs, url: str) -> dict[str, dict]:
    """Перезапуск запрошен: +1 каждому заданию. → новая запись."""
    rec, at = infra_reruns(root), iso()
    for j in jobs:
        old = rec.get(j) or {}
        rec[j] = {**old, "n": _reruns(old) + 1, "at": at, "url": url}
    _save_infra_reruns(root, rec)
    return rec


def forget_infra_reruns(root: Path, jobs=None) -> None:
    """Задания прошли: убрать их из записи (None — все)."""
    rec = infra_reruns(root)
    keep = {} if jobs is None else {k: v for k, v in rec.items() if k not in set(jobs)}
    if keep != rec:
        _save_infra_reruns(root, keep)


def exhausted_infra_jobs(rec: dict, jobs, limit: int = CI_INFRA_RERUNS) -> list[str]:
    """Задания, которые перезапускались уже limit раз."""
    return [j for j in jobs if _reruns(rec.get(j)) >= limit]


def tell_infra_jobs(root: Path, jobs) -> list[str]:
    """Отметить, что человеку сказали про эти задания. → те, о которых ещё не говорили."""
    rec, at = infra_reruns(root), iso()
    new = [j for j in jobs if j in rec and not rec[j].get("told")]
    for j in new:
        rec[j]["told"] = at
    if new:
        _save_infra_reruns(root, rec)
    return new


def stale_settings(user: dict) -> dict[str, str]:
    """Значения в .aiflow/config.json, которые были умолчаниями прежних версий: ключ совета → текст.
    aiflow их не меняет — пользователь мог выбрать их сам, — а говорит о них: один раз событием в панели
    (Store.new_advice) и в `aiflow doctor`."""
    out = {}
    if user.get("notify") == "important":
        out["notify"] = L('"notify": "important" — умолчание до версии 0.2.47: монитор будит оркестратора на каждое '
                          'событие, которое ждёт вас, а это токены. Теперь умолчание — "answers" (только ответы на '
                          'вопросы): об остальном говорят системные уведомления и панель',
                          '"notify": "important" was the default before version 0.2.47: the monitor wakes the '
                          'orchestrator on every event that waits for you, and that costs tokens. The default is now '
                          '"answers" (only answers to questions): system notifications and the panel cover the rest')
    if isinstance(user.get("worker_model"), str):
        out["worker_model"] = L(f'"worker_model": "{user["worker_model"]}" — одна модель исполнителя на все задачи '
                                '(умолчание до версии 0.2.57). Модель по сложности задачи: "worker_model": '
                                '{"trivial": "haiku", "simple": "sonnet", "complex": "opus"} и "worker_effort": '
                                '{"trivial": "high", "simple": "medium", "complex": "high"}',
                                f'"worker_model": "{user["worker_model"]}" is one worker model for all tasks (the '
                                'default before version 0.2.57). A model by task complexity: "worker_model": '
                                '{"trivial": "haiku", "simple": "sonnet", "complex": "opus"} and "worker_effort": '
                                '{"trivial": "high", "simple": "medium", "complex": "high"}')
    if str(user.get("base_fix") or "").lower() == "auto":
        out["base_fix"] = L('"base_fix": "auto" — умолчание прежних версий: когда базовая ветка красная и после '
                            'перезапуска сборки, aiflow сам ставит задачу на починку. Теперь умолчание — "ask": aiflow '
                            'спрашивает вас уведомлением, поставить такую задачу или продолжить ревью и мерж',
                            '"base_fix": "auto" was the default of earlier versions: when the base branch is red after '
                            'the build rerun too, aiflow adds a fix task itself. The default is now "ask": aiflow asks '
                            'you in a notification whether to add that task or to continue review and merge')
    if "**/auth/**" in (user.get("protected_paths") or []):
        out["auth_path"] = L('"**/auth/**" в protected_paths — умолчание до версии 0.2.107: под него попадает и папка '
                             'экрана входа во фронтенде. Если защищать нужно серверный код, замените на его путь',
                             '"**/auth/**" in protected_paths was the default before version 0.2.107: it also covers the '
                             'frontend sign-in screen folder. If you need to protect server code, replace it with that path')
    return out


class Store:
    def __init__(self, root: Path):
        self.root = root
        self.runs = state_dir(root)

    @property
    def initialized(self) -> bool:
        return (self.runs / "config.json").is_file()

    def config(self) -> dict:
        user = read_json(self.runs / "config.json", {}) or {}
        cfg = json.loads(json.dumps(DEFAULT_CONFIG))
        for k, v in user.items():
            if isinstance(v, dict) and isinstance(cfg.get(k), dict):
                cfg[k].update(v)
            else:
                cfg[k] = v
        return cfg

    def migrate_config(self) -> list[str]:
        """Дописать в .aiflow/config.json ключи, появившиеся в новой версии. Заданные значения не меняются:
        строка на месте словаря (например, worker_effort: "high") так и остаётся, списки не дополняются."""
        path = self.runs / "config.json"
        user = read_json(path, None)
        if not isinstance(user, dict):
            return []
        added = []
        for k, v in DEFAULT_CONFIG.items():
            if k not in user:
                user[k] = json.loads(json.dumps(v))
                added.append(k)
            elif isinstance(v, dict) and isinstance(user[k], dict):
                for sk, sv in v.items():
                    if sk not in user[k]:
                        user[k][sk] = sv
                        added.append(f"{k}.{sk}")
        if added:
            write_json(path, user)
        return added

    def advice(self) -> dict[str, str]:
        """Советы по настройкам проекта, оставшимся от умолчаний прежних версий: ключ → текст."""
        user = read_json(self.runs / "config.json", None)
        return stale_settings(user) if isinstance(user, dict) else {}

    def new_advice(self) -> dict[str, str]:
        """Советы, о которых проект ещё не слышал. Каждый отдаётся один раз: что уже сказано, помнит
        .aiflow/advice.json."""
        path = self.runs / "advice.json"
        seen = (read_json(path, {}) or {}).get("seen") or []
        fresh = {k: v for k, v in self.advice().items() if k not in seen}
        if fresh:
            write_json(path, {"seen": sorted({*seen, *fresh})})
        return fresh

    def set_config(self, key: str, value) -> None:
        """Меняет один ключ в .aiflow/config.json, остальное содержимое файла сохраняет как есть."""
        path = self.runs / "config.json"
        user = read_json(path, None)
        if not isinstance(user, dict):
            raise AiflowError(L(".aiflow/config.json не найден или повреждён — выполните aiflow init",
                                ".aiflow/config.json is missing or damaged — run aiflow init"))
        user[key] = value
        write_json(path, user)

    def queue(self) -> dict:
        """pauses — причины паузы {причина: {at, until, note}}: очередь стоит, пока есть хоть одна.
        review_locks — задачи, чьи PR сейчас на ревью. paused и review_lock — производные, для панели."""
        q = read_json(self.runs / "queue.json", {}) or {}
        if not isinstance(q.get("pauses"), dict):  # файл старой версии: одна пауза, один lock
            old = q.get("paused")
            q["pauses"] = {old.get("reason") or "manual": old} if isinstance(old, dict) else {}
        if not isinstance(q.get("review_locks"), list):
            q["review_locks"] = [q["review_lock"]] if q.get("review_lock") else []
        return sync_queue(q)

    def save_queue(self, q: dict) -> None:
        write_json(self.runs / "queue.json", sync_queue(q))

    def approved_path(self, tid: str) -> Path:
        """Отпечаток диффа, который ревьюер одобрил: тот же дифф после rebase повторно не ревьюится."""
        return self.runs / tid / "approved.json"

    def task_path(self, tid: str) -> Path:
        return self.runs / tid / "task.json"

    def plan_review_path(self, tid: str) -> Path:
        """Итог ревью плана (`aiflow review-plan`): замечания ревьюера или причина сбоя."""
        return self.runs / tid / "plan-review.json"

    def notes_path(self, tid: str) -> Path:
        """Заметки планировщика о коде для исполнителя (отчёт plan_ready с --details-file)."""
        return self.runs / tid / "notes.md"

    def task(self, tid: str) -> dict | None:
        return read_json(self.task_path(tid))

    def tasks(self) -> list[dict]:
        out = []
        for p in sorted(self.runs.glob("*/task.json")):
            t = read_json(p)
            if isinstance(t, dict) and t.get("id"):
                out.append(t)
        out.sort(key=lambda t: (t.get("created_at") or "", t["id"]))
        return out

    def save_task(self, t: dict) -> None:
        write_json(self.task_path(t["id"]), t)

    def report(self, tid: str) -> dict | None:
        return read_json(self.runs / tid / "report.json")

    def review(self, tid: str) -> dict | None:
        return read_json(self.runs / tid / "review.json")

    def log(self, tid: str, entry: dict) -> None:
        p = self.runs / tid / "log.jsonl"
        p.parent.mkdir(parents=True, exist_ok=True)
        with p.open("a", encoding="utf-8") as f:
            f.write(json.dumps({"at": iso(), **entry}, ensure_ascii=False) + "\n")

    def event(self, kind: str, tid: str | None, text: str) -> dict:
        ev = {"at": iso(), "kind": kind, "task": tid, "text": text}
        self.runs.mkdir(parents=True, exist_ok=True)
        with (self.runs / "events.jsonl").open("a", encoding="utf-8") as f:
            f.write(json.dumps(ev, ensure_ascii=False) + "\n")
        return ev

    def events(self, limit: int = 50) -> list[dict]:
        p = self.runs / "events.jsonl"
        if not p.is_file():
            return []
        lines = p.read_text(encoding="utf-8", errors="replace").splitlines()[-limit:]
        out = []
        for line in lines:
            try:
                out.append(json.loads(line))
            except json.JSONDecodeError:
                pass
        return out

    # Команды очереди (commands.jsonl) применяет ближайший проход очереди. До тех пор команду можно забрать
    # назад (drop_command): так отменяется клик по кнопке уведомления. Запись, разбор и отмена идут под одним
    # замком, иначе отмена, переписывающая файл, вернула бы команду, которую проход уже забрал.
    def _commands_lock(self) -> "FileLock":
        self.runs.mkdir(parents=True, exist_ok=True)
        lock = FileLock(self.runs / "commands.lock", stale_minutes=1)
        lock.acquire(wait_seconds=10)
        return lock

    def command(self, cmd: dict) -> str:
        """Поставить команду в очередь. → её id (cid): по нему команду можно отменить до прохода очереди."""
        cid = uuid.uuid4().hex[:12]
        lock = self._commands_lock()
        try:
            with (self.runs / "commands.jsonl").open("a", encoding="utf-8") as f:
                f.write(json.dumps({"at": iso(), "cid": cid, **cmd}, ensure_ascii=False) + "\n")
        finally:
            lock.release()
        return cid

    def pending_commands(self) -> list[dict]:
        p = self.runs / "commands.jsonl"
        cmds = []
        if p.is_file():
            for line in p.read_text(encoding="utf-8", errors="replace").splitlines():
                try:
                    cmds.append(json.loads(line))
                except json.JSONDecodeError:
                    pass
        return cmds

    def take_commands(self) -> list[dict]:
        p = self.runs / "commands.jsonl"
        if not p.is_file():
            return []
        lock = self._commands_lock()
        if not lock.held:
            return []  # замок держит отмена или запись: команды заберёт следующий проход
        try:
            cmds = self.pending_commands()
            # На Windows файл не удаляется, пока его читает другой поток: панель и снимок для сервера смотрят
            # ждущие команды без замка. Так было: проход падал с PermissionError. Повторяем; если файл всё ещё
            # занят, команды остаются в нём до следующего прохода — вернуть их сейчас значило бы применить дважды.
            for _attempt in range(20):
                try:
                    p.unlink(missing_ok=True)
                    return cmds
                except PermissionError:
                    time.sleep(0.05)
            return []
        finally:
            lock.release()

    def drop_command(self, cid: str) -> dict | None:
        """Отменить команду, которую очередь ещё не применила. → отменённая команда; None — её уже нет
        (проход очереди её забрал) или такой не было."""
        if not cid:
            return None
        lock = self._commands_lock()
        if not lock.held:
            return None
        try:
            cmds = self.pending_commands()
            gone = next((c for c in cmds if c.get("cid") == cid), None)
            if gone is None:
                return None
            rest = [c for c in cmds if c is not gone]
            p = self.runs / "commands.jsonl"
            tmp = self.runs / f".commands.{os.getpid()}.tmp"
            tmp.write_text("".join(json.dumps(c, ensure_ascii=False) + "\n" for c in rest), encoding="utf-8")
            os.replace(tmp, p)
            return gone
        finally:
            lock.release()


def write_report(root: Path, tid: str, role: str, status: str, pr: int | None = None,
                 summary: str = "", details: str = "", complexity: str | None = None,
                 model: str | None = None, effort: str | None = None) -> dict:
    store = Store(root)
    if not store.task(tid):
        raise AiflowError(L(f"задача {tid} не найдена в {store.runs}", f"task {tid} not found in {store.runs}"))
    rep = {"rid": uuid.uuid4().hex, "at": iso(), "role": role, "status": status,
           "pr": pr, "summary": summary.strip(), "details": details.strip()}
    if complexity:
        rep["complexity"] = complexity
    # модель и effort интерактивной сессии: пользователь назвал их в разговоре с планировщиком
    for field, value in (("model", model), ("effort", effort)):
        value = check_model_field(f"worker_{field}", value)
        if value:
            rep[field] = value
    write_json(store.runs / tid / "report.json", rep)
    store.log(tid, {"report": rep})
    return rep


class FileLock:
    """Простой межпроцессный lock на файле с pid владельца."""

    def __init__(self, path: Path, stale_minutes: float = 10):
        self.path = path
        self.stale = stale_minutes
        self.held = False

    def acquire(self, wait_seconds: float = 0, extra: dict | None = None) -> bool:
        deadline = time.time() + wait_seconds
        self.path.parent.mkdir(parents=True, exist_ok=True)
        while True:
            try:
                fd = os.open(self.path, os.O_CREAT | os.O_EXCL | os.O_WRONLY)
                os.write(fd, json.dumps({"pid": os.getpid(), "at": iso(), **(extra or {})}).encode())
                os.close(fd)
                self.held = True
                return True
            except FileExistsError:
                info = read_json(self.path, {}) or {}
                if not info and self._file_age_minutes() < 0.1:
                    time.sleep(0.2)  # файл только что создан, pid ещё не записан
                    continue
                if not owner_alive(info):
                    try:
                        self.path.unlink()
                    except FileNotFoundError:
                        pass
                    continue
                if time.time() >= deadline:
                    return False
                time.sleep(0.5)

    def _file_age_minutes(self) -> float:
        try:
            return (time.time() - self.path.stat().st_mtime) / 60
        except FileNotFoundError:
            return 1e9

    def release(self) -> None:
        if self.held:
            try:
                self.path.unlink()
            except FileNotFoundError:
                pass
            self.held = False

    def owner(self) -> int:
        return owner_alive(read_json(self.path, {}) or {})

    def data(self) -> dict | None:
        """Содержимое lock-файла, если его владелец жив."""
        info = read_json(self.path, {}) or {}
        return info if owner_alive(info) else None


def normalize_task(raw: dict) -> dict:
    tid = str(raw.get("id", "")).strip().lower()
    if not TASK_ID_RE.match(tid):
        raise AiflowError(L(f"некорректный id задачи: {tid!r} (латиница, цифры, дефисы)",
                            f"invalid task id: {tid!r} (Latin letters, digits, hyphens)"))
    kind = raw.get("kind") or "task"
    if kind not in KINDS:
        raise AiflowError(L(f"{tid}: kind должен быть одним из {', '.join(KINDS)}", f"{tid}: kind must be one of {', '.join(KINDS)}"))
    cx = raw.get("complexity") or None  # обычно не задаётся: оценивает планировщик
    if cx is not None and cx not in COMPLEXITIES:
        raise AiflowError(L(f"{tid}: complexity должен быть одним из {', '.join(COMPLEXITIES)}",
                            f"{tid}: complexity must be one of {', '.join(COMPLEXITIES)}"))
    text = str(raw.get("text") or "").strip()
    if not text:
        raise AiflowError(L(f"{tid}: пустой text", f"{tid}: text is empty"))
    try:
        models = {f: check_model_field(f, raw.get(f)) for f in MODEL_FIELDS}
    except AiflowError as e:
        raise AiflowError(f"{tid}: {e}") from None
    try:
        items = max(1, int(raw.get("items") or 1))  # сколько независимых мелких пунктов в одной задаче
    except (TypeError, ValueError):
        raise AiflowError(L(f"{tid}: items должен быть числом пунктов задачи",
                            f"{tid}: items must be the number of items in the task")) from None
    # base_fix — задача чинит красную базовую ветку: пользователь поставил её сам, и очередь не ставит свою
    # fix-base-<sha> вдобавок, а красная ветка не держит её ревью и мерж
    fixes_base = {"base_fix": True} if raw.get("base_fix") is True and kind == "task" else {}
    # интерактивная сессия идёт сразу к исполнителю (без плана); interactive у обычной задачи — исполнитель после
    # реализации ждёт пользователя в своей сессии, а не уходит на ревью сам
    goal = {}
    if kind == "goal" and raw.get("goal_rounds") not in (None, ""):
        try:  # своё число кругов у цели; без него — настройка goal_max_rounds
            goal["goal_max_rounds"] = max(1, int(raw["goal_rounds"]))
        except (TypeError, ValueError):
            raise AiflowError(L(f"{tid}: goal_rounds должен быть числом кругов", f"{tid}: goal_rounds must be a number of rounds")) from None
    live = {"direct": True, "interactive": True} if kind == "session" else (
        {"interactive": True} if raw.get("interactive") is True and kind == "task" else {})
    return {
        "id": tid, "title": str(raw.get("title") or tid).strip(), "text": text, "complexity": cx, "kind": kind,
        "items": items, **fixes_base, **live, **goal,
        "depends_on": [str(d) for d in raw.get("depends_on") or []],
        "ui": raw.get("ui") or None,
        **models,
        "allowed_protected_paths": [],
        "state": "new", "pr": None, "sessions": {"planner": [], "worker": []},
        "usage": {}, "created_at": iso(), "state_at": iso(),
        "history": [{"at": iso(), "event": "created", "by": "intake"}],
    }
