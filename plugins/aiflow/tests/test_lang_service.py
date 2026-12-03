"""English interface of the service, the tray icon and the MCP widget (AIFLOW_LANG=en)."""
from __future__ import annotations

import contextlib
import io
import os
import re
import unittest
from pathlib import Path

from helpers import ProjectCase, aiflow


class EnglishCase(ProjectCase):
    def setUp(self):
        super().setUp()
        self.addCleanup(os.environ.__setitem__, "AIFLOW_LANG", os.environ.get("AIFLOW_LANG", "ru"))
        os.environ["AIFLOW_LANG"] = "en"


class ServiceNotifications(EnglishCase):
    """Results of aiflow://… addresses from notification buttons are said in English."""

    def setUp(self):
        super().setUp()
        import aiflow_service as svc
        self.svc = svc
        self.real_panel_action = svc.panel_action
        quiet = contextlib.redirect_stdout(io.StringIO())  # строки журнала службы
        quiet.__enter__()
        self.addCleanup(quiet.__exit__, None, None, None)
        self.toasts: list[str] = []
        self.answer = (True, "", {})
        for target, name, fake in (
                (svc, "ensure", lambda: {"port": 8765, "pid": 1}),
                (svc, "panel_token", lambda: "tok"),
                (svc, "panel_action", lambda base, action, tid, project, **extra: self.answer),
                (aiflow, "_toast", lambda title, text, link=None, actions=None: self.toasts.append(text))):
            self.addCleanup(setattr, target, name, getattr(target, name))
            setattr(target, name, fake)

    def test_action_results(self):
        self.svc.open_url("aiflow://approve?id=a&project=p1&k=tok")
        self.svc.open_url("aiflow://retry?id=a&project=p1&k=tok")
        self.assertEqual(self.toasts, ["a: the plan will be approved on the next queue pass", "a: retry queued"])

    def test_stale_button_and_failure(self):
        self.assertEqual(self.svc.open_url("aiflow://approve?id=a&project=p1&k=old"), 1)
        self.answer = (False, "no such task", {})
        self.assertEqual(self.svc.open_url("aiflow://retry?id=a&project=p1&k=tok"), 1)
        self.assertIn("out of date", self.toasts[0])
        self.assertEqual(self.toasts[1], "a: failed: no such task")

    def test_russian_stays(self):
        os.environ["AIFLOW_LANG"] = "ru"
        self.svc.open_url("aiflow://approve?id=a&project=p1&k=tok")
        self.assertEqual(self.toasts, ["a: план будет одобрен на ближайшем проходе очереди"])

    def test_panel_not_answering(self):
        import urllib.request

        def refuse(*a, **kw):
            raise OSError("refused")
        self.addCleanup(setattr, urllib.request, "urlopen", urllib.request.urlopen)
        urllib.request.urlopen = refuse
        ok, error, _ = self.real_panel_action("http://127.0.0.1:1/", "retry", "a", "p")
        self.assertEqual((ok, error), (False, "the panel does not answer: refused"))

    def test_new_settings_event(self):
        aiflow.write_json(self.root / ".aiflow" / "config.json", {"notify": "important"})
        with contextlib.redirect_stdout(io.StringIO()):
            self.svc._migrate_config(self.root)
        texts = [e["text"] for e in self.store.events() if e["kind"] == "config"]
        self.assertTrue(any("a setting from an earlier version" in t for t in texts), texts)
        self.assertFalse(any(re.search("[А-Яа-яЁё]", t.split(":")[0]) for t in texts), texts)


class Tray(unittest.TestCase):
    def test_menu_and_tooltip_follow_the_language(self):
        import aiflow_tray
        ps = aiflow_tray.TRAY_PS
        for en in ("'Open panel'", "'Stop aiflow'", '"Give a task: ', "'Waiting for you: open the task chat'",
                   "'aiflow: queue is empty'", '"aiflow: waiting for you: $n"'):
            self.assertIn(en, ps)
        self.assertIn("function Get-Lang", ps)
        self.assertIn("$env:AIFLOW_LANG", ps)
        # every Russian menu text has its English twin: a Russian string literal only inside T …
        for line in ps.splitlines():
            if re.search("[А-Яа-яЁё]", line) and not line.lstrip().startswith("#"):
                self.assertRegex(line, r"\(?T ['\"]", line)


class McpWidget(EnglishCase):
    def setUp(self):
        super().setUp()
        import aiflow_mcp
        self.mcp = aiflow_mcp
        self.addCleanup(setattr, aiflow_mcp, "load_projects", aiflow_mcp.load_projects)
        aiflow_mcp.load_projects = lambda: [{**aiflow.build_state(self.store), "key": "k1", "name": "demo"}]

    def ask(self, method, params=None):
        return self.mcp.handle({"jsonrpc": "2.0", "id": 1, "method": method, "params": params or {}})["result"]

    def test_tool_titles(self):
        titles = {t["name"]: t["title"] for t in self.ask("tools/list")["tools"]}
        self.assertEqual(titles, {"aiflow_tasks": "aiflow tasks", "aiflow_usage": "aiflow token usage"})
        os.environ["AIFLOW_LANG"] = "ru"
        titles = {t["name"]: t["title"] for t in self.ask("tools/list")["tools"]}
        self.assertEqual(titles["aiflow_tasks"], "Задачи aiflow")

    def test_tasks_result_carries_the_language(self):
        self.add("a")
        board = self.ask("tools/call", {"name": "aiflow_tasks", "arguments": {}})["structuredContent"]
        self.assertEqual((board["lang"], board["projects"][0]["tasks"][0]["id"]), ("en", "a"))
        os.environ["AIFLOW_LANG"] = "ru"
        board = self.ask("tools/call", {"name": "aiflow_tasks", "arguments": {}})["structuredContent"]
        self.assertEqual(board["lang"], "ru")

    def test_usage_series_and_coordinator_are_english(self):
        self.mcp.load_projects = lambda: [{"name": "demo", "key": "k1", "tasks": [
            {"id": "a", "title": "t", "cost": 3.0, "tokens": 30, "updated_at": aiflow.iso(),
             "usage": {"claude-opus-5-5": {"input": 1, "output": 2, "cost": 2.5},
                       "opencode-go/deepseek": {"cost": 0.5}}}],
            "coordinator": {"chats": [{"at": aiflow.iso(), "usage": {"x-model": {"output": 5, "cost": 1.0}}}]}}]
        use = self.ask("tools/call", {"name": "aiflow_usage", "arguments": {"days": 7}})["structuredContent"]
        self.assertEqual(use["lang"], "en")
        self.assertEqual(use["models"], ["Opus", "Reviewer", "Other"])
        self.assertEqual(set(use["by_day"][0]) - {"day"}, {"Opus", "Reviewer", "Other"})
        coord = [t for t in use["top"] if t["id"] == "coordinator"]
        self.assertEqual(coord[0]["title"], "“Give a task” chat")

    def test_widget_page_translates_with_T(self):
        page = self.mcp.APP_PAGE.read_text(encoding="utf-8")
        self.assertIn("function T(ru, en)", page)
        self.assertIn("setLang(data.lang)", page)
        for en in ('"Refresh"', '"Most expensive tasks"', '"By model"', '"Cache read"', '"M")', '" min ago"',
                   '"waiting for you"', '"Reviewer": "--s5"'):
            self.assertIn(en, page)
        script = page.split("<script>", 1)[1]
        for line in script.splitlines():
            code = line.split("//", 1)[0] if "//" in line and "://" not in line else line
            if re.search("[А-Яа-яЁё]", code) and "SERIES" not in code:
                self.assertIn("T(", code, line)

    def test_no_local_name_hides_the_translator(self):
        # Так было: в drawChart отступ графика назывался T = 8, вызов T(…) внутри падал, и график расхода не
        # рисовался вовсе. Имя T в скриптах страниц — только функция перевода.
        here = Path(__file__).resolve().parents[1] / "scripts"
        for name in ("mcp_app.html", "ui.html"):
            script = (here / name).read_text(encoding="utf-8")
            hidden = [m.group(0) for m in re.finditer(r"[^\w.]T\s*=(?!=)[^>]|[(,]\s*T\s*[,)](?!\s*=>)", script)]
            self.assertEqual(len(hidden), 1 if name == "ui.html" else 0, (name, hidden))


if __name__ == "__main__":
    unittest.main()
