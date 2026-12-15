"""Install the current aiflow plugin from the marketplace repository on this machine.

plugin.json has no version, so Claude Code takes the commit SHA as the version: every merged change is a
new version, and `claude plugin update` installs it. The plugin is text only; the app it calls is installed
and updated apart from it (`aiflow update`, see plugins/aiflow/README.md).

Meant for the aiflow setting `after_merge`; it also works by hand.

    python tools/release-local.py [--marketplace aiflow-local]
"""
from __future__ import annotations

import argparse
import shutil
import subprocess
import sys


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
    ap = argparse.ArgumentParser(description="Install the current aiflow from the marketplace repository.")
    ap.add_argument("--marketplace", default="aiflow-local")
    args = ap.parse_args()
    try:
        claude("plugin", "marketplace", "update", args.marketplace)
        claude("plugin", "update", f"aiflow@{args.marketplace}")
    except RuntimeError as e:
        print(e, file=sys.stderr, flush=True)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
