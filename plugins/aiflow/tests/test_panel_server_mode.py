"""Панель для aiflow-server: заполнители страницы, CSP, файлы PWA в web/ и заглушка API сервера."""
from __future__ import annotations

import json
import os
import re
import threading
import unittest
import urllib.error
import urllib.request
from pathlib import Path

from helpers import ProjectCase

HERE = Path(__file__).resolve().parent
PAGE = HERE.parent / "scripts" / "ui.html"
WEB = HERE.parent / "web"
REGENERATE = "python -X utf8 plugins/aiflow/scripts/aiflow_pwa.py --write-web"
PLACEHOLDERS = ("__AIFLOW_MODE__", "__AIFLOW_TOKEN__", "__AIFLOW_LANG__", "__AIFLOW_NONCE__")


def nonce_of(csp: str) -> str:
    m = re.search(r"script-src 'nonce-([^']+)'", csp)
    return m.group(1) if m else ""


class PageContract(unittest.TestCase):
    """Сервер подставляет значения обычной заменой строк: страница должна работать после неё."""

    html = PAGE.read_text(encoding="utf-8")

    def test_placeholders_are_in_the_page(self):
        for name in PLACEHOLDERS:
            self.assertIn(name, self.html)
        self.assertIn('<meta name="aiflow-mode" content="__AIFLOW_MODE__">', self.html)

    def test_base_branch_ci_chip_and_legend_row(self):
        self.assertIn('const BASE_SUFFIX = "#base"', self.html)
        self.assertIn("data-ci=\"${esc(p.key + BASE_SUFFIX)}\"", self.html)
        self.assertIn("function basePopHTML", self.html)
        self.assertIn('data-en="CI/CD of the main branch', self.html)

    def test_every_script_carries_the_nonce(self):
        tags = re.findall(r"<script\b[^>]*>", self.html)
        self.assertTrue(tags)
        for tag in tags:
            self.assertIn('nonce="__AIFLOW_NONCE__"', tag)

    def test_nothing_that_the_strict_csp_blocks(self):
        # обработчик атрибутом (и в разметке, и в строках для innerHTML); свойство el.onclick = fn — можно
        self.assertEqual(re.findall(r"\son\w+\s*=\s*[\"']", self.html), [])
        for bad in ("javascript:", "eval(", "new Function", "setTimeout(\"", "setTimeout('", "setInterval(\""):
            self.assertNotIn(bad, self.html)
        # ни скриптов, ни шрифтов, ни картинок с чужих адресов
        self.assertEqual(re.findall(r"(?:src|href)\s*=\s*[\"']https?:", self.html), [])
        self.assertEqual(re.findall(r"url\(\s*[\"']?https?:|@import", self.html), [])


class LocalService(ProjectCase):
    def setUp(self):
        super().setUp()
        import aiflow_ui
        self.srv, _ = aiflow_ui.start_server(lambda: [self.store], 0, threading.Event())
        self.addCleanup(self.srv.server_close)
        self.addCleanup(self.srv.shutdown)

    def get(self, path: str):
        with urllib.request.urlopen(f"http://127.0.0.1:{self.srv.server_address[1]}{path}", timeout=10) as r:
            return r.headers, r.read().decode("utf-8")

    def test_the_local_panel_runs_under_the_server_csp_with_a_fresh_nonce(self):
        headers, page = self.get("/")
        self.assertNotIn("__AIFLOW_", page)
        self.assertIn('<meta name="aiflow-mode" content="local">', page)
        csp = headers.get("Content-Security-Policy") or ""
        nonce = nonce_of(csp)
        self.assertTrue(nonce)
        self.assertIn(f'<script nonce="{nonce}">', page)
        for part in ("default-src 'self'", "worker-src 'self'", "style-src 'self' 'unsafe-inline'", "img-src 'self' data:",
                     "connect-src 'self'", "manifest-src 'self'", "object-src 'none'", "base-uri 'none'",
                     "frame-ancestors 'none'"):
            self.assertIn(part, csp)
        again = nonce_of(self.get("/")[0].get("Content-Security-Policy") or "")
        self.assertTrue(again)
        self.assertNotEqual(nonce, again)

    def test_fonts_are_served_from_the_fonts_folder_only(self):
        import urllib.error
        for name in ("mona-sans-vf.woff2", "inter-variable.woff2"):
            with self.subTest(name):
                with urllib.request.urlopen(f"http://127.0.0.1:{self.srv.server_address[1]}/fonts/{name}", timeout=10) as r:
                    self.assertEqual(r.headers.get("Content-Type"), "font/woff2")
                    self.assertTrue(r.read().startswith(b"wOF2"))
        for bad in ("nope.woff2", "..%2Fmanifest.en.webmanifest", "%2e%2e/icon-192.png", "mona-sans-vf.woff2/.."):
            with self.subTest(bad):
                with self.assertRaises(urllib.error.HTTPError) as cm:
                    self.get(f"/fonts/{bad}")
                self.assertEqual(cm.exception.code, 404)

    def test_the_server_csp_has_no_worker_rule(self):
        import aiflow_ui
        self.assertNotIn("worker-src", aiflow_ui.panel_csp("n", worker=False))
        self.assertIn("script-src 'nonce-n'", aiflow_ui.panel_csp("n", worker=False))


class WebFiles(unittest.TestCase):
    """web/ — файлы для aiflow-server: побайтно то, что генерирует aiflow_pwa."""

    def test_web_files_equal_the_generator(self):
        import aiflow_pwa
        for name, data in aiflow_pwa.web_assets().items():
            path = WEB / name
            self.assertTrue(path.is_file(), f"нет {path}; перегенерируйте: {REGENERATE}")
            self.assertEqual(path.read_bytes(), data, f"{name} устарел; перегенерируйте: {REGENERATE}")
        self.assertEqual(sorted(aiflow_pwa.web_assets()),
                         ["icon-192.png", "icon-512.png", "manifest.en.webmanifest", "manifest.ru.webmanifest"])

    def test_manifest_language_is_explicit(self):
        import aiflow_pwa
        self.assertEqual(os.environ.get("AIFLOW_LANG"), "ru")  # тесты идут на русском: язык процесса не мешает
        en, ru = json.loads(aiflow_pwa.manifest_json("en")), json.loads(aiflow_pwa.manifest_json("ru"))
        self.assertEqual((en["lang"], ru["lang"]), ("en", "ru"))
        self.assertIn("task queue", en["description"])
        self.assertIn("Очередь задач", ru["description"])
        self.assertEqual(json.loads(aiflow_pwa.manifest_json())["lang"], "ru")  # без языка — язык службы


class ServerStub(unittest.TestCase):
    """Smoke: страница в режиме server и ответы API, на которые она рассчитана."""

    def setUp(self):
        import server_panel_stub
        self.srv = server_panel_stub.make_server(0)
        threading.Thread(target=self.srv.serve_forever, daemon=True).start()
        self.addCleanup(self.srv.server_close)
        self.addCleanup(self.srv.shutdown)
        self.base = f"http://127.0.0.1:{self.srv.server_address[1]}"
        self.token = server_panel_stub.TOKEN

    def get(self, path: str):
        with urllib.request.urlopen(self.base + path, timeout=10) as r:
            return r.status, r.headers, r.read()

    def post(self, path: str, body: dict) -> tuple[int, dict]:
        req = urllib.request.Request(self.base + path, data=json.dumps(body).encode("utf-8"), method="POST",
                                     headers={"Content-Type": "application/json", "X-Aiflow-Token": self.token})
        try:
            with urllib.request.urlopen(req, timeout=10) as r:
                return r.status, json.loads(r.read())
        except urllib.error.HTTPError as e:
            return e.code, json.loads(e.read() or b"{}")

    def test_page_and_api(self):
        _, headers, body = self.get("/")
        page = body.decode("utf-8")
        self.assertNotIn("__AIFLOW_", page)
        self.assertIn('<meta name="aiflow-mode" content="server">', page)
        csp = headers.get("Content-Security-Policy")
        self.assertIn(f'<script nonce="{nonce_of(csp)}">', page)
        self.assertNotIn("worker-src", csp)

        state = json.loads(self.get("/api/state")[2])
        self.assertTrue(all(p["key"].startswith(p["node"]["id"] + "/") for p in state["projects"]))
        self.assertIn(False, [p["node"]["online"] for p in state["projects"]])
        self.assertTrue(json.loads(self.get("/api/nodes")[2])["nodes"])
        audit = json.loads(self.get("/api/audit?limit=50")[2])
        self.assertEqual(len(audit["rows"]), 50)
        more = json.loads(self.get(f"/api/audit?limit=50&before={audit['next']}")[2])
        self.assertNotEqual(more["rows"][0], audit["rows"][0])

        code, queued = self.post("/api/action", {"action": "set_reviewer_model", "project": "n1/webshop", "value": "a/b"})
        self.assertEqual((code, queued["queued"]), (202, True))
        seen = [json.loads(self.get(f"/api/commands/{queued['command']}")[2]) for _ in range(3)]
        self.assertEqual([c["status"] for c in seen], ["queued", "delivered", "done"])
        self.assertEqual(seen[-1]["result"]["reviewer_model"], "a/b")
        self.assertEqual(self.post("/api/nodes/n3/rename", {"name": ""})[0], 400)
        self.assertEqual(self.post("/api/nodes/n3/approve", {}), (200, {"ok": True}))


if __name__ == "__main__":
    unittest.main()
