"""Язык интерфейса в панели: настройка из панели, /api/state, тексты сервера панели и страницы приложения."""
from __future__ import annotations

import json
import os
import threading
import unittest
import urllib.error
import urllib.request

from helpers import ProjectCase, aiflow


class PanelLanguage(ProjectCase):
    def setUp(self):
        super().setUp()
        self.addCleanup(os.environ.__setitem__, "AIFLOW_LANG", os.environ.get("AIFLOW_LANG", "ru"))
        os.environ.pop("AIFLOW_LANG", None)
        import aiflow_service as svc
        import aiflow_ui
        self.svc = svc
        self.srv, _ = aiflow_ui.start_server(lambda: [self.store], 0, threading.Event(), service=True)
        self.addCleanup(self.srv.server_close)
        self.addCleanup(self.srv.shutdown)
        self.base = f"http://127.0.0.1:{self.srv.server_address[1]}"

    def get(self, path: str) -> tuple[str, bytes]:
        with urllib.request.urlopen(self.base + path, timeout=10) as r:
            return r.headers.get("Content-Type"), r.read()

    def post(self, body: dict, token: str | None = None) -> tuple[int, dict]:
        req = urllib.request.Request(self.base + "/api/action", data=json.dumps(body).encode("utf-8"), method="POST",
                                     headers={"Content-Type": "application/json",
                                              "X-Aiflow-Token": self.svc.panel_token() if token is None else token})
        try:
            with urllib.request.urlopen(req, timeout=10) as r:
                return r.status, json.loads(r.read())
        except urllib.error.HTTPError as e:
            return e.code, json.loads(e.read() or b"{}")

    def state_lang(self) -> str:
        return json.loads(self.get("/api/state")[1])["lang"]

    def test_the_setting_in_the_panel_switches_the_whole_service(self):
        self.assertEqual(self.post({"action": "set_lang", "value": "ru"}), (200, {"ok": True, "lang": "ru"}))
        self.assertEqual(aiflow.read_json(aiflow.aiflow_home() / "config.json", {})["lang"], "ru")
        self.assertEqual(self.state_lang(), "ru")
        self.assertEqual(aiflow.build_state(self.store)["lang"], "ru")
        # проект не нужен: язык один на все проекты
        self.assertEqual(self.post({"action": "set_lang", "value": "en", "project": "no-such-project"})[0], 200)
        self.assertEqual(self.state_lang(), "en")
        code, data = self.post({"action": "set_lang", "value": "de"})
        self.assertEqual(code, 400)
        self.assertIn("de", data["error"])
        self.assertEqual(self.state_lang(), "en")

    def test_a_link_from_the_panel_opens_in_the_default_browser(self):
        # так было: панель — окно приложения Edge, браузер по умолчанию Firefox, а PR открывались в Edge
        import aiflow_ui
        from unittest import mock
        with mock.patch.object(aiflow_ui.sys, "platform", "win32"), \
                mock.patch.object(aiflow_ui.os, "startfile", create=True) as opened, \
                mock.patch.dict(aiflow_ui.os.environ, {"BROWSER": "true"}):
            self.assertEqual(self.post({"action": "open_url", "value": "https://github.com/o/r/pull/1"}),
                             (200, {"ok": True}))
            self.assertEqual(self.post({"action": "open_url", "value": "file:///C:/Windows/notepad.exe"})[0], 400)
            self.assertEqual(self.post({"action": "open_url", "value": "https://x"}, token="wrong")[0], 403)
        opened.assert_called_once_with("https://github.com/o/r/pull/1")
        self.assertIn('action: "open_url"', self.get("/")[1].decode("utf-8"))
        self.assertFalse(aiflow_ui.open_url("javascript:alert(1)"))

    def test_the_setting_needs_the_panel_token(self):
        self.assertEqual(self.post({"action": "set_lang", "value": "ru"}, token="wrong")[0], 403)
        self.assertEqual(self.state_lang(), "en")

    def test_server_texts_follow_the_language(self):
        os.environ["AIFLOW_LANG"] = "en"
        self.assertEqual(self.post({"action": "nope"}), (400, {"error": "unknown action"}))
        self.add("a", state="merged")
        self.assertEqual(self.post({"action": "amend", "id": "a", "value": "x"})[1]["error"],
                         "the task is already finished — give a new one")
        page = self.get("/")[1].decode("utf-8")
        self.assertIn('<html lang="en">', page)
        self.assertIn('<meta name="aiflow-lang" content="en">', page)
        os.environ["AIFLOW_LANG"] = "ru"
        self.assertEqual(self.post({"action": "nope"}), (400, {"error": "неизвестное действие"}))
        self.assertIn('<html lang="ru">', self.get("/")[1].decode("utf-8"))

    def test_config_event_from_the_panel_is_written_in_the_language(self):
        os.environ["AIFLOW_LANG"] = "en"
        self.assertEqual(self.post({"action": "set_description", "value": "shared packages"})[0], 200)
        texts = [e["text"] for e in aiflow.build_state(self.store)["events"]]
        self.assertIn("project description: shared packages (from the panel)", texts)

    def test_installable_app_texts_follow_the_language(self):
        os.environ["AIFLOW_LANG"] = "en"
        m = json.loads(self.get("/manifest.webmanifest")[1])
        self.assertEqual(m["lang"], "en")
        self.assertIn("task queue", m["description"])
        offline = self.get("/offline.html")[1].decode("utf-8")
        self.assertIn('<html lang="en">', offline)
        self.assertIn('<main lang="en">', offline)       # английский виден
        self.assertIn('<main lang="ru" hidden>', offline)  # русский спрятан, но есть: страница живёт в кэше
        os.environ["AIFLOW_LANG"] = "ru"
        self.assertEqual(json.loads(self.get("/manifest.webmanifest")[1])["lang"], "ru")
        offline = self.get("/offline.html")[1].decode("utf-8")
        self.assertIn('<main lang="ru">', offline)
        self.assertIn('<main lang="en" hidden>', offline)

    def test_chat_preview_page_follows_the_language(self):
        os.environ["AIFLOW_LANG"] = "en"
        page = self.get("/app-preview")[1].decode("utf-8")
        self.assertIn('<html lang="en">', page)
        self.assertIn("chat interface preview", page)
        self.assertNotIn("__NOTE__", page)


if __name__ == "__main__":
    unittest.main()
