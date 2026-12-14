#!/usr/bin/env python3
"""Expected outputs of the Python engine for the .NET parity test (ViewParityTests).

Each case folder next to this script holds a project (`project/.aiflow/...`), an aiflow home (`home/`), a Claude
folder (`claude/`) and `input.json` ({"sessions": {...}, "repo_url": "..."}). For every case and both languages the
script writes four files into `expected/`:

    <case>.<lang>.state.json   build_state as `aiflow status --json` prints it
    <case>.<lang>.status.txt   print_status
    <case>.<lang>.stats.txt    print_stats("project", build_stats(store, 30))
    <case>.<lang>.daily.json   build_daily(store, 30) as JSON

The inputs are fixed, the same as in the .NET test: now = 2026-12-14T09:00:00Z, the local time zone is UTC (on any
machine, without TZ), the version is "0.0.0-parity", the panel is at http://127.0.0.1:7777/ and the aiflow:// protocol
is not registered; every file under `claude/` gets the last-write time 2026-12-14T08:00:00Z first.

    python make_expected.py              rewrite expected/
    python make_expected.py --check DIR  write the same files into DIR (the freshness test compares them)

Standard library only, Python 3.10+, any working folder.
"""
from __future__ import annotations

import argparse
import contextlib
import datetime as _dt
import io
import json
import os
import re
import sys
import time as _time
import types
from pathlib import Path

HERE = Path(__file__).resolve().parent
SCRIPTS = HERE.parents[2].parent / "plugins" / "aiflow" / "scripts"
UTC = _dt.timezone.utc
NOW = _dt.datetime(2026, 12, 14, 9, 0, 0, tzinfo=UTC)
MTIME = _dt.datetime(2026, 12, 14, 8, 0, 0, tzinfo=UTC).timestamp()
VERSION = "0.0.0-parity"
PANEL = "http://127.0.0.1:7777/"
LANGS = ("ru", "en")
KEY_RE = re.compile(r"project=[0-9a-f]{10}")


def _wrap(d):
    """A datetime of the standard type as the UTC-local subclass; anything else as it is."""
    if isinstance(d, _dt.datetime) and not isinstance(d, UtcLocal):
        return UtcLocal(d.year, d.month, d.day, d.hour, d.minute, d.second, d.microsecond, d.tzinfo, fold=d.fold)
    return d


class UtcLocal(_dt.datetime):
    """`datetime` whose local zone is UTC and whose `now` is the fixed instant."""

    @classmethod
    def now(cls, tz=None):
        return _wrap(NOW.astimezone(tz) if tz is not None else NOW.replace(tzinfo=None))

    @classmethod
    def utcnow(cls):
        return _wrap(NOW.replace(tzinfo=None))

    @classmethod
    def fromisoformat(cls, s):
        return _wrap(_dt.datetime.fromisoformat(s))

    @classmethod
    def combine(cls, date, time, tzinfo=True):
        d = _dt.datetime.combine(date, time) if tzinfo is True else _dt.datetime.combine(date, time, tzinfo)
        return _wrap(d)

    @classmethod
    def fromtimestamp(cls, t, tz=None):
        if tz is None:
            return _wrap(_dt.datetime.fromtimestamp(t, UTC).replace(tzinfo=None))
        return _wrap(_dt.datetime.fromtimestamp(t, tz))

    def astimezone(self, tz=None):
        aware = self if self.tzinfo is not None else self.replace(tzinfo=UTC)
        return _wrap(_dt.datetime.astimezone(aware, tz if tz is not None else UTC))

    def timestamp(self):
        aware = self if self.tzinfo is not None else self.replace(tzinfo=UTC)
        return _dt.datetime.timestamp(aware)

    def __add__(self, other):
        return _wrap(_dt.datetime.__add__(self, other))

    __radd__ = __add__

    def __sub__(self, other):
        return _wrap(_dt.datetime.__sub__(self, other))


def _shim_dt() -> types.ModuleType:
    """The `datetime` module as the engine sees it: the same, with `datetime` = UtcLocal."""
    m = types.ModuleType("datetime")
    m.__dict__.update({k: v for k, v in vars(_dt).items() if not k.startswith("__")})
    m.datetime = UtcLocal
    return m


def _shim_time() -> types.ModuleType:
    """The `time` module with the fixed `time()` and UTC as the local zone."""
    m = types.ModuleType("time")
    m.__dict__.update({k: v for k, v in vars(_time).items() if not k.startswith("__")})
    m.time = lambda: MTIME + 3600
    m.time_ns = lambda: int((MTIME + 3600) * 1e9)
    m.localtime = lambda secs=None: _time.gmtime(MTIME + 3600 if secs is None else secs)
    m.strftime = lambda fmt, t=None: _time.strftime(fmt, m.localtime() if t is None else t)
    return m


def load_engine():
    """Import the engine from plugins/aiflow/scripts and fix its clock, zone, version and panel links."""
    sys.dont_write_bytecode = True
    sys.path.insert(0, str(SCRIPTS))
    import aiflow_core
    import aiflow_service
    import aiflow_usage
    import aiflow_view

    dt_shim, time_shim = _shim_dt(), _shim_time()
    for mod in (aiflow_core, aiflow_view, aiflow_usage):
        mod.dt = dt_shim
    aiflow_usage.time = time_shim
    fixed_now = lambda: _wrap(NOW)  # noqa: E731
    aiflow_core.now = fixed_now
    aiflow_view.now = fixed_now
    aiflow_view.BUILD = VERSION
    aiflow_core.BUILD = VERSION
    aiflow_service.panel_url = lambda data=None: PANEL
    aiflow_service.protocol_registered = lambda: False
    return aiflow_core, aiflow_usage, aiflow_view


def cases() -> list[Path]:
    return sorted(p for p in HERE.iterdir() if p.is_dir() and (p / "input.json").is_file())


def set_mtimes(folder: Path) -> None:
    for p in folder.rglob("*"):
        if p.is_file():
            os.utime(p, (MTIME, MTIME))


def normalize(text: str, case: Path) -> str:
    """The case folder → <CASE> (forward slashes), the project key of open_url → <KEY>."""
    for form in (json.dumps(str(case))[1:-1], str(case), case.as_posix()):
        text = text.replace(form, "<CASE>")
    return KEY_RE.sub("project=<KEY>", text)


def printed(fn, *args) -> str:
    buf = io.StringIO()
    with contextlib.redirect_stdout(buf):
        fn(*args)
    return buf.getvalue()


def outputs(engine, case: Path, lang: str) -> dict[str, str]:
    core, usage, view = engine
    from aiflow_store import Store

    data = json.loads((case / "input.json").read_text(encoding="utf-8"))
    os.environ.update(AIFLOW_HOME=str(case / "home"), CLAUDE_CONFIG_DIR=str(case / "claude"),
                      XDG_DATA_HOME=str(case / "xdg"), AIFLOW_LANG=lang)
    core.forget_lang()
    usage._usage_cache.clear()
    usage._transcript_index.clear()
    store = Store(case / "project")
    state = view.build_state(store, data.get("sessions") or {}, data.get("repo_url") or "")
    out = {
        "state.json": json.dumps(state, ensure_ascii=False, indent=2) + "\n",
        "status.txt": printed(view.print_status, state),
        "stats.txt": printed(view.print_stats, "project", view.build_stats(store, 30)),
        "daily.json": json.dumps(view.build_daily(store, 30), ensure_ascii=False, indent=2) + "\n",
    }
    return {k: normalize(v, case) for k, v in out.items()}


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--check", metavar="DIR", help="write into DIR instead of expected/")
    args = ap.parse_args()
    target = Path(args.check) if args.check else HERE / "expected"
    target.mkdir(parents=True, exist_ok=True)
    engine = load_engine()
    keep = dict(os.environ)
    try:
        for case in cases():
            set_mtimes(case / "claude")
            for lang in LANGS:
                for name, text in outputs(engine, case, lang).items():
                    (target / f"{case.name}.{lang}.{name}").write_text(text, encoding="utf-8", newline="\n")
    finally:
        os.environ.clear()
        os.environ.update(keep)
    return 0


if __name__ == "__main__":
    sys.exit(main())
