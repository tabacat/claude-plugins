"""Клиент ноды aiflow-server: join, токен, снимки, команды, TLS, статус; проход очереди без claude и gh."""
from __future__ import annotations

import contextlib
import io
import json
import os
import re
import ssl
import subprocess
import tempfile
import threading
import time
import unittest
from pathlib import Path
from unittest import mock

from helpers import ProjectCase

import aiflow
import aiflow_actions
import aiflow_dispatcher
import aiflow_node
import aiflow_service as svc
import aiflow_ui
from node_server_stub import Stub, zulu
from test_protocol import PROTO, load, validate


def _openssl() -> str | None:
    try:
        return aiflow_node.openssl()
    except aiflow.AiflowError:
        return None


OPENSSL = _openssl()
needs_openssl = unittest.skipUnless(OPENSSL, "openssl is not available")

FAST = {"AIFLOW_NODE_HEARTBEAT": "60", "AIFLOW_NODE_PENDING_RETRY": "0.3", "AIFLOW_NODE_WAIT": "1",
        "AIFLOW_NODE_RETRY": "0.2"}


class NodeCase(ProjectCase):
    def setUp(self):
        super().setUp()
        for k, v in FAST.items():
            self.addCleanup(self._put_env, k, os.environ.get(k))
            os.environ[k] = v
        self.key = svc.project_key(self.root)
        self.roots = {self.key: self.store}

    @staticmethod
    def _put_env(k, v):
        if v is None:
            os.environ.pop(k, None)
        else:
            os.environ[k] = v

    def stub(self, **kw) -> Stub:
        s = Stub(OPENSSL, **kw)
        self.addCleanup(s.close)
        return s

    def cli(self, *argv) -> tuple[int, str, str]:
        """aiflow … из папки вне git-репозитория."""
        out, err = io.StringIO(), io.StringIO()
        here = os.getcwd()
        os.chdir(self.tmp)
        try:
            with contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
                code = aiflow.main(list(argv))
        finally:
            os.chdir(here)
        return code, out.getvalue(), err.getvalue()

    def stores(self) -> dict:
        return dict(self.roots)

    def client(self, start: bool = True) -> aiflow_node.Client:
        caches: dict = {}

        def cache(k, st):
            return caches.setdefault(k, aiflow_ui._Cache(st))

        c = aiflow_node.Client(self.stores, aiflow_actions.Actions(self.stores, threading.Event()),
                               lambda k, st: aiflow_ui.build_project_state(k, st, cache))
        self.addCleanup(c.close, 5)
        return c.start() if start else c

    def join(self, stub: Stub, *extra) -> str:
        code, out, err = self.cli("node", "join", stub.origin, "--name", "box", *extra)
        self.assertEqual(code, 0, out + err)
        return re.search(r"node_id: (\S+)", out).group(1)


class OriginTests(unittest.TestCase):
    def test_origin_is_normalized(self):
        n = aiflow_node.normalize_origin
        self.assertEqual(n("https://Aiflow.Example.com:443/some/path/"), "https://aiflow.example.com")
        self.assertEqual(n(" https://aiflow.example.com:8443 "), "https://aiflow.example.com:8443")
        self.assertEqual(n("http://127.0.0.1:9000/"), "http://127.0.0.1:9000")
        self.assertEqual(n("http://localhost"), "http://localhost")
        for bad in ("http://aiflow.example.com", "ftp://aiflow.example.com", "aiflow.example.com", ""):
            with self.subTest(bad), self.assertRaises(aiflow.AiflowError):
                n(bad)

    def test_default_tls_context(self):
        ctx = aiflow_node.ssl_context()
        self.assertEqual(ctx.verify_mode, ssl.CERT_REQUIRED)
        self.assertTrue(ctx.check_hostname)


@needs_openssl
class JoinTests(NodeCase):
    def test_join_pending_outside_git(self):
        stub = self.stub()
        code, out, err = self.cli("node", "join", stub.origin, "--name", "box")
        self.assertEqual(code, 0, out + err)
        nid = re.search(r"node_id: (\S{43})\n", out).group(1)
        self.assertRegex(out, r"fingerprint: (\S{4} ){4}\S{4}\n")
        self.assertIn(nid[:4] + " ", out)
        node = aiflow_node.load_node()
        self.assertEqual((node["origin"], node["name"], node["node_id"]), (stub.origin, "box", nid))
        self.assertEqual(aiflow_node.load_status()["status"], "pending")
        self.assertEqual(stub.nodes[nid]["name"], "box")
        self.assertTrue(all(h == "1" for _, _, h in stub.requests))
        if os.name != "nt":
            self.assertEqual(aiflow_node.key_path().stat().st_mode & 0o777, 0o600)
        code, out, _ = self.cli("node", "status", "--json")
        self.assertEqual(code, 0)
        self.assertEqual(json.loads(out)["status"], "pending")

    def test_join_approved_then_revoked_makes_a_new_key(self):
        stub = self.stub(enroll_status="approved")
        first = self.join(stub)
        self.assertEqual(self.join(stub), first)  # 409: уже одобрена, тот же ключ
        self.assertEqual(aiflow_node.load_status()["status"], "approved")
        stub.nodes[first]["status"] = "revoked"
        code, out, err = self.cli("node", "join", stub.origin)
        self.assertNotEqual(code, 0)
        self.assertEqual(aiflow_node.load_status()["status"], "revoked")
        second = self.join(stub)
        self.assertNotEqual(second, first)

    def test_new_key_flag_and_leave(self):
        stub = self.stub()
        first = self.join(stub)
        self.assertNotEqual(self.join(stub, "--new-key"), first)
        code, out, _ = self.cli("node", "leave")
        self.assertEqual(code, 0)
        self.assertFalse(aiflow_node.key_path().exists())
        self.assertIsNone(aiflow_node.load_node())
        self.assertEqual(aiflow_node.status()["status"], "not_joined")

    def test_enroll_returns_the_result_without_printing(self):
        stub = self.stub()
        with contextlib.redirect_stdout(io.StringIO()) as out:
            r = aiflow_node.enroll(stub.origin, "box")
        self.assertEqual(out.getvalue(), "")
        self.assertEqual((r["code"], r["status"], r["origin"]), (0, "pending", stub.origin))
        self.assertEqual(r["fingerprint"], aiflow_node.fingerprint(r["node_id"]))
        stub.nodes[r["node_id"]]["status"] = "revoked"
        self.assertEqual(aiflow_node.enroll(stub.origin)["code"], 3)
        with self.assertRaises(aiflow.AiflowError):
            aiflow_node.enroll("not an address")

    def actions(self) -> aiflow_actions.Actions:
        return aiflow_actions.Actions(self.stores, threading.Event())

    def test_panel_joins_and_leaves_and_a_remote_cannot(self):
        stub = self.stub()
        act = self.actions()
        code, data = act.run({"action": "node_join", "value": stub.origin, "name": "box"})
        self.assertEqual(code, 200, data)
        self.assertEqual((data["status"], data["origin"]), ("pending", stub.origin))
        self.assertEqual(aiflow_node.load_node()["origin"], stub.origin)
        code, data = act.run({"action": "node_join", "value": "https://127.0.0.1:1"})
        self.assertEqual(code, 400)
        self.assertIn("127.0.0.1", data["error"])
        for action in ("node_join", "node_leave"):
            code, data = act.run({"action": action, "value": stub.origin, "project": self.key}, origin="alice")
            self.assertEqual((code, data["error"]), (403, "local_only"))
        self.assertIsNotNone(aiflow_node.load_node())
        code, data = act.run({"action": "node_leave"})
        self.assertEqual((code, data), (200, {"ok": True}))
        self.assertIsNone(aiflow_node.load_node())

    def test_settings_carry_the_node_only_for_the_local_panel(self):
        stub = self.stub()
        act = self.actions()
        act.run({"action": "node_join", "value": stub.origin})
        model_list = mock.Mock(get=lambda refresh=False: ([], None))
        with mock.patch.object(aiflow_actions.Actions, "model_list", return_value=model_list):
            code, local = act.run({"action": "get_settings", "project": self.key})
            code2, remote = act.run({"action": "get_settings", "project": self.key}, origin="alice")
        self.assertEqual((code, code2), (200, 200))
        self.assertEqual((local["node"]["origin"], local["node"]["status"]), (stub.origin, "pending"))
        self.assertRegex(local["node"]["fingerprint"], r"^(\S{4} ){4}\S{4}$")
        self.assertNotIn("node", remote)
        self.assertEqual(aiflow_node.panel_info()["fingerprint"], local["node"]["fingerprint"])

    def test_running_client_picks_up_join(self):
        stub = self.stub(enroll_status="approved")
        self.client()
        time.sleep(0.3)
        self.assertEqual(stub.requests, [])  # не входила в сервер — ни одного запроса
        self.join(stub)
        states = stub.wait_for(lambda: list(stub.states))
        self.assertEqual([p["key"] for p in states[0]["projects"]], [self.key])


@needs_openssl
class TokenTests(NodeCase):
    def setUp(self):
        super().setUp()
        self.srv = self.stub(enroll_status="approved")
        self.nid = self.join(self.srv)
        self.c = self.client(start=False)
        self.ident = self.c.ready()

    def test_token_reused_then_refreshed_near_expiry_and_after_401(self):
        self.c.get_token(self.ident)
        self.c.get_token(self.ident)
        self.assertEqual(self.srv.tokens_issued, 1)
        self.srv.token_ttl = 300  # меньше 10 минут: обновлять при каждом обращении
        self.c.get_token(self.ident, force=True)
        self.c.get_token(self.ident)
        self.assertEqual(self.srv.tokens_issued, 3)
        self.srv.token_ttl = 3600
        self.c.get_token(self.ident, force=True)
        self.srv.tokens.clear()  # сервер забыл токен: 401 → один новый токен и повтор
        code, _ = self.c.authed(self.ident, "PUT", "/node/v1/state", self.c.snapshot(1), compress=True)
        self.assertEqual(code, 204)
        self.assertEqual(self.srv.tokens_issued, 5)

    def test_pending_retries_after_interval(self):
        self.srv.nodes[self.nid]["status"] = "pending"
        with self.assertRaises(aiflow_node.Blocked):
            self.c.get_token(self.ident)
        self.assertIsNone(self.c.ready())
        self.assertEqual(aiflow_node.load_status()["status"], "pending")
        time.sleep(0.4)
        self.assertIsNotNone(self.c.ready())
        self.srv.nodes[self.nid]["status"] = "approved"
        self.assertTrue(self.c.get_token(self.ident))
        self.assertEqual(aiflow_node.status()["status"], "approved")

    def test_revoked_stops_requests_until_a_new_join(self):
        self.srv.nodes[self.nid]["status"] = "revoked"
        self.c.start()
        self.srv.wait_for(lambda: aiflow_node.load_status().get("status") == "revoked")
        time.sleep(0.2)
        seen = len(self.srv.requests)
        time.sleep(0.8)
        self.assertEqual(len(self.srv.requests), seen)
        self.assertIsNone(self.client(start=False).ready())  # и после перезапуска службы
        self.assertEqual(aiflow_node.status()["status"], "revoked")

    def test_unknown_node_says_join_again(self):
        self.srv.nodes.clear()
        with self.assertRaises(aiflow_node.Blocked):
            self.c.get_token(self.ident)
        s = aiflow_node.status()
        self.assertEqual(s["status"], "not_joined")
        self.assertIn("aiflow node join", s["last_error"]["message"])
        self.assertIsNone(self.c.ready())


@needs_openssl
class SnapshotTests(NodeCase):
    def test_snapshot_is_sanitized_and_hides_remote_false(self):
        self.set_config(test_command="pytest --secret-flag", worktree_setup="make secret-setup")
        self.store.event("config", None, "команда тестов: pytest --secret-flag (из панели)")
        self.store.event("plan_ready", None, f"план: {self.root / 'docs' / 'a.md'}")
        self.add("fix-cart")
        other = self.tmp / "private"
        (other / ".aiflow").mkdir(parents=True)
        aiflow.write_json(other / ".aiflow" / "config.json", {"remote": False})
        self.roots[svc.project_key(other)] = aiflow.Store(other)
        snap = self.client(start=False).snapshot(7)
        self.assertEqual([p["key"] for p in snap["projects"]], [self.key])
        self.assertEqual(snap["seq"], 7)
        text = json.dumps(snap, ensure_ascii=False)
        for secret in (str(self.root), str(self.root).replace("\\", "/"), "secret-flag", "secret-setup",
                       str(Path.home())):
            self.assertNotIn(secret, text)
        self.assertIn("<project>", text)
        self.assertNotIn("root", snap["projects"][0])
        self.assertEqual(validate(snap, load(PROTO / "state.request.json")), [])

    def test_seq_grows_across_restart(self):
        first = aiflow_node.next_seq()
        aiflow_node.save_status(seq=first + 10 ** 9)  # часы ушли назад после перезапуска
        self.assertEqual(aiflow_node.next_seq(), first + 10 ** 9 + 1)
        self.assertGreater(aiflow_node.next_seq(), first + 10 ** 9 + 1)

    def test_sent_on_change_and_heartbeat_only(self):
        os.environ["AIFLOW_NODE_HEARTBEAT"] = "3"
        stub = self.stub(enroll_status="approved")
        self.join(stub)
        c = self.client()
        # первый снимок может уйти, пока панель ещё грузит сессии (sessions_loading) — это перемена, её шлют
        stub.wait_for(lambda: stub.states and not any(p.get("sessions_loading") for p in stub.states[-1]["projects"]))
        base = len(stub.states)
        c.poke()  # проход без перемен — ничего не уходит
        time.sleep(0.6)
        self.assertEqual(len(stub.states), base)
        self.add("new-task")
        c.poke()
        stub.wait_for(lambda: len(stub.states) == base + 1, timeout=2)
        self.assertIn("new-task", json.dumps(stub.states[base]))
        h = aiflow_node.snapshot_hash

        def heartbeat():  # пульс: снимок без перемен, но отправлен снова
            s = list(stub.states)
            return [(a, b) for a, b in zip(s[base:-1], s[base + 1:], strict=True) if h(a) == h(b)]

        first, beat = stub.wait_for(heartbeat, timeout=10)[0]
        self.assertLess(first["seq"], beat["seq"])
        self.assertTrue(aiflow_node.status()["last_state_at"])


@needs_openssl
class CommandTests(NodeCase):
    def setUp(self):
        super().setUp()
        self.srv = self.stub(enroll_status="approved")
        self.join(self.srv)
        self.client()

    def result(self, cid: str, count: int = 1) -> dict:
        got = self.srv.wait_for(lambda: [r for i, r in self.srv.results if i == cid][count - 1:])
        return got[-1]

    def test_pause_runs_and_the_pass_pauses_the_queue(self):
        cmd = self.srv.add_command(project=self.key, action="pause", issued_by="alice")
        res = self.result(cmd["id"])
        self.assertTrue(res["ok"], res)
        self.assertEqual(validate(res, load(PROTO / "command-result.request.json")), [])
        self.tick()
        pauses = self.store.queue()["pauses"]
        self.assertIn("manual", pauses)
        self.assertIn("remote: alice", json.dumps(pauses, ensure_ascii=False))

    def test_local_only_expired_and_unknown_project(self):
        a = self.srv.add_command(project=self.key, action="open_session", task="x")
        b = self.srv.add_command(project=self.key, action="pause", expires_at=zulu(-5))
        c = self.srv.add_command(project="0123456789", action="pause")
        self.assertEqual(self.result(a["id"])["error"], "local_only")
        self.assertEqual(self.result(b["id"]), {"ok": False, "data": None, "error": "expired"})
        self.assertEqual(self.result(c["id"])["error"], "unknown_project")
        self.assertEqual(self.store.take_commands(), [])  # пауза не записана

    def test_redelivery_returns_the_stored_result_without_running_again(self):
        cmd = self.srv.add_command(project=self.key, action="enqueue",
                                   value={"title": "Add a dark theme", "text": "Тёмная тема в настройках."})
        first = self.result(cmd["id"])
        self.assertEqual(first["data"]["id"], "add-a-dark-theme")
        self.srv.add_command(**cmd)
        second = self.result(cmd["id"], 2)
        self.assertEqual(second, first)
        self.assertEqual([t["id"] for t in self.store.tasks()], ["add-a-dark-theme"])
        seen = aiflow.read_json(aiflow_node._file("seen.json"), {})
        self.assertEqual(seen["results"][-1][0], cmd["id"])

    def test_corrupt_seen_starts_empty(self):
        aiflow_node._file("seen.json").write_text("{not json", encoding="utf-8")
        with contextlib.redirect_stdout(io.StringIO()) as out:
            c = self.client(start=False)
        self.assertEqual(c.seen, {})
        self.assertIn("seen.json", out.getvalue())


@needs_openssl
class TlsTests(NodeCase):
    def test_self_signed_server_needs_ssl_cert_file(self):
        d = Path(tempfile.mkdtemp(dir=self.tmp))
        key, cert = d / "k.pem", d / "c.pem"
        p = subprocess.run([OPENSSL, "req", "-x509", "-newkey", "ec", "-pkeyopt", "ec_paramgen_curve:P-256", "-nodes",
                            "-keyout", str(key), "-out", str(cert), "-days", "1", "-subj", "/CN=127.0.0.1",
                            "-addext", "subjectAltName=IP:127.0.0.1"], capture_output=True, text=True)
        if p.returncode != 0:
            self.skipTest("openssl req: " + p.stderr[-200:])
        stub = self.stub(tls=(str(cert), str(key)))
        self.assertTrue(stub.origin.startswith("https://"))
        self.addCleanup(self._put_env, "SSL_CERT_FILE", os.environ.get("SSL_CERT_FILE"))
        os.environ.pop("SSL_CERT_FILE", None)
        with self.assertRaises(aiflow_node.NetError):
            aiflow_node.request("POST", stub.origin, "/node/v1/challenge", {"node_id": "x" * 43})
        os.environ["SSL_CERT_FILE"] = str(cert)
        code, data = aiflow_node.request("POST", stub.origin, "/node/v1/challenge", {"node_id": "x" * 43})
        self.assertEqual(code, 200)
        self.assertEqual(len(data["challenge"]), 43)


class StatusTests(NodeCase):
    FIELDS = {"node_id", "origin", "name", "status", "last_ok_at", "last_error", "last_state_at", "seq", "last_pass_at",
              "passes", "service_running"}

    def test_status_json_fields_and_passes(self):
        code, out, _ = self.cli("node", "status", "--json")
        s = json.loads(out)
        self.assertEqual(code, 0)
        self.assertEqual(set(s), self.FIELDS)
        self.assertEqual((s["status"], s["passes"], s["service_running"]), ("not_joined", 0, False))
        aiflow_node.record_pass("2026-12-08T10:00:00Z")
        aiflow_node.record_pass("2026-12-08T10:00:00Z")
        s = aiflow_node.status()
        self.assertEqual(s["passes"], 2)
        self.assertTrue(s["last_pass_at"])
        self.assertIsNone(aiflow_node.status_line(s))  # не в сервере — строки нет

    def test_status_line_shows_the_error(self):
        aiflow.write_json(aiflow_node._file("node.json"), {"origin": "https://aiflow.example.com", "name": "box",
                                                           "node_id": "n" * 43, "joined_at": zulu()})
        aiflow_node.save_status(node_id="n" * 43, status="approved", last_ok_at=zulu(-60))
        self.assertIn("подключена", aiflow_node.status_line())
        aiflow_node.record_error("connection refused")
        self.assertIn("connection refused", aiflow_node.status_line())
        self.assertTrue(aiflow_node.panel_info()["error"])


class NoToolsTests(ProjectCase):
    def setUp(self):
        super().setUp()
        missing = aiflow.AiflowError("claude не найден в PATH")
        for name in ("Claude", "GH"):
            p = mock.patch.object(aiflow_dispatcher, name, side_effect=missing)
            p.start()
            self.addCleanup(p.stop)

    def test_commands_apply_and_the_pass_fails_with_the_reason(self):
        self.add("a", state="needs_human")
        self.store.command({"cmd": "pause", "reason": "x"})
        self.store.command({"cmd": "retry", "id": "a"})
        with self.assertRaises(aiflow.AiflowError):
            aiflow.Dispatcher(self.store).tick()
        self.assertIn("manual", self.store.queue()["pauses"])
        self.assertTrue(self.task("a").get("retry_requested"))

    def test_service_logs_one_error_over_several_passes(self):
        held, errors = {}, {}
        self.addCleanup(lambda: [lk.release() for lk in held.values()])
        for _ in range(3):
            self.assertTrue(svc._tick_project(str(self.root), held, {}, errors, set(), True, False, svc.Toasts()))
        errs = [e for e in self.store.events() if e["kind"] == "error"]
        self.assertEqual(len(errs), 1, errs)
        self.assertIn("claude", errs[0]["text"])
        self.assertTrue((self.store.runs / svc.TICK_ERROR).exists())


if __name__ == "__main__":
    unittest.main()
