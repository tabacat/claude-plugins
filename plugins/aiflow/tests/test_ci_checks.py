"""ci_checks: проверки CI головного коммита по заданиям — из узла GraphQL и из ответа gh pr view --json."""
from __future__ import annotations

import unittest

import helpers  # noqa: F401  (кладёт scripts в sys.path)

import aiflow_core as core
import aiflow_tools as tools

STATUSES = {
    "SUCCESS": "success", "FAILURE": "failure", "TIMED_OUT": "timed_out", "STARTUP_FAILURE": "startup_failure",
    "ACTION_REQUIRED": "action_required", "CANCELLED": "cancelled", "SKIPPED": "skipped", "NEUTRAL": "neutral",
    "STALE": "stale",
}


def run_node(name, conclusion=None, status="COMPLETED", run_id=11, **extra):
    return {"__typename": "CheckRun", "name": name, "conclusion": conclusion, "status": status,
            "startedAt": "2026-12-12T10:00:00Z", "completedAt": "2026-12-12T10:03:00Z",
            "detailsUrl": f"https://github.com/o/r/actions/runs/{run_id}/job/9", "title": None,
            "checkSuite": {"workflowRun": {"databaseId": run_id, "event": "pull_request",
                                           "file": {"path": ".github/workflows/ci.yml"}, "workflow": {"name": "CI"}}},
            **extra}


class LinesFromGraphql(unittest.TestCase):
    def test_pr_from_graphql_maps_the_line_counts(self):
        pr = tools.pr_from_graphql({"state": "MERGED", "additions": 12, "deletions": 3, "mergedAt": "2026-12-12T10:00:00Z"})
        self.assertEqual((pr["additions"], pr["deletions"], pr["mergedAt"]), (12, 3, "2026-12-12T10:00:00Z"))

    def gh(self, stdout, code=0):
        gh = tools.GH.__new__(tools.GH)
        gh.root, gh._slug, gh._repo_url = None, "o/r", None
        gh._prs = {5: {"state": "OPEN"}}
        gh.call = lambda *a, **k: type("P", (), {"stdout": stdout, "stderr": "", "returncode": code})()
        return gh

    def test_lines_batch_keeps_the_tick_cache_and_tells_found_from_missing(self):
        import json
        gh = self.gh(json.dumps({"data": {"repository": {"p7": {"state": "MERGED", "additions": 2, "deletions": 1, "mergedAt": "x"},
                                                          "p8": None}}}))
        out = gh.lines_batch([7, 8])
        self.assertEqual((out[7]["additions"], out[8]), (2, None))
        self.assertEqual(gh._prs, {5: {"state": "OPEN"}})

    def test_failed_calls_return_nothing(self):
        for stdout, code in (("not json", 0), ("{}", 0), ('{"data": null, "errors": []}', 0), ("", 1)):
            self.assertEqual(self.gh(stdout, code).lines_batch([7]), {}, stdout)


class FromGraphql(unittest.TestCase):
    def rollup(self, *nodes):
        node = {"state": "OPEN", "commits": {"nodes": [{"commit": {"statusCheckRollup": {"contexts": {"nodes": list(nodes)}}}}]}}
        return tools.pr_from_graphql(node)["statusCheckRollup"]

    def test_workflow_file_event_and_run_id(self):
        rollup = self.rollup(run_node("unit", "FAILURE", run_id=42, title="1 test failed"))
        out = core.ci_checks(rollup, "abc1234", "https://github.com/o/r/pull/5/checks")
        self.assertEqual((out["sha"], out["url"], out["started_at"]), ("abc1234", "https://github.com/o/r/pull/5/checks",
                                                                       "2026-12-12T10:00:00Z"))
        job = out["jobs"][0]
        self.assertEqual((job["name"], job["status"], job["workflow"], job["event"], job["run_id"], job["note"]),
                         ("unit", "failure", "ci.yml", "pull_request", 42, "1 test failed"))

    def test_every_status_is_lowercase_conclusion(self):
        rollup = self.rollup(*(run_node(c, c) for c in STATUSES))
        self.assertEqual([j["status"] for j in core.ci_checks(rollup)["jobs"]], list(STATUSES.values()))

    def test_running_and_queued_jobs_use_the_status(self):
        rollup = self.rollup(run_node("a", None, "IN_PROGRESS"), run_node("b", None, "QUEUED"))
        self.assertEqual([j["status"] for j in core.ci_checks(rollup)["jobs"]], ["in_progress", "queued"])

    def test_waiting_pending_and_requested_use_the_status(self):
        rollup = self.rollup(*(run_node(s, None, s.upper()) for s in ("waiting", "pending", "requested")))
        self.assertEqual([j["status"] for j in core.ci_checks(rollup)["jobs"]], ["waiting", "pending", "requested"])

    def test_note_equal_to_the_name_is_dropped(self):
        job = core.ci_checks(self.rollup(run_node("lint", "SUCCESS", title="lint")))["jobs"][0]
        self.assertEqual(job["note"], "")

    def test_status_context(self):
        ctx = [{"__typename": "StatusContext", "context": "deploy", "state": s, "targetUrl": "https://ci.example.test/1",
                "createdAt": "2026-12-12T10:05:00Z", "description": "Deploy to preview"}
               for s in ("SUCCESS", "FAILURE", "ERROR", "PENDING", "EXPECTED")]
        jobs = core.ci_checks(self.rollup(*ctx))["jobs"]
        self.assertEqual([j["status"] for j in jobs], ["success", "failure", "failure", "pending", "pending"])
        self.assertEqual((jobs[0]["workflow"], jobs[0]["event"], jobs[0]["run_id"]), ("", "", None))
        self.assertEqual((jobs[0]["name"], jobs[0]["note"], jobs[0]["url"]), ("deploy", "Deploy to preview", "https://ci.example.test/1"))


class FromGhPrView(unittest.TestCase):
    def test_run_id_is_parsed_from_the_details_url(self):
        rollup = [{"name": "unit", "status": "COMPLETED", "conclusion": "FAILURE", "workflowName": "CI",
                   "startedAt": "2026-12-12T10:01:00Z", "completedAt": "2026-12-12T10:02:00Z",
                   "detailsUrl": "https://github.com/o/r/actions/runs/123/job/456"},
                  {"name": "lint", "status": "COMPLETED", "conclusion": "SUCCESS", "workflowName": "CI",
                   "startedAt": "2026-12-12T09:59:00Z", "detailsUrl": "https://github.com/o/r/actions/runs/123/job/457"}]
        out = core.ci_checks(rollup, "sha")
        self.assertEqual([(j["run_id"], j["workflow"], j["event"]) for j in out["jobs"]], [(123, "CI", ""), (123, "CI", "")])
        self.assertEqual(out["started_at"], "2026-12-12T09:59:00Z")  # самое раннее
        self.assertEqual(out["url"], "")

    def test_no_checks(self):
        self.assertEqual(core.ci_checks(None, "sha"), {"sha": "sha", "started_at": None, "url": "", "jobs": []})

    def test_summary_is_unchanged_on_the_same_input(self):
        rollup = [{"name": "a", "conclusion": "SUCCESS"}, {"name": "b", "conclusion": "SKIPPED"},
                  {"name": "c", "conclusion": "CANCELLED"}, {"name": "d", "status": "IN_PROGRESS", "conclusion": None},
                  {"context": "e", "state": "SUCCESS"}]
        self.assertEqual(core.ci_summary(rollup, "s"), {"sha": "s", "total": 4, "passed": 2, "failed": 1, "pending": 1})
        self.assertEqual(len(core.ci_checks(rollup, "s")["jobs"]), 5)  # пропущенное в окне есть


if __name__ == "__main__":
    unittest.main()
