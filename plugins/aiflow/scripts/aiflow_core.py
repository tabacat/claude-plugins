"""Основа aiflow: версия и пути плагина, состояния задачи, настройки по умолчанию, выбор моделей,
время, запуск процессов, JSON-файлы, проверка живых процессов, шаблоны путей.
"""
from __future__ import annotations

import datetime as dt
import json
import os
import re
import shutil
import subprocess
import time
from pathlib import Path

# Оболочка, из которой запустили aiflow (Git Bash), оставляет в окружении PWD своего каталога. Дочерние
# программы (opencode) верят PWD больше, чем настоящему рабочему каталогу: ревьюер, запущенный службой в
# копии задачи, открывал репозиторий, из которого когда-то подняли службу, и не находил там PR.
for _stale in ("PWD", "OLDPWD"):
    os.environ.pop(_stale, None)

HERE = Path(__file__).resolve().parent
ENTRY = HERE / "aiflow.py"  # вход CLI: его запускают служба, автозапуск и фоновое ревью
PLUGIN_ROOT = HERE.parent
TEMPLATES = PLUGIN_ROOT / "templates"


def _manifest_version(root: Path) -> str:
    try:
        return str(json.loads((root / ".claude-plugin" / "plugin.json").read_text(encoding="utf-8")).get("version") or "")
    except (OSError, ValueError, AttributeError):
        return ""


def in_plugin_cache(root: Path) -> bool:
    """Папка — установка плагина Claude Code: …/plugins/cache/<маркетплейс>/aiflow/<версия>."""
    return len(root.parents) >= 3 and root.parents[2].name == "cache"


def install_rank(root: Path) -> str:
    """Порядок установок плагина: чем больше, тем новее (сравнивать как числа через точку).
    Номер из plugin.json, если он там есть. Без него Claude Code ставит плагин в папку с именем по SHA коммита —
    по имени не понять, какая новее. Тогда порядок — время установки: «0.3.<секунды>», больше любой 0.2.x.
    Время — файла plugin.json, а не папки: в папку старой установки Claude Code потом кладёт .orphaned_at.
    Запуск из репозитория (не из кэша плагинов) — «0.0.0»: он не новее ни одной установки. Всегда X.Y.Z:
    так его требует протокол aiflow-server (plugin_version)."""
    num = _manifest_version(root) or root.name
    if num and all(part.isdigit() for part in num.split(".")):
        return num  # номер из plugin.json или папка установки с номером в имени (так ставились версии до 0.3)
    if not in_plugin_cache(root):
        return "0.0.0"
    try:
        return f"0.3.{int((root / '.claude-plugin' / 'plugin.json').stat().st_mtime)}"
    except OSError:
        return "0.0.0"


# VERSION — для сравнения служб и установок между собой (install_rank); BUILD — что показать человеку:
# номер из plugin.json или SHA коммита (имя папки установки), из репозитория — «dev».
VERSION = install_rank(PLUGIN_ROOT)
BUILD = _manifest_version(PLUGIN_ROOT) or (PLUGIN_ROOT.name if in_plugin_cache(PLUGIN_ROOT) else "dev")


# ---------------------------------------------------------------- interface language

LANGS = ("en", "ru")
_LANG_CACHE: dict = {}


def lang() -> str:
    """Interface language of the panel, notifications, queue events and CLI output: "en" or "ru".
    AIFLOW_LANG overrides; otherwise "lang" in ~/.aiflow/config.json; English by default. The file is
    re-read only when it changes, so the call is cheap."""
    env = os.environ.get("AIFLOW_LANG", "").strip().lower()
    if env in LANGS:
        return env
    path = aiflow_home() / "config.json"
    try:
        st = path.stat()
    except OSError:
        return "en"
    # Time and size of the file: a change from another process is seen on the next call. Within this process
    # the setting is changed through forget_lang(): on some file systems two writes in one tick have one time.
    stamp = (st.st_mtime_ns, st.st_size)
    if _LANG_CACHE.get("path") != str(path) or _LANG_CACHE.get("stamp") != stamp:
        try:
            value = str((json.loads(path.read_text(encoding="utf-8")) or {}).get("lang") or "").lower()
        except (OSError, ValueError, AttributeError):
            value = ""
        _LANG_CACHE.update(path=str(path), stamp=stamp, value=value if value in LANGS else "en")
    return _LANG_CACHE["value"]


def forget_lang() -> None:
    """Drop the cached language after writing the setting."""
    _LANG_CACHE.clear()


def L(ru: str, en: str) -> str:
    """The text in the interface language. Both versions sit side by side at the call site:
    L(f"план готов — PR #{n}", f"plan ready — PR #{n}")."""
    return en if lang() == "en" else ru


class LDict(dict):
    """A dict whose values are (ru, en) pairs: reading a value gives the text in the interface language.
    Module-level tables of texts (stage labels, pause names) stay dicts, and their readers do not change.
    Values that are not pairs are given as they are. To send the table as JSON, use dict(table.items())."""

    def __getitem__(self, key):
        v = super().__getitem__(key)
        return L(*v) if isinstance(v, tuple) and len(v) == 2 else v

    def get(self, key, default=None):
        return self[key] if key in self else default

    def values(self):
        return [self[k] for k in self]

    def items(self):
        return [(k, self[k]) for k in self]


STAGES =["new", "planning", "plan_review", "in_progress", "ready", "in_review", "merged", "done"]
# шаг доски для каждого состояния задачи; done — последний шаг «Готово»: на нём стоит всякая законченная задача
STATION = {"new": 0, "planning": 1, "plan_check": 1, "discussing": 1, "answered": 1, "goal_working": 1, "goal_waiting": 3, "plan_review": 2, "approved": 2,
           "in_progress": 3, "ready": 4, "in_review": 5, "merged": 6, "done": 7}
HISTORY_KEEP = 60  # столько последних переходов хранит задача (защита от роста файла, если стадии зациклятся)


def after_merge_rerun(t: dict, cmds: list[str], index) -> tuple[str, dict]:
    """Повторный запуск after_merge с скрипта index. → (причина отказа или "", новое значение t["after_merge"]).
    Причины: state (задача не смержена или нет команд), busy (запуск ждёт или идёт), index (нет такого скрипта).
    Скрипты до index и успешные после него сохраняют итог, остальные — «ждёт»."""
    am = t.get("after_merge")
    if t.get("state") != "merged" or not am or not cmds:
        return "state", {}
    if not am.get("status"):
        return "busy", {}
    if not isinstance(index, int) or isinstance(index, bool) or not 0 <= index < len(cmds):
        return "index", {}
    stored = am.get("scripts") or []
    scripts = []
    for i, cmd in enumerate(cmds):
        s = stored[i] if i < len(stored) and isinstance(stored[i], dict) and stored[i].get("cmd") == cmd else None
        keep = s is not None and (i < index or (i > index and s.get("status") == "ok"))
        scripts.append(dict(s) if keep else {"cmd": cmd, "status": "wait", "code": None, "at": None, "started": None})
    return "", {"wanted": iso(), "from": index, "scripts": scripts}


def visited_stations(t: dict) -> set[int]:
    """Шаги доски, через которые задача прошла. Хранятся в самой задаче (stations) и от длины истории не
    зависят. У задачи из прежней версии их нет: тогда считаются по истории, а если её начало уже обрезано,
    всё до самого дальнего шага считается пройденным — пропуски там не узнать."""
    if isinstance(t.get("stations"), list):
        return {0, *(int(i) for i in t["stations"])}
    history = t.get("history") or []
    visited = {0}
    for h in history:
        for key in ("from", "to"):
            if h.get(key) in STATION and h[key] != "done":
                visited.add(STATION[h[key]])
    if len(history) >= HISTORY_KEEP:
        visited |= set(range(max(visited) + 1))
    return visited
# approved — план одобрен (или повтор с готовым PR), задача ждёт слот исполнителя
def step_spans(t: dict) -> list[tuple[dt.datetime, dt.datetime, int, bool]]:
    """Отрезки времени задачи по шагам доски: (начало, конец, шаг, ждала ли человека) — по истории переходов.
    «Нужен человек» относится к шагу, на котором задача остановилась. Незаконченный отрезок считается до
    текущего момента. История хранит последние HISTORY_KEEP переходов: у задачи, которая ходила по кругу
    дольше, начало не учитывается."""
    hist = sorted((h for h in t.get("history") or [] if parse_iso(h.get("at"))), key=lambda h: parse_iso(h["at"]))
    out = []
    state, human = None, False
    for i, h in enumerate(hist):
        if h.get("to"):
            human = h["to"] == "needs_human"
            state = h.get("from") if human else h["to"]
        elif h.get("event") == "created":
            state, human = "new", False
        # запись без перехода (задачу разбили на части) состояния не меняет: отрезок продолжается
        start = parse_iso(h["at"])
        end = parse_iso(hist[i + 1]["at"]) if i + 1 < len(hist) else None
        if state not in STATION or state in TERMINAL:
            continue
        out.append((start, end or now(), STATION[state], human))
    return out


def step_finder(t: dict):
    """Функция «время → шаг доски, на котором задача тогда была» (номер строкой, None — вне истории): по ней
    циклы модели раскладываются по шагам."""
    spans = step_spans(t)

    def step(at: str | None) -> str | None:
        when = parse_iso(at)
        if when is None:
            return None
        return next((str(i) for start, end, i, _ in spans if start <= when < end), None)
    return step


SIDE_STATES = ["needs_human", "cancelled", "discussing", "answered", "approved"]
TALK_KINDS = ("discuss", "ask")  # разговор в сессии планировщика: PR только по договорённости
# kind: session — интерактивная сессия: исполнитель (агент aiflow:session) сразу, без планировщика; сценарий — текст
# задачи, ведёт его пользователь в чате сессии
# kind: goal — цель: своя сессия (планировщик) кругами ставит задачи, пока не достигнет результата; планы задач
# цели одобряет очередь (goal_auto_approve), человек смотрит итог
GOAL_STATES = {"goal_working", "goal_waiting"}
KINDS = ("task",) + TALK_KINDS + ("session", "goal")
IMPLEMENTING = {"planning", "in_progress"}
TERMINAL = {"merged", "done", "cancelled"}
FINISHED = {"merged", "done"}  # задача выполнена: зависимые могут стартовать
COMPLEXITIES = ("trivial", "simple", "complex")  # оценивает планировщик; trivial вручную — сразу исполнитель
WORKER_MD = Path(__file__).resolve().parent.parent / "agents" / "worker.md"
# Части инструкций планировщика, которые он читает по надобности, а не носит в контексте каждой сессии.
PLANNER_PLAN_MD = PLUGIN_ROOT / "prompts" / "planner-plan.md"  # сложная задача: draft PR, шаблон плана, UI, доработка
PLANNER_TALK_MD = PLUGIN_ROOT / "prompts" / "planner-talk.md"  # вопрос о коде и обсуждение идеи
TASK_ID_RE = re.compile(r"^[a-z0-9][a-z0-9-]{0,47}$")
MARKERS = ("<!-- aiflow", "<!-- ai-review", "<!-- human")
HUMAN_MARKER = "<!-- human -->"
AMEND_MARKER = "<!-- aiflow:amend -->"
BOT_LOGINS = {"github-actions", "dependabot", "codecov", "vercel", "netlify", "sonarcloud", "coderabbitai", "copilot"}
WORKER_STAGES = {"in_progress", "ready", "in_review"}
LIMIT_RE = re.compile(
    r"(usage|rate)[ -]?limit|limit (reached|exceeded)|out of (usage|credits)|"
    # так пишет Claude Code: «You've hit your session limit · resets 1:50pm (America/New_York)»
    r"hit your (\w+ )?limit|"
    r"resets? (at|in) |too many requests|(error|status|http)\W{0,3}429\b", re.I)
LIMIT_LOG_TAIL = 2000  # лимит ищем только в самом конце лога: выше — текст самой задачи
LIMIT_HITS_MAX = 3  # столько пауз подряд по одной сессии без её продвижения; дальше — не лимит
# причины паузы, которые снимает человек командой aiflow resume; остальные снимает их же условие
MANUAL_PAUSES = ("manual", "rate_limit", "trust")
# Причины, которые держат только ревью и мерж. Красная базовая ветка не мешает ни планировать, ни писать код:
# перед ревью ветка задачи всё равно подтягивает свежую базовую. А вот мержить поверх сломанной ветки нельзя.
REVIEW_PAUSES = ("integration_red", "runners_offline", "github_outage")
# Остальные причины «Продолжить очередь» не снимает: они уходят сами, когда исчезает их условие. Здесь — что
# для этого сделать; текст идёт в панель, в событие и в ответ команды aiflow resume.
PAUSE_LIFTS = LDict({
    "integration_red": ("ревью и мерж продолжатся сами, когда сборка базовой ветки позеленеет",
                        "review and merge resume on their own when the base branch build turns green"),
    "runners_offline": ("ревью и мерж продолжатся сами, когда хоть один раннер CI будет онлайн: поднимите раннеры",
                        "review and merge resume on their own when a CI runner is online: bring the runners back"),
    "github_outage": ("ревью и мерж продолжатся сами, когда GitHub устранит сбой (githubstatus.com)",
                      "review and merge resume on their own when GitHub ends the outage (githubstatus.com)"),
    "base_missing": ("пауза снимется сама, когда базовая ветка появится на origin: создайте её или поправьте "
                     "base_branch в .aiflow/config.json",
                     "the pause lifts on its own when the base branch appears on origin: create it or fix "
                     "base_branch in .aiflow/config.json"),
})
PAUSE_NAMES = LDict({"integration_red": ("базовая ветка красная", "base branch is red"),
                     "runners_offline": ("все раннеры CI офлайн", "all CI runners are offline"),
                     "github_outage": ("сбой GitHub Actions", "GitHub Actions outage"),
                     "base_missing": ("нет базовой ветки", "no base branch")})


def base_fix_mode(cfg: dict | None) -> str:
    """Что делать с красной базовой веткой: ask (перезапустить сборку, потом спросить), auto (перезапустить,
    потом поставить задачу самому) или off (только пауза). Незнакомое значение — ask: спросить безопаснее."""
    v = str((cfg or {}).get("base_fix") or "off").lower()
    return v if v in ("auto", "off") else "ask"


def queue_pauses(pauses: dict | None) -> list[str]:
    """Причины, по которым очередь стоит целиком: новые сессии не запускаются."""
    return sorted(r for r in pauses or {} if r not in REVIEW_PAUSES)


def kept_pauses(pauses: dict) -> list[str]:
    """Причины паузы, которые команда «продолжить» не снимает."""
    return sorted(r for r in pauses or {} if r not in MANUAL_PAUSES)


def blocking_pauses(pauses: dict | None, task: dict | None = None) -> list[str]:
    """Причины, по которым ревью и мерж этой задачи ждут: любая пауза очереди и красная базовая ветка.
    Задачу, которая чинит базовую ветку (base_fix), красная ветка не держит: иначе чинить её было бы некому."""
    reasons = sorted(pauses or {})
    if task and task.get("base_fix"):
        reasons = [r for r in reasons if r != "integration_red"]
    return reasons


def kept_pause_text(reasons: list[str]) -> str:
    """Почему очередь всё ещё стоит и что с этим делать — одной строкой."""
    lifts = L("пауза снимется сама", "the pause lifts on its own")
    return "; ".join(PAUSE_NAMES.get(r, r) + " — " + PAUSE_LIFTS.get(r, lifts) for r in reasons)

# «Нужен человек»: что именно от него нужно. Причина говорит, что случилось; это — что сделать.
WHAT_TO_DO = LDict({
    "tool": ("Это сбой инструмента, а не кода. Нажмите «Повторить»; если повторится — проверьте opencode и модель "
             "ревьюера (раздел «Настройки»).",
             "This is a tool failure, not a code problem. Press Retry; if it happens again, check opencode and the "
             "reviewer model (Settings)."),
    "rounds": ("Ревьюер и исполнитель не договорились за отведённые раунды. Откройте PR и решите спор: комментарий "
               "уйдёт исполнителю и ревьюеру, затем «Повторить» — он даёт ещё раунды ревью (retry_rounds); либо смержите "
               "PR или снимите задачу сами.",
               "The reviewer and the worker did not agree within the allowed review rounds. Open the PR and settle "
               "it: your comment goes to the worker and the reviewer, then press Retry — it gives more review rounds "
               "(retry_rounds). Or merge the PR or cancel the task yourself."),
    "ci": ("CI не удаётся починить. Посмотрите упавшие проверки в PR; подскажите комментарием, что делать, и "
           "нажмите «Повторить»: счёт попыток начнётся заново.",
           "CI cannot be fixed. Look at the failed checks in the PR, say in a comment what to do and press Retry: "
           "the attempt count starts over."),
    "session": ("Сессия остановилась и сама не продолжила. «Повторить» возобновит её с того же места; «Открыть "
                "сессию» покажет, на чём она встала.",
                "The session stopped and did not continue on its own. Retry resumes it where it stopped; Open "
                "session shows where it got stuck."),
    "silent": ("Сессия закончила ход и не сообщила результат. «Открыть сессию» — прочитайте её последний ответ и "
               "ответьте ей; либо «Повторить», чтобы она продолжила.",
               "The session ended its turn without reporting a result. Open session, read its last reply and answer "
               "it; or press Retry so it continues."),
    "asks": ("Сессия просит вашего решения. «Открыть сессию» и ответьте ей в чате: задача продолжится сама, "
             "«Повторить» не нужен.",
             "The session asks for your decision. Open session and answer it in the chat: the task continues on its "
             "own, no need to press Retry."),
    "goal_rounds": ("Посмотрите итог цели: смерженные задачи и заметки её сессии («Открыть сессию»). «Повторить» даст "
                    "ещё кругов; дополнение к цели скажет её сессии, куда двигаться; «Снять» закончит цель.",
                    "Look at the result of the goal: the merged tasks and the notes of its session (Open session). "
                    "Retry gives more rounds; an addition to the goal tells its session where to go; Cancel ends the "
                    "goal."),
    "merge": ("Смержите PR сами либо проверьте автомерж и требования защиты ветки. После мержа задача закроется сама.",
              "Merge the PR yourself, or check auto-merge and the branch protection rules. Once merged, the task "
              "closes on its own."),
    "report": ("Сессия называет не тот PR. «Открыть сессию» и поправьте её; либо «Повторить».",
               "The session names the wrong PR. Open session and correct it; or press Retry."),
    "deps": ("Почините то, от чего задача зависит, и нажмите «Повторить». Либо уберите зависимость: "
             "aiflow after <задача> <зависимость> --remove. Либо «Снять» эту задачу.",
             "Fix what the task depends on and press Retry. Or remove the dependency: "
             "aiflow after <task> <dependency> --remove. Or cancel this task."),
    "label": ("На PR стоит метка needs-human. Разберитесь в PR и нажмите «Повторить» — метка снимется.",
              "The PR has the needs-human label. Sort it out in the PR and press Retry — the label is removed."),
    "closed": ("PR уже закрыт. Если задача не нужна — «Снять»; если нужна — откройте PR заново и «Повторить».",
               "The PR is already closed. If the task is not needed, cancel it; if it is, reopen the PR and press "
               "Retry."),
    "stall": ("Сессия числится занятой, но ревью давно не двигается: скорее всего, зависла её команда. «Открыть "
              "сессию», остановите команду (Esc) и напишите «продолжай»; либо «Повторить».",
              "The session is marked busy, but the review has not moved for a long time: most likely its command "
              "hung. Open session, stop the command (Esc) and write \"continue\"; or press Retry."),
    "noci": ("Проверки CI на PR так и не появились. Посмотрите вкладку Actions: работает ли раннер и запускается ли "
             "workflow на pull_request для этих файлов. Когда проверки появятся — «Повторить». Если CI для этого "
             "репозитория не нужен — require_ci: false в .aiflow/config.json.",
             "CI checks never appeared on the PR. Check the Actions tab: is the runner up, and does the workflow run "
             "on pull_request for these files? Once the checks appear, press Retry. If this repository does not "
             "need CI, set require_ci: false in .aiflow/config.json."),
    "paths": ("Задаче нужен защищённый путь: «Разрешить пути…», либо попросите убрать эту правку комментарием в PR.",
              "The task needs a protected path: press Allow paths…, or ask in a PR comment to drop this change."),
    "denied": ("Claude Code не дал сессии выполнить действие (классификатор автоматического режима или правило "
               "разрешений), и разрешение пути в aiflow тут не поможет. «Открыть сессию» и сделайте этот шаг сами "
               "или разрешите его; либо уберите шаг из задачи («Дополнить»), затем «Повторить».",
               "Claude Code did not let the session do an action (the auto mode classifier or a permission rule), "
               "and allowing a path in aiflow does not help. Open session and do this step yourself or allow it; or "
               "drop the step from the task (Amend), then press Retry."),
})
REVIEW_ACTIONS = {"error": "tool", "no_ci": "noci", "limit_reached": "rounds", "already_closed": "closed",
                  "blocked": "asks"}
# Те же ключи — коды причины в истории задачи (history[].code) и строки статистики: что сломалось.
HUMAN_CODES = LDict({
    "tool": ("сбой инструмента: ревьюер, opencode, сеть", "tool failure: reviewer, opencode, network"),
    "rounds": ("ревьюер и исполнитель не договорились за отведённые раунды",
               "reviewer and worker did not agree within the review rounds"),
    "ci": ("CI не удалось починить", "CI could not be fixed"),
    "noci": ("проверки CI не появились", "CI checks did not appear"),
    "paths": ("защищённые пути", "protected paths"),
    "denied": ("Claude Code запретил действие", "Claude Code denied an action"),
    "session": ("сессия остановилась и не продолжила", "session stopped and did not continue"),
    "silent": ("сессия закончила ход без отчёта", "session ended its turn without a report"),
    "asks": ("сессия просит решения", "session asks for a decision"),
    "stall": ("ревью зависло", "review got stuck"),
    "merge": ("одобренный PR не мержится", "approved PR does not merge"),
    "report": ("отчёт сессии не принят", "session report rejected"),
    "deps": ("сломана зависимость", "dependency broken"),
    "goal_rounds": ("цель прошла все круги", "goal used all its rounds"),
    "label": ("метка needs-human на PR", "needs-human label on the PR"),
    "closed": ("PR закрыт", "PR closed"),
    "other": ("прочее", "other"),
})
assert set(WHAT_TO_DO) <= set(HUMAN_CODES)
# У переходов, записанных до появления кодов, причина — только текст: код узнаётся по словам, первое совпадение.
HUMAN_CODE_WORDS = (
    ("denied", ("classifier denied", "classifier blocked", "auto-mode classifier", "permission denied by")),
    ("paths", ("защищ", "protected")),
    ("noci", ("ни одной проверки", "проверки ci так и не")),
    ("rounds", ("лимит раундов",)),
    ("ci", ("ci красный", "упал ci", "ci не ")),
    ("tool", ("json", "opencode", "ревьюер", "таймаут", "tls", "http ", "gh pr ", "gh api", "не ответил")),
    ("merge", ("не смержен",)),
    ("label", ("needs-human",)),
    ("deps", ("зависим",)),
    ("report", ("отчёт", "без номера pr")),
    ("stall", ("не двигается",)),
    ("silent", ("закончил ход", "не доведя")),
    ("session", ("сесси",)),
    ("closed", ("закрыт",)),
)


CI_PASS = {"SUCCESS", "NEUTRAL", "SKIPPED"}
CI_FAIL = {"FAILURE", "ERROR", "TIMED_OUT", "CANCELLED", "ACTION_REQUIRED", "STARTUP_FAILURE"}


def ci_summary(rollup: list | None, sha: str | None = None) -> dict:
    """Проверки CI коммита одним словарём: сколько прошло, упало, ещё идёт. Пропущенные задания не в счёт:
    они ничего не проверяли (review.real_checks), и «прошло 3 из 3» про них было бы неправдой."""
    out = {"sha": sha, "total": 0, "passed": 0, "failed": 0, "pending": 0}
    for c in rollup or []:
        v = str(c.get("conclusion") or c.get("state") or "").upper()
        if v == "SKIPPED":
            continue
        out["total"] += 1
        out["passed" if v in CI_PASS else "failed" if v in CI_FAIL else "pending"] += 1
    return out


CI_RERUN_STATUSES = {"failure", "timed_out", "startup_failure"}  # корзина «упало» окна CI: их и перезапускает rerun_ci
CI_CONTEXT_STATUS = {"SUCCESS": "success", "FAILURE": "failure", "ERROR": "failure", "PENDING": "pending", "EXPECTED": "pending"}
CI_RUN_URL_RE = re.compile(r"/actions/runs/(\d+)")


def ci_job(c: dict) -> dict:
    """Одна проверка коммита → задание для окна CI. Читает и узел GraphQL (после pr_from_graphql), и ответ
    gh pr view --json. В заданиях нет путей и текста логов: список уходит на сервер."""
    ctx = "context" in c and "name" not in c
    name = str(c.get("context") if ctx else c.get("name") or "")
    if ctx:
        status = CI_CONTEXT_STATUS.get(str(c.get("state") or "").upper(), str(c.get("state") or "pending").lower())
    else:
        done = str(c.get("conclusion") or "")
        status = (done or str(c.get("status") or "queued")).lower()
    url = str(c.get("detailsUrl") or c.get("targetUrl") or "")
    run_id = c.get("runId")
    if not run_id:
        m = CI_RUN_URL_RE.search(url)
        run_id = m.group(1) if m else None
    flow = str(c.get("workflowFile") or "")
    flow = flow.replace("\\", "/").rsplit("/", 1)[-1] or str(c.get("workflowName") or "")
    note = str(c.get("title") or c.get("description") or "")
    return {"name": name, "status": status, "workflow": flow, "event": str(c.get("event") or "").lower(),
            "run_id": int(run_id) if run_id else None,
            "started_at": c.get("startedAt") or c.get("createdAt") or None, "completed_at": c.get("completedAt") or None,
            "url": url, "note": "" if note == name else note[:300]}


def ci_checks(rollup: list | None, sha: str | None = None, url: str | None = None) -> dict:
    """Проверки CI головного коммита PR по заданиям — для окна проверок в панели. ci_summary остаётся как был."""
    jobs = [ci_job(c) for c in rollup or [] if isinstance(c, dict)]
    starts = sorted(j["started_at"] for j in jobs if j["started_at"])
    return {"sha": sha, "started_at": starts[0] if starts else None, "url": url or "", "jobs": jobs}


BASE_CI_FAIL = {"failure", "timed_out", "startup_failure"}


def base_ci_summary(branch: str, runs: list[dict] | None, checked_at: str) -> dict | None:
    """CI/CD базовой ветки одним словарём для заголовка проекта: по прогону на каждый workflow, запускаемый
    на push. Красный — если упал хоть один; идёт — если хоть один не завершён; иначе зелёный. Отменённый и
    пропущенный упавшими не считаются. Нет таких workflow — None. В словаре нет путей и текста логов."""
    if not runs:
        return None
    flows = []
    for r in runs:
        done = r.get("status") == "completed"
        state = "run" if not done else "fail" if r.get("conclusion") in BASE_CI_FAIL else "ok"
        flows.append({"name": str(r.get("workflowName") or ""), "state": state, "url": str(r.get("url") or ""),
                      "at": r.get("createdAt") or None})
    state = "fail" if any(f["state"] == "fail" for f in flows) else "run" if any(f["state"] == "run" for f in flows) else "ok"
    deciding = next((f for f in flows if f["state"] == state), None)
    newest = max(runs, key=lambda r: r.get("createdAt") or "")
    url = deciding["url"] if deciding and state != "ok" else str(newest.get("url") or "")
    return {"branch": branch, "state": state, "sha": str(newest.get("headSha") or ""), "url": url,
            "workflows": flows, "checked_at": checked_at}


def ci_text(ci: dict | None) -> str:
    if not ci or not ci.get("total"):
        return ""
    text = L(f"прошло {ci['passed']} из {ci['total']}", f"{ci['passed']} of {ci['total']} passed")
    return text + (L(f", упало {ci['failed']}", f", {ci['failed']} failed") if ci.get("failed") else "")


def active_amendments(t: dict) -> list[dict]:
    """Дополнения задачи, которые остаются её частью: без moved_to (вынесенное в другую задачу — не здесь)."""
    return [a for a in t.get("amendments") or [] if not a.get("moved_to")]


def moved_amendments(t: dict) -> list[dict]:
    return [a for a in t.get("amendments") or [] if a.get("moved_to")]


def amend_marker(n: int) -> str:
    """Номер дополнения в его комментарии в PR: по нему aiflow review узнаёт комментарий вынесенного дополнения."""
    return f"<!-- aiflow:amend n={n} -->"


def amend_marker_n(body: str) -> int | None:
    m = re.search(r"<!-- aiflow:amend n=(\d+) -->", body or "")
    if m:
        return int(m.group(1))
    if AMEND_MARKER in (body or ""):  # комментарий старого формата: номер только в заголовке
        m = re.search(r"\*\*(?:Addition to the task, #|Дополнение к задаче №)(\d+)\*\*", body)
        return int(m.group(1)) if m else None
    return None


def unplanned_amendments(t: dict) -> list[dict]:
    """Дополнения пользователя, которых ещё нет в плане: планировщик их не получил или получил позже своего
    последнего отчёта plan_ready (plan_at) — в том отчёте их быть не могло. Такой план не готов: его не
    объявляют пользователю и не одобряют. Вынесенные в другую задачу не считаются."""
    plan_at = t.get("plan_at")
    return [a for a in active_amendments(t) if not a.get("delivered_at") or after(a["delivered_at"], plan_at)]


def amendment_numbers(items: list[dict]) -> str:
    sign = L("№", "#")
    return ", ".join(f"{sign}{a.get('n')}" for a in items)


QUESTIONS_HEADING_RE = re.compile(r"^#{2,3}[ \t]+Open questions\b.*$", re.I | re.M)


def approve_plan(store, tid: str, gh, check_only: bool = False) -> int:
    """Одобрить план задачи: поставить метку на его PR. → номер PR. План с открытыми вопросами планировщика
    не одобряется: метку очередь всё равно сняла бы, а так человек сразу видит, на что ответить.
    check_only — только проверить (одобрение отложено до прохода очереди: его можно отменить)."""
    t = store.task(tid)
    if not t or not t.get("pr"):
        raise AiflowError(L(f"у задачи {tid} нет PR с планом", f"task {tid} has no PR with a plan"))
    waits = unplanned_amendments(t)
    if waits:
        raise AiflowError(L(f"план нельзя одобрить: в нём ещё нет вашего дополнения {amendment_numbers(waits)} — "
                            "планировщик вносит его. Одобрите, когда придёт сообщение, что план готов",
                            f"the plan cannot be approved: it does not have your amendment {amendment_numbers(waits)} yet, "
                            "the planner is adding it. Approve it when the message comes that the plan is ready"))
    qs = plan_questions(gh.pr(t["pr"], "body").get("body"))
    if qs:
        raise AiflowError(L("план нельзя одобрить: у планировщика есть вопросы без ответа. Ответьте в PR #"
                            f"{t['pr']} или в чате задачи (можно «реши сам»), и одобрите, когда он внесёт ответы в план:\n",
                            "the plan cannot be approved: the planner has questions without an answer. Answer in PR #"
                            f"{t['pr']} or in the task chat (\"decide yourself\" is fine), and approve the plan when the "
                            "planner adds the answers to it:\n")
                          + "\n".join(f"  {i}. {q}" for i, q in enumerate(qs, 1)))
    if not check_only:
        gh.add_label(t["pr"], store.config()["labels"]["approved"])
    return int(t["pr"])


def plan_questions(body: str | None) -> list[str]:
    """Открытые вопросы планировщика к пользователю: пункты списка в разделе «## Open questions» плана
    (описание PR). Пока они есть, одобрение плана не принимается: иначе планировщик решил бы за пользователя.
    Пункт с отметкой [x] закрыт; раздела нет или он пуст — вопросов нет."""
    body = body or ""
    m = QUESTIONS_HEADING_RE.search(body)
    if not m:
        return []
    rest = body[m.end():]
    nxt = re.search(r"^#{1,3}[ \t]", rest, re.M)
    items: list[str] = []
    cur: str | None = None
    for line in (rest[:nxt.start()] if nxt else rest).splitlines():
        item = re.match(r"^\s{0,3}(?:[-*+]|\d+[.)])\s+(.*)$", line)
        if item:
            if cur is not None:
                items.append(cur)
            cur = item.group(1).strip()
        elif not line.strip():
            if cur is not None:
                items.append(cur)
            cur = None
        elif cur is not None:
            cur += " " + line.strip()  # продолжение пункта на следующей строке
    if cur is not None:
        items.append(cur)
    out = []
    for it in items:
        if re.match(r"^\[[xX]\]", it):
            continue
        it = re.sub(r"^\[\s?\]\s*", "", it).strip()
        if it and it.lower().strip(" .—-") not in ("none", "нет", "n/a"):
            out.append(it)
    return out


def short_reason(text: str, limit: int = 220) -> str:
    """Причина для панели и уведомлений: первая содержательная строка. Полный текст — в report.json."""
    line = next((x.strip() for x in str(text or "").splitlines() if x.strip()), "")
    return line if len(line) <= limit else line[:limit - 1].rstrip() + "…"

EFFORTS = ("low", "medium", "high", "xhigh", "max")


def by_complexity(value, cx: str):
    """Настройка модели/effort: словарь {"simple": …, "complex": …} или одно значение на все задачи."""
    if isinstance(value, dict):
        return value.get(cx) or value.get("simple") or None
    return value or None


# Имя модели для `claude --model`: псевдоним (fable, opus, sonnet, haiku) или полный id.
MODEL_NAME_RE = re.compile(r"^[A-Za-z0-9][A-Za-z0-9._\-\[\]]{0,63}$")
MODEL_FIELDS = ("planner_model", "planner_effort", "worker_model", "worker_effort")


def check_model_field(field: str, value) -> str | None:
    """Проверить значение настройки модели задачи; пустое и «default» — «как в настройках проекта»."""
    v = str(value or "").strip()
    if not v or v.lower() in ("default", "по умолчанию", "none"):
        return None
    if field.endswith("_effort"):
        if v.lower() not in EFFORTS:
            raise AiflowError(L(f"{field}: effort должен быть одним из {', '.join(EFFORTS)}",
                                f"{field}: effort must be one of {', '.join(EFFORTS)}"))
        return v.lower()
    if not MODEL_NAME_RE.match(v):
        raise AiflowError(L(f"{field}: {v!r} не похоже на имя модели (fable, opus, sonnet, haiku или полный id)",
                            f"{field}: {v!r} does not look like a model name (fable, opus, sonnet, haiku or a full id)"))
    return v


def planner_choice(cfg: dict, t: dict, kind_default: tuple | None = None) -> tuple:
    """Модель и effort планировщика: сначала заданные задаче, затем настройки проекта. Сложность до него
    не известна — её оценивает он сам, поэтому из старого словаря {"simple": …, "complex": …} берётся
    значение для complex. kind_default — настройки для вопроса или обсуждения (ask_*, discuss_*)."""
    model, effort = kind_default or (by_complexity(cfg["planner_model"], "complex"),
                                     by_complexity(cfg["planner_effort"], "complex"))
    return t.get("planner_model") or model, t.get("planner_effort") or effort


def context_choice(cfg: dict, t: dict, role: str) -> int:
    """Окно контекста сессии роли в токенах (planner_context, worker_context); 0 — не задавать."""
    value = cfg.get("planner_context") if role == "planner" else by_complexity(
        cfg.get("worker_context"), t.get("complexity") or "simple")
    try:
        n = int(value or 0)
    except (TypeError, ValueError):
        return 0
    return max(100000, min(n, 1000000)) if n > 0 else 0  # пределы флага --autocompact


PATH_ASK_RE = re.compile(r"защищ|protected|allow-path", re.I)
# Отказ самого Claude Code (классификатор автоматического режима, правило разрешений): путь тут ни при чём
DENIED_RE = re.compile(r"classifier (?:denied|blocked)|auto[- ]mode classifier|permission (?:rule )?denied|"
                       r"denied (?:the|this) (?:write|edit|bash|command)", re.I)
# «protected path <glob>: <зачем>» — так сессия просит путь по инструкции (--status blocked --summary …); путей
# бывает несколько через запятую, в кавычках или без
PATH_NAMED_RE = re.compile(r"(?:protected paths?|защищённы[йе] пут(?:ь|и))\s*[:\-—]?\s*(.+?)(?::\s|\s[—-]\s|$)", re.I)


def requested_paths(text: str) -> list[str]:
    """Пути, которые просит сессия: названные после «protected path» и взятые в `…`/"…"/'…' с косой чертой.
    Без этого диалог «Разрешить пути…» открывался пустым: путь в отчёте blocked пишется без кавычек."""
    found: list[str] = []
    text = str(text or "")
    for m in PATH_NAMED_RE.finditer(text):
        for part in re.split(r"[,\s]+(?:and\s+|и\s+)?", m.group(1)):
            part = part.strip("`'\"()").rstrip(".;")  # не lstrip точки: .github/…
            if part and ("/" in part or "*" in part or re.search(r"\.\w+$", part)):
                found.append(part)
    for q in re.findall(r"[`\"']([^`\"'\s]+/[^`\"'\s]*)[`\"']", text):
        found.append(q)
    out: list[str] = []
    for f in found:
        f = re.sub(r"^(\./)+", "", f)
        if f.endswith("/"):
            continue  # папку целиком не подставляем: только файлы и явные шаблоны (как и для вопроса сессии)
        if f not in out:
            out.append(f)
    return out


def wanted_paths(t: dict, review: dict | None, cfg: dict) -> list[str]:
    """Защищённые пути, которые задаче нужны, но ещё не разрешены. Берутся из замечаний последнего ревью
    (файл замечания защищён) и из запроса самой сессии. Держатся, пока путь не разрешат: вопрос сессии
    меняется и пропадает из панели, стоит ей ответить, а путь по-прежнему нужен."""
    if t.get("state") in TERMINAL:
        return []
    allowed = t.get("allowed_protected_paths") or []
    protected = cfg.get("protected_paths") or []
    out = []
    for c in (review or {}).get("comments") or []:
        f = str(c.get("file") or "").replace("\\", "/")
        if f and path_matches(f, protected) and not path_matches(f, allowed) and f not in out:
            out.append(f)
    for f in t.get("path_request") or []:
        if not path_matches(f, allowed) and f not in out:
            out.append(f)
    return out


def apply_allowed_paths(store, t: dict, paths: list[str]) -> bool:
    """Записать задаче разрешённые защищённые пути (под замком прохода очереди). True — задача ждёт человека,
    и после разрешения её нужно повторить."""
    allowed = t.setdefault("allowed_protected_paths", [])
    allowed.extend(g for g in paths if g not in allowed)
    t.pop("path_asked", None)
    t.pop("path_request", None)
    t.setdefault("history", []).append({"at": iso(), "from": t.get("state"), "to": t.get("state"),
                                        "note": L("разрешены защищённые пути: ", "protected paths allowed: ") + ", ".join(paths)})
    if t.get("state") == "needs_human":
        t["retry_note"] = "человек разрешил защищённые пути: " + ", ".join(allowed)
    store.save_task(t)
    store.event("config", t["id"], L(f"{t['id']}: разрешены защищённые пути — ", f"{t['id']}: protected paths allowed: ")
                + ", ".join(paths))
    return t.get("state") == "needs_human"


def unknown_model_note(model: str, known: list[str]) -> str:
    """Пояснение, если модели ревьюера нет в списке opencode: чаще всего это опечатка в имени."""
    if not model or not known or model in known:
        return ""
    import difflib
    near = difflib.get_close_matches(model, known, n=2, cutoff=0.6)
    return L(f"модели «{model}» нет в списке opencode models" + (f" — возможно, вы имели в виду {' или '.join(near)}" if near else "")
             + ". Поправьте модель ревьюера в панели («Настройки») или reviewer_model в .aiflow/config.json",
             f"model \"{model}\" is not in the opencode models list" + (f" — did you mean {' or '.join(near)}?" if near else "")
             + " Fix the reviewer model in the panel (Settings) or reviewer_model in .aiflow/config.json")


def is_interactive(t: dict) -> bool:
    """Исполнитель работает вместе с пользователем в своей сессии: закончив ход, он ждёт человека, а не
    отчёта от очереди. Слот concurrency такая задача не держит."""
    return bool(t.get("interactive")) or t.get("kind") == "session"


def holds_no_slot(t: dict) -> bool:
    """Задача ждёт человека, а не модель, и слот concurrency не держит: интерактивная сессия всегда, обычная
    interactive-задача — только у исполнителя (её планировщик работает как обычно)."""
    return t.get("kind") == "session" or (bool(t.get("interactive")) and t.get("state") in ("approved", "in_progress"))


def is_direct(t: dict) -> bool:
    """Задача без плана: исполнитель делает её сразу (поручил планировщик или trivial вручную)."""
    return bool(t.get("direct")) or t.get("complexity") == "trivial"


def worker_choice(cfg: dict, t: dict) -> tuple:
    """Модель и effort worker'а: настройки задачи, затем Opus-effort, затем по сложности."""
    cx = t.get("complexity") or "simple"
    model = t.get("worker_model") or by_complexity(cfg["worker_model"], cx)
    effort = t.get("worker_effort")
    if not effort and "opus" in str(model or "").lower():
        effort = cfg.get("worker_opus_effort") or None
    return model, effort or by_complexity(cfg["worker_effort"], cx)

DEFAULT_CONFIG = {
    "concurrency": 2,
    "tick_seconds": 45,
    "remote": True,  # нода, вошедшая в aiflow-server, показывает проект серверу и берёт его команды
    "base_branch": "master",
    "ui_port": 8765,
    # auto — безопасные действия одобряет классификатор Claude Code, без вопросов вам; deny из
    # .claude/settings.json действуют и в нём. acceptEdits — спрашивать о каждой команде вне allow.
    "permission_mode": "auto",
    "planner_model": "opus",  # каждую задачу сначала получает он: план, поручение исполнителю или сам
    "planner_effort": "medium",
    # Окно контекста сессии в токенах (claude --autocompact): дойдя до него, сессия сжимает контекст.
    # 0 — как решит Claude Code: у Sonnet и Opus это ~1 млн, и каждый запрос перечитывает весь контекст.
    # Окно — только потолок: ход оплачивается по фактическому контексту. Планировщик обычно не доходит и до 100k
    # (поиск у субагентов), а сжатие посреди глобального плана теряет связи в коде, и ошибку плана повторят все
    # шаги исполнителя. Поэтому у него 400k, у исполнителя 220k (см. worker_context).
    "planner_context": 400000,
    "discuss_model": "opus",  # сессия обсуждения идеи (задача kind: discuss)
    "discuss_effort": "high",
    "ask_model": "sonnet",  # вопрос о коде (задача kind: ask)
    "ask_effort": "medium",
    # чат «Дать задачу» (агент aiflow:orchestrator). Сменили — следующее нажатие «Дать задачу» запустит чат заново
    "coordinator_model": "sonnet",
    "coordinator_effort": "",  # пусто — как решит Claude Code
    "answered_ttl_hours": 24,  # вопрос с ответом без продолжения закрывается сам
    # цель (kind: goal): её сессия кругами ставит задачи; планы задач цели очередь одобряет сама
    "goal_model": "opus",
    "goal_effort": "high",
    "goal_max_rounds": 10,  # столько кругов, потом цель ждёт человека («Повторить» даёт ещё столько же)
    "goal_auto_approve": True,
    # Команда dev-сервера проекта для aiflow serve без команды; {port} заменяется свободным портом. Например
    # "npm run dev -- --port {port} --strictPort". Пусто — команду называет сессия
    "dev_server": "",
    # Команда, которой сессии задач запускают тесты проекта, например в контейнере:
    # "docker run --rm -v ...:/src:ro project-tests {args}". На место {args} идёт то, что сессия дала бы раннеру
    # тестов (проект, фильтр); без {args} они дописываются в конец. Заданная команда — единственный способ: прямой
    # запуск раннера (dotnet test, pytest, npm test …) хук aiflow в сессии задачи отклоняет. Пусто — как раньше
    "test_command": "",
    # Рабочая копия законченной задачи (.claude/worktrees/<id>: сборка, node_modules — гигабайты) удаляется через
    # столько часов после конца задачи: смержена, выполнена или снята. Ветка ai/<id> остаётся; незакоммиченное
    # уходит в git stash. Разговор сессии остаётся и после. Меньше 0 — не удалять
    "worktree_keep_hours": 1,
    # Файлы, приложенные к задаче кнопкой «Добавить файлы» или aiflow attach (.aiflow/<id>/files), удаляются через
    # столько дней после конца задачи. 0 — не удалять.
    "files_keep_days": 30,
    "session_keep_days": 14,  # сессии законченной задачи живут ещё столько дней: их читают и продолжают. 0 — не удалять
    # Исполнитель по оценке планировщика: trivial — лёгкая задача без плана (механическая правка по точным
    # указаниям), simple — обычная, complex — сложная реализация по плану. Или одна строка на все задачи.
    "worker_model": {"trivial": "haiku", "simple": "sonnet", "complex": "opus"},
    "worker_effort": {"trivial": "high", "simple": "medium", "complex": "high"},  # или одна строка на все задачи
    # 220k: Claude Code сжимает на ~82% окна (~180k), после сжатия остаётся ~43k. Рост контекста исполнителя —
    # в основном вывод команд и старые версии файлов; по 360 сессиям деньги при 180k и 220k почти равны (+3%),
    # сжатий вдвое меньше (каждое ~70 с), а выше 260k уже заметно дороже.
    "worker_context": 220000,  # окно контекста исполнителя; число или словарь по сложности, как worker_effort
    "worker_opus_effort": "medium",  # effort worker'а на Opus, без учёта сложности (перекрывает worker_effort)
    # Кто ищет по коду для планировщика и исполнителя: aiflow — подагент плагина aiflow:explorer;
    # project — как принято в самом проекте (его агенты из .claude/agents, CLAUDE.md): aiflow ничего не подсказывает
    "explorer": "aiflow",
    # основная сессия задачи ищет символ (класс, метод, функцию) текстом по дереву кода: git grep, grep -r, rg,
    # Grep. deny — команда отклоняется с подсказкой, чем искать (LSP, сабагент поиска); note — команда
    # выполняется, к её выводу добавляется напоминание; off — ничего. Строки, поиск по названным файлам, логи и
    # сабагенты не затронуты. По умолчанию deny: с note исполнители продолжали искать grep'ом, а LSP не вызывали
    # вовсе (на 40 сессиях — ни разу)
    "search_guard": "deny",
    # одна строка о проекте: её видят планировщики соседних проектов службы, когда решают, куда поставить задачу
    "description": "",
    # задачи других проектов, поставленные «после» задачи этого, ждут не только мержа, но и workflow на коммите
    # мержа (публикация пакета): пока они идут — ждут, упали — задача уходит к человеку
    "wait_workflows": True,
    "reviewer_model": "",
    "review_identity": "self",  # self — ревью и мерж от вашего gh; bot — от бота с токеном REVIEW_BOT_TOKEN
    # Аккаунт gh для этого проекта (логин GitHub), когда в gh их несколько (gh auth login для каждого): PR,
    # ревью, мерж и запросы aiflow и сессий задач идут от него, а не от активного. "" — активный аккаунт gh.
    # Git по SSH он не меняет: remote проекта должен вести на ключ того же аккаунта
    "gh_account": "",
    # Ревью плана другой моделью (тем же ревьюером opencode) до того, как план увидите вы: advisory — ревьюер
    # пишет замечания, планировщик один раз отвечает на них, и план идёт к вам в любом случае; off — выключено
    "plan_check": "advisory",
    "plan_check_rounds": 1,  # сколько раз ревьюер смотрит план одной задачи
    "plan_check_wait_minutes": 20,  # сколько ждать ответа планировщика на замечания, прежде чем показать план вам
    "max_rounds": 5,
    "retry_rounds": 2,  # сколько раундов ревью даёт «Повторить» после исчерпанного max_rounds
    "nit_rounds": 1,  # в скольких первых раундах nit блокирует одобрение; дальше одобряется, если blocking нет
    # Раунды ревью после первого. continue — в сессии opencode прошлого раунда: план, дифф и код ревьюер уже
    # прочитал, ему остаётся посмотреть, что изменилось, и ответить в тредах (минуты вместо десяти). fresh —
    # каждый раунд новая сессия, которая читает PR с начала: взгляд независимый, но раунд идёт как первый
    "reviewer_session": "continue",
    "reviewer_idle_minutes": 5,  # ревьюер opencode не присылает событий дольше этого — завис: остановить
    "reviewer_timeout_minutes": 45,  # общий предел одного прогона ревьюера; большой PR читается долго
    # Сессия закончила ход и ждёт фоновую команду, а та столько минут ничего не пишет и сессия молчит — команда
    # зависла (тест, который не кончается): остановить сессию и продолжить её с объяснением. 0 — не следить
    "background_idle_minutes": 30,
    # ветка PR не отстаёт от базовой — aiflow запускает ревью сам, не будя сессию исполнителя: ход «rebase,
    # тесты, aiflow review» без rebase механический, а пробуждение модели стоит загрузки всего её контекста
    "auto_review": True,
    "max_ci_fixes": 5,  # сколько раз подряд aiflow review возвращает ci_failed, прежде чем звать человека
    # ревьюер читает PR, пока идёт CI, а не после него: раунд короче на время сборки. Итог ревьюера публикуется
    # только при зелёном CI; при красном его прогон выброшен (и оплачен). false — ревьюер ждёт конца CI
    "review_during_ci": True,
    "review_concurrency": 2,  # сколько PR на ревью сразу
    # PR, у которых есть общие файлы. together — ревьюятся одновременно, как остальные: второй после мержа
    # первого вливает базовую ветку (при том же диффе — без повторного ревью). in_turn — по одному: второй
    # ждёт, пока первый пройдёт всё ревью и смержится
    "review_shared_files": "together",
    "merge_wait_minutes": 60,  # одобренный PR не смержился за это время — к человеку, очередь ревью идёт дальше
    "require_ci": "auto",  # auto — проверки CI обязательны, если в репозитории есть workflow; true; false
    # сколько ждать появления проверок на свежем коммите: GitHub создаёт запуск не сразу, под нагрузкой —
    # через несколько минут после push
    "ci_appear_minutes": 10,
    # что монитор пишет оркестратору (каждая строка будит модель): answers — только ответы на вопросы
    # (kind: ask); important — всё, что ждёт вас; all — все события; none — ничего
    "notify": "answers",
    "desktop_notify": True,  # системные уведомления о том, что ждёт вас (события NOTIFY_KINDS), от notify не зависят
    "auto_resume": 1,  # сколько раз подряд монитор сам возобновляет остановленную/пропавшую сессию; 0 — никогда
    "max_diff_chars": 150000,
    "ci_timeout_minutes": 45,
    "rate_limit_pause_minutes": 30,
    "watch_integration": True,
    # Базовая ветка покраснела. ask — aiflow перезапускает упавшие задания сборки, а если они падают снова,
    # спрашивает вас громким уведомлением: поставить задачу на починку или продолжить ревью и мерж (кнопки в
    # панели, aiflow fix-base и aiflow resume --red). auto — задачу на починку ставит сам, не спрашивая; она
    # идёт несмотря на паузу. off — только пауза. Так было: значение по умолчанию — auto, и задача на починку
    # появлялась, когда ветку уже чинила другая задача или когда сборка упала не из-за кода.
    "base_fix": "ask",
    "base_fix_reruns": 1,  # сколько раз перезапустить упавшие задания, прежде чем ставить задачу; 0 — сразу задача
    # Команды, которые готовят новую рабочую копию задачи (.claude/worktrees/<id>): восстановить пакеты, поставить
    # зависимости. Выполняются по очереди в её папке один раз, в фоне, сразу после запуска первой сессии задачи.
    # В свежей копии нет ни пакетов, ни node_modules: языковой сервер (LSP) там отвечает неполно или не стартует,
    # а первая сборка исполнителя начинается с восстановления. Пример: ["dotnet restore", "npm ci --prefix frontend"]
    "worktree_setup": [],
    # Команды после мержа задачи: выполняются по очереди в папке проекта, в фоне, по одной задаче за раз в проекте.
    # Например, выкатить смерженное на свою машину. В окружении — AIFLOW_TASK, AIFLOW_PR, AIFLOW_BASE.
    "after_merge": [],
    "labels": {"approved": "plan-approved", "needs_human": "needs-human", "retry": "retry"},
    "protected_paths": [
        ".github/**", ".claude/**", ".opencode/**", ".aiflow/**",
        "design/**", "components/ui/**",
        "**/migrations/**", "package-lock.json", "pnpm-lock.yaml", "yarn.lock", "poetry.lock",
        "pyproject.toml", "package.json", "tsconfig*.json", ".eslintrc*", "eslint.config.*",
        "jest.config*", "vitest.config*", "pytest.ini", "setup.cfg",
        # «**/auth/**» здесь нет намеренно: под него попадает и папка экрана входа во фронтенде (вёрстка, её
        # тесты), и каждая такая правка уходила к человеку. Серверный код аутентификации защищается путём
        # самого проекта, например "src/Server/Auth/**".
        "**/payments/**", "infra/**", "**/*.env*",
    ],
}


# события, которые ждут пользователя: системные уведомления и строки монитора при notify: important
NOTIFY_KINDS = {"goal_done", "answered", "plan_ready", "plan_updated", "needs_input", "needs_human", "merged", "done", "amend_lost", "paused", "unpaused", "error", "batch_done", "cancelled", "plan_questions", "after_merge_failed", "base_red", "ci_no_runner"}
# Снятие задачи при notify: important будит оркестратора (чтобы закрыть его вопрос по ней), но без системного уведомления.
NO_TOAST_KINDS = {"cancelled"}
# Уведомление со звуком — только когда от вас ждут решения или ответа: одобрить план, ответить на вопрос,
# зайти в сессию, выкатить смерженное вручную. Остальные (смержено, выполнено, пауза, сбой) приходят беззвучно.
LOUD_KINDS = {"plan_ready", "plan_updated", "plan_questions", "needs_input", "needs_human", "after_merge_failed", "base_red",
              "ci_no_runner"}
# Уведомления, которые не убираются, когда задачей занялись в панели: сбой команд после мержа к самой задаче
# уже не относится. Так было: сбой выкатки после мержа приходил беззвучным уведомлением с меткой задачи,
# и его не замечали — смерженное после нескольких мержей подряд так и не поставилось на машину.
UNTAGGED_TOAST_KINDS = {"after_merge_failed"}


def notify_level(cfg: dict) -> str:
    v = str(cfg.get("notify") or "answers").lower()
    return v if v in ("answers", "important", "all", "none") else "answers"


def should_notify(cfg: dict, kind: str) -> bool:
    level = notify_level(cfg)
    if level == "answers":
        return kind == "answered"
    return level == "all" or (level == "important" and kind in NOTIFY_KINDS)


def notify_status(cfg: dict) -> bool:
    """Писать ли в чат строки о самом мониторе и службе (запущен, остановлена, сбой)."""
    return notify_level(cfg) in ("important", "all")


# ---------------------------------------------------------------- utilities

class AiflowError(Exception):
    pass


class TickBusy(AiflowError):
    """Проход по проекту уже идёт в другом процессе."""


class TaskErrors(AiflowError):
    """Проход очереди дошёл до конца, но обработка отдельных задач упала с ошибкой в коде aiflow. Остальные
    задачи проход провёл и состояние сохранил. events — события этого прохода: их надо показать, как обычно."""

    def __init__(self, text: str, events: list[dict]):
        super().__init__(text)
        self.events = events


def aiflow_home() -> Path:
    return Path(os.environ.get("AIFLOW_HOME") or Path.home() / ".aiflow")


ENGINES = ("python", "dotnet")


def engine() -> str:
    """Engine the wrappers in bin/ run (lib/engine.sh, lib/engine.cmd): AIFLOW_ENGINE, else "engine" in
    ~/.aiflow/config.json, else dotnet. An unknown value is dotnet, as in the wrappers; "python" is the rollback."""
    value = os.environ.get("AIFLOW_ENGINE", "").strip()
    if not value:
        try:
            value = str((json.loads((aiflow_home() / "config.json").read_text(encoding="utf-8")) or {}).get("engine") or "")
        except (OSError, ValueError, AttributeError):
            value = ""
    return value if value in ENGINES else "dotnet"


def dotnet_expected(root: Path = PLUGIN_ROOT) -> Path:
    """Where the wrappers take the .NET binary for this plugin root: in the repository working copy the local build
    dotnet/artifacts/aiflow/, else the downloaded release ~/.aiflow/bin/<install folder name>/ (the commit SHA, which
    is BUILD of an install without a version in plugin.json; the wrappers go by the folder name)."""
    exe = "aiflow.exe" if os.name == "nt" else "aiflow"
    repo = root.parent.parent
    if not in_plugin_cache(root) and (repo / "dotnet" / "src" / "Aiflow").is_dir():
        return repo / "dotnet" / "artifacts" / "aiflow" / exe
    return aiflow_home() / "bin" / root.name / exe


def desktop_opencode() -> Path | None:
    """CLI, который OpenCode Desktop ставит рядом с собой (Windows). Приложение обновляет его само."""
    base = os.environ.get("LOCALAPPDATA")
    if os.name != "nt" or not base:
        return None
    p = Path(base) / "Programs" / "@opencode-aidesktop" / "resources" / "opencode-cli.exe"
    return p if p.is_file() else None


def opencode_exe() -> str | None:
    """Какой opencode звать: путь из ~/.aiflow/config.json → opencode, иначе CLI OpenCode Desktop, иначе opencode
    из PATH. Desktop идёт раньше PATH: так было — в PATH стоял opencode 1.19.5 из npm, Desktop 2.2 перевёл общую базу
    сессий на новую схему, и старый падал на каждом вызове («no such column: project_id»), ревью не шло."""
    chosen = str((read_json(aiflow_home() / "config.json", {}) or {}).get("opencode") or "").strip()
    if chosen:
        return chosen if Path(chosen).is_file() else shutil.which(chosen)
    found = desktop_opencode()
    return str(found) if found else shutil.which("opencode")


_OPENCODE_MAJOR: dict[str, int] = {}


def opencode_major(exe: str) -> int:
    """Старшая цифра версии opencode (`opencode --version`: «1.19.5» или «opencode v2.2.0»); 0 — не узнать."""
    if exe not in _OPENCODE_MAJOR:
        try:
            p = subprocess.run([exe, "--version"], capture_output=True, text=True, timeout=30, **NO_WINDOW)
            m = re.search(r"(\d+)\.\d+", p.stdout or "")
            _OPENCODE_MAJOR[exe] = int(m.group(1)) if m else 0
        except (OSError, subprocess.SubprocessError):
            _OPENCODE_MAJOR[exe] = 0
    return _OPENCODE_MAJOR[exe]


def opencode_private(exe: str) -> list[str]:
    """Флаги, с которыми opencode 2 работает своим сервером. По умолчанию он идёт через общий фоновый сервис, а тот
    не видит OPENCODE_CONFIG ревьюера: агент aiflow-reviewer «не найден», и ревью не начинается."""
    return ["--standalone"] if opencode_major(exe) >= 2 else []


def inbox_dirs() -> tuple[Path, Path]:
    """Входящие для работающих сессий: файл <session_id>.json забирает хук плагина
    (scripts/inbox_hook.py) и перекладывает в inbox-delivered — по нему монитор отмечает доставку."""
    h = aiflow_home()
    return h / "inbox", h / "inbox-delivered"


def is_human_comment(c: dict) -> bool:
    """Комментарий человека к PR: без служебных маркеров aiflow и не от бота."""
    body = (c.get("body") or "").strip()
    login = ((c.get("author") or {}).get("login") or "").lower()
    return bool(body) and not any(m in body for m in MARKERS) and not login.endswith("[bot]") \
        and login not in BOT_LOGINS


def after(a: str | None, b: str | None) -> bool:
    """a позже b (ISO-время); пустое b — всегда раньше."""
    ta, tb = parse_iso(a), parse_iso(b)
    return bool(ta) and (tb is None or ta > tb)


def now() -> dt.datetime:
    return dt.datetime.now(dt.timezone.utc)


def iso(t: dt.datetime | None = None) -> str:
    return (t or now()).isoformat(timespec="seconds")


def parse_iso(s: str | None) -> dt.datetime | None:
    if not s:
        return None
    try:
        v = dt.datetime.fromisoformat(str(s).replace("Z", "+00:00"))
        return v if v.tzinfo else v.replace(tzinfo=dt.timezone.utc)
    except ValueError:
        return None


def age_minutes(s: str | None) -> float:
    t = parse_iso(s)
    return (now() - t).total_seconds() / 60 if t else 1e9


NO_WINDOW = {"creationflags": 0x08000000} if os.name == "nt" else {}  # CREATE_NO_WINDOW


def kill_tree(proc: subprocess.Popen) -> None:
    """Убить процесс вместе с потомками. Просто proc.kill() мало: команда часто запущена через обёртку
    (opencode.CMD → cmd.exe → opencode.exe), обёртка умирает, а потомок живёт и держит наши каналы
    вывода — и ожидание конца вывода не кончается никогда."""
    try:
        if os.name == "nt":
            subprocess.run(["taskkill", "/PID", str(proc.pid), "/T", "/F"], capture_output=True, timeout=30, **NO_WINDOW)
        else:
            import signal
            os.killpg(proc.pid, signal.SIGKILL)
    except (OSError, subprocess.SubprocessError):
        pass
    try:
        proc.kill()
    except OSError:
        pass


GH_LOGIN_RE = re.compile(r"^[A-Za-z0-9](?:[A-Za-z0-9-]{0,38})$")

# Метки GitHub очереди (ключ в настройке labels → цвет и описание). Их создаёт aiflow init, а если не смог
# (gh шёл от аккаунта без доступа к репозиторию), — GH.add_label при первой постановке такой метки.
LABEL_SPECS = {"approved": ("0E8A16", ("План одобрен, можно реализовывать", "The plan is approved, it can be implemented")),
               "needs_human": ("D93F0B", ("aiflow: нужен человек", "aiflow: needs a human")),
               "retry": ("1D76DB", ("aiflow: повторить задачу", "aiflow: retry the task"))}


def label_spec(name: str, labels: dict | None = None) -> tuple[str, str]:
    """Цвет и описание метки очереди по её имени (labels — настройка проекта, по умолчанию — умолчания).
    Метка не из очереди — серая без описания."""
    names = labels or DEFAULT_CONFIG["labels"]
    for key, (color, desc) in LABEL_SPECS.items():
        if names.get(key) == name:
            return color, L(*desc)
    return "EDEDED", ""
GH_TOKEN_TTL = 600  # токен из gh перечитывается раз в 10 минут: его могли обновить через gh auth refresh
_gh_tokens: dict[str, tuple[float, str]] = {}


def gh_account_for(start) -> str:
    """gh_account проекта, в папке которого (или в его рабочей копии .claude/worktrees/<id>) лежит start.
    Проект ищется вверх по папкам: первый .aiflow/config.json. "" — не задан, работает активный аккаунт gh."""
    if not start:
        return ""
    try:
        here = Path(start).resolve()
    except OSError:
        return ""
    for d in (here, *here.parents):
        cfg = d / ".aiflow" / "config.json"
        if cfg.is_file():
            try:
                login = str((json.loads(cfg.read_text(encoding="utf-8")) or {}).get("gh_account") or "").strip()
            except (OSError, ValueError, AttributeError):
                return ""
            return login if GH_LOGIN_RE.match(login) else ""
    return ""


def gh_token(login: str) -> str:
    """Токен аккаунта login из gh (gh auth token --user). "" — аккаунт в gh не авторизован."""
    hit = _gh_tokens.get(login)
    if hit and time.time() - hit[0] < GH_TOKEN_TTL:
        return hit[1]
    gh = shutil.which("gh") or "gh"
    try:
        p = subprocess.run([gh, "auth", "token", "--hostname", "github.com", "--user", login], capture_output=True,
                           text=True, encoding="utf-8", errors="replace", timeout=30, **NO_WINDOW)
    except (OSError, subprocess.SubprocessError):
        return ""
    token = p.stdout.strip() if p.returncode == 0 else ""
    if token:
        _gh_tokens[login] = (time.time(), token)
    return token


def is_gh(exe) -> bool:
    return Path(str(exe)).stem.lower() == "gh"


def gh_account_env(cmd, cwd, env):
    """Окружение для вызова gh в проекте с gh_account: GH_TOKEN этого аккаунта, если токен не задан явно
    (бот ревью). → (env, ошибка). Ошибка — аккаунт не авторизован: gh тогда не запускается, иначе он молча
    сработал бы от активного аккаунта."""
    if not cmd or not is_gh(cmd[0]) or "GH_TOKEN" in (os.environ if env is None else env):
        return env, ""
    login = gh_account_for(cwd)
    if not login:
        return env, ""
    token = gh_token(login)
    if not token:
        return env, L(f"aiflow: аккаунт gh «{login}» (gh_account в .aiflow/config.json) не авторизован: "
                      f"gh auth login, затем gh auth switch обратно на прежний аккаунт",
                      f"aiflow: the gh account '{login}' (gh_account in .aiflow/config.json) is not signed in: "
                      f"gh auth login, then gh auth switch back to the previous account")
    return {**(os.environ if env is None else env), "GH_TOKEN": token}, ""


def run_tree(cmd, *, cwd=None, timeout: float = 120, env=None, input: str | None = None) -> subprocess.CompletedProcess:
    """subprocess.run с настоящим таймаутом: по его истечении убивается всё дерево процессов.
    Бросает subprocess.TimeoutExpired и FileNotFoundError, как subprocess.run.
    Вызов gh в проекте с gh_account идёт от этого аккаунта (gh_account_env)."""
    env, err = gh_account_env(cmd, cwd, env)
    if err:
        return subprocess.CompletedProcess(cmd, 1, "", err)
    group = NO_WINDOW if os.name == "nt" else {"start_new_session": True}
    proc = subprocess.Popen(cmd, cwd=cwd, env=env, text=True, encoding="utf-8", errors="replace",
                            stdin=subprocess.PIPE if input is not None else subprocess.DEVNULL,
                            stdout=subprocess.PIPE, stderr=subprocess.PIPE, **group)
    try:
        out, err = proc.communicate(input=input, timeout=timeout)
    except subprocess.TimeoutExpired:
        kill_tree(proc)
        try:
            proc.communicate(timeout=10)  # забрать остатки вывода и освободить каналы
        except (subprocess.TimeoutExpired, OSError, ValueError):
            pass
        raise
    return subprocess.CompletedProcess(cmd, proc.returncode, out, err)


def run(cmd: list[str], *, cwd=None, timeout: int = 120, env=None, input: str | None = None):
    try:
        return run_tree(cmd, cwd=cwd, timeout=timeout, env=env, input=input)
    except FileNotFoundError:
        raise AiflowError(L(f"не найдено: {cmd[0]}", f"not found: {cmd[0]}")) from None
    except subprocess.TimeoutExpired:
        raise AiflowError(L(f"таймаут {timeout} с: {' '.join(cmd[:3])}", f"timeout {timeout} s: {' '.join(cmd[:3])}")) from None


# Сбой сети до отправки запроса: повторять безопасно всегда.
GH_NET_SAFE = re.compile(r"TLS handshake timeout|dial tcp|no such host|connection refused|could not resolve|"
                         r"network is unreachable", re.I)
# Сбой после отправки: запрос мог дойти — повторяем только чтение.
GH_NET_ANY = re.compile(r"i/o timeout|connection reset|unexpected EOF|\bEOF\b|context deadline exceeded|"
                        r"timeout awaiting|HTTP 50[0234]|HTTP 429|was submitted too quickly|secondary rate limit", re.I)
GH_RETRY_DELAYS = (3, 10, 30)


def gh_is_read(args) -> bool:
    a = [str(x) for x in args]
    if a[:1] == ["api"]:
        if "--method" in a or "-X" in a:
            i = a.index("--method") if "--method" in a else a.index("-X")
            return i + 1 < len(a) and a[i + 1].upper() == "GET"
        return not any(x.lstrip().startswith("query=mutation") or "mutation" in x.split("{", 1)[0]
                       for x in a if x.startswith("query="))
    return a[:2] in (["pr", "view"], ["pr", "diff"], ["pr", "checks"], ["pr", "list"], ["run", "view"],
                     ["run", "list"], ["repo", "view"])


def gh_with_retry(call, args):
    """Выполнить gh с повтором при сетевых сбоях GitHub (TLS timeout и т. п.): иначе разовый сбой
    сети уводит задачу в «нужен человек». call() → CompletedProcess.
    Зависшее чтение (gh не ответил за свой таймаут) повторяется сразу, один раз: так было — gh run list и
    gh repo view молчали по минуте в двух проектах подряд, и проход очереди падал целиком. Второе зависание —
    ошибка: ждать дальше значит держать проход очереди."""
    retried = False

    def attempt():
        nonlocal retried
        try:
            return call()
        except AiflowError as e:
            if retried or not gh_is_read(args) or not re.search(r"таймаут|timeout", str(e)):
                raise
            retried = True
            return call()

    p = attempt()
    for delay in GH_RETRY_DELAYS:
        out = (p.stderr or "") + (p.stdout or "")
        if p.returncode == 0 or not (GH_NET_SAFE.search(out) or (gh_is_read(args) and GH_NET_ANY.search(out))):
            return p
        time.sleep(delay)
        p = attempt()
    return p


def need(name: str) -> str:
    path = shutil.which(name)
    if not path:
        raise AiflowError(L(f"'{name}' не найден в PATH", f"'{name}' not found in PATH"))
    return path


GITHUB_REPO_RE = re.compile(r"^(?:(?:https?|ssh|git)://(?:[^/@]+@)?|[\w.-]+@)?(?:www\.)?github\.com[:/]([\w.-]+)/([\w.-]+?)(?:\.git)?/?$", re.I)
SHA_RE = re.compile(r"[0-9a-f]{7,40}")


def known_marketplaces_file() -> Path:
    return Path.home() / ".claude" / "plugins" / "known_marketplaces.json"


def github_repo_of(url: str) -> str | None:
    """owner/repo из адреса github.com (https или ssh); иной хост — None."""
    m = GITHUB_REPO_RE.search((url or "").strip())
    return f"{m.group(1)}/{m.group(2)}" if m else None


def marketplace_repo(name: str, known: Path | None = None) -> str | None:
    """owner/repo маркетплейса на GitHub по known_marketplaces.json Claude Code; None — не определить
    (нет файла, нет записи, источник не на GitHub)."""
    data = read_json(known or known_marketplaces_file(), {})
    src = (data.get(name) or {}).get("source") if isinstance(data, dict) and isinstance(data.get(name), dict) else None
    if not isinstance(src, dict):
        return None
    kind = src.get("source")
    if kind == "github" and isinstance(src.get("repo"), str):
        return github_repo_of("github.com/" + src["repo"])
    if kind == "git" and isinstance(src.get("url"), str):
        return github_repo_of(src["url"])
    if kind == "directory" and isinstance(src.get("path"), str) and Path(src["path"]).is_dir():
        try:
            p = run(["git", "-C", src["path"], "remote", "get-url", "origin"], timeout=20)
        except AiflowError:
            return None
        return github_repo_of(p.stdout) if p.returncode == 0 else None
    return None


def version_info(root: Path | None = None, build: str | None = None, known: Path | None = None) -> dict:
    """Что за установка запущена: {build, marketplace, repo, commit_url, reason}. reason — почему нельзя
    проверить обновление (пусто, если можно). Запуск из репозитория и установка по номеру — без ссылки."""
    root = root or PLUGIN_ROOT
    build = BUILD if build is None else build
    out = {"build": build, "marketplace": None, "repo": None, "commit_url": None, "reason": ""}
    if not in_plugin_cache(root):
        out["reason"] = L("запуск из репозитория, не из установленного плагина", "running from a repository, not an installed plugin")
        return out
    out["marketplace"] = root.parents[1].name
    if not SHA_RE.fullmatch(build):
        out["reason"] = L("версия установки — не коммит", "the install version is not a commit")
        return out
    repo = marketplace_repo(out["marketplace"], known)
    if not repo:
        out["reason"] = L("репозиторий маркетплейса на GitHub не определён", "the marketplace's GitHub repository is unknown")
        return out
    out["repo"] = repo
    out["commit_url"] = f"https://github.com/{repo}/commit/{build}"
    return out


def write_json(path: Path, data) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    tmp = path.with_name(f".{path.name}.{os.getpid()}.tmp")
    tmp.write_text(json.dumps(data, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    # На Windows замена падает, пока файл открыт другим процессом (панель, монитор) — повторяем.
    for attempt in range(40):
        try:
            os.replace(tmp, path)
            return
        except PermissionError:
            if attempt == 39:
                tmp.unlink(missing_ok=True)
                raise
            time.sleep(0.05)


def read_json(path: Path, default=None):
    for attempt in range(40):
        try:
            return json.loads(path.read_text(encoding="utf-8"))
        except (FileNotFoundError, json.JSONDecodeError):
            return default
        except PermissionError:  # Windows: файл как раз заменяется другим процессом
            if attempt == 39:
                return default
            time.sleep(0.05)


def pid_alive(pid: int) -> bool:
    if pid <= 0:
        return False
    if os.name == "nt":
        import ctypes
        k32 = ctypes.windll.kernel32  # type: ignore[attr-defined]
        h = k32.OpenProcess(0x1000, False, pid)  # PROCESS_QUERY_LIMITED_INFORMATION
        if not h:
            return False
        code = ctypes.c_ulong()
        ok = k32.GetExitCodeProcess(h, ctypes.byref(code))
        k32.CloseHandle(h)
        return bool(ok) and code.value == 259  # STILL_ACTIVE
    # Вышедший потомок остаётся зомби, пока его не дождутся, и kill(pid, 0) для него проходит. Так было: dev-сервер
    # aiflow serve (потомок службы) упал, а служба считала его живым и не перезапускала; тест на это падал в CI на
    # Linux через раз — Python дожидается брошенных потомков только при следующем запуске процесса.
    try:
        if os.waitpid(pid, os.WNOHANG)[0] == pid:
            return False
    except ChildProcessError:
        pass  # не наш потомок: его дождётся свой родитель
    except OSError:
        pass
    try:
        os.kill(pid, 0)
    except ProcessLookupError:
        return False
    except PermissionError:
        return True
    return True


_BOOT: list[float] = []


def boot_time() -> float | None:
    """Время загрузки системы (unix), если удаётся узнать."""
    if _BOOT:
        return _BOOT[0] or None
    bt = 0.0
    try:
        if os.name == "nt":
            import ctypes
            k32 = ctypes.windll.kernel32  # type: ignore[attr-defined]
            k32.GetTickCount64.restype = ctypes.c_ulonglong
            bt = time.time() - k32.GetTickCount64() / 1000
        elif Path("/proc/uptime").exists():
            bt = time.time() - float(Path("/proc/uptime").read_text().split()[0])
        else:
            p = subprocess.run(["sysctl", "-n", "kern.boottime"], capture_output=True, text=True, timeout=5)
            m = re.search(r"sec = (\d+)", p.stdout)
            bt = float(m.group(1)) if m else 0.0
    except Exception:
        bt = 0.0
    _BOOT.append(bt)
    return bt or None


def process_start(pid: int) -> float | None:
    """Время запуска процесса (unix); только Windows, иначе None."""
    if os.name != "nt" or pid <= 0:
        return None
    import ctypes
    from ctypes import wintypes
    k32 = ctypes.windll.kernel32  # type: ignore[attr-defined]
    h = k32.OpenProcess(0x1000, False, pid)
    if not h:
        return None
    try:
        c, e, k, u = (wintypes.FILETIME() for _ in range(4))
        if not k32.GetProcessTimes(h, ctypes.byref(c), ctypes.byref(e), ctypes.byref(k), ctypes.byref(u)):
            return None
        ft = (c.dwHighDateTime << 32) | c.dwLowDateTime
        return ft / 1e7 - 11644473600
    finally:
        k32.CloseHandle(h)


def owner_alive(info: dict | None) -> int:
    """pid из lock/pid-файла, если его владелец всё ещё жив, иначе 0.
    Pid переиспользуются: после перезагрузки или долгой паузы в файле может стоять pid чужого
    процесса. Такой файл считается брошенным — служба не должна молча не стартовать
    и тем более убивать чужой процесс."""
    info = info or {}
    pid = int(info.get("pid") or 0)
    if not pid_alive(pid):
        return 0
    at = parse_iso(info.get("at"))
    if at:
        ts = at.timestamp()
        bt = boot_time()
        if bt and ts < bt - 60:
            return 0  # файл записан до загрузки системы
        st = process_start(pid)
        if st and st > ts + 60:
            return 0  # процесс с этим pid запущен позже, чем записан файл
    return pid


def glob_to_re(pattern: str) -> re.Pattern:
    out, i = "", 0
    while i < len(pattern):
        c = pattern[i]
        if c == "*":
            if pattern[i:i + 3] == "**/":
                out += r"(?:.*/)?"
                i += 3
                continue
            if pattern[i:i + 2] == "**":
                out += r".*"
                i += 2
                continue
            out += r"[^/]*"
        elif c == "?":
            out += r"[^/]"
        else:
            out += re.escape(c)
        i += 1
    # без учёта регистра: на Windows и macOS Migrations/ и migrations/ — одна папка, защита fail-closed
    return re.compile(r"^" + out + r"$", re.I)


def path_matches(path: str, patterns: list[str]) -> bool:
    path = path.replace("\\", "/")
    while path.startswith("./"):
        path = path[2:]
    return any(glob_to_re(p).match(path) for p in patterns)


def repo_root(start: Path | None = None) -> Path:
    cwd = str(start) if start else None
    p = run(["git", "rev-parse", "--path-format=absolute", "--git-common-dir"], cwd=cwd)
    if p.returncode != 0:
        p = run(["git", "rev-parse", "--git-common-dir"], cwd=cwd)
        if p.returncode != 0:
            raise AiflowError(L("это не git-репозиторий", "this is not a git repository"))
        common = (Path(cwd or os.getcwd()) / p.stdout.strip()).resolve()
    else:
        common = Path(p.stdout.strip())
    if common.name == ".git":
        return common.parent
    top = run(["git", "rev-parse", "--show-toplevel"], cwd=cwd)
    return Path(top.stdout.strip())


STAGE_LABEL = LDict({
    "new": ("в очереди", "queued"), "discussing": ("обсуждение идеи", "discussing the idea"),
    "goal_working": ("цель: решает, что дальше", "goal: deciding what is next"),
    "goal_waiting": ("цель: идёт круг задач", "goal: a round of tasks runs"),
    "answered": ("ответ дан", "answered"), "planning": ("планирование", "planning"),
    "plan_check": ("ревью плана", "plan review"), "plan_review": ("обсуждение плана", "discussing the plan"),
    "approved": ("ждёт исполнителя", "waiting for a worker"), "in_progress": ("реализация", "in progress"),
    "ready": ("ждёт ревью", "waiting for review"), "in_review": ("ревью", "in review"),
    "merged": ("смержено", "merged"), "done": ("выполнено", "done"), "needs_human": ("нужен человек", "needs you"),
    "cancelled": ("снята", "cancelled"),
})
