"""Хук aiflow (UserPromptSubmit): запомнить сообщения пользователя, из которых координатор ставит задачу.

Координатор пересказывает сообщение в поле text задачи и может выбросить из него главное. Поэтому хук
кладёт сами сообщения пользователя в <проект>/.aiflow/user_prompts/<session_id>.json, а `aiflow enqueue`
прикладывает их к задаче (поле user_message): планировщик видит слова пользователя целиком.

Пишет только в двух случаях: сессия — чат координатора этого проекта, или сообщение — /aiflow:intake.
Остальные сообщения остальных сессий никуда не записываются.
"""
from __future__ import annotations

import json
import re
import sys
import time
from pathlib import Path

KEEP = 20  # сообщений одной сессии с прошлой поставленной задачи, не больше
INTAKE_RE = re.compile(r"\A\s*/(?:aiflow:)?intake\b\s*", re.I)
# Claude Code дописывает к сообщению служебные блоки (событие монитора, напоминание): это не слова пользователя
SERVICE_RE = re.compile(r"<(task-notification|system-reminder)>.*?</\1>\s*", re.S)


def state_dir(cwd: Path) -> Path | None:
    for name in (".aiflow", "runs"):
        d = cwd / name
        if (d / "config.json").is_file():
            return d
    return None


def coordinator(d: Path, sid: str) -> bool:
    """Сессия — чат координатора проекта (кнопка «Дать задачу») или сессия с монитором (/aiflow:resume)."""
    for name in ("orchestrator_chat.json", "orchestrator.json"):
        try:
            if json.loads((d / name).read_text(encoding="utf-8")).get("session_id") == sid:
                return True
        except (OSError, ValueError, AttributeError):
            pass
    return False


def main() -> int:
    try:
        data = json.load(sys.stdin)
    except (ValueError, OSError):
        return 0
    sid = str(data.get("session_id") or "")
    prompt = str(data.get("prompt") or "")
    if not sid or "/" in sid or "\\" in sid or not prompt.strip():
        return 0
    d = state_dir(Path(str(data.get("cwd") or ".")))
    if not d:
        return 0
    intake = INTAKE_RE.match(prompt)
    if not intake and not coordinator(d, sid):
        return 0
    text = SERVICE_RE.sub("", prompt[intake.end():] if intake else prompt)
    if not text.strip():
        return 0
    path = d / "user_prompts" / f"{sid}.json"
    try:
        items = json.loads(path.read_text(encoding="utf-8")).get("items") or []
    except (OSError, ValueError, AttributeError):
        items = []
    items = (items + [{"at": time.strftime("%Y-%m-%dT%H:%M:%S+00:00", time.gmtime()), "text": text.strip()}])[-KEEP:]
    try:
        path.parent.mkdir(parents=True, exist_ok=True)
        tmp = path.with_suffix(".tmp")
        tmp.write_text(json.dumps({"items": items}, ensure_ascii=False), encoding="utf-8")
        tmp.replace(path)
    except OSError:
        pass
    return 0


if __name__ == "__main__":
    sys.exit(main())
