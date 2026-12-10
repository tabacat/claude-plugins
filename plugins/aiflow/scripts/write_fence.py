"""Ограда записи для сессий задач aiflow (часть хука aiflow-guard, PreToolUse): сессия задачи и её сабагенты
пишут только в своей рабочей копии и во временных папках.

Сессии очереди работают без запросов разрешений, поэтому запись мимо рабочей копии ничто не останавливало.
Так было: исполнитель готовил описание PR, хотел временный файл в /tmp и вызвал Write с путём
`<worktree>\\..\\..\\..\\..\\..\\..\\..\\..\\tmp\\placeholder` — файл появился в C:\\tmp.

Проверяется:
- Write, Edit, MultiEdit, NotebookEdit — путь файла;
- Bash — пути, в которые пишет команда: цели перенаправлений (`>`, `>>`, `2>`), аргументы rm, mv, cp, mkdir,
  touch, tee, rmdir, ln, install, truncate, dd of=…, sed -i, chmod; `cd` в начале строки меняет базу для
  относительных путей.

Можно писать: в рабочую копию задачи (корень из реестра ~/.aiflow/guard, без него — папка сессии), во временные
папки (TEMP, TMP, TMPDIR, CLAUDE_JOB_DIR — это ~/.claude/jobs/<id>, /tmp Git Bash), в ~/.claude/jobs, ~/.claude/plans
и ~/.claude/projects (папки заданий, планы и память Claude Code), в /dev/null. Путь из переменной, которую не раскрыть ($VAR, $(…)), и всё, что не разобралось, —
пропускается: хук не должен ломать работу. Читать можно где угодно — ограда только про запись.
"""
from __future__ import annotations

import os
import re
import shlex
import tempfile
from pathlib import Path

WRITE_TOOLS = {"Write": "file_path", "Edit": "file_path", "MultiEdit": "file_path", "NotebookEdit": "notebook_path"}
# команды, все пути-аргументы которых — места записи
WRITERS = {"rm", "mv", "cp", "mkdir", "touch", "tee", "rmdir", "ln", "install", "truncate", "chmod", "unlink",
           "rsync", "shred"}
OPERATORS = {";", "&&", "||", "&", "|", "|&", "(", ")"}
REDIRECT = re.compile(r"^(?:\d*|&)>>?\|?$")  # отдельный оператор перенаправления: >, >>, 2>, &>, >|
REDIRECT_GLUED = re.compile(r"^(?:\d*|&)>>?\|?(.+)$")  # перенаправление вместе с целью: >file, 2>>log
HEREDOC = re.compile(r"<<-?\s*(['\"]?)(\w+)\1.*?^\s*\2\s*$", re.S | re.M)
TEMP_VARS = ("CLAUDE_JOB_DIR", "TMPDIR", "TEMP", "TMP")


def _norm(p: str) -> str:
    return os.path.normcase(os.path.normpath(os.path.abspath(p)))


def _msys(p: str) -> str:
    """/c/Users/… Git Bash → C:/Users/…; /tmp — временная папка (в Git Bash это %TEMP%). Только в Windows:
    в Linux и macOS /tmp — настоящий путь, и /tmp/x/repo вне рабочей копии не становится временной папкой."""
    if os.name != "nt":
        return p
    m = re.match(r"^/([a-zA-Z])(/.*)?$", p)
    if m:
        return f"{m.group(1).upper()}:{m.group(2) or '/'}"
    if p == "/tmp" or p.startswith("/tmp/"):
        return tempfile.gettempdir() + p[4:]
    return p


def allowed_roots(root: str) -> list[str]:
    out = [root]
    for var in TEMP_VARS:
        if os.environ.get(var):
            out.append(os.environ[var])
    out.append(tempfile.gettempdir())
    claude = Path(os.environ.get("CLAUDE_CONFIG_DIR") or Path.home() / ".claude")
    out += [str(claude / "jobs"), str(claude / "plans"), str(claude / "projects")]
    return [_norm(x) for x in out if x]


def _inside(path: str, roots: list[str]) -> bool:
    p = _norm(path)
    return any(p == r or p.startswith(r.rstrip("\\/") + os.sep) for r in roots)


def resolve(raw: str, base: str) -> str | None:
    """Путь аргумента → абсолютный; None — не разобрать (переменная, подстановка, шаблон)."""
    if not raw or raw == "-" or raw.startswith("/dev/"):
        return None
    for var in TEMP_VARS:  # $CLAUDE_JOB_DIR/…, ${TEMP}/… — временная папка
        if re.match(rf"^\$\{{?{var}\}}?(?:[/\\]|$)", raw):
            return None
    if "$" in raw or "`" in raw or "*" in raw or "?" in raw:
        return None
    if raw == "~" or raw.startswith("~/"):
        raw = str(Path.home()) + raw[1:]
    raw = _msys(raw)
    return raw if os.path.isabs(raw) else os.path.join(base, raw)


def _split(line: str) -> list[list[str]]:
    text = HEREDOC.sub("", line).replace("\n", " ; ")
    lex = shlex.shlex(text, posix=True, punctuation_chars=";&|()")
    lex.whitespace_split = True
    lex.commenters = ""
    try:
        tokens = list(lex)
    except ValueError:
        return []
    cmds, cur = [], []
    for tok in tokens:
        if tok in OPERATORS:
            if cur:
                cmds.append(cur)
            cur = []
        else:
            cur.append(tok)
    if cur:
        cmds.append(cur)
    return cmds


def bash_targets(command: str, cwd: str) -> list[str]:
    """Пути, в которые пишет строка оболочки (уже абсолютные)."""
    base = cwd
    out: list[str] = []

    def add(raw: str) -> None:
        p = resolve(raw, base)
        if p:
            out.append(p)

    for words in _split(command):
        # перенаправления — у любой команды
        rest: list[str] = []
        i = 0
        while i < len(words):
            w = words[i]
            if REDIRECT.match(w) and i + 1 < len(words):
                if not words[i + 1].startswith("&"):
                    add(words[i + 1])
                i += 2
                continue
            m = REDIRECT_GLUED.match(w)
            if m and not m.group(1).startswith("&"):
                add(m.group(1))
                i += 1
                continue
            rest.append(w)
            i += 1
        while rest and re.match(r"^\w+=", rest[0]):  # VAR=x команда
            rest.pop(0)
        while rest and rest[0] in ("sudo", "command", "env", "time", "nohup", "timeout") :
            rest.pop(0)
            while rest and (rest[0].startswith("-") or re.fullmatch(r"\d+[smh]?", rest[0])):
                rest.pop(0)
        if not rest:
            continue
        name = os.path.basename(rest[0])
        args = rest[1:]
        if name == "cd":
            target = next((a for a in args if not a.startswith("-")), "~")
            p = resolve(target, base)
            if p:
                base = p
            continue
        if name == "dd":
            for a in args:
                if a.startswith("of="):
                    add(a[3:])
            continue
        if name == "sed":
            if any(a == "-i" or a.startswith("-i") or a == "--in-place" for a in args):
                files = [a for a in args if not a.startswith("-")][1:]  # первый — сценарий
                for a in files:
                    add(a)
            continue
        if name in WRITERS:
            for a in args:
                if a.startswith("-"):
                    continue
                if name == "chmod" and re.fullmatch(r"[0-7]{3,4}|[ugoa]*[+\-=][rwxXst]*", a):
                    continue
                add(a)
    return out


def offending(tool: str, tool_input: dict, root: str, cwd: str) -> str | None:
    """→ путь вне разрешённых мест, куда пишет вызов; None — всё в порядке."""
    roots = allowed_roots(root)
    if tool in WRITE_TOOLS:
        raw = str(tool_input.get(WRITE_TOOLS[tool]) or "")
        p = resolve(raw, cwd)
        return p if p and not _inside(p, roots) else None
    if tool == "Bash":
        for p in bash_targets(str(tool_input.get("command") or ""), cwd):
            if not _inside(p, roots):
                return p
    return None


def reason(path: str, root: str) -> str:
    shown = os.path.normpath(path)
    return (f"aiflow: a task session writes only inside its working copy, and `{shown}` is outside it. Write inside "
            f"{root}. A temporary file (a PR body, a log, a scratch script) goes to $CLAUDE_JOB_DIR/tmp or the "
            "system temp folder; with Write or Edit give its full Windows path (`cygpath -w \"$CLAUDE_JOB_DIR/tmp\"`), "
            "not /tmp or a path climbing out with `..`.")
