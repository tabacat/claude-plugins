"""Хук aiflow (PostToolUse и PreToolUse; Bash и Grep): основная сессия задачи ищет символ по дереву кода сама.

Правило «где объявлен X и кто его использует — не вопрос для grep» в инструкциях есть, а соблюдается плохо: на
настоящей задаче исполнитель вызвал сабагента поиска три раза и сам 13 раз запустил `git grep` и `grep -r` по
каталогам с именем класса или функции. Хук напоминает правило в ту минуту, когда оно нарушено.

Режим задаёт настройка search_guard (её кладёт очередь в файл сессии):
- deny (по умолчанию) — до команды, PreToolUse: команда отклоняется с объяснением, чем искать (LSP, сабагент).
  С note исполнители продолжали искать grep'ом, а LSP не вызывали вовсе;
- note — после команды, PostToolUse: команда выполнилась, к её выводу добавлено напоминание, чем искать
  в следующий раз;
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

Второе дело хука — тесты. Если у проекта задана команда тестов (настройка test_command, например запуск в
контейнере), сессия задачи — и её сабагенты — не запускают раннер тестов напрямую (dotnet test, pytest, npm test …):
такая команда отклоняется до запуска с подсказкой, чем запускать. Тесты на машине разработчика открывали окна
браузеров и мешали человеку за компьютером. Если test_command сам запускает раннер здесь же (`dotnet test …`),
хук тесты не трогает: иначе он отклонял бы и команду проекта.
"""
from __future__ import annotations

import json
import os
import re
import shlex
import sys
from pathlib import Path

import write_fence

MARK = "explore failed"
HEREDOC = re.compile(r"<<-?\s*(['\"]?)(\w+)\1.*?^\s*\2\s*$", re.S | re.M)
OPERATORS = {";", "&&", "||", "&", "(", ")", "|", "|&"}
ASSIGNMENT = re.compile(r"^\w+=")
# расширение файла — короткое и строчными буквами. `src/Acme.Api` — каталог проекта .NET, а не файл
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


# раннер тестов — первое слово команды (после обёрток вроде timeout и npx) и, у части, следующее
WRAPPERS = {"command", "time", "env", "nice", "nohup", "npx", "pnpx", "bunx", "exec", "xvfb-run"}
RUNNERS = {"pytest", "py.test", "vitest", "jest", "mocha", "ava", "phpunit", "rspec", "nextest", "tox", "nox"}
RUNNER_VERBS = {
    "dotnet": {"test", "vstest"}, "go": {"test"}, "cargo": {"test", "nextest"}, "deno": {"test"}, "bun": {"test"},
    "npm": {"test", "t", "tst"}, "yarn": {"test"}, "pnpm": {"test", "t"}, "mvn": {"test", "verify"},
    "mvnw": {"test", "verify"}, "gradle": {"test", "check"}, "gradlew": {"test", "check"}, "mix": {"test"},
    "playwright": {"test"}, "ctest": set(), "swift": {"test"}, "flutter": {"test"}, "dart": {"test"},
}


def test_run(words: list[str]) -> bool:
    """Команда сама запускает раннер тестов на этой машине (а не, например, docker run … с тестами внутри)."""
    words = list(words)
    while words:
        head = re.split(r"[/\\]", words[0])[-1].lower()
        if ASSIGNMENT.match(words[0]) or head in WRAPPERS:
            words.pop(0)
        elif head == "timeout":  # timeout [-k 5s] [-s KILL] 20m <команда>
            words.pop(0)
            while words and words[0].startswith("-"):
                words = words[2:] if words[0] in ("-k", "-s", "--kill-after", "--signal") else words[1:]
            words = words[1:]
        elif head in ("uv", "poetry", "pipenv", "hatch", "pdm", "rye") and len(words) > 1 and words[1] == "run":
            words = words[2:]
        else:
            break
    if not words:
        return False
    name = re.split(r"[/\\]", words[0])[-1].lower()
    for ext in (".exe", ".cmd", ".bat", ".sh"):
        name = name[:-len(ext)] if name.endswith(ext) else name
    args = [a for a in words[1:] if not a.startswith("-")]
    if name in RUNNERS:
        return True
    if name in ("python", "python3", "py") and "-m" in words:
        i = words.index("-m")
        return i + 1 < len(words) and words[i + 1] in ("pytest", "unittest", "nose2", "tox")
    if name == "ctest":
        return True
    if name in ("npm", "yarn", "pnpm", "bun") and args[:1] == ["run"]:
        return len(args) > 1 and re.match(r"test", args[1]) is not None
    verbs = RUNNER_VERBS.get(name)
    return bool(verbs) and bool(args) and args[0] in verbs


def test_offending(tool: str, tool_input: dict) -> str | None:
    """Прямой запуск раннера тестов в этом вызове: его текст; None — такого нет."""
    if tool != "Bash":
        return None
    for words, _ in commands(str(tool_input.get("command") or "")):
        if test_run(words):
            return " ".join(words)[:160]
    return None


def runs_tests_here(command: str) -> bool:
    """test_command сам запускает раннер на этой машине (`dotnet test`, `cd t && pytest`): тогда хук прямой запуск
    не отклоняет. Иначе он отклонил бы и саму команду проекта, и тесты в сессии не запустились бы ничем."""
    return any(test_run(words) for words, _ in commands(command.replace("{args}", "")))


def test_reason(found: str, command: str) -> str:
    where = ("in place of {args}" if "{args}" in command else "at its end")
    return (f"aiflow: `{found}` runs the tests directly on this machine. Tests of this project run only with the "
            f"command from test_command in .aiflow/config.json: `{command}`. Put the test runner's arguments (a test "
            f"project, a filter) {where}; with nothing it runs all the tests.")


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
        "things. One symbol (where it is declared, its signature, who calls or implements it, every usage): the LSP "
        "tool — workspaceSymbol, goToDefinition, findReferences, documentSymbol (it is deferred: load it one time "
        f"with ToolSearch, `select:LSP`). Several symbols or a bigger question: {who} (Agent tool; several "
        "questions as several calls in one message), with the exact names and what you need to know. "
        "These still work here: Read for a file that you change; a search limited to named files "
        "(`git grep -n X -- path/File.cs`); a filter on the output of another command; a search for a literal "
        "string (a message, a route, a config key); a search in logs and in $CLAUDE_JOB_DIR/tmp. "
        f"If LSP and the subagent could not answer, repeat the command with the comment `# {MARK}: <why>` at its end."
    )


def main() -> int:
    try:
        data = json.load(sys.stdin)
    except (ValueError, OSError):
        return 0
    if not isinstance(data, dict) or data.get("tool_name") not in ("Bash", "Grep", *write_fence.WRITE_TOOLS):
        return 0
    sid = str(data.get("session_id") or "")
    if not re.fullmatch(r"[0-9A-Za-z-]{8,64}", sid):
        return 0
    home = Path(os.environ.get("AIFLOW_HOME") or Path.home() / ".aiflow")
    try:
        info = json.loads((home / "guard" / f"{sid}.json").read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return 0  # не сессия задачи aiflow
    event = str(data.get("hook_event_name") or "PreToolUse")
    tool_input = data.get("tool_input")
    if event == "PreToolUse" and data["tool_name"] != "Grep":  # запись — только в рабочей копии, и у сабагентов тоже
        cwd = str(data.get("cwd") or "")
        root = str(info.get("root") or cwd)
        try:
            outside = write_fence.offending(str(data["tool_name"]), tool_input if isinstance(tool_input, dict) else {},
                                            root, cwd or root) if root else None
        except Exception:  # ограда не должна ломать работу
            outside = None
        if outside:
            out = {"hookSpecificOutput": {"hookEventName": "PreToolUse", "permissionDecision": "deny",
                                          "permissionDecisionReason": write_fence.reason(outside, root)}}
            sys.stdout.buffer.write(json.dumps(out, ensure_ascii=False).encode("utf-8"))
            return 0
    if data["tool_name"] not in ("Bash", "Grep"):
        return 0
    tests = str(info.get("test_command") or "")
    if tests and event == "PreToolUse" and not runs_tests_here(tests):  # тесты — только командой проекта, и у сабагентов тоже
        found = test_offending(str(data["tool_name"]), tool_input if isinstance(tool_input, dict) else {})
        if found:
            out = {"hookSpecificOutput": {"hookEventName": "PreToolUse", "permissionDecision": "deny",
                                          "permissionDecisionReason": test_reason(found, tests)}}
            sys.stdout.buffer.write(json.dumps(out, ensure_ascii=False).encode("utf-8"))
            return 0
    if data.get("agent_id"):
        return 0  # сабагент ищет сам: запрет поиска — только для основной сессии
    mode = str(info.get("mode") or "deny")
    if (event, mode) not in (("PreToolUse", "deny"), ("PostToolUse", "note")):
        return 0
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
