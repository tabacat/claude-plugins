"""Версия плагина в настройках, проверка и установка обновления."""
from __future__ import annotations

import json
import tempfile
import threading
import unittest
from pathlib import Path

from helpers import ProjectCase

import aiflow_actions as act
import aiflow_core as core
import aiflow_service as svc
import aiflow_tools as tools

SHA = "a" * 40


class FakeModels:
    def get(self, refresh: bool = False):
        return [], None


class VersionInfoTests(unittest.TestCase):
    def setUp(self):
        self.tmp = Path(tempfile.mkdtemp())
        self.addCleanup(lambda: __import__("shutil").rmtree(self.tmp, ignore_errors=True))
        self.known = self.tmp / "known.json"

    def install(self, mkt="acme-market", build="abcdef123456") -> Path:
        root = self.tmp / "plugins" / "cache" / mkt / "aiflow" / build
        root.mkdir(parents=True, exist_ok=True)
        return root

    def test_github_marketplace_gives_a_commit_url(self):
        self.known.write_text(json.dumps({"acme-market": {"source": {"source": "github", "repo": "acme/webshop"}}}), encoding="utf-8")
        info = core.version_info(self.install(), "abcdef123456", self.known)
        self.assertEqual(info["commit_url"], "https://github.com/acme/webshop/commit/abcdef123456")
        self.assertEqual((info["marketplace"], info["repo"]), ("acme-market", "acme/webshop"))

    def test_git_source_is_parsed_from_the_url(self):
        self.known.write_text(json.dumps({"acme-market": {"source": {"source": "git", "url": "git@github.com:acme/webshop.git"}}}), encoding="utf-8")
        self.assertEqual(core.version_info(self.install(), "abcdef123456", self.known)["repo"], "acme/webshop")

    def test_repository_run_is_dev_without_url(self):
        info = core.version_info(self.tmp / "repo" / "plugins" / "aiflow", "dev", self.known)
        self.assertEqual((info["build"], info["commit_url"], info["repo"]), ("dev", None, None))
        self.assertTrue(info["reason"])

    def test_unknown_marketplace_has_no_url(self):
        for content in (None, "not json", json.dumps({"other": {}}), json.dumps({"acme-market": {"source": {"source": "git", "url": "https://example.org/x/y.git"}}})):
            if content is not None:
                self.known.write_text(content, encoding="utf-8")
            info = core.version_info(self.install(), "abcdef123456", self.known)
            self.assertIsNone(info["commit_url"], content)
            self.assertTrue(info["reason"])


class UpdateActionsTests(ProjectCase):
    def setUp(self):
        super().setUp()
        self.key = svc.project_key(self.root)
        self.actions = act.Actions(lambda: {self.key: self.store}, threading.Event(), models={self.key: FakeModels()})
        self.info = {"build": "abcdef123456", "marketplace": "acme-market", "repo": "acme/webshop",
                     "commit_url": "https://github.com/acme/webshop/commit/abcdef123456", "reason": ""}
        self.patches = {}
        self.fake(core, "version_info", lambda *a, **k: dict(self.info))

    def fake(self, module, name, value):
        if (module, name) not in self.patches:
            self.patches[(module, name)] = getattr(module, name)
            self.addCleanup(setattr, module, name, self.patches[(module, name)])
        setattr(module, name, value)

    def run_action(self, origin="panel", **body):
        return self.actions.run({"project": self.key, **body}, origin=origin)

    def test_registry_marks_both_actions_local_only(self):
        for name in ("check_update", "update_plugin"):
            self.assertIn(name, act.REGISTRY)
            self.assertNotIn(name, act.REMOTE_ACTIONS)

    def test_settings_version_only_updatable_from_the_panel(self):
        code, local = self.run_action(action="get_settings")
        self.assertEqual(code, 200)
        self.assertTrue(local["version"]["can_update"])
        self.assertEqual(local["version"]["commit_url"], self.info["commit_url"])
        _, remote = self.run_action(origin="remote:bob", action="get_settings")
        self.assertFalse(remote["version"]["can_update"])

    def test_get_version_does_not_need_the_model_list(self):
        class BrokenModels:
            def get(self, refresh=False):
                raise AssertionError("model list must not be touched")
        self.actions = act.Actions(lambda: {self.key: self.store}, threading.Event(), models={self.key: BrokenModels()})
        code, data = self.actions.run({"action": "get_version"}, origin="panel")
        self.assertEqual(code, 200)
        self.assertEqual(data["version"]["build"], "abcdef123456")
        self.assertTrue(data["version"]["can_update"])

    def test_get_version_is_local_only(self):
        self.assertIn("get_version", act.REGISTRY)
        self.assertNotIn("get_version", act.REMOTE_ACTIONS)
        code, data = self.actions.run({"action": "get_version"}, origin="remote:bob")
        self.assertNotEqual(code, 200)
        self.assertNotIn("version", data)

    def test_check_update_compares_by_prefix(self):
        self.fake(tools, "latest_commit", lambda repo: "abcdef123456" + "0" * 28)
        self.assertFalse(self.run_action(action="check_update")[1]["update"])
        self.fake(tools, "latest_commit", lambda repo: SHA)
        code, data = self.run_action(action="check_update")
        self.assertEqual((code, data["update"], data["latest_url"]), (200, True, f"https://github.com/acme/webshop/commit/{SHA}"))

    def test_check_update_failure_is_400(self):
        def boom(repo):
            raise core.AiflowError("no network")
        self.fake(tools, "latest_commit", boom)
        self.assertEqual(self.run_action(action="check_update"), (400, {"error": "no network"}))

    def test_update_runs_the_plugin_update_and_reports_failure(self):
        calls = []
        self.fake(tools, "update_plugin", lambda mkt: calls.append(mkt) or "done")
        self.assertEqual(self.run_action(action="update_plugin"), (200, {"ok": True, "output": "done"}))
        self.assertEqual(calls, ["acme-market"])

        def boom(mkt):
            raise core.AiflowError("claude: failed")
        self.fake(tools, "update_plugin", boom)
        self.assertEqual(self.run_action(action="update_plugin"), (400, {"error": "claude: failed"}))


class VersionRouteTests(unittest.TestCase):
    def test_api_version_answers_with_no_projects(self):
        import urllib.request
        import aiflow_ui
        real = core.version_info
        core.version_info = lambda *a, **k: {"build": "abc", "marketplace": "m", "repo": "a/b", "commit_url": None, "reason": ""}
        self.addCleanup(setattr, core, "version_info", real)
        srv, _ = aiflow_ui.start_server(lambda: [], 0, threading.Event(), service=True)
        self.addCleanup(srv.server_close)
        self.addCleanup(srv.shutdown)
        with urllib.request.urlopen(f"http://127.0.0.1:{srv.server_address[1]}/api/version", timeout=10) as r:
            self.assertEqual(r.status, 200)
            data = json.loads(r.read())
        self.assertEqual(data["version"]["build"], "abc")
        self.assertTrue(data["version"]["can_update"])


class GithubUrlTests(unittest.TestCase):
    def test_only_github_com_hosts_count(self):
        for url in ("https://github.com/acme/webshop", "https://github.com/acme/webshop.git", "git@github.com:acme/webshop.git",
                    "ssh://git@github.com/acme/webshop"):
            self.assertEqual(core.github_repo_of(url), "acme/webshop", url)
        for url in ("https://notgithub.com/acme/webshop", "https://example.org/github.com/acme/webshop", ""):
            self.assertIsNone(core.github_repo_of(url), url)


class ToolsTests(unittest.TestCase):
    def fake_run(self, rc, out):
        class P:
            returncode, stdout, stderr = rc, out, ""
        calls = []
        real_run, real_need = tools.run, tools.need
        tools.need = lambda name: name
        tools.run = lambda cmd, **kw: calls.append(cmd) or P()
        self.addCleanup(setattr, tools, "run", real_run)
        self.addCleanup(setattr, tools, "need", real_need)
        return calls

    def test_latest_commit_parses_ls_remote(self):
        calls = self.fake_run(0, f"{SHA}\tHEAD\n")
        self.assertEqual(tools.latest_commit("acme/webshop"), SHA)
        self.assertEqual(calls[0], ["git", "ls-remote", "https://github.com/acme/webshop.git", "HEAD"])

    def test_latest_commit_failure_raises(self):
        for rc, out in ((1, "fatal: unable to access"), (0, "")):
            self.fake_run(rc, out)
            with self.assertRaises(core.AiflowError):
                tools.latest_commit("acme/webshop")

    def test_update_runs_both_commands_in_order_and_stops_on_failure(self):
        calls = []

        class P:
            def __init__(self, rc, out):
                self.returncode, self.stdout, self.stderr = rc, out, ""

        results = [P(0, "synced"), P(1, "boom")]
        real_run, real_need = tools.run, tools.need
        tools.need = lambda name: name
        tools.run = lambda cmd, **kw: calls.append(cmd[1:]) or results.pop(0)
        self.addCleanup(setattr, tools, "run", real_run)
        self.addCleanup(setattr, tools, "need", real_need)
        with self.assertRaises(core.AiflowError) as cm:
            tools.update_plugin("acme-market")
        self.assertEqual(calls, [["plugin", "marketplace", "update", "acme-market"], ["plugin", "update", "aiflow@acme-market"]])
        self.assertIn("boom", str(cm.exception))


if __name__ == "__main__":
    unittest.main()
