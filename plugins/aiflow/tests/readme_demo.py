"""Demo panel with made-up data: the source of the README screenshots (not a test).

    python plugins/aiflow/tests/readme_demo.py --port 18765 [--lang en|ru] [--keep]

Builds a made-up project `shop-api` in temporary folders (its own AIFLOW_HOME and CLAUDE_CONFIG_DIR, so the
real ~/.aiflow and ~/.claude are never read or written) and serves the local panel on it. `claude`, `gh` and
the running service are not touched. The data that `gh` gives in real use (CI jobs, the base-branch CI chip,
lines of code of merged PRs) is made up in build(). Timestamps are relative to "now": the charts always show the last 30 days.

How the README screenshots are retaken (viewport about 1800 px wide, light theme, English):
  * http://127.0.0.1:<port>/#tasks   panel.png (open the "⋯" menu of `csv-export` first: it shows the "after …" chip)
  * http://127.0.0.1:<port>/#stats   stats.png (30 days)
  * "Sessions" in the "⋯" menu of `api-pagination-fix`, then open the subagent call: sessions.png
  * http://127.0.0.1:<port>/app-preview?view=tasks and ?view=usage   chat-tasks.png, chat-usage.png
"""
from __future__ import annotations

import argparse
import datetime as dt
import json
import os
import random
import shutil
import sys
import tempfile
import threading
import time
import urllib.request
from pathlib import Path

ARGS = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
ARGS.add_argument("--port", type=int, default=18765)
ARGS.add_argument("--lang", choices=("en", "ru"), default="en")
ARGS.add_argument("--keep", action="store_true", help="do not delete the temporary folder on exit")

SCRIPTS = Path(__file__).resolve().parent.parent / "scripts"

# Finished tasks of the demo project: (id, title, days ago it was given, PR number)
HISTORY = [
    ("search-filters", "Filters in the product search", 29, 31), ("order-email", "Order confirmation e-mail", 28, 32),
    ("fix-currency-symbol", "Fix the currency symbol in the cart", 27, 33), ("stock-badge", "Low-stock badge on the product page", 26, 34),
    ("wishlist-api", "Wishlist endpoints", 25, 35), ("address-validation", "Validate shipping addresses", 23, 36),
    ("coupon-codes", "Coupon codes at checkout", 22, 37), ("fix-session-expiry", "Fix the session expiry on logout", 21, 38),
    ("product-reviews", "Product reviews", 20, 39), ("image-resize", "Resize product images on upload", 19, 40),
    ("order-history", "Order history page", 17, 41), ("fix-tax-rounding", "Fix the tax rounding in invoices", 16, 42),
    ("admin-export", "Export orders from the admin", 15, 43), ("shipping-rates", "Shipping rates by weight", 14, 44),
    ("fix-n-plus-one", "Remove an N+1 query on the catalog", 12, 45), ("gift-cards", "Gift cards", 11, 46),
    ("rate-limit-search", "Rate limit for the search endpoint", 9, 47), ("fix-empty-cart", "Fix the crash on an empty cart", 8, 48),
    ("sitemap", "Generate the sitemap", 7, 49), ("fix-locale-dates", "Fix the dates in the German locale", 6, 50),
    ("saved-carts", "Saved carts", 5, 51), ("fix-webhook-signature", "Verify webhook signatures", 4, 52),
    ("payment-retries", "Retry failed payments", 3, 53), ("fix-slug-collision", "Fix slug collisions", 2, 54),
    ("order-notes", "Notes on orders", 1, 55),
]


def build(tmp: Path) -> Path:
    """Write the demo state under tmp and return the project root."""
    import aiflow

    rnd = random.Random(7)
    root = tmp / "shop-api"
    (root / ".aiflow").mkdir(parents=True)
    aiflow.write_json(root / ".aiflow" / "config.json", {"base_branch": "main"})
    store = aiflow.Store(root)
    home = aiflow.aiflow_home()
    claude_dir = Path(os.environ["CLAUDE_CONFIG_DIR"]) / "projects" / "shop-api"
    claude_dir.mkdir(parents=True)
    now = aiflow.now()

    def at(days: float = 0, hours: float = 0, minutes: float = 0) -> str:
        return aiflow.iso(now - dt.timedelta(days=days, hours=hours, minutes=minutes))

    def utc(days: float = 0, hours: float = 0, minutes: float = 0) -> str:
        moment = now - dt.timedelta(days=days, hours=hours, minutes=minutes)
        return moment.astimezone(dt.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")

    mid = [0]

    def line(kind: str, content, when: str, usage: tuple[int, int] | None = None, model: str = "claude-sonnet-5-5") -> str:
        mid[0] += 1
        msg: dict = {"role": kind, "content": content}
        if usage:
            msg.update({"id": f"msg_{mid[0]}", "model": model,
                        "usage": {"input_tokens": usage[0], "output_tokens": usage[1],
                                  "cache_read_input_tokens": 0, "cache_creation_input_tokens": usage[0] // 3}})
        return json.dumps({"type": kind, "timestamp": when, "message": msg}, ensure_ascii=False)

    def transcript(sid: str, *lines: str) -> None:
        (claude_dir / f"{sid}.jsonl").write_text("\n".join(lines) + "\n", encoding="utf-8")

    def tool(name: str, **args) -> dict:
        return {"type": "tool_use", "id": f"toolu_{name}{mid[0]}", "name": name, "input": args}

    def text(s: str) -> dict:
        return {"type": "text", "text": s}

    def session(role: str, tid: str, n: int, started: dict, model: str, **extra) -> tuple[dict, str]:
        sess = f"{rnd.getrandbits(32):08x}-0000-4000-8000-{rnd.getrandbits(48):012x}"
        return {"id": f"{role[0]}{n}-{tid}", "session_id": sess, "started_at": at(**started), "model": model, **extra}, sess

    def task(tid: str, title: str, **fields) -> dict:
        t = aiflow.normalize_task({"id": tid, "text": title, "kind": fields.pop("kind", "task")})
        t.update({"title": title, **fields})
        return t

    def saved(t: dict) -> None:
        """Save the task with the token usage of its sessions (the column "PR, rounds, tokens" of the board)."""
        t["usage"] = {}
        for role, entries in (t.get("sessions") or {}).items():
            for e in entries:
                big = role == "worker"
                inp, out = rnd.randint(40, 90) * (1000 if big else 300), rnd.randint(8, 20) * (1000 if big else 300)
                t["usage"][e["id"]] = {"role": role, "model": e["model"], "input": inp, "output": out,
                                       "cache_read": inp * 3, "cache_write": inp // 2}
        store.save_task(t)

    # ---- finished tasks of the last 30 days: they fill the charts
    for tid, title, ago, pr in HISTORY:
        t = task(tid, title, state="merged", pr=pr, created_at=at(days=ago, hours=5), state_at=at(days=ago - 0.5),
                 history=[{"at": at(days=ago, hours=4), "from": "new", "to": "planning"},
                          {"at": at(days=ago - 0.2), "from": "planning", "to": "in_progress"},
                          {"at": at(days=ago - 0.5), "from": "in_review", "to": "merged"}])
        for role, model, started, scale in (("planner", "claude-opus-5-5", dict(days=ago, hours=5), 9),
                                            ("worker", "claude-sonnet-5-5", dict(days=ago, hours=3), 22)):
            entry, sess = session(role, tid, 1, started, model)
            t.setdefault("sessions", {})[role] = [entry]
            when = [utc(days=ago, hours=5 - i * 0.7 - (0 if role == "planner" else 2)) for i in range(3)]
            transcript(sess, line("user", f"aiflow task {tid}: {title}", when[0]),
                       *[line("assistant", [text("working")], w, (rnd.randint(2, 5) * scale * 100, rnd.randint(2, 6) * scale * 40), model)
                         for w in when])
        runs = [{"at": at(days=ago - 0.3, minutes=i * 7), "model": "go/deepseek-v4-flash", "input": rnd.randint(30, 90) * 1000,
                 "output": rnd.randint(2, 8) * 1000, "cost": round(rnd.uniform(0.02, 0.12), 4)} for i in range(rnd.randint(1, 3))]
        aiflow.write_json(store.runs / tid / "reviewer.json", {"runs": runs})
        # lines of code per day in Statistics: the panel reads them from the merged PR (gh fills this in real use)
        t["pr_lines"] = {"pr": pr, "additions": rnd.randint(20, 400), "deletions": rnd.randint(5, 150),
                         "merged_at": utc(days=ago - 0.5)}
        saved(t)

    # ---- tasks on the board
    # 1. waits for the plan approval
    store.save_task(task("csv-export", "CSV export of orders", state="plan_review", pr=56, created_at=at(hours=3),
                         state_at=at(minutes=25), complexity="complex",
                         depends_on=["api-pagination-fix"],  # the "after …" chip; api-pagination-fix gets the "holds 1" chip
                         history=[{"at": at(hours=3), "from": "new", "to": "planning"},
                                  {"at": at(minutes=25), "from": "planning", "to": "plan_review"}]))
    # 2. stuck, needs a human
    store.save_task(task("login-rate-limit", "Rate limit for sign-in attempts", state="needs_human", pr=57, created_at=at(hours=9),
                         state_at=at(hours=1), complexity="simple",
                         human_reason="CI fails on a test that is not part of this task (test_cart_totals): fix the test or allow the worker to touch it.",
                         history=[{"at": at(hours=9), "from": "new", "to": "planning"},
                                  {"at": at(hours=6), "from": "planning", "to": "in_progress"},
                                  {"at": at(hours=1), "from": "in_progress", "to": "needs_human"}]))
    # 3. in review: planner and worker sessions, one worker call goes to a subagent
    pag = task("api-pagination-fix", "Fix the pagination in the orders API", state="in_review", pr=58, created_at=at(hours=7),
               state_at=at(minutes=12), complexity="simple",
               history=[{"at": at(hours=7), "from": "new", "to": "planning"}, {"at": at(hours=6), "from": "planning", "to": "in_progress"},
                        {"at": at(hours=3), "from": "in_progress", "to": "ready"}, {"at": at(hours=2), "from": "ready", "to": "in_review"}])
    plan_e, plan_s = session("planner", "api-pagination-fix", 1, dict(hours=7), "claude-opus-5-5")
    w1_e, w1_s = session("worker", "api-pagination-fix", 1, dict(hours=6), "claude-sonnet-5-5")
    w2_e, w2_s = session("worker", "api-pagination-fix", 2, dict(hours=1, minutes=30), "claude-sonnet-5-5", why="review_fix")
    pag["sessions"] = {"planner": [plan_e], "worker": [w1_e, w2_e]}
    transcript(plan_s,
               line("user", "aiflow task api-pagination-fix: Fix the pagination in the orders API", utc(hours=7)),
               line("assistant", [text("The list endpoint returns the last page twice. I will check how the cursor is built.")],
                    utc(hours=6.9), (2400, 380), "claude-opus-5-5"),
               line("assistant", [tool("Read", file_path="src/orders/pagination.py")], utc(hours=6.8), (2800, 120), "claude-opus-5-5"),
               line("assistant", [text("A small fix in src/orders/pagination.py: the cursor must exclude the last row of the previous page. No plan PR needed.")],
                    utc(hours=6.5), (3100, 420), "claude-opus-5-5"))
    sub_id, call_id = "a1b2c3d4", "toolu_explore1"
    transcript(w1_s,
               line("user", "aiflow task api-pagination-fix: implement the plan in the PR description", utc(hours=6)),
               line("assistant", [text("Reading the pagination helper and who calls it.")], utc(hours=5.9), (3000, 240)),
               line("assistant", [{"type": "tool_use", "id": call_id, "name": "Agent",
                                   "input": {"subagent_type": "Explore", "description": "Find every caller of paginate()", "prompt": "where"}}],
                    utc(hours=5.8), (3500, 150)),
               line("assistant", [tool("Read", file_path="src/orders/pagination.py"), tool("Edit", file_path="src/orders/pagination.py")],
                    utc(hours=5.5), (4200, 600)),
               line("assistant", [tool("Bash", command="python -m pytest tests/orders -q", description="Run the orders tests")],
                    utc(hours=5.3), (4600, 90)),
               line("assistant", [text("Fixed: the cursor skips the last row of the previous page. Tests pass; opening the PR.")],
                    utc(hours=5), (4800, 380)))
    sub_dir = claude_dir / w1_s / "subagents"
    sub_dir.mkdir(parents=True)
    (sub_dir / f"agent-{sub_id}.jsonl").write_text("\n".join([
        line("user", "Find every caller of paginate() in src/ and tests/", utc(hours=5.8)),
        line("assistant", [tool("Grep", pattern="paginate\\(")], utc(hours=5.79), (1800, 80)),
        line("assistant", [text("Callers: src/orders/api.py:41, src/orders/export.py:18, tests/orders/test_pagination.py:12")],
             utc(hours=5.78), (2000, 160)),
        line("assistant", [tool("SubagentHandback", message="paginate() is called from src/orders/api.py:41 and src/orders/export.py:18; "
                                                            "tests are in tests/orders/test_pagination.py.")], utc(hours=5.77), (2100, 100)),
    ]) + "\n", encoding="utf-8")
    (sub_dir / f"agent-{sub_id}.meta.json").write_text(json.dumps({"agentType": "Explore", "toolUseId": call_id}), encoding="utf-8")
    transcript(w2_s,
               line("user", "Review round 1: 1 finding: the last page is still empty when the total is a multiple of the page size.",
                    utc(hours=1.5)),
               line("assistant", [tool("Read", file_path="src/orders/pagination.py")], utc(hours=1.4), (3600, 100)),
               line("assistant", [tool("Edit", file_path="src/orders/pagination.py"),
                                  tool("Bash", command="python -m pytest tests/orders -q", description="Run the orders tests")],
                    utc(hours=1.3), (3900, 420)),
               line("assistant", [text("fixed: the page count rounds up; a test for an exact multiple is added.")], utc(hours=1.2), (4100, 260)))
    aiflow.write_json(store.runs / "api-pagination-fix" / "reviewer.json",
                      {"runs": [{"at": at(hours=2), "model": "go/deepseek-v4-flash", "input": 52000, "output": 3100, "cost": 0.05}]})
    aiflow.write_json(store.runs / "api-pagination-fix" / "review.json", {"status": "changes_requested", "round": 2})
    # CI chip and per-step checks (the panel reads the jobs from the task; gh fills them in real use)
    def job(name: str, status: str, **kw) -> dict:
        return {"name": name, "status": status, "workflow": "ci.yml", "event": "pull_request",
                "run_id": 9001, "started_at": at(hours=2), "url": "", "note": "", **kw}

    pag["ci_checks"] = {"sha": "3f9c2ab", "started_at": at(hours=2), "url": "https://github.com/acme/shop-api/pull/58/checks",
                        "jobs": [job("lint", "success", completed_at=at(hours=1, minutes=55)),
                                 job("build", "success", completed_at=at(hours=1, minutes=50)),
                                 job("test", "success", completed_at=at(hours=1, minutes=40))]}
    saved(pag)
    # 4. the worker is writing code
    cart = task("cart-total-rounding", "Fix the rounding of cart totals", state="in_progress", created_at=at(hours=2),
                state_at=at(minutes=40), complexity="trivial", history=[{"at": at(hours=2), "from": "new", "to": "in_progress"}])
    e, s = session("worker", "cart-total-rounding", 1, dict(minutes=40), "claude-haiku-4-5")
    cart["sessions"] = {"worker": [e]}
    transcript(s, line("user", "aiflow task cart-total-rounding: Fix the rounding of cart totals", utc(minutes=40)),
               line("assistant", [tool("Grep", pattern="round\\(")], utc(minutes=35), (2000, 120), "claude-haiku-4-5"))
    saved(cart)
    # 5. a goal and its tasks
    store.save_task(task("faster-checkout", "Make the checkout 2x faster", kind="goal", state="goal_waiting", goal_round=2,
                         created_at=at(days=1), state_at=at(hours=1),
                         goal_log=[{"round": 1, "summary": "Profiled the checkout; queued a batched stock check.",
                                    "tasks": ["batch-stock-check"]}],
                         history=[{"at": at(days=1), "from": "new", "to": "goal_working"},
                                  {"at": at(hours=1), "from": "goal_working", "to": "goal_waiting"}]))
    store.save_task(task("batch-stock-check", "Check the stock in one query", state="merged", pr=59, goal="faster-checkout",
                         goal_round=1, created_at=at(hours=20), state_at=at(hours=8),
                         history=[{"at": at(hours=20), "from": "new", "to": "planning"},
                                  {"at": at(hours=8), "from": "in_review", "to": "merged"}]))
    store.save_task(task("cache-cart-totals", "Cache the cart totals", state="in_progress", pr=60, goal="faster-checkout",
                         goal_round=2, created_at=at(hours=1), state_at=at(minutes=20), complexity="simple",
                         history=[{"at": at(hours=1), "from": "new", "to": "planning"},
                                  {"at": at(minutes=20), "from": "planning", "to": "in_progress"}]))
    # 6. an interactive session
    store.save_task(task("webhook-retries", "Walk through the webhook retry policy with me", kind="session", state="in_progress",
                         created_at=at(minutes=50), state_at=at(minutes=45),
                         history=[{"at": at(minutes=45), "from": "new", "to": "in_progress"}]))

    # the panel gets the repository address from here (no `gh`): the board shows the green PR buttons
    aiflow.write_json(home / "repo_urls.json", {str(root): "https://github.com/acme/shop-api"})
    # the queue has a live owner: no "the queue is not being processed" warning
    (store.runs / "monitor.lock").write_text(json.dumps({"pid": os.getpid(), "at": aiflow.iso()}), encoding="utf-8")
    # CI/CD indicator of the base branch in the project header (the service fills it from `gh run list`)
    q = store.queue()
    q["base_ci"] = {"branch": "main", "state": "ok", "sha": "9d1e07c", "url": "https://github.com/acme/shop-api/actions/runs/9000",
                    "workflows": [{"name": "CI", "state": "ok", "url": "", "at": at(hours=8)},
                                  {"name": "Deploy", "state": "ok", "url": "", "at": at(hours=8)}], "checked_at": at()}
    q["base_ci_read_at"] = at()
    store.save_queue(q)
    events = [("enqueued", "csv-export", "Task csv-export queued", dict(hours=3)),
              ("plan", "csv-export", "csv-export: the plan is ready, waiting for your approval", dict(minutes=25)),
              ("needs", "login-rate-limit", "login-rate-limit needs you: CI fails on a test outside the task", dict(hours=1)),
              ("merged", "batch-stock-check", "batch-stock-check merged (PR #59)", dict(hours=8)),
              ("enqueued", "cache-cart-totals", "Task cache-cart-totals queued by the goal faster-checkout", dict(hours=1)),
              ("review", "api-pagination-fix", "api-pagination-fix: review round 2, changes requested", dict(hours=1, minutes=35))]
    with (store.runs / "events.jsonl").open("w", encoding="utf-8") as f:
        for kind, tid, msg, when in sorted(events, key=lambda ev: -(ev[3].get("hours", 0) * 60 + ev[3].get("minutes", 0))):
            f.write(json.dumps({"at": at(**when), "kind": kind, "task": tid, "text": msg}) + "\n")
    return root


def main() -> int:
    args = ARGS.parse_args()
    tmp = Path(tempfile.mkdtemp(prefix="aiflow-readme-demo-"))
    # before the plugin modules are imported: the demo must never see the real home folders
    os.environ.update(AIFLOW_HOME=str(tmp / "home"), CLAUDE_CONFIG_DIR=str(tmp / "claude"), AIFLOW_LANG=args.lang)
    sys.path.insert(0, str(SCRIPTS))
    import aiflow
    import aiflow_mcp
    import aiflow_ui

    class NoClaude:  # no `claude agents`: the demo has no live sessions
        def __init__(self, *a, **k):
            pass

        def agents(self):
            return {}

    aiflow.Claude = NoClaude
    store = aiflow.Store(build(tmp))
    srv, url = aiflow_ui.start_server(lambda: [store], args.port, threading.Event(), service=True)

    def demo_projects() -> list[dict]:  # the chat widgets show the demo project, never the running service
        with urllib.request.urlopen(url + "api/state", timeout=30) as r:
            return json.loads(r.read().decode("utf-8")).get("projects") or []

    aiflow_mcp.load_projects = demo_projects
    print(f"demo panel: {url}   (Ctrl+C to stop; data in {tmp})", flush=True)
    try:
        while True:
            time.sleep(3600)
    except KeyboardInterrupt:
        pass
    finally:
        srv.shutdown()
        if not args.keep:
            shutil.rmtree(tmp, ignore_errors=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
