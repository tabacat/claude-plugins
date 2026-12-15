"""Внешние программы: фоновые сессии Claude Code (`claude`) и GitHub (`gh`).
"""
from __future__ import annotations

import json
import os
import re
import threading
import time
import urllib.request
from pathlib import Path

from aiflow_core import AiflowError, L, gh_with_retry, label_spec, need, read_json, run

# gh pr edit --add-label с меткой, которой нет в репозитории: «'plan-approved' not found»
LABEL_MISSING_RE = re.compile(r"not found", re.I)


def settled_session(e: dict) -> dict:
    """Сессия закончила ход, но сама назвала своё состояние «working»: так она пишет, когда ждёт чего-то
    внешнего («план на ревью, жду»). Ход при этом окончен — status "idle", — и очередь ждала бы такую сессию
    вечно. Для очереди это законченный ход."""
    if e.get("state") == "working" and e.get("status") == "idle":
        return {**e, "state": "done", "said_working": True}
    return e


# ---------------------------------------------------------------- external tools

GITHUB_STATUS_URL = "https://www.githubstatus.com/api/v2/components.json"
OUTAGE_COMPONENTS = ("Actions", "Webhooks", "Pull Requests")  # их сбой — причина, по которой CI на PR не появляется
PLUGIN_BIN_RE = re.compile(r"[\\/]plugins[\\/]cache[\\/][^\\/]+[\\/]aiflow[\\/][^\\/]+[\\/]bin[\\/]?$", re.I)


def dedupe_path(path: str, sep: str = os.pathsep) -> str:
    """PATH без повторов и пустых элементов; порядок и написание первого вхождения сохраняются. Одинаковыми
    считаются пути, что различаются только регистром (Windows) или косой чертой в конце. Так было: launcher.py
    дописывал свой PATH к унаследованному при каждом перезапуске службы, PATH вырос до 14 тысяч символов,
    и cmd.exe перестал находить python — команды после мержа падали."""
    seen: set[str] = set()
    out: list[str] = []
    for x in (path or "").split(sep):
        if not x.strip():
            continue
        key = os.path.normcase(x.strip().rstrip("\\/")) or x
        if key not in seen:
            seen.add(key)
            out.append(x)
    return sep.join(out)


def claude_env() -> dict:
    """Окружение для вызовов `claude`: без каталогов bin плагина aiflow в PATH и без повторов в нём.

    Монитор живёт в окружении сессии, где в PATH уже стоит bin той версии плагина, что была
    при её запуске. Фоновый сервис Claude, поднятый из такого окружения, передаёт этот PATH
    всем новым сессиям, и после обновления плагина `aiflow` в них оказывается старым.
    Claude сам добавляет в PATH bin текущей версии."""
    env = dict(os.environ)
    key = next((k for k in env if k.upper() == "PATH"), "PATH")
    parts = env.get(key, "").split(os.pathsep)
    env[key] = dedupe_path(os.pathsep.join(x for x in parts if not PLUGIN_BIN_RE.search(x)))
    return env


# Настройки каждой сессии очереди. Форки выключены: форк наследует весь контекст родителя и всегда идёт на его
# модели (Opus), а изучает код заново. Так было: три форка исполнителя дали половину из 611 циклов Opus задачи.
# Через окружение не передать — фоновые сессии окружение запускающего процесса не наследуют.
SESSION_SETTINGS = json.dumps({"env": {"CLAUDE_CODE_FORK_SUBAGENT": "0"}}, separators=(",", ":"))


_AGENTS: dict[str, tuple[float, dict]] = {}  # папка проекта → (когда, последний ответ `claude agents` по ней)
_AGENTS_LOCK = threading.Lock()


def _agents_key(root) -> str:
    return os.path.normcase(os.path.abspath(str(root)))


def recent_agents(root) -> tuple[float, dict] | None:
    """Последний ответ `claude agents` по проекту в этом процессе: (когда, сессии). Панель службы берёт тот, что
    прочитал проход очереди. Так было: тост «план готов» уже пришёл, а панель ещё помнила планировщика
    работающим и не показывала задачу в «Ждут вас» до своего следующего опроса."""
    with _AGENTS_LOCK:
        return _AGENTS.get(_agents_key(root))


class Claude:
    def __init__(self, root: Path):
        self.root = root
        self.bin = need("claude")
        self.env = claude_env()

    def agents(self) -> dict[str, dict]:
        p = run([self.bin, "agents", "--json", "--all", "--cwd", str(self.root)], cwd=self.root, timeout=60, env=self.env)
        if p.returncode != 0:
            raise AiflowError("claude agents --json: " + (p.stderr or p.stdout).strip()[:300])
        text = p.stdout.strip()
        start = text.find("[")
        data = json.loads(text[start:]) if start != -1 else []
        out = {e["id"]: settled_session(e) for e in data if isinstance(e, dict) and e.get("id")}
        with _AGENTS_LOCK:
            _AGENTS[_agents_key(self.root)] = (time.time(), out)
        return out

    @staticmethod
    def _short_id(out: str) -> str | None:
        m = re.search(r"backgrounded\W+([0-9A-Za-z]{6,})", out)
        return m.group(1) if m else None

    def launch(self, agent: str, name: str, prompt: str | None, *, model=None, effort=None, mode=None,
               worktree: str | None = None, window: int = 0, system: str | None = None) -> tuple[str | None, str]:
        """window — окно контекста в токенах. Через окружение его не передать: фоновые сессии
        окружение запускающего процесса не наследуют. prompt=None — сессия стартует без хода модели и ждёт
        пользователя; system дописывается к системному промпту."""
        cmd = [self.bin, "--bg", "--agent", agent, "--name", name, "--settings", SESSION_SETTINGS]
        if window:
            cmd += ["--autocompact", str(window)]
        if worktree:
            # своя рабочая копия на задачу (.claude/worktrees/<id>): сессии не трогают основную папку и
            # друг друга; повторный запуск с тем же именем подхватывает существующий worktree
            cmd += ["--worktree", worktree]
        if mode:
            cmd += ["--permission-mode", mode]
        if model:
            cmd += ["--model", model]
        if effort:
            cmd += ["--effort", effort]
        if system:
            cmd += ["--append-system-prompt", system]
        if prompt is not None:
            cmd.append(prompt)
        p = run(cmd, cwd=self.root, timeout=180, env=self.env)
        out = (p.stdout or "") + (p.stderr or "")
        return (self._short_id(out) if p.returncode == 0 else None), out.strip()

    def resume(self, session_id: str, prompt: str, mode=None, cwd: str | None = None, model=None,
               effort=None, window: int = 0, name: str | None = None) -> tuple[str | None, str]:
        """cwd — папка сессии: --resume работает там, откуда вызван, а не там, где сессия жила.
        model и effort — те же, с которыми сессия работала: без них продолженная сессия берёт модель по
        умолчанию. Это и не та модель, и полная перезапись кэша диалога — кэш у каждой модели свой."""
        cmd = [self.bin, "--resume", session_id, "--bg", "--settings", SESSION_SETTINGS]
        if name:
            # без имени Claude Code называет продолженную сессию по теме разговора («reviewer: pr-309»),
            # и вкладку исполнителя задачи по названию уже не найти
            cmd += ["--name", name]
        if window:
            cmd += ["--autocompact", str(window)]
        if mode:
            cmd += ["--permission-mode", mode]
        if model:
            cmd += ["--model", model]
        if effort:
            cmd += ["--effort", effort]
        where = Path(cwd) if cwd and Path(cwd).is_dir() else self.root
        p = run(cmd + [prompt], cwd=where, timeout=180, env=self.env)
        out = (p.stdout or "") + (p.stderr or "")
        return (self._short_id(out) if p.returncode == 0 else None), out.strip()

    def logs(self, sid: str) -> str:
        p = run([self.bin, "logs", sid], cwd=self.root, timeout=30, env=self.env)
        return (p.stdout or "")[-6000:]

    def stop(self, sid: str) -> bool:
        return run([self.bin, "stop", sid], cwd=self.root, timeout=60, env=self.env).returncode == 0

    def attached(self, sid: str) -> bool:
        """Открыта ли сессия в терминале: живой процесс `claude attach <sid>`. claude agents этого не
        показывает. Остановка сессии закрывает такую вкладку."""
        return attach_running(sid)

    def rm(self, sid: str) -> bool:
        return run([self.bin, "rm", sid], cwd=self.root, timeout=60, env=self.env).returncode == 0


def latest_commit(repo: str) -> str:
    """Полный SHA головы репозитория на GitHub: git ls-remote, без входа в аккаунт. AiflowError — не вышло."""
    p = run([need("git"), "ls-remote", f"https://github.com/{repo}.git", "HEAD"], timeout=60,
            env={**os.environ, "GIT_TERMINAL_PROMPT": "0"})
    m = re.match(r"([0-9a-f]{40})\s+HEAD", (p.stdout or "").strip())
    if p.returncode != 0 or not m:
        raise AiflowError((p.stderr or p.stdout or "").strip()[:300] or f"git ls-remote: exit {p.returncode}")
    return m.group(1)


def update_plugin(marketplace: str, plugin: str = "aiflow") -> str:
    """Поставить свежую версию плагина: те же две команды, что в tools/release-local.py. → вывод `claude`;
    AiflowError с выводом команды, если одна из них упала."""
    exe = need("claude")
    out: list[str] = []
    for args in (["plugin", "marketplace", "update", marketplace], ["plugin", "update", f"{plugin}@{marketplace}"]):
        p = run([exe, *args], timeout=180, env=claude_env())
        out.append(((p.stdout or "") + (p.stderr or "")).strip())
        if p.returncode != 0:
            raise AiflowError("\n".join(x for x in out if x)[-1500:] or f"claude {' '.join(args)}: exit {p.returncode}")
    return "\n".join(x for x in out if x)[-1500:]


def attach_running(sid: str) -> bool:
    if not re.fullmatch(r"[A-Za-z0-9][\w\-]{0,100}", sid or ""):
        return False
    try:
        if os.name == "nt":
            p = run(["powershell", "-NoProfile", "-NonInteractive", "-Command",
                     "Get-CimInstance Win32_Process -Filter \"CommandLine like '%attach%'\" | "
                     "ForEach-Object { $_.CommandLine }"], timeout=30)
        else:
            p = run(["ps", "-axo", "args="], timeout=30)
    except AiflowError:
        return False
    pat = re.compile(r"(?<![\w-])attach\s+\"?" + re.escape(sid) + r"(?![\w-])")
    return any("claude" in line.lower() and pat.search(line) for line in (p.stdout or "").splitlines())


PR_FIELDS_QUERY = (
    "state isDraft headRefOid headRefName body additions deletions mergedAt "
    "labels(first: 50) { nodes { name } } "
    "comments(last: 100) { nodes { author { login } body createdAt } } "
    "commits(last: 1) { nodes { commit { statusCheckRollup { contexts(first: 100) { nodes { __typename "
    "... on CheckRun { name conclusion status startedAt completedAt detailsUrl title checkSuite { workflowRun "
    "{ databaseId event file { path } workflow { name } } } } "
    "... on StatusContext { context state targetUrl createdAt description } } } } } } }"
)


def check_from_graphql(x: dict) -> dict:
    """Узел проверки GraphQL: вложенный запуск сборки — в плоские поля (runId, event, workflowFile, workflowName)."""
    run = (((x.get("checkSuite") or {}).get("workflowRun")) or {})
    if not run:
        return x
    out = {k: v for k, v in x.items() if k != "checkSuite"}
    out.update({"runId": run.get("databaseId"), "event": run.get("event"),
                "workflowFile": ((run.get("file") or {}).get("path")),
                "workflowName": ((run.get("workflow") or {}).get("name"))})
    return out


def pr_from_graphql(node: dict) -> dict:
    """Узел pullRequest из GraphQL → те же поля, что отдаёт gh pr view --json."""
    commits = ((node.get("commits") or {}).get("nodes") or [{}])
    rollup = (((commits[-1] or {}).get("commit") or {}).get("statusCheckRollup") or {})
    return {
        "state": node.get("state"), "isDraft": bool(node.get("isDraft")),
        "headRefOid": node.get("headRefOid"), "headRefName": node.get("headRefName"), "body": node.get("body") or "",
        "additions": node.get("additions"), "deletions": node.get("deletions"), "mergedAt": node.get("mergedAt"),
        "labels": [x for x in ((node.get("labels") or {}).get("nodes") or []) if x],
        "comments": [x for x in ((node.get("comments") or {}).get("nodes") or []) if x],
        "statusCheckRollup": [check_from_graphql(x) for x in ((rollup.get("contexts") or {}).get("nodes") or []) if x],
    }


# Строки лога сборки, по которым видно, что упало. С учётом регистра: «Passed! - Failed: 0» — не ошибка.
FAILED_LOG_RE = re.compile(r"\[FAIL\]|\bFAIL\b|\bFAILED\b|Failed!|^\s*Failed \S|Error Message|[Ee]xception|[Aa]ssert|"
                           r"##\[error\]|✗|✕|\b[Ee]rror\b")
# имя упавшего теста: dotnet test («  Failed Ns.Class.Method [38 s]»), pytest («FAILED tests/x.py::test - …»),
# vitest и jest («FAIL  src/a.test.ts > группа > тест»). Итог unittest «FAILED (errors=1)» — не имя теста.
FAILED_TEST_RES = (re.compile(r"^\s*Failed\s+(\S+)\s+\[\d"), re.compile(r"^\s*FAILED\s+(?!\()(\S+)"),
                   re.compile(r"^\s*FAIL\s+(\S.*?)\s*$"))
# unittest: «ERROR: test_x (pkg.mod.Class.test_x)», до Python 3.11 — «FAIL: test_x (pkg.mod.Class)»
UNITTEST_FAILED_RE = re.compile(r"^(?:ERROR|FAIL): (\w+) \(([\w.]+)\)")
UNITTEST_END_RE = re.compile(r"^(?:={20,}|Ran \d+ tests? in |FAILED \(|OK\b)")
UNITTEST_BLOCK_ROWS = 40  # столько строк блока упавшего теста unittest идёт в выдержку: заголовок и трассировка
EXCEPTION_RE = re.compile(r"\b([A-Z]\w*(?:Exception|Error))\b\s*:")


def unittest_name(m: re.Match) -> str:
    """«Class.test_x» из заголовка блока unittest."""
    method, parts = m.group(1), m.group(2).split(".")
    if parts[-1] == method:
        parts = parts[:-1]
    return f"{parts[-1]}.{method}"


def failed_excerpt(rows: list[str], budget: int = 3000) -> str:
    """Выдержка из лога упавших заданий сборки, не длиннее budget. Сначала блоки упавших тестов unittest: заголовок
    «ERROR: тест» и трассировка до конца (тот же тест на другой ОС — один раз). Потом строки с ошибками и по три
    следующие за каждой: упавший тест бывает далеко от конца, после него идут итоги остальных. Нет ни тех, ни
    других — конец лога. Так было: в выдержку шли только строки со словами об ошибках, заголовок unittest
    («ERROR» прописными) к ним не относился, и чинящая задача получала «FAILED (errors=1)» без имени и причины."""
    blocks: dict[str, str] = {}
    used: set[int] = set()
    i = 0
    while i < len(rows):
        if not UNITTEST_FAILED_RE.search(rows[i]):
            i += 1
            continue
        end = i + 1
        while end < len(rows) and not UNITTEST_END_RE.search(rows[end]) and not UNITTEST_FAILED_RE.search(rows[end]):
            end += 1
        used.update(range(i, end))
        body = [r for r in rows[i:end] if r.strip() and not re.fullmatch(r"-{20,}", r)]
        if len(body) > UNITTEST_BLOCK_ROWS:  # причина — в конце трассировки: середину длинной пропускаем
            body = body[:3] + ["…"] + body[-(UNITTEST_BLOCK_ROWS - 4):]
        blocks.setdefault(rows[i], "\n".join(body))
        i = end
    keep: set[int] = set()
    for i, row in enumerate(rows):
        if i not in used and FAILED_LOG_RE.search(row):
            keep.update(j for j in range(i, min(i + 4, len(rows))) if j not in used)
    picked = list(blocks.values()) + [rows[i] for i in sorted(keep)]
    return "\n".join(picked)[:budget] if picked else "\n".join(rows)[-budget:]


def failed_tests(log: str) -> str:
    """Коротко, что упало в сборке: «тест CycleTests.Two_concurrent… (TimeoutException)», «3 теста: A, B и
    ещё 1». Пусто, если имён тестов в логе нет. Из полного имени dotnet остаются класс и метод."""
    names: list[str] = []
    for row in (log or "").splitlines():
        m = UNITTEST_FAILED_RE.search(row)
        if m:
            name = unittest_name(m)
            if name not in names:
                names.append(name)
            continue
        for rx in FAILED_TEST_RES:
            m = rx.search(row)
            if m:
                name = m.group(1)
                if "/" not in name and "::" not in name and " " not in name:
                    name = ".".join(name.split(".")[-2:])
                name = name[:100] + ("…" if len(name) > 100 else "")
                if name not in names:
                    names.append(name)
                break
    if not names:
        return ""
    exc = EXCEPTION_RE.search(log or "")
    if len(names) == 1:
        return L("тест ", "test ") + names[0] + (f" ({exc.group(1)})" if exc else "")
    n = len(names)
    word = "теста" if n % 10 in (2, 3, 4) and n % 100 not in (12, 13, 14) else "тестов"
    more = L(f" и ещё {n - 2}", f" and {n - 2} more") if n > 2 else ""
    return L(f"{n} {word}: ", f"{n} tests: ") + ", ".join(names[:2]) + more


class GH:
    def __init__(self, root: Path):
        self.root = root
        self.bin = need("gh")
        self._repo_url = None
        self._slug: str | None = None
        self._prs: dict[int, dict] = {}

    def call(self, *args: str, timeout: int = 60):
        return gh_with_retry(lambda: run([self.bin, *args], cwd=self.root, timeout=timeout), args)

    def json(self, *args: str):
        p = self.call(*args)
        if p.returncode != 0:
            raise AiflowError("gh " + " ".join(args[:3]) + ": " + (p.stderr or p.stdout).strip()[:300])
        return json.loads(p.stdout or "null")

    def pr(self, n: int, fields: str) -> dict:
        cached = self._prs.get(int(n))
        if cached is not None and all(f in cached for f in fields.split(",")):
            return cached
        return self.json("pr", "view", str(n), "--json", fields)

    def prefetch(self, numbers) -> None:
        """Состояние всех PR прохода одним запросом GraphQL вместо gh pr view на каждую задачу.
        Ответ приводится к виду gh pr view --json. Не вышло — pr() спросит каждый PR отдельно."""
        self._prs = {}
        nums = sorted({int(n) for n in numbers if n})
        if not nums:
            return
        if self._slug is None:
            self._slug = gh_repo(self.root)
        owner, _, name = self._slug.partition("/")
        if not name or "{" in self._slug:
            return
        for i in range(0, len(nums), 20):
            part = nums[i:i + 20]
            query = ("query($owner: String!, $name: String!) { repository(owner: $owner, name: $name) { "
                     + " ".join(f"p{n}: pullRequest(number: {n}) {{ {PR_FIELDS_QUERY} }}" for n in part) + " } }")
            p = self.call("api", "graphql", "-f", f"query={query}", "-F", f"owner={owner}", "-F", f"name={name}")
            try:
                repo = ((json.loads(p.stdout or "{}").get("data") or {}).get("repository") or {})
            except ValueError:
                repo = {}
            for n in part:
                node = repo.get(f"p{n}")
                if isinstance(node, dict):
                    self._prs[n] = pr_from_graphql(node)

    def lines_batch(self, numbers) -> dict[int, dict | None]:
        """Свой пакетный запрос для добора статистики строк по PR; кэш прохода (self._prs) не трогает.
        {номер: PR в виде gh pr view} — найден, {номер: None} — PR нет в репозитории. Номер, которого в ответе нет
        (сбой сети, лимит, авторизация, не JSON), не попадает в результат: его спросят в другой проход."""
        out: dict[int, dict | None] = {}
        nums = sorted({int(n) for n in numbers if n})
        if not nums:
            return out
        if self._slug is None:
            self._slug = gh_repo(self.root)
        owner, _, name = self._slug.partition("/")
        if not name or "{" in self._slug:
            return out
        query = ("query($owner: String!, $name: String!) { repository(owner: $owner, name: $name) { "
                 + " ".join(f"p{n}: pullRequest(number: {n}) {{ state additions deletions mergedAt }}" for n in nums) + " } }")
        try:
            p = self.call("api", "graphql", "-f", f"query={query}", "-F", f"owner={owner}", "-F", f"name={name}")
            repo = (json.loads(p.stdout or "{}").get("data") or {}).get("repository") if p.returncode == 0 else None
        except (ValueError, AiflowError, AttributeError):
            return out
        if not isinstance(repo, dict):
            return out
        for n in nums:
            node = repo.get(f"p{n}", False)
            if isinstance(node, dict):
                out[n] = pr_from_graphql(node)
            elif node is None:
                out[n] = None
        return out

    def seen(self, n: int) -> dict | None:
        """PR из ответа prefetch этого прохода; без вызова gh. None — прохода с этим PR не было."""
        return self._prs.get(int(n))

    def forget(self, n: int) -> None:
        self._prs.pop(int(n), None)

    def behind(self, base: str, head: str) -> int | None:
        """На сколько коммитов head отстаёт от base; None — узнать не удалось."""
        if self._slug is None:
            self._slug = gh_repo(self.root)
        p = self.call("api", f"repos/{self._slug}/compare/{base}...{head}", "--jq", ".behind_by")
        try:
            return int((p.stdout or "").strip()) if p.returncode == 0 else None
        except ValueError:
            return None

    def pr_files(self, n: int) -> set[str] | None:
        """Файлы, изменённые в PR; None — узнать не удалось."""
        p = self.call("pr", "diff", str(n), "--name-only")
        if p.returncode != 0:
            return None
        return {x.strip() for x in (p.stdout or "").splitlines() if x.strip()}

    def create_label(self, name: str):
        """Создать метку очереди (или обновить цвет и описание существующей). → CompletedProcess."""
        labels = (read_json(self.root / ".aiflow" / "config.json", {}) or {}).get("labels")
        color, desc = label_spec(name, labels if isinstance(labels, dict) else None)
        return self.call("label", "create", name, "--color", color, "--description", desc, "--force")

    def add_label(self, n: int, label: str) -> None:
        """Поставить метку на PR. Метки нет в репозитории — создать её и поставить снова: так было — aiflow init
        шёл от аккаунта gh без доступа к репозиторию, метки не создались, и одобрение плана молча не ставилось.
        Не вышло — AiflowError: одобрение, которого нет, не должно выглядеть сделанным."""
        p = self.call("pr", "edit", str(n), "--add-label", label)
        if p.returncode != 0 and LABEL_MISSING_RE.search((p.stderr or "") + (p.stdout or "")):
            made = self.create_label(label)
            if made.returncode == 0:
                p = self.call("pr", "edit", str(n), "--add-label", label)
        self.forget(n)
        if p.returncode != 0:
            raise AiflowError(L(f"метка {label} не поставлена на PR #{n}: ", f"label {label} is not set on PR #{n}: ")
                              + ((p.stderr or p.stdout or "").strip()[:300] or f"gh exit {p.returncode}"))

    def remove_label(self, n: int, label: str) -> None:
        self.call("pr", "edit", str(n), "--remove-label", label)
        self.forget(n)

    def repo_url(self) -> str:
        if self._repo_url is None:
            p = self.call("repo", "view", "--json", "url", "-q", ".url")
            self._repo_url = p.stdout.strip() if p.returncode == 0 else ""
        return self._repo_url

    def push_runs(self, branch: str) -> list[dict] | None:
        """Для каждого workflow, который запускается на push, — его самый свежий прогон, push или ручной
        перезапуск (workflow_dispatch). [] — таких workflow нет; None — gh не ответил или ответ не разобрать."""
        p = self.call("run", "list", "--branch", branch, "--limit", "40",
                      "--json", "conclusion,status,url,headSha,event,workflowName,createdAt,databaseId,attempt,displayTitle")
        if p.returncode != 0:
            return None
        try:
            runs = json.loads(p.stdout or "[]")
        except ValueError:
            return None
        on_push = {r.get("workflowName") for r in runs if r.get("event") == "push"}
        latest: dict[str, dict] = {}
        for r in runs:  # gh отдаёт от новых к старым
            wf = r.get("workflowName")
            if wf in on_push and r.get("event") in ("push", "workflow_dispatch") and wf not in latest:
                latest[wf] = r
        return list(latest.values())

    def last_push_run(self, branch: str, runs: list[dict] | None = None) -> dict | None:
        """Состояние CI ветки: красный, если красный хоть один workflow из push_runs. Ручной зелёный
        перезапуск снимает паузу integration_red. runs — уже прочитанный push_runs (один вызов gh на двоих)."""
        if runs is None:
            runs = self.push_runs(branch)
        if not runs:
            return None
        if any(r.get("status") != "completed" for r in runs):
            return {"status": "in_progress"}
        red = [r for r in runs if r.get("conclusion") in ("failure", "timed_out", "startup_failure")]
        return red[0] if red else max(runs, key=lambda r: r.get("createdAt") or "")

    def outage(self) -> list[str] | None:
        """Сбой GitHub, из-за которого CI не запускается: части GitHub со сбоем по githubstatus.com (Actions,
        Webhooks, Pull Requests). [] — всё работает; None — статус не прочитать или репозиторий не на github.com."""
        if os.environ.get("GH_HOST", "github.com").lower() not in ("github.com", "www.github.com"):
            return None
        try:
            with urllib.request.urlopen(GITHUB_STATUS_URL, timeout=10) as r:
                data = json.loads(r.read().decode("utf-8"))
        except (OSError, ValueError):
            return None
        return [str(c.get("name")) for c in data.get("components") or []
                if c.get("name") in OUTAGE_COMPONENTS and c.get("status") in ("partial_outage", "major_outage")]

    def runners(self) -> tuple[int, list[str]] | None:
        """Самохостящиеся раннеры репозитория: (сколько онлайн, имена офлайн). None — раннеров нет или их список
        не прочитать (нужны права администратора репозитория): тогда о них ничего не известно."""
        if self._slug is None:
            self._slug = gh_repo(self.root)
        p = self.call("api", f"repos/{self._slug}/actions/runners", "--jq", "[.runners[] | {name, status}]")
        if p.returncode != 0:
            return None
        try:
            items = json.loads(p.stdout or "[]")
        except ValueError:
            return None
        if not items:
            return None
        return (sum(1 for x in items if x.get("status") == "online"),
                [str(x.get("name")) for x in items if x.get("status") != "online"])

    def infra_failure(self, run_id) -> str | None:
        """Сборка упала не из-за кода: у каждого упавшего задания нет ни одного упавшего шага (раннер пропал,
        потерял связь, не запустился). → описание для человека или None. Так было: пропала сеть на сервере с
        раннерами, задание analysis упало без шагов и без лога, а очередь поставила задачу чинить код."""
        jobs = self._infra_failed_jobs(run_id)
        if jobs is None:
            return None
        names = ", ".join(str(j.get("name")) for j in jobs)
        runners = ", ".join(sorted({str(j["runner"]) for j in jobs if j.get("runner")}))
        return L(f"задания {names} упали без единого упавшего шага" + (f" на раннере {runners}" if runners else "")
                 + " — сбой раннера или сети, не кода",
                 f"the jobs {names} failed without a failed step" + (f" on the runner {runners}" if runners else "")
                 + ": a runner or network failure, not the code")

    def infra_jobs(self, run_id) -> list[str] | None:
        """Имена заданий, упавших без единого упавшего шага. None — по тому же правилу, что у infra_failure:
        сборка упала не только так, или gh не ответил."""
        jobs = self._infra_failed_jobs(run_id)
        return None if jobs is None else [str(j.get("name")) for j in jobs]

    def _infra_failed_jobs(self, run_id) -> list[dict] | None:
        """Упавшие задания сборки, если ни у одного нет упавшего шага; иначе (или gh не ответил) None."""
        if self._slug is None:
            self._slug = gh_repo(self.root)
        p = self.call("api", f"repos/{self._slug}/actions/runs/{run_id}/jobs", "--jq",
                      '[.jobs[] | select(.conclusion == "failure" or .conclusion == "cancelled") | '
                      '{name, runner: .runner_name, failed: [.steps[]? | select(.conclusion == "failure") | .name]}]')
        if p.returncode != 0:
            return None
        try:
            jobs = json.loads(p.stdout or "[]")
        except ValueError:
            return None
        if not jobs or any(j.get("failed") for j in jobs):
            return None
        return jobs

    def rerun_failed(self, run_id) -> bool:
        """Перезапустить упавшие задания сборки. Нестабильный тест второй раз обычно проходит."""
        return self.call("run", "rerun", str(run_id), "--failed").returncode == 0

    def failed_log(self, run_id, budget: int = 3000) -> str:
        """Конец лога упавших заданий сборки, без отметок времени: с ним начинает работу чинящая задача."""
        p = self.call("run", "view", str(run_id), "--log-failed", timeout=120)
        if p.returncode != 0:
            return ""
        # строка лога: «задание<TAB>шаг<TAB>время сообщение». Задание и шаг повторяются в каждой строке и съедают
        # место, поэтому остаётся только сообщение.
        rows = [re.sub(r"^[^\t]*\t[^\t]*\t(\d{4}-\d\d-\d\dT[\d:.]+Z ?)?", "", x).rstrip() for x in (p.stdout or "").splitlines()]
        return failed_excerpt(rows, budget)


def gh_repo(cwd, env=None) -> str:
    """owner/name репозитория по версии GitHub. После переименования или переноса remote ещё
    указывает на старый адрес: gh подставляет его в {owner}/{repo}, а запросы с методом
    (POST/PATCH) редирект 307 не проходят. gh repo view редирект проходит и даёт новый адрес."""
    p = gh_with_retry(lambda: run([need("gh"), "repo", "view", "--json", "nameWithOwner", "-q", ".nameWithOwner"],
                                  cwd=cwd, env=env, timeout=60), ["repo", "view"])
    name = (p.stdout or "").strip()
    return name if p.returncode == 0 and re.fullmatch(r"[\w.-]+/[\w.-]+", name) else "{owner}/{repo}"
