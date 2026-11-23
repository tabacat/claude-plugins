"""Хук aiflow (PostToolUse и PreToolUse; Bash и Grep): основная сессия задачи ищет символ по дереву кода сама.

Правило «где объявлен X и кто его использует — не вопрос для grep» в инструкциях есть, а соблюдается плохо: на
настоящей задаче исполнитель вызвал сабагента поиска три раза и сам 13 раз запустил `git grep` и `grep -r` по
каталогам с именем класса или функции. Хук напоминает правило в ту минуту, когда оно нарушено.

Режим задаёт настройка search_guard (её кладёт очередь в файл сессии):
- note (по умолчанию) — после команды, PostToolUse: команда выполнилась, к её выводу добавлено напоминание,
  чем искать в следующий раз. Ничего не отклоняется: отказ стоил бы цикла модели на вызов, который уже написан;
- deny — до команды, PreToolUse: команда отклоняется с тем же объяснением;
- off — хук молчит.

Замечается только поиск СИМВОЛА по ДЕРЕВУ и только в основной сессии задачи aiflow:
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
# расширение файла — короткое и строчными буквами. `src/Shizuka.Api` — каталог проекта .NET, а не файл
FILE_NAME = re.compile(r"[^/\\]\.[a-z0-9]{1,5}$")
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


def is_file(path: str, cwd: str | None = None) -> bool:
    """Путь называет один файл, а не каталог или набор файлов. Если путь есть на диске (от папки сессии), ответ
    даёт диск; иначе — вид имени: команда могла перед поиском сменить папку."""
    if re.search(r"[*?\[]", path) or path.endswith(("/", "\\")):
        return False
    if cwd:
        try:
            real = Path(cwd) / path
            if real.is_dir():
                return False
            if real.is_file():
                return True
        except OSError:
            pass
    return bool(FILE_NAME.search(path))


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


def over_tree(paths: list[str], default_tree: bool, cwd: str | None = None) -> bool:
    """Команда ищет по каталогу или всему дереву, а не по названным файлам и не в логах."""
    if not paths:
        return default_tree
    return not any(SCRATCH.search(p) for p in paths) and not all(is_file(p, cwd) for p in paths)


def tree_search(words: list[str], cwd: str | None = None) -> bool:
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
        tree = over_tree(paths, True, cwd)  # git grep без путей — весь репозиторий
    elif name in ("grep", "egrep", "fgrep"):
        recursive = any(a in ("--recursive", "--dereference-recursive") or re.fullmatch(r"-[A-Za-z]*[rR][A-Za-z]*", a)
                        for a in args)
        patterns, paths = split_args(args)
        tree = recursive and over_tree(paths, True, cwd)
    elif name in ("rg", "ag", "ack"):
        patterns, paths = split_args(args)
        tree = over_tree(paths, True, cwd)
    else:
        return False
    return tree and any(symbol_like(p) for p in patterns)


def offending(tool: str, tool_input: dict, cwd: str | None = None) -> str | None:
    """Поиск символа по дереву кода в этом вызове инструмента: его текст; None — такого нет."""
    if tool == "Grep":
        pattern, path = str(tool_input.get("pattern") or ""), str(tool_input.get("path") or "")
        if symbol_like(pattern) and over_tree([path] if path else [], True, cwd):
            return f"Grep {pattern}" + (f" in {path}" if path else "")
        return None
    line = str(tool_input.get("command") or "")
    if tool != "Bash" or MARK in line:
        return None
    for words, piped in commands(line):
        if not piped and tree_search(words, cwd):
            return " ".join(words)[:160]
    return None


def subagent(explorer: str) -> str:
    return ("the subagent that the project CLAUDE.md names for code search" if explorer == "project"
            else "the aiflow:explorer subagent")


def note(found: str, explorer: str, times: int) -> str:
    """Напоминание после выполненной команды. Первое — полное, следующие — одной строкой."""
    who = subagent(explorer)
    if times > 1:
        return (f"[aiflow] Text search for a symbol over the code base again ({times} times in this session): "
                f"one symbol — the LSP tool; more — {who}, parallel calls in one message.")
    return (
        f"[aiflow] `{found}` looked for a symbol with a text search over the code base. It ran, and its output is "
        "now in your context for each later request. Next time: "
        "one symbol (where it is declared, its signature, who uses it) — the LSP tool yourself, when the project has "
        "a language server (it is deferred: load it one time with ToolSearch, `select:LSP`; then workspaceSymbol, "
        "goToDefinition, findReferences, documentSymbol): one call, a few exact lines. "
        f"Several symbols or a bigger question — {who}, as parallel calls in one message, and continue the work "
        "while they run. A search for a literal string and a search limited to named files are right as they are."
    )


def reason(found: str, explorer: str) -> str:
    who = subagent(explorer)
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
    event = str(data.get("hook_event_name") or "PreToolUse")
    mode = str(info.get("mode") or "note")
    if (event, mode) not in (("PreToolUse", "deny"), ("PostToolUse", "note")):
        return 0
    tool_input = data.get("tool_input")
    found = offending(str(data["tool_name"]), tool_input if isinstance(tool_input, dict) else {},
                      str(data.get("cwd") or "") or None)
    if not found:
        return 0
    explorer = str(info.get("explorer") or "aiflow")
    if mode == "deny":
        out = {"hookSpecificOutput": {"hookEventName": "PreToolUse", "permissionDecision": "deny",
                                      "permissionDecisionReason": reason(found, explorer)}}
    else:
        out = {"hookSpecificOutput": {"hookEventName": "PostToolUse",
                                      "additionalContext": note(found, explorer, count(home / "guard" / f"{sid}.count"))}}
    sys.stdout.buffer.write(json.dumps(out, ensure_ascii=False).encode("utf-8"))
    return 0


def count(path: Path) -> int:
    """Какой это по счёту такой поиск в сессии: первое напоминание полное, дальше — короткие."""
    try:
        n = int(path.read_text(encoding="utf-8").strip() or 0) + 1
    except (OSError, ValueError):
        n = 1
    try:
        path.write_text(str(n), encoding="utf-8")
    except OSError:
        pass
    return n


if __name__ == "__main__":
    sys.exit(main())
