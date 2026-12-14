"""Records what a round of review.py (aiflow review --pr 1) does for ReviewRoundParityTests.

    python review_round_parity.py <scenarios.json> <base folder>

The folder of the engine scripts is in AIFLOW_SCRIPTS. No program is started: gh is a fake (FakeRunner of
test_review.py), the reviewer is a fake that returns the answer of the scenario. Each scenario runs in its own project
<base folder>/<name>/repo. For each scenario: the exit code, stdout, the gh calls (a file argument is "<file>", its text
goes to "bodies"), the reviewer calls (the brief and the resumed session) and the files review.json, report.json,
approved.json of the task. The result goes to stdout as one line of JSON; the test runs the same scenarios in C#.
"""
import contextlib
import hashlib
import io
import json
import os
import sys
from pathlib import Path
from types import SimpleNamespace

sys.path.insert(0, os.environ["AIFLOW_SCRIPTS"])

import review  # noqa: E402

aiflow = review.aiflow  # the module review.py reads repo_root, opencode_exe and Store from

DIFF = "diff --git a/src/a.py b/src/a.py\n--- a/src/a.py\n+++ b/src/a.py\n@@ -1,2 +1,3 @@\n keep\n-old\n+new\n+more\n"


def out(stdout: str = "", rc: int = 0, stderr: str = "") -> SimpleNamespace:
    return SimpleNamespace(stdout=stdout, stderr=stderr, returncode=rc)


def text_of(path: str) -> str:
    return Path(path).read_text(encoding="utf-8").replace("\r\n", "\n")


class FakeRunner:
    """FakeRunner of test_review.py with the scenario's answers; it records every call."""

    def __init__(self, root: Path, sc: dict):
        self.cwd = root
        self.repo = "o/r"
        self.plain_env: dict = {}
        self.gh_env: dict = {}
        self.opencode = "opencode"
        self.private: list = []
        self.pr = {"state": "OPEN", "title": "t", "body": "", "comments": [], "headRefOid": "sha1",
                   "author": {"login": "me"}, **sc.get("pr", {})}
        self.reviews = sc.get("reviews", [])
        self.diff = DIFF
        self.files = sc.get("files") or ["src/a.py"]
        self.checks = [list(c) for c in sc.get("checks") or [[{"name": "build", "bucket": "pass"}]]]
        self.behind = sc.get("behind", 0)
        self.file_comments = 0
        self.calls: list[list[str]] = []
        self.bodies: list[str] = []

    def log(self, a: list[str]) -> None:
        shown = []
        for x in a:
            if os.path.isabs(x) and os.path.isfile(x):
                self.bodies.append(text_of(x))
                shown.append("<file>")
            else:
                shown.append(x)
        self.calls.append(shown)

    def run(self, cmd, **kw):
        self.calls.append([str(x) for x in cmd])
        return out()

    def gh_run(self, *args, check=True, timeout=180):
        a = [str(x) for x in args]
        self.log(a)
        if a[:2] == ["api", "user"]:
            return out("me\n")
        if a[:2] == ["pr", "view"]:
            fields = a[a.index("--json") + 1]
            if fields == "mergeable":
                return out(json.dumps({"mergeable": "MERGEABLE"}))
            return out(json.dumps(self.pr))
        if a[:2] == ["pr", "diff"]:
            return out("\n".join(self.files) + "\n" if "--name-only" in a else self.diff)
        if a[:2] == ["pr", "checks"]:
            if "--watch" in a:
                return out()
            cur = self.checks[0] if len(self.checks) == 1 else self.checks.pop(0)
            return out(json.dumps(cur)) if cur else out("", 1, "no checks reported on the 'ai/a' branch")
        if a[:2] in (["pr", "merge"], ["pr", "edit"]) or a[0] == "label":
            return out()
        path = next((x for x in a if x.startswith("repos/")), "")
        if "/compare/" in path:
            return out(f"{self.behind}\n")
        if path.endswith("/pulls/1/comments") and "--method" in a:
            self.file_comments += 1
            return out(json.dumps({"id": 900 + self.file_comments}))
        if path.endswith("/reviews") and "--method" not in a:
            return out("\n".join(json.dumps(x) for x in self.reviews))
        if path.endswith("/reviews"):
            return out(json.dumps({"id": 1}))
        if a[0] == "api" and a[1] == "graphql":
            return out("{}")
        if a[0] == "api":
            return out("")
        raise AssertionError(f"unexpected gh call: {a}")

    def gh_json(self, *args):
        return json.loads(self.gh_run(*args).stdout or "null")


def read(path: Path):
    return text_of(str(path)) if path.is_file() else None


def run_case(base: Path, sc: dict) -> dict:
    root = base / sc["name"] / "repo"
    (root / ".aiflow").mkdir(parents=True)
    aiflow.write_json(root / ".aiflow" / "config.json", sc["config"])
    store = aiflow.Store(root)
    store.save_task(sc["task"])
    if sc.get("pauses"):
        q = store.queue()
        for reason in sc["pauses"]:
            q["pauses"][reason] = {"at": "2026-01-01T00:00:00+00:00", "until": None}
        store.save_queue(q)
    if sc.get("reviewer_json"):
        aiflow.write_json(root / ".aiflow" / "a" / "reviewer.json", sc["reviewer_json"])
    if sc.get("workflow"):
        (root / ".github" / "workflows").mkdir(parents=True)
        (root / ".github" / "workflows" / "ci.yml").write_text("name: CI\n", encoding="utf-8")
    r = FakeRunner(root, sc)
    briefs: list[dict] = []

    def reviewer(r_, pr, rnd, max_rounds, model, brief, tmp, idle, timeout, cancel=None, resume=None, **kw):
        briefs.append({"brief": brief, "resume": list(resume) if resume else None, "model": model})
        return sc["answer"]

    patches = {
        (review, "Runner"): lambda *a, **k: r,
        (review, "call_reviewer"): reviewer,
        (review, "patch_id"): lambda r_, diff: "pid-" + hashlib.sha1(diff.encode("utf-8")).hexdigest(),
        (review, "commit_exists"): lambda r_, sha: sha == sc.get("commit"),
        (review, "work_top"): lambda *a, **k: root,
        (review.time, "sleep"): lambda s: None,
        (review.shutil, "which"): lambda name: name,
        (aiflow, "repo_root"): lambda *a, **k: root,
        (aiflow, "opencode_exe"): lambda *a, **k: "opencode",
    }
    saved = {key: getattr(*key) for key in patches}
    for (obj, name), value in patches.items():
        setattr(obj, name, value)
    review.CTX.update(root=None, task=None, pr=None, round=None, phase=None, reviewer_session=None)
    buf = io.StringIO()
    try:
        with contextlib.redirect_stdout(buf):
            try:
                code = review.main(["--pr", "1"])
            except SystemExit as e:
                code = e.code
    finally:
        for (obj, name), value in saved.items():
            setattr(obj, name, value)
    state = root / ".aiflow" / "a"
    return {"code": code, "stdout": buf.getvalue(), "calls": r.calls, "bodies": r.bodies, "reviewer": briefs,
            "review": read(state / "review.json"), "report": read(state / "report.json"),
            "approved": read(state / "approved.json"), "phase": (state / "phase.json").exists()}


def main() -> None:
    scenarios = json.loads(Path(sys.argv[1]).read_text(encoding="utf-8"))
    base = Path(sys.argv[2])
    sys.stdout.write(json.dumps({sc["name"]: run_case(base, sc) for sc in scenarios}, ensure_ascii=False) + "\n")


if __name__ == "__main__":
    main()
