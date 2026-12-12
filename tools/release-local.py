"""Install the current aiflow from origin/master on this machine.

Claude Code installs a plugin only when its version changes. If plugins/aiflow changed on origin/master
since the last version bump, this script bumps the patch version in a temporary worktree, commits and
pushes it to master, then updates the marketplace and the plugin. The running aiflow service switches
to the new installed version by itself.

The user's own checkout is not touched. Meant for the aiflow setting `after_merge`; it also works by hand.

    python tools/release-local.py [--marketplace aiflow-local] [--remote origin] [--branch master]
"""
from __future__ import annotations

import argparse
import json
import re
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

PLUGIN_DIR = "plugins/aiflow"
MANIFEST = f"{PLUGIN_DIR}/.claude-plugin/plugin.json"
PUSH_TRIES = 3


def git(repo: Path, *args: str, check: bool = True) -> str:
    p = subprocess.run(["git", "-C", str(repo), *args], capture_output=True, text=True, encoding="utf-8")
    if check and p.returncode != 0:
        raise RuntimeError(f"git {' '.join(args)}: {p.stderr.strip() or p.stdout.strip()}")
    return p.stdout.strip()


def needs_bump(wt: Path) -> bool:
    """Did plugins/aiflow change after the commit that last changed the manifest?"""
    last = git(wt, "log", "-1", "--format=%H", "--", MANIFEST)
    if not last:
        return True
    return bool(git(wt, "diff", "--name-only", last, "HEAD", "--", PLUGIN_DIR))


def bump(wt: Path) -> str:
    path = wt / MANIFEST
    text = path.read_text(encoding="utf-8")
    old = json.loads(text)["version"]
    parts = old.split(".")
    parts[-1] = str(int(parts[-1]) + 1)
    new = ".".join(parts)
    text, n = re.subn(r'("version"\s*:\s*")' + re.escape(old) + '"', lambda m: m.group(1) + new + '"', text, count=1)
    if n != 1:
        raise RuntimeError(f"no version {old} in {MANIFEST}")
    path.write_text(text, encoding="utf-8", newline="\n")
    return new


def release(repo: Path, remote: str, branch: str) -> str | None:
    """Bump and push the version if needed. → the new version, or None if there was nothing to release."""
    for attempt in range(PUSH_TRIES):
        git(repo, "fetch", "-q", remote, branch)
        tmp = Path(tempfile.mkdtemp(prefix="aiflow-release-"))
        wt = tmp / "wt"
        git(repo, "worktree", "add", "-q", "--detach", str(wt), f"{remote}/{branch}")
        try:
            if not needs_bump(wt):
                return None
            version = bump(wt)
            git(wt, "commit", "-q", "-m", f"aiflow {version}", "--", MANIFEST)
            pushed = subprocess.run(["git", "-C", str(wt), "push", "-q", remote, f"HEAD:{branch}"],
                                    capture_output=True, text=True, encoding="utf-8")
            if pushed.returncode == 0:
                return version
            print(f"push rejected (try {attempt + 1}): {pushed.stderr.strip()}", flush=True)
        finally:
            git(repo, "worktree", "remove", "--force", str(wt), check=False)
            shutil.rmtree(tmp, ignore_errors=True)
    raise RuntimeError(f"could not push the version bump to {remote}/{branch}")


def claude(*args: str) -> None:
    exe = shutil.which("claude")
    if not exe:
        raise RuntimeError("claude is not on PATH")
    p = subprocess.run([exe, *args], capture_output=True, text=True, encoding="utf-8")
    print((p.stdout + p.stderr).strip(), flush=True)
    if p.returncode != 0:
        raise RuntimeError(f"claude {' '.join(args)}: exit code {p.returncode}")


def main() -> int:
    for stream in (sys.stdout, sys.stderr):
        stream.reconfigure(errors="replace")  # type: ignore[union-attr]  # a cp1251 console cannot print some of claude's output
    ap =argparse.ArgumentParser(description="Install the current aiflow from origin/master on this machine.")
    ap.add_argument("--marketplace", default="aiflow-local")
    ap.add_argument("--remote", default="origin")
    ap.add_argument("--branch", default="master")
    args = ap.parse_args()
    repo = Path(__file__).resolve().parent.parent
    try:
        version = release(repo, args.remote, args.branch)
        print(f"version {version} pushed" if version else "no changes in plugins/aiflow since the last version", flush=True)
        claude("plugin", "marketplace", "update", args.marketplace)
        claude("plugin", "update", f"aiflow@{args.marketplace}")
    except RuntimeError as e:
        print(e, file=sys.stderr, flush=True)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
