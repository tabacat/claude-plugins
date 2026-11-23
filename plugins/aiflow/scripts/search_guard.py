"""Хук aiflow (PreToolUse; Bash и Grep): основная сессия задачи не ищет символ по дереву кода сама.

Правило «где объявлен X и кто его использует — вопрос сабагенту поиска» в инструкциях есть, а соблюдается плохо:
на настоящей задаче исполнитель вызвал сабагента три раза и сам полтора десятка раз запустил `git grep` по
каталогам с именем класса или функции. Инструкцию модель взвешивает, отказ команды — нет: хук отклоняет такой
поиск и говорит, куда послать вопрос.

Отклоняется только поиск СИМВОЛА по ДЕРЕВУ и только в основной сессии задачи aiflow:
- сабагент (в данных хука есть agent_id) ищет чем хочет — ради него всё и затеяно;
- сессия, которой нет в ~/.aiflow/guard/ (её туда кладёт очередь), — не сессия задачи: хук молчит;
- строка, а не символ (сообщение, маршрут, ключ настройки, фраза): её по правилам проекта ищут `git grep`.
  Прежний хук aiflow (убран в 0.2.51) останавливал любой текстовый поиск и спорил с CLAUDE.md проекта, который
  такой поиск разрешает, — за это его убрали. Этот строк не касается;
- чтение файла (`sed -n`, `cat`), поиск по названным файлам (`git grep … -- путь/файл.cs`), фильтр вывода другой
  команды (`… | grep`), поиск в логах и во временной папке — не поиск по дереву;
- команда с пометкой `# explore failed: <почему>` проходит: сабагент не ответил, а искать надо.
Любая неясность (строку не разобрать, данных нет) — команда проходит: хук не должен ломать работу.
"""
from __future__ import annotations

import json
import os
import re
import shlex
import sys
from pathlib import Path

MARK = "explore failed"
HEREDOC = re.compile(r"<<-?\s*(['\"]?)(\w+)\1.*?^\s*\2\s*$", re.S | re.M)
OPERATORS = {";", "&&", "||", "&", "(", ")", "|", "|&"}
ASSIGNMENT = re.compile(r"^\w+=")
FILE_NAME = re.compile(r"[^/\\]\.[A-Za-z0-9]{1,8}$")
# где искать можно: логи и временные папки — не код проекта
SCRATCH = re.compile(r"JOB_DIR|TEMP|TMP|/tmp\b|\\tmp\b|\.log$|\.aiflow\b", re.I)
# параметры grep и rg, после которых идёт значение, а не шаблон или путь
VALUE_OPTIONS = {"-e", "-f", "-A", "-B", "-C", "-m", "-g", "-t", "-T", "--max-depth", "--max-count", "--glob",
                 "--type", "--include", "--exclude", "--exclude-dir", "--color", "--threads"}
# слова объявления перед именем: `class Foo`, `export function bar`
DECLARATION = re.compile(r"class|interface|record|struct|enum|function|def|const|type|namespace|public|private|"
                         r"protected|internal|static|export|async|abstract|sealed|new")
IDENTIFIER = re.compile(r"[A-Za-z_][A-Za-z0-9_]*(?:\.[A-Za-z_][A-Za-z0-9_]*)*")


def symbol_like(pattern: str) -> bool:
    """Шаблон поиска — имя из кода (класс, метод, функция, свойство), а не строка или фраза. Имя узнаётся по
    виду: одно слово-идентификатор в CamelCase или с подчёркиванием, либо после слова объявления (`class X`)."""
    for alt in re.split(r"\\\||\|", pattern):
        alt = re.sub(r"\\[bBwWsSdD.()<>{}]|[\^$]|\\", " ", alt)  # якоря и экранирование регулярного выражения
        words = alt.split()
        declared = False
        while words and DECLARATION.fullmatch(words[0]):
            declared = True
            words.pop(0)
        if len(words) != 1:
            continue  # фраза или пусто: это текст
        word = re.sub(r"[(<{:;,=].*$", "", words[0]).strip(".")
        if not IDENTIFIER.fullmatch(word) or len(word) < 3:
            continue
        if declared or "_" in word or re.search(r"[a-z0-9][A-Z]", word) or (word[0].isupper() and not word.isupper()):
            return True
    return False


def commands(line: str) -> list[tuple[list[str], bool]]:
    """Команды строки оболочки: (слова, получает ли команда вход по конвейеру). Не разобралась — пусто."""
    text = HEREDOC.sub("", line).replace("\n", " ; ")
    try:
        lex = shlex.shlex(text, posix=True, punctuation_chars=True)
        lex.whitespace_split = True
        lex.commenters = ""
        tokens = list(lex)
    except ValueError:
        return []
    out: list[tuple[list[str], bool]] = []
    words: list[str] = []
    piped = False
    skip = False
    for tok in tokens:
        if skip:  # цель перенаправления (`2>/dev/null`, `> file`) — не слово команды
            skip = False
        elif re.fullmatch(r"[<>]+&?", tok):
            skip = True
            if words and words[-1].isdigit():
                words.pop()  # номер потока перед `>`
        elif tok in OPERATORS:
            if words:
                out.append((words, piped))
            words, piped = [], tok in ("|", "|&")
        else:
            words.append(tok)
    if words:
        out.append((words, piped))
    return out


def is_file(path: str) -> bool:
    """Путь называет один файл, а не каталог или набор файлов."""
    return not re.search(r"[*?\[]", path) and not path.endswith(("/", "\\")) and bool(FILE_NAME.search(path))


def split_args(args: list[str]) -> tuple[list[str], list[str]]:
    """Аргументы grep-подобной команды → (шаблоны, пути)."""
    paths_after = None
    if "--" in args:
        i = args.index("--")
        args, paths_after = args[:i], [a for a in args[i + 1:] if a != "--"]
    patterns, free, take = [], [], None
    for a in args:
        if take:
            if take in ("-e", "-f"):
                patterns.append(a)
            take = None
        elif a in VALUE_OPTIONS:
            take = a
        elif a.startswith("-") and a != "-":
            continue
        else:
            free.append(a)
    if not patterns and free:
        patterns, free = [free[0]], free[1:]
    return patterns, (paths_after if paths_after is not None else free)


def over_tree(paths: list[str], default_tree: bool) -> bool:
    """Команда ищет по каталогу или всему дереву, а не по названным файлам и не в логах."""
    if not paths:
        return default_tree
    return not any(SCRATCH.search(p) for p in paths) and not all(is_file(p) for p in paths)


def tree_search(words: list[str]) -> bool:
    """Команда ищет символ по каталогу или всему дереву кода."""
    words = list(words)
    while words and (ASSIGNMENT.match(words[0]) or words[0] in ("command", "time", "env", "nice")):
        words.pop(0)
    if not words:
        return False
    name = re.split(r"[/\\]", words[0])[-1].lower()
    name = name[:-4] if name.endswith(".exe") else name
    args = words[1:]
    if name == "git":
        while args and args[0].startswith("-"):
            args = args[2:] if args[0] in ("-C", "-c") else args[1:]
        if not args or args[0] != "grep":
            return False
        patterns, paths = split_args(args[1:])
        tree = over_tree(paths, True)  # git grep без путей — весь репозиторий
    elif name in ("grep", "egrep", "fgrep"):
        recursive = any(a in ("--recursive", "--dereference-recursive") or re.fullmatch(r"-[A-Za-z]*[rR][A-Za-z]*", a)
                        for a in args)
        patterns, paths = split_args(args)
        tree = recursive and over_tree(paths, True)
    elif name in ("rg", "ag", "ack"):
        patterns, paths = split_args(args)
        tree = over_tree(paths, True)
    else:
        return False
    return tree and any(symbol_like(p) for p in patterns)


def offending(tool: str, tool_input: dict) -> str | None:
    """Поиск символа по дереву кода в этом вызове инструмента: его текст; None — такого нет."""
    if tool == "Grep":
        pattern, path = str(tool_input.get("pattern") or ""), str(tool_input.get("path") or "")
        if symbol_like(pattern) and over_tree([path] if path else [], True):
            return f"Grep {pattern}" + (f" in {path}" if path else "")
        return None
    line = str(tool_input.get("command") or "")
    if tool != "Bash" or MARK in line:
        return None
    for words, piped in commands(line):
        if not piped and tree_search(words):
            return " ".join(words)[:160]
    return None


def reason(found: str, explorer: str) -> str:
    who = ("the subagent that the project CLAUDE.md names for code search" if explorer == "project"
           else "the aiflow:explorer subagent")
    return (
        f"aiflow: `{found}` searches the code base for a symbol. The main session of a task does not do that: the "
        "output stays in your context and is paid for in each later request, and a text match mixes up same-named "
        f"things. Send the question to {who} (Agent tool; several questions as several calls in one message): the "
        "exact name and what you need to know about it (where it is declared, who calls or implements it, every "
        "usage). "
        "These still work here: Read for a file that you change; a search limited to named files "
        "(`git grep -n X -- path/File.cs`); a filter on the output of another command; a search for a literal "
        "string (a message, a route, a config key); a search in logs and in $CLAUDE_JOB_DIR/tmp. "
        f"If the subagent could not answer, repeat the command with the comment `# {MARK}: <why>` at its end."
    )


def main() -> int:
    try:
        data = json.load(sys.stdin)
    except (ValueError, OSError):
        return 0
    if not isinstance(data, dict) or data.get("tool_name") not in ("Bash", "Grep") or data.get("agent_id"):
        return 0  # сабагент ищет сам: запрет — только для основной сессии
    sid = str(data.get("session_id") or "")
    if not re.fullmatch(r"[0-9A-Za-z-]{8,64}", sid):
        return 0
    home = Path(os.environ.get("AIFLOW_HOME") or Path.home() / ".aiflow")
    try:
        info = json.loads((home / "guard" / f"{sid}.json").read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return 0  # не сессия задачи aiflow
    tool_input = data.get("tool_input")
    found = offending(str(data["tool_name"]), tool_input if isinstance(tool_input, dict) else {})
    if not found:
        return 0
    out = {"hookSpecificOutput": {"hookEventName": "PreToolUse", "permissionDecision": "deny",
                                  "permissionDecisionReason": reason(found, str(info.get("explorer") or "aiflow"))}}
    sys.stdout.buffer.write(json.dumps(out, ensure_ascii=False).encode("utf-8"))
    return 0


if __name__ == "__main__":
    sys.exit(main())
