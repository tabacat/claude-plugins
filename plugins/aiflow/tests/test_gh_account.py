"""gh_account проекта: gh aiflow и сессий задач идёт от аккаунта проекта, а не от активного аккаунта gh."""
from __future__ import annotations

import io
import os
import shutil
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path
from unittest import mock

import helpers  # noqa: F401 — путь к scripts и язык
import aiflow
import aiflow_core
import aiflow_tools


class Account(unittest.TestCase):
    def setUp(self):
        self.tmp = Path(tempfile.mkdtemp(prefix="aiflow-gh-"))
        self.addCleanup(shutil.rmtree, self.tmp, ignore_errors=True)
        self.root = self.tmp / "repo"
        self.wt = self.root / ".claude" / "worktrees" / "task" / "src"
        self.wt.mkdir(parents=True)
        aiflow.write_json(self.root / ".aiflow" / "config.json", {"gh_account": "anon-cat"})
        self.tokens = mock.patch.object(aiflow_core, "gh_token", side_effect=lambda login: f"tok-{login}")
        self.tokens.start()
        self.addCleanup(self.tokens.stop)
        self.clean_env = mock.patch.dict(os.environ, {}, clear=False)
        self.clean_env.start()
        self.addCleanup(self.clean_env.stop)
        os.environ.pop("GH_TOKEN", None)

    def test_account_is_found_from_the_root_and_from_a_worktree(self):
        self.assertEqual(aiflow_core.gh_account_for(self.root), "anon-cat")
        self.assertEqual(aiflow_core.gh_account_for(self.wt), "anon-cat")
        self.assertEqual(aiflow_core.gh_account_for(self.tmp), "")
        self.assertEqual(aiflow_core.gh_account_for(None), "")

    def test_bad_login_is_ignored(self):
        # логин уходит в команду оболочки (CLAUDE_ENV_FILE): ничего, кроме букв, цифр и дефиса
        aiflow.write_json(self.root / ".aiflow" / "config.json", {"gh_account": "x; rm -rf /"})
        self.assertEqual(aiflow_core.gh_account_for(self.root), "")

    def test_gh_calls_get_the_project_token(self):
        env, err = aiflow_core.gh_account_env(["C:/bin/gh.exe", "pr", "list"], self.wt, None)
        self.assertEqual((env["GH_TOKEN"], err), ("tok-anon-cat", ""))

    def test_other_commands_and_projects_without_an_account_are_untouched(self):
        self.assertEqual(aiflow_core.gh_account_env(["git", "push"], self.root, None), (None, ""))
        aiflow.write_json(self.root / ".aiflow" / "config.json", {"gh_account": ""})
        self.assertEqual(aiflow_core.gh_account_env(["gh", "pr", "list"], self.root, None), (None, ""))

    def test_explicit_token_wins(self):
        # бот ревью (review_identity: bot) передаёт свой GH_TOKEN — его не подменяем
        env, _ = aiflow_core.gh_account_env(["gh", "pr", "review"], self.root, {"GH_TOKEN": "bot"})
        self.assertEqual(env["GH_TOKEN"], "bot")

    def test_account_not_signed_in_stops_gh_instead_of_using_the_active_one(self):
        with mock.patch.object(aiflow_core, "gh_token", return_value=""):
            p = aiflow_core.run_tree(["gh", "pr", "create"], cwd=self.root)
        self.assertEqual(p.returncode, 1)
        self.assertIn("anon-cat", p.stderr)
        self.assertIn("gh auth login", p.stderr)


class SessionHook(unittest.TestCase):
    """Фоновые сессии окружение aiflow не наследуют: gh в них настраивает хук SessionStart."""

    def setUp(self):
        self.tmp = Path(tempfile.mkdtemp(prefix="aiflow-gh-"))
        self.addCleanup(shutil.rmtree, self.tmp, ignore_errors=True)
        self.root = self.tmp / "repo"
        (self.root / ".claude" / "worktrees" / "t").mkdir(parents=True)
        self.env_file = self.tmp / "env.sh"
        self.env_file.write_text("export A=1\n", encoding="utf-8")

    def hook(self, cwd: Path) -> str:
        args = aiflow.argparse.Namespace(hook=True)
        stdin = io.StringIO(aiflow.json.dumps({"cwd": str(cwd), "hook_event_name": "SessionStart"}))
        with mock.patch.dict(os.environ, {"CLAUDE_ENV_FILE": str(self.env_file)}), mock.patch.object(sys, "stdin", stdin):
            self.assertEqual(aiflow.cmd_gh_env(args, None), 0)
        return self.env_file.read_text(encoding="utf-8")

    def test_session_of_a_project_with_an_account_gets_a_gh_wrapper(self):
        aiflow.write_json(self.root / ".aiflow" / "config.json", {"gh_account": "anon-cat"})
        text = self.hook(self.root / ".claude" / "worktrees" / "t")
        self.assertTrue(text.startswith("export A=1\n"))  # чужие строки файла не трогаем
        self.assertIn("--user anon-cat", text)
        self.assertNotIn("tok-", text)  # токен не пишется в файл: gh берёт его в момент вызова

    def test_project_without_an_account_is_left_alone(self):
        aiflow.write_json(self.root / ".aiflow" / "config.json", {"gh_account": ""})
        self.assertEqual(self.hook(self.root), "export A=1\n")

    @unittest.skipUnless(shutil.which("bash"), "нужен bash")
    def test_wrapper_refuses_to_run_gh_when_the_account_is_not_signed_in(self):
        # gh-подделка: auth token для неизвестного аккаунта падает, любой другой вызов печатает GH_TOKEN
        fake = self.tmp / "bin"
        fake.mkdir()
        # write_bytes: строки LF на любой ОС (newline= у write_text есть только с Python 3.10)
        (fake / "gh").write_bytes(b'#!/bin/sh\nif [ "$1" = auth ]; then [ "$6" = good ] && echo tok-good && exit 0; '
                                  b'exit 1; fi\necho "token=$GH_TOKEN"\n')
        os.chmod(fake / "gh", 0o755)
        bash = shutil.which("bash")
        path = fake.as_posix()
        if os.name == "nt" and len(path) > 1 and path[1] == ":":
            path = "/" + path[0].lower() + path[2:]
        for login, want_code, want in (("good", 0, "token=tok-good"), ("bad", 1, "")):
            script = f'export PATH="{path}:$PATH"\n' + aiflow.gh_env_line(login) + "gh pr list\n"
            p = subprocess.run([bash, "-c", script], capture_output=True, text=True)
            self.assertEqual(p.returncode, want_code, p.stderr)
            self.assertEqual(p.stdout.strip(), want)


if __name__ == "__main__":
    unittest.main()


class Labels(unittest.TestCase):
    """GH.add_label: метки нет в репозитории — создать и поставить снова; не вышло — ошибка, а не тишина."""

    def setUp(self):
        self.tmp = Path(tempfile.mkdtemp(prefix="aiflow-labels-"))
        self.addCleanup(shutil.rmtree, self.tmp, ignore_errors=True)
        self.calls: list[tuple] = []
        self.repo_labels: set[str] = set()
        self.denied = False
        with mock.patch.object(aiflow_tools, "need", return_value="gh"):
            self.gh = aiflow_tools.GH(self.tmp)
        self.gh.call = self.fake

    def fake(self, *args, timeout=60):
        self.calls.append(args)
        if self.denied:
            return subprocess.CompletedProcess(args, 1, "", "GraphQL: Could not resolve to a Repository")
        if args[:2] == ("label", "create"):
            self.repo_labels.add(args[2])
            return subprocess.CompletedProcess(args, 0, "", "")
        if args[:2] == ("pr", "edit") and args[3] == "--add-label":
            if args[4] not in self.repo_labels:
                return subprocess.CompletedProcess(args, 1, "", f"could not add label: '{args[4]}' not found")
            return subprocess.CompletedProcess(args, 0, "", "")
        raise AssertionError(args)

    def test_a_missing_label_is_created_and_set(self):
        self.gh.add_label(1, "plan-approved")
        made = [c for c in self.calls if c[:2] == ("label", "create")]
        self.assertEqual(len(made), 1)
        self.assertEqual(made[0][2], "plan-approved")
        self.assertIn("0E8A16", made[0])  # цвет метки одобрения, как у aiflow init
        self.assertEqual([c[:2] for c in self.calls].count(("pr", "edit")), 2)

    def test_an_existing_label_is_set_without_creating(self):
        self.repo_labels.add("plan-approved")
        self.gh.add_label(1, "plan-approved")
        self.assertEqual(self.calls, [("pr", "edit", "1", "--add-label", "plan-approved")])

    def test_a_failure_is_an_error_not_silence(self):
        self.denied = True
        with self.assertRaises(aiflow.AiflowError) as e:
            self.gh.add_label(1, "plan-approved")
        self.assertIn("plan-approved", str(e.exception))
        self.assertIn("Could not resolve", str(e.exception))

    def test_approval_fails_loudly_when_the_label_cannot_be_set(self):
        store = mock.Mock()
        store.task.return_value = {"id": "a", "pr": 1}
        store.config.return_value = {"labels": {"approved": "plan-approved"}}
        self.gh.pr = lambda n, fields: {"body": "## Goal\nx\n"}
        self.denied = True
        with self.assertRaises(aiflow.AiflowError):
            aiflow_core.approve_plan(store, "a", self.gh)


class Reviewer(unittest.TestCase):
    """gh внутри opencode-ревьюера (gh pr view, gh pr diff) идёт от аккаунта проекта, а не от активного."""

    def setUp(self):
        import review
        self.review = review
        self.tmp = Path(tempfile.mkdtemp(prefix="aiflow-rev-"))
        self.addCleanup(shutil.rmtree, self.tmp, ignore_errors=True)
        self.root = self.tmp / "repo"
        (self.root / ".aiflow").mkdir(parents=True)
        tokens = mock.patch.object(aiflow_core, "gh_token", side_effect=lambda login: f"tok-{login}")
        tokens.start()
        self.addCleanup(tokens.stop)
        env = mock.patch.dict(os.environ, {"GH_TOKEN": "bot"}, clear=False)
        env.start()
        self.addCleanup(env.stop)

    def env(self) -> dict:
        r = self.review.Runner("gh", "opencode", None, self.root)
        return self.review.reviewer_config(r, self.tmp)

    def test_project_account_token_goes_to_the_reviewer(self):
        aiflow.write_json(self.root / ".aiflow" / "config.json", {"gh_account": "anon-cat"})
        self.assertEqual(self.env()["GH_TOKEN"], "tok-anon-cat")

    def test_without_an_account_the_reviewer_has_no_token(self):
        aiflow.write_json(self.root / ".aiflow" / "config.json", {})
        self.assertNotIn("GH_TOKEN", self.env())
