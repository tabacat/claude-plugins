"""Writes the golden texts of the Dispatcher for DispatcherGoldenTests.

    python dispatcher_goldens.py <out folder> <temporary folder>

The folder of the engine scripts is in AIFLOW_SCRIPTS; the Python tests folder (FakeClaude, FakeGH) is next to it.
The cases are in dispatch_cases.json next to this file; DispatcherGoldenTests runs the same steps in C#. Each case
runs in its own folder <tmp>/<case> (project <case>/repo, aiflow home <case>/home, Claude folder <case>/claude). For
each language (ru, en) and case the record of the passes goes to <out>/<lang>/<case>.txt (UTF-8, LF): the events of
each pass, the sessions it launched and the prompts it woke them with, then the state of each task. The folders are
replaced: the plugin root by <PLUGIN>, the project by <ROOT>, the Claude folder by <CLAUDE>, the aiflow home by <HOME>,
the rest of the case folder by <TMP>, and "\\" by "/" in the rest of such a path; the times of the comments and the
amendments by <TIME>.

To refresh the goldens after a change of aiflow_dispatcher.py (from dotnet/):
    AIFLOW_SCRIPTS=../plugins/aiflow/scripts python tests/Aiflow.Queue.Tests/Dispatch/dispatcher_goldens.py \
        tests/Aiflow.Queue.Tests/Dispatch/golden <an empty temporary folder>
"""
import datetime as dt
import json
import os
import re
import sys
import time
from pathlib import Path

SCRIPTS = Path(os.environ["AIFLOW_SCRIPTS"]).resolve()
sys.path.insert(0, str(SCRIPTS))
sys.path.insert(0, str(SCRIPTS.parent / "tests"))

from helpers import PLAN, FakeClaude, FakeGH, aiflow  # noqa: E402

import aiflow_core  # noqa: E402

LANGS = ("ru", "en")
NORMALIZED = ("depends_on", "kind", "complexity")
PATH_TAIL = re.compile(r"<(?:PLUGIN|ROOT|CLAUDE|HOME|TMP)>[^\s;,()`'\"]*")
TIME = re.compile(r"\d{4}-\d\d-\d\d[T ]\d\d:\d\d(?::\d\d(?:\.\d+)?)?(?:Z|[+-]\d\d:\d\d)?")  # comment and amendment times


def ago(minutes: float) -> str:
    return aiflow.iso(aiflow.now() - dt.timedelta(minutes=minutes))


def back(path: Path, minutes: float) -> None:
    at = time.time() - minutes * 60
    os.utime(path, (at, at))


def write(path: Path, text: str) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(text, encoding="utf-8", newline="\n")


def row(kind: str, content) -> dict:
    return {"type": kind, "message": {"content": content}}


class Case:
    """One case: a project, the fakes and the record of the passes."""

    def __init__(self, base: Path, config: dict):
        self.base = base
        self.root = base / "repo"
        os.environ["AIFLOW_HOME"] = str(base / "home")
        os.environ["CLAUDE_CONFIG_DIR"] = str(base / "claude")
        (base / "home").mkdir(parents=True, exist_ok=True)
        (base / "claude").mkdir(parents=True, exist_ok=True)
        aiflow.write_json(self.root / ".aiflow" / "config.json", config)
        aiflow._BASE_SEEN[(str(self.root), "master")] = (time.time(), True)  # no git ls-remote
        self.store = aiflow.Store(self.root)
        self.claude = FakeClaude()
        self.gh = FakeGH()
        self.out: list[str] = []
        self.passes = 0
        self.spawn_pid = os.getpid()  # the pid of the plan check; None: it did not start

    def sid(self, tid: str, role: str) -> str:
        return self.store.task(tid)["sessions"][role][-1]["id"]

    def transcript(self, tid: str, role: str) -> Path:
        uuid = self.claude.sessions[self.sid(tid, role)]["sessionId"]
        return self.base / "claude" / "projects" / "p" / f"{uuid}.jsonl"

    def tick(self) -> None:
        self.passes += 1
        launched, resumed = len(self.claude.launched), len(self.claude.resumed)
        pid = os.getpid()
        events = aiflow.Dispatcher(self.store, self.claude, self.gh, spawn_review=lambda s, t, c: pid,
                                   spawn_plan_check=lambda s, t, c: self.spawn_pid, spawn_setup=lambda s, t, c: pid,
                                   spawn_drop=lambda s, t, p: pid, open_tab=lambda r, t, s: None,
                                   spawn_after_merge=lambda s, t: pid).tick()
        self.out.append(f"== pass {self.passes}")
        for e in events:
            self.out.append(f"event {e['kind']}: {e['text']}")
        for x in self.claude.launched[launched:]:
            self.out.append(f"launch {x['sid']} {x['name']} ({x['agent']}, {x.get('model')}, {x.get('effort')})")
        for x in self.claude.resumed[resumed:]:
            self.out.append(f"resume {x['sid']} ({x['model']}, {x['effort']}):\n{x['prompt']}")

    def step(self, s: dict) -> None:
        do = s["do"]
        if do == "tick":
            self.tick()
        elif do == "add":
            fields = s.get("fields", {})
            t = aiflow.normalize_task({"id": s["id"], "text": f"сделать {s['id']}",
                                       **{k: v for k, v in fields.items() if k in NORMALIZED}})
            t.update({k: v for k, v in fields.items() if k not in NORMALIZED})
            self.store.save_task(t)
        elif do == "report":
            aiflow.write_report(self.root, s["id"], s["role"], s["status"], s.get("pr"), s.get("summary", ""),
                                s.get("details", ""), s.get("complexity"))
        elif do == "pr":
            self.gh.add_pr(s["n"], s["id"], body=s.get("body", PLAN), draft=s.get("draft", False),
                           state=s.get("state", "OPEN"), branch=s.get("branch"))
        elif do == "finish":
            self.claude.finish_turn(self.sid(s["id"], s["role"]), s.get("state", "done"), s.get("minutes", 0))
        elif do == "age":
            t = self.store.task(s["id"])
            t["state_at"] = ago(s["minutes"])
            for lst in (t.get("sessions") or {}).values():
                for e in lst:
                    if e.get("resumed_at"):
                        e["resumed_at"] = ago(s["minutes"])
                    if s.get("started"):  # the session entry itself is old too (for `lost`)
                        e["started_at"] = ago(s["minutes"])
            self.store.save_task(t)
            if s.get("role"):
                self.claude.sessions[self.sid(s["id"], s["role"])]["updatedAt"] = ago(s["minutes"])
        elif do == "session":
            sid = self.sid(s["id"], s["role"])
            if s.get("drop"):
                del self.claude.sessions[sid]
            else:
                self.claude.sessions[sid].update(s.get("set", {}))
        elif do == "gh":
            self.gh.down = s["down"]
        elif do == "claude":
            self.claude.fail_launch = s.get("fail_launch", False)
            self.claude.fail_resume = s.get("fail_resume", False)
        elif do == "says":
            write(self.transcript(s["id"], s["role"]),
                  json.dumps(row("assistant", [{"type": "text", "text": s["text"]}])) + "\n")
        elif do == "command":
            self.store.command(s["cmd"])
        elif do == "pause":
            q = self.store.queue()
            q.setdefault("pauses", {})[s["reason"]] = {"at": ago(5), "until": ago(s["until"]) if "until" in s else None,
                                                     "note": ""}
            self.store.save_queue(q)
            if s["reason"] == "base_missing":  # check_base finds no base branch either (no git ls-remote)
                aiflow._BASE_SEEN[(str(self.root), "master")] = (time.time(), False)
        elif do == "limit":
            at = aiflow.now() - dt.timedelta(minutes=s.get("minutes", 1))
            error = ({"error": "server_error", "text": "API Error: No response from API."} if s.get("api") else
                     {"error": "rate_limit", "apiErrorStatus": 429, "text": "You've hit your usage limit"})
            text = error.pop("text")
            rows = [{"type": "user", "timestamp": aiflow.iso(at - dt.timedelta(minutes=5)),
                     "message": {"role": "user", "content": "go"}},
                    {"type": "assistant", "timestamp": aiflow.iso(at), "isApiErrorMessage": True, **error,
                     "message": {"model": "<synthetic>", "role": "assistant", "content": [{"type": "text", "text": text}]}}]
            write(self.transcript(s["id"], s["role"]), "".join(json.dumps(r) + "\n" for r in rows))
            self.claude.finish_turn(self.sid(s["id"], s["role"]), s.get("state", "done"), s.get("minutes", 1))
        elif do == "deps":
            t = self.store.task(s["id"])
            if "depends_on" in s:
                t["depends_on"] = s["depends_on"]
            if "state" in s:  # the other task ended: it is cleaned up and no longer moves
                t["state"] = s["state"]
                t["cleaned"] = True
            self.store.save_task(t)
        elif do == "hung":
            output = self.base / "tasks" / "bg1.output"
            write(output, "")
            rows = [row("assistant", [{"type": "tool_use", "id": "toolu_1", "name": "Bash",
                                       "input": {"command": "bash tools/check.sh"}}]),
                    row("user", [{"type": "tool_result", "tool_use_id": "toolu_1", "content":
                                  "Command did not complete within its 120s timeout and was moved to the background "
                                  f"(ID: bg1). Output is being written to: {output}. You will be notified when it "
                                  "completes."}]),
                    row("assistant", [{"type": "text", "text": "The check runs in the background."}])]
            path = self.transcript(s["id"], s["role"])
            write(path, "".join(json.dumps(r) + "\n" for r in rows))
            back(path, s["minutes"])
            back(output, s["output_age"])
        elif do == "label":
            self.gh.add_label(s["n"], s["label"])
        elif do == "comment":
            # a minute ahead: after every "seen" mark of the passes before
            self.gh.prs[s["n"]]["comments"].append({"body": s["body"], "createdAt": ago(-1),
                                                     "author": {"login": s.get("author", "someone")}})
        elif do == "plan_review":
            aiflow.write_json(self.store.plan_review_path(s["id"]), {"at": aiflow.iso(), "pr": s["pr"], **s["result"]})
        elif do == "review":  # the result of `aiflow review`, a few seconds after the start of the review
            aiflow.write_json(self.root / ".aiflow" / s["id"] / "review.json",
                              {"at": ago(-0.05), "pr": s["pr"], **s["result"]})
        elif do == "spawn_pid":
            self.spawn_pid = s["pid"]
        elif do == "patch":
            t = self.store.task(s["id"])
            t.update(s["set"])
            self.store.save_task(t)
        elif do == "amend":
            t = self.store.task(s["id"])
            am = t.setdefault("amendments", [])
            am.append({"n": len(am) + 1, "at": aiflow.iso(), "text": s["text"], "source": "cli", "author": None,
                       "delivered_at": None})
            self.store.save_task(t)
        elif do == "deliver":
            t = self.store.task(s["id"])
            for a in t.get("amendments") or []:
                if not a.get("delivered_at"):
                    a.update(delivered_at=aiflow.iso(), via="hook")
            self.store.save_task(t)
        elif do == "sleep":
            time.sleep(s["seconds"])  # report times are to the second
        else:
            raise ValueError(f"unknown step {do}")

    def finish(self) -> str:
        for t in sorted(self.store.tasks(), key=lambda x: x["id"]):
            self.out.append(f"task {t['id']}: {t['state']}, pr {t.get('pr')}")
            for key in ("human_reason", "human_action", "human_code"):
                if t.get(key):
                    self.out.append(f"  {key}: {t[key]}")
        return "\n".join(self.out) + "\n"


def normalize(text: str, base: Path) -> str:
    for path, mark in ((aiflow_core.PLUGIN_ROOT, "<PLUGIN>"), (base / "repo", "<ROOT>"), (base / "claude", "<CLAUDE>"),
                       (base / "home", "<HOME>"), (base, "<TMP>")):
        text = text.replace(str(path), mark)
    return TIME.sub("<TIME>", PATH_TAIL.sub(lambda m: m.group(0).replace("\\", "/"), text))


def main() -> None:
    out, tmp = Path(sys.argv[1]), Path(sys.argv[2])
    scenario = json.loads((Path(__file__).parent / "dispatch_cases.json").read_text(encoding="utf-8"))
    for lang in LANGS:
        os.environ["AIFLOW_LANG"] = lang
        for case in scenario["cases"]:
            base = tmp / lang / case["name"]
            run = Case(base, {**scenario["config"], **case.get("config", {})})
            for s in case["steps"]:
                run.step(s)
            write(out / lang / f"{case['name']}.txt", normalize(run.finish(), base))


if __name__ == "__main__":
    main()
