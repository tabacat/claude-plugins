"""Ворота ревью и мержа: review.py на подделке gh, без opencode и без сети."""
from __future__ import annotations

import contextlib
import io
import json
import shutil
import subprocess
import threading
import unittest
from pathlib import Path
from types import SimpleNamespace
from unittest import mock

from helpers import ProjectCase, aiflow

import review

DIFF = """diff --git a/src/a.py b/src/a.py
--- a/src/a.py
+++ b/src/a.py
@@ -1,2 +1,3 @@
 keep
-old
+new
+more
"""


def out(stdout: str = "", rc: int = 0, stderr: str = "") -> SimpleNamespace:
    return SimpleNamespace(stdout=stdout, stderr=stderr, returncode=rc)


class FakeRunner:
    """Отвечает на вызовы gh из review.main по их аргументам; мержи и публикации записывает."""

    def __init__(self, case):
        self.case = case
        self.cwd = case.root
        self.repo = "o/r"
        self.plain_env: dict = {}
        self.gh_env: dict = {}
        self.pr = {"state": "OPEN", "title": "t", "body": "", "comments": [], "headRefOid": "sha1",
                   "author": {"login": "me"}}
        self.reviews: list[dict] = []
        self.diff = DIFF
        self.files = ["src/a.py"]
        self.checks: list = [[{"name": "build", "bucket": "pass"}]]  # ответы gh pr checks --json по очереди
        self.behind = 0
        self.merges: list[tuple] = []
        self.published: list[dict] = []
        self.file_comments: list[dict] = []  # комментарии к файлу целиком (subject_type: file)
        self.file_comment_ok = True
        self.labels: list[str] = []
        self.mergeable = "MERGEABLE"
        self.jobs = "[]"  # ответ gh api .../actions/runs/N/jobs (после --jq)
        self.reruns: list[str] = []  # gh run rerun N --failed

    def gh_run(self, *args, check=True, timeout=180):
        a = [str(x) for x in args]
        if a[:2] == ["api", "user"]:
            return out("me\n")
        if a[:2] == ["pr", "view"]:
            fields = a[a.index("--json") + 1]
            if fields == "mergeable":
                return out(json.dumps({"mergeable": self.mergeable}))
            return out(json.dumps(self.pr))
        if a[:2] == ["pr", "diff"]:
            return out("\n".join(self.files) + "\n" if "--name-only" in a else self.diff)
        if a[:2] == ["pr", "checks"]:
            if "--watch" in a:
                return out()
            cur = self.checks[0] if len(self.checks) == 1 else self.checks.pop(0)
            return out(json.dumps(cur)) if cur else out("", 1, "no checks reported on the 'ai/a' branch")
        if a[:2] == ["pr", "merge"]:
            self.merges.append(tuple(a[2:]))
            return out()
        if a[:2] == ["pr", "edit"]:
            self.labels.append(a[-1])
            return out()
        if a[0] == "label":
            return out()
        if a[:2] == ["run", "rerun"]:
            self.reruns.append(a[2])
            return out()
        if a[:2] == ["run", "view"]:
            return out("FAIL test_login\n")
        path = next((x for x in a if x.startswith("repos/")), "")
        if path.endswith("/jobs"):
            return out(self.jobs)
        if "/compare/" in path:
            return out(f"{self.behind}\n")
        if path.endswith("/pulls/1/comments") and "--method" in a:
            if not self.file_comment_ok:
                return out("", 1, "HTTP 422: path could not be resolved")
            self.file_comments.append(json.loads(review.Path(a[a.index("--input") + 1]).read_text(encoding="utf-8")))
            return out(json.dumps({"id": 900 + len(self.file_comments)}))
        if path.endswith("/reviews") and "--method" not in a:
            return out("\n".join(json.dumps(x) for x in self.reviews))
        if path.endswith("/reviews"):
            self.published.append(json.loads(review.Path(a[a.index("--input") + 1]).read_text(encoding="utf-8")))
            return out(json.dumps({"id": 1}))
        if a[0] == "api" and a[1] == "graphql":
            return out("{}")
        if a[0] == "api":
            return out("")
        raise AssertionError(f"неожиданный вызов gh: {a}")

    def gh_json(self, *args):
        return json.loads(self.gh_run(*args).stdout or "null")


class ReviewMain(ProjectCase):
    """Целый раунд aiflow review с подделанным gh и ревьюером."""

    def setUp(self):
        super().setUp()
        t = self.add("a")
        t.update(state="in_review", pr=1, plan_approved=True, comments_floor=aiflow.iso())
        self.store.save_task(t)
        self.r = FakeRunner(self)
        self.answer = {"summary": "ок", "comments": [], "threads": []}
        self.reviewer_calls: list[str] = []

        def reviewer(r, pr, rnd, max_rounds, model, brief, tmp, *rest, **kw):
            self.reviewer_calls.append(brief)
            return self.answer

        patches = [mock.patch.object(review, "Runner", lambda *a, **k: self.r),
                   mock.patch.object(review, "call_reviewer", reviewer),
                   mock.patch.object(review, "patch_id", lambda r, diff: "pid-" + str(abs(hash(diff)))),
                   mock.patch.object(review.shutil, "which", lambda name: name),
                   mock.patch.object(aiflow, "repo_root", lambda *a, **k: self.root),
                   mock.patch.object(review.time, "sleep", lambda s: None),
                   mock.patch.object(review, "CI_POLL_SECONDS", 0.01)]  # фоновое ожидание CI спит по-настоящему
        for p in patches:
            p.start()
            self.addCleanup(p.stop)

    def run_review(self) -> dict:
        buf = io.StringIO()
        with contextlib.redirect_stdout(buf), self.assertRaises(SystemExit):
            review.main(["--pr", "1"])
        return json.loads(buf.getvalue())

    def last_report(self) -> dict:
        return self.store.report("a") or {}

    def test_clean_review_merges_exactly_the_reviewed_commit(self):
        res = self.run_review()
        self.assertEqual(res["status"], "approved")
        self.assertEqual(len(self.r.merges), 1)
        self.assertIn("--match-head-commit", self.r.merges[0])
        self.assertIn("sha1", self.r.merges[0])
        self.assertEqual(self.last_report()["status"], "approved")
        self.assertTrue(self.store.approved_path("a").exists())

    def test_paused_queue_blocks_review_and_merge(self):
        q = self.store.queue()
        q["pauses"]["integration_red"] = {"at": aiflow.iso(), "until": None}
        self.store.save_queue(q)
        res = self.run_review()
        self.assertEqual(res["status"], "paused")
        self.assertEqual(self.reviewer_calls, [])
        self.assertEqual(self.r.merges, [])
        self.assertEqual(self.last_report()["status"], "paused")

    def hold_task(self) -> None:
        t = self.store.task("a")
        t["hold"] = {"at": aiflow.iso()}
        self.store.save_task(t)

    def test_held_task_is_approved_but_not_merged(self):
        self.hold_task()
        res = self.run_review()
        self.assertEqual(res["status"], "paused")
        self.assertEqual(self.r.merges, [])  # ни --auto, ни прямого мержа
        self.assertIn("task is on hold", res["message"])
        self.assertNotIn("queue is paused", res["message"])
        self.assertTrue(self.store.approved_path("a").exists())  # одобрение сохранено

    def test_hold_that_arrives_during_the_merge_disables_auto_merge(self):
        real = review.try_merge

        def merge_then_hold(r, pr, head=None):
            res = real(r, pr, head)
            self.hold_task()  # пауза встала, пока шёл мерж
            return res

        with mock.patch.object(review, "try_merge", merge_then_hold):
            res = self.run_review()
        self.assertEqual(res["status"], "paused")
        self.assertIn("--auto", self.r.merges[0])
        self.assertEqual(self.r.merges[1], ("1", "--disable-auto"))

    # -- замечание к строке вне диффа: свой тред у файла, а не пункт списка
    FINDINGS = [
        {"severity": "blocking", "file": "src/a.py", "line": 2, "text": "в строке диффа"},
        {"severity": "blocking", "file": "src/a.py", "line": 640, "text": "в файле из PR, но строка не в диффе"},
        {"severity": "nit", "file": "src/a.py", "line": None, "text": "к файлу без строки"},
        {"severity": "nit", "file": "src/other.py", "line": 7, "text": "файла в PR нет"},
    ]

    def publish(self) -> list[dict]:
        lines = review.diff_lines(self.r.diff)
        self.assertIn(2, lines["src/a.py"])
        return review.publish(self.r, 1, "sha1", "changes", 1, 5, "итог", [dict(c) for c in self.FINDINGS], lines,
                              self.tmp, "self")

    def test_finding_outside_the_diff_gets_a_thread_on_its_file(self):
        posted = self.publish()
        self.assertEqual([c["line"] for c in self.r.published[0]["comments"]], [2])  # строчный — как раньше
        first, second = self.r.file_comments
        self.assertEqual((first["subject_type"], first["path"], first["commit_id"]), ("file", "src/a.py", "sha1"))
        self.assertNotIn("line", first)
        self.assertEqual(first["body"], "**blocking**: (строка 640, вне диффа) в файле из PR, но строка не в диффе")
        self.assertEqual(second["body"], "**nit**: (вне диффа) к файлу без строки")
        self.assertTrue(review.SEVERITY_TAG.match(first["body"]))  # по этой метке тред потом находит ревьюер
        body = self.r.published[0]["body"]
        self.assertIn("Замечаний в тредах к коду: 3.", body)
        self.assertIn("`src/other.py:7` файла в PR нет", body)  # привязать не к чему: остаётся в списке
        self.assertNotIn("строка не в диффе", body)
        # исполнитель отвечает в треде по comment_id; у пункта списка его нет
        self.assertEqual([c["comment_id"] for c in posted if c["line"] in (640, None)], [901, 902])
        self.assertIsNone(next(c for c in posted if c["file"] == "src/other.py")["comment_id"])

    def test_file_comment_that_github_refused_stays_in_the_list(self):
        self.r.file_comment_ok = False
        posted = self.publish()
        body = self.r.published[0]["body"]
        self.assertIn("Замечаний в тредах к коду: 1.", body)
        self.assertIn("`src/a.py:640` в файле из PR, но строка не в диффе", body)
        self.assertIn("`src/a.py` к файлу без строки", body)
        self.assertEqual([c["comment_id"] for c in posted], [None, None, None, None])

    def test_protected_path_findings_stay_one_list(self):
        # нарушение защищённого пути — не замечание к коду: тредов у файлов не заводим
        self.r.files = ["src/a.py", ".github/workflows/ci.yml"]
        res = self.run_review()
        self.assertEqual(res["status"], "changes_requested")
        self.assertEqual(self.r.file_comments, [])

    def test_thread_on_a_file_is_shown_without_a_line(self):
        text = review.format_open_threads([{"comment_id": 5, "path": "src/a.py", "line": None, "body": "b", "replies": []}])
        self.assertIn("[5] `src/a.py` b", text)
        self.assertEqual(review.place("src/a.py", 7), "src/a.py:7")

    def test_red_base_branch_does_not_stop_the_task_that_fixes_it(self):
        t = self.store.task("a")
        t["base_fix"] = True
        self.store.save_task(t)
        q = self.store.queue()
        q["pauses"]["integration_red"] = {"at": aiflow.iso(), "until": None}
        self.store.save_queue(q)
        res = self.run_review()
        self.assertEqual(res["status"], "approved")
        self.assertEqual(len(self.r.merges), 1)
        q["pauses"]["manual"] = {"at": aiflow.iso(), "until": None}  # а ручная пауза останавливает и её
        self.store.save_queue(q)
        self.assertEqual(self.run_review()["status"], "paused")

    def test_pause_that_arrives_during_review_blocks_the_merge(self):
        def reviewer(r, pr, rnd, max_rounds, model, brief, tmp, *rest, **kw):
            q = self.store.queue()
            q["pauses"]["manual"] = {"at": aiflow.iso(), "until": None}
            self.store.save_queue(q)
            return self.answer

        with mock.patch.object(review, "call_reviewer", reviewer):
            res = self.run_review()
        self.assertEqual(res["status"], "paused")
        self.assertEqual(self.r.merges, [])
        self.assertTrue(self.store.approved_path("a").exists())  # одобрение сохранено: второй раз не ревьюим

    def test_lost_pr_event_gets_one_empty_commit_and_the_merge_takes_it(self):
        (self.root / ".github" / "workflows").mkdir(parents=True)
        (self.root / ".github" / "workflows" / "ci.yml").write_text("name: CI\n", encoding="utf-8")
        seen = iter([[], [{"name": "build", "bucket": "pass"}]])
        kicks = []
        with mock.patch.object(review, "checks_appear", lambda *a, **k: next(seen)), \
                mock.patch.object(review, "kick_ci", lambda r, pr, head: kicks.append(head) or "sha2"):
            res = self.run_review()
        self.assertEqual(kicks, ["sha1"])
        self.assertNotEqual(res["status"], "no_ci")
        self.assertTrue(any("sha2" in m for m in self.r.merges))

    def test_empty_commit_goes_on_top_of_the_pr_head(self):
        calls = []

        class R:
            repo = "o/r"
            plain_env: dict = {}

            def gh_json(self, *a):
                calls.append(a)
                if a[:2] == ("pr", "view"):
                    return {"headRefName": "ai/a"}
                if a[-1].endswith("/commits/sha1"):
                    return {"tree": {"sha": "tree1"}}
                return {"sha": "sha2"}

            def gh_run(self, *a, **k):
                calls.append(a)
                return out()

            def run(self, cmd, **k):
                calls.append(tuple(cmd))
                return out()

        self.assertEqual(review.kick_ci(R(), 1, "sha1"), "sha2")
        post = next(c for c in calls if "POST" in c)
        self.assertIn("tree=tree1", post)
        self.assertIn("parents[]=sha1", post)
        patch = next(c for c in calls if "PATCH" in c)
        self.assertIn("repos/o/r/git/refs/heads/ai/a", patch)
        self.assertIn("force=false", patch)
        self.assertIn(("git", "update-ref", "refs/heads/ai/a", "sha2", "sha1"), calls)

    def test_conflict_goes_back_to_the_worker_without_waiting_for_ci(self):
        """GitHub не запускает CI для PR в конфликте. Так было: очередь ждала проверок, слала пустой коммит и звала
        человека «CI не появился», хотя исполнителю надо было влить базовую ветку."""
        (self.root / ".github" / "workflows").mkdir(parents=True)
        (self.root / ".github" / "workflows" / "ci.yml").write_text("name: CI\n", encoding="utf-8")
        self.r.mergeable = "CONFLICTING"
        self.r.checks = [[]]
        kicks = []
        with mock.patch.object(review, "kick_ci", lambda r, pr, head: kicks.append(head) or "sha2"):
            res = self.run_review()
        self.assertEqual(res["status"], "merge_conflict")
        self.assertIn("merge the base branch", res["message"])
        self.assertEqual((kicks, self.reviewer_calls, self.r.merges), ([], [], []))

    def test_diff_of_a_pr_with_too_many_files_comes_from_git(self):
        """GitHub не отдаёт дифф PR больше 300 файлов. Так было: PR с эталонными данными тестов падал со «сбоем
        инструмента» и ждал человека."""
        calls = []

        class R:
            plain_env: dict = {}

            def __init__(self, error):
                self.error = error

            def gh_run(self, *a, **k):
                raise RuntimeError(self.error)

            def run(self, cmd, **k):
                calls.append(tuple(cmd[1:]))
                return out("a.py\nb.py\n" if "--name-only" in cmd else DIFF)

        big = ("gh pr diff: could not find pull request diff: HTTP 406: Sorry, the diff exceeded the maximum number "
               "of files (300).")
        self.assertEqual(review.pr_diff(R(big), 7, "main", "sha1"), (DIFF, ["a.py", "b.py"], True))
        self.assertEqual(calls, [("fetch", "-q", "origin", "main", "refs/pull/7/head"), ("diff", "origin/main...sha1"),
                                 ("diff", "--name-only", "origin/main...sha1")])
        with self.assertRaises(RuntimeError):  # другой сбой gh — не повод молча брать дифф из git
            review.pr_diff(R("gh pr diff: HTTP 502"), 7, "main", "sha1")
        self.assertEqual(review.pr_diff(self.r, 1, "main", "sha1"), (DIFF, ["src/a.py"], False))

    def test_reviewer_of_a_pr_with_too_many_files_reads_the_diff_from_git(self):
        text = review.build_brief(7, {"title": "t"}, "main", "", True, local_diff=True)
        self.assertIn("do not call `gh pr diff`", text)
        self.assertIn("git diff --name-only origin/main...HEAD", text)
        self.assertIn("gh pr diff 7", review.build_brief(7, {"title": "t"}, "main", "", True))

    def test_no_checks_is_not_a_pass_when_ci_is_required(self):
        (self.root / ".github" / "workflows").mkdir(parents=True)
        (self.root / ".github" / "workflows" / "ci.yml").write_text("name: CI\n", encoding="utf-8")
        aiflow.write_json(self.root / ".aiflow" / "config.json", {"ci_appear_minutes": 0.005})
        self.r.checks = [[]]
        res = self.run_review()
        self.assertEqual(res["status"], "no_ci")
        self.assertIn("ни одной проверки CI", res["message"])
        self.assertEqual(self.last_report()["status"], "no_ci")
        self.assertEqual(self.reviewer_calls, [])
        self.assertEqual(self.r.merges, [])

    def test_checks_that_appear_late_are_waited_for(self):
        (self.root / ".github" / "workflows").mkdir(parents=True)
        (self.root / ".github" / "workflows" / "ci.yml").write_text("name: CI\n", encoding="utf-8")
        self.r.checks = [[], [], [{"name": "build", "bucket": "pass"}]]
        self.assertEqual(self.run_review()["status"], "approved")

    def test_default_wait_covers_a_slow_github(self):
        """GitHub создавал запуск CI через 3,5 минуты после push: ждать по умолчанию надо заметно дольше."""
        self.assertGreaterEqual(aiflow.DEFAULT_CONFIG["ci_appear_minutes"], 8)
        self.assertNotIn("ci_appear_seconds", aiflow.DEFAULT_CONFIG)

    def test_repository_without_ci_still_works(self):
        self.r.checks = [[]]
        self.assertEqual(self.run_review()["status"], "approved")

    def test_red_ci_is_capped(self):
        aiflow.write_json(self.root / ".aiflow" / "config.json", {"max_ci_fixes": 2})
        self.r.checks = [[{"name": "build", "bucket": "fail", "link": ""}]]
        self.assertEqual(self.run_review()["status"], "ci_failed")
        self.assertEqual(self.run_review()["status"], "ci_failed")
        res = self.run_review()
        self.assertEqual(res["status"], "limit_reached")
        self.assertEqual(self.last_report()["status"], "limit_reached")
        self.assertEqual(self.reviewer_calls, [])

    def test_green_ci_resets_the_cap(self):
        aiflow.write_json(self.root / ".aiflow" / "config.json", {"max_ci_fixes": 1})
        self.r.checks = [[{"name": "build", "bucket": "fail", "link": ""}]]
        self.assertEqual(self.run_review()["status"], "ci_failed")
        self.r.checks = [[{"name": "build", "bucket": "pass"}]]
        self.answer = {"summary": "плохо", "comments": [{"severity": "blocking", "file": "src/a.py", "line": 2, "text": "x"}]}
        self.assertEqual(self.run_review()["status"], "changes_requested")
        self.r.checks = [[{"name": "build", "bucket": "fail", "link": ""}]]
        self.assertEqual(self.run_review()["status"], "ci_failed")

    NO_RUNNER_CHECK = [{"name": "analysis", "bucket": "fail", "link": "https://github.com/o/r/actions/runs/5/job/9"}]
    NO_RUNNER_JOBS = '[{"name": "analysis", "runner": "home-server-1", "failed": []}]'

    def test_runner_failure_is_rerun_up_to_the_limit_and_then_goes_to_a_human(self):
        self.r.checks, self.r.jobs = [self.NO_RUNNER_CHECK], self.NO_RUNNER_JOBS
        for _ in range(review.CI_INFRA_RERUNS):
            self.assertEqual(self.run_review()["status"], "ci_rerun")
        self.assertEqual(self.r.reruns, ["5"] * review.CI_INFRA_RERUNS)
        res = self.run_review()
        self.assertEqual(res["status"], "limit_reached")
        self.assertEqual(self.r.reruns, ["5"] * review.CI_INFRA_RERUNS)  # больше не перезапускаем
        self.assertIn("CI", res["message"])  # очередь по нему выбирает объяснение «CI»
        self.assertIn("analysis", res["message"])
        self.assertIn("needs-human", self.r.labels)
        self.assertEqual(self.last_report()["status"], "limit_reached")
        self.assertEqual(self.reviewer_calls, [])

    def test_runner_reruns_are_counted_for_the_project_and_a_red_ci_between_does_not_reset_them(self):
        # так было: ci_failed между двумя сбоями раннера сбрасывал счёт задачи, а новая задача начинала с нуля
        aiflow.write_json(self.root / ".aiflow" / "config.json", {"max_ci_fixes": 5})
        self.r.checks, self.r.jobs = [self.NO_RUNNER_CHECK], self.NO_RUNNER_JOBS
        self.assertEqual(self.run_review()["status"], "ci_rerun")
        self.r.jobs = '[{"name": "analysis", "runner": "home-server-1", "failed": ["Test"]}]'
        self.assertEqual(self.run_review()["status"], "ci_failed")
        self.r.jobs = self.NO_RUNNER_JOBS
        self.assertEqual(self.run_review()["status"], "ci_rerun")
        a = self.store.task("a")
        a.update(state="merged", pr=9)
        self.store.save_task(a)
        b = self.add("b")
        b.update(state="in_review", pr=1, plan_approved=True, comments_floor=aiflow.iso())
        self.store.save_task(b)
        self.assertEqual(self.run_review()["status"], "ci_rerun")
        self.assertEqual(aiflow.infra_reruns(self.root)["analysis"]["n"], 3)
        self.assertEqual(self.run_review()["status"], "limit_reached")

    def test_green_ci_forgets_only_the_jobs_that_passed(self):
        aiflow.bump_infra_reruns(self.root, ["build", "deploy"], "https://github.com/o/r/actions/runs/5")
        self.assertEqual(self.run_review()["status"], "approved")
        self.assertEqual(list(aiflow.infra_reruns(self.root)), ["deploy"])

    def test_unanswered_human_comment_is_capped(self):
        self.r.pr["comments"] = [{"author": {"login": "me"}, "body": "<!-- human -->\nпоправь",
                                  "createdAt": "2099-01-01T00:00:00Z"}]
        for _ in range(review.HUMAN_INPUT_REPEATS):
            self.assertEqual(self.run_review()["status"], "human_input")
        self.assertEqual(self.run_review()["status"], "error")

    def test_branch_behind_base_is_not_merged(self):
        self.r.behind = 2
        res = self.run_review()
        self.assertEqual(res["status"], "merge_conflict")
        self.assertEqual(self.r.merges, [])
        self.assertEqual(len(self.r.published), 1)

    def test_same_diff_after_rebase_is_not_reviewed_again(self):
        self.r.behind = 1
        self.assertEqual(self.run_review()["status"], "merge_conflict")
        self.r.behind = 0
        self.r.pr["headRefOid"] = "sha2"  # rebase: новый коммит, те же изменения
        self.r.reviews = [{"id": 1, "state": "COMMENTED", "body": review.REVIEW_MARKER, "submitted_at": "2026-01-01T00:00:00Z"}]
        res = self.run_review()
        self.assertEqual(res["status"], "approved")
        self.assertTrue(res["reused_approval"])
        self.assertEqual(len(self.reviewer_calls), 1)
        self.assertEqual(len(self.r.published), 1)
        self.assertIn("sha2", self.r.merges[0])

    def test_reused_approval_is_not_stopped_by_the_round_limit(self):
        aiflow.write_json(self.root / ".aiflow" / "config.json", {"max_rounds": 1})
        self.r.behind = 1
        self.assertEqual(self.run_review()["status"], "merge_conflict")
        self.r.behind = 0
        self.r.reviews = [{"id": 1, "state": "COMMENTED", "body": review.REVIEW_MARKER, "submitted_at": "2026-01-01T00:00:00Z"}]
        self.assertEqual(self.run_review()["status"], "approved")

    def test_changed_diff_after_approval_is_reviewed_again(self):
        self.r.behind = 1
        self.run_review()
        self.r.behind = 0
        self.r.diff = DIFF + "+another line\n"
        self.assertEqual(self.run_review()["status"], "approved")
        self.assertEqual(len(self.reviewer_calls), 2)

    def test_round_limit(self):
        aiflow.write_json(self.root / ".aiflow" / "config.json", {"max_rounds": 2})
        self.r.reviews = [{"id": i, "state": "COMMENTED", "body": review.REVIEW_MARKER, "submitted_at": "2026-01-01T00:00:00Z"}
                          for i in (1, 2)]
        self.assertEqual(self.run_review()["status"], "limit_reached")
        self.assertEqual(self.reviewer_calls, [])

    def test_protected_path_blocks_without_the_reviewer(self):
        self.r.files = ["src/a.py", ".github/workflows/ci.yml"]
        res = self.run_review()
        self.assertEqual(res["status"], "changes_requested")
        self.assertEqual(self.reviewer_calls, [])

    def test_task_without_plan_gets_its_text_as_the_contract(self):
        self.patch("a", direct=True, brief="правь src/a.py:2", text="переименуй old в new")
        self.assertEqual(self.run_review()["status"], "approved")
        self.assertIn("переименуй old в new", self.reviewer_calls[0])
        self.assertIn("правь src/a.py:2", self.reviewer_calls[0])

    def test_task_with_plan_has_no_extra_contract(self):
        self.run_review()
        self.assertNotIn("Task without a plan", self.reviewer_calls[0])

    def test_nits_block_only_the_first_round(self):
        self.answer = {"summary": "мелочи", "comments": [{"severity": "nit", "file": "src/a.py", "line": 2, "text": "имя"}]}
        self.assertEqual(self.run_review()["status"], "changes_requested")
        self.r.reviews = [{"id": 1, "state": "COMMENTED", "body": review.REVIEW_MARKER, "submitted_at": "2026-01-01T00:00:00Z"}]
        res = self.run_review()
        self.assertEqual(res["status"], "approved")
        self.assertIn("необязательны", self.r.published[-1]["body"])

    def test_phase_is_written_while_the_round_runs_and_removed_after(self):
        phase_file = self.root / ".aiflow" / "a" / "phase.json"
        seen = []

        def reviewer(r, pr, rnd, max_rounds, model, brief, tmp, *rest, **kw):
            seen.append(aiflow.read_json(phase_file))
            return self.answer

        real_gh = self.r.gh_run

        def gh_run(*args, **kw):
            if args[:2] in (("pr", "checks"), ("pr", "merge")) and phase_file.exists():
                seen.append(aiflow.read_json(phase_file))
            return real_gh(*args, **kw)

        # ревьюер после CI: так порядок фаз известен заранее
        aiflow.write_json(self.root / ".aiflow" / "config.json", {"review_during_ci": False})
        self.r.checks = [[{"name": "build", "bucket": "pending"}], [{"name": "build", "bucket": "pass"}]]
        self.r.gh_run = gh_run
        with mock.patch.object(review, "call_reviewer", reviewer):
            self.assertEqual(self.run_review()["status"], "approved")
        self.assertEqual([p["phase"] for p in seen][:3], ["ci", "reviewer", "merge"])
        self.assertEqual(seen[1]["round"], 1)
        self.assertEqual(seen[0]["pid"], review.os.getpid())
        self.assertFalse(phase_file.exists())

    def test_phase_says_when_github_has_not_started_ci_yet(self):
        (self.root / ".github" / "workflows").mkdir(parents=True)
        (self.root / ".github" / "workflows" / "ci.yml").write_text("name: CI\n", encoding="utf-8")
        phase_file = self.root / ".aiflow" / "a" / "phase.json"
        seen = []
        self.r.checks = [[], [], [{"name": "build", "bucket": "pass"}]]
        with mock.patch.object(review.time, "sleep", lambda s: seen.append(aiflow.read_json(phase_file)["phase"])):
            self.assertEqual(self.run_review()["status"], "approved")
        self.assertEqual(seen, ["ci_appear", "ci_appear"])

    def test_closed_pr(self):
        self.r.pr["state"] = "MERGED"
        self.assertEqual(self.run_review()["status"], "already_closed")

    def test_rounds_the_human_added_lift_the_limit(self):
        self.r.reviews = [{"id": i, "state": "COMMENTED", "body": review.REVIEW_MARKER, "submitted_at": "2026-01-01T00:00:00Z"}
                          for i in range(5)]
        self.assertEqual(self.run_review()["status"], "limit_reached")
        self.assertEqual(self.reviewer_calls, [])
        self.patch("a", extra_rounds=2)  # человек нажал «Повторить»
        res = self.run_review()
        self.assertEqual((res["status"], res["round"], res["max_rounds"]), ("approved", 6, 7))
        self.assertEqual(len(self.reviewer_calls), 1)

    # ---- раунды после первого идут в сессии прошлого раунда

    def second_round(self, session: str | None = "ses_round1", commit: str = "c0ffee1") -> list[dict]:
        """PR после первого раунда: ревью опубликовано на коммите commit, сессия ревьюера записана."""
        self.r.reviews = [{"id": 1, "state": "COMMENTED", "body": review.REVIEW_MARKER,
                           "submitted_at": "2026-01-01T00:00:00Z", "commit_id": commit}]
        self.r.pr["headRefOid"] = "beef002"
        if session:
            aiflow.write_json(self.root / ".aiflow" / "a" / "reviewer.json", {"runs": [
                {"session": "ses_plan", "round": 1, "pr": 1, "kind": "plan"},
                {"session": session, "round": 1, "pr": 1}]})
        calls: list[dict] = []

        def reviewer(r, pr, rnd, max_rounds, model, brief, tmp, *rest, **kw):
            calls.append({"brief": brief, **kw})
            return self.answer

        for p in (mock.patch.object(review, "call_reviewer", reviewer),
                  mock.patch.object(review, "commit_exists", lambda r, sha: sha == "c0ffee1")):
            p.start()
            self.addCleanup(p.stop)
        return calls

    def test_second_round_goes_on_in_the_session_of_the_first(self):
        calls = self.second_round()
        self.assertEqual(self.run_review()["status"], "approved")
        session, brief = calls[0]["resume"]
        self.assertEqual(session, "ses_round1")  # сессия ревью кода, а не ревью плана
        self.assertIn("round 2 of 5, the continuation of your review", brief)
        self.assertIn("git diff c0ffee1 beef002 --stat", brief)
        self.assertIn("do not read again what did not change", brief)
        self.assertNotIn("Read yourself: the PR description", brief)  # это — в полном задании, на случай новой сессии
        self.assertIn("Read yourself: the PR description", calls[0]["brief"])

    def test_round_without_new_commits_says_so(self):
        calls = self.second_round()
        self.r.pr["headRefOid"] = "c0ffee1"  # исполнитель только ответил в тредах
        self.assertEqual(self.run_review()["status"], "approved")
        self.assertIn("There are no new commits after your last round", calls[0]["resume"][1])
        self.assertNotIn("git diff", calls[0]["resume"][1])

    def test_round_starts_a_new_session_when_the_last_one_cannot_be_continued(self):
        for why, setup in (("сессия прошлого раунда не записана", lambda: self.second_round(session=None)),
                           ("коммита прошлого раунда нет в рабочей копии", lambda: self.second_round(commit="deadbee")),
                           ("так настроено", lambda: (aiflow.write_json(self.root / ".aiflow" / "config.json",
                                                                       {"reviewer_session": "fresh"}), self.second_round())[1])):
            with self.subTest(why):
                calls = setup()
                self.assertEqual(self.run_review()["status"], "approved")
                self.assertIsNone(calls[0]["resume"])
                self.store.approved_path("a").unlink(missing_ok=True)  # следующий случай — снова настоящий раунд

    # ---- ревьюер работает, пока идёт CI

    def ci_runs_until(self, gate: threading.Event, final: str, before_final=None) -> None:
        """Проверки CI «идут», пока не поднят gate, потом кончаются с итогом final."""
        real_gh = self.r.gh_run

        def gh_run(*args, **kw):
            if args[:2] == ("pr", "checks"):
                if gate.is_set() and before_final:
                    before_final()
                bucket = final if gate.is_set() else "pending"
                return out(json.dumps([{"name": "build", "bucket": bucket, "link": ""}]))
            return real_gh(*args, **kw)

        self.r.gh_run = gh_run

    def test_reviewer_works_while_ci_runs(self):
        # так было в жизни: три раунда, и в каждом ревьюер 8–10 минут ждал сборку, прежде чем начать читать
        ci_done = threading.Event()
        self.ci_runs_until(ci_done, "pass")
        started_before_ci_ended = []

        def reviewer(r, pr, rnd, max_rounds, model, brief, tmp, *rest, **kw):
            started_before_ci_ended.append(not ci_done.is_set())
            ci_done.set()
            return self.answer

        with mock.patch.object(review, "call_reviewer", reviewer):
            res = self.run_review()
        self.assertEqual(res["status"], "approved")
        self.assertEqual(started_before_ci_ended, [True])
        self.assertEqual(len(self.r.merges), 1)

    def test_ci_that_turns_red_stops_the_reviewer_and_spends_no_round(self):
        ci_done = threading.Event()
        self.ci_runs_until(ci_done, "fail")
        stopped = []

        def reviewer(r, pr, rnd, max_rounds, model, brief, tmp, *rest, cancel=None, **kw):
            ci_done.set()
            for _ in range(1000):  # настоящий ревьюер читал бы ещё минуты: его останавливает cancel
                if cancel():
                    stopped.append(True)
                    raise review.ReviewCancelled()
                threading.Event().wait(0.01)
            return self.answer

        with mock.patch.object(review, "call_reviewer", reviewer):
            res = self.run_review()
        self.assertEqual((res["status"], res["failed"]), ("ci_failed", ["build"]))
        self.assertEqual(stopped, [True])
        self.assertEqual(self.r.published, [])
        self.assertEqual(self.store.review("a")["round"], 0)  # раунд не израсходован
        self.assertEqual(self.store.review("a")["status"], "ci_failed")

    def test_reviewer_answer_is_not_published_when_ci_ends_red(self):
        # ревьюер ответил раньше, чем упала сборка: его замечания не публикуются — исход тот же, что без него
        ci_done = threading.Event()
        self.ci_runs_until(ci_done, "fail")
        self.answer = {"summary": "плохо", "comments": [{"severity": "blocking", "file": "src/a.py", "line": 2, "text": "x"}]}

        def reviewer(r, pr, rnd, max_rounds, model, brief, tmp, *rest, **kw):
            ci_done.set()
            return self.answer

        with mock.patch.object(review, "call_reviewer", reviewer):
            res = self.run_review()
        self.assertEqual(res["status"], "ci_failed")
        self.assertEqual(self.r.published, [])
        self.assertEqual(self.r.merges, [])

    def test_reviewer_failure_does_not_hide_a_red_ci(self):
        ci_done = threading.Event()
        self.ci_runs_until(ci_done, "fail")

        def reviewer(r, pr, rnd, max_rounds, model, brief, tmp, *rest, cancel=None, **kw):
            ci_done.set()
            for _ in range(1000):
                if cancel():
                    break
                threading.Event().wait(0.01)
            raise RuntimeError("ревьюер не вернул валидный JSON")

        with mock.patch.object(review, "call_reviewer", reviewer):
            self.assertEqual(self.run_review()["status"], "ci_failed")

    def test_reviewer_failure_with_ci_still_running_is_an_error(self):
        self.ci_runs_until(threading.Event(), "pass")  # CI так и не кончится

        def reviewer(r, pr, rnd, max_rounds, model, brief, tmp, *rest, **kw):
            raise RuntimeError("ревьюер не вернул валидный JSON")

        with mock.patch.object(review, "call_reviewer", reviewer):
            res = self.run_review()
        self.assertEqual(res["status"], "error")
        self.assertIn("валидный JSON", res["message"])

    def test_panel_sees_that_the_reviewer_answered_and_ci_still_runs(self):
        phase_file = self.root / ".aiflow" / "a" / "phase.json"
        answered = threading.Event()
        seen = []

        def wait_for_the_phase():
            ph = {}
            for _ in range(500):
                ph = aiflow.read_json(phase_file, {}) or {}
                if ph.get("phase") == "ci":
                    break
                threading.Event().wait(0.01)
            seen.append(ph)

        self.ci_runs_until(answered, "pass", before_final=wait_for_the_phase)

        def reviewer(r, pr, rnd, max_rounds, model, brief, tmp, *rest, **kw):
            seen.append(aiflow.read_json(phase_file))
            answered.set()
            return self.answer

        with mock.patch.object(review, "call_reviewer", reviewer):
            self.assertEqual(self.run_review()["status"], "approved")
        self.assertEqual(seen[0]["phase"], "reviewer")
        self.assertEqual((seen[1]["phase"], seen[1]["reviewed"]), ("ci", True))
        self.patch("a", ci={"total": 3, "passed": 2, "failed": 0, "pending": 1})
        aiflow.write_json(phase_file, {**seen[1], "at": aiflow.iso(), "since": aiflow.iso()})
        self.assertEqual(aiflow.review_activity(self.store, self.task("a"), None, 5), "ревьюер ответил, ждёт CI: прошло 2 из 3")
        aiflow.write_json(phase_file, {**seen[0], "at": aiflow.iso(), "since": aiflow.iso()})
        self.assertEqual(aiflow.review_activity(self.store, self.task("a"), None, 5),
                         "ревьюер opencode, раунд 1/5; CI: прошло 2 из 3")

    def test_reviewer_can_be_told_to_wait_for_ci(self):
        aiflow.write_json(self.root / ".aiflow" / "config.json", {"review_during_ci": False})
        self.r.checks = [[{"name": "build", "bucket": "pending"}], [{"name": "build", "bucket": "pending"}],
                         [{"name": "build", "bucket": "pass"}]]
        left = []

        def reviewer(r, pr, rnd, max_rounds, model, brief, tmp, *rest, **kw):
            left.append(len(self.r.checks))
            return self.answer

        with mock.patch.object(review, "call_reviewer", reviewer):
            self.assertEqual(self.run_review()["status"], "approved")
        self.assertEqual(left, [1])  # ревьюер начал, когда проверки уже кончились

    def test_protected_path_waits_for_ci_without_the_reviewer(self):
        self.r.files = ["src/a.py", ".github/workflows/ci.yml"]
        self.r.checks = [[{"name": "build", "bucket": "pending"}], [{"name": "build", "bucket": "pass"}]]
        self.assertEqual(self.run_review()["status"], "changes_requested")
        self.assertEqual(self.reviewer_calls, [])
        self.assertEqual(len(self.r.checks), 1)


class Pieces(unittest.TestCase):
    def test_final_verdict(self):
        nit = [{"severity": "nit"}]
        blocking = [{"severity": "blocking"}, {"severity": "nit"}]
        fv = review.final_verdict
        self.assertEqual(fv("approve", [], [], 1, 5, 1), "approve")
        self.assertEqual(fv("changes", nit, [], 1, 5, 1), "changes")
        self.assertEqual(fv("changes", nit, [], 2, 5, 1), "approve")
        self.assertEqual(fv("changes", nit, [], 2, 5, 3), "changes")
        self.assertEqual(fv("changes", nit, [], 5, 5, 9), "approve")  # последний раунд — всегда
        self.assertEqual(fv("changes", nit, [], 1, 1, 1), "approve")
        self.assertEqual(fv("changes", nit, [], 1, 5, 0), "approve")
        self.assertEqual(fv("changes", blocking, [], 5, 5, 1), "changes")
        self.assertEqual(fv("approve", [], [{"comment_id": 1}], 3, 5, 1), "changes")
        self.assertEqual(fv("changes", nit, [{"comment_id": 1}], 3, 5, 1), "changes")

    def test_unknown_severity_is_blocking(self):
        verdict, cs, _ = review.normalize({"comments": [{"severity": "wat", "text": "x"}]}, False)
        self.assertEqual((verdict, cs[0]["severity"]), ("changes", "blocking"))
        verdict, cs, _ = review.normalize({"comments": []}, True)
        self.assertEqual(verdict, "changes")  # большой дифф без подтверждения, что дочитан
        self.assertEqual(review.normalize({"comments": [], "diff_fully_read": True}, True)[0], "approve")


    def test_wait_checks_outcomes(self):
        def runner(answers):
            answers = list(answers)

            def gh_run(*args, **kw):
                if "--watch" in args:
                    return out()
                cur = answers.pop(0) if len(answers) > 1 else answers[0]
                return out(json.dumps(cur)) if cur else out("", 1, "no checks reported")
            return SimpleNamespace(gh_run=gh_run)

        slept: list = []
        ok = [{"name": "b", "bucket": "pass"}]
        self.assertEqual(review.wait_checks(runner([[]]), 1, 1)[0], "none")
        self.assertEqual(review.wait_checks(runner([[], [], ok]), 1, 1, True, 60, slept.append)[0], "pass")
        self.assertEqual(len(slept), 2)
        self.assertEqual(review.wait_checks(runner([[]]), 1, 1, True, 0, slept.append)[0], "none")
        self.assertEqual(review.wait_checks(runner([[{"name": "b", "bucket": "fail"}]]), 1, 1)[0], "fail")
        self.assertEqual(review.wait_checks(runner([[{"name": "b", "bucket": "pending"}]]), 1, 0)[0], "pending")

    def test_skipped_jobs_are_not_checks(self):
        # workflow не собирает черновики: у PR, который только что вышел из черновика, на коммите одни пропуски
        def runner(answers):
            answers = list(answers)

            def gh_run(*args, **kw):
                if "--watch" in args:
                    return out()
                return out(json.dumps(answers.pop(0) if len(answers) > 1 else answers[0]))
            return SimpleNamespace(gh_run=gh_run)

        skipped = [{"name": "backend", "bucket": "skipping"}, {"name": "frontend", "bucket": "skipping"}]
        ok = [{"name": "backend", "bucket": "pass"}, {"name": "docs", "bucket": "skipping"}]
        slept: list = []
        # одни пропуски — проверок нет: ждём настоящую сборку, а не объявляем «прошло»
        self.assertEqual(review.wait_checks(runner([skipped]), 1, 1, True, 0, slept.append)[0], "none")
        self.assertEqual(review.wait_checks(runner([skipped, skipped, ok]), 1, 1, True, 60, slept.append)[0], "pass")
        self.assertEqual(len(slept), 2)
        # пропуск рядом с настоящей проверкой итог не меняет
        bad = [{"name": "backend", "bucket": "fail"}, {"name": "docs", "bucket": "skipping"}]
        state, failed = review.wait_checks(runner([bad]), 1, 1)
        self.assertEqual((state, [c["name"] for c in failed]), ("fail", ["backend"]))

    def test_checks_are_read_again_until_they_end(self):
        # так было в жизни: gh --watch вышел в секунду, когда CI закончился, а следующее чтение ещё показало
        # «идёт» — и ревью сообщило «CI не завершился за 45 мин» после пяти минут ожидания. Теперь проверки
        # перечитываются, пока идут, и gh --watch не вызывается
        pending, ok = [{"name": "b", "bucket": "pending"}], [{"name": "b", "bucket": "pass"}]
        answers, slept = [pending, pending, ok], []

        def gh_run(*args, **kw):
            self.assertNotIn("--watch", args)
            return out(json.dumps(answers.pop(0) if len(answers) > 1 else answers[0]))

        state, failed = review.wait_checks(SimpleNamespace(gh_run=gh_run), 1, 45, sleep=slept.append)
        self.assertEqual((state, failed), ("pass", []))
        self.assertEqual(slept, [review.CI_POLL_SECONDS] * 2)

    def test_checks_that_do_not_end_in_time_are_a_real_timeout(self):
        def gh_run(*args, **kw):
            return out(json.dumps([{"name": "b", "bucket": "pending"}]))

        self.assertEqual(review.wait_checks(SimpleNamespace(gh_run=gh_run), 1, 0)[0], "pending")

    def test_one_failed_read_of_the_checks_does_not_end_the_wait(self):
        pending, ok = [{"name": "b", "bucket": "pending"}], [{"name": "b", "bucket": "pass"}]
        answers = [out(json.dumps(pending)), out("", 1, "HTTP 502"), out(json.dumps(ok))]
        runner = SimpleNamespace(gh_run=lambda *a, **k: answers.pop(0))
        self.assertEqual(review.wait_checks(runner, 1, 45, sleep=lambda s: None)[0], "pass")

        answers = [out(json.dumps(pending))] + [out("", 1, "HTTP 502")] * review.CI_READ_FAILURES
        with self.assertRaises(RuntimeError):
            review.wait_checks(runner, 1, 45, sleep=lambda s: None)

    def test_new_commit_during_the_wait_is_waited_for(self):
        # посреди ожидания в PR пришёл коммит: его проверок ещё нет — это не «CI нет», ждём дальше
        pending, ok = [{"name": "b", "bucket": "pending"}], [{"name": "b", "bucket": "pass"}]
        answers = [out(json.dumps(pending)), out("", 1, "no checks reported"), out(json.dumps(pending)), out(json.dumps(ok))]
        runner = SimpleNamespace(gh_run=lambda *a, **k: answers.pop(0))
        self.assertEqual(review.wait_checks(runner, 1, 45, sleep=lambda s: None)[0], "pass")

    def test_background_wait_stops_with_the_round(self):
        runner = SimpleNamespace(gh_run=lambda *a, **k: out(json.dumps([{"name": "b", "bucket": "pending"}])))
        with mock.patch.object(review, "CI_POLL_SECONDS", 0.01):
            watch = review.CiWatch(runner, 1, 45, [{"name": "b", "bucket": "pending"}], lambda state: state != "pass")
            self.assertFalse(watch.red())
            watch.stop()
            self.assertTrue(watch.done.wait(5))
        self.assertIsInstance(watch.error, review.WatchStopped)

    def test_timeout_kills_the_whole_process_tree(self):
        """Обёртка запускает потомка, который держит вывод открытым: таймаут должен убить обоих и вернуться."""
        import subprocess
        import sys
        import time
        child = "import time; time.sleep(120)"
        parent = f"import subprocess, sys; subprocess.Popen([sys.executable, '-c', {child!r}]).wait()"
        started = time.time()
        with self.assertRaises(subprocess.TimeoutExpired):
            aiflow.run_tree([sys.executable, "-c", parent], timeout=2)
        self.assertLess(time.time() - started, 30)
        ok = aiflow.run_tree([sys.executable, "-c", "import sys; print(sys.stdin.read().upper())"], input="hello")
        self.assertEqual((ok.returncode, ok.stdout.strip()), (0, "HELLO"))

    def test_github_500_is_retried_for_reads_only(self):
        busy = "HTTP 500: Server Error: Sorry, this diff is temporarily unavailable due to heavy server load."
        self.assertTrue(aiflow.GH_NET_ANY.search(busy))
        calls = []

        def call():
            calls.append(1)
            return SimpleNamespace(returncode=0 if len(calls) > 1 else 1, stdout="", stderr=busy)

        with mock.patch.object(aiflow.time, "sleep", lambda s: None):
            self.assertEqual(aiflow.gh_with_retry(call, ["pr", "diff", "1"]).returncode, 0)
            self.assertEqual(len(calls), 2)
            calls.clear()
            self.assertEqual(aiflow.gh_with_retry(call, ["pr", "merge", "1"]).returncode, 1)  # запись не повторяем
            self.assertEqual(len(calls), 1)

    def test_ci_failed_without_a_failed_step_is_the_runner(self):
        jobs = {"1": '[{"name": "analysis", "runner": "home-server-1", "failed": []}]',
                "2": '[{"name": "backend", "runner": "home-server-2", "failed": ["Test"]}]'}

        def gh_run(*args, check=True, timeout=180):
            run_id = review.re.search(r"runs/(\d+)/jobs", args[1]).group(1)
            return SimpleNamespace(returncode=0, stdout=jobs[run_id], stderr="")

        r = SimpleNamespace(gh_run=gh_run)
        link = "https://github.com/o/r/actions/runs/{}/job/9"
        self.assertEqual(review.ci_infra(r, [{"name": "analysis", "link": link.format(1)}]),
                         {"1": {"text": "analysis (home-server-1)", "jobs": ["analysis"]}})
        self.assertEqual(review.ci_infra(r, [{"name": "analysis", "link": link.format(1)},
                                             {"name": "backend", "link": link.format(2)}]), {})  # упал и код
        self.assertEqual(review.ci_infra(r, [{"name": "lint", "link": ""}]), {})  # не GitHub Actions — не знаем

    def test_hung_read_is_retried_once_and_a_write_never(self):
        # так было: gh run list молчал минуту, и проход очереди падал целиком
        calls = []

        def hangs(times):
            def call():
                calls.append(1)
                if len(calls) <= times:
                    raise aiflow.AiflowError("таймаут 60 с: gh run list")
                return SimpleNamespace(returncode=0, stdout="[]", stderr="")
            return call

        self.assertEqual(aiflow.gh_with_retry(hangs(1), ["run", "list"]).returncode, 0)
        self.assertEqual(len(calls), 2)
        for times, args in ((2, ["run", "list"]), (1, ["pr", "merge", "1"])):
            calls.clear()
            with self.subTest(args=args), self.assertRaisesRegex(aiflow.AiflowError, "таймаут"):
                aiflow.gh_with_retry(hangs(times), args)
            self.assertEqual(len(calls), 2 if args[0] == "run" else 1)

    def test_diff_lines(self):
        self.assertEqual(review.diff_lines(DIFF), {"src/a.py": {1, 2, 3}})

    @unittest.skipUnless(shutil.which("git"), "нужен git")
    def test_patch_id_ignores_line_numbers(self):
        r = review.Runner("gh", "opencode", None, review.Path.cwd())
        moved = DIFF.replace("@@ -1,2 +1,3 @@", "@@ -41,2 +41,3 @@")
        self.assertEqual(review.patch_id(r, DIFF), review.patch_id(r, moved))
        self.assertNotEqual(review.patch_id(r, DIFF), review.patch_id(r, DIFF.replace("+more", "+other")))
        self.assertIsNone(review.patch_id(r, "  "))


def ev(kind: str, **part) -> dict:
    return {"type": kind, "timestamp": 1, "sessionID": "ses_test1", "part": part}


# события настоящего прогона opencode 1.19.5 (--format json), сокращённо
PROBE = [
    ev("step_start", type="step-start"),
    ev("tool_use", type="tool", tool="read", state={"status": "completed", "input": {"filePath": "C:\\repo\\src\\Import.cs"}}),
    ev("step_finish", type="step-finish", reason="tool-calls", cost=0.0014,
       tokens={"total": 10683, "input": 8757, "output": 99, "reasoning": 35, "cache": {"write": 0, "read": 1792}}),
    ev("step_start", type="step-start"),
    ev("text", type="text", text='{"summary": "ок", "comments": [], "threads": []}'),
    ev("step_finish", type="step-finish", reason="stop", cost=0.0006,
       tokens={"total": 900, "input": 700, "output": 60, "reasoning": 0, "cache": {"write": 5, "read": 100}}),
]


class Reviewer(ProjectCase):
    """Запуск ревьюера: поток событий opencode, расход, сторож тишины. Вместо opencode — скрипт на Python."""

    def fake_opencode(self, body: str) -> list[str]:
        script = self.tmp / "fake_opencode.py"
        script.write_text("import sys, json, time\nsys.stdin.read()\n" + body, encoding="utf-8")
        return [review.sys.executable, str(script)]

    def emit(self, events: list[dict]) -> str:
        return "".join(f"print({json.dumps(json.dumps(e))}, flush=True)\n" for e in events)

    def test_usage_and_answer_from_events(self):
        u = review.events_usage(PROBE)
        self.assertEqual((u["input"], u["output"], u["cache_read"], u["cache_write"], u["steps"]), (9457, 194, 1892, 5, 2))
        self.assertAlmostEqual(u["cost"], 0.002)
        self.assertEqual(review.extract_json(review.events_text(PROBE))["summary"], "ок")
        self.assertEqual(review.events_text([ev("text", type="text", text="черновик"), *PROBE[1:]])[:1], "{")
        self.assertEqual(review.tool_note(PROBE[1]["part"]), "читает Import.cs")
        self.assertEqual(review.tool_note({"tool": "bash", "state": {"input": {"command": "gh pr diff 7"}}}), "выполняет gh pr diff 7")

    def test_stream_reads_events_as_they_come(self):
        seen = []
        cmd = self.fake_opencode('print("not json")\n' + self.emit(PROBE))
        code, events, other, err = review.stream_events(cmd, env=None, cwd=self.tmp, input="brief", timeout=60, idle=30,
                                                        on_event=seen.append)
        self.assertEqual(code, 0)
        self.assertEqual([e["type"] for e in events], [e["type"] for e in PROBE])
        self.assertEqual(len(seen), len(PROBE))
        self.assertEqual(other, "not json")

    def test_silent_reviewer_is_stopped_early(self):
        cmd = self.fake_opencode(self.emit(PROBE[:2]) + "time.sleep(120)\n")
        started = review.time.time()
        with self.assertRaises(review.ReviewerStalled):
            review.stream_events(cmd, env=None, cwd=self.tmp, input="", timeout=600, idle=2)
        self.assertLess(review.time.time() - started, 40)

    def test_reviewer_is_stopped_when_its_answer_is_not_needed(self):
        cmd = self.fake_opencode(self.emit(PROBE[:2]) + "time.sleep(120)\n")
        started = review.time.time()
        with self.assertRaises(review.ReviewCancelled):
            review.stream_events(cmd, env=None, cwd=self.tmp, input="", timeout=600, idle=300,
                                 cancel=lambda: review.time.time() - started > 1)
        self.assertLess(review.time.time() - started, 40)

    def test_total_timeout_still_applies(self):
        cmd = self.fake_opencode("while True:\n    print(json.dumps({'type': 'step_start', 'part': {}}), flush=True)\n    time.sleep(0.2)\n")
        with self.assertRaises(review.subprocess.TimeoutExpired):
            review.stream_events(cmd, env=None, cwd=self.tmp, input="", timeout=2, idle=30)

    def test_round_records_usage_session_and_phase(self):
        t = self.add("a")
        t.update(state="in_review", pr=7)
        self.store.save_task(t)
        review.CTX.update(root=self.root, task=t, pr=7, round=1, phase=None)
        self.addCleanup(lambda: review.CTX.update(root=None, task=None, pr=None, round=None, phase=None))
        cmd = self.fake_opencode(self.emit(PROBE))
        r = SimpleNamespace(opencode=cmd[0], cwd=self.tmp, plain_env={})
        phases = []
        real_phase, real_popen = review.set_phase, review.subprocess.Popen

        def spy(phase, **detail):
            phases.append((phase, detail))
            real_phase(phase, **detail)

        # вместо «opencode run …» запускаем подделку, остальное (каналы, окружение) — как в жизни
        with mock.patch.object(review, "reviewer_config", lambda r, tmp, name="reviewer": None), mock.patch.object(review, "set_phase", spy), \
                mock.patch.object(review.subprocess, "Popen", lambda c, **kw: real_popen(cmd, **kw)):
            data = review.call_reviewer(r, 7, 1, 5, "opencode-go/deepseek", "brief", self.tmp)
        self.assertEqual(data["summary"], "ок")
        runs = aiflow.reviewer_runs(self.store, "a")
        self.assertEqual(len(runs), 1)
        self.assertEqual((runs[0]["session"], runs[0]["round"], runs[0]["model"], runs[0]["input"]),
                         ("ses_test1", 1, "opencode-go/deepseek", 9457))
        self.assertAlmostEqual(runs[0]["cost"], 0.002)
        self.assertEqual(phases[0][1]["doing"], "читает Import.cs")
        self.assertEqual(phases[-1][1]["steps"], 2)
        usage = aiflow.reviewer_usage(self.store, "a")
        self.assertEqual(usage["role"], "reviewer")
        self.assertAlmostEqual(usage["models"]["opencode-go/deepseek"]["reported_cost"], 0.002)


    # -- ответ не по схеме: починка в той же сессии вместо нового ревью
    def scripted(self, replies: list[list[dict]]):
        """Вместо opencode — заготовленные прогоны: каждый вызов stream_events отдаёт следующий."""
        t = self.add("a")
        t.update(state="in_review", pr=7)
        self.store.save_task(t)
        review.CTX.update(root=self.root, task=t, pr=7, round=1, phase=None)
        self.addCleanup(lambda: review.CTX.update(root=None, task=None, pr=None, round=None, phase=None))
        calls: list[dict] = []

        def fake(cmd, *, env, cwd, input, timeout, idle, on_event=None, cancel=None):
            events = replies[len(calls)]
            calls.append({"cmd": cmd, "input": input})
            for e in events:
                on_event(e)
            return 0, events, "", ""

        r = SimpleNamespace(opencode="opencode", cwd=self.tmp, plain_env={},
                            run=lambda *a, **k: SimpleNamespace(stdout=""))
        patches = [mock.patch.object(review, "reviewer_config", lambda r, tmp, name="reviewer": None),
                   mock.patch.object(review, "stream_events", fake)]
        for x in patches:
            x.start()
            self.addCleanup(x.stop)
        return r, calls

    def test_turn_that_ended_on_a_rejected_tool_is_repaired_in_the_same_session(self):
        # так было в жизни: модель отработала несколько шагов, последний вызов инструмента отклонён, текста нет
        r, calls = self.scripted([PROBE[:3], PROBE[3:]])
        data = review.call_reviewer(r, 7, 1, 5, "m/x", "brief", self.tmp)
        self.assertEqual(data["summary"], "ок")
        self.assertEqual(len(calls), 2)
        self.assertEqual(calls[0]["input"], "brief")
        second = calls[1]["cmd"]
        self.assertEqual(second[second.index("--session") + 1], "ses_test1")
        self.assertEqual(calls[1]["input"], "")  # задание второй раз не отправляется: оно уже в сессии
        self.assertIn("Do not start the review again", second[2])
        self.assertIn("rejected", second[2])
        runs = aiflow.reviewer_runs(self.store, "a")
        self.assertEqual([bool(x.get("repair")) for x in runs], [False, True])  # расход починки тоже записан

    def test_next_round_continues_the_session_of_the_last_one(self):
        # так было в жизни: каждый раунд шёл в новой сессии и читал PR с начала — 58 шагов, потом 52
        r, calls = self.scripted([PROBE])
        data = review.call_reviewer(r, 7, 2, 5, "m/x", "full brief", self.tmp, resume=("ses_round1", "what changed"))
        self.assertEqual(data["summary"], "ок")
        self.assertEqual(len(calls), 1)
        cmd = calls[0]["cmd"]
        self.assertEqual(cmd[cmd.index("--session") + 1], "ses_round1")
        self.assertNotIn("--title", cmd)  # сессия уже названа
        self.assertIn("Continue the review of pull request #7: round 2 of 5", cmd[2])
        self.assertEqual(calls[0]["input"], "what changed")  # полное задание в свою сессию не отправляется
        self.assertTrue(aiflow.reviewer_runs(self.store, "a")[0]["resumed"])

    def test_lost_session_falls_back_to_a_new_one_with_the_full_brief(self):
        r, calls = self.scripted([[], PROBE])
        real = review.stream_events

        def missing_then_real(cmd, **kw):
            if "--session" in cmd:
                calls.append({"cmd": cmd, "input": kw["input"]})
                return 1, [], "", "Error: Session not found"
            return real(cmd, **kw)

        with mock.patch.object(review, "stream_events", missing_then_real):
            data = review.call_reviewer(r, 7, 2, 5, "m/x", "full brief", self.tmp, resume=("ses_gone", "what changed"))
        self.assertEqual(data["summary"], "ок")
        fresh = calls[1]
        self.assertNotIn("--session", fresh["cmd"])
        self.assertNotIn("--pure", fresh["cmd"])  # сессии нет — это не сбой плагинов opencode
        self.assertIn("--title", fresh["cmd"])
        self.assertEqual(fresh["input"], "full brief")

    def test_stalled_continuation_falls_back_to_a_new_session(self):
        # так было в жизни: продолжение молчало 5 минут, ревью падало, и каждый повтор продолжал ту же сессию
        r, calls = self.scripted([[], PROBE])
        real = review.stream_events

        def stall_then_real(cmd, **kw):
            if "--session" in cmd:
                calls.append({"cmd": cmd, "input": kw["input"]})
                raise review.ReviewerStalled("ревьюер opencode молчит 5 мин и был остановлен")
            return real(cmd, **kw)

        with mock.patch.object(review, "stream_events", stall_then_real):
            data = review.call_reviewer(r, 7, 2, 5, "m/x", "full brief", self.tmp, resume=("ses_stuck", "what changed"))
        self.assertEqual(data["summary"], "ок")
        self.assertEqual(len(calls), 2)
        self.assertNotIn("--session", calls[1]["cmd"])
        self.assertEqual(calls[1]["input"], "full brief")

    def test_session_is_continued_from_its_own_directory(self):
        # так было в жизни: прошлый раунд звали из frontend, и продолжение из корня молчало
        where: list[Path] = []
        real_fake = None

        def listing(*a, **k):
            return SimpleNamespace(stdout=json.dumps([
                {"id": "ses_sub", "directory": str(self.tmp / "frontend")},
                {"id": "ses_here", "directory": str(self.tmp)},
                {"id": "ses_away", "directory": str(self.tmp.parent / "elsewhere")}]))

        (self.tmp / "frontend").mkdir()
        for sid, continued, cwd in (("ses_sub", True, self.tmp / "frontend"), ("ses_here", True, self.tmp),
                                    ("ses_away", False, self.tmp)):
            with self.subTest(sid):
                r, calls = self.scripted([PROBE])
                r.run = listing
                real_fake = review.stream_events

                def spy(cmd, real_fake=real_fake, **kw):
                    where.append(Path(kw["cwd"]))
                    return real_fake(cmd, **kw)

                with mock.patch.object(review, "stream_events", spy):
                    review.call_reviewer(r, 7, 2, 5, "m/x", "full brief", self.tmp, resume=(sid, "what changed"))
                self.assertEqual("--session" in calls[0]["cmd"], continued)
                self.assertEqual(where[-1], cwd)
                if not continued:
                    self.assertEqual(calls[0]["input"], "full brief")

    def test_reviewer_works_from_the_top_of_the_working_copy(self):
        # так было в жизни: исполнитель звал aiflow review из frontend/app, и сессия ревьюера записывалась туда
        repo = self.tmp / "repo"
        (repo / "frontend" / "app").mkdir(parents=True)
        subprocess.run(["git", "init", "-q", str(repo)], check=True)
        self.assertTrue(review.same_dir(review.work_top(repo / "frontend" / "app"), repo))
        self.assertEqual(review.work_top(self.tmp), self.tmp)  # не git — сам каталог

    def test_reply_in_the_wrong_form_is_repaired_too(self):
        prose = [PROBE[0], ev("text", type="text", text="Замечаний нет, всё хорошо."), PROBE[5]]
        r, calls = self.scripted([prose, PROBE[3:]])
        self.assertEqual(review.call_reviewer(r, 7, 1, 5, "m/x", "brief", self.tmp)["comments"], [])
        self.assertIn("not one JSON object", calls[1]["cmd"][2])

    def test_failed_repair_starts_a_new_attempt_and_the_limit_holds(self):
        prose = [PROBE[0], ev("text", type="text", text="не JSON"), PROBE[5]]
        r, calls = self.scripted([prose] * (2 * review.PARSE_ATTEMPTS))
        with self.assertRaises(RuntimeError) as cm:
            review.call_reviewer(r, 7, 1, 5, "", "brief", self.tmp)
        self.assertIn("не вернул валидный JSON", str(cm.exception))
        self.assertEqual(len(calls), 2 * review.PARSE_ATTEMPTS)
        self.assertEqual(["--session" in c["cmd"] for c in calls], [False, True] * review.PARSE_ATTEMPTS)

    def test_other_names_of_the_same_keys_are_accepted(self):
        # ответ из жизни: findings вместо comments, issue вместо text, своя серьёзность
        reply = {"summary": "s", "findings": [{"severity": "must", "file": "a.sh", "line": 3, "issue": "сломано"}]}
        data = review.coerce_reply(reply, "comments")
        verdict, comments, _ = review.normalize(data, False)
        self.assertEqual(verdict, "changes")
        self.assertEqual(comments, [{"severity": "blocking", "file": "a.sh", "line": 3, "text": "сломано"}])
        plan = review.coerce_reply({"comments": [{"severity": "advice", "message": "уточнить"}]}, "findings")
        self.assertEqual(review.normalize_plan(plan)[0][0]["text"], "уточнить")

    def test_reply_without_a_list_of_comments_is_not_an_approval(self):
        self.assertIsNone(review.coerce_reply({"summary": "всё хорошо"}, "comments"))
        self.assertIsNone(review.coerce_reply({"comments": "нет"}, "comments"))
        self.assertIsNone(review.coerce_reply(None, "comments"))
        self.assertEqual(review.coerce_reply({"comments": []}, "comments"), {"comments": []})


class Streak(ProjectCase):
    def test_streak_counts_only_repeats(self):
        (self.root / ".aiflow" / "a").mkdir()
        self.assertEqual(review.bump_streak(self.root, "a", "ci_failed"), 1)
        self.assertEqual(review.bump_streak(self.root, "a", "ci_failed"), 2)
        self.assertEqual(review.bump_streak(self.root, "a", "human_input", "t1"), 1)
        self.assertEqual(review.bump_streak(self.root, "a", "human_input", "t2"), 1)
        review.clear_streak(self.root, "a")
        self.assertEqual(review.bump_streak(self.root, "a", "human_input", "t2"), 1)

    def test_runner_record_file(self):
        # тот же текст пишет и C# (CiInfraRecordTests): обе версии ведут один файл
        import aiflow_store
        with mock.patch.object(aiflow_store, "iso", lambda: "2026-12-15T10:00:00+00:00"):
            aiflow.bump_infra_reruns(self.root, ["analysis"], "https://x/runs/5")
            self.assertEqual(aiflow.tell_infra_jobs(self.root, ["analysis"]), ["analysis"])
            self.assertEqual(aiflow.tell_infra_jobs(self.root, ["analysis"]), [])
        path = self.root / ".aiflow" / aiflow.CI_INFRA_FILE
        self.assertEqual(path.read_text(encoding="utf-8"),
                         '{\n  "analysis": {\n    "n": 1,\n    "at": "2026-12-15T10:00:00+00:00",\n'
                         '    "url": "https://x/runs/5",\n    "told": "2026-12-15T10:00:00+00:00"\n  }\n}\n')
        path.write_text("не JSON", encoding="utf-8")
        self.assertEqual(aiflow.infra_reruns(self.root), {})
        aiflow.forget_infra_reruns(self.root, ["analysis"])
        aiflow.bump_infra_reruns(self.root, ["a", "b"], "u")
        aiflow.forget_infra_reruns(self.root, ["a", "b"])
        self.assertFalse(path.exists())

    def test_ci_required(self):
        self.assertFalse(review.ci_required({"require_ci": "auto"}, self.root))
        self.assertTrue(review.ci_required({"require_ci": True}, self.root))
        (self.root / ".github" / "workflows").mkdir(parents=True)
        (self.root / ".github" / "workflows" / "ci.yaml").write_text("x", encoding="utf-8")
        self.assertTrue(review.ci_required({"require_ci": "auto"}, self.root))
        self.assertTrue(review.ci_required({}, self.root))
        self.assertFalse(review.ci_required({"require_ci": False}, self.root))
        self.assertFalse(review.ci_required({"require_ci": "false"}, self.root))


if __name__ == "__main__":
    unittest.main()


class PlanReviewMain(ProjectCase):
    """aiflow review-plan: ревьюер плана на подделках gh и opencode."""

    def setUp(self):
        super().setUp()
        t = self.add("a")
        t.update(state="plan_check", pr=1, text="сделать экспорт в CSV")
        self.store.save_task(t)
        other = self.add("b")
        other.update(state="in_progress", title="Импорт")
        self.store.save_task(other)
        done = self.add("c")
        done.update(state="merged")
        self.store.save_task(done)
        self.r = FakeRunner(self)
        self.comments: list[str] = []
        real = self.r.gh_run

        def gh_run(*args, **kw):
            a = [str(x) for x in args]
            if a[:2] == ["pr", "comment"]:
                self.comments.append(review.Path(a[a.index("--body-file") + 1]).read_text(encoding="utf-8"))
                return out()
            return real(*args, **kw)

        self.r.gh_run = gh_run
        self.answer: dict | Exception = {"summary": "ок", "findings": []}
        self.calls: list[dict] = []

        def reviewer(r, pr, rnd, max_rounds, model, brief, tmp, **kw):
            self.calls.append({"brief": brief, **kw})
            if isinstance(self.answer, Exception):
                raise self.answer
            return self.answer

        for p in (mock.patch.object(review, "Runner", lambda *a, **k: self.r),
                  mock.patch.object(review, "call_reviewer", reviewer),
                  mock.patch.object(review.shutil, "which", lambda name: name),
                  mock.patch.object(aiflow, "repo_root", lambda *a, **k: self.root)):
            p.start()
            self.addCleanup(p.stop)
        self.addCleanup(lambda: review.CTX.update(root=None, task=None, pr=None, round=None, phase=None))

    def run_plan(self) -> tuple[int, dict]:
        buf = io.StringIO()
        with contextlib.redirect_stdout(buf):
            code = review.plan_main(["--pr", "1"])
        return code, json.loads(buf.getvalue())

    def test_clean_plan(self):
        code, res = self.run_plan()
        self.assertEqual((code, res["status"], res["findings"]), (0, "ok", []))
        self.assertEqual(aiflow.read_json(self.store.plan_review_path("a"))["status"], "ok")
        self.assertTrue(self.calls[0]["plan"])
        brief = self.calls[0]["brief"]
        self.assertIn("сделать экспорт в CSV", brief)  # текст задачи: с ним ревьюер сверяет план
        self.assertIn("- b: Импорт", brief)  # задачи в работе — для пересечений
        self.assertNotIn("- c:", brief)  # законченные не мешают
        self.assertTrue(self.comments[0].startswith(review.PLAN_REVIEW_MARKER))
        self.assertTrue(any(m in self.comments[0] for m in aiflow.MARKERS))  # очередь не примет его за комментарий человека

    def test_findings_are_written_and_posted(self):
        self.answer = {"summary": "есть ошибка", "findings": [
            {"severity": "blocking", "section": "Files", "text": "нет src/x.py"},
            {"severity": "странное", "text": "без раздела"}, {"severity": "nit", "text": "  "}, "мусор"]}
        code, res = self.run_plan()
        self.assertEqual((code, res["status"]), (0, "findings"))
        saved = aiflow.read_json(self.store.plan_review_path("a"))["findings"]
        self.assertEqual([f["severity"] for f in saved], ["blocking", "blocking"])  # неизвестная серьёзность — blocking
        self.assertIn("1. [blocking] (Files) нет src/x.py", self.comments[0])
        self.assertIn("замечаний: 2", self.comments[0])

    def test_reviewer_error_is_a_result_too(self):
        self.answer = RuntimeError("ревьюер не вернул валидный JSON")
        code, res = self.run_plan()
        self.assertEqual((code, res["status"]), (1, "error"))
        self.assertIn("валидный JSON", aiflow.read_json(self.store.plan_review_path("a"))["message"])
        self.assertEqual(self.comments, [])

    def test_closed_pr_is_an_error(self):
        self.r.pr["state"] = "CLOSED"
        code, res = self.run_plan()
        self.assertEqual(res["status"], "error")
        self.assertEqual(self.calls, [])


class PlanReviewerFiles(unittest.TestCase):
    def test_the_plan_reviewer_has_its_own_instructions_and_agent(self):
        text = review.reviewer_prompt(review.Path("/nonexistent"), "plan-reviewer")
        self.assertIn("findings", text)
        self.assertNotIn("permission:", text)  # frontmatter отброшен
        self.assertNotEqual(text, review.reviewer_prompt(review.Path("/nonexistent")))
