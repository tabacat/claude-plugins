"""Доля попаданий в кэш: помощник, `aiflow status`, статистика по дням и колонки панели."""
from __future__ import annotations

import contextlib
import io
import json
import os
import unittest
from pathlib import Path
from unittest import mock

from helpers import ProjectCase, aiflow

import aiflow_usage
import aiflow_view
from test_daily import at


def transcript_message(mid: str, when: str, inp: int, read: int, write: int) -> str:
    return json.dumps({"type": "assistant", "timestamp": when, "message": {
        "id": mid, "model": "claude-sonnet-5-5", "role": "assistant", "content": [],
        "usage": {"input_tokens": inp, "output_tokens": 1, "cache_read_input_tokens": read,
                  "cache_creation_input_tokens": write}}})


class Helper(unittest.TestCase):
    def test_rate(self):
        rate = aiflow_usage.cache_hit_rate
        self.assertEqual(rate({"input": 10, "cache_read": 80, "cache_write": 10}), 80.0)
        self.assertEqual(rate({"input": 0, "cache_read": 5, "cache_write": 0}), 100.0)
        self.assertEqual(rate({"input": 7, "cache_read": 0, "cache_write": 0}), 0.0)
        self.assertIsNone(rate({"input": 0, "cache_read": 0, "cache_write": 0}))
        self.assertIsNone(rate({}))

    def test_sum_before_dividing(self):
        # 100% на 10 токенах и 0% на 990 — вместе 1%, а не 50%
        text = aiflow_view.fmt_hit({"a": {"input": 0, "cache_read": 10, "cache_write": 0},
                                    "b": {"input": 990, "cache_read": 0, "cache_write": 0}})
        self.assertEqual(text, "1.0%")
        self.assertEqual(aiflow_view.fmt_hit({}), "—")
        self.assertEqual(aiflow_view.fmt_hit(None), "—")


class Status(ProjectCase):
    def setUp(self):
        super().setUp()
        self.addCleanup(os.environ.__setitem__, "AIFLOW_LANG", os.environ.get("AIFLOW_LANG", "ru"))

    def printed(self, lang: str) -> str:
        os.environ["AIFLOW_LANG"] = lang
        self.add("a", state="plan_review", pr=7)
        self.patch("a", usage={"s": {"role": "worker", "input": 10, "output": 5, "cache_read": 80, "cache_write": 10}})
        self.add("b", state="plan_review", pr=8)  # без расхода
        state = aiflow.build_state(self.store)
        state["coordinator"] = {"tokens": 2000, "usage": {"m": {"input": 50, "cache_read": 50, "cache_write": 0}}}
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            aiflow.print_status(state)
        return out.getvalue()

    def test_english(self):
        text = self.printed("en")
        self.assertIn("cache hit", text.splitlines()[1])
        a = next(line for line in text.splitlines() if line.startswith("a "))
        b = next(line for line in text.splitlines() if line.startswith("b "))
        self.assertIn("80.0%", a)
        self.assertNotIn("%", b)
        self.assertIn("Coordinator: 2k tokens, cache hit 50.0%", text)
        self.assertNotRegex(text, "[а-яё]")

    def test_russian(self):
        text = self.printed("ru")
        self.assertIn("кэш", text.splitlines()[1])
        self.assertIn("Координатор: 2k токенов, кэш 50.0%", text)


class Daily(ProjectCase):
    def setUp(self):
        super().setUp()
        self.claude_dir = self.root.parent / "claude-home"
        p = mock.patch.dict(os.environ, {"CLAUDE_CONFIG_DIR": str(self.claude_dir)})
        p.start()
        self.addCleanup(p.stop)

    def test_cache_counts_by_day(self):
        self.add("a")
        self.patch("a", created_at=at(1), sessions={"worker": [{"id": "w", "session_id": "s-work"}]})
        f = self.claude_dir / "projects" / "C--repo" / "s-work.jsonl"
        f.parent.mkdir(parents=True, exist_ok=True)
        f.write_text(transcript_message("m1", at(1), 10, 80, 10) + "\n" + transcript_message("m2", at(1), 5, 15, 0) + "\n",
                     encoding="utf-8")
        d = aiflow_view.build_daily(self.store, 3)
        today = dt_row(d, 0)
        yesterday = dt_row(d, 1)
        self.assertEqual(yesterday["cache"], {"input": 15, "cache_read": 95, "cache_write": 10})
        self.assertEqual(today["cache"], {"input": 0, "cache_read": 0, "cache_write": 0})

    def test_claude_and_the_reviewer_are_counted_apart(self):
        self.add("a")
        self.patch("a", created_at=at(1), sessions={"worker": [{"id": "w", "session_id": "s-work"}]})
        f = self.claude_dir / "projects" / "C--repo" / "s-work.jsonl"
        f.parent.mkdir(parents=True, exist_ok=True)
        f.write_text(transcript_message("m1", at(1), 10, 80, 10) + "\n", encoding="utf-8")
        aiflow.write_json(self.store.runs / "a" / "reviewer.json", {"runs": [
            {"at": at(1), "model": "opencode-go/some-model", "input": 40, "output": 5, "cache_read": 60, "cache_write": 0, "cost": 0.0}]})
        row = dt_row(aiflow_view.build_daily(self.store, 3), 1)
        self.assertEqual(row["cache_claude"], {"input": 10, "cache_read": 80, "cache_write": 10})
        self.assertEqual(row["cache_reviewer"], {"input": 40, "cache_read": 60, "cache_write": 0})
        self.assertEqual(row["cache"], {"input": 50, "cache_read": 140, "cache_write": 10})  # вместе — как раньше


def dt_row(d: dict, days_ago: int) -> dict:
    import datetime as dt
    want = (dt.datetime.now().astimezone().date() - dt.timedelta(days=days_ago)).isoformat()
    return next(r for r in d["rows"] if r["date"] == want)


class Panel(unittest.TestCase):
    def setUp(self):
        self.html = (Path(aiflow.__file__).parent / "ui.html").read_text(encoding="utf-8")

    def test_usage_table_has_the_column(self):
        self.assertIn('<th title="Доля входных токенов', self.html)
        self.assertIn('data-en="Cache hit %">Кэш, %</th>', self.html)

    def test_cells_and_formula(self):
        self.assertIn("function cacheHit(u)", self.html)
        self.assertIn("read / total * 100", self.html)
        self.assertIn('return r == null ? "—"', self.html)
        self.assertIn('<td class="hit">${hitText(u)}</td>', self.html)

    def test_statistics_table_has_the_column(self):
        self.assertIn('T("Кэш, %", "Cache hit %")', self.html)
        self.assertIn("${hitText(r.cache)}", self.html)

    def test_statistics_show_claude_and_the_reviewer_apart(self):
        self.assertIn('["cache_claude", "--s1", () => "Claude"], ["cache_reviewer", "--s3", () => T("Ревьюер", "Reviewer")]', self.html)
        self.assertIn("series: CACHE_SERIES, get: (r, k) => cacheHit(r[k])", self.html)       # график: два ряда
        self.assertIn("hitText(cacheOver(s[0]))", self.html)                                  # плитка: обе цифры под общей
        self.assertIn('T("Кэш Claude, %", "Claude cache hit %"), T("Кэш ревьюера, %", "Reviewer cache hit %")', self.html)


if __name__ == "__main__":
    unittest.main()
