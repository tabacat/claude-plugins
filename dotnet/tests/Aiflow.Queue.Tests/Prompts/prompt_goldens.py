"""Writes the golden texts of the session prompts for PromptGoldenTests.

    python prompt_goldens.py <out folder> <temporary folder>

The folder of the engine scripts is in AIFLOW_SCRIPTS. The scenario and the cases are in prompt_cases.json next to
this file; PromptGoldenTests reads the same file and builds the same projects in C#. For each language (ru, en) and
case the text goes to <out>/<lang>/<case>.txt (UTF-8, LF), with the folders replaced: the plugin root by <PLUGIN>, the
project by <ROOT>, the neighbour project by <OTHER>, the aiflow home by <HOME>, the rest of the temporary folder by
<TMP>, and "\\" by "/" in the rest of such a path.

To refresh the goldens after a change of aiflow_prompts.py (from dotnet/):
    AIFLOW_SCRIPTS=../plugins/aiflow/scripts python tests/Aiflow.Queue.Tests/Prompts/prompt_goldens.py \
        tests/Aiflow.Queue.Tests/Prompts/golden <an empty temporary folder>
"""
import json
import os
import re
import sys
from pathlib import Path

sys.path.insert(0, os.environ["AIFLOW_SCRIPTS"])

import aiflow_core  # noqa: E402
import aiflow_prompts as P  # noqa: E402
from aiflow_core import AiflowError, active_amendments  # noqa: E402
from aiflow_store import Store  # noqa: E402

LANGS = ("ru", "en")
# a replaced folder and the rest of its path, whose "\" become "/"
PATH_TAIL = re.compile(r"<(?:PLUGIN|ROOT|OTHER|HOME|TMP)>[^\s;,()]*")


def field(value):
    """A task field of the scenario: {"repeat", "times", "tail"} is a long text."""
    if isinstance(value, dict) and "repeat" in value:
        return value["repeat"] * value["times"] + value.get("tail", "")
    return value


def write_json(path: Path, data) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(data, ensure_ascii=False, indent=2), encoding="utf-8", newline="\n")


def build(tmp: Path, scenario: dict) -> None:
    for name, project in scenario["projects"].items():
        root = tmp / name
        runs = root / ".aiflow"
        write_json(runs / "config.json", project["config"])
        store = Store(root)
        for t in project["tasks"]:
            store.save_task({k: field(v) for k, v in t.items()})
        for tid, report in project["reports"].items():
            write_json(runs / tid / "report.json", report)
        for rel, text in project["files"].items():
            path = runs / rel
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_text(text, encoding="utf-8", newline="\n")
    (tmp / "bare").mkdir(parents=True, exist_ok=True)
    write_json(tmp / "home" / "projects.json", {"projects": [{"root": str(tmp / r)} for r in scenario["registered"]]})
    (tmp / "home-empty").mkdir(parents=True, exist_ok=True)


def run_case(tmp: Path, case: dict) -> str:
    store = Store(tmp / case.get("project", "repo"))
    cfg = {**store.config(), **case.get("cfg", {})}
    t = store.task(case["task"]) if "task" in case else None
    if t is not None:
        t.update(case.get("set", {}))
    call = case["call"]
    try:
        if call == "search_rule":
            return P.search_rule(cfg)
        if call == "test_rule":
            return P.test_rule(cfg)
        if call == "with_search_rule":
            return P.with_search_rule(case["prompt"], cfg)
        if call == "task_text":
            return P.task_text(store, t)
        if call == "protected_note":
            return P.protected_note(t, cfg)
        if call == "planner_prompt":
            return P.planner_prompt(store, t, cfg)
        if call == "goal_prompt":
            return P.goal_prompt(store, t, cfg)
        if call == "goal_round_prompt":
            return P.goal_round_prompt(store, t, cfg, [store.task(c) for c in case["children"]])
        if call == "goal_note":
            return P.goal_note(store, t, cfg, case["role"])
        if call == "amend_prompt":
            items = active_amendments(store.task(case.get("items_from", case["task"])))
            return P.amend_prompt(t, case["role"], case["state"], items, case["live"])
        if call == "launch_amendments":
            return P.launch_amendments(t)
        if call == "plan_check_prompt":
            return P.plan_check_prompt(t, case["result"], case["again"])
        if call == "revise_prompt":
            return P.revise_prompt(t, case["comments"])
        if call == "worker_prompt":
            return P.worker_prompt(store, t, cfg, case.get("retry", False))
        if call == "base_fix_text":
            recent = [store.task(r) for r in case["recent"]]
            return P.base_fix_text(case["base"], case["run"], case["log"], recent, case["reruns"])
        if call == "direct_prompt":
            return P.direct_prompt(store, t, cfg)
        if call == "serve_note":
            return P.serve_note(t, cfg)
        if call == "interactive_note":
            return P.interactive_note(t, cfg)
        if call == "session_prompt":
            return P.session_prompt(store, t, cfg)
        if call == "discuss_prompt":
            return P.discuss_prompt(store, t, cfg)
        if call == "ask_prompt":
            return P.ask_prompt(store, t, cfg)
        if call == "review_prompt":
            return P.review_prompt(t, cfg)
        if call == "review_result_prompt":
            return P.review_result_prompt(store, t, cfg, case["status"])
        if call == "ci_fix_prompt":
            return P.ci_fix_prompt(t, case["failed"])
        if call == "resume_prompt":
            return P.resume_prompt(t, case["state"], case["why"], case["base"])
        if call == "waiting_deps":
            by_id = {x["id"]: x for x in store.tasks()}
            return "\n".join(P.waiting_deps(store, t, by_id))
        if call == "deps_note":
            return P.deps_note(store, t)
        if call == "neighbours_note":
            return P.neighbours_note(store, t["id"])
        if call == "split_note":
            return P.split_note(store, t)
        if call == "neighbours":
            return "\n".join(f"{name}={root}" for name, root in sorted(P.neighbours(store.root).items()))
        if call == "task_ref":
            other, tid = P.task_ref(store, case["ref"])
            return f"{other.root}|{tid}"
        if call == "set_after":
            done = P.set_after(store, case["task"], case["dep"], case.get("remove", False))
            return json.dumps(done.get("depends_on"), ensure_ascii=False)
        if call == "dep_from":
            return "\n".join(f"{h} {th} {d} -> {P.dep_from(Store(tmp / h), Store(tmp / th), d)}"
                             for h, th, d in case["deps"])
        if call == "split_dep":
            return "\n".join(f"{d} -> {'|'.join(str(x) for x in P.split_dep(d))}" for d in case["deps"])
    except AiflowError as e:
        return f"AiflowError: {e}"
    raise ValueError(f"unknown call {call}")


def normalize(text: str, tmp: Path) -> str:
    for path, mark in ((aiflow_core.PLUGIN_ROOT, "<PLUGIN>"), (tmp / "repo", "<ROOT>"), (tmp / "other", "<OTHER>"),
                       (tmp / "home", "<HOME>"), (tmp, "<TMP>")):
        text = text.replace(str(path), mark)
    return PATH_TAIL.sub(lambda m: m.group(0).replace("\\", "/"), text)


def main() -> None:
    out, tmp = Path(sys.argv[1]), Path(sys.argv[2])
    scenario = json.loads((Path(__file__).parent / "prompt_cases.json").read_text(encoding="utf-8"))
    build(tmp, scenario)
    home = str(tmp / "home")
    for lang in LANGS:
        os.environ["AIFLOW_LANG"] = lang
        for case in scenario["cases"]:
            os.environ["AIFLOW_HOME"] = str(tmp / "home-empty") if case.get("no_neighbours") else home
            text = normalize(run_case(tmp, case), tmp)
            path = out / lang / f"{case['name']}.txt"
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_text(text, encoding="utf-8", newline="\n")


if __name__ == "__main__":
    main()
