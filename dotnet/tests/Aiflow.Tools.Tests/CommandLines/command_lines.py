"""Records the program calls of the Python tools for CommandLineTests.

    python command_lines.py <root> <missing folder>

The folder of the engine scripts is in AIFLOW_SCRIPTS. No program is started: `run` of aiflow_tools and
`subprocess.run` of aiflow_core are replaced by a recorder that answers as `answer` below. The result goes to stdout
as one line of JSON: {case: [{argv, cwd, timeout, env}]}. The test runs the same cases in C# and compares.
"""
import json
import os
import subprocess
import sys
from pathlib import Path
from types import SimpleNamespace

sys.path.insert(0, os.environ["AIFLOW_SCRIPTS"])

import aiflow_core  # noqa: E402
import aiflow_tools  # noqa: E402

# the environment variables a call sets or changes for its program; the rest is the environment of the process.
# A token is compared by its presence only, so that a failing test does not print it.
ENV_KEYS = ("GH_TOKEN", "PATH", "GIT_TERMINAL_PROMPT")


def env_of(env: dict) -> dict:
    upper = {k.upper(): v for k, v in env.items()}
    return {k: ("set" if k == "GH_TOKEN" else upper[k]) for k in ENV_KEYS if k in upper}
SHA = "a" * 40

calls: list[dict] = []


def answer(cmd: list[str]) -> str:
    """The same answers as CommandLineTests.Answer."""
    if "nameWithOwner" in cmd:
        return "acme/webshop\n"
    if cmd[1:3] == ["auth", "token"]:
        return "tok\n"
    if "--version" in cmd:
        return "opencode v2.2.0\n"
    if "ls-remote" in cmd:
        return f"{SHA}\tHEAD\n"
    if "agents" in cmd:
        return "[]"
    return ""


def record(cmd, cwd, timeout, env):
    calls.append({
        "argv": [str(x) for x in cmd],
        "cwd": None if cwd is None else str(cwd),
        "timeout": timeout,
        "env": None if env is None else env_of(env),
    })
    return SimpleNamespace(returncode=0, stdout=answer([str(x) for x in cmd]), stderr="")


def fake_run(cmd, *, cwd=None, timeout=120, env=None, input=None):  # noqa: A002 - the name of the real argument
    return record(cmd, cwd, timeout, env)


def fake_subprocess_run(cmd, **kw):
    return record(cmd, kw.get("cwd"), kw.get("timeout"), kw.get("env"))


aiflow_tools.run = fake_run
aiflow_tools.need = lambda name: name
aiflow_core.shutil.which = lambda name, *a, **kw: None
subprocess.run = fake_subprocess_run


class OsAs:
    """The `os` module of aiflow_tools with another `os.name`: attach_running asks it for the form of the process list."""

    def __init__(self, name: str):
        self.name = name

    def __getattr__(self, item):
        return getattr(os, item)


def attach_as(name: str) -> bool:
    aiflow_tools.os = OsAs(name)
    try:
        return aiflow_tools.attach_running("abc12345")
    finally:
        aiflow_tools.os = os


def main(root: Path, missing: str) -> None:
    claude = aiflow_tools.Claude(root)
    gh = aiflow_tools.GH(root)
    cases = {
        "claude agents": lambda: claude.agents(),
        "claude launch, all options": lambda: claude.launch(
            "aiflow:worker", "worker: a", "go", model="opus", effort="high", mode="acceptEdits", worktree="a",
            window=200000, system="be brief"),
        "claude launch, no options": lambda: claude.launch("aiflow:session", "session: a", None),
        "claude resume, all options": lambda: claude.resume(
            "uuid-1", "continue", mode="auto", cwd=missing, model="opus", effort="low", window=100000, name="worker: a"),
        "claude resume, in a folder": lambda: claude.resume("uuid-2", "go on", cwd=str(root)),
        "claude logs": lambda: claude.logs("s1"),
        "claude stop": lambda: claude.stop("s1"),
        "claude rm": lambda: claude.rm("s1"),
        "gh pr": lambda: gh.pr(5, "state,body"),
        "gh prefetch": lambda: gh.prefetch([2, 1, 0]),
        "gh lines batch": lambda: gh.lines_batch([3]),
        "gh behind": lambda: gh.behind("master", "ai/x"),
        "gh pr files": lambda: gh.pr_files(5),
        "gh add label": lambda: gh.add_label(1, "plan-approved"),
        "gh create label": lambda: gh.create_label("ai-review"),
        "gh remove label": lambda: gh.remove_label(1, "ai-review"),
        "gh repo url": lambda: gh.repo_url(),
        "gh push runs": lambda: gh.push_runs("master"),
        "gh runners": lambda: gh.runners(),
        "gh infra failure": lambda: gh.infra_failure(7),
        "gh infra jobs": lambda: gh.infra_jobs(7),
        "gh rerun failed": lambda: gh.rerun_failed(7),
        "gh failed log": lambda: gh.failed_log(7),
        "gh repo": lambda: aiflow_tools.gh_repo(root),
        "gh token": lambda: aiflow_core.gh_token("octo"),
        "opencode major": lambda: aiflow_core.opencode_major("opencode"),
        "latest commit": lambda: aiflow_tools.latest_commit("acme/webshop"),
        "update plugin": lambda: aiflow_tools.update_plugin("acme-market"),
        "attach running, windows": lambda: attach_as("nt"),
        "attach running, posix": lambda: attach_as("posix"),
    }
    out = {}
    for name, case in cases.items():
        calls.clear()
        case()
        out[name] = list(calls)
    print(json.dumps(out))
    sys.stdout.flush()


if __name__ == "__main__":
    main(Path(sys.argv[1]), sys.argv[2])
