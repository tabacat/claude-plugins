"""Расход токенов и цена: журналы сессий Claude Code, прогоны ревьюера, чаты координатора.
"""
from __future__ import annotations

import datetime as dt
import glob
import json
import os
import re
import time
from pathlib import Path

from aiflow_core import LDict, aiflow_home, iso, parse_iso, read_json, step_spans, write_json
from aiflow_store import Store

# ---------------------------------------------------------------- usage

# cache_write — вся запись в кэш; cache_write_1h — её часть с часовым сроком жизни (она дороже)
TOKEN_KINDS = ("input", "output", "cache_read", "cache_write", "cache_write_1h")

# Цены API Anthropic, $ за 1 млн токенов: (вход, выход, чтение из кэша). Запись в кэш считается от цены
# входа: ×1.25 на 5 минут, ×2 на час. Это оценка «сколько стоило бы по API»: на подписке вы платите не
# за токены. Свои цены — в ~/.aiflow/config.json: "prices": {"<начало id модели>": {"input": …,
# "output": …, "cache_read": …}}. Модель ищется по самому длинному совпавшему началу id.
PRICES = {
    "claude-fable-5-2": (8.0, 40.0, 0.20), "claude-mythos-5-2": (8.0, 40.0, 0.20),
    "claude-fable-5-1": (10.0, 50.0, 1.0), "claude-mythos-5-1": (10.0, 50.0, 1.0),
    "claude-fable-5": (10.0, 50.0, 1.0), "claude-mythos-5": (10.0, 50.0, 1.0),
    "claude-opus-5-5": (4.0, 20.0, 0.20), "claude-opus-5": (5.0, 25.0, 0.50),
    "claude-opus-4": (5.0, 25.0, 0.50),
    "claude-sonnet-5-5": (2.0, 10.0, 0.10), "claude-sonnet-5": (2.0, 10.0, 0.20),
    "claude-sonnet-4": (3.0, 15.0, 0.30),
    "claude-haiku-5-5": (0.10, 0.50, 0.01), "claude-haiku-4-5": (1.0, 5.0, 0.10),
}
CACHE_WRITE_5M, CACHE_WRITE_1H = 1.25, 2.0


def price_table() -> dict[str, tuple]:
    """Встроенные цены плюс свои из ~/.aiflow/config.json."""
    table = dict(PRICES)
    user = (read_json(aiflow_home() / "config.json", {}) or {}).get("prices")
    for model, p in (user.items() if isinstance(user, dict) else ()):
        try:
            inp = float(p["input"])
            table[str(model)] = (inp, float(p["output"]), float(p.get("cache_read", inp * 0.1)))
        except (TypeError, ValueError, KeyError):
            continue
    return table


def model_price(model: str, table: dict[str, tuple]) -> tuple | None:
    hits = [k for k in table if str(model or "").startswith(k)]
    return table[max(hits, key=len)] if hits else None


def usage_cost(model: str, u: dict, table: dict[str, tuple]) -> float | None:
    """Стоимость расхода одной модели в долларах; None — цена модели неизвестна."""
    if u.get("reported_cost") is not None:
        return float(u["reported_cost"])  # цену посчитал сам инструмент (ревьюер opencode)
    price = model_price(model, table)
    if not price:
        return None
    inp, out, read = price
    write = int(u.get("cache_write") or 0)
    hour = min(write, int(u.get("cache_write_1h") or 0))
    tokens = (int(u.get("input") or 0) * inp + int(u.get("output") or 0) * out + int(u.get("cache_read") or 0) * read
              + (write - hour) * inp * CACHE_WRITE_5M + hour * inp * CACHE_WRITE_1H)
    return tokens / 1_000_000


def priced(usage: dict[str, dict], table: dict[str, tuple]) -> tuple[dict[str, dict], float, list[str]]:
    """Расход по моделям с полем cost, общая стоимость и модели без цены."""
    out, total, unknown = {}, 0.0, []
    for model, u in usage.items():
        cost = usage_cost(model, u, table)
        out[model] = {**u, "cost": cost}
        if cost is None:
            unknown.append(model)
        else:
            total += cost
    return out, total, unknown
_usage_cache: dict[str, tuple[float, dict]] = {}


def _file_msgs(path: str) -> dict[str, tuple[str, dict, str | None]]:
    """{id сообщения: (модель, usage, время)} одного транскрипта (с кэшем по mtime)."""
    mtime = os.path.getmtime(path)
    cached = _usage_cache.get(path)
    if cached and cached[0] == mtime:
        return cached[1]
    per_msg: dict[str, tuple[str, dict, str | None]] = {}  # стриминг пишет одно сообщение несколько раз — берём последнюю запись
    with open(path, encoding="utf-8", errors="replace") as f:
        for i, line in enumerate(f):
            if '"usage"' not in line:  # без расхода — не разбираем: таких строк большинство
                continue
            try:
                obj = json.loads(line)
            except json.JSONDecodeError:
                continue
            msg = obj.get("message") if isinstance(obj, dict) else None
            if not isinstance(msg, dict) or not isinstance(msg.get("usage"), dict):
                continue
            model = msg.get("model") or "?"
            if model == "<synthetic>":
                continue
            per_msg[msg.get("id") or f"{path}:{i}"] = (model, msg["usage"], obj.get("timestamp"))
    _usage_cache[path] = (mtime, per_msg)
    return per_msg


_INDEX_TTL = 5.0
_transcript_index: dict[str, tuple[float, dict[str, list[str]]]] = {}


def _transcripts(session_id: str) -> list[str]:
    """Журналы сессии в ~/.claude/projects/*/<id>.jsonl. Папки просматриваются один раз на несколько секунд, а не
    glob на каждую сессию: glob по сотням папок проектов — тысячи обращений к диску на одну сессию, и статистика
    по дням (сотни сессий) строилась 10–20 секунд."""
    base = str(Path(os.environ.get("CLAUDE_CONFIG_DIR") or Path.home() / ".claude") / "projects")
    now = time.monotonic()
    got = _transcript_index.get(base)
    if not got or now - got[0] > _INDEX_TTL:
        index: dict[str, list[str]] = {}
        try:
            with os.scandir(base) as dirs:
                for d in dirs:
                    if not d.is_dir():
                        continue
                    try:
                        with os.scandir(d.path) as files:
                            for f in files:
                                if f.name.endswith(".jsonl") and f.is_file():
                                    index.setdefault(f.name[:-6], []).append(f.path)
                    except OSError:
                        continue
        except OSError:
            pass
        got = _transcript_index[base] = (now, index)
    return list(got[1].get(session_id) or [])


def session_messages(session_id: str | None, since: float | None = None) -> dict[str, tuple[str, dict, str | None]]:
    """Все сообщения с расходом одной сессии Claude и её сабагентов: {id: (модель, usage, время)}.
    since — время (epoch): журналы, не менявшиеся с тех пор, пропускаются — сообщений позже в них нет."""
    if not session_id:
        return {}
    files = _transcripts(session_id)
    for main in list(files):
        sub = os.path.join(main[:-6], "subagents")
        try:
            files += [os.path.join(sub, n) for n in os.listdir(sub) if n.endswith(".jsonl")]
        except OSError:
            continue
    out: dict[str, tuple[str, dict, str | None]] = {}
    for path in files:
        try:
            if since is not None and os.path.getmtime(path) < since:
                continue
            out.update(_file_msgs(path))
        except OSError:
            continue
    return out


def message_usage(u: dict) -> dict:
    """usage сообщения API → наш расход (input, output, cache_read, cache_write, cache_write_1h)."""
    return {"input": int(u.get("input_tokens") or 0), "output": int(u.get("output_tokens") or 0),
            "cache_read": int(u.get("cache_read_input_tokens") or 0),
            "cache_write": int(u.get("cache_creation_input_tokens") or 0),
            "cache_write_1h": int((u.get("cache_creation") or {}).get("ephemeral_1h_input_tokens") or 0)}


def last_words(session_id: str | None, limit: int = 420) -> str:
    """Начало последнего сообщения сессии: на чём она остановилась и чего ждёт. Пусто, если журнала нет."""
    if not session_id:
        return ""
    base = Path(os.environ.get("CLAUDE_CONFIG_DIR") or Path.home() / ".claude")
    files = glob.glob(str(base / "projects" / "*" / f"{session_id}.jsonl"))
    if not files:
        return ""
    try:
        with open(files[0], "rb") as f:
            f.seek(0, os.SEEK_END)
            f.seek(max(0, f.tell() - 400_000))
            tail = f.read().decode("utf-8", errors="replace")
    except OSError:
        return ""
    for line in reversed(tail.splitlines()):
        try:
            obj = json.loads(line)
        except ValueError:
            continue
        msg = obj.get("message") if isinstance(obj, dict) else None
        if not isinstance(msg, dict) or obj.get("type") != "assistant" or obj.get("isSidechain"):
            continue
        parts = msg.get("content") if isinstance(msg.get("content"), list) else []
        text = " ".join(str(b.get("text") or "") for b in parts if isinstance(b, dict) and b.get("type") == "text")
        text = re.sub(r"\s+", " ", text).strip()
        if text:
            return text if len(text) <= limit else text[:limit - 1].rstrip() + "…"
    return ""


RESET_RE = re.compile(r"resets?\s+(?:(?P<mon>[A-Za-z]{3,9})\.?\s+(?P<day>\d{1,2}),?\s+(?:at\s+)?)?"
                      r"(?P<h>\d{1,2})(?::(?P<m>\d{2}))?\s*(?P<ap>am|pm)\b(?:\s*\((?P<tz>[^)]+)\))?", re.I)
MONTHS = {m: i for i, m in enumerate(("jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"), 1)}


def reset_time(text: str, said_at: dt.datetime) -> dt.datetime | None:
    """Когда лимит сбросится, по словам Claude Code: «resets 1:50pm (America/New_York)», «resets Dec 3, 9am».
    said_at — когда это сказано: время без даты — ближайшее после него. Часовой пояс — из скобок; если его
    базы нет (в Windows без пакета tzdata), — местный: Claude Code пишет время в поясе этой машины."""
    m = RESET_RE.search(text or "")
    if not m:
        return None
    hour = int(m["h"]) % 12 + (12 if m["ap"].lower() == "pm" else 0)
    minute = int(m["m"] or 0)
    tz = None
    if m["tz"]:
        try:
            from zoneinfo import ZoneInfo
            tz = ZoneInfo(m["tz"].strip())
        except Exception:
            tz = None
    local = said_at.astimezone(tz) if tz else said_at.astimezone()
    try:
        if m["mon"] and m["mon"][:3].lower() in MONTHS:
            at = local.replace(month=MONTHS[m["mon"][:3].lower()], day=int(m["day"]), hour=hour, minute=minute,
                               second=0, microsecond=0)
            if at < local - dt.timedelta(days=1):
                at = at.replace(year=at.year + 1)
        else:
            at = local.replace(hour=hour, minute=minute, second=0, microsecond=0)
            if at <= local:
                at += dt.timedelta(days=1)
    except ValueError:
        return None
    return at.astimezone(dt.timezone.utc)


def last_api_error(session_id: str | None) -> dict | None:
    """Последний ход сессии кончился ошибкой API (Claude Code пишет её в журнал записью isApiErrorMessage) →
    {"error", "status", "text", "at"} или None. Смотрится последняя запись разговора: после ошибки сессию могли
    разбудить, и тогда ошибка уже не её."""
    if not session_id:
        return None
    base = Path(os.environ.get("CLAUDE_CONFIG_DIR") or Path.home() / ".claude")
    files = glob.glob(str(base / "projects" / "*" / f"{session_id}.jsonl"))
    if not files:
        return None
    try:
        with open(files[0], "rb") as f:
            f.seek(0, os.SEEK_END)
            f.seek(max(0, f.tell() - 200_000))
            tail = f.read().decode("utf-8", errors="replace")
    except OSError:
        return None
    for line in reversed(tail.splitlines()):
        try:
            obj = json.loads(line)
        except ValueError:
            continue
        if not isinstance(obj, dict) or obj.get("type") not in ("user", "assistant") or obj.get("isSidechain")                 or obj.get("isMeta"):
            continue
        if obj.get("type") == "user" or not obj.get("isApiErrorMessage"):
            return None  # после ошибки пришло новое сообщение, или ход кончился не ошибкой
        msg = obj.get("message") if isinstance(obj.get("message"), dict) else {}
        parts = msg.get("content")
        text = parts if isinstance(parts, str) else " ".join(
            str(b.get("text") or "") for b in parts or [] if isinstance(b, dict))
        at = parse_iso(obj.get("timestamp")) or dt.datetime.now(dt.timezone.utc)
        return {"error": obj.get("error"), "status": obj.get("apiErrorStatus"), "text": text.strip(), "at": iso(at)}
    return None


def limit_error(session_id: str | None) -> dict | None:
    """Сессия остановилась на лимите использования: её последний ход кончился ошибкой API rate_limit (429).
    → {"text", "at", "reset"} или None. Это надёжнее текста в `claude logs`: слова «лимит» в выводе бывают и про
    саму задачу."""
    hit = last_api_error(session_id)
    if not hit or (hit["error"] != "rate_limit" and hit["status"] != 429):
        return None
    return {"text": hit["text"], "at": hit["at"], "reset": reset_time(hit["text"], parse_iso(hit["at"]))}


def transient_api_error(session_id: str | None) -> dict | None:
    """Ход кончился сбоем связи с API (нет ответа, 5xx, перегрузка), а не лимитом и не отказом запроса:
    сессию можно просто продолжить, когда связь вернётся. → {"text", "at"} или None."""
    hit = last_api_error(session_id)
    if not hit or hit["error"] == "rate_limit" or hit["status"] == 429:
        return None
    status = int(hit["status"]) if str(hit["status"] or "").isdigit() else 0
    if hit["error"] in ("server_error", "overloaded_error", "overloaded", "unknown", "api_error", "timeout")             or status >= 500 or TRANSIENT_API_RE.search(hit["text"]):
        return {"text": hit["text"], "at": hit["at"]}
    return None


TRANSIENT_API_RE = re.compile(r"No response from API|Connection error|ECONNRESET|ETIMEDOUT|socket hang up|"
                              r"fetch failed|Overloaded|Internal server error|timed out", re.I)


def add_usage(into: dict[str, dict], models: dict[str, dict]) -> dict[str, dict]:
    for model, u in models.items():
        m = into.setdefault(model, dict.fromkeys(TOKEN_KINDS, 0))
        for k in TOKEN_KINDS:
            m[k] += int(u.get(k) or 0)
        if u.get("reported_cost") is not None:
            m["reported_cost"] = m.get("reported_cost", 0.0) + float(u["reported_cost"])
        if "cache_write_1h" not in u:
            # запись старой версии, без разбивки по сроку: Claude Code пишет кэш на час — считаем по этой цене
            m["cache_write_1h"] += int(u.get("cache_write") or 0)
        if u.get("cycles"):
            m["cycles"] = m.get("cycles", 0) + int(u["cycles"])
    return into


def cache_hit_rate(u: dict) -> float | None:
    """Доля входных токенов, взятых из кэша, в процентах: cache_read / (input + cache_read + cache_write).
    cache_write уже включает cache_write_1h. Считать от сумм, а не усреднять проценты. Нет входа — None."""
    read = int(u.get("cache_read") or 0)
    total = int(u.get("input") or 0) + read + int(u.get("cache_write") or 0)
    return read / total * 100 if total > 0 else None


def transcript_usage(session_id: str, seen: set[str] | None = None, step=None) -> dict | None:
    """Расход сессии по моделям, вместе с её сабагентами (explorer, researcher и т. п.).
    seen — id сообщений, уже посчитанных в других сессиях задачи: возобновлённая через
    --resume сессия копирует историю предыдущей, и без этого её расход считался бы дважды.
    cycles — циклы модели: сколько раз весь контекст сессии ушёл на сервер и вернулся ответ (текст или вызовы
    инструментов). Каждый ответ — одно сообщение с расходом. Время сессии — это число циклов, умноженное на
    время ответа модели, плюс работа инструментов: по циклам видно, где задача его тратит. cycles — у самой
    сессии, sub_cycles — у её сабагентов; у каждой модели в models — свои.
    step — функция «время сообщения → шаг доски» (aiflow_core.step_finder): с ней в ответе есть steps — циклы
    по шагам, {шаг: {"cycles": у сессии, "sub": у сабагентов}}."""
    base = Path(os.environ.get("CLAUDE_CONFIG_DIR") or Path.home() / ".claude")
    files = glob.glob(str(base / "projects" / "*" / f"{session_id}.jsonl"))
    if not files:
        return None
    files += glob.glob(str(base / "projects" / "*" / session_id / "subagents" / "*.jsonl"))
    models: dict[str, dict] = {}
    main: dict[str, dict] = {}
    steps: dict[str, dict] = {}
    for i, path in enumerate(files):
        try:
            msgs = _file_msgs(path)
        except OSError:
            continue
        fu: dict[str, dict] = {}
        for mid, (model, u, at) in msgs.items():
            if seen is not None:
                if mid in seen:
                    continue
                seen.add(mid)
            key = step(at) if step else None
            if key is not None:
                s = steps.setdefault(key, {"cycles": 0, "sub": 0})
                s["cycles" if i == 0 else "sub"] += 1
            m = fu.setdefault(model, dict.fromkeys(TOKEN_KINDS, 0))
            m["input"] += int(u.get("input_tokens") or 0)
            m["output"] += int(u.get("output_tokens") or 0)
            m["cache_read"] += int(u.get("cache_read_input_tokens") or 0)
            m["cache_write"] += int(u.get("cache_creation_input_tokens") or 0)
            m["cache_write_1h"] += int((u.get("cache_creation") or {}).get("ephemeral_1h_input_tokens") or 0)
            m["cycles"] = m.get("cycles", 0) + 1
        add_usage(models, fu)
        if i == 0:
            main = fu
    tot = {k: sum(u[k] for u in models.values()) for k in TOKEN_KINDS}
    model = max(main, key=lambda m: main[m]["output"], default="")
    cycles = sum(u.get("cycles", 0) for u in main.values())
    return {**tot, "model": model, "models": models, "cycles": cycles,
            "sub_cycles": sum(u.get("cycles", 0) for u in models.values()) - cycles,
            **({"steps": steps} if step else {})}


def transcript_age_minutes(session_id: str | None) -> float | None:
    """Сколько минут назад сессия последний раз что-то записала в свой транскрипт; None — транскрипта нет."""
    if not session_id:
        return None
    base = Path(os.environ.get("CLAUDE_CONFIG_DIR") or Path.home() / ".claude")
    times = []
    for path in glob.glob(str(base / "projects" / "*" / f"{session_id}.jsonl")):
        try:
            times.append(os.path.getmtime(path))
        except OSError:
            pass
    return (time.time() - max(times)) / 60 if times else None


BG_STARTED_RE = re.compile(r"(?:\(ID: |with ID: )(\w+)\)?[^\n]*?Output is being written to: (\S+?\.output)")
BG_DONE_RE = re.compile(r"<task-id>(\w+)</task-id>")


def pending_background(session_id: str | None) -> list[dict]:
    """Фоновые команды Bash сессии, о конце которых ей ещё не сообщили: [{id, output, command}]. Команда уходит
    в фон сама (не уложилась в таймаут) или по run_in_background; о конце сессия узнаёт из <task-notification>,
    а остановленная TaskStop — из его ответа. Оба упоминают <task-id> или id задачи."""
    path = transcript_path(session_id)
    if not path:
        return []
    commands: dict[str, str] = {}
    started: dict[str, dict] = {}
    done: set[str] = set()
    try:
        with open(path, encoding="utf-8", errors="replace") as f:
            for line in f:
                if "tool_use" not in line and "task-id" not in line and "TaskStop" not in line:
                    continue
                try:
                    row = json.loads(line)
                except ValueError:
                    continue
                text = line if row.get("type") == "queue-operation" else ""
                content = (row.get("message") or {}).get("content")
                if isinstance(content, str):
                    text += content
                for c in content if isinstance(content, list) else []:
                    if not isinstance(c, dict):
                        continue
                    if c.get("type") == "tool_use":
                        inp = c.get("input") or {}
                        if c.get("name") == "Bash":
                            commands[str(c.get("id"))] = str(inp.get("command") or "")
                        elif c.get("name") == "TaskStop" and inp.get("task_id"):
                            done.add(str(inp["task_id"]))
                    elif c.get("type") == "tool_result":
                        body = c.get("content")
                        if isinstance(body, list):
                            body = " ".join(str(x.get("text") or "") for x in body if isinstance(x, dict))
                        m = BG_STARTED_RE.search(str(body or ""))
                        if m:
                            started[m.group(1)] = {"id": m.group(1), "output": m.group(2),
                                                   "command": commands.get(str(c.get("tool_use_id")), "")}
                        text += str(body or "")
                done.update(BG_DONE_RE.findall(text))
    except OSError:
        return []
    return [v for k, v in started.items() if k not in done]


def transcript_written_at(session_id: str | None) -> str | None:
    """Когда сессия последний раз что-то записала в свой транскрипт (ISO, UTC); None — транскрипта нет."""
    age = transcript_age_minutes(session_id)
    if age is None:
        return None
    return (dt.datetime.now(dt.timezone.utc) - dt.timedelta(minutes=age)).isoformat(timespec="seconds")


def transcript_path(session_id: str | None) -> str | None:
    if not session_id:
        return None
    base = Path(os.environ.get("CLAUDE_CONFIG_DIR") or Path.home() / ".claude")
    found = glob.glob(str(base / "projects" / "*" / f"{session_id}.jsonl"))
    return max(found, key=lambda p: os.path.getmtime(p)) if found else None


MESSAGE_CHARS = 20_000  # длиннее — обрезается: задание задачи бывает огромным, а панель показывает переписку


def tool_line(name: str, args: dict) -> str:
    """Вызов инструмента одной строкой: имя и самое говорящее из аргументов."""
    for key in ("description", "command", "file_path", "filePath", "path", "pattern", "url", "query", "prompt", "code"):
        v = args.get(key)
        if isinstance(v, str) and v.strip():
            if key in ("file_path", "path"):
                v = re.split(r"[\\/]", v.rstrip("\\/"))[-1]
            return f"{name}: " + " ".join(v.split())[:160]
    return name


AGENT_ID_RE = re.compile(r"^[0-9A-Za-z_-]{4,64}$")


def subagent_files(session_ids: list[str | None]) -> dict[str, str]:
    """Журналы сабагентов сессий: {id сабагента: путь}. Сессия, возобновлённая очередью, — это новый разговор
    с копией истории прежнего: её вызовы агентов лежат в папке прежней сессии, поэтому ищем по всем сессиям задачи."""
    out: dict[str, str] = {}
    for sid in session_ids:
        for main in _transcripts(sid) if sid else []:
            for f in glob.glob(os.path.join(main[:-6], "subagents", "agent-*.jsonl")):
                out[os.path.basename(f)[len("agent-"):-len(".jsonl")]] = f
    return out


def subagent_calls(files: dict[str, str]) -> dict[str, dict]:
    """Вызов инструмента Agent → его сабагент: {tool_use_id: {"agent": id, "type": тип агента}}. Связь — в
    agent-<id>.meta.json рядом с журналом сабагента (toolUseId)."""
    out: dict[str, dict] = {}
    for aid, path in files.items():
        meta = read_json(Path(path[:-len(".jsonl")] + ".meta.json"), {}) or {}
        if meta.get("toolUseId"):
            out[str(meta["toolUseId"])] = {"agent": aid, "type": meta.get("agentType")}
    return out


def _transcript_file(path: str, calls: dict[str, dict] | None = None) -> list[dict]:
    """Переписка одного журнала Claude: сообщения, ответы модели, вызовы инструментов одной строкой. У вызова
    агента, чей журнал найден (calls), — его id: панель показывает переписку сабагента по кнопке."""
    out: list[dict] = []
    with open(path, encoding="utf-8", errors="replace") as f:
        for line in f:
            try:
                obj = json.loads(line)
            except ValueError:
                continue
            kind, msg = obj.get("type"), obj.get("message") or {}
            if kind not in ("user", "assistant") or obj.get("isMeta") or not isinstance(msg, dict):
                continue
            at = obj.get("timestamp")
            content = msg.get("content")
            parts = [{"type": "text", "text": content}] if isinstance(content, str) else content or []
            for part in parts:
                if not isinstance(part, dict):
                    continue
                if part.get("type") == "text" and str(part.get("text") or "").strip():
                    text = str(part["text"]).strip()
                    cut = len(text) > MESSAGE_CHARS
                    out.append({"who": "user" if kind == "user" else "assistant", "at": at,
                                "text": text[:MESSAGE_CHARS] + ("\n…" if cut else "")})
                elif part.get("type") == "tool_use" and kind == "assistant":
                    raw = part.get("input")
                    args: dict = raw if isinstance(raw, dict) else {}
                    name = str(part.get("name") or "?")
                    if name == "SubagentHandback" and str(args.get("message") or "").strip():
                        # ответ сабагента основной сессии — в аргументе вызова, а не текстом
                        text = str(args["message"]).strip()
                        out.append({"who": "assistant", "at": at,
                                    "text": text[:MESSAGE_CHARS] + ("\n…" if len(text) > MESSAGE_CHARS else "")})
                        continue
                    sub = (calls or {}).get(str(part.get("id") or ""))
                    if name in ("Agent", "Task") and (sub or args.get("subagent_type")):
                        name = f"{name} {(sub or {}).get('type') or args.get('subagent_type')}"
                    m = {"who": "tool", "at": at, "text": tool_line(name, args)}
                    if sub:
                        m["agent"] = sub["agent"]
                    out.append(m)
    return out


def transcript_messages(session_id: str | None, limit: int = 400,
                        related: list[str | None] | None = None) -> tuple[list[dict], int]:
    """Переписка сессии Claude для чтения: сообщения человека и очереди, ответы модели, вызовы инструментов
    одной строкой. Размышления и вывод инструментов не показываются. related — id разговоров других сессий задачи:
    в их папках ищутся журналы сабагентов из скопированной истории. → (последние limit сообщений, всего)."""
    path = transcript_path(session_id)
    if not path:
        return [], 0
    try:
        out = _transcript_file(path, subagent_calls(subagent_files([session_id, *(related or [])])))
    except OSError:
        return [], 0
    return out[-limit:], len(out)


def subagent_messages(agent_id: str, session_ids: list[str | None], limit: int = 400) -> tuple[list[dict], int, bool]:
    """Переписка сабагента одной из сессий задачи. → (последние limit сообщений, всего, найден ли журнал)."""
    if not AGENT_ID_RE.match(agent_id or ""):
        return [], 0, False
    path = subagent_files(session_ids).get(agent_id)
    if not path:
        return [], 0, False
    try:
        out = _transcript_file(path)
    except OSError:
        return [], 0, False
    return out[-limit:], len(out), True


def opencode_db() -> Path:
    return Path(os.environ.get("XDG_DATA_HOME") or Path.home() / ".local" / "share") / "opencode" / "opencode.db"


def _oc_at(ms) -> str | None:
    try:
        return dt.datetime.fromtimestamp(int(ms) / 1000, dt.timezone.utc).isoformat(timespec="seconds")
    except (TypeError, ValueError, OverflowError, OSError):
        return None


def _oc_part(out: list[dict], who: str, at: str | None, p: dict) -> None:
    kind = p.get("type")
    if kind == "text" and str(p.get("text") or "").strip():
        text = str(p["text"]).strip()
        out.append({"who": who, "at": at, "text": text[:MESSAGE_CHARS] + ("\n…" if len(text) > MESSAGE_CHARS else "")})
    elif kind == "tool" and who == "assistant":
        state = p.get("state")
        args = state.get("input") if isinstance(state, dict) else None
        args = args if isinstance(args, dict) else {}
        out.append({"who": "tool", "at": at, "text": tool_line(str(p.get("tool") or p.get("name") or "?"), args)})


def opencode_messages(session_id: str | None, limit: int = 400) -> tuple[list[dict], int, bool]:
    """Переписка сессии ревьюера opencode для чтения — в том же виде, что transcript_messages. Читается из его
    базы (только чтение): opencode export видит не все сессии — сессии нового формата (session_v2) он не находит.
    → (последние limit сообщений, всего, найдена ли сессия)."""
    db = opencode_db()
    if not session_id or not db.is_file():
        return [], 0, False
    import sqlite3
    out: list[dict] = []
    try:
        con = sqlite3.connect(f"{db.as_uri()}?mode=ro", uri=True, timeout=5)
    except sqlite3.Error:
        return [], 0, False
    try:
        tables = {r[0] for r in con.execute("select name from sqlite_master where type='table'")}
        found = False
        if "session_message" in tables:  # новый формат: сообщение с частями в content
            rows = con.execute("select type, time_created, data from session_message where session_id=? order by seq",
                               (session_id,)).fetchall()
            found = bool(rows)
            for kind, created, data in rows:
                if kind not in ("user", "assistant"):
                    continue
                try:
                    d = json.loads(data)
                except ValueError:
                    continue
                at = _oc_at(created)
                parts = d.get("content") if kind == "assistant" else [{"type": "text", "text": d.get("text")}]
                for p in parts or []:
                    if isinstance(p, dict):
                        _oc_part(out, kind, at, p)
        if not found and {"message", "part"} <= tables:  # прежний формат: сообщения и части отдельно
            msgs = con.execute("select id, time_created, data from message where session_id=? order by time_created",
                               (session_id,)).fetchall()
            found = bool(msgs)
            for mid, created, data in msgs:
                try:
                    who = json.loads(data).get("role")
                except ValueError:
                    continue
                if who not in ("user", "assistant"):
                    continue
                for (pd,) in con.execute("select data from part where message_id=? order by time_created, id", (mid,)):
                    try:
                        p = json.loads(pd)
                    except ValueError:
                        continue
                    if isinstance(p, dict):
                        _oc_part(out, who, _oc_at(created), p)
    except sqlite3.Error:
        return [], 0, False
    finally:
        con.close()
    return out[-limit:], len(out), found


def reviewer_runs(store: "Store", tid: str) -> list[dict]:
    data = read_json(store.runs / tid / "reviewer.json", {}) or {}
    return [x for x in data.get("runs") or [] if isinstance(x, dict)]


def reviewer_usage(store: "Store", tid: str, step=None) -> dict | None:
    """Расход ревьюера opencode по задаче (.aiflow/<id>/reviewer.json) в том же виде, что расход сессии Claude.
    step — функция «время прогона → шаг доски»: с ней в ответе есть steps, циклы ревьюера по шагам (ревью
    плана — на шаге «План», ревью кода — на шаге «Ревью»)."""
    models: dict[str, dict] = {}
    steps: dict[str, dict] = {}
    for run in reviewer_runs(store, tid):
        key = step(run.get("at")) if step else None
        if key is not None and run.get("steps"):
            steps.setdefault(key, {"cycles": 0, "sub": 0})["cycles"] += int(run["steps"])
        m = models.setdefault(str(run.get("model") or "opencode"),
                              {**dict.fromkeys(TOKEN_KINDS, 0), "reported_cost": 0.0})
        for k in ("input", "output", "cache_read", "cache_write"):
            m[k] += int(run.get(k) or 0)
        m["reported_cost"] += float(run.get("cost") or 0)
        m["cycles"] = m.get("cycles", 0) + int(run.get("steps") or 0)  # шаг opencode — тот же цикл модели
    if not models:
        return None
    return {"role": "reviewer", "model": max(models, key=lambda k: models[k]["output"]), "models": models,
            "cycles": sum(m.get("cycles", 0) for m in models.values()), **({"steps": steps} if step else {})}


def task_usage(t: dict) -> dict[str, dict]:
    """Расход задачи по моделям; старые записи без разбивки относятся к основной модели сессии."""
    out: dict[str, dict] = {}
    for u in (t.get("usage") or {}).values():
        add_usage(out, u.get("models") or {u.get("model") or "?": u})
    return out


def coordinator_sessions(store: "Store") -> dict[str, dict]:
    """Чаты координатора проекта, которые запускал aiflow: id сессии Claude → запись с расходом."""
    data = read_json(store.runs / "coordinator.json", {}) or {}
    return data.get("sessions") if isinstance(data.get("sessions"), dict) else {}


def track_coordinator(store: "Store", session_id: str | None, sid: str | None = None) -> None:
    """Запомнить чат координатора: его расход считается вместе с расходом задач проекта."""
    if not session_id:
        return
    sessions = coordinator_sessions(store)
    if session_id not in sessions:
        sessions[session_id] = {"sid": sid, "started_at": iso()}
        write_json(store.runs / "coordinator.json", {"sessions": sessions})


def collect_coordinator_usage(store: "Store") -> None:
    """Обновить расход чатов координатора по их транскриптам. Чат, который молчит больше часа, не перечитывается."""
    sessions = coordinator_sessions(store)
    changed = False
    for session_id, e in sessions.items():
        age = transcript_age_minutes(session_id)
        if age is None or (e.get("usage") and age > 60):
            continue
        u = transcript_usage(session_id)
        if u and u != e.get("usage"):
            e["usage"], e["at"] = u, iso()
            changed = True
    if changed:
        write_json(store.runs / "coordinator.json", {"sessions": sessions})


def coordinator_state(store: "Store", prices: dict) -> dict:
    """Расход координатора для панели: общий по моделям и по чатам (день — когда чат последний раз работал)."""
    total: dict[str, dict] = {}
    chats = []
    for e in coordinator_sessions(store).values():
        models = (e.get("usage") or {}).get("models") or {}
        if not models:
            continue
        add_usage(total, models)
        usage, cost, _ = priced(models, prices)
        chats.append({"at": e.get("at") or e.get("started_at"), "usage": usage, "cost": round(cost, 4)})
    usage, cost, _ = priced(total, prices)
    return {"usage": usage, "cost": round(cost, 4), "raw": total, "chats": chats,
            "tokens": sum(u["input"] + u["output"] + u["cache_write"] for u in total.values())}


def done_note(t: dict) -> str | None:
    """Итог задачи, законченной без PR: строка отчёта, с которой она перешла в done."""
    return next((h.get("note") for h in reversed(t.get("history") or []) if h.get("to") == "done" and h.get("note")), None)


CYCLE_ROLES = LDict({"planner": ("планировщик", "planner"), "worker": ("исполнитель", "worker"),
                     "reviewer": ("ревьюер", "reviewer"), "subagents": ("сабагенты", "subagents")})


def task_cycles(t: dict) -> dict[str, int]:
    """Циклы модели задачи по ролям (ключи CYCLE_ROLES): сколько раз контекст уходил на сервер. Пусто — расход
    задачи записан версией, которая циклы не считала."""
    out: dict[str, int] = {}
    for u in (t.get("usage") or {}).values():
        role = u.get("role") if u.get("role") in CYCLE_ROLES else "worker"
        for key, n in ((role, u.get("cycles")), ("subagents", u.get("sub_cycles"))):
            if n:
                out[key] = out.get(key, 0) + int(n)
    return {k: out[k] for k in CYCLE_ROLES if k in out}


def task_steps(t: dict) -> list[dict]:
    """Шаги доски, на которых задача была: сколько минут она там провела (из них — ждала человека) и сколько
    циклов модели там прошло, по ролям. Так видно, где задача тратит время: число циклов задачи целиком этого
    не говорит. У задачи, чей расход записан прежней версией, есть только время."""
    out: dict[int, dict] = {}

    def at(i: int) -> dict:
        return out.setdefault(i, {"step": i, "minutes": 0.0, "human_minutes": 0.0, "cycles": {}})

    for start, end, i, human in step_spans(t):
        minutes = max(0.0, (end - start).total_seconds() / 60)
        at(i)["minutes"] += minutes
        if human:
            at(i)["human_minutes"] += minutes
    for u in (t.get("usage") or {}).values():
        role = u.get("role") if u.get("role") in CYCLE_ROLES else "worker"
        for key, n in (u.get("steps") or {}).items():
            cycles = at(int(key))["cycles"]
            for name, count in ((role, n.get("cycles")), ("subagents", n.get("sub"))):
                if count:
                    cycles[name] = cycles.get(name, 0) + int(count)
    for s in out.values():
        s["minutes"], s["human_minutes"] = round(s["minutes"], 1), round(s["human_minutes"], 1)
        s["cycles"] = {k: s["cycles"][k] for k in CYCLE_ROLES if k in s["cycles"]}
    return [out[i] for i in sorted(out)]


def task_tokens(t: dict) -> int:
    return sum(u["input"] + u["output"] + u["cache_write"] for u in task_usage(t).values())


def task_tokens_by_role(t: dict) -> dict[str, int]:
    """Токены задачи (вход + выход + запись в кэш) по ролям planner / worker / reviewer; сумма равна task_tokens.
    Роль вне этих трёх (например, session) считается исполнителем."""
    out = {"planner": 0, "worker": 0, "reviewer": 0}
    for u in (t.get("usage") or {}).values():
        role = u.get("role") if u.get("role") in out else "worker"
        out[role] += sum(m["input"] + m["output"] + m["cache_write"]
                         for m in add_usage({}, u.get("models") or {u.get("model") or "?": u}).values())
    return out
