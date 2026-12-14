"""Records what review.py does for ReviewParityTests.

    python review_parity.py <work folder> <plan project root>

The folder of the engine scripts is in AIFLOW_SCRIPTS. No program is started:
- "calls": call_reviewer with a scripted stream_events; for each case the opencode command lines, their stdin and the
  folder they run in (the work folder is "<cwd>"), and the answer or the error;
- "plan": plan_main (aiflow review-plan) on fakes of gh and of the reviewer (it returns no session); for each case the
  exit code, stdout, the file plan-review.json and the PR comments. "at" is "<at>".
The result goes to stdout as one line of JSON. The test runs the same cases in C# and compares.
"""
import contextlib
import io
import json
import os
import re
import sys
import tempfile
from pathlib import Path
from types import SimpleNamespace

sys.path.insert(0, os.environ["AIFLOW_SCRIPTS"])

import review  # noqa: E402

aiflow = review.aiflow  # the module review.py reads repo_root, opencode_exe and Store from


def ev(kind: str, **part) -> dict:
    return {"type": kind, "timestamp": 1, "sessionID": "ses_test1", "part": part}


def text(value: str) -> dict:
    return ev("text", type="text", text=value)


def probe(answer: str = '{"summary": "ок", "comments": [], "threads": []}') -> list[dict]:
    """The events of a real opencode run: two steps, a read and the answer (PROBE of test_review.py)."""
    return [
        ev("step_start", type="step-start"),
        ev("tool_use", type="tool", tool="read",
           state={"status": "completed", "input": {"filePath": "C:\\repo\\src\\Import.cs"}}),
        ev("step_finish", type="step-finish", reason="tool-calls", cost=0.0014,
           tokens={"total": 10683, "input": 8757, "output": 99, "reasoning": 35, "cache": {"write": 0, "read": 1792}}),
        ev("step_start", type="step-start"),
        text(answer),
        ev("step_finish", type="step-finish", reason="stop", cost=0.0006,
           tokens={"total": 900, "input": 700, "output": 60, "reasoning": 0, "cache": {"write": 5, "read": 100}}),
    ]


def ok(events: list[dict]) -> dict:
    return {"code": 0, "events": events, "err": ""}


def fail(err: str) -> dict:
    return {"code": 1, "events": [], "err": err}


PLAN_ANSWER = '{"summary": "план годный", "findings": [{"severity": "nit", "text": "уточнить"}]}'

# name: (keyword arguments of call_reviewer, private flags, the replies of the stream one by one)
CASES = {
    "new": ({"rnd": 1, "model": "m/x"}, [], [ok(probe())]),
    "no_model": ({"rnd": 1, "model": ""}, [], [ok(probe())]),
    "plan": ({"rnd": 1, "model": "m/x", "plan": True}, [], [ok(probe(PLAN_ANSWER))]),
    "resumed": ({"rnd": 2, "model": "m/x", "resume": ("ses_round1", "what changed")}, [], [ok(probe())]),
    "resume_lost": ({"rnd": 2, "model": "m/x", "resume": ("ses_gone", "what changed")}, [],
                    [fail("Error: Session not found"), ok(probe())]),
    "repair": ({"rnd": 1, "model": "m/x"}, [], [ok(probe()[:3]), ok(probe()[3:])]),
    "pure": ({"rnd": 1, "model": "m/x"}, [], [fail("plugin crashed"), ok(probe())]),
    "private": ({"rnd": 1, "model": "m/x"}, ["--port", "4096"], [fail("plugin crashed"), ok(probe())]),
    "private_plan_resumed": ({"rnd": 3, "model": "", "plan": True, "resume": ("ses_p", "again")}, ["--port", "4096"],
                             [ok(probe(PLAN_ANSWER))]),
}


def calls_case(work: Path, kwargs: dict, private: list[str], replies: list[dict]) -> dict:
    calls: list[dict] = []

    def stream(cmd, *, env, cwd, input, timeout, idle, on_event=None, cancel=None):  # noqa: A002 - the real name
        reply = replies[len(calls)]
        calls.append({"argv": [str(x) for x in cmd], "input": input,
                      "cwd": "<cwd>" if review.same_dir(cwd, work) else str(cwd),
                      "config": Path(env["OPENCODE_CONFIG"]).name})
        for e in reply["events"]:
            if on_event:
                on_event(e)
        return reply["code"], reply["events"], "", reply["err"]

    r = SimpleNamespace(opencode="opencode", cwd=work, plain_env=dict(os.environ), gh_env={}, private=private,
                        run=lambda cmd, **kw: SimpleNamespace(returncode=0, stdout="", stderr=""))
    review.CTX.update(root=None, task=None, pr=None, round=None, phase=None)
    kw = dict(kwargs)
    rnd, model = kw.pop("rnd"), kw.pop("model")
    real = review.stream_events
    review.stream_events = stream
    try:
        with tempfile.TemporaryDirectory(prefix="aiflow-parity-") as tmp:
            try:
                result = {"answer": review.call_reviewer(r, 7, rnd, 5, model, "full brief", Path(tmp), **kw)}
            except Exception as e:  # noqa: BLE001 - the error is a result of the case
                result = {"error": str(e)}
    finally:
        review.stream_events = real
    return {"calls": calls, **result}


# name: (the state of the PR, the answer of the reviewer: a dict or the text of an error, the PR number)
PLAN_CASES = {
    "clean": ("OPEN", {"summary": "ок", "findings": []}, 1),
    "findings": ("OPEN", {"summary": "есть ошибка", "findings": [
        {"severity": "blocking", "section": "Files", "text": "нет src/x.py"},
        {"severity": "странное", "text": "без раздела"}, {"severity": "nit", "text": "  "}, "мусор"]}, 1),
    "error": ("OPEN", "ревьюер не вернул валидный JSON", 1),
    "closed": ("CLOSED", {"summary": "ок", "findings": []}, 1),
    "no_task": ("OPEN", {"summary": "", "findings": [{"severity": "question", "section": "Risks", "text": "а если?"}]}, 9),
}

AT = re.compile(r'"at": "[^"]*"')


def plan_case(root: Path, state: str, answer, pr: int) -> dict:
    comments: list[str] = []
    briefs: list[str] = []

    class Runner:
        cwd, opencode, gh_env, plain_env, private = root, "opencode", {}, dict(os.environ), []

        def gh_run(self, *args, check=True, timeout=180):
            a = [str(x) for x in args]
            if a[:2] == ["pr", "view"]:
                return SimpleNamespace(returncode=0, stdout=json.dumps({"state": state, "title": "t"}), stderr="")
            if a[:2] == ["pr", "comment"]:
                comments.append(Path(a[a.index("--body-file") + 1]).read_text(encoding="utf-8"))
                return SimpleNamespace(returncode=0, stdout="", stderr="")
            raise AssertionError(f"unexpected gh call: {a}")

        def gh_json(self, *args):
            return json.loads(self.gh_run(*args).stdout or "null")

    def reviewer(r, n, rnd, max_rounds, model, brief, tmp, **kw):
        briefs.append(brief)
        if isinstance(answer, str):
            raise RuntimeError(answer)
        return answer

    saved = {name: getattr(review, name) for name in ("Runner", "call_reviewer", "work_top")}
    saved_core = {name: getattr(aiflow, name) for name in ("repo_root", "opencode_exe")}
    saved_which = review.shutil.which
    review.Runner = lambda *a, **k: Runner()
    review.call_reviewer = reviewer
    review.work_top = lambda *a, **k: root
    review.shutil.which = lambda name: name
    aiflow.repo_root = lambda *a, **k: root
    aiflow.opencode_exe = lambda *a, **k: "opencode"
    review.CTX.update(root=None, task=None, pr=None, round=None, phase=None, reviewer_session=None)
    path = aiflow.Store(root).plan_review_path("a")
    path.unlink(missing_ok=True)
    try:
        buf = io.StringIO()
        with contextlib.redirect_stdout(buf):
            code = review.plan_main(["--pr", str(pr)])
    finally:
        for name, value in saved.items():
            setattr(review, name, value)
        for name, value in saved_core.items():
            setattr(aiflow, name, value)
        review.shutil.which = saved_which
    file = AT.sub('"at": "<at>"', path.read_text(encoding="utf-8")) if path.is_file() else None
    return {"code": code, "stdout": AT.sub('"at": "<at>"', buf.getvalue()), "file": file, "comments": comments,
            "briefs": briefs}


def main() -> None:
    work, plan_root = Path(sys.argv[1]), Path(sys.argv[2])
    out = {
        "calls": {name: calls_case(work, *case) for name, case in CASES.items()},
        "plan": {name: plan_case(plan_root, *case) for name, case in PLAN_CASES.items()},
    }
    sys.stdout.write(json.dumps(out, ensure_ascii=False) + "\n")


if __name__ == "__main__":
    main()
