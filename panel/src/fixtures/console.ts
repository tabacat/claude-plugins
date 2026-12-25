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
   "key": "analytics",
   "name": "analytics",
   "root": "~/projects/analytics",
   "sessions_loading": false,
   "version": "0.0.0",
   "lang": "ru",
   "repo": "analytics",
   "repo_url": "https://github.com/example/analytics",
   "base": "main",
   "cd": null,
   "paused": null,
   "review_hold": null,
   "review_lock": false,
   "concurrency": 2,
   "can_design": true,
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
     "state": "goal_working",
     "label": "цель: решает, что дальше",
     "kind": "goal",
     "answer": null,
     "stage": 1,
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
       "minutes": 800,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 1,
       "minutes": 800,
       "human_minutes": 0,
       "cycles": {}
      }
     ],
     "usage": {},
     "cost": 0,
     "session": {
      "role": "planner",
      "id": "c-funnel-dashboard-round2",
      "state": "working",
      "waiting": false
     },
     "sessions": [
      {
       "id": "c-funnel-dashboard-round1",
       "role": "planner",
       "n": 1,
       "started_at": "2026-12-24T12:26:08+00:00",
       "state": "ended",
       "model": "claude-sonnet-5-5",
       "context": 18,
       "cost": 0.09,
       "tokens": 48000
      },
      {
       "id": "c-funnel-dashboard-round2",
       "role": "planner",
       "n": 2,
       "started_at": "2026-12-25T13:20:08+00:00",
       "state": "working",
       "model": "claude-sonnet-5-5",
       "context": 41,
       "cost": 0.89,
       "tokens": 211000
      }
     ],
     "session_steps": {
      "items": [
       {
        "key": "round1",
        "kind": "claude",
        "sid": "c-funnel-dashboard-round1",
        "role": "planner",
        "step": 1,
        "round": null,
        "half": null,
        "label": "План",
        "started_at": "2026-12-24T12:26:08+00:00",
        "state": "ended"
       },
       {
        "key": "round2",
        "kind": "claude",
        "sid": "c-funnel-dashboard-round2",
        "role": "planner",
        "step": 1,
        "round": null,
        "half": null,
        "label": "План 2",
        "started_at": "2026-12-25T13:20:08+00:00",
        "state": "working"
       }
      ],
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
      "round": 2,
      "max": 10,
      "tasks": 3,
      "finished": 3,
      "text": "круг 2 закончен — сессия цели решает, что дальше",
      "log": [
       {
        "round": 1,
        "summary": "Собрать события воронки в витрину.",
        "tasks": [
         "funnel-events",
         "funnel-mart",
         "funnel-tests"
        ]
       }
      ]
     },
     "created_at": "2026-12-24T10:46:08+00:00",
     "updated_at": "2026-12-25T04:33:08+00:00",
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
     "at": "2026-12-25T04:33:08+00:00",
     "kind": "state",
     "task": "funnel-dashboard",
     "text": "funnel-dashboard: цель: решает, что дальше"
    },
    {
     "at": "2026-12-24T16:00:00+00:00",
     "kind": "plan_ready",
     "task": null,
     "text": "funnel-dashboard: the plan is ready for discussion"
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
  },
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
   "concurrency": 3,
   "can_design": false,
   "monitor_pid": 4242,
   "tick_error": null,
   "usage": {},
   "cost": 0,
   "unpriced": [],
   "coordinator": null,
   "tasks": [
    {
     "id": "cache-cart-totals",
     "title": "Кешировать итоги корзины",
     "state": "in_progress",
     "label": "реализация",
     "kind": "task",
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
       "minutes": 11,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 1,
       "minutes": 11,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 2,
       "minutes": 11,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 3,
       "minutes": 11,
       "human_minutes": 0,
       "cycles": {}
      }
     ],
     "usage": {},
     "cost": 0,
     "session": {
      "role": "worker",
      "id": "c-cache-cart-totals-work",
      "state": "working",
      "waiting": false
     },
     "sessions": [
      {
       "id": "c-cache-cart-totals-plan",
       "role": "planner",
       "n": 1,
       "started_at": "2026-12-25T12:42:08+00:00",
       "state": "ended",
       "model": "claude-sonnet-5-5",
       "context": 18,
       "cost": 0.09,
       "tokens": 48000
      },
      {
       "id": "c-cache-cart-totals-work",
       "role": "worker",
       "n": 2,
       "started_at": "2026-12-25T12:56:08+00:00",
       "state": "working",
       "model": "claude-sonnet-5-5",
       "context": 41,
       "cost": 0.89,
       "tokens": 211000
      }
     ],
     "session_steps": {
      "items": [
       {
        "key": "plan",
        "kind": "claude",
        "sid": "c-cache-cart-totals-plan",
        "role": "planner",
        "step": 1,
        "round": null,
        "half": null,
        "label": "План",
        "started_at": "2026-12-25T12:42:08+00:00",
        "state": "ended"
       },
       {
        "key": "work",
        "kind": "claude",
        "sid": "c-cache-cart-totals-work",
        "role": "worker",
        "step": 3,
        "round": null,
        "half": null,
        "label": "Реализация",
        "started_at": "2026-12-25T12:56:08+00:00",
        "state": "working"
       }
      ],
      "rounds": []
     },
     "session_now": null,
     "pending": [],
     "needs": null,
     "action": null,
     "hold": null,
     "limit_hold": null,
     "activity": "Пишет тесты для totals_cache.py",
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
     "goal": null,
     "goal_round": null,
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
     "id": "push-settings",
     "title": "Настройки push-уведомлений",
     "state": "planning",
     "label": "планирование",
     "kind": "task",
     "answer": null,
     "stage": 1,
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
       "minutes": 15,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 1,
       "minutes": 15,
       "human_minutes": 0,
       "cycles": {}
      }
     ],
     "usage": {},
     "cost": 0,
     "session": {
      "role": "planner",
      "id": "c-push-settings-plan",
      "state": "waiting",
      "waiting": true
     },
     "sessions": [
      {
       "id": "c-push-settings-plan",
       "role": "planner",
       "n": 1,
       "started_at": "2026-12-25T12:58:08+00:00",
       "state": "ended",
       "model": "claude-sonnet-5-5",
       "context": 41,
       "cost": 0.89,
       "tokens": 211000
      }
     ],
     "session_steps": {
      "items": [
       {
        "key": "plan",
        "kind": "claude",
        "sid": "c-push-settings-plan",
        "role": "planner",
        "step": 1,
        "round": null,
        "half": null,
        "label": "План",
        "started_at": "2026-12-25T12:58:08+00:00",
        "state": "waiting"
       }
      ],
      "rounds": []
     },
     "session_now": null,
     "pending": [],
     "needs": "вопрос планировщика: какие события слать по умолчанию?",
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
     "state_at": "2026-12-25T13:16:08+00:00",
     "split_of": null,
     "split_into": [],
     "goal": null,
     "goal_round": null,
     "goal_info": null,
     "created_at": "2026-12-25T12:56:08+00:00",
     "updated_at": "2026-12-25T13:16:08+00:00",
     "active_at": "2026-12-25T13:25:08+00:00",
     "open_url": null,
     "launching": false,
     "review_lock": false,
     "amendments": 0,
     "amend_pending": 0,
     "wants_paths": [],
     "questions": [
      "Какие события слать по умолчанию?"
     ],
     "asks_paths": false
    },
    {
     "id": "dark-mode",
     "title": "Тёмная тема настроек",
     "state": "in_progress",
     "label": "реализация",
     "kind": "task",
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
       "minutes": 13,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 1,
       "minutes": 13,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 2,
       "minutes": 13,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 3,
       "minutes": 13,
       "human_minutes": 0,
       "cycles": {}
      }
     ],
     "usage": {},
     "cost": 0,
     "session": {
      "role": "worker",
      "id": "c-dark-mode-work",
      "state": "idle",
      "waiting": false
     },
     "sessions": [
      {
       "id": "c-dark-mode-plan",
       "role": "planner",
       "n": 1,
       "started_at": "2026-12-25T12:32:08+00:00",
       "state": "ended",
       "model": "claude-sonnet-5-5",
       "context": 18,
       "cost": 0.09,
       "tokens": 48000
      },
      {
       "id": "c-dark-mode-work",
       "role": "worker",
       "n": 2,
       "started_at": "2026-12-25T13:06:08+00:00",
       "state": "ended",
       "model": "claude-sonnet-5-5",
       "context": 41,
       "cost": 0.89,
       "tokens": 211000
      }
     ],
     "session_steps": {
      "items": [
       {
        "key": "plan",
        "kind": "claude",
        "sid": "c-dark-mode-plan",
        "role": "planner",
        "step": 1,
        "round": null,
        "half": null,
        "label": "План",
        "started_at": "2026-12-25T12:32:08+00:00",
        "state": "ended"
       },
       {
        "key": "work",
        "kind": "claude",
        "sid": "c-dark-mode-work",
        "role": "worker",
        "step": 3,
        "round": null,
        "half": null,
        "label": "Реализация",
        "started_at": "2026-12-25T13:06:08+00:00",
        "state": "idle"
       }
      ],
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
     "state_at": "2026-12-25T13:08:08+00:00",
     "split_of": null,
     "split_into": [],
     "goal": null,
     "goal_round": null,
     "goal_info": null,
     "created_at": "2026-12-25T12:31:08+00:00",
     "updated_at": "2026-12-25T13:08:08+00:00",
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
     "id": "search-suggest",
     "title": "Подсказки в поиске товаров",
     "state": "in_progress",
     "label": "реализация",
     "kind": "task",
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
       "minutes": 8,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 1,
       "minutes": 8,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 2,
       "minutes": 8,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 3,
       "minutes": 8,
       "human_minutes": 0,
       "cycles": {}
      }
     ],
     "usage": {},
     "cost": 0,
     "session": {
      "role": "worker",
      "id": "opencode-5e1a2b3c",
      "state": "waiting",
      "waiting": true
     },
     "sessions": [
      {
       "id": "c-search-suggest-plan",
       "role": "planner",
       "n": 1,
       "started_at": "2026-12-25T12:52:08+00:00",
       "state": "ended",
       "model": "claude-sonnet-5-5",
       "context": 18,
       "cost": 0.09,
       "tokens": 48000
      },
      {
       "id": "opencode-5e1a2b3c",
       "role": "worker",
       "n": 2,
       "started_at": "2026-12-25T13:14:08+00:00",
       "state": "ended",
       "model": "deepseek-v4 · opencode",
       "context": 41,
       "cost": 0.89,
       "tokens": 211000,
       "chat": true
      }
     ],
     "session_steps": {
      "items": [
       {
        "key": "plan",
        "kind": "claude",
        "sid": "c-search-suggest-plan",
        "role": "planner",
        "step": 1,
        "round": null,
        "half": null,
        "label": "План",
        "started_at": "2026-12-25T12:52:08+00:00",
        "state": "ended"
       },
       {
        "key": "work",
        "kind": "claude",
        "sid": "opencode-5e1a2b3c",
        "role": "worker",
        "step": 3,
        "round": null,
        "half": null,
        "label": "Реализация",
        "started_at": "2026-12-25T13:14:08+00:00",
        "state": "waiting",
        "chat": true
       }
      ],
      "rounds": []
     },
     "session_now": null,
     "pending": [],
     "needs": "вопрос исполнителя: как сортировать подсказки?",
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
     "state_at": "2026-12-25T13:15:08+00:00",
     "split_of": null,
     "split_into": [],
     "goal": null,
     "goal_round": null,
     "goal_info": null,
     "created_at": "2026-12-25T12:51:08+00:00",
     "updated_at": "2026-12-25T13:15:08+00:00",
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
     "state": "in_progress",
     "label": "реализация",
     "kind": "task",
     "answer": null,
     "stage": 3,
     "skipped": [],
     "complexity": "complex",
     "pr": 56,
     "pr_state": "open",
     "pr_url": "https://github.com/example/demo/pull/56",
     "rounds": 0,
     "max_rounds": 5,
     "allowed_paths": [],
     "tokens": 0,
     "cycles": {},
     "steps": [
      {
       "step": 0,
       "minutes": 22,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 1,
       "minutes": 22,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 2,
       "minutes": 22,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 3,
       "minutes": 22,
       "human_minutes": 0,
       "cycles": {}
      }
     ],
     "usage": {},
     "cost": 0,
     "session": {
      "role": "worker",
      "id": "c-csv-export-work",
      "state": "working",
      "waiting": false
     },
     "sessions": [
      {
       "id": "c-csv-export-plan",
       "role": "planner",
       "n": 1,
       "started_at": "2026-12-25T11:58:08+00:00",
       "state": "ended",
       "model": "claude-sonnet-5-5",
       "context": 18,
       "cost": 0.09,
       "tokens": 48000
      },
      {
       "id": "c-csv-export-work",
       "role": "worker",
       "n": 2,
       "started_at": "2026-12-25T12:46:08+00:00",
       "state": "working",
       "model": "claude-sonnet-5-5",
       "context": 41,
       "cost": 0.89,
       "tokens": 211000
      }
     ],
     "session_steps": {
      "items": [
       {
        "key": "plan",
        "kind": "claude",
        "sid": "c-csv-export-plan",
        "role": "planner",
        "step": 1,
        "round": null,
        "half": null,
        "label": "План",
        "started_at": "2026-12-25T11:58:08+00:00",
        "state": "ended"
       },
       {
        "key": "work",
        "kind": "claude",
        "sid": "c-csv-export-work",
        "role": "worker",
        "step": 3,
        "round": null,
        "half": null,
        "label": "Реализация",
        "started_at": "2026-12-25T12:46:08+00:00",
        "state": "working"
       }
      ],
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
     "state_at": "2026-12-25T12:56:08+00:00",
     "split_of": null,
     "split_into": [],
     "goal": null,
     "goal_round": null,
     "goal_info": null,
     "created_at": "2026-12-25T11:56:08+00:00",
     "updated_at": "2026-12-25T12:56:08+00:00",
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
     "tokens": 0,
     "cycles": {},
     "steps": [
      {
       "step": 0,
       "minutes": 30,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 1,
       "minutes": 30,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 2,
       "minutes": 30,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 3,
       "minutes": 30,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 4,
       "minutes": 30,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 5,
       "minutes": 30,
       "human_minutes": 0,
       "cycles": {}
      }
     ],
     "usage": {},
     "cost": 0,
     "session": null,
     "sessions": [
      {
       "id": "c-api-pagination-fix-plan",
       "role": "planner",
       "n": 1,
       "started_at": "2026-12-25T10:28:08+00:00",
       "state": "ended",
       "model": "claude-sonnet-5-5",
       "context": 23,
       "cost": 0.89,
       "tokens": 211000
      },
      {
       "id": "c-api-pagination-fix-work",
       "role": "worker",
       "n": 2,
       "started_at": "2026-12-25T10:56:08+00:00",
       "state": "ended",
       "model": "claude-sonnet-5-5",
       "context": 23,
       "cost": 0.89,
       "tokens": 211000
      },
      {
       "id": "c-api-pagination-fix-r1-review",
       "role": "reviewer",
       "n": 3,
       "started_at": "2026-12-25T11:36:08+00:00",
       "state": "ended",
       "model": "deepseek-v4 · opencode"
      },
      {
       "id": "c-api-pagination-fix-r1-fix",
       "role": "worker",
       "n": 4,
       "started_at": "2026-12-25T11:56:08+00:00",
       "state": "ended",
       "model": "claude-sonnet-5-5",
       "context": 23,
       "cost": 0.89,
       "tokens": 211000
      },
      {
       "id": "c-api-pagination-fix-r2-review",
       "role": "reviewer",
       "n": 5,
       "started_at": "2026-12-25T13:14:08+00:00",
       "state": "working",
       "model": "deepseek-v4 · opencode"
      }
     ],
     "session_steps": {
      "items": [
       {
        "key": "plan",
        "kind": "claude",
        "sid": "c-api-pagination-fix-plan",
        "role": "planner",
        "step": 1,
        "round": null,
        "half": null,
        "label": "План",
        "started_at": "2026-12-25T10:28:08+00:00",
        "state": "ended"
       },
       {
        "key": "work",
        "kind": "claude",
        "sid": "c-api-pagination-fix-work",
        "role": "worker",
        "step": 3,
        "round": null,
        "half": null,
        "label": "Реализация",
        "started_at": "2026-12-25T10:56:08+00:00",
        "state": "ended"
       },
       {
        "key": "r1-review",
        "kind": "reviewer",
        "sid": "c-api-pagination-fix-r1-review",
        "role": "reviewer",
        "step": 5,
        "round": 1,
        "half": "review",
        "label": "р1 · ревью",
        "started_at": "2026-12-25T11:36:08+00:00",
        "state": "ended"
       },
       {
        "key": "r1-fix",
        "kind": "claude",
        "sid": "c-api-pagination-fix-r1-fix",
        "role": "worker",
        "step": 5,
        "round": 1,
        "half": "fix",
        "label": "р1 · правки",
        "started_at": "2026-12-25T11:56:08+00:00",
        "state": "ended"
       },
       {
        "key": "r2-review",
        "kind": "reviewer",
        "sid": "c-api-pagination-fix-r2-review",
        "role": "reviewer",
        "step": 5,
        "round": 2,
        "half": "review",
        "label": "р2 · ревью",
        "started_at": "2026-12-25T13:14:08+00:00",
        "state": "working"
       }
      ],
      "rounds": []
     },
     "session_now": {
      "role": "reviewer",
      "label": "р2 · ревью"
     },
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
     "asks_paths": false
    },
    {
     "id": "orders-index",
     "title": "Индекс заказов по дате",
     "state": "merged",
     "label": "смержено",
     "kind": "task",
     "answer": null,
     "stage": 7,
     "skipped": [],
     "complexity": "complex",
     "pr": 55,
     "pr_state": "merged",
     "pr_url": "https://github.com/example/demo/pull/55",
     "rounds": 1,
     "max_rounds": 5,
     "allowed_paths": [],
     "tokens": 0,
     "cycles": {},
     "steps": [
      {
       "step": 0,
       "minutes": 112,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 1,
       "minutes": 112,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 2,
       "minutes": 112,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 3,
       "minutes": 112,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 4,
       "minutes": 112,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 5,
       "minutes": 112,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 6,
       "minutes": 112,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 7,
       "minutes": 112,
       "human_minutes": 0,
       "cycles": {}
      }
     ],
     "usage": {},
     "cost": 0,
     "session": null,
     "sessions": [
      {
       "id": "c-orders-index-plan",
       "role": "planner",
       "n": 1,
       "started_at": "2026-12-24T22:36:08+00:00",
       "state": "ended",
       "model": "claude-sonnet-5-5",
       "context": 18,
       "cost": 0.09,
       "tokens": 48000
      },
      {
       "id": "c-orders-index-work",
       "role": "worker",
       "n": 2,
       "started_at": "2026-12-25T00:06:08+00:00",
       "state": "ended",
       "model": "claude-sonnet-5-5",
       "context": 41,
       "cost": 0.89,
       "tokens": 211000
      },
      {
       "id": "c-orders-index-r1-review",
       "role": "reviewer",
       "n": 3,
       "started_at": "2026-12-25T01:46:08+00:00",
       "state": "ended",
       "model": "deepseek-v4 · opencode"
      }
     ],
     "session_steps": {
      "items": [
       {
        "key": "plan",
        "kind": "claude",
        "sid": "c-orders-index-plan",
        "role": "planner",
        "step": 1,
        "round": null,
        "half": null,
        "label": "План",
        "started_at": "2026-12-24T22:36:08+00:00",
        "state": "ended"
       },
       {
        "key": "work",
        "kind": "claude",
        "sid": "c-orders-index-work",
        "role": "worker",
        "step": 3,
        "round": null,
        "half": null,
        "label": "Реализация",
        "started_at": "2026-12-25T00:06:08+00:00",
        "state": "ended"
       },
       {
        "key": "r1-review",
        "kind": "reviewer",
        "sid": "opencode-7b2c9d10",
        "role": "reviewer",
        "step": 5,
        "round": 1,
        "half": "review",
        "label": "р1 · ревью",
        "started_at": "2026-12-25T01:46:08+00:00",
        "state": "ended",
        "chat": true
       }
      ],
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
     "id": "login-rate-limit",
     "title": "Лимит попыток входа",
     "state": "needs_human",
     "label": "нужен человек",
     "kind": "task",
     "answer": null,
     "stage": 0,
     "skipped": [],
     "complexity": "complex",
     "pr": 57,
     "pr_state": "open",
     "pr_url": "https://github.com/example/demo/pull/57",
     "rounds": 1,
     "max_rounds": 5,
     "allowed_paths": [],
     "tokens": 0,
     "cycles": {},
     "steps": [
      {
       "step": 0,
       "minutes": 260,
       "human_minutes": 0,
       "cycles": {}
      }
     ],
     "usage": {},
     "cost": 0,
     "session": null,
     "sessions": [
      {
       "id": "c-login-rate-limit-plan",
       "role": "planner",
       "n": 1,
       "started_at": "2026-12-25T09:08:08+00:00",
       "state": "ended",
       "model": "claude-sonnet-5-5",
       "context": 18,
       "cost": 0.09,
       "tokens": 48000
      },
      {
       "id": "c-login-rate-limit-work",
       "role": "worker",
       "n": 2,
       "started_at": "2026-12-25T10:06:08+00:00",
       "state": "ended",
       "model": "claude-sonnet-5-5",
       "context": 18,
       "cost": 0.09,
       "tokens": 48000
      },
      {
       "id": "c-login-rate-limit-r1-review",
       "role": "reviewer",
       "n": 3,
       "started_at": "2026-12-25T10:56:08+00:00",
       "state": "ended",
       "model": "deepseek-v4 · opencode"
      },
      {
       "id": "c-login-rate-limit-r1-fix",
       "role": "worker",
       "n": 4,
       "started_at": "2026-12-25T11:26:08+00:00",
       "state": "ended",
       "model": "claude-sonnet-5-5",
       "context": 41,
       "cost": 0.89,
       "tokens": 211000
      }
     ],
     "session_steps": {
      "items": [
       {
        "key": "plan",
        "kind": "claude",
        "sid": "c-login-rate-limit-plan",
        "role": "planner",
        "step": 1,
        "round": null,
        "half": null,
        "label": "План",
        "started_at": "2026-12-25T09:08:08+00:00",
        "state": "ended"
       },
       {
        "key": "work",
        "kind": "claude",
        "sid": "c-login-rate-limit-work",
        "role": "worker",
        "step": 3,
        "round": null,
        "half": null,
        "label": "Реализация",
        "started_at": "2026-12-25T10:06:08+00:00",
        "state": "ended"
       },
       {
        "key": "r1-review",
        "kind": "reviewer",
        "sid": "c-login-rate-limit-r1-review",
        "role": "reviewer",
        "step": 5,
        "round": 1,
        "half": "review",
        "label": "р1 · ревью",
        "started_at": "2026-12-25T10:56:08+00:00",
        "state": "ended"
       },
       {
        "key": "r1-fix",
        "kind": "claude",
        "sid": "c-login-rate-limit-r1-fix",
        "role": "worker",
        "step": 5,
        "round": 1,
        "half": "fix",
        "label": "р1 · правки",
        "started_at": "2026-12-25T11:26:08+00:00",
        "state": "failed"
       }
      ],
      "rounds": []
     },
     "session_now": null,
     "pending": [],
     "needs": "CI падает на test_cart_totals — тест не из этой задачи.",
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
       "minutes": 10,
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
     "state_at": "2026-12-25T13:23:08+00:00",
     "split_of": null,
     "split_into": [],
     "goal": null,
     "goal_round": null,
     "goal_info": null,
     "created_at": "2026-12-25T13:16:08+00:00",
     "updated_at": "2026-12-25T13:23:08+00:00",
     "active_at": "2026-12-25T13:23:08+00:00",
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
     "at": "2026-12-25T13:23:08+00:00",
     "kind": "state",
     "task": "refund-webhook",
     "text": "refund-webhook: в очереди"
    },
    {
     "at": "2026-12-25T13:16:08+00:00",
     "kind": "state",
     "task": "push-settings",
     "text": "push-settings: планирование"
    },
    {
     "at": "2026-12-25T13:15:08+00:00",
     "kind": "state",
     "task": "search-suggest",
     "text": "search-suggest: реализация"
    },
    {
     "at": "2026-12-25T13:11:08+00:00",
     "kind": "state",
     "task": "cache-cart-totals",
     "text": "cache-cart-totals: реализация"
    },
    {
     "at": "2026-12-25T13:08:08+00:00",
     "kind": "state",
     "task": "dark-mode",
     "text": "dark-mode: реализация"
    },
    {
     "at": "2026-12-25T12:56:08+00:00",
     "kind": "state",
     "task": "csv-export",
     "text": "csv-export: реализация"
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
     "at": "2026-12-25T03:26:08+00:00",
     "kind": "state",
     "task": "orders-index",
     "text": "orders-index: смержено"
    },
    {
     "at": "2026-12-24T18:00:00+00:00",
     "kind": "needs_input",
     "task": null,
     "text": "cache-cart-totals: the planner waits for your answer"
    },
    {
     "at": "2026-12-22T15:00:00+00:00",
     "kind": "merged",
     "task": null,
     "text": "cache-cart-totals: merged into the base branch"
    }
   ],
   "now": "2026-12-25T13:26:08+00:00",
   "stats": null
  }
 ]
} satisfies PanelState as PanelState;
