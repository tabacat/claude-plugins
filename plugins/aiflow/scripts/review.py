#!/usr/bin/env python3
"""
Один раунд AI-ревью pull request'а (вызывается как `aiflow review --pr N`).

Порядок: PR открыт → пауза очереди → лимит раундов → комментарии человека → CI → защищённые пути →
размер изменения (задачи без плана) → ревьюер DeepSeek через opencode → inline-ревью → мерж.
Дифф, который ревьюер уже одобрил, после rebase повторно не ревьюится (сверка по git patch-id).
Перед мержем: очередь не на паузе, ветка PR не отстаёт от базовой, мержится ровно проверенный коммит.
Ревью публикуется от вашего аккаунта gh (review_identity: self, событие COMMENT — GitHub не даёт
одобрить свой PR) или от бота с отдельным токеном (review_identity: bot, APPROVE/REQUEST_CHANGES).
Печатает JSON для worker'а. Итоговые статусы записываются в .aiflow/<task>/report.json сами.
Неизвестное и непроверенное считается блокирующим (fail-closed).
"""
from __future__ import annotations

import argparse
import datetime as dt
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import threading
import time
from pathlib import Path
from queue import Empty, Queue

sys.path.insert(0, str(Path(__file__).resolve().parent))
import aiflow  # noqa: E402
from aiflow import L  # noqa: E402

REVIEW_MARKER = "<!-- ai-review -->"
REPLY_MARKER = "<!-- ai-review-reply -->"
HUMAN_MARKER = "<!-- human -->"
ANSI_RE = re.compile(r"\x1b\[[0-9;?]*[A-Za-z]")
PARSE_ATTEMPTS = 3
TERMINAL = {"approved", "limit_reached", "already_closed", "error"}
# статусы, о которых узнаёт очередь (.aiflow/<task>/report.json): итоговые и те, где решает не worker
REPORTED = TERMINAL | {"paused", "no_ci", "ci_rerun"}
HUMAN_INPUT_REPEATS = 3  # столько раз подряд возвращаем один и тот же комментарий человека

CTX: dict = {"root": None, "task": None, "pr": None, "round": None}


def set_phase(phase: str | None, **detail) -> None:
    """Чем сейчас занят раунд — для панели: ожидание CI, ревьюер, мерж. None — раунд закончен.
    since — когда фаза началась: подробности (что читает ревьюер) обновляются, отсчёт времени — нет."""
    root, task = CTX["root"], CTX["task"]
    if not (root and task) or CTX.get("phase") == (phase, detail):
        return
    if (CTX.get("phase") or (None,))[0] != phase:
        CTX["phase_since"] = aiflow.iso()
    CTX["phase"] = (phase, detail)
    path = aiflow.state_dir(root) / task["id"] / "phase.json"
    try:
        if phase is None:
            path.unlink(missing_ok=True)
        else:
            aiflow.write_json(path, {"pid": os.getpid(), "at": aiflow.iso(), "since": CTX["phase_since"],
                                     "phase": phase, "pr": CTX["pr"], **detail})
    except OSError:
        pass  # подсказка для панели не должна ломать ревью


def finish(status: str, code: int = 0, **data) -> None:
    out = {"status": status, **data}
    root, task = CTX["root"], CTX["task"]
    set_phase(None)
    if root and task:
        try:
            aiflow.write_json(aiflow.state_dir(root) / task["id"] / "review.json",
                              {"at": aiflow.iso(), "pr": CTX["pr"], "round": CTX["round"], **out})
            if status in REPORTED:
                aiflow.write_report(root, task["id"], "worker", status, CTX["pr"],
                                    data.get("message") or data.get("summary") or status)
        except Exception as e:  # отчёт не должен ломать вывод для worker'а
            out["report_error"] = str(e)
    sys.stdout.write(json.dumps(out, ensure_ascii=False, indent=2) + "\n")
    sys.exit(code)


def load_token() -> str:
    token = os.environ.get("REVIEW_BOT_TOKEN", "").strip()
    if not token:
        f = Path.home() / ".config" / "ai-review" / "token"
        if f.is_file():
            token = f.read_text(encoding="utf-8").strip()
    if not token:
        finish("error", 1, message=L("нет токена бота: REVIEW_BOT_TOKEN или ~/.config/ai-review/token",
                                      "no bot token: REVIEW_BOT_TOKEN or ~/.config/ai-review/token"))
    return token


IDENTITIES = ("self", "bot")


class Runner:
    def __init__(self, gh: str, opencode: str, token: str | None, cwd: Path):
        """token=None — gh работает от текущей авторизации пользователя (review_identity: self)."""
        self.gh, self.opencode, self.cwd = gh, opencode, cwd
        base = {k: v for k, v in os.environ.items() if k not in ("GH_TOKEN", "GITHUB_TOKEN", "REVIEW_BOT_TOKEN")}
        if token:
            self.gh_env = {**base, "GH_TOKEN": token}
        else:
            self.gh_env = {k: v for k, v in os.environ.items() if k != "REVIEW_BOT_TOKEN"}
        self.plain_env = base

    @property
    def private(self) -> list[str]:
        """Флаги своего сервера opencode 2 (aiflow.opencode_private); узнаются при первом вызове."""
        if not hasattr(self, "_private"):
            self._private = aiflow.opencode_private(self.opencode)
        return self._private

    def run(self, cmd, *, env, check=True, timeout=180, input=None):
        # run_tree: по таймауту убивается всё дерево процессов. opencode на Windows запускается через
        # opencode.CMD, и без этого зависший ревьюер переживал таймаут, а aiflow review ждал его вечно.
        proc = aiflow.run_tree(cmd, cwd=self.cwd, timeout=timeout, env=env, input=input)
        if check and proc.returncode != 0:
            raise RuntimeError(f"{Path(cmd[0]).stem} {' '.join(cmd[1:3])}: {(proc.stderr or proc.stdout).strip()[:500]}")
        return proc

    @property
    def repo(self) -> str:
        if not getattr(self, "_repo", None):
            self._repo = aiflow.gh_repo(self.cwd, self.gh_env)
        return self._repo

    def gh_run(self, *args, check=True, timeout=180):
        p = aiflow.gh_with_retry(lambda: self.run([self.gh, *args], env=self.gh_env, check=False, timeout=timeout), args)
        if check and p.returncode != 0:
            raise RuntimeError(f"gh {' '.join(map(str, args[:2]))}: {(p.stderr or p.stdout).strip()[:500]}")
        return p

    def gh_json(self, *args):
        return json.loads(self.gh_run(*args).stdout or "null")


# ------------------------------------------------------------------ helpers

def find_task(root: Path, pr: int) -> dict | None:
    for t in aiflow.Store(root).tasks():
        if t.get("pr") == pr:
            return t
    return None


def bot_reviews(r: Runner, pr: int, login: str) -> list[dict]:
    out = r.gh_run("api", f"repos/{r.repo}/pulls/{pr}/reviews", "--paginate",
                   "--jq", f'.[] | select(.user.login == "{login}") | {{id, state, body, submitted_at, commit_id}}').stdout
    items = [json.loads(x) for x in out.splitlines() if x.strip()]
    return [i for i in items if REVIEW_MARKER in (i.get("body") or "")]


def review_comments(r: Runner, pr: int) -> list[dict]:
    out = r.gh_run("api", f"repos/{r.repo}/pulls/{pr}/comments", "--paginate",
                   "--jq", ".[] | {id, in_reply_to_id, path, line, body, created_at, user: .user.login}").stdout
    return [json.loads(x) for x in out.splitlines() if x.strip()]


THREADS_QUERY = """
query($owner: String!, $name: String!, $number: Int!, $after: String) {
  repository(owner: $owner, name: $name) {
    pullRequest(number: $number) {
      reviewThreads(first: 100, after: $after) {
        pageInfo { hasNextPage endCursor }
        nodes { id isResolved comments(first: 1) { nodes { databaseId author { login } } } }
      }
    }
  }
}"""
RESOLVE_MUTATION = "mutation($id: ID!) { resolveReviewThread(input: {threadId: $id}) { thread { id } } }"
SEVERITY_TAG = re.compile(r"\*\*(blocking|nit|блокирующее|необязательное)\*\*")


def review_threads(r: Runner, pr: int) -> dict[int, dict]:
    """{id первого комментария треда: {"thread": node id, "resolved": bool}}."""
    owner, _, name = r.repo.partition("/")
    out: dict[int, dict] = {}
    after = None
    for _ in range(20):
        args = ["api", "graphql", "-f", f"query={THREADS_QUERY}", "-F", f"owner={owner}", "-F", f"name={name}",
                "-F", f"number={pr}"]
        if after:
            args += ["-F", f"after={after}"]
        data = json.loads(r.gh_run(*args).stdout or "{}")
        rt = (((data.get("data") or {}).get("repository") or {}).get("pullRequest") or {}).get("reviewThreads") or {}
        for n in rt.get("nodes") or []:
            first = ((n.get("comments") or {}).get("nodes") or [{}])[0]
            if first.get("databaseId"):
                out[int(first["databaseId"])] = {"thread": n["id"], "resolved": bool(n.get("isResolved"))}
        info = rt.get("pageInfo") or {}
        if not info.get("hasNextPage"):
            break
        after = info.get("endCursor")
    return out


def open_threads(threads: list[dict], states: dict[int, dict], login: str) -> list[dict]:
    """Нерешённые треды замечаний ревьюера из прошлых раундов вместе с ответами в них."""
    res = []
    for c in threads:
        if c.get("in_reply_to_id") or c.get("user") != login or not SEVERITY_TAG.match(c.get("body") or ""):
            continue
        st = states.get(int(c["id"]))
        if not st or st["resolved"]:
            continue
        replies = [x for x in threads if x.get("in_reply_to_id") == c["id"]]
        res.append({"comment_id": c["id"], "thread": st["thread"], "path": c.get("path"), "line": c.get("line"),
                    "body": strip_markers(c.get("body") or ""),
                    "replies": [f"{x.get('user')}: {strip_markers(x.get('body') or '')}" for x in replies]})
    return res


def format_open_threads(items: list[dict]) -> str:
    if not items:
        return ""
    parts = ["# Open threads from earlier rounds", "",
             "For each thread, return a verdict in the field threads (comment_id is the number in square brackets).", ""]
    for t in items:
        parts.append(f"[{t['comment_id']}] `{place(t['path'], t['line'])}` {t['body']}")
        parts += [f"  ↳ {x}" for x in t["replies"]] or ["  ↳ (no reply from the worker)"]
        parts.append("")
    return "\n".join(parts)


def answer_threads(r: Runner, pr: int, items: list[dict], verdicts: list[dict], tmp: Path) -> list[dict]:
    """Ответить в каждом открытом треде: «Accepted: …» и закрыть тред либо «Not accepted: …»
    и оставить открытым. Возвращает треды, которые остаются открытыми: они блокируют одобрение."""
    by_id = {v["comment_id"]: v for v in verdicts}
    still_open = []
    for t in items:
        v = by_id.get(int(t["comment_id"]))
        if v is None:
            still_open.append({**t, "reason": L("ревьюер не дал вердикт по треду", "the reviewer gave no verdict on the thread")})
            continue
        accepted = v["accepted"]
        text = v["text"] or (L("исправлено", "fixed") if accepted else L("замечание остаётся в силе", "the finding stands"))
        p = tmp / f"reply-{t['comment_id']}.md"
        p.write_text(("Accepted: " if accepted else "Not accepted: ") + text, encoding="utf-8")
        r.gh_run("api", "--method", "POST", f"repos/{r.repo}/pulls/{pr}/comments/{t['comment_id']}/replies",
                 "-F", f"body=@{p}", check=False)
        if accepted:
            r.gh_run("api", "graphql", "-f", f"query={RESOLVE_MUTATION}", "-F", f"id={t['thread']}", check=False)
        else:
            still_open.append({**t, "reason": text})
    return still_open


def place(path, line) -> str:
    """Место замечания: у комментария к файлу целиком строки нет."""
    return f"{path}:{line}" if line else str(path)


def strip_markers(text: str) -> str:
    for m in (REVIEW_MARKER, REPLY_MARKER, HUMAN_MARKER):
        text = text.replace(m, "")
    return text.strip()


def build_history(reviews: list[dict], threads: list[dict], comments: list[dict], limit: int = 30000) -> str:
    items = [(rv.get("submitted_at") or "", "Reviewer (round result)", rv.get("body") or "") for rv in reviews]
    roots = {c["id"]: c for c in threads if not c.get("in_reply_to_id")}
    for root_id, c in roots.items():
        replies = [x for x in threads if x.get("in_reply_to_id") == root_id]
        lines = [f"`{place(c.get('path'), c.get('line'))}` {c.get('user')}: {strip_markers(c.get('body') or '')}"]
        lines += [f"  ↳ {x.get('user')}: {strip_markers(x.get('body') or '')}" for x in replies]
        items.append((c.get("created_at") or "", "Thread", "\n".join(lines)))
    for c in comments:
        body = c.get("body") or ""
        if REPLY_MARKER in body:
            items.append((c.get("createdAt") or "", "Worker", body))
        elif body.lstrip().startswith(HUMAN_MARKER):
            items.append((c.get("createdAt") or "", "Human", body))
    if not items:
        return "This is the first round. There is no history."
    items.sort(key=lambda x: x[0])
    text = "\n\n".join(f"### {who} ({ts})\n\n{strip_markers(body)}" for ts, who, body in items)
    return text if len(text) <= limit else "[… the start of the history is cut]\n" + text[-limit:]


def diff_lines(diff: str) -> dict[str, set[int]]:
    """Номера строк новой версии, на которые GitHub принимает inline-комментарии."""
    out: dict[str, set[int]] = {}
    cur, new_ln = None, 0
    for line in diff.splitlines():
        if line.startswith("+++ "):
            path = line[4:].strip()
            cur = None if path == "/dev/null" else (path[2:] if path.startswith("b/") else path)
            if cur is not None:
                out.setdefault(cur, set())
        elif line.startswith("@@"):
            m = re.match(r"@@ -\d+(?:,\d+)? \+(\d+)(?:,\d+)? @@", line)
            new_ln = int(m.group(1)) if m else 0
        elif cur is None or line.startswith(("--- ", "diff --git", "index ")):
            continue
        elif line.startswith("+"):
            out[cur].add(new_ln)
            new_ln += 1
        elif line.startswith(" "):
            out[cur].add(new_ln)
            new_ln += 1
        elif line.startswith("-") or line.startswith("\\"):
            continue
    return out


def moved_comment(body: str, moved: list[dict]) -> bool:
    """Комментарий — это дополнение, вынесенное в другую задачу: по номеру в маркере, а у старых комментариев
    и у дополнений из обычного комментария PR — по совпадению текста."""
    if not moved:
        return False
    n = aiflow.amend_marker_n(body)
    if n is not None:
        return any(a.get("n") == n for a in moved)
    text = strip_markers(body)
    return any(text == (a.get("text") or "").strip() for a in moved)


def human_comments(comments: list[dict], reviews: list[dict], floor: str | None, task: dict | None = None) -> list[dict]:
    """Комментарии человека (с маркером <!-- human --> или обычные, не от бота), на которые worker ещё не
    ответил: позже последнего раунда ревью, последнего ответа worker'а и начала реализации. Комментарий
    дополнения, вынесенного в другую задачу (task), не возвращается: исполнитель его уже не выполняет."""
    moved = aiflow.moved_amendments(task or {})
    marks = [rv.get("submitted_at") or "" for rv in reviews]
    marks += [c.get("createdAt") or "" for c in comments if REPLY_MARKER in (c.get("body") or "")]
    if floor:
        marks.append(floor)
    watermark = max(marks, key=lambda m: aiflow.parse_iso(m) or dt.datetime.min.replace(tzinfo=dt.timezone.utc)) if marks else ""
    return [{"author": (c.get("author") or {}).get("login"), "text": strip_markers(c.get("body") or ""),
             "at": c.get("createdAt")}
            for c in comments
            if ((c.get("body") or "").lstrip().startswith(HUMAN_MARKER) or aiflow.is_human_comment(c))
            and aiflow.after(c.get("createdAt"), watermark)
            and not moved_comment(c.get("body") or "", moved)]


def format_amendments(task: dict | None) -> str:
    items = aiflow.active_amendments(task or {})
    moved = aiflow.moved_amendments(task or {})
    out = ""
    if items:
        out = ("# User amendments to the task\n\nThey are a part of the task, equal to the plan: changes for them are "
               "not work outside the plan. Check that they are done.\n\n" + aiflow.amend_list(items) + "\n")
    if moved:
        lines = "\n".join(f"Amendment {a['n']} → task {a['moved_to']}: {((a.get('text') or '').strip().splitlines() or [''])[0]}"
                          for a in moved)
        out += ("\n# Amendments moved to other tasks\n\nNot part of this PR. Do not require them: a finding that "
                "asks for the work of a moved amendment is not valid.\n\n" + lines + "\n")
    return out


BIG_DIFF_CHARS = 30000  # больше — вывод gh pr diff у ревьюера может обрезаться: требуем подтверждения


def build_brief(n: int, pr: dict, base: str, history: str, big_diff: bool, local_diff: bool = False) -> str:
    """Задание ревьюеру. План и дифф он читает сам (gh pr view / gh pr diff): так aiflow не гоняет
    через себя сотни килобайт, а модель читает столько, сколько нужно. Здесь — только то, чего в PR
    не видно напрямую: раунд, история ревью, дополнения и открытые треды.
    local_diff — GitHub дифф этого PR не отдаёт (больше 300 файлов): ревьюер читает его из git."""
    read = f"# PR #{n}: {pr.get('title', '')}\n\nBase branch: {base}. The current directory is the PR branch.\n"
    if local_diff:
        read += (f"Read yourself: the PR description with the plan (`gh pr view {n}`). GitHub does not give the diff of "
                 f"this PR (it has more than 300 files), so do not call `gh pr diff`: list the changed files with "
                 f"`git diff --name-only origin/{base}...HEAD` and read each with `git diff origin/{base}...HEAD -- "
                 "<file>`. Files that a test or a script generates (expected outputs, fixtures) need no reading line "
                 "by line: check how they are made and look at a few of them. For the code around the changes, read "
                 "the repository files.\n")
    else:
        read += (f"Read yourself: the PR description with the plan (`gh pr view {n}`) and the changes (`gh pr diff {n}`). "
                 f"If the output is truncated, read file by file: `gh pr diff {n} --name-only`, then "
                 f"`git diff origin/{base}...HEAD -- <file>`. For the code around the changes, read the repository files.\n")
    if big_diff:
        read += ("The diff is large: read all of it (file by file) and return \"diff_fully_read\": true. "
                 "If you could not, return false.\n")
    return read + f"\n# Review history\n\n{history}\n"


def earlier_round(r: Runner, root: Path | None, task: dict | None, pr: int, done: int, reviews: list[dict]) -> dict | None:
    """Сессия opencode, в которой шёл прошлый раунд ревью, и коммит, который она смотрела. None — продолжать
    нечего: раунда не было, он прошёл без модели (защищённые пути), запись о сессии или сам коммит не найдены."""
    if not (root and task and reviews):
        return None
    head = reviews[-1].get("commit_id")
    runs = (aiflow.read_json(aiflow.state_dir(root) / task["id"] / "reviewer.json", {}) or {}).get("runs") or []
    session = next((e.get("session") for e in reversed(runs) if isinstance(e, dict) and e.get("kind") != "plan"
                    and e.get("pr") == pr and e.get("round") == done and e.get("session")), None)
    if not (head and session and commit_exists(r, head)):
        return None
    return {"session": session, "head": head}


def work_top(cwd: Path | None = None) -> Path:
    """Корень рабочей копии, из которой запущено ревью; не git — сам каталог. Ревьюер работает отсюда, а не из
    текущего каталога: opencode числит сессию за каталогом запуска. Так было в жизни: исполнитель звал
    `aiflow review` то из корня, то из frontend/app, сессия прошлого раунда оказывалась «из другого каталога»,
    и раунд вместо продолжения читал PR с начала — полчаса вместо минут."""
    here = Path(cwd or Path.cwd())
    try:
        p = subprocess.run(["git", "rev-parse", "--show-toplevel"], cwd=here, capture_output=True, text=True,
                           timeout=30, **aiflow.NO_WINDOW)
    except (OSError, subprocess.TimeoutExpired):
        return here
    top = (p.stdout or "").strip()
    return Path(top) if p.returncode == 0 and top else here


def session_directory(r: Runner, session: str) -> str | None:
    """Каталог, за которым opencode числит сессию. None — узнать не удалось (сессии нет в списке, opencode
    не ответил): тогда продолжение пробуется как есть, отсутствие сессии ловится дальше."""
    try:
        out = r.run([r.opencode, "session", "list", *getattr(r, "private", []), "--format", "json", "-n", "200"], env=r.plain_env,
                    check=False, timeout=60).stdout or ""
        rows = json.loads(out[out.find("["):]) if "[" in out else []
    except Exception:
        return None
    return next((str(x.get("directory") or "") or None for x in rows
                 if isinstance(x, dict) and x.get("id") == session), None)


def norm_dir(p: str | Path) -> str:
    """Путь для сравнения. realpath раскрывает короткие имена Windows (C:\\Users\\RUNNER~1): git отвечает
    полными, и без этого один и тот же каталог выглядел двумя (так падал тест в CI на Windows)."""
    return os.path.normcase(os.path.realpath(str(p)))


def same_dir(a: str | Path, b: str | Path) -> bool:
    return norm_dir(a) == norm_dir(b)


def inside(path: str | Path, root: str | Path) -> bool:
    """path — сам root или каталог внутри него."""
    p, r = (norm_dir(x) for x in (path, root))
    return p == r or p.startswith(r.rstrip("\\/") + os.sep)


def commit_exists(r: Runner, sha: str) -> bool:
    """Есть ли коммит в рабочей копии: без него ревьюер не покажет себе, что изменилось с прошлого раунда."""
    git = shutil.which("git")
    if not git or not re.fullmatch(r"[0-9a-f]{7,64}", sha or ""):
        return False
    return r.run([git, "cat-file", "-e", sha + "^{commit}"], env=r.plain_env, check=False).returncode == 0


def followup_brief(n: int, pr: dict, base: str, rnd: int, max_rounds: int, seen: str, head: str, history: str,
                   big_diff: bool) -> str:
    """Задание для раунда, который продолжает сессию прошлого. Так было в жизни: каждый раунд шёл в новой
    сессии и читал PR с начала — 58 шагов в первом раунде, 52 во втором, по 8–10 минут каждый. В своей сессии
    ревьюер план, дифф и код уже читал: ему нужно только то, что изменилось после его прошлого раунда."""
    if seen == head:
        changed = ("There are no new commits after your last round: the worker only replied. Judge the replies "
                   "in the threads and in the history below.")
    else:
        changed = (f"After your last round (commit {seen[:12]}) the worker pushed changes: the head is now {head[:12]}.\n"
                   f"- See what changed after your last round: `git diff {seen} {head} --stat`, then "
                   f"`git diff {seen} {head} -- <file>`. If the base branch was merged into the PR branch, this output "
                   f"also has changes that came from {base}: they are not a part of the PR. `gh pr diff {n}` shows "
                   f"the PR as a whole (`git diff origin/{base}...HEAD` if GitHub refuses a PR that large).\n"
                   "- The file contents in your earlier messages can be out of date. Before you quote or judge code "
                   "that changed, read its current version.")
    text = (f"# PR #{n}: {pr.get('title', '')}: round {rnd} of {max_rounds}, the continuation of your review\n\n"
            "You reviewed this PR in this session. What you read then (the plan, the diff, the code around the "
            "changes) is above: do not read again what did not change.\n"
            f"{changed}\n\n"
            "In this round:\n"
            "1. Give a verdict for each open thread (the section \"Open threads from earlier rounds\").\n"
            "2. Review the changes that came after your last round by the same rules as before.\n"
            "3. Raise a new finding about code that did not change only if it is `blocking`.\n")
    if big_diff:
        text += ("Return \"diff_fully_read\": true if you read the full diff in the earlier round and all changes "
                 "after it. If you could not, return false.\n")
    return text + f"\n# Review history\n\n{history}\n"


def extract_json(text: str) -> dict | None:
    candidates = re.findall(r"```(?:json)?\s*(\{.*?\})\s*```", text, re.S)[::-1]
    start, end = text.find("{"), text.rfind("}")
    if start != -1 and end > start:
        candidates.append(text[start:end + 1])
    for chunk in candidates:
        try:
            data = json.loads(chunk)
        except json.JSONDecodeError:
            continue
        if isinstance(data, dict):
            return data
    return None


TOO_BIG_DIFF = ("maximum number of files", "too_large", "diff exceeded", "http 406")


def pr_diff(r: Runner, pr: int, base: str, head: str | None) -> tuple[str, list[str], bool]:
    """Дифф PR и его файлы. → (дифф, файлы, взят ли он из git). GitHub не отдаёт дифф PR больше 300 файлов
    (HTTP 406): тогда он берётся из рабочей копии, `git diff origin/<base>...<head>` — то же, что показывает PR.
    Так было: PR с эталонными данными тестов (487 файлов) падал с «сбой инструмента» и ждал человека."""
    try:
        diff = r.gh_run("pr", "diff", str(pr)).stdout
        names = r.gh_run("pr", "diff", str(pr), "--name-only").stdout
        return diff, [f for f in names.splitlines() if f.strip()], False
    except RuntimeError as e:
        if not any(mark in str(e).lower() for mark in TOO_BIG_DIFF):
            raise
    git = shutil.which("git") or "git"
    r.run([git, "fetch", "-q", "origin", base, f"refs/pull/{pr}/head"], env=r.plain_env, check=False, timeout=300)
    span = f"origin/{base}...{head or 'HEAD'}"
    diff = r.run([git, "diff", span], env=r.plain_env, timeout=300).stdout
    names = r.run([git, "diff", "--name-only", span], env=r.plain_env, timeout=300).stdout
    return diff, [f for f in names.splitlines() if f.strip()], True


AGENT = "aiflow-reviewer"
REVIEWER_PERMISSION = {
    "edit": "deny", "webfetch": "deny",
    "bash": {"*": "deny", "git diff*": "allow", "git log*": "allow", "git show*": "allow",
             "gh pr view*": "allow", "gh pr diff*": "allow"},
}


def reviewer_prompt(root: Path, name: str = "reviewer") -> str:
    """Инструкции ревьюера: своя версия проекта (.opencode/aiflow-reviewer.md), иначе шаблон
    плагина. Старая копия .opencode/agent/reviewer.md от aiflow init не используется: в ней
    устаревший формат ответа. Frontmatter отбрасывается. name — reviewer (код) или plan-reviewer (план)."""
    for p in (root / ".opencode" / f"aiflow-{name}.md", aiflow.TEMPLATES / f"{name}.md"):
        try:
            text = p.read_text(encoding="utf-8")
        except OSError:
            continue
        if text.startswith("---"):
            text = text.split("---", 2)[2] if text.count("---") >= 2 else text
        return text.strip() + "\n"
    raise RuntimeError(L("нет инструкций ревьюера: шаблон плагина не найден",
                          "no reviewer instructions: the plugin template is not found"))


def reviewer_config(r: Runner, tmp: Path, name: str = "reviewer") -> dict:
    """Окружение opencode с агентом aiflow-reviewer из отдельного конфига: в репозиторий ничего
    не пишется, и агент не путается с собственным reviewer проекта (.opencode/agent(s)/reviewer.md)."""
    agent = f"aiflow-{name}"
    prompt = tmp / f"{agent}.md"
    prompt.write_text(reviewer_prompt(r.cwd, name), encoding="utf-8")
    cfg: dict = {}
    user_cfg = r.plain_env.get("OPENCODE_CONFIG")
    if user_cfg:
        try:
            cfg = json.loads(Path(user_cfg).read_text(encoding="utf-8"))
        except (OSError, ValueError):
            cfg = {}
    cfg.setdefault("agent", {})[agent] = {
        "description": "Read-only ревьюер pull request'ов aiflow. Возвращает только JSON.",
        "mode": "primary",
        "prompt": "{file:" + prompt.as_posix() + "}",
        "permission": REVIEWER_PERMISSION,
    }
    path = tmp / "opencode.json"
    path.write_text(json.dumps(cfg, ensure_ascii=False, indent=1), encoding="utf-8")
    # gh ревьюера (gh pr view, gh pr diff) — от аккаунта проекта (gh_account), как и прочие вызовы gh aiflow.
    # Так было: проект жил под вторым аккаунтом, gh ревьюера шёл от активного, PR «не находился», ревьюер искал
    # план по файлам вне рабочей копии, opencode отклонял чтение, и ход кончался без ответа — три попытки подряд.
    env, _ = aiflow.gh_account_env(["gh"], r.cwd, r.plain_env)
    return {**(env if env is not None else r.plain_env), "OPENCODE_CONFIG": str(path)}


class ReviewerStalled(RuntimeError):
    pass


class ReviewCancelled(Exception):
    """Ревьюер остановлен: его ответ больше не нужен (CI, который шёл одновременно с ним, не зелёный)."""


def stream_events(cmd, *, env, cwd, input: str, timeout: float, idle: float, on_event=None,
                  cancel=None) -> tuple[int, list[dict], str, str]:
    """Запустить opencode run --format json и читать его события по мере появления.
    Возвращает (код выхода, события, прочий stdout, stderr). Нет событий дольше idle секунд — процесс
    завис: дерево убивается и бросается ReviewerStalled; общий предел timeout — subprocess.TimeoutExpired.
    cancel — функция без аргументов: вернула True — дерево убивается и бросается ReviewCancelled."""
    group = aiflow.NO_WINDOW if os.name == "nt" else {"start_new_session": True}
    proc = subprocess.Popen(cmd, cwd=cwd, env=env, text=True, encoding="utf-8", errors="replace",
                            stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE, **group)
    lines: Queue = Queue()
    err: list[str] = []

    def pump(stream, sink) -> None:
        try:
            for line in stream:
                sink(line)
        except (OSError, ValueError):
            pass
        finally:
            sink(None)

    pumps = [threading.Thread(target=pump, args=(proc.stdout, lines.put), daemon=True),
             threading.Thread(target=pump, args=(proc.stderr, lambda x: err.append(x) if x is not None else None), daemon=True)]
    for th in pumps:
        th.start()

    def close() -> None:
        """Закрыть каналы процесса. Только когда оба потока чтения закончили: закрытие канала, который ещё
        читается (уцелевший потомок держит его открытым), само ждало бы конца чтения."""
        for th in pumps:
            th.join(timeout=5)
        if any(th.is_alive() for th in pumps):
            return
        for stream in (proc.stdout, proc.stderr):
            try:
                stream.close()
            except (OSError, ValueError):
                pass

    def stop() -> None:
        aiflow.kill_tree(proc)
        try:
            proc.wait(timeout=10)
        except subprocess.TimeoutExpired:
            pass
        close()

    try:
        proc.stdin.write(input)
        proc.stdin.close()
    except (OSError, ValueError):
        pass
    events, other = [], []
    started = last = time.time()
    while True:
        now = time.time()
        if now - started > timeout:  # проверяется на каждом шаге: поток событий может не умолкать
            stop()
            raise subprocess.TimeoutExpired(cmd, timeout)
        if idle and now - last > idle:
            stop()
            raise ReviewerStalled(L(f"ревьюер opencode молчит {int(idle // 60)} мин и был остановлен",
                                    f"the opencode reviewer was silent for {int(idle // 60)} min and was stopped"))
        if cancel and cancel():
            stop()
            raise ReviewCancelled()
        try:
            line = lines.get(timeout=1)
        except Empty:
            continue
        if line is None:
            break
        last = time.time()
        text = ANSI_RE.sub("", line).strip()
        if not text:
            continue
        try:
            ev = json.loads(text)
        except json.JSONDecodeError:
            ev = None
        if isinstance(ev, dict) and ev.get("type"):
            events.append(ev)
            if on_event:
                on_event(ev)
        else:
            other.append(text)
    try:
        code = proc.wait(timeout=30)
    except subprocess.TimeoutExpired:
        aiflow.kill_tree(proc)
        code = -1
    close()
    return code, events, "\n".join(other), ANSI_RE.sub("", "".join(err)).strip()


def events_usage(events: list[dict]) -> dict:
    """Расход и цена прогона opencode — сумма по шагам (step_finish). Цену считает сам opencode."""
    u = {"input": 0, "output": 0, "cache_read": 0, "cache_write": 0, "cost": 0.0, "steps": 0}
    for ev in events:
        part = ev.get("part") or {}
        if ev.get("type") != "step_finish" or not isinstance(part.get("tokens"), dict):
            continue
        t = part["tokens"]
        cache = t.get("cache") or {}
        u["input"] += int(t.get("input") or 0)
        u["output"] += int(t.get("output") or 0) + int(t.get("reasoning") or 0)  # рассуждения оплачиваются как выход
        u["cache_read"] += int(cache.get("read") or 0)
        u["cache_write"] += int(cache.get("write") or 0)
        u["cost"] += float(part.get("cost") or 0)
        u["steps"] += 1
    return u


def reviewer_failure(r: Runner, model: str, events: list[dict]) -> str:
    """Понятная причина сбоя ревьюера, если её можно назвать: неизвестная модель или ошибка самого opencode.
    На неверное имя модели opencode отвечает только «Unexpected server error», поэтому имя сверяем сами."""
    if model:
        try:
            out = r.run([r.opencode, "models"], env=r.plain_env, check=False, timeout=90).stdout or ""
        except Exception:
            out = ""
        known = [x.strip() for x in ANSI_RE.sub("", out).splitlines() if "/" in x and " " not in x.strip()]
        note = aiflow.unknown_model_note(model, known)
        if note:
            return note
    for ev in reversed(events):
        if ev.get("type") == "error":
            e = ev.get("error") or {}
            # opencode 1: {"name", "data": {"message"}}; opencode 2: {"type", "message"}
            msg = (e.get("data") or {}).get("message") or e.get("message") or e.get("name")
            if msg:
                return L(f"opencode сообщил об ошибке: {msg}", f"opencode reported an error: {msg}")
    return ""


def events_text(events: list[dict]) -> str:
    """Ответ модели: текстовые части после последнего вызова инструмента."""
    texts: list[str] = []
    for ev in events:
        part = ev.get("part") or {}
        if ev.get("type") == "tool_use":
            texts = []
        elif ev.get("type") == "text" and part.get("text"):
            texts.append(str(part["text"]))
    return "\n".join(texts)


def tool_note(part: dict) -> str:
    """Короткая подпись действия ревьюера для панели."""
    tool = str(part.get("tool") or "")
    args = ((part.get("state") or {}).get("input") or {})
    path = args.get("filePath") or args.get("path")  # opencode 2 называет аргумент path
    if tool == "read" and path:
        # имя файла при любом разделителе: Path на Linux не делит Windows-путь по обратной косой черте
        return L("читает ", "reads ") + re.split(r"[\\/]", str(path).rstrip("\\/"))[-1]
    if tool == "bash" and args.get("command"):
        return L("выполняет ", "runs ") + " ".join(str(args["command"]).split())[:48]
    if tool in ("grep", "glob") and args.get("pattern"):
        return L("ищет ", "searches ") + str(args["pattern"])[:40]
    return tool or L("думает", "thinking")


def record_reviewer(root: Path | None, task: dict | None, entry: dict) -> None:
    """Дописать прогон ревьюера в .aiflow/<id>/reviewer.json: по нему очередь считает расход, панель
    открывает сессию opencode."""
    if not (root and task):
        return
    path = aiflow.state_dir(root) / task["id"] / "reviewer.json"
    try:
        data = aiflow.read_json(path, {}) or {}
        runs = data.get("runs") if isinstance(data.get("runs"), list) else []
        runs.append(entry)
        aiflow.write_json(path, {"runs": runs[-200:]})
    except OSError:
        pass


# Ключи, которыми модели называют список замечаний вместо положенного, и текст замечания вместо "text".
LIST_ALIASES = ("comments", "findings", "issues", "problems")
TEXT_ALIASES = ("text", "issue", "message", "comment", "description", "body", "problem")


def coerce_reply(data: dict | None, key: str) -> dict | None:
    """Привести ответ ревьюера к схеме, если он отличается только названиями ключей: список замечаний под
    другим именем (findings вместо comments), текст замечания в issue или message. Содержательный ответ
    с такой опиской раньше отбрасывался целиком, и ревью шло заново. Серьёзность не трогаем: незнакомая
    считается блокирующей (normalize). Ответ без списка замечаний не принимается: это не «замечаний нет»."""
    if not isinstance(data, dict):
        return None
    if not isinstance(data.get(key), list):
        other = next((k for k in LIST_ALIASES if k != key and isinstance(data.get(k), list)), None)
        if other is None:
            return None
        data = {**data, key: data[other]}
    items = []
    for c in data[key]:
        if isinstance(c, dict) and not str(c.get("text") or "").strip():
            alt = next((str(c[k]).strip() for k in TEXT_ALIASES if isinstance(c.get(k), str) and c[k].strip()), "")
            if alt:
                c = {**c, "text": alt}
        items.append(c)
    return {**data, key: items}


def repair_message(key: str, had_text: bool) -> str:
    """Просьба той же сессии ревьюера дослать ответ по схеме. Ревью при этом не начинается заново:
    всё прочитанное уже в её контексте."""
    what = ("Your last reply was not accepted: it is not one JSON object in the form your instructions give."
            if had_text else
            "Your turn ended without the reply. If a tool call was rejected, do not repeat it: work only inside "
            "this repository, with the tools you are allowed.")
    return (f"{what} Do not start the review again. Complete it if it is not complete, then reply with exactly one "
            f"JSON object and nothing else. It must have the key \"{key}\" (a list, empty if you have none) and the "
            "other keys from your instructions.")


def call_reviewer(r: Runner, pr: int, rnd: int, max_rounds: int, model: str, brief: str, tmp: Path,
                  idle_minutes: float = 5, timeout_minutes: float = 45, plan: bool = False, cancel=None,
                  resume: tuple[str, str] | None = None) -> dict:
    """plan — ревью плана, а не кода: свой агент и инструкции (plan-reviewer), в ответе ключ findings.
    cancel — функция без аргументов: вернула True — ревьюер останавливается, бросается ReviewCancelled.
    resume — (сессия opencode прошлого раунда, задание для её продолжения): сначала ревьюер продолжает её.
    Не вышло (сессии уже нет, ответа по форме не дала) — обычные попытки в новой сессии с полным заданием."""
    # Задание — через stdin: история ревью бывает длиннее лимита командной строки Windows (~32k),
    # а файл во временной папке лежит вне проекта, и opencode отклоняет его чтение (external_directory).
    message = (f"Review pull request #{pr}, round {rnd} of {max_rounds}. The brief follows this message: read the "
               "plan and the diff yourself as it says. Reply with exactly one JSON object following your instructions.")
    if plan:
        message = (f"Review the plan in pull request #{pr}. The brief follows this message: read the plan and the "
                   "repository yourself as it says. Reply with exactly one JSON object following your instructions.")
    name, key = ("plan-reviewer", "findings") if plan else ("reviewer", "comments")
    env = reviewer_config(r, tmp, name)
    tail = [*getattr(r, "private", []), "--agent", f"aiflow-{name}", "--format", "json"] + (["--model", model] if model else [])
    title = ["--title", L(f"aiflow: ревью плана PR #{pr}", f"aiflow: plan review of PR #{pr}") if plan
             else L(f"aiflow: ревью PR #{pr}, раунд {rnd}", f"aiflow: review of PR #{pr}, round {rnd}")]
    pure: list[str] = []
    last = err = ""
    events: list[dict] = []

    def one_run(cmd: list[str], text: str, attempt: int, repair: bool,
                where: Path | None = None) -> tuple[int, str, str | None, int]:
        """Один прогон opencode. → (код выхода, ответ модели, id сессии, шагов модели). where — каталог запуска,
        если не корень рабочей копии (продолжение сессии, записанной за её подкаталогом)."""
        nonlocal events, err
        here = where or r.cwd
        seen: list[dict] = []
        started = aiflow.iso()

        def progress(ev: dict) -> None:
            seen.append(ev)
            part = ev.get("part") or {}
            doing = tool_note(part) if ev.get("type") == "tool_use" else None
            if doing or ev.get("type") == "step_finish":
                u = events_usage(seen)
                set_phase("plan_reviewer" if plan else "reviewer", round=rnd, session=ev.get("sessionID"), steps=u["steps"],
                          tokens=u["input"] + u["output"] + u["cache_write"],
                          doing=doing or (CTX.get("phase") or (None, {}))[1].get("doing"))

        session = None
        usage = events_usage(seen)
        try:
            code, events, other, err = stream_events(cmd, env=env, cwd=here, input=text, timeout=timeout_minutes * 60,
                                                    idle=idle_minutes * 60, on_event=progress, cancel=cancel)
        finally:
            # расход записывается и за неудавшийся прогон: токены на него потрачены
            usage = events_usage(seen)
            session = next((ev.get("sessionID") for ev in seen if ev.get("sessionID")), None)
            if usage["steps"] or session:
                record_reviewer(CTX["root"], CTX["task"], {
                    "session": session, "round": rnd, "attempt": attempt, "at": started, "pr": pr,
                    "model": model or "opencode", "dir": str(here), **({"kind": "plan"} if plan else {}),
                    **({"repair": True} if repair else {}), **({"resumed": True} if attempt == 0 else {}), **usage})
                CTX["reviewer_session"] = session
        return code, events_text(events) or other, session, usage["steps"]

    resume_dir: Path | None = None
    if resume:
        # opencode числит сессию за каталогом, из которого её запустили. Так было в жизни: прошлый раунд звали из
        # frontend, а продолжение — из корня; opencode поднимал второй экземпляр под frontend, модель отвечала
        # там, а `opencode run` слушал события корня — ни строки в stdout, процесс не выходил. Поэтому сессия
        # продолжается из её же каталога, если он внутри рабочей копии; из чужого каталога — не продолжается.
        where = session_directory(r, resume[0])
        if where and not same_dir(where, r.cwd):
            if inside(where, r.cwd) and Path(where).is_dir():
                resume_dir = Path(where)
            else:
                resume = None
    for attempt in ([0] if resume else []) + list(range(1, PARSE_ATTEMPTS + 1)):
        if attempt == 0:  # продолжение сессии прошлого раунда
            again = (f"Continue the review of pull request #{pr}: round {rnd} of {max_rounds}. The brief follows this "
                     "message. Reply with exactly one JSON object following your instructions.")
            try:
                code, last, session, steps = one_run([r.opencode, "run", again, "--session", resume[0], *tail],
                                                     resume[1], attempt, False, resume_dir)
            except (ReviewerStalled, subprocess.TimeoutExpired):
                continue  # продолжение зависло — новая сессия с полным заданием, а не сбой всего ревью
        else:
            code, last, session, steps = one_run([r.opencode, "run", *pure, message, *tail, *title], brief, attempt, False)
        data = coerce_reply(extract_json(last), key)
        if data is not None:
            return data
        if session and (steps or last.strip()):
            # Модель отработала, но ответа по схеме нет: ход кончился отклонённым вызовом инструмента или
            # текстом не в том виде. Просим ту же сессию дослать ответ — это минута, а не новое ревью.
            code, fixed, _, _ = one_run([r.opencode, "run", *pure, repair_message(key, bool(last.strip())),
                                         "--session", session, *tail], "", attempt, True)
            data = coerce_reply(extract_json(fixed), key)
            if data is not None:
                return data
            last = fixed if fixed.strip() else last
        elif code != 0 and not last.strip() and not pure and attempt and not getattr(r, "private", []):
            # opencode упал до ответа модели. Бывает, что в каталоге проекта ломается один из
            # встроенных плагинов opencode; ревьюеру они не нужны — повторяем без них. У opencode 2 флага --pure нет.
            pure = ["--pure"]
    why = reviewer_failure(r, model, events)
    if why:
        raise RuntimeError(why)
    end = last[-2000:] if last.strip() else L("(пусто)", "(empty)")
    raise RuntimeError(L("ревьюер не вернул валидный JSON. Конец вывода:\n",
                         "the reviewer did not return valid JSON. The end of the output:\n") + end
                       + (f"\nstderr opencode: {err[-800:]}" if err else ""))


SEVERITY = {"blocking": "blocking", "nit": "nit", "minor": "nit"}


def thread_verdicts(data: dict) -> list[dict]:
    out = []
    for v in data.get("threads") or []:
        if not isinstance(v, dict):
            continue
        try:
            cid = int(v.get("comment_id"))
        except (TypeError, ValueError):
            continue
        out.append({"comment_id": cid, "accepted": v.get("accepted") is True, "text": str(v.get("text") or "").strip()})
    return out


def normalize(data: dict, truncated: bool) -> tuple[str, list[dict], str]:
    comments = []
    for c in data.get("comments") or []:
        if not isinstance(c, dict):
            continue
        sev = SEVERITY.get(str(c.get("severity") or "").lower(), "blocking")  # fail-closed
        try:
            line = int(c["line"]) if c.get("line") is not None else None
        except (TypeError, ValueError):
            line = None
        text = str(c.get("text", "")).strip()
        if text:
            comments.append({"severity": sev, "file": str(c.get("file") or ""), "line": line, "text": text})
    if truncated and data.get("diff_fully_read") is not True:
        comments.append({"severity": "blocking", "file": "", "line": None,
                         "text": L("Дифф большой, а ревьюер не подтвердил, что прочитал его целиком. "
                                   "Разбейте изменения или повторите раунд.",
                                   "The diff is large, and the reviewer did not confirm that it read all of it. "
                                   "Split the changes or run the round again.")})
    # nit тоже исправляется: одобрение — только когда замечаний нет совсем
    verdict = "changes" if comments else "approve"
    return verdict, comments, str(data.get("summary", "")).strip()


def format_body(rnd: int, max_rounds: int, verdict: str, summary: str, off_diff: list[dict], inline_count: int) -> str:
    left = inline_count or off_diff
    head = (L("❌ требуются исправления", "❌ changes needed") if verdict != "approve" else
            L("✅ одобрено, оставшиеся замечания необязательны", "✅ approved, the remaining findings are optional") if left
            else L("✅ замечаний нет", "✅ no findings"))
    parts = [REVIEW_MARKER, L(f"**AI-ревью, раунд {rnd}/{max_rounds}**: {head}", f"**AI review, round {rnd}/{max_rounds}**: {head}"), ""]
    if summary:
        parts += [summary, ""]
    if inline_count:
        parts += [L(f"Замечаний в тредах к коду: {inline_count}.", f"Findings in code threads: {inline_count}."), ""]
    for title, sev in (("Blocking", "blocking"), ("Nit", "nit")):
        group = [c for c in off_diff if c["severity"] == sev]
        if group:
            parts.append(L(f"### {title} (вне файлов PR)", f"### {title} (outside the PR files)"))
            for i, c in enumerate(group, 1):
                where = f"`{c['file']}:{c['line']}` " if c["file"] and c["line"] else f"`{c['file']}` " if c["file"] else ""
                parts.append(f"{i}. {where}{c['text']}")
            parts.append("")
    return "\n".join(parts)


def review_event(identity: str, verdict: str) -> str:
    # От своего аккаунта GitHub не принимает ни APPROVE, ни REQUEST_CHANGES на собственный PR;
    # вердикт тогда несёт текст ревью, а мерж включает сам review.py.
    if identity == "self":
        return "COMMENT"
    return "APPROVE" if verdict == "approve" else "REQUEST_CHANGES"


def file_comment(r: Runner, pr: int, head_sha: str, c: dict, tmp: Path) -> int | None:
    """Замечание к строке, которой нет в диффе. К такой строке GitHub комментарий не привязывает, но
    привязывает к файлу целиком (subject_type: file), если файл есть в PR. У замечания появляется свой
    тред: исполнитель отвечает в нём, ревьюер принимает ответ. → id комментария или None, если GitHub отказал."""
    where = (L(f"строка {c['line']}, вне диффа", f"line {c['line']}, outside the diff") if c["line"]
             else L("вне диффа", "outside the diff"))
    p = tmp / f"file-comment-{len(list(tmp.glob('file-comment-*.json')))}.json"
    p.write_text(json.dumps({"commit_id": head_sha, "path": c["file"], "subject_type": "file",
                             "body": f"**{c['severity']}**: ({where}) {c['text']}"}, ensure_ascii=False), encoding="utf-8")
    res = r.gh_run("api", "--method", "POST", f"repos/{r.repo}/pulls/{pr}/comments", "--input", str(p), check=False)
    if res.returncode != 0:
        return None
    try:
        return int((json.loads(res.stdout or "{}") or {}).get("id") or 0) or None
    except (ValueError, TypeError):
        return None


def publish(r: Runner, pr: int, head_sha: str, verdict: str, rnd: int, max_rounds: int,
            summary: str, comments: list[dict], lines: dict[str, set[int]], tmp: Path,
            identity: str = "bot") -> list[dict]:
    """Опубликовать раунд ревью. Замечание к строке диффа — строчный комментарий; к другой строке файла из
    PR — комментарий к файлу целиком; к файлу, которого в PR нет, — пункт списка в тексте ревью: привязать
    его GitHub не к чему."""
    inline, in_file, off = [], [], []
    for c in comments:
        if c["file"] in lines and c["line"] in lines[c["file"]]:
            inline.append(c)
        elif c["file"] in lines:
            in_file.append(c)
        else:
            off.append(c)
    # Комментарии к файлам — до самого ревью: какой GitHub не принял, тот успеет попасть в список в его тексте.
    filed = []
    for c in in_file:
        cid = file_comment(r, pr, head_sha, c, tmp)
        if cid:
            filed.append({**c, "comment_id": cid})
        else:
            off.append(c)
    payload = {
        "commit_id": head_sha,
        "event": review_event(identity, verdict),
        "body": format_body(rnd, max_rounds, verdict, summary, off, len(inline) + len(filed)),
        "comments": [{"path": c["file"], "line": c["line"], "side": "RIGHT",
                      "body": f"**{c['severity']}**: {c['text']}"}
                     for c in inline],
    }
    p = tmp / "review.json"
    p.write_text(json.dumps(payload, ensure_ascii=False), encoding="utf-8")
    res = json.loads(r.gh_run("api", "--method", "POST", f"repos/{r.repo}/pulls/{pr}/reviews",
                              "--input", str(p)).stdout or "{}")
    posted: list[dict] = []
    if inline and res.get("id"):
        posted = json.loads(r.gh_run("api", f"repos/{r.repo}/pulls/{pr}/reviews/{res['id']}/comments").stdout or "[]")
        posted = sorted(posted, key=lambda x: x.get("id", 0))
    # Замечание остаётся в ответе исполнителю и тогда, когда GitHub не вернул номер его комментария: без
    # номера на него отвечают общим комментарием, а без самого замечания его не исправят вовсе.
    ids = [{**c, "comment_id": posted[i].get("id") if i < len(posted) else None} for i, c in enumerate(inline)]
    return ids + filed + [{**c, "comment_id": None} for c in off]


def ci_required(cfg: dict, cwd: Path) -> bool:
    """Обязательны ли проверки CI на PR: require_ci true/false, auto — если в репозитории есть workflow."""
    v = cfg.get("require_ci", "auto")
    if isinstance(v, bool):
        return v
    if str(v).lower() in ("true", "false"):
        return str(v).lower() == "true"
    wf = cwd / ".github" / "workflows"
    return wf.is_dir() and any(wf.glob("*.y*ml"))


def read_checks(r: Runner, pr: int) -> list[dict]:
    proc = r.gh_run("pr", "checks", str(pr), "--json", "name,state,bucket,link,workflow", check=False)
    text = (proc.stdout or "").strip()
    if not text.startswith("["):
        if "no checks" in ((proc.stderr or "") + (proc.stdout or "")).lower():
            return []
        raise RuntimeError("gh pr checks: " + (proc.stderr or proc.stdout).strip()[:300])
    return json.loads(text)


def real_checks(checks: list[dict]) -> list[dict]:
    """Проверки, по которым можно судить о коде. Задание, пропущенное условием `if` в workflow (например,
    «не собирать черновик»), ничего не проверяло. Считать его пройденным нельзя: у PR, который только что
    вышел из черновика, на коммите ещё висят одни пропуски, пока GitHub не создал настоящую сборку, — и ревью
    с мержем прошли бы без CI. Одни пропуски — то же, что «проверок нет»."""
    return [c for c in checks if c.get("bucket") != "skipping"]


CI_POLL_SECONDS = 15  # как часто перечитываются проверки CI, пока они идут
CI_READ_FAILURES = 5  # столько чтений проверок подряд может не удаться, прежде чем ревью сдастся


def pending_checks(checks: list[dict]) -> bool:
    return any(c.get("bucket") == "pending" for c in checks)


def checks_appear(r: Runner, pr: int, required: bool = False, appear_seconds: float = 0, sleep=None) -> list[dict]:
    """Проверки CI на коммите PR. После push их какое-то время нет: GitHub создаёт запуск не сразу, под
    нагрузкой — через несколько минут. Если проверки обязательны, ждём их появления appear_seconds."""
    deadline = time.time() + appear_seconds
    checks = real_checks(read_checks(r, pr))
    while not checks and required and time.time() < deadline:
        set_phase("ci_appear")
        (sleep or time.sleep)(15)
        checks = real_checks(read_checks(r, pr))
    return checks


def checks_finish(r: Runner, pr: int, timeout_min: float, checks: list[dict], sleep=None,
                  phase=None) -> tuple[str, list[dict]]:
    """Дождаться конца проверок, которые уже появились. → (pass | fail | pending | none, упавшие проверки).
    «Проверок нет» — не «прошло», а отдельный исход none; pending — не кончились за timeout_min.
    Проверки перечитываются раз в CI_POLL_SECONDS. `gh pr checks --watch` здесь не годится: он выходит и раньше
    конца проверок (так «CI не завершился за 45 мин» приходило через пять минут ожидания), а запущенный из
    фонового потока пережил бы сам `aiflow review`. phase — куда сообщить фазу для панели: фоновое ожидание
    её не пишет, фазу тогда ведёт ревьюер."""
    if checks:
        (phase or set_phase)("ci")
        until = time.time() + timeout_min * 60
        failures = 0
        # пустой список посреди ожидания — новый коммит в PR, его проверок GitHub ещё не создал: тоже ждём
        while (not checks or pending_checks(checks)) and time.time() < until:
            (sleep or time.sleep)(CI_POLL_SECONDS)
            try:
                checks = real_checks(read_checks(r, pr))
                failures = 0
            except (RuntimeError, subprocess.TimeoutExpired, json.JSONDecodeError):
                failures += 1  # GitHub не ответил: одно неудачное чтение из сорока — не причина бросать ревью
                if failures >= CI_READ_FAILURES:
                    raise
    if not checks:
        return "none", []
    if pending_checks(checks):
        return "pending", checks
    failed = [c for c in checks if c.get("bucket") in ("fail", "cancel")]
    return ("fail" if failed else "pass"), failed


KICK_MESSAGE = "Start CI again: GitHub created no build for the PR"


def kick_ci(r: Runner, pr: int, head: str) -> str | None:
    """Пустой коммит поверх головы PR (через API GitHub): событие synchronize, и GitHub создаёт сборку заново.
    Так было: во время сбоя GitHub Actions на открытие PR не пришло ни одной сборки, и после сбоя GitHub её так
    и не создал — задача ушла к человеку с «проверки CI не появились». Локальная ветка сдвигается на этот коммит,
    если стоит на прежней голове: дерево то же, рабочая копия не меняется. → новая голова PR или None."""
    try:
        branch = r.gh_json("pr", "view", str(pr), "--json", "headRefName").get("headRefName")
        tree = r.gh_json("api", f"repos/{r.repo}/git/commits/{head}").get("tree", {}).get("sha")
        if not branch or not tree:
            return None
        new = r.gh_json("api", "--method", "POST", f"repos/{r.repo}/git/commits", "-f", f"message={KICK_MESSAGE}",
                        "-f", f"tree={tree}", "-f", f"parents[]={head}").get("sha")
        if not new:
            return None
        r.gh_run("api", "--method", "PATCH", f"repos/{r.repo}/git/refs/heads/{branch}", "-f", f"sha={new}",
                 "-F", "force=false")
    except (RuntimeError, ValueError, AttributeError, subprocess.TimeoutExpired):
        return None
    try:
        if r.run(["git", "fetch", "-q", "origin", branch], env=r.plain_env, check=False).returncode == 0:
            r.run(["git", "update-ref", f"refs/heads/{branch}", new, head], env=r.plain_env, check=False)
    except (OSError, subprocess.TimeoutExpired):
        pass  # исполнитель подтянет коммит сам, если его push не пройдёт
    return new


def wait_checks(r: Runner, pr: int, timeout_min: float, required: bool = False, appear_seconds: float = 0,
                sleep=None) -> tuple[str, list[dict]]:
    """Дождаться появления проверок CI и их конца."""
    return checks_finish(r, pr, timeout_min, checks_appear(r, pr, required, appear_seconds, sleep), sleep)


class WatchStopped(Exception):
    """Фоновое ожидание CI остановлено: раунд закончился раньше него."""


class CiWatch:
    """Ожидание конца CI в фоновом потоке — пока работает ревьюер. Ревьюер читает дифф 8–10 минут, сборка идёт
    5–10: по очереди это вдвое дольше, чем сразу. Итог ревьюера публикуется, только если CI зелёный; иначе
    раунд кончается так же, как если бы ревьюера не запускали."""

    def __init__(self, r: Runner, pr: int, timeout_min: float, checks: list[dict], bad):
        self.state: str | None = None
        self.failed: list[dict] = []
        self.error: BaseException | None = None
        self.bad = bad  # исход CI, с которым ответ ревьюера не нужен
        self.done = threading.Event()
        self._stop = threading.Event()
        self._args = (r, pr, timeout_min, checks)
        threading.Thread(target=self._run, daemon=True).start()

    def _sleep(self, seconds: float) -> None:
        if self._stop.wait(seconds):
            raise WatchStopped()

    def _run(self) -> None:
        try:
            self.state, self.failed = checks_finish(*self._args, sleep=self._sleep, phase=lambda _phase: None)
        except BaseException as e:  # ошибку чтения проверок поднимет result() — в основном потоке
            self.error = e
        finally:
            self.done.set()

    def red(self) -> bool:
        """CI уже кончился, и не зелёным: ждать ответа ревьюера незачем."""
        return self.done.is_set() and (self.error is not None or self.bad(self.state))

    def result(self) -> tuple[str, list[dict]]:
        self.done.wait()
        if self.error is not None:
            raise self.error
        return self.state or "none", self.failed

    def stop(self) -> None:
        self._stop.set()


def ci_infra(r: Runner, failed: list[dict]) -> dict[str, dict]:
    """Упавшие сборки, где код ни при чём: у каждого упавшего задания нет ни одного упавшего шага (раннер пропал
    или потерял связь). → {id сборки: {"text": описание, "jobs": [имена заданий]}}; пусто, если хоть одна сборка
    упала на шаге. Так было: пропала сеть на сервере с раннерами, и исполнителя будили «чинить» CI, который упал
    без единого шага."""
    out: dict[str, dict] = {}
    for c in failed:
        m = re.search(r"/actions/runs/(\d+)", c.get("link") or "")
        if not m:
            return {}
        if m.group(1) in out:
            continue
        p = r.gh_run("api", f"repos/{{owner}}/{{repo}}/actions/runs/{m.group(1)}/jobs", "--jq",
                     '[.jobs[] | select(.conclusion == "failure" or .conclusion == "cancelled") | '
                     '{name, runner: .runner_name, failed: [.steps[]? | select(.conclusion == "failure") | .name]}]',
                     check=False, timeout=60)
        try:
            jobs = json.loads(p.stdout or "[]") if p.returncode == 0 else []
        except ValueError:
            jobs = []
        if not jobs or any(j.get("failed") for j in jobs):
            return {}
        runners = ", ".join(sorted({str(j["runner"]) for j in jobs if j.get("runner")}))
        names = [str(j.get("name")) for j in jobs]
        out[m.group(1)] = {"text": ", ".join(names) + (f" ({runners})" if runners else ""), "jobs": names}
    return out


# перезапусков одного задания на весь проект (запись aiflow.infra_reruns): потом это уже не разовый сбой раннера,
# а повод звать человека
CI_INFRA_RERUNS = aiflow.CI_INFRA_RERUNS


def forget_passed_jobs(r: Runner, root: Path, pr: int) -> None:
    """CI раунда зелёный: прошедшие задания уходят из записи перезапусков. Запись целиком из PR не чистится:
    в ней и задания базовой ветки, и других PR."""
    if not aiflow.infra_reruns(root):
        return
    try:
        passed = [str(c.get("name")) for c in read_checks(r, pr) if c.get("bucket") == "pass"]
    except (RuntimeError, subprocess.TimeoutExpired, ValueError):
        return  # прочитать не удалось: уберём в следующий зелёный раунд
    aiflow.forget_infra_reruns(root, passed)


def failed_logs(r: Runner, failed: list[dict], budget: int = 3000) -> str:
    out = []
    seen = set()
    for c in failed:
        m = re.search(r"/actions/runs/(\d+)", c.get("link") or "")
        if not m or m.group(1) in seen:
            continue
        seen.add(m.group(1))
        p = r.gh_run("run", "view", m.group(1), "--log-failed", check=False, timeout=120)
        out.append(f"## {c.get('workflow') or ''} / {c.get('name')}\n" + (p.stdout or p.stderr or "")[-budget:])
    text = "\n\n".join(out)
    return text[-budget:]


def pr_conflicting(r: Runner, pr: int) -> bool:
    """PR в конфликте с базовой веткой (mergeable: CONFLICTING). UNKNOWN — GitHub ещё считает: не конфликт."""
    return r.gh_json("pr", "view", str(pr), "--json", "mergeable").get("mergeable") == "CONFLICTING"


def try_merge(r: Runner, pr: int, head: str | None = None) -> str:
    """Смержить PR. head — проверенный коммит: если в ветке уже другой, GitHub мерж отклонит."""
    pin = ["--match-head-commit", head] if head else []
    if pr_conflicting(r, pr):
        return "conflict"
    if r.gh_run("pr", "merge", str(pr), "--auto", "--squash", *pin, check=False).returncode == 0:
        return "auto_merge_enabled"
    direct = r.gh_run("pr", "merge", str(pr), "--squash", *pin, check=False)
    if direct.returncode == 0:
        return "merged"
    if pr_conflicting(r, pr):
        return "conflict"
    raise RuntimeError(L("не удалось смержить: ", "could not merge: ") + (direct.stderr or "").strip()[:300])


def behind_base(r: Runner, base: str, head: str) -> int:
    """На сколько коммитов ветка PR отстаёт от базовой. Отстаёт — CI и ревью видели не то, что получится
    после мержа: сначала rebase."""
    out = r.gh_run("api", f"repos/{r.repo}/compare/{base}...{head}", "--jq", ".behind_by").stdout.strip()
    return int(out or 0)


def patch_id(r: Runner, diff: str) -> str | None:
    """Отпечаток диффа, не зависящий от номеров строк и базового коммита (git patch-id --stable)."""
    git = shutil.which("git")
    if not git or not diff.strip():
        return None
    proc = r.run([git, "patch-id", "--stable"], env=r.plain_env, check=False, input=diff)
    parts = (proc.stdout or "").split()
    return parts[0] if proc.returncode == 0 and parts else None


def no_plan(task: dict | None) -> bool:
    """Задача шла без плана: её поручил или сделал сам планировщик (либо trivial вручную)."""
    return bool(task) and (aiflow.is_direct(task) or bool(task.get("self_executed")))


def user_message_section(task: dict | None) -> str:
    """Слова пользователя целиком, если координатор пересказал их в text: то, что выпало из text, тоже задача."""
    said = str((task or {}).get("user_message") or "").strip()
    if not said:
        return ""
    return ("\n## The user's own message, as written\n\nThe text above is the coordinator's wording of it. A request "
            "that is here and not in the text is a part of the task too.\n\n" + said + "\n")


def task_contract(task: dict | None) -> str:
    """Для задачи без плана контракт — её текст и указания планировщика: в PR их нет."""
    if not no_plan(task):
        return ""
    out = ("# Task without a plan\n\nThe PR description has no plan: the contract is the task text below. Check that "
           "the changes do exactly this and nothing more.\n\n" + str(task.get("text") or "").strip() + "\n"
           + user_message_section(task))
    brief = str(task.get("brief") or "").strip()
    if brief:
        out += "\n## The planner's instructions for the worker\n\n" + brief + "\n"
    return out


def final_verdict(verdict: str, comments: list[dict], still_open: list[dict], rnd: int, max_rounds: int,
                  nit_rounds: int) -> str:
    """Итог раунда. Открытые треды блокируют всегда. Одни nit блокируют только первые nit_rounds раундов
    (и никогда — последний): дальше они остаются в PR необязательными."""
    if still_open:
        return "changes"
    if verdict == "changes" and not any(c["severity"] == "blocking" for c in comments) \
            and rnd > min(max(0, nit_rounds), max_rounds - 1):
        return "approve"
    return verdict


def bump_streak(root: Path, tid: str, status: str, key: str = "") -> int:
    """Сколько раз подряд раунд заканчивается одним и тем же (ci_failed; human_input по тому же
    комментарию). Счётчик ведёт код: такие исходы не тратят раунд ревью и иначе не ограничены."""
    path = aiflow.state_dir(root) / tid / "review_state.json"
    st = aiflow.read_json(path, {}) or {}
    n = int(st.get("n") or 0) + 1 if (st.get("status"), st.get("key")) == (status, key) else 1
    aiflow.write_json(path, {"status": status, "key": key, "n": n})
    return n


def clear_streak(root: Path, tid: str) -> None:
    (aiflow.state_dir(root) / tid / "review_state.json").unlink(missing_ok=True)


def pause_message(reasons: list[str]) -> str:
    return (f"the aiflow queue is paused ({', '.join(reasons)}): the review and the merge wait. End your turn with "
            "one line. aiflow wakes you when the queue continues")


def task_held(store: "aiflow.Store", task: dict | None) -> bool:
    """Задача на паузе (флаг hold): мержить её нельзя. Читаем свежий файл задачи: пауза могла встать за время ревью."""
    fresh = store.task(task["id"]) if task else None
    return bool((fresh or task or {}).get("hold"))


def hold_message() -> str:
    return ("the task is on hold (paused by the user): the merge is postponed and auto-merge is off. End your turn "
            "with one line. aiflow wakes you when the task is resumed")


# ------------------------------------------------------------------ main

PLAN_REVIEW_MARKER = "<!-- aiflow:plan-review -->"  # начинается с «<!-- aiflow»: очередь не считает его комментарием человека
PLAN_SEVERITIES = ("blocking", "question", "nit")


def plan_brief(n: int, pr: dict, base: str, task: dict | None, others: list[dict]) -> str:
    """Задание ревьюеру плана: план и код он читает сам, здесь — текст задачи и соседние задачи."""
    out = (f"# Plan in PR #{n}: {pr.get('title', '')}\n\nBase branch: {base}. The current directory is the repository. "
           f"The PR has no code changes yet: it carries only the plan. Read the plan: `gh pr view {n}`. Then read "
           "the repository files that the plan names, to check its statements about the code.\n")
    text = str((task or {}).get("text") or "").strip()
    if text:
        out += "\n# Task text (what the user asked for)\n\n" + text + "\n" + user_message_section(task)
    amend = format_amendments(task)
    if amend:
        out += "\n" + amend
    if others:
        out += ("\n# Other tasks in work\n\nA plan that changes the same area as one of them needs a note in "
                "\"Risks and overlaps\".\n\n" + "\n".join(f"- {o['id']}: {o.get('title', '')}" for o in others) + "\n")
    return out


def normalize_plan(data: dict) -> tuple[list[dict], str]:
    """Замечания ревьюера плана. Неизвестная серьёзность считается blocking: планировщик на неё ответит."""
    findings = []
    for f in data.get("findings") or []:
        if not isinstance(f, dict) or not str(f.get("text") or "").strip():
            continue
        sev = str(f.get("severity") or "").strip().lower()
        findings.append({"severity": sev if sev in PLAN_SEVERITIES else "blocking",
                         "section": str(f.get("section") or "").strip(), "text": str(f["text"]).strip()})
    return findings, str(data.get("summary") or "").strip()


def format_plan_findings(findings: list[dict]) -> str:
    return "\n".join(f"{i}. [{f['severity']}]" + (f" ({f['section']})" if f["section"] else "") + f" {f['text']}"
                     for i, f in enumerate(findings, 1))


def format_plan_body(findings: list[dict], summary: str) -> str:
    head = L("замечаний нет", "no findings") if not findings else L(f"замечаний: {len(findings)}", f"findings: {len(findings)}")
    parts = [PLAN_REVIEW_MARKER, L(f"**AI-ревью плана**: {head}", f"**AI plan review**: {head}"), ""]
    if summary:
        parts += [summary, ""]
    if findings:
        parts += [format_plan_findings(findings), "",
                  L("Замечания советующие: планировщик ответит на каждое, решение об одобрении плана — за вами.",
                    "The findings are advice: the planner answers each one, and you decide whether to approve the plan.")]
    return "\n".join(parts)


def plan_main(argv: list[str] | None = None) -> int:
    """Ревью плана до того, как его увидит пользователь (`aiflow review-plan --pr N`, запускает очередь).
    Итог — в .aiflow/<id>/plan-review.json и комментарием в PR. Ничего не блокирует: сбой — тоже итог."""
    try:
        sys.stdout.reconfigure(encoding="utf-8")  # type: ignore[attr-defined]
    except Exception:
        pass
    ap = argparse.ArgumentParser(description=L("AI-ревью плана в pull request'е", "AI review of the plan in a pull request"))
    ap.add_argument("--pr", type=int, required=True)
    args = ap.parse_args(argv)
    CTX["pr"] = args.pr
    try:
        root = aiflow.repo_root()
    except aiflow.AiflowError as e:
        sys.stdout.write(json.dumps({"status": "error", "message": str(e)}, ensure_ascii=False) + "\n")
        return 1
    CTX["root"] = root
    store = aiflow.Store(root)
    cfg = store.config()
    CTX["task"] = task = find_task(root, args.pr)

    def done(status: str, **data) -> int:
        out = {"at": aiflow.iso(), "pr": args.pr, "status": status, **data}
        set_phase(None)
        if task:
            try:
                aiflow.write_json(store.plan_review_path(task["id"]), out)
            except OSError as e:
                out["write_error"] = str(e)
        sys.stdout.write(json.dumps(out, ensure_ascii=False, indent=2) + "\n")
        return 0 if status != "error" else 1

    gh, oc = shutil.which("gh"), aiflow.opencode_exe()
    if not gh or not oc:
        return done("error", message=L("нужны gh и opencode", "gh and opencode are needed"))
    r = Runner(gh, oc, None, work_top())
    tmp = Path(tempfile.mkdtemp(prefix="aiflow-plan-review-"))
    try:
        pr = r.gh_json("pr", "view", str(args.pr), "--json", "state,title")
        if pr.get("state") != "OPEN":
            return done("error", message=L(f"PR #{args.pr} не открыт: {pr.get('state')}", f"PR #{args.pr} is not open: {pr.get('state')}"))
        tid = task["id"] if task else None
        others = [o for o in store.tasks() if o["id"] != tid and o.get("state") not in aiflow.TERMINAL
                  and o.get("kind") not in aiflow.TALK_KINDS]
        brief = plan_brief(args.pr, pr, cfg["base_branch"], task, others)
        data = call_reviewer(r, args.pr, 1, 1, cfg.get("reviewer_model") or "", brief, tmp,
                             idle_minutes=float(cfg.get("reviewer_idle_minutes") or 5), plan=True)
        findings, summary = normalize_plan(data)
        body = tmp / "plan-review.md"
        body.write_text(format_plan_body(findings, summary), encoding="utf-8")
        posted = r.gh_run("pr", "comment", str(args.pr), "--body-file", str(body), check=False).returncode == 0
        return done("findings" if findings else "ok", summary=summary, findings=findings, posted=posted,
                    session=CTX.get("reviewer_session"))
    except Exception as e:  # сбой ревью плана не должен держать задачу: очередь покажет план пользователю
        return done("error", message=str(e)[:600])
    finally:
        shutil.rmtree(tmp, ignore_errors=True)


def main(argv: list[str] | None = None) -> int:
    try:
        sys.stdout.reconfigure(encoding="utf-8")  # type: ignore[attr-defined]
    except Exception:
        pass
    ap = argparse.ArgumentParser(description=L("Один раунд AI-ревью pull request'а", "One AI review round of a pull request"))
    ap.add_argument("--pr", type=int, required=True)
    args = ap.parse_args(argv)
    CTX["pr"] = args.pr

    try:
        root = aiflow.repo_root()
    except aiflow.AiflowError as e:
        finish("error", 1, message=str(e))
    CTX["root"] = root
    store = aiflow.Store(root)
    cfg = store.config()
    CTX["task"] = task = find_task(root, args.pr)
    # extra_rounds — раунды, которые человек дал кнопкой «Повторить» после исчерпанного лимита
    max_rounds = int(cfg["max_rounds"]) + int((task or {}).get("extra_rounds") or 0)

    gh, oc = shutil.which("gh"), aiflow.opencode_exe()
    if not gh or not oc:
        finish("error", 1, message=L("нужны gh и opencode", "gh and opencode are needed"))
    identity = cfg.get("review_identity") or "self"
    if identity not in IDENTITIES:
        finish("error", 1, message=L(f"review_identity в .aiflow/config.json: {identity!r}, ожидается self или bot",
                                      f"review_identity in .aiflow/config.json: {identity!r}, self or bot is expected"))
    r = Runner(gh, oc, load_token() if identity == "bot" else None, work_top())
    tmp = Path(tempfile.mkdtemp(prefix="aiflow-review-"))
    watch: CiWatch | None = None  # ожидание CI в фоне, пока работает ревьюер
    try:
        login = r.gh_run("api", "user", "--jq", ".login").stdout.strip()
        pr = r.gh_json("pr", "view", str(args.pr), "--json", "state,title,body,comments,headRefOid,author")
        if pr.get("state") != "OPEN":
            finish("already_closed", state=pr.get("state"))
        if identity == "bot" and (pr.get("author") or {}).get("login") == login:
            finish("error", 1, message=L("PR создан ботом — бот не может его одобрить. "
                                         "Создавайте PR своим аккаунтом или переключите review_identity на self",
                                         "the PR is created by the bot, and the bot cannot approve it. "
                                         "Create PRs with your account or switch review_identity to self"))

        tid = task["id"] if task else None

        def needs_human_label() -> None:
            label = cfg["labels"]["needs_human"]
            r.gh_run("label", "create", label, "--color", "D93F0B", "--force", check=False)
            r.gh_run("pr", "edit", str(args.pr), "--add-label", label, check=False)

        # очередь на паузе (вручную, красная базовая ветка, лимит): ни ревью, ни мержа. Задачу, которая чинит
        # красную ветку, эта пауза не останавливает
        reasons = aiflow.blocking_pauses(store.queue().get("pauses"), task)
        if reasons:
            finish("paused", reasons=reasons, message=pause_message(reasons))

        reviews = bot_reviews(r, args.pr, login)
        done = len(reviews)
        head = pr.get("headRefOid")
        diff, files, local_diff = pr_diff(r, args.pr, cfg["base_branch"], head)
        lines = diff_lines(diff)

        # тот же дифф, что ревьюер уже одобрил (после rebase на ушедшую вперёд базу): второй раз не ревьюим
        pid = patch_id(r, diff)
        approved_file = store.approved_path(tid) if tid else None
        reuse = bool(pid and approved_file and (aiflow.read_json(approved_file, {}) or {}).get("patch_id") == pid)
        if approved_file and not reuse:
            approved_file.unlink(missing_ok=True)

        if done >= max_rounds and not reuse:
            needs_human_label()
            finish("limit_reached", rounds_done=done, max_rounds=max_rounds,
                   message=L("лимит раундов исчерпан, PR помечен needs-human",
                             "the review round limit is used up, the PR is labeled needs-human"))
        rnd = CTX["round"] = done if reuse else done + 1

        # комментарии и дополнения человека, на которые worker ещё не ответил
        comments = pr.get("comments") or []
        floor = (task or {}).get("comments_floor")
        human = human_comments(comments, reviews, floor, task)
        if human:
            CTX["round"] = done
            if tid and bump_streak(root, tid, "human_input", str(human[-1].get("at") or "")) > HUMAN_INPUT_REPEATS:
                finish("error", 1, message=L("комментарий человека возвращается исполнителю уже "
                                             f"{HUMAN_INPUT_REPEATS} раза, а ответа с <!-- ai-review-reply --> нет",
                                             f"the human comment went back to the worker {HUMAN_INPUT_REPEATS} times, "
                                             "and there is no reply with <!-- ai-review-reply -->"))
            finish("human_input", comments=human,
                   message="do what the human comments ask, reply with a comment that starts with <!-- ai-review-reply --> "
                           "and run the review again")

        required = ci_required(cfg, r.cwd)
        appear = float(cfg.get("ci_appear_minutes", 10) or 0)
        ci_timeout = float(cfg["ci_timeout_minutes"])

        def ci_bad(state: str | None) -> bool:
            return state in ("fail", "pending") or (state == "none" and required)

        def ci_gate(state: str, failed: list[dict]) -> None:
            """Исход CI. Не зелёный — раунд кончается здесь и не расходуется."""
            if state == "none" and required:
                CTX["round"] = done
                finish("no_ci", 1, waited_minutes=appear,
                       message=L(f"за {appear:g} мин после push на PR не появилось ни одной проверки CI, а без неё мержить нельзя "
                                 "(задания, пропущенные условием if, проверками не считаются)",
                                 f"no CI check appeared on the PR in {appear:g} min after the push, and without CI the PR "
                                 "cannot be merged (jobs skipped by an if condition are not checks)"))
            if state == "pending":
                CTX["round"] = done
                # пока ждали, очередь встала (раннеры CI офлайн, ветка покраснела): это не сбой ревью
                reasons = aiflow.blocking_pauses(store.queue().get("pauses"), task)
                if reasons:
                    finish("paused", reasons=reasons, message=pause_message(reasons))
                finish("error", 1, message=L(f"CI не завершился за {cfg['ci_timeout_minutes']} мин",
                                              f"CI did not finish in {cfg['ci_timeout_minutes']} min"))
            if state == "fail":
                CTX["round"] = done
                names = [c.get("name") for c in failed]
                # Сбой раннера — не вина кода: ни счёта ci_failed, ни исполнителя. Перезапуски считает запись на
                # проект: так было, что счётчик по задаче сбрасывался исходом ci_failed и до предела не доходил
                infra = ci_infra(r, failed)
                if infra:
                    jobs = sorted({j for v in infra.values() for j in v["jobs"]})
                    spent = aiflow.exhausted_infra_jobs(aiflow.infra_reruns(root), jobs, CI_INFRA_RERUNS)
                    if spent:
                        needs_human_label()
                        what = ", ".join(spent)
                        finish("limit_reached", failed=names, jobs=spent,
                               message=L(f"CI: задания {what} упали без единого упавшего шага и после "
                                         f"{CI_INFRA_RERUNS} перезапусков — раннер для них не приходит. Больше не "
                                         "перезапускаю, PR помечен needs-human: поднимите раннер или уберите задание "
                                         "из workflow",
                                         f"CI: the jobs {what} failed without a failed step after {CI_INFRA_RERUNS} "
                                         "reruns too: no runner comes for them. I do not rerun them again, the PR is "
                                         "labeled needs-human: bring the runner back or remove the job from the "
                                         "workflow"))
                    for run_id in infra:
                        r.gh_run("run", "rerun", run_id, "--failed", check=False)
                    url = next((str(c.get("link")) for c in failed if c.get("link")), "")
                    aiflow.bump_infra_reruns(root, jobs, url)
                    what = "; ".join(v["text"] for v in infra.values())
                    finish("ci_rerun", failed=names,
                           message=L(f"CI упал не из-за кода — задания без единого упавшего шага: {what}. Упавшие "
                                     "задания перезапущены; ревью повторится само",
                                     f"CI failed not because of the code: jobs without a failed step: {what}. The "
                                     "failed jobs were rerun; the review runs again by itself"))
                limit = int(cfg.get("max_ci_fixes") or 0)
                if tid and limit and bump_streak(root, tid, "ci_failed") > limit:
                    needs_human_label()
                    finish("limit_reached", failed=names,
                           message=L(f"CI красный {limit} раз подряд: починить не удаётся, PR помечен needs-human",
                                     f"CI failed {limit} times in a row: it cannot be fixed, the PR is labeled needs-human"))
                finish("ci_failed", failed=names, logs=failed_logs(r, failed))
            if state == "pass":
                forget_passed_jobs(r, root, args.pr)
            if tid:
                clear_streak(root, tid)

        allowed = (task or {}).get("allowed_protected_paths") or []
        viol = [f for f in files if aiflow.path_matches(f, cfg["protected_paths"]) and not aiflow.path_matches(f, allowed)]

        # CI. Появления проверок ждём до ревьюера: без них мержа не будет, и ревьюер работал бы зря. Конца — вместе
        # с ревьюером, если он нужен: сборка и чтение диффа занимают по 5–10 минут, и по очереди это вдвое дольше.
        if pr_conflicting(r, args.pr):
            # Для PR в конфликте с базовой веткой GitHub не запускает workflow pull_request: проверки не появятся.
            # Так было: очередь ждала их 10 минут, слала пустой коммит и звала человека «CI не появился».
            CTX["round"] = done
            finish("merge_conflict", message="there is a conflict with the base branch, and GitHub runs no CI for the PR "
                                             "until it is resolved: merge the base branch into the PR branch and resolve "
                                             "it (no rebase, no force push), tests, push and aiflow review again")
        checks = checks_appear(r, args.pr, required, appear * 60)
        if not checks and required and appear and head:
            kicked = kick_ci(r, args.pr, head)  # событие о PR могло потеряться у GitHub: один пустой коммит
            if kicked:
                head = pr["headRefOid"] = kicked
                checks = checks_appear(r, args.pr, required, appear * 60)
        if pending_checks(checks) and cfg.get("review_during_ci", True) and not viol and not reuse:
            watch = CiWatch(r, args.pr, ci_timeout, checks, ci_bad)
        else:
            ci_gate(*checks_finish(r, args.pr, ci_timeout, checks))

        # защищённые пути — без вызова модели
        if viol:
            cs = [{"severity": "blocking", "file": f, "line": None,
                   "text": L("Изменение защищённого пути без явного разрешения в задаче. Откатите или попросите человека "
                             f"разрешить путь: aiflow allow-path {(task or {}).get('id') or '<id>'} '<glob>' (кнопка в панели).",
                             "A change to a protected path without an explicit permission in the task. Revert it or ask a "
                             f"human to allow the path: aiflow allow-path {(task or {}).get('id') or '<id>'} '<glob>' "
                             "(a button in the panel).")} for f in viol]
            posted = publish(r, args.pr, head, "changes", rnd, max_rounds,
                             L("Нарушены защищённые пути.", "Protected paths are changed."), cs, {}, tmp, identity)
            finish("changes_requested", round=rnd, max_rounds=max_rounds, summary=L("защищённые пути", "protected paths"),
                   comments=posted)

        if reuse:
            result = {"round": done, "max_rounds": max_rounds, "comments": [], "open_threads": [], "reused_approval": True,
                      "summary": L("изменения те же, что ревьюер уже одобрил: повторного ревью нет",
                                    "the changes are the same as the reviewer already approved: no second review")}
        else:
            thread_comments = review_comments(r, args.pr)
            history = build_history(reviews, thread_comments, comments)
            pending = open_threads(thread_comments, review_threads(r, args.pr), login) if reviews else []
            truncated = len(diff) > BIG_DIFF_CHARS  # ревьюер должен подтвердить, что дочитал
            fresh_task = store.task(tid) if tid else None
            brief = build_brief(args.pr, pr, cfg["base_branch"], history, truncated, local_diff)
            brief += ("\n" + task_contract(fresh_task) + "\n" + format_amendments(fresh_task) + "\n"
                      + format_open_threads(pending))
            (tmp / "review-brief.md").write_text(brief, encoding="utf-8")  # для разбора, ревьюеру не нужен
            resume = None
            earlier = (earlier_round(r, root, task, args.pr, done, reviews)
                       if cfg.get("reviewer_session", "continue") == "continue" else None)
            if earlier:
                again = followup_brief(args.pr, pr, cfg["base_branch"], rnd, max_rounds, earlier["head"], head or "",
                                       history, truncated)
                resume = (earlier["session"], again + "\n" + format_amendments(fresh_task) + "\n"
                          + format_open_threads(pending))

            set_phase("reviewer", round=rnd)
            data = None
            try:
                data = call_reviewer(r, args.pr, rnd, max_rounds, cfg.get("reviewer_model") or "", brief, tmp,
                                     float(cfg.get("reviewer_idle_minutes", 5) or 0),
                                     float(cfg.get("reviewer_timeout_minutes") or 45),
                                     cancel=watch.red if watch else None, resume=resume)
            except ReviewCancelled:
                pass  # CI кончился не зелёным, пока ревьюер читал: его ответ не нужен
            except (RuntimeError, subprocess.TimeoutExpired):
                if not (watch and watch.red()):
                    raise  # при красном CI сбой ревьюера не важен: исполнителю нужен итог CI
            if watch:
                # ответ ревьюера ещё не опубликован: красный CI заканчивает раунд так, будто ревьюера не было
                if not watch.done.is_set():
                    set_phase("ci", reviewed=True)
                ci_gate(*watch.result())
            if data is None:
                raise RuntimeError(L("ревьюер остановлен, а CI зелёный: повторите aiflow review",
                                      "the reviewer is stopped, and CI is green: run aiflow review again"))
            verdict, cs, summary = normalize(data, truncated)
            still_open = answer_threads(r, args.pr, pending, thread_verdicts(data), tmp) if pending else []
            verdict = final_verdict(verdict, cs, still_open, rnd, max_rounds, int(cfg.get("nit_rounds", 1) or 0))
            if verdict == "approve":
                # пока работал ревьюер, человек мог дописать правку: не одобряем и не мержим мимо неё
                late = human_comments(r.gh_json("pr", "view", str(args.pr), "--json", "comments").get("comments") or [],
                                      reviews, floor, fresh_task or task)
                if late:
                    CTX["round"] = done
                    finish("human_input", comments=late,
                           message="human comments came during the review: do what they ask, reply with a comment "
                                   "that starts with <!-- ai-review-reply --> and run the review again (this did not "
                                   "use a round)")
            posted = publish(r, args.pr, head, verdict, rnd, max_rounds, summary, cs, lines, tmp, identity)
            result = {"round": rnd, "max_rounds": max_rounds, "summary": summary, "comments": posted,
                      "open_threads": [{"comment_id": t["comment_id"], "file": t["path"], "line": t["line"],
                                        "reason": t["reason"]} for t in still_open]}
            if verdict != "approve":
                finish("changes_requested", **result)
            if approved_file and pid:
                aiflow.write_json(approved_file, {"patch_id": pid, "round": rnd, "head": head, "at": aiflow.iso()})

        # Мерж — по одному: под общим lock проверяем паузу и то, что ветка не отстала от базовой.
        set_phase("merge")
        gate = aiflow.FileLock(aiflow.state_dir(root) / "merge.lock")
        if not gate.acquire(wait_seconds=180):
            raise RuntimeError(L("мерж занят другим PR дольше 3 минут", "another PR holds the merge for more than 3 minutes"))
        try:
            reasons = aiflow.blocking_pauses(store.queue().get("pauses"), task)
            if reasons:
                finish("paused", **result, reasons=reasons, message="approved, but " + pause_message(reasons))
            if task_held(store, task):
                finish("paused", **result, reasons=["task_hold"], message="approved, but " + hold_message())
            if behind_base(r, cfg["base_branch"], head) > 0:
                finish("merge_conflict", **result,
                       message="approved, but the base branch moved ahead: git fetch, git merge of the base "
                               "branch (no rebase, no force push), tests, push and aiflow review again. "
                               "The same changes get no second review")
            merge = try_merge(r, args.pr, head)
            if merge == "auto_merge_enabled" and task_held(store, task):
                # человек поставил задачу на паузу, пока шёл мерж: автомерж снимаем, GitHub не должен смержить сам
                r.gh_run("pr", "merge", str(args.pr), "--disable-auto", check=False)
                finish("paused", **result, reasons=["task_hold"], message="approved, but " + hold_message())
        finally:
            gate.release()
        if merge == "conflict":
            finish("merge_conflict", **result, message="approved, but there is a conflict with the base branch: merge the base branch "
                                                      "into the PR branch and resolve it (no rebase, no force push)")
        finish("approved", merge=merge, **result)

    except subprocess.TimeoutExpired as e:
        what = Path(str(e.cmd[0] if isinstance(e.cmd, (list, tuple)) else e.cmd)).stem
        finish("error", 1, message=L(f"{what} не ответил за {int(e.timeout)} с и был остановлен",
                                      f"{what} did not answer in {int(e.timeout)} s and was stopped"))
    except (RuntimeError, json.JSONDecodeError, KeyError, OSError) as e:
        finish("error", 1, message=str(e))  # ReviewerStalled — тоже RuntimeError
    finally:
        if watch:
            watch.stop()
        shutil.rmtree(tmp, ignore_errors=True)
    return 0


if __name__ == "__main__":
    main()
