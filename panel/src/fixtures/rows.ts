// Captured from the demo panel by `npm run fixtures`: do not edit.
import type { PanelState } from "../lib/types.ts";

export default {
 "version": "0.0.0",
 "lang": "ru",
 "service": true,
 "now": "2026-12-25T13:26:08+00:00",
 "node": null,
 "limits": {
  "warn_percent": 90,
  "providers": [
   {
    "id": "claude",
    "name": "Claude",
    "plan": "Max",
    "source": "claude_code",
    "status": "ok",
    "reason": null,
    "note": null,
    "fetched_at": "2026-12-25T13:25:08+00:00",
    "state": "pace",
    "windows": [
     {
      "id": "five_hour",
      "state": "ok",
      "used_percent": 34,
      "resets_at": "2026-12-25T15:26:08+00:00",
      "window_seconds": 18000,
      "started_at": "2026-12-25T10:26:08+00:00",
      "elapsed": 0.6,
      "target_percent": 60,
      "runs_out_at": null
     },
     {
      "id": "week",
      "state": "pace",
      "used_percent": 62,
      "resets_at": "2026-12-29T09:50:08+00:00",
      "window_seconds": 604800,
      "started_at": "2026-12-22T09:50:08+00:00",
      "elapsed": 0.45,
      "target_percent": 45,
      "runs_out_at": "2026-12-27T22:26:08+00:00"
     }
    ]
   },
   {
    "id": "opencode",
    "name": "opencode",
    "plan": "Go",
    "source": "opencode_api",
    "status": "ok",
    "reason": null,
    "note": null,
    "fetched_at": "2026-12-25T13:23:08+00:00",
    "state": "out",
    "windows": [
     {
      "id": "five_hour",
      "state": "high",
      "used_percent": 93,
      "resets_at": "2026-12-25T14:56:08+00:00",
      "window_seconds": 18000,
      "started_at": "2026-12-25T09:56:08+00:00",
      "elapsed": 0.7,
      "target_percent": 70,
      "runs_out_at": null
     },
     {
      "id": "week",
      "state": "out",
      "used_percent": 100,
      "resets_at": "2026-12-26T23:02:08+00:00",
      "window_seconds": 604800,
      "started_at": "2026-12-19T23:02:08+00:00",
      "elapsed": 0.8,
      "target_percent": 80,
      "runs_out_at": null
     },
     {
      "id": "month",
      "state": "idle",
      "used_percent": 0,
      "resets_at": null,
      "window_seconds": 2592000,
      "started_at": null,
      "elapsed": null,
      "target_percent": null,
      "runs_out_at": null
     }
    ]
   },
   {
    "id": "codex",
    "name": "Codex",
    "plan": "Plus",
    "source": "codex_app_server",
    "status": "ok",
    "reason": null,
    "note": null,
    "fetched_at": "2026-12-25T13:24:08+00:00",
    "state": "ok",
    "windows": [
     {
      "id": "week",
      "state": "ok",
      "used_percent": 28,
      "resets_at": "2026-12-29T01:26:08+00:00",
      "window_seconds": 604800,
      "started_at": "2026-12-22T01:26:08+00:00",
      "elapsed": 0.5,
      "target_percent": 50,
      "runs_out_at": null
     }
    ]
   }
  ],
  "holds": []
 },
 "project_groups": [],
 "projects": [
  {
   "key": "shop-api",
   "name": "shop-api",
   "root": "~/projects/shop-api",
   "sessions_loading": false,
   "version": "0.0.0",
   "lang": "ru",
   "repo": "shop-api",
   "repo_url": "https://github.com/example/shop-api",
   "base": "main",
   "base_ci": {
    "state": "ok",
    "branch": "main",
    "sha": "9f8e7d6c5b4a",
    "checked_at": "2026-12-25T13:23:08+00:00",
    "url": "https://github.com/example/demo/actions?query=branch%3Amain",
    "workflows": [
     {
      "name": "CI",
      "state": "ok",
      "at": "2026-12-25T13:18:08+00:00",
      "url": null
     }
    ]
   },
   "cd": null,
   "paused": null,
   "review_hold": null,
   "review_lock": false,
   "concurrency": 2,
   "can_design": false,
   "monitor_pid": 4242,
   "tick_error": null,
   "usage": {},
   "cost": 0,
   "unpriced": [],
   "coordinator": null,
   "tasks": [
    {
     "id": "funnel-dashboard",
     "title": "Дашборд воронки продаж: от визита до оплаты",
     "state": "goal_waiting",
     "label": "цель: идёт круг задач",
     "kind": "goal",
     "answer": null,
     "stage": 3,
     "skipped": [],
     "complexity": "complex",
     "pr": null,
     "pr_state": null,
     "pr_url": null,
     "rounds": 0,
     "max_rounds": 5,
     "allowed_paths": [],
     "tokens": 0,
     "cycles": {},
     "steps": [
      {
       "step": 0,
       "minutes": 400,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 1,
       "minutes": 400,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 2,
       "minutes": 400,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 3,
       "minutes": 400,
       "human_minutes": 0,
       "cycles": {}
      }
     ],
     "usage": {},
     "cost": 0,
     "session": {
      "role": "goal",
      "id": "demo-goal",
      "state": "idle",
      "waiting": false
     },
     "sessions": [],
     "session_steps": {
      "items": [],
      "rounds": []
     },
     "session_now": null,
     "pending": [],
     "needs": null,
     "action": null,
     "hold": null,
     "limit_hold": null,
     "activity": null,
     "waits_for": [],
     "serve": [],
     "ci": null,
     "ci_checks": null,
     "step_scripts": [],
     "scripts_pending": false,
     "models": {},
     "reviewer_session": null,
     "depends_on": [],
     "state_at": "2026-12-25T04:33:08+00:00",
     "split_of": null,
     "split_into": [],
     "goal": null,
     "goal_round": null,
     "goal_info": {
      "state": "waiting",
      "round": 2,
      "max": 10,
      "tasks": 2,
      "finished": 1,
      "text": "круг 2 из 10: идут задачи круга",
      "log": [
       {
        "round": 1,
        "summary": "Первый круг: каркас готов.",
        "tasks": [],
        "at": "2026-12-24T12:26:08+00:00",
        "total": 0,
        "merged": 0,
        "running": 0,
        "human": 0,
        "dropped": 0
       }
      ]
     },
     "created_at": "2026-12-24T10:46:08+00:00",
     "updated_at": "2026-12-25T04:33:08+00:00",
     "active_at": "2026-12-25T04:33:08+00:00",
     "open_url": null,
     "launching": false,
     "review_lock": false,
     "amendments": 0,
     "amend_pending": 0,
     "wants_paths": [],
     "questions": [],
     "asks_paths": false
    },
    {
     "id": "cache-cart-totals",
     "title": "Кешировать итоги корзины",
     "state": "in_progress",
     "label": "реализация",
     "kind": "task",
     "answer": null,
     "stage": 3,
     "skipped": [
      2
     ],
     "complexity": "complex",
     "pr": 60,
     "pr_state": "draft",
     "pr_url": "https://github.com/example/demo/pull/60",
     "rounds": 0,
     "max_rounds": 5,
     "allowed_paths": [],
     "tokens": 37000,
     "cycles": {},
     "steps": [
      {
       "step": 3,
       "minutes": 11,
       "human_minutes": 0,
       "cycles": {}
      }
     ],
     "usage": {
      "claude-sonnet-5-5": {
       "input": 7400,
       "output": 9250,
       "cache_read": 444000,
       "cache_write": 20350,
       "cache_write_1h": 20350,
       "cost": 0.12
      }
     },
     "cost": 0.12,
     "session": {
      "role": "worker",
      "id": "demo-worker",
      "state": "working",
      "waiting": false
     },
     "sessions": [],
     "session_steps": {
      "items": [],
      "rounds": []
     },
     "session_now": {
      "role": "worker",
      "label": "Реализация"
     },
     "pending": [],
     "needs": null,
     "action": null,
     "hold": null,
     "limit_hold": null,
     "activity": "Пишет тесты для totals_cache.py; хук unit ещё идёт.",
     "waits_for": [],
     "serve": [],
     "ci": null,
     "ci_checks": null,
     "step_scripts": [],
     "scripts_pending": false,
     "models": {},
     "reviewer_session": null,
     "depends_on": [],
     "state_at": "2026-12-25T13:11:08+00:00",
     "split_of": null,
     "split_into": [],
     "goal": "funnel-dashboard",
     "goal_round": 2,
     "goal_info": null,
     "created_at": "2026-12-25T12:41:08+00:00",
     "updated_at": "2026-12-25T13:11:08+00:00",
     "active_at": "2026-12-25T13:25:08+00:00",
     "open_url": null,
     "launching": false,
     "review_lock": false,
     "amendments": 0,
     "amend_pending": 0,
     "wants_paths": [],
     "questions": [],
     "asks_paths": false
    },
    {
     "id": "csv-export",
     "title": "CSV-выгрузка заказов",
     "state": "plan_review",
     "label": "обсуждение плана",
     "kind": "task",
     "answer": null,
     "stage": 2,
     "skipped": [
      4
     ],
     "complexity": "complex",
     "pr": 56,
     "pr_state": "draft",
     "pr_url": "https://github.com/example/demo/pull/56",
     "rounds": 0,
     "max_rounds": 5,
     "allowed_paths": [],
     "tokens": 48000,
     "cycles": {},
     "steps": [
      {
       "step": 2,
       "minutes": 30,
       "human_minutes": 0,
       "cycles": {}
      }
     ],
     "usage": {
      "claude-sonnet-5-5": {
       "input": 9600,
       "output": 12000,
       "cache_read": 576000,
       "cache_write": 26400,
       "cache_write_1h": 26400,
       "cost": 0.09
      }
     },
     "cost": 0.09,
     "session": null,
     "sessions": [],
     "session_steps": {
      "items": [],
      "rounds": []
     },
     "session_now": null,
     "pending": [],
     "needs": "Обсудить и одобрить план: три варианта формата дат, нужен выбор.",
     "action": null,
     "hold": null,
     "limit_hold": null,
     "activity": null,
     "waits_for": [],
     "serve": [],
     "ci": null,
     "ci_checks": null,
     "step_scripts": [],
     "scripts_pending": false,
     "models": {},
     "reviewer_session": null,
     "depends_on": [],
     "state_at": "2026-12-25T12:56:08+00:00",
     "split_of": null,
     "split_into": [],
     "goal": null,
     "goal_round": null,
     "goal_info": null,
     "created_at": "2026-12-25T11:56:08+00:00",
     "updated_at": "2026-12-25T12:56:08+00:00",
     "active_at": "2026-12-25T12:56:08+00:00",
     "open_url": null,
     "launching": false,
     "review_lock": false,
     "amendments": 0,
     "amend_pending": 0,
     "wants_paths": [],
     "questions": [],
     "asks_paths": false
    },
    {
     "id": "login-rate-limit",
     "title": "Лимит попыток входа",
     "state": "needs_human",
     "label": "нужен человек",
     "kind": "task",
     "answer": null,
     "stage": 3,
     "skipped": [
      2,
      4
     ],
     "complexity": "complex",
     "pr": 57,
     "pr_state": "open",
     "pr_url": "https://github.com/example/demo/pull/57",
     "rounds": 0,
     "max_rounds": 5,
     "allowed_paths": [],
     "tokens": 96000,
     "cycles": {},
     "steps": [
      {
       "step": 3,
       "minutes": 260,
       "human_minutes": 0,
       "cycles": {}
      }
     ],
     "usage": {
      "claude-sonnet-5-5": {
       "input": 19200,
       "output": 24000,
       "cache_read": 1152000,
       "cache_write": 52800,
       "cache_write_1h": 52800,
       "cost": 0.31
      }
     },
     "cost": 0.31,
     "session": null,
     "sessions": [],
     "session_steps": {
      "items": [],
      "rounds": []
     },
     "session_now": null,
     "pending": [],
     "needs": "CI падает на test_cart_totals — тест не из этой задачи: поправьте тест или разрешите исполнителю его трогать.",
     "action": null,
     "hold": null,
     "limit_hold": null,
     "activity": null,
     "waits_for": [],
     "serve": [],
     "ci": null,
     "ci_checks": {
      "sha": "0039a1b2c3d4e5",
      "started_at": "2026-12-25T13:14:08+00:00",
      "url": "https://github.com/example/demo/pull/57/checks",
      "jobs": [
       {
        "status": "success",
        "name": "build",
        "workflow": "CI",
        "event": "pull_request",
        "note": null,
        "started_at": "2026-12-25T13:14:08+00:00",
        "completed_at": "2026-12-25T13:20:08+00:00",
        "run_id": 1057,
        "url": "https://github.com/example/demo/actions/runs/1057"
       },
       {
        "status": "failure",
        "name": "test_cart_totals",
        "workflow": "CI",
        "event": "pull_request",
        "note": null,
        "started_at": "2026-12-25T13:14:08+00:00",
        "completed_at": "2026-12-25T13:20:08+00:00",
        "run_id": 1057,
        "url": "https://github.com/example/demo/actions/runs/1057"
       },
       {
        "status": "success",
        "name": "lint",
        "workflow": "CI",
        "event": "pull_request",
        "note": null,
        "started_at": "2026-12-25T13:14:08+00:00",
        "completed_at": "2026-12-25T13:20:08+00:00",
        "run_id": 1057,
        "url": "https://github.com/example/demo/actions/runs/1057"
       }
      ]
     },
     "step_scripts": [],
     "scripts_pending": false,
     "models": {},
     "reviewer_session": null,
     "depends_on": [],
     "state_at": "2026-12-25T12:00:08+00:00",
     "split_of": null,
     "split_into": [],
     "goal": null,
     "goal_round": null,
     "goal_info": null,
     "created_at": "2026-12-25T09:06:08+00:00",
     "updated_at": "2026-12-25T12:00:08+00:00",
     "active_at": "2026-12-25T12:00:08+00:00",
     "open_url": null,
     "launching": false,
     "review_lock": false,
     "amendments": 0,
     "amend_pending": 0,
     "wants_paths": [
      ".github/workflows/*"
     ],
     "questions": [],
     "asks_paths": true
    },
    {
     "id": "cart-export-xlsx",
     "title": "Выгрузка заказов в XLSX",
     "state": "new",
     "label": "в очереди",
     "kind": "task",
     "answer": null,
     "stage": 0,
     "skipped": [
      2,
      4
     ],
     "complexity": "complex",
     "pr": null,
     "pr_state": null,
     "pr_url": null,
     "rounds": 0,
     "max_rounds": 5,
     "allowed_paths": [],
     "tokens": 0,
     "cycles": {},
     "steps": [
      {
       "step": 0,
       "minutes": 25,
       "human_minutes": 0,
       "cycles": {}
      }
     ],
     "usage": {},
     "cost": 0,
     "session": null,
     "sessions": [],
     "session_steps": {
      "items": [],
      "rounds": []
     },
     "session_now": null,
     "pending": [],
     "needs": null,
     "action": null,
     "hold": null,
     "limit_hold": null,
     "activity": null,
     "waits_for": [
      "csv-export",
      "api-pagination-fix",
      "money-format"
     ],
     "serve": [],
     "ci": null,
     "ci_checks": null,
     "step_scripts": [],
     "scripts_pending": false,
     "models": {},
     "reviewer_session": null,
     "depends_on": [
      "csv-export",
      "api-pagination-fix",
      "money-format"
     ],
     "state_at": "2026-12-25T13:18:08+00:00",
     "split_of": null,
     "split_into": [],
     "goal": null,
     "goal_round": null,
     "goal_info": null,
     "created_at": "2026-12-25T13:01:08+00:00",
     "updated_at": "2026-12-25T13:18:08+00:00",
     "active_at": "2026-12-25T13:18:08+00:00",
     "open_url": null,
     "launching": false,
     "review_lock": false,
     "amendments": 0,
     "amend_pending": 0,
     "wants_paths": [],
     "questions": [],
     "asks_paths": false
    },
    {
     "id": "api-pagination-fix",
     "title": "Пагинация в API заказов",
     "state": "in_review",
     "label": "ревью",
     "kind": "task",
     "answer": null,
     "stage": 5,
     "skipped": [],
     "complexity": "complex",
     "pr": 58,
     "pr_state": "open",
     "pr_url": "https://github.com/example/demo/pull/58",
     "rounds": 2,
     "max_rounds": 5,
     "allowed_paths": [],
     "tokens": 211000,
     "cycles": {},
     "steps": [
      {
       "step": 5,
       "minutes": 30,
       "human_minutes": 0,
       "cycles": {}
      }
     ],
     "usage": {
      "claude-sonnet-5-5": {
       "input": 42200,
       "output": 52750,
       "cache_read": 2532000,
       "cache_write": 116050,
       "cache_write_1h": 116050,
       "cost": 0.89
      }
     },
     "cost": 0.89,
     "session": null,
     "sessions": [],
     "session_steps": {
      "items": [
       {
        "key": "plan",
        "kind": "claude",
        "sid": "demo-plan",
        "role": "planner",
        "step": 1,
        "round": null,
        "half": null,
        "label": "plan",
        "started_at": "2026-12-25T12:26:08+00:00",
        "state": "ended"
       },
       {
        "key": "discuss",
        "kind": "claude",
        "sid": "demo-discuss",
        "role": "planner",
        "step": 2,
        "round": null,
        "half": null,
        "label": "discuss",
        "started_at": "2026-12-25T12:26:08+00:00",
        "state": "ended"
       },
       {
        "key": "work",
        "kind": "claude",
        "sid": "demo-work",
        "role": "worker",
        "step": 3,
        "round": null,
        "half": null,
        "label": "work",
        "started_at": "2026-12-25T12:26:08+00:00",
        "state": "ended"
       },
       {
        "key": "r1-review",
        "kind": "reviewer",
        "sid": "demo-r1-review",
        "role": "reviewer",
        "step": 5,
        "round": 1,
        "half": "review",
        "label": "р1 · ревью",
        "started_at": "2026-12-25T12:46:08+00:00",
        "state": "ended"
       },
       {
        "key": "r1-fix",
        "kind": "claude",
        "sid": "demo-r1-fix",
        "role": "worker",
        "step": 5,
        "round": 1,
        "half": "fix",
        "label": "р1 · правки",
        "started_at": "2026-12-25T12:46:08+00:00",
        "state": "ended"
       },
       {
        "key": "r2-review",
        "kind": "reviewer",
        "sid": "demo-r2-review",
        "role": "reviewer",
        "step": 5,
        "round": 2,
        "half": "review",
        "label": "р2 · ревью",
        "started_at": "2026-12-25T13:06:08+00:00",
        "state": "working"
       }
      ],
      "rounds": [
       {
        "n": 1,
        "review": {
         "key": "r1-review",
         "state": "done"
        },
        "fix": {
         "key": "r1-fix",
         "state": "done"
        },
        "approved": false
       },
       {
        "n": 2,
        "review": {
         "key": "r2-review",
         "state": "run"
        },
        "fix": null,
        "approved": false
       }
      ]
     },
     "session_now": null,
     "pending": [],
     "needs": null,
     "action": null,
     "hold": null,
     "limit_hold": null,
     "activity": null,
     "waits_for": [],
     "serve": [],
     "ci": null,
     "ci_checks": {
      "sha": "003aa1b2c3d4e5",
      "started_at": "2026-12-25T13:14:08+00:00",
      "url": "https://github.com/example/demo/pull/58/checks",
      "jobs": [
       {
        "status": "success",
        "name": "build",
        "workflow": "CI",
        "event": "pull_request",
        "note": null,
        "started_at": "2026-12-25T13:14:08+00:00",
        "completed_at": "2026-12-25T13:20:08+00:00",
        "run_id": 1058,
        "url": "https://github.com/example/demo/actions/runs/1058"
       },
       {
        "status": "success",
        "name": "unit",
        "workflow": "CI",
        "event": "pull_request",
        "note": null,
        "started_at": "2026-12-25T13:14:08+00:00",
        "completed_at": "2026-12-25T13:20:08+00:00",
        "run_id": 1058,
        "url": "https://github.com/example/demo/actions/runs/1058"
       },
       {
        "status": "success",
        "name": "integration",
        "workflow": "CI",
        "event": "pull_request",
        "note": null,
        "started_at": "2026-12-25T13:14:08+00:00",
        "completed_at": "2026-12-25T13:20:08+00:00",
        "run_id": 1058,
        "url": "https://github.com/example/demo/actions/runs/1058"
       },
       {
        "status": "success",
        "name": "lint",
        "workflow": "CI",
        "event": "pull_request",
        "note": null,
        "started_at": "2026-12-25T13:14:08+00:00",
        "completed_at": "2026-12-25T13:20:08+00:00",
        "run_id": 1058,
        "url": "https://github.com/example/demo/actions/runs/1058"
       }
      ]
     },
     "step_scripts": [],
     "scripts_pending": false,
     "models": {},
     "reviewer_session": null,
     "depends_on": [],
     "state_at": "2026-12-25T12:26:08+00:00",
     "split_of": null,
     "split_into": [],
     "goal": null,
     "goal_round": null,
     "goal_info": null,
     "created_at": "2026-12-25T10:26:08+00:00",
     "updated_at": "2026-12-25T12:26:08+00:00",
     "active_at": "2026-12-25T12:26:08+00:00",
     "open_url": null,
     "launching": false,
     "review_lock": false,
     "amendments": 0,
     "amend_pending": 0,
     "wants_paths": [],
     "questions": [],
     "asks_paths": true
    },
    {
     "id": "cart-badge-count",
     "title": "Счётчик в значке корзины",
     "state": "new",
     "label": "в очереди",
     "kind": "task",
     "answer": null,
     "stage": 0,
     "skipped": [
      1,
      2,
      4
     ],
     "complexity": "complex",
     "pr": null,
     "pr_state": null,
     "pr_url": null,
     "rounds": 0,
     "max_rounds": 5,
     "allowed_paths": [],
     "tokens": 0,
     "cycles": {},
     "steps": [
      {
       "step": 0,
       "minutes": 3,
       "human_minutes": 0,
       "cycles": {}
      }
     ],
     "usage": {},
     "cost": 0,
     "session": null,
     "sessions": [],
     "session_steps": {
      "items": [],
      "rounds": []
     },
     "session_now": null,
     "pending": [],
     "needs": null,
     "action": null,
     "hold": null,
     "limit_hold": null,
     "activity": "Начнётся, когда освободится сессия: сейчас заняты 2 из 2.",
     "waits_for": [],
     "serve": [],
     "ci": null,
     "ci_checks": null,
     "step_scripts": [],
     "scripts_pending": false,
     "models": {},
     "reviewer_session": null,
     "depends_on": [],
     "state_at": "2026-12-25T13:25:08+00:00",
     "split_of": null,
     "split_into": [],
     "goal": null,
     "goal_round": null,
     "goal_info": null,
     "created_at": "2026-12-25T13:23:08+00:00",
     "updated_at": "2026-12-25T13:25:08+00:00",
     "active_at": "2026-12-25T13:25:08+00:00",
     "open_url": null,
     "launching": false,
     "review_lock": false,
     "amendments": 0,
     "amend_pending": 0,
     "wants_paths": [],
     "questions": [],
     "asks_paths": false
    },
    {
     "id": "search-index-rebuild",
     "title": "Пересборка поискового индекса",
     "state": "in_progress",
     "label": "реализация",
     "kind": "task",
     "answer": null,
     "stage": 3,
     "skipped": [
      2,
      4
     ],
     "complexity": "complex",
     "pr": 21,
     "pr_state": "open",
     "pr_url": "https://github.com/example/demo/pull/21",
     "rounds": 0,
     "max_rounds": 5,
     "allowed_paths": [],
     "tokens": 64000,
     "cycles": {},
     "steps": [
      {
       "step": 3,
       "minutes": 30,
       "human_minutes": 0,
       "cycles": {}
      }
     ],
     "usage": {
      "claude-sonnet-5-5": {
       "input": 12800,
       "output": 16000,
       "cache_read": 768000,
       "cache_write": 35200,
       "cache_write_1h": 35200,
       "cost": 0.2
      }
     },
     "cost": 0.2,
     "session": null,
     "sessions": [],
     "session_steps": {
      "items": [],
      "rounds": []
     },
     "session_now": null,
     "pending": [],
     "needs": null,
     "action": null,
     "hold": {
      "at": "2026-12-25T12:51:08+00:00",
      "reason": "manual"
     },
     "limit_hold": null,
     "activity": "Очередь продолжит её с того же места.",
     "waits_for": [],
     "serve": [],
     "ci": null,
     "ci_checks": null,
     "step_scripts": [],
     "scripts_pending": false,
     "models": {},
     "reviewer_session": null,
     "depends_on": [],
     "state_at": "2026-12-25T12:46:08+00:00",
     "split_of": null,
     "split_into": [],
     "goal": null,
     "goal_round": null,
     "goal_info": null,
     "created_at": "2026-12-25T11:26:08+00:00",
     "updated_at": "2026-12-25T12:46:08+00:00",
     "active_at": "2026-12-25T12:46:08+00:00",
     "open_url": null,
     "launching": false,
     "review_lock": false,
     "amendments": 0,
     "amend_pending": 1,
     "wants_paths": [],
     "questions": [],
     "asks_paths": false
    },
    {
     "id": "webhook-retries",
     "title": "Пройти со мной политику повторов вебхуков",
     "state": "discussing",
     "label": "обсуждение идеи",
     "kind": "task",
     "answer": null,
     "stage": 2,
     "skipped": [
      1,
      3,
      4,
      5,
      6,
      7
     ],
     "complexity": "complex",
     "pr": null,
     "pr_state": null,
     "pr_url": null,
     "rounds": 0,
     "max_rounds": 5,
     "allowed_paths": [],
     "tokens": 0,
     "cycles": {},
     "steps": [
      {
       "step": 2,
       "minutes": 7,
       "human_minutes": 0,
       "cycles": {}
      }
     ],
     "usage": {},
     "cost": 0,
     "session": {
      "role": "worker",
      "id": "demo-worker",
      "state": "working",
      "waiting": false
     },
     "sessions": [],
     "session_steps": {
      "items": [],
      "rounds": []
     },
     "session_now": {
      "role": "worker",
      "label": "Реализация"
     },
     "pending": [],
     "needs": null,
     "action": null,
     "hold": null,
     "limit_hold": null,
     "activity": "Сессия с вами: последний ответ 2 мин назад.",
     "waits_for": [],
     "serve": [],
     "ci": null,
     "ci_checks": null,
     "step_scripts": [],
     "scripts_pending": false,
     "models": {},
     "reviewer_session": null,
     "depends_on": [],
     "state_at": "2026-12-25T13:21:08+00:00",
     "split_of": null,
     "split_into": [],
     "goal": null,
     "goal_round": null,
     "goal_info": null,
     "created_at": "2026-12-25T13:11:08+00:00",
     "updated_at": "2026-12-25T13:21:08+00:00",
     "active_at": "2026-12-25T13:25:08+00:00",
     "open_url": null,
     "launching": false,
     "review_lock": false,
     "amendments": 0,
     "amend_pending": 0,
     "wants_paths": [],
     "questions": [],
     "asks_paths": false
    },
    {
     "id": "money-format",
     "title": "Формат денежных сумм",
     "state": "merged",
     "label": "смержено",
     "kind": "task",
     "answer": null,
     "stage": 7,
     "skipped": [
      2,
      4,
      6
     ],
     "complexity": "complex",
     "pr": 41,
     "pr_state": "merged",
     "pr_url": "https://github.com/example/demo/pull/41",
     "rounds": 1,
     "max_rounds": 5,
     "allowed_paths": [],
     "tokens": 58000,
     "cycles": {},
     "steps": [
      {
       "step": 7,
       "minutes": 112,
       "human_minutes": 0,
       "cycles": {}
      }
     ],
     "usage": {
      "claude-sonnet-5-5": {
       "input": 11600,
       "output": 14500,
       "cache_read": 696000,
       "cache_write": 31900,
       "cache_write_1h": 31900,
       "cost": 0.17
      }
     },
     "cost": 0.17,
     "session": null,
     "sessions": [],
     "session_steps": {
      "items": [],
      "rounds": []
     },
     "session_now": null,
     "pending": [],
     "needs": null,
     "action": null,
     "hold": null,
     "limit_hold": null,
     "activity": null,
     "waits_for": [],
     "serve": [],
     "ci": null,
     "ci_checks": null,
     "step_scripts": [],
     "scripts_pending": false,
     "models": {},
     "reviewer_session": null,
     "depends_on": [],
     "state_at": "2026-12-25T03:26:08+00:00",
     "split_of": null,
     "split_into": [],
     "goal": null,
     "goal_round": null,
     "goal_info": null,
     "created_at": "2026-12-24T22:26:08+00:00",
     "updated_at": "2026-12-25T03:26:08+00:00",
     "active_at": "2026-12-25T08:26:08+00:00",
     "open_url": null,
     "launching": false,
     "review_lock": false,
     "amendments": 0,
     "amend_pending": 0,
     "wants_paths": [],
     "questions": [],
     "asks_paths": false
    },
    {
     "id": "legacy-coupons",
     "title": "Перенос старых купонов",
     "state": "cancelled",
     "label": "снята",
     "kind": "task",
     "answer": null,
     "stage": 3,
     "skipped": [
      2,
      4
     ],
     "complexity": "complex",
     "pr": 39,
     "pr_state": "closed",
     "pr_url": "https://github.com/example/demo/pull/39",
     "rounds": 0,
     "max_rounds": 5,
     "allowed_paths": [],
     "tokens": 22000,
     "cycles": {},
     "steps": [
      {
       "step": 3,
       "minutes": 2000,
       "human_minutes": 0,
       "cycles": {}
      }
     ],
     "usage": {
      "claude-sonnet-5-5": {
       "input": 4400,
       "output": 5500,
       "cache_read": 264000,
       "cache_write": 12100,
       "cache_write_1h": 12100,
       "cost": 0.06
      }
     },
     "cost": 0.06,
     "session": null,
     "sessions": [],
     "session_steps": {
      "items": [],
      "rounds": []
     },
     "session_now": null,
     "pending": [],
     "needs": null,
     "action": null,
     "hold": null,
     "limit_hold": null,
     "activity": "Сессии остановлены, PR #39 закрыт.",
     "waits_for": [],
     "serve": [],
     "ci": null,
     "ci_checks": null,
     "step_scripts": [],
     "scripts_pending": false,
     "models": {},
     "reviewer_session": null,
     "depends_on": [],
     "state_at": "2026-12-24T12:26:08+00:00",
     "split_of": null,
     "split_into": [],
     "goal": null,
     "goal_round": null,
     "goal_info": null,
     "created_at": "2026-12-24T04:06:08+00:00",
     "updated_at": "2026-12-25T02:20:08+00:00",
     "active_at": "2026-12-25T02:20:08+00:00",
     "open_url": null,
     "launching": false,
     "review_lock": false,
     "amendments": 0,
     "amend_pending": 0,
     "wants_paths": [],
     "questions": [],
     "asks_paths": false
    },
    {
     "id": "checkout-db-index",
     "title": "Индекс заказов по корзине",
     "state": "new",
     "label": "в очереди",
     "kind": "task",
     "answer": null,
     "stage": 0,
     "skipped": [],
     "complexity": "complex",
     "pr": null,
     "pr_state": null,
     "pr_url": null,
     "rounds": 0,
     "max_rounds": 5,
     "allowed_paths": [],
     "tokens": 0,
     "cycles": {},
     "steps": [
      {
       "step": 0,
       "minutes": 8,
       "human_minutes": 0,
       "cycles": {}
      }
     ],
     "usage": {},
     "cost": 0,
     "session": null,
     "sessions": [],
     "session_steps": {
      "items": [],
      "rounds": []
     },
     "session_now": null,
     "pending": [],
     "needs": null,
     "action": null,
     "hold": null,
     "limit_hold": null,
     "activity": null,
     "waits_for": [
      "cache-cart-totals"
     ],
     "serve": [],
     "ci": null,
     "ci_checks": null,
     "step_scripts": [],
     "scripts_pending": false,
     "models": {},
     "reviewer_session": null,
     "depends_on": [
      "cache-cart-totals"
     ],
     "state_at": "2026-12-25T13:24:08+00:00",
     "split_of": null,
     "split_into": [],
     "goal": null,
     "goal_round": null,
     "goal_info": null,
     "created_at": "2026-12-25T13:18:08+00:00",
     "updated_at": "2026-12-25T13:24:08+00:00",
     "active_at": "2026-12-25T13:24:08+00:00",
     "open_url": null,
     "launching": false,
     "review_lock": false,
     "amendments": 0,
     "amend_pending": 0,
     "wants_paths": [],
     "questions": [],
     "asks_paths": false
    },
    {
     "id": "api-docs-pagination",
     "title": "Документация пагинации",
     "state": "new",
     "label": "в очереди",
     "kind": "task",
     "answer": null,
     "stage": 0,
     "skipped": [],
     "complexity": "complex",
     "pr": null,
     "pr_state": null,
     "pr_url": null,
     "rounds": 0,
     "max_rounds": 5,
     "allowed_paths": [],
     "tokens": 0,
     "cycles": {},
     "steps": [
      {
       "step": 0,
       "minutes": 7,
       "human_minutes": 0,
       "cycles": {}
      }
     ],
     "usage": {},
     "cost": 0,
     "session": null,
     "sessions": [],
     "session_steps": {
      "items": [],
      "rounds": []
     },
     "session_now": null,
     "pending": [],
     "needs": null,
     "action": null,
     "hold": null,
     "limit_hold": null,
     "activity": null,
     "waits_for": [
      "api-pagination-fix"
     ],
     "serve": [],
     "ci": null,
     "ci_checks": null,
     "step_scripts": [],
     "scripts_pending": false,
     "models": {},
     "reviewer_session": null,
     "depends_on": [
      "api-pagination-fix"
     ],
     "state_at": "2026-12-25T13:24:08+00:00",
     "split_of": null,
     "split_into": [],
     "goal": null,
     "goal_round": null,
     "goal_info": null,
     "created_at": "2026-12-25T13:19:08+00:00",
     "updated_at": "2026-12-25T13:24:08+00:00",
     "active_at": "2026-12-25T13:24:08+00:00",
     "open_url": null,
     "launching": false,
     "review_lock": false,
     "amendments": 0,
     "amend_pending": 0,
     "wants_paths": [],
     "questions": [],
     "asks_paths": false
    },
    {
     "id": "refund-webhook",
     "title": "Вебхук возвратов",
     "state": "new",
     "label": "в очереди",
     "kind": "task",
     "answer": null,
     "stage": 0,
     "skipped": [],
     "complexity": "complex",
     "pr": null,
     "pr_state": null,
     "pr_url": null,
     "rounds": 0,
     "max_rounds": 5,
     "allowed_paths": [],
     "tokens": 0,
     "cycles": {},
     "steps": [
      {
       "step": 0,
       "minutes": 6,
       "human_minutes": 0,
       "cycles": {}
      }
     ],
     "usage": {},
     "cost": 0,
     "session": null,
     "sessions": [],
     "session_steps": {
      "items": [],
      "rounds": []
     },
     "session_now": null,
     "pending": [],
     "needs": null,
     "action": null,
     "hold": null,
     "limit_hold": null,
     "activity": null,
     "waits_for": [
      "login-rate-limit"
     ],
     "serve": [],
     "ci": null,
     "ci_checks": null,
     "step_scripts": [],
     "scripts_pending": false,
     "models": {},
     "reviewer_session": null,
     "depends_on": [
      "login-rate-limit"
     ],
     "state_at": "2026-12-25T13:24:08+00:00",
     "split_of": null,
     "split_into": [],
     "goal": null,
     "goal_round": null,
     "goal_info": null,
     "created_at": "2026-12-25T13:20:08+00:00",
     "updated_at": "2026-12-25T13:24:08+00:00",
     "active_at": "2026-12-25T13:24:08+00:00",
     "open_url": null,
     "launching": false,
     "review_lock": false,
     "amendments": 0,
     "amend_pending": 0,
     "wants_paths": [],
     "questions": [],
     "asks_paths": false
    },
    {
     "id": "changelog-page",
     "title": "Страница изменений",
     "state": "new",
     "label": "в очереди",
     "kind": "task",
     "answer": null,
     "stage": 0,
     "skipped": [],
     "complexity": "complex",
     "pr": null,
     "pr_state": null,
     "pr_url": null,
     "rounds": 0,
     "max_rounds": 5,
     "allowed_paths": [],
     "tokens": 0,
     "cycles": {},
     "steps": [
      {
       "step": 0,
       "minutes": 5,
       "human_minutes": 0,
       "cycles": {}
      }
     ],
     "usage": {},
     "cost": 0,
     "session": null,
     "sessions": [],
     "session_steps": {
      "items": [],
      "rounds": []
     },
     "session_now": null,
     "pending": [],
     "needs": null,
     "action": null,
     "hold": null,
     "limit_hold": null,
     "activity": null,
     "waits_for": [
      "search-index-rebuild"
     ],
     "serve": [],
     "ci": null,
     "ci_checks": null,
     "step_scripts": [],
     "scripts_pending": false,
     "models": {},
     "reviewer_session": null,
     "depends_on": [
      "search-index-rebuild"
     ],
     "state_at": "2026-12-25T13:25:08+00:00",
     "split_of": null,
     "split_into": [],
     "goal": null,
     "goal_round": null,
     "goal_info": null,
     "created_at": "2026-12-25T13:21:08+00:00",
     "updated_at": "2026-12-25T13:25:08+00:00",
     "active_at": "2026-12-25T13:25:08+00:00",
     "open_url": null,
     "launching": false,
     "review_lock": false,
     "amendments": 0,
     "amend_pending": 0,
     "wants_paths": [],
     "questions": [],
     "asks_paths": false
    }
   ],
   "events": [
    {
     "at": "2026-12-25T13:25:08+00:00",
     "kind": "state",
     "task": "cart-badge-count",
     "text": "cart-badge-count: в очереди"
    },
    {
     "at": "2026-12-25T13:25:08+00:00",
     "kind": "state",
     "task": "changelog-page",
     "text": "changelog-page: в очереди"
    },
    {
     "at": "2026-12-25T13:24:08+00:00",
     "kind": "state",
     "task": "checkout-db-index",
     "text": "checkout-db-index: в очереди"
    },
    {
     "at": "2026-12-25T13:24:08+00:00",
     "kind": "state",
     "task": "api-docs-pagination",
     "text": "api-docs-pagination: в очереди"
    },
    {
     "at": "2026-12-25T13:24:08+00:00",
     "kind": "state",
     "task": "refund-webhook",
     "text": "refund-webhook: в очереди"
    },
    {
     "at": "2026-12-25T13:21:08+00:00",
     "kind": "state",
     "task": "webhook-retries",
     "text": "webhook-retries: обсуждение идеи"
    },
    {
     "at": "2026-12-25T13:18:08+00:00",
     "kind": "state",
     "task": "cart-export-xlsx",
     "text": "cart-export-xlsx: в очереди"
    },
    {
     "at": "2026-12-25T13:11:08+00:00",
     "kind": "state",
     "task": "cache-cart-totals",
     "text": "cache-cart-totals: реализация"
    },
    {
     "at": "2026-12-25T12:56:08+00:00",
     "kind": "state",
     "task": "csv-export",
     "text": "csv-export: обсуждение плана"
    },
    {
     "at": "2026-12-25T12:46:08+00:00",
     "kind": "state",
     "task": "search-index-rebuild",
     "text": "search-index-rebuild: реализация"
    },
    {
     "at": "2026-12-25T12:26:08+00:00",
     "kind": "state",
     "task": "api-pagination-fix",
     "text": "api-pagination-fix: ревью"
    },
    {
     "at": "2026-12-25T12:00:08+00:00",
     "kind": "state",
     "task": "login-rate-limit",
     "text": "login-rate-limit: нужен человек"
    },
    {
     "at": "2026-12-25T04:33:08+00:00",
     "kind": "state",
     "task": "funnel-dashboard",
     "text": "funnel-dashboard: цель: идёт круг задач"
    },
    {
     "at": "2026-12-25T03:26:08+00:00",
     "kind": "state",
     "task": "money-format",
     "text": "money-format: смержено"
    },
    {
     "at": "2026-12-24T16:00:00+00:00",
     "kind": "plan_ready",
     "task": null,
     "text": "funnel-dashboard: the plan is ready for discussion"
    },
    {
     "at": "2026-12-24T12:26:08+00:00",
     "kind": "state",
     "task": "legacy-coupons",
     "text": "legacy-coupons: снята"
    },
    {
     "at": "2026-12-22T21:00:00+00:00",
     "kind": "after_merge_failed",
     "task": null,
     "text": "funnel-dashboard: after_merge failed — npm run build (exit 1)"
    }
   ],
   "now": "2026-12-25T13:26:08+00:00",
   "stats": null
  }
 ]
} satisfies PanelState as PanelState;
