"""Хук поиска: основной сессии задачи напоминают, чем искать символ по дереву кода (scripts/search_guard.py)."""
from __future__ import annotations

import io
import json
import sys
import unittest
from unittest import mock

from helpers import ProjectCase, aiflow

import search_guard

WT = "C:/repo/.claude/worktrees/a"


class WhatIsRefused(unittest.TestCase):
    """Команды взяты из настоящих сессий исполнителя."""

    def refused(self, command: str) -> bool:
        return search_guard.offending("Bash", {"command": command}) is not None

    def test_symbol_over_a_directory_or_the_tree_is_refused(self):
        for command in (
            r"git grep -n 'class EntryLink\b' -- src/Acme.Data/Entities",
            r"git grep -n 'class SourceChallengeException\|class UpstreamException' -- src/Acme.Contracts",
            "git grep -n IImageShrinker -- src/Acme.Contracts",
            "git grep -n IAboutService -- src/Acme.Api",               # каталог с точкой в имени — не файл
            "git grep -n IImageShrinker",                                  # без путей — весь репозиторий
            "git grep -n 'Task<SourceResponse>' -- src/Acme.Sources.Abstractions",
            r"git grep -ln 'ExtensionTypes\.' -- tests",
            "grep -n 'SourceImageDto(' -r src/Acme.Contracts",
            r"grep -rn 'syncChapters\|getBrowseItem' hooks/",
            r"grep -rn 'export function \(isVisible\|visible\|seesEntry\|hiddenFrom\)' .",
            "grep -rn 'function BrowseCard' browse",
            "cd frontend; grep -rn changeLanguage --include=*.ts --include=*.tsx ..",
            "rg -n useArcsPanel frontend/app/src",
            f"cd {WT} && git -C . grep -n sampleCh1En -- frontend/packages/api-client/src/mocks",
            "sed -n 1,20p a.cs; git grep -n 'class Forged' -- tests | head -3",   # вторая команда строки
        ):
            with self.subTest(command):
                self.assertTrue(self.refused(command))

    def test_literal_strings_are_searched_as_before(self):
        # правила проекта разрешают git grep для строки: сообщения, маршрута, ключа настройки
        for command in (
            r"""git grep -n '"/api/v1\|\$"/api/v1\|"api/v1/' -- 'src/Acme.Services.*' | head -5""",
            r"""grep -rn "name: 'Основное'\|'Основное…'" --include=*.tsx ..""",
            r"git grep -n 'Релизы\|Основное\|Изменить' -- docs/screens",
            r"grep -rn 'entry/:id' handlers/",
            "git grep -n 'no checks reported' -- src",
            "git grep -n recommendation -- docs",
        ):
            with self.subTest(command):
                self.assertFalse(self.refused(command))

    def test_named_files_logs_and_filters_are_not_a_tree_search(self):
        for command in (
            r"git grep -n 'ExtensionTypes\.' -- tests/Acme.Services.Sources.Tests/ExtensionIndexTests.cs | head -5",
            "git grep -n GetBrowseImage -- src/Acme.Api/Controllers/BrowseController.cs src/Acme.Api/Program.cs",
            "grep -n MarkingShrinker tests/Acme.Api.Tests/Fakes.cs",            # не рекурсивный
            "sed -n 100,140p src/Acme.Services.Sources/SourceBrowser.cs",
            "cat src/Acme.Data/Entities/EntryLink.cs",
            "dotnet build 2>&1 | grep -n EntryLink",                               # фильтр вывода
            'grep -rn EntryLink "$CLAUDE_JOB_DIR/tmp"',
            "grep -rn EntryLink /tmp/acme-check",
            "git log --oneline -5; git status --short",
            "git grep -n IImageShrinker -- src  # explore failed: the subagent returned nothing",
        ):
            with self.subTest(command):
                self.assertFalse(self.refused(command))

    def test_disk_says_whether_a_path_is_a_file(self):
        import tempfile
        from pathlib import Path
        with tempfile.TemporaryDirectory() as tmp:
            (Path(tmp) / "pkg.v2").mkdir()            # каталог, похожий на файл с расширением
            (Path(tmp) / "Makefile").write_text("", encoding="utf-8")  # файл без расширения
            deny = search_guard.offending
            self.assertIsNotNone(deny("Bash", {"command": "git grep -n IImageShrinker -- pkg.v2"}, tmp))
            self.assertIsNone(deny("Bash", {"command": "git grep -n IImageShrinker -- Makefile"}, tmp))
            self.assertIsNotNone(deny("Bash", {"command": "git grep -n IImageShrinker -- Makefile"}))  # диска нет: по виду

    def test_heredoc_body_and_broken_quotes_do_not_trip_the_guard(self):
        script = "python - <<'EOF'\nimport re\ns = 'git grep -n IImageShrinker -- src'\nEOF\ngit status"
        self.assertFalse(self.refused(script))
        self.assertFalse(self.refused("git grep -n 'IImageShrinker -- src"))  # строка не разобралась: пропускаем

    def test_grep_tool_is_judged_the_same_way(self):
        deny = search_guard.offending
        self.assertIsNotNone(deny("Grep", {"pattern": "sampleCh1En", "path": f"{WT}/frontend/packages"}))
        self.assertIsNotNone(deny("Grep", {"pattern": r"MarkingShrinker\(|new MarkingShrinker"}))
        self.assertIsNone(deny("Grep", {"pattern": "sampleCh1En", "path": f"{WT}/frontend/app/src/mocks/data.ts"}))
        self.assertIsNone(deny("Grep", {"pattern": "takes the whole series", "path": f"{WT}/frontend"}))
        self.assertIsNone(deny("Read", {"file_path": "a.cs"}))

    def test_what_looks_like_a_symbol(self):
        for pattern in ("IImageShrinker", "getBrowseItem", "class Forged", "export function setMockSession",
                        r"BrowseItem\b", "SourceImageDto(", "snake_case_name", "Task<SourceResponse>"):
            self.assertTrue(search_guard.symbol_like(pattern), pattern)
        for pattern in ("/api/v1", "no checks reported", "recommendation", "TODO", "Основное", "read-only", "x"):
            self.assertFalse(search_guard.symbol_like(pattern), pattern)


class Hook(ProjectCase):
    SID = "0f3c9a52-1111-4222-8333-444455556666"

    def run_hook(self, **data) -> dict | None:
        payload = {"session_id": self.SID, "hook_event_name": "PreToolUse", "tool_name": "Bash",
                   "tool_input": {"command": "git grep -n IImageShrinker -- src"}, **data}
        out = io.BytesIO()
        with mock.patch.object(sys, "stdin", io.StringIO(json.dumps(payload))), \
                mock.patch.object(sys, "stdout", mock.Mock(buffer=out)):
            self.assertEqual(search_guard.main(), 0)
        return json.loads(out.getvalue().decode("utf-8")) if out.getvalue() else None

    def guard(self, explorer: str = "project", mode: str = "note") -> None:
        aiflow.write_json(self.tmp / "home" / "guard" / f"{self.SID}.json",
                          {"project": str(self.root), "task": "a", "role": "worker", "mode": mode, "explorer": explorer})

    def after(self, **data) -> dict | None:
        return self.run_hook(hook_event_name="PostToolUse", **data)

    def test_command_runs_and_a_reminder_comes_with_its_output(self):
        # отказ стоил бы цикла модели на вызов, который уже написан: по умолчанию команда выполняется
        self.guard()
        self.assertIsNone(self.run_hook())  # до команды хук молчит
        out = self.after()["hookSpecificOutput"]
        self.assertEqual(out["hookEventName"], "PostToolUse")
        text = out["additionalContext"]
        self.assertIn("git grep -n IImageShrinker -- src", text)
        self.assertIn("the LSP tool yourself", text)
        self.assertIn("ToolSearch, `select:LSP`", text)
        self.assertIn("the subagent that the project CLAUDE.md names for code search", text)
        self.assertIn("A search for a literal string and a search limited to named files are right", text)

    def test_later_reminders_are_one_line(self):
        self.guard()
        first, second = (self.after()["hookSpecificOutput"]["additionalContext"] for _ in range(2))
        self.assertIn("again (2 times in this session)", second)
        self.assertLess(len(second), len(first) / 3)

    def test_deny_mode_refuses_before_the_command(self):
        self.guard(mode="deny")
        out = self.run_hook()["hookSpecificOutput"]
        self.assertEqual((out["hookEventName"], out["permissionDecision"]), ("PreToolUse", "deny"))
        why = out["permissionDecisionReason"]
        self.assertIn("git grep -n IImageShrinker -- src", why)
        self.assertIn("# explore failed: <why>", why)
        self.assertIsNone(self.after())  # и после команды уже не напоминает

    def test_plugin_explorer_is_named_when_the_project_has_none(self):
        self.guard(explorer="aiflow")
        self.assertIn("aiflow:explorer", self.after()["hookSpecificOutput"]["additionalContext"])

    def test_subagent_searches_as_it_likes(self):
        for mode in ("note", "deny"):
            self.guard(mode=mode)
            self.assertIsNone(self.run_hook(agent_id="agent-1", agent_type="Explore"))
            self.assertIsNone(self.after(agent_id="agent-1", agent_type="Explore"))

    def test_session_that_is_not_a_task_is_left_alone(self):
        self.assertIsNone(self.after())  # сессии нет в списке: обычная сессия пользователя
        self.guard()
        self.assertIsNone(self.after(session_id="another-session-0000"))

    def test_other_commands_pass(self):
        self.guard()
        self.assertIsNone(self.after(tool_input={"command": "git status --short"}))
        self.assertIsNone(self.after(tool_input={"command": "git grep -n 'no checks reported' -- src"}))
        self.assertIsNone(self.after(tool_name="Read", tool_input={"file_path": "a.cs"}))


class Tests(unittest.TestCase):
    """С заданной командой тестов прямой запуск раннера отклоняется; запуск командой проекта — нет."""

    def found(self, command: str) -> str | None:
        return search_guard.test_offending("Bash", {"command": command})

    def test_direct_runners_are_found(self):
        for command in (
            'timeout 15m dotnet test tests/Billing.Service.Tests -c Release --no-build --filter "A"',
            "cd .claude/worktrees/a && dotnet test", "dotnet.exe test", "pytest -k slow", "python -m pytest tests",
            "uv run pytest", "npm test", "CI=1 pnpm test", "npm run test:unit", "npx vitest run a.test.ts",
            "go test ./...", "cargo test", "./gradlew test", "timeout -k 5s 10m jest",
        ):
            with self.subTest(command):
                self.assertIsNotNone(self.found(command))

    def test_other_commands_are_not_runners(self):
        for command in (
            'MSYS_NO_PATHCONV=1 docker run --rm -v "$(pwd -W):/src:ro" project-tests --filter "A"',
            "tests/docker/test.sh --filter A", "dotnet build -c Release", "dotnet format --verify-no-changes",
            "npm run build", "npm install", "go build ./...", "git grep -n dotnet -- ci.yml", "echo dotnet test",
            "cat check.log | grep -c Failed",
        ):
            with self.subTest(command):
                self.assertIsNone(self.found(command))


class TestHook(ProjectCase):
    SID, run_hook, after = Hook.SID, Hook.run_hook, Hook.after

    def guard(self, explorer: str = "aiflow", mode: str = "note", tests: str = "docker run --rm t {args}") -> None:
        info = {"project": str(self.root), "task": "a", "role": "worker", "mode": mode, "explorer": explorer}
        if tests:
            info["test_command"] = tests
        aiflow.write_json(self.tmp / "home" / "guard" / f"{self.SID}.json", info)

    def test_direct_run_is_refused_with_the_project_command(self):
        self.guard()
        for extra in ({}, {"agent_id": "agent-1", "agent_type": "general-purpose"}):  # и сабагенту тоже
            out = self.run_hook(tool_input={"command": "timeout 5m dotnet test --filter A"}, **extra)["hookSpecificOutput"]
            self.assertEqual(out["permissionDecision"], "deny")
            self.assertIn("`docker run --rm t {args}`", out["permissionDecisionReason"])
            self.assertIn("in place of {args}", out["permissionDecisionReason"])

    def test_project_command_and_other_commands_pass(self):
        self.guard()
        self.assertIsNone(self.run_hook(tool_input={"command": "docker run --rm t --filter A"}))
        self.assertIsNone(self.run_hook(tool_input={"command": "dotnet build"}))

    def test_search_guard_off_still_guards_the_tests(self):
        self.guard(mode="off")
        self.assertIsNotNone(self.run_hook(tool_input={"command": "pytest"}))
        self.assertIsNone(self.after())  # поиск при off не напоминается

    def test_without_a_test_command_tests_run_as_usual(self):
        self.guard(tests="")
        self.assertIsNone(self.run_hook(tool_input={"command": "dotnet test"}))

    def test_a_test_command_that_runs_the_tests_here_is_not_refused(self):
        # test_command «dotnet test»: отклонив раннер, хук отклонил бы и саму команду проекта
        for tests in ("dotnet test", "dotnet test Server.sln {args}", "cd tests && python -m pytest {args}"):
            with self.subTest(tests):
                self.guard(tests=tests)
                self.assertIsNone(self.run_hook(tool_input={"command": "dotnet test --filter A"}))
                self.assertIsNone(self.run_hook(tool_input={"command": "cd tests && python -m pytest -k a"}))


class GuardList(ProjectCase):
    """Очередь ведёт список сессий задач, по которому хук отличает их от прочих сессий на машине."""

    def files(self) -> dict[str, dict]:
        folder = self.tmp / "home" / "guard"
        return {p.stem: aiflow.read_json(p) for p in folder.glob("*.json")} if folder.is_dir() else {}

    def start(self) -> str:
        self.add("a")
        self.tick()
        t = self.task("a")
        t["sessions"]["planner"][0]["session_id"] = "uuid-planner-0001"
        self.store.save_task(t)
        self.tick()
        return "uuid-planner-0001"

    def test_session_of_a_running_task_is_listed(self):
        sid = self.start()
        # root — рабочая копия сессии: вне её ограда записи (write_fence.py) не даёт писать
        root = self.task("a")["sessions"]["planner"][0].get("cwd") or str(self.root)
        self.assertEqual(self.files(), {sid: {"project": str(self.root), "task": "a", "role": "planner", "mode": "deny",
                                              "explorer": "aiflow", "root": root}})

    def test_finished_task_leaves_the_list(self):
        self.start()
        self.patch("a", state="merged")
        self.tick()
        self.assertEqual(self.files(), {})

    def test_setting_chooses_the_mode(self):
        sid = self.start()
        for value, mode in ((True, "deny"), ("note", "note"), ("deny", "deny"), ("что-то", "deny")):
            self.set_config(search_guard=value)
            self.tick()
            self.assertEqual(self.files()[sid]["mode"], mode, value)
        # об отказе сессии сказано заранее только там, где отказ есть
        self.assertIn("aiflow refuses a search for a symbol", aiflow.search_rule({"search_guard": "deny"}))
        self.assertIn("aiflow refuses", aiflow.search_rule({}))  # по умолчанию — deny
        self.assertNotIn("aiflow refuses", aiflow.search_rule({"search_guard": "note"}))
        # LSP назван первым — раньше сабагента
        rule = aiflow.search_rule({})
        self.assertLess(rule.index("LSP tool"), rule.index("aiflow:explorer"))
        for value in (False, "off"):  # поиск не ограждается, а сессия в списке остаётся — ради ограды записи
            self.set_config(search_guard=value)
            self.tick()
            self.assertEqual(self.files()[sid]["mode"], "off", value)

    def test_test_command_goes_to_the_list_and_into_the_prompt(self):
        sid = self.start()
        self.set_config(test_command="docker  run --rm t {args}", search_guard="off")
        self.tick()
        self.assertEqual(self.files()[sid]["test_command"], "docker run --rm t {args}")
        self.assertEqual(self.files()[sid]["mode"], "off")
        rule = aiflow.with_search_rule(f"x\n{aiflow.TASK_END}\nrest", self.store.config())
        self.assertIn("Tests of this project run only with this command", rule)
        self.assertIn("In place of {args}", rule)
        self.assertEqual(aiflow.test_rule({}), "")
        self.set_config(test_command="")
        self.tick()
        self.assertNotIn("test_command", self.files()[sid])

    def test_other_projects_sessions_are_not_touched(self):
        other = self.tmp / "home" / "guard" / "uuid-of-another-project.json"
        aiflow.write_json(other, {"project": "D:/elsewhere", "task": "x", "role": "worker", "explorer": "aiflow"})
        self.start()
        self.patch("a", state="merged")
        self.tick()
        self.assertEqual(list(self.files()), ["uuid-of-another-project"])


if __name__ == "__main__":
    unittest.main()
