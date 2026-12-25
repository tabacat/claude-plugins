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
 "project_groups": [
  {
   "id": "g0de00001",
   "name": "Магазин",
   "keys": [
    "shop-api",
    "billing-worker"
   ],
   "collapsed": false
  },
  {
   "id": "g0de00002",
   "name": "Внутреннее",
   "keys": [
    "design-tokens",
    "docs-site",
    "infra"
   ],
   "collapsed": true
  }
 ],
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
     },
     {
      "name": "CD",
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
     "activity": "круг 2 из 10: идут weekly-report, funnel-sql",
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
      "tasks": 5,
      "finished": 3,
      "text": "круг 2 из 10: идут задачи круга",
      "log": [
       {
        "round": 1,
        "summary": "Собрать события воронки в витрину: события, витрина, тесты.",
        "tasks": [
         "funnel-events",
         "funnel-mart",
         "funnel-tests"
        ],
        "at": "2026-12-24T12:26:08+00:00",
        "total": 3,
        "merged": 3,
        "running": 0,
        "human": 0,
        "dropped": 0
       },
       {
        "round": 2,
        "summary": "Недельный отчёт и SQL для дашборда.",
        "tasks": [
         "weekly-report",
         "funnel-sql"
        ],
        "at": "2026-12-24T20:46:08+00:00",
        "total": 2,
        "merged": 0,
        "running": 2,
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
     "id": "funnel-events",
     "title": "События воронки в хранилище",
     "state": "merged",
     "label": "смержено",
     "kind": "task",
     "answer": null,
     "stage": 7,
     "skipped": [],
     "complexity": "complex",
     "pr": 300,
     "pr_state": "merged",
     "pr_url": "https://github.com/example/demo/pull/300",
     "rounds": 1,
     "max_rounds": 5,
     "allowed_paths": [],
     "tokens": 0,
     "cycles": {},
     "steps": [
      {
       "step": 0,
       "minutes": 187,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 1,
       "minutes": 187,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 2,
       "minutes": 187,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 3,
       "minutes": 187,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 4,
       "minutes": 187,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 5,
       "minutes": 187,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 6,
       "minutes": 187,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 7,
       "minutes": 187,
       "human_minutes": 0,
       "cycles": {}
      }
     ],
     "usage": {},
     "cost": 0,
     "session": null,
     "sessions": [
      {
       "id": "c-funnel-events-plan",
       "role": "planner",
       "n": 1,
       "started_at": "2026-12-24T11:06:08+00:00",
       "state": "ended",
       "model": "claude-sonnet-5-5",
       "context": 18,
       "cost": 0.09,
       "tokens": 48000
      },
      {
       "id": "c-funnel-events-work",
       "role": "worker",
       "n": 2,
       "started_at": "2026-12-24T11:36:08+00:00",
       "state": "ended",
       "model": "claude-sonnet-5-5",
       "context": 18,
       "cost": 0.09,
       "tokens": 48000
      },
      {
       "id": "c-funnel-events-r1-review",
       "role": "reviewer",
       "n": 3,
       "started_at": "2026-12-24T13:26:08+00:00",
       "state": "ended",
       "model": "deepseek-v4 · opencode"
      },
      {
       "id": "c-funnel-events-r1-fix",
       "role": "worker",
       "n": 4,
       "started_at": "2026-12-24T13:41:08+00:00",
       "state": "ended",
       "model": "claude-sonnet-5-5",
       "context": 41,
       "cost": 0.89,
       "tokens": 211000
      },
      {
       "id": "c-funnel-events-r2-review",
       "role": "reviewer",
       "n": 5,
       "started_at": "2026-12-24T14:01:08+00:00",
       "state": "ended",
       "model": "deepseek-v4 · opencode"
      }
     ],
     "session_steps": {
      "items": [
       {
        "key": "plan",
        "kind": "claude",
        "sid": "c-funnel-events-plan",
        "role": "planner",
        "step": 1,
        "round": null,
        "half": null,
        "label": "План",
        "started_at": "2026-12-24T11:06:08+00:00",
        "state": "ended"
       },
       {
        "key": "work",
        "kind": "claude",
        "sid": "c-funnel-events-work",
        "role": "worker",
        "step": 3,
        "round": null,
        "half": null,
        "label": "Реализация",
        "started_at": "2026-12-24T11:36:08+00:00",
        "state": "ended"
       },
       {
        "key": "r1-review",
        "kind": "reviewer",
        "sid": "c-funnel-events-r1-review",
        "role": "reviewer",
        "step": 5,
        "round": 1,
        "half": "review",
        "label": "р1 · ревью",
        "started_at": "2026-12-24T13:26:08+00:00",
        "state": "ended"
       },
       {
        "key": "r1-fix",
        "kind": "claude",
        "sid": "c-funnel-events-r1-fix",
        "role": "worker",
        "step": 5,
        "round": 1,
        "half": "fix",
        "label": "р1 · правки",
        "started_at": "2026-12-24T13:41:08+00:00",
        "state": "ended"
       },
       {
        "key": "r2-review",
        "kind": "reviewer",
        "sid": "c-funnel-events-r2-review",
        "role": "reviewer",
        "step": 5,
        "round": 2,
        "half": "review",
        "label": "р2 · ревью",
        "started_at": "2026-12-24T14:01:08+00:00",
        "state": "ended"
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
         "state": "done"
        },
        "fix": null,
        "approved": true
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
     "ci_checks": null,
     "step_scripts": [],
     "scripts_pending": false,
     "models": {},
     "reviewer_session": null,
     "depends_on": [],
     "state_at": "2026-12-24T14:26:08+00:00",
     "split_of": null,
     "split_into": [],
     "goal": "funnel-dashboard",
     "goal_round": 1,
     "goal_info": null,
     "created_at": "2026-12-24T12:26:08+00:00",
     "updated_at": "2026-12-24T14:26:08+00:00",
     "active_at": "2026-12-25T05:06:08+00:00",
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
     "id": "funnel-mart",
     "title": "Витрина воронки продаж",
     "state": "merged",
     "label": "смержено",
     "kind": "task",
     "answer": null,
     "stage": 7,
     "skipped": [],
     "complexity": "complex",
     "pr": 301,
     "pr_state": "merged",
     "pr_url": "https://github.com/example/demo/pull/301",
     "rounds": 1,
     "max_rounds": 5,
     "allowed_paths": [],
     "tokens": 0,
     "cycles": {},
     "steps": [
      {
       "step": 0,
       "minutes": 175,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 1,
       "minutes": 175,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 2,
       "minutes": 175,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 3,
       "minutes": 175,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 4,
       "minutes": 175,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 5,
       "minutes": 175,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 6,
       "minutes": 175,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 7,
       "minutes": 175,
       "human_minutes": 0,
       "cycles": {}
      }
     ],
     "usage": {},
     "cost": 0,
     "session": null,
     "sessions": [
      {
       "id": "c-funnel-mart-plan",
       "role": "planner",
       "n": 1,
       "started_at": "2026-12-24T12:46:08+00:00",
       "state": "ended",
       "model": "claude-sonnet-5-5",
       "context": 18,
       "cost": 0.09,
       "tokens": 48000
      },
      {
       "id": "c-funnel-mart-work",
       "role": "worker",
       "n": 2,
       "started_at": "2026-12-24T13:16:08+00:00",
       "state": "ended",
       "model": "claude-sonnet-5-5",
       "context": 18,
       "cost": 0.09,
       "tokens": 48000
      },
      {
       "id": "c-funnel-mart-r1-review",
       "role": "reviewer",
       "n": 3,
       "started_at": "2026-12-24T15:06:08+00:00",
       "state": "ended",
       "model": "deepseek-v4 · opencode"
      },
      {
       "id": "c-funnel-mart-r1-fix",
       "role": "worker",
       "n": 4,
       "started_at": "2026-12-24T15:21:08+00:00",
       "state": "ended",
       "model": "claude-sonnet-5-5",
       "context": 41,
       "cost": 0.89,
       "tokens": 211000
      },
      {
       "id": "c-funnel-mart-r2-review",
       "role": "reviewer",
       "n": 5,
       "started_at": "2026-12-24T15:41:08+00:00",
       "state": "ended",
       "model": "deepseek-v4 · opencode"
      }
     ],
     "session_steps": {
      "items": [
       {
        "key": "plan",
        "kind": "claude",
        "sid": "c-funnel-mart-plan",
        "role": "planner",
        "step": 1,
        "round": null,
        "half": null,
        "label": "План",
        "started_at": "2026-12-24T12:46:08+00:00",
        "state": "ended"
       },
       {
        "key": "work",
        "kind": "claude",
        "sid": "c-funnel-mart-work",
        "role": "worker",
        "step": 3,
        "round": null,
        "half": null,
        "label": "Реализация",
        "started_at": "2026-12-24T13:16:08+00:00",
        "state": "ended"
       },
       {
        "key": "r1-review",
        "kind": "reviewer",
        "sid": "c-funnel-mart-r1-review",
        "role": "reviewer",
        "step": 5,
        "round": 1,
        "half": "review",
        "label": "р1 · ревью",
        "started_at": "2026-12-24T15:06:08+00:00",
        "state": "ended"
       },
       {
        "key": "r1-fix",
        "kind": "claude",
        "sid": "c-funnel-mart-r1-fix",
        "role": "worker",
        "step": 5,
        "round": 1,
        "half": "fix",
        "label": "р1 · правки",
        "started_at": "2026-12-24T15:21:08+00:00",
        "state": "ended"
       },
       {
        "key": "r2-review",
        "kind": "reviewer",
        "sid": "c-funnel-mart-r2-review",
        "role": "reviewer",
        "step": 5,
        "round": 2,
        "half": "review",
        "label": "р2 · ревью",
        "started_at": "2026-12-24T15:41:08+00:00",
        "state": "ended"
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
         "state": "done"
        },
        "fix": null,
        "approved": true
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
     "ci_checks": null,
     "step_scripts": [],
     "scripts_pending": false,
     "models": {},
     "reviewer_session": null,
     "depends_on": [],
     "state_at": "2026-12-24T16:06:08+00:00",
     "split_of": null,
     "split_into": [],
     "goal": "funnel-dashboard",
     "goal_round": 1,
     "goal_info": null,
     "created_at": "2026-12-24T14:06:08+00:00",
     "updated_at": "2026-12-24T16:06:08+00:00",
     "active_at": "2026-12-25T05:40:08+00:00",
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
     "id": "funnel-tests",
     "title": "Тесты витрины воронки",
     "state": "merged",
     "label": "смержено",
     "kind": "task",
     "answer": null,
     "stage": 7,
     "skipped": [],
     "complexity": "complex",
     "pr": 302,
     "pr_state": "merged",
     "pr_url": "https://github.com/example/demo/pull/302",
     "rounds": 1,
     "max_rounds": 5,
     "allowed_paths": [],
     "tokens": 0,
     "cycles": {},
     "steps": [
      {
       "step": 0,
       "minutes": 172,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 1,
       "minutes": 172,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 2,
       "minutes": 172,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 3,
       "minutes": 172,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 4,
       "minutes": 172,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 5,
       "minutes": 172,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 6,
       "minutes": 172,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 7,
       "minutes": 172,
       "human_minutes": 0,
       "cycles": {}
      }
     ],
     "usage": {},
     "cost": 0,
     "session": null,
     "sessions": [
      {
       "id": "c-funnel-tests-plan",
       "role": "planner",
       "n": 1,
       "started_at": "2026-12-24T13:06:08+00:00",
       "state": "ended",
       "model": "claude-sonnet-5-5",
       "context": 18,
       "cost": 0.09,
       "tokens": 48000
      },
      {
       "id": "c-funnel-tests-work",
       "role": "worker",
       "n": 2,
       "started_at": "2026-12-24T13:36:08+00:00",
       "state": "ended",
       "model": "claude-sonnet-5-5",
       "context": 18,
       "cost": 0.09,
       "tokens": 48000
      },
      {
       "id": "c-funnel-tests-r1-review",
       "role": "reviewer",
       "n": 3,
       "started_at": "2026-12-24T15:26:08+00:00",
       "state": "ended",
       "model": "deepseek-v4 · opencode"
      },
      {
       "id": "c-funnel-tests-r1-fix",
       "role": "worker",
       "n": 4,
       "started_at": "2026-12-24T15:41:08+00:00",
       "state": "ended",
       "model": "claude-sonnet-5-5",
       "context": 41,
       "cost": 0.89,
       "tokens": 211000
      },
      {
       "id": "c-funnel-tests-r2-review",
       "role": "reviewer",
       "n": 5,
       "started_at": "2026-12-24T16:01:08+00:00",
       "state": "ended",
       "model": "deepseek-v4 · opencode"
      }
     ],
     "session_steps": {
      "items": [
       {
        "key": "plan",
        "kind": "claude",
        "sid": "c-funnel-tests-plan",
        "role": "planner",
        "step": 1,
        "round": null,
        "half": null,
        "label": "План",
        "started_at": "2026-12-24T13:06:08+00:00",
        "state": "ended"
       },
       {
        "key": "work",
        "kind": "claude",
        "sid": "c-funnel-tests-work",
        "role": "worker",
        "step": 3,
        "round": null,
        "half": null,
        "label": "Реализация",
        "started_at": "2026-12-24T13:36:08+00:00",
        "state": "ended"
       },
       {
        "key": "r1-review",
        "kind": "reviewer",
        "sid": "c-funnel-tests-r1-review",
        "role": "reviewer",
        "step": 5,
        "round": 1,
        "half": "review",
        "label": "р1 · ревью",
        "started_at": "2026-12-24T15:26:08+00:00",
        "state": "ended"
       },
       {
        "key": "r1-fix",
        "kind": "claude",
        "sid": "c-funnel-tests-r1-fix",
        "role": "worker",
        "step": 5,
        "round": 1,
        "half": "fix",
        "label": "р1 · правки",
        "started_at": "2026-12-24T15:41:08+00:00",
        "state": "ended"
       },
       {
        "key": "r2-review",
        "kind": "reviewer",
        "sid": "c-funnel-tests-r2-review",
        "role": "reviewer",
        "step": 5,
        "round": 2,
        "half": "review",
        "label": "р2 · ревью",
        "started_at": "2026-12-24T16:01:08+00:00",
        "state": "ended"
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
         "state": "done"
        },
        "fix": null,
        "approved": true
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
     "ci_checks": null,
     "step_scripts": [],
     "scripts_pending": false,
     "models": {},
     "reviewer_session": null,
     "depends_on": [],
     "state_at": "2026-12-24T16:26:08+00:00",
     "split_of": null,
     "split_into": [],
     "goal": "funnel-dashboard",
     "goal_round": 1,
     "goal_info": null,
     "created_at": "2026-12-24T14:26:08+00:00",
     "updated_at": "2026-12-24T16:26:08+00:00",
     "active_at": "2026-12-25T05:46:08+00:00",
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
     "id": "weekly-report",
     "title": "Еженедельный отчёт по воронке",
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
     "tokens": 54000,
     "cycles": {},
     "steps": [
      {
       "step": 0,
       "minutes": 10,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 1,
       "minutes": 10,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 2,
       "minutes": 10,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 3,
       "minutes": 10,
       "human_minutes": 0,
       "cycles": {}
      }
     ],
     "usage": {
      "claude-sonnet-5-5": {
       "input": 10800,
       "output": 13500,
       "cache_read": 648000,
       "cache_write": 29700,
       "cache_write_1h": 29700,
       "cost": 0.18
      }
     },
     "cost": 0.18,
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
     "activity": "Собирает запрос к витрине заказов; тесты отчёта пишутся.",
     "waits_for": [],
     "serve": [],
     "ci": null,
     "ci_checks": null,
     "step_scripts": [],
     "scripts_pending": false,
     "models": {},
     "reviewer_session": null,
     "depends_on": [],
     "state_at": "2026-12-25T13:13:08+00:00",
     "split_of": null,
     "split_into": [],
     "goal": "funnel-dashboard",
     "goal_round": 2,
     "goal_info": null,
     "created_at": "2026-12-25T12:46:08+00:00",
     "updated_at": "2026-12-25T13:13:08+00:00",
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
     "id": "funnel-sql",
     "title": "SQL витрины для дашборда воронки",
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
     "tokens": 31000,
     "cycles": {},
     "steps": [
      {
       "step": 0,
       "minutes": 6,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 1,
       "minutes": 6,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 2,
       "minutes": 6,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 3,
       "minutes": 6,
       "human_minutes": 0,
       "cycles": {}
      }
     ],
     "usage": {
      "claude-sonnet-5-5": {
       "input": 6200,
       "output": 7750,
       "cache_read": 372000,
       "cache_write": 17050,
       "cache_write_1h": 17050,
       "cost": 0.11
      }
     },
     "cost": 0.11,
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
     "activity": "Пишет запросы витрины и тесты на них.",
     "waits_for": [],
     "serve": [],
     "ci": null,
     "ci_checks": null,
     "step_scripts": [],
     "scripts_pending": false,
     "models": {},
     "reviewer_session": null,
     "depends_on": [],
     "state_at": "2026-12-25T13:18:08+00:00",
     "split_of": null,
     "split_into": [],
     "goal": "funnel-dashboard",
     "goal_round": 2,
     "goal_info": null,
     "created_at": "2026-12-25T13:01:08+00:00",
     "updated_at": "2026-12-25T13:18:08+00:00",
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
     "at": "2026-12-25T13:18:08+00:00",
     "kind": "state",
     "task": "funnel-sql",
     "text": "funnel-sql: реализация"
    },
    {
     "at": "2026-12-25T13:13:08+00:00",
     "kind": "state",
     "task": "weekly-report",
     "text": "weekly-report: реализация"
    },
    {
     "at": "2026-12-25T04:33:08+00:00",
     "kind": "state",
     "task": "funnel-dashboard",
     "text": "funnel-dashboard: цель: идёт круг задач"
    },
    {
     "at": "2026-12-24T16:26:08+00:00",
     "kind": "state",
     "task": "funnel-tests",
     "text": "funnel-tests: смержено"
    },
    {
     "at": "2026-12-24T16:06:08+00:00",
     "kind": "state",
     "task": "funnel-mart",
     "text": "funnel-mart: смержено"
    },
    {
     "at": "2026-12-24T16:00:00+00:00",
     "kind": "plan_ready",
     "task": null,
     "text": "funnel-dashboard: the plan is ready for discussion"
    },
    {
     "at": "2026-12-24T14:26:08+00:00",
     "kind": "state",
     "task": "funnel-events",
     "text": "funnel-events: смержено"
    },
    {
     "at": "2026-12-22T21:00:00+00:00",
     "kind": "after_merge_failed",
     "task": null,
     "text": "funnel-dashboard: after_merge failed — npm run build (exit 1)"
    }
   ],
   "now": "2026-12-25T13:26:08+00:00",
   "stats": {
    "days": 30,
    "tasks": 14,
    "finished": 12,
    "cancelled": 0,
    "active": 2,
    "human": {
     "tasks": 2,
     "times": 2,
     "codes": [
      {
       "code": "asks",
       "label": "сессия просит решения",
       "n": 2
      }
     ]
    },
    "rounds": {
     "by_round": {},
     "reviewed": 12,
     "average": 1.2
    },
    "hours": {
     "median": 6.3,
     "p90": 14,
     "tasks": 12
    },
    "stages": [
     {
      "state": "planning",
      "label": "планирование",
      "tasks": 14,
      "median": 0.35,
      "total": 4.9
     },
     {
      "state": "plan_check",
      "label": "ревью плана",
      "tasks": 14,
      "median": 0.1,
      "total": 1.4
     },
     {
      "state": "plan_review",
      "label": "обсуждение плана",
      "tasks": 14,
      "median": 0.12,
      "total": 1.7
     },
     {
      "state": "approved",
      "label": "ждёт исполнителя",
      "tasks": 14,
      "median": 0.05,
      "total": 0.7
     },
     {
      "state": "in_progress",
      "label": "реализация",
      "tasks": 14,
      "median": 2.1,
      "total": 29.4
     },
     {
      "state": "ready",
      "label": "ждёт ревью",
      "tasks": 12,
      "median": 0.9,
      "total": 10.8
     },
     {
      "state": "in_review",
      "label": "ревью",
      "tasks": 12,
      "median": 1.26,
      "total": 15.1
     },
     {
      "state": "needs_human",
      "label": "нужен человек",
      "tasks": 2,
      "median": 2.06,
      "total": 4.1
     },
     {
      "state": "merge",
      "label": "мерж",
      "tasks": 12,
      "median": 0.42,
      "total": 5
     }
    ],
    "cost": {
     "total": 131,
     "median": 9.1,
     "tasks": 12
    },
    "cycles": []
   },
   "folders": [
    {
     "path": "D:\\data\\crm-exports",
     "label": "Выгрузки CRM",
     "description": "Сырые выгрузки CRM за 2026 — образцы для тестов витрины",
     "access": "read",
     "roles": [
      "planner",
      "worker",
      "reviewer"
     ],
     "status": "ok",
     "files": 240,
     "files_capped": false,
     "modified": "2026-12-23T11:26:08+00:00"
    },
    {
     "path": "D:\\specs\\funnel-metrics",
     "label": "Спека метрик",
     "description": "Определения метрик воронки",
     "access": "read",
     "roles": [
      "planner",
      "worker",
      "reviewer"
     ],
     "status": "missing",
     "files": 0,
     "files_capped": false,
     "modified": null
    }
   ]
  },
  {
   "key": "billing-worker",
   "name": "billing-worker",
   "root": "~/projects/billing-worker",
   "sessions_loading": false,
   "version": "0.0.0",
   "lang": "ru",
   "repo": "billing-worker",
   "repo_url": "https://github.com/example/billing-worker",
   "base": "develop",
   "base_ci": {
    "state": "fail",
    "branch": "develop",
    "sha": "9f8e7d6c5b4a",
    "checked_at": "2026-12-25T13:23:08+00:00",
    "url": "https://github.com/example/demo/actions?query=branch%3Adevelop",
    "workflows": [
     {
      "name": "build",
      "state": "ok",
      "at": "2026-12-25T13:18:08+00:00",
      "url": null
     },
     {
      "name": "unit",
      "state": "ok",
      "at": "2026-12-25T13:18:08+00:00",
      "url": null
     },
     {
      "name": "integration",
      "state": "fail",
      "at": "2026-12-25T13:18:08+00:00",
      "url": null
     },
     {
      "name": "lint",
      "state": "ok",
      "at": "2026-12-25T13:18:08+00:00",
      "url": null
     },
     {
      "name": "e2e",
      "state": "ok",
      "at": "2026-12-25T13:18:08+00:00",
      "url": null
     }
    ]
   },
   "cd": null,
   "paused": null,
   "review_hold": {
    "reasons": [
     "integration_red"
    ],
    "at": "2026-12-25T12:36:08+00:00",
    "rerun": false,
    "ask": false,
    "can_fix": true,
    "lifts": "ревью и мерж продолжатся сами, когда сборка базовой ветки позеленеет",
    "url": "https://github.com/example/billing-worker/actions/runs/1001"
   },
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
     "id": "invoice-pdf",
     "title": "PDF-счета с QR-кодом оплаты",
     "state": "in_review",
     "label": "ревью",
     "kind": "task",
     "answer": null,
     "stage": 5,
     "skipped": [],
     "complexity": "complex",
     "pr": 88,
     "pr_state": "open",
     "pr_url": "https://github.com/example/demo/pull/88",
     "rounds": 2,
     "max_rounds": 5,
     "allowed_paths": [],
     "tokens": 133000,
     "cycles": {},
     "steps": [
      {
       "step": 0,
       "minutes": 50,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 1,
       "minutes": 50,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 2,
       "minutes": 50,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 3,
       "minutes": 50,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 4,
       "minutes": 50,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 5,
       "minutes": 50,
       "human_minutes": 0,
       "cycles": {}
      }
     ],
     "usage": {
      "claude-sonnet-5-5": {
       "input": 26600,
       "output": 33250,
       "cache_read": 1596000,
       "cache_write": 73150,
       "cache_write_1h": 73150,
       "cost": 0.47
      }
     },
     "cost": 0.47,
     "session": null,
     "sessions": [],
     "session_steps": {
      "items": [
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
        "state": "ended"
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
         "state": "done"
        },
        "fix": null,
        "approved": true
       }
      ]
     },
     "session_now": null,
     "pending": [],
     "needs": null,
     "action": null,
     "hold": null,
     "limit_hold": null,
     "activity": "Ревью прошло; мерж ждёт зелёной сборки develop.",
     "waits_for": [],
     "serve": [],
     "ci": null,
     "ci_checks": {
      "sha": "0058a1b2c3d4e5",
      "started_at": "2026-12-25T13:14:08+00:00",
      "url": "https://github.com/example/demo/pull/88/checks",
      "jobs": [
       {
        "status": "success",
        "name": "build",
        "workflow": "CI",
        "event": "pull_request",
        "note": null,
        "started_at": "2026-12-25T13:14:08+00:00",
        "completed_at": "2026-12-25T13:20:08+00:00",
        "run_id": 1088,
        "url": "https://github.com/example/demo/actions/runs/1088"
       },
       {
        "status": "success",
        "name": "test",
        "workflow": "CI",
        "event": "pull_request",
        "note": null,
        "started_at": "2026-12-25T13:14:08+00:00",
        "completed_at": "2026-12-25T13:20:08+00:00",
        "run_id": 1088,
        "url": "https://github.com/example/demo/actions/runs/1088"
       },
       {
        "status": "success",
        "name": "lint",
        "workflow": "CI",
        "event": "pull_request",
        "note": null,
        "started_at": "2026-12-25T13:14:08+00:00",
        "completed_at": "2026-12-25T13:20:08+00:00",
        "run_id": 1088,
        "url": "https://github.com/example/demo/actions/runs/1088"
       }
      ]
     },
     "step_scripts": [],
     "scripts_pending": false,
     "models": {},
     "reviewer_session": null,
     "depends_on": [],
     "state_at": "2026-12-25T11:46:08+00:00",
     "split_of": null,
     "split_into": [],
     "goal": null,
     "goal_round": null,
     "goal_info": null,
     "created_at": "2026-12-25T08:26:08+00:00",
     "updated_at": "2026-12-25T11:46:08+00:00",
     "active_at": "2026-12-25T11:46:08+00:00",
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
     "id": "tax-rates",
     "title": "Ставки НДС из справочника",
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
       "minutes": 15,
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
     "activity": "Ждёт свободного места: до 2 сессий параллельно.",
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
     "active_at": "2026-12-25T13:21:08+00:00",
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
     "at": "2026-12-25T13:21:08+00:00",
     "kind": "state",
     "task": "tax-rates",
     "text": "tax-rates: в очереди"
    },
    {
     "at": "2026-12-25T11:46:08+00:00",
     "kind": "state",
     "task": "invoice-pdf",
     "text": "invoice-pdf: ревью"
    },
    {
     "at": "2026-12-24T18:00:00+00:00",
     "kind": "needs_input",
     "task": null,
     "text": "invoice-pdf: the planner waits for your answer"
    },
    {
     "at": "2026-12-22T15:00:00+00:00",
     "kind": "merged",
     "task": null,
     "text": "invoice-pdf: merged into the base branch"
    }
   ],
   "now": "2026-12-25T13:26:08+00:00",
   "stats": {
    "days": 30,
    "tasks": 19,
    "finished": 15,
    "cancelled": 1,
    "active": 3,
    "human": {
     "tasks": 5,
     "times": 6,
     "codes": [
      {
       "code": "ci",
       "label": "CI не удалось починить",
       "n": 3
      },
      {
       "code": "asks",
       "label": "сессия просит решения",
       "n": 2
      },
      {
       "code": "merge",
       "label": "одобренный PR не мержится",
       "n": 1
      }
     ]
    },
    "rounds": {
     "by_round": {},
     "reviewed": 15,
     "average": 1.4
    },
    "hours": {
     "median": 8.1,
     "p90": 20,
     "tasks": 15
    },
    "stages": [
     {
      "state": "planning",
      "label": "планирование",
      "tasks": 19,
      "median": 0.35,
      "total": 6.6
     },
     {
      "state": "plan_check",
      "label": "ревью плана",
      "tasks": 19,
      "median": 0.1,
      "total": 1.9
     },
     {
      "state": "plan_review",
      "label": "обсуждение плана",
      "tasks": 19,
      "median": 0.12,
      "total": 2.3
     },
     {
      "state": "approved",
      "label": "ждёт исполнителя",
      "tasks": 19,
      "median": 0.05,
      "total": 1
     },
     {
      "state": "in_progress",
      "label": "реализация",
      "tasks": 18,
      "median": 2.1,
      "total": 37.8
     },
     {
      "state": "ready",
      "label": "ждёт ревью",
      "tasks": 15,
      "median": 0.9,
      "total": 13.5
     },
     {
      "state": "in_review",
      "label": "ревью",
      "tasks": 15,
      "median": 1.37,
      "total": 20.6
     },
     {
      "state": "needs_human",
      "label": "нужен человек",
      "tasks": 5,
      "median": 2.78,
      "total": 13.9
     },
     {
      "state": "merge",
      "label": "мерж",
      "tasks": 14,
      "median": 0.44,
      "total": 6.2
     }
    ],
    "cost": {
     "total": 236,
     "median": 12.4,
     "tasks": 15
    },
    "cycles": []
   }
  },
  {
   "key": "design-tokens",
   "name": "design-tokens",
   "root": "~/projects/design-tokens",
   "sessions_loading": false,
   "version": "0.0.0",
   "lang": "ru",
   "repo": "design-tokens",
   "repo_url": "https://github.com/example/design-tokens",
   "base": "main",
   "cd": "ok",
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
   "tasks": [],
   "events": [],
   "now": "2026-12-25T13:26:08+00:00",
   "stats": {
    "days": 30,
    "tasks": 3,
    "finished": 3,
    "cancelled": 0,
    "active": 0,
    "human": {
     "tasks": 0,
     "times": 0,
     "codes": []
    },
    "rounds": {
     "by_round": {},
     "reviewed": 3,
     "average": 1
    },
    "hours": {
     "median": 2.2,
     "p90": 4,
     "tasks": 3
    },
    "stages": [
     {
      "state": "planning",
      "label": "планирование",
      "tasks": 3,
      "median": 0.35,
      "total": 1
     },
     {
      "state": "plan_check",
      "label": "ревью плана",
      "tasks": 3,
      "median": 0.1,
      "total": 0.3
     },
     {
      "state": "plan_review",
      "label": "обсуждение плана",
      "tasks": 3,
      "median": 0.12,
      "total": 0.4
     },
     {
      "state": "approved",
      "label": "ждёт исполнителя",
      "tasks": 3,
      "median": 0.05,
      "total": 0.2
     },
     {
      "state": "in_progress",
      "label": "реализация",
      "tasks": 3,
      "median": 2.1,
      "total": 6.3
     },
     {
      "state": "ready",
      "label": "ждёт ревью",
      "tasks": 3,
      "median": 0.9,
      "total": 2.7
     },
     {
      "state": "in_review",
      "label": "ревью",
      "tasks": 3,
      "median": 1.15,
      "total": 3.4
     },
     {
      "state": "merge",
      "label": "мерж",
      "tasks": 3,
      "median": 0.4,
      "total": 1.2
     }
    ],
    "cost": {
     "total": 11,
     "median": 3.8,
     "tasks": 3
    },
    "cycles": []
   }
  },
  {
   "key": "docs-site",
   "name": "docs-site",
   "root": "~/projects/docs-site",
   "sessions_loading": false,
   "version": "0.0.0",
   "lang": "ru",
   "repo": "docs-site",
   "repo_url": "https://github.com/example/docs-site",
   "base": "main",
   "base_ci": {
    "state": "run",
    "branch": "main",
    "sha": "9f8e7d6c5b4a",
    "checked_at": "2026-12-25T13:23:08+00:00",
    "url": "https://github.com/example/demo/actions?query=branch%3Amain",
    "workflows": [
     {
      "name": "build",
      "state": "ok",
      "at": "2026-12-25T13:18:08+00:00",
      "url": null
     },
     {
      "name": "deploy",
      "state": "run",
      "at": "2026-12-25T13:18:08+00:00",
      "url": null
     }
    ]
   },
   "cd": "running",
   "paused": {
    "reason": "manual",
    "reasons": [
     "manual"
    ],
    "at": "2026-12-25T12:51:08+00:00",
    "kept": []
   },
   "review_hold": null,
   "review_lock": false,
   "concurrency": 1,
   "can_design": true,
   "monitor_pid": 4242,
   "tick_error": null,
   "usage": {},
   "cost": 0,
   "unpriced": [],
   "coordinator": null,
   "tasks": [
    {
     "id": "search-index-rebuild",
     "title": "Пересборка поискового индекса",
     "state": "in_progress",
     "label": "реализация",
     "kind": "task",
     "answer": null,
     "stage": 3,
     "skipped": [],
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
     "activity": "на паузе: очередь проекта остановлена",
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
     "amend_pending": 0,
     "wants_paths": [],
     "questions": [],
     "asks_paths": false
    }
   ],
   "events": [
    {
     "at": "2026-12-25T12:46:08+00:00",
     "kind": "state",
     "task": "search-index-rebuild",
     "text": "search-index-rebuild: реализация"
    },
    {
     "at": "2026-12-24T18:00:00+00:00",
     "kind": "needs_input",
     "task": null,
     "text": "search-index-rebuild: the planner waits for your answer"
    },
    {
     "at": "2026-12-22T15:00:00+00:00",
     "kind": "merged",
     "task": null,
     "text": "search-index-rebuild: merged into the base branch"
    }
   ],
   "now": "2026-12-25T13:26:08+00:00",
   "stats": {
    "days": 30,
    "tasks": 7,
    "finished": 6,
    "cancelled": 0,
    "active": 1,
    "human": {
     "tasks": 1,
     "times": 1,
     "codes": [
      {
       "code": "paths",
       "label": "защищённые пути",
       "n": 1
      }
     ]
    },
    "rounds": {
     "by_round": {},
     "reviewed": 6,
     "average": 1
    },
    "hours": {
     "median": 4.7,
     "p90": 9,
     "tasks": 6
    },
    "stages": [
     {
      "state": "planning",
      "label": "планирование",
      "tasks": 7,
      "median": 0.35,
      "total": 2.4
     },
     {
      "state": "plan_check",
      "label": "ревью плана",
      "tasks": 7,
      "median": 0.1,
      "total": 0.7
     },
     {
      "state": "plan_review",
      "label": "обсуждение плана",
      "tasks": 7,
      "median": 0.12,
      "total": 0.8
     },
     {
      "state": "approved",
      "label": "ждёт исполнителя",
      "tasks": 7,
      "median": 0.05,
      "total": 0.4
     },
     {
      "state": "in_progress",
      "label": "реализация",
      "tasks": 7,
      "median": 2.1,
      "total": 14.7
     },
     {
      "state": "ready",
      "label": "ждёт ревью",
      "tasks": 6,
      "median": 0.9,
      "total": 5.4
     },
     {
      "state": "in_review",
      "label": "ревью",
      "tasks": 6,
      "median": 1.15,
      "total": 6.9
     },
     {
      "state": "needs_human",
      "label": "нужен человек",
      "tasks": 1,
      "median": 2.06,
      "total": 2.1
     },
     {
      "state": "merge",
      "label": "мерж",
      "tasks": 6,
      "median": 0.4,
      "total": 2.4
     }
    ],
    "cost": {
     "total": 38,
     "median": 5.3,
     "tasks": 6
    },
    "cycles": []
   }
  },
  {
   "key": "infra",
   "name": "infra",
   "root": "~/projects/infra",
   "sessions_loading": false,
   "version": "0.0.0",
   "lang": "ru",
   "repo": "infra",
   "repo_url": "https://github.com/example/infra",
   "base": "main",
   "base_ci": {
    "state": "ok",
    "branch": "main",
    "sha": "9f8e7d6c5b4a",
    "checked_at": "2026-12-25T13:23:08+00:00",
    "url": "https://github.com/example/demo/actions?query=branch%3Amain",
    "workflows": [
     {
      "name": "deploy",
      "state": "ok",
      "at": "2026-12-25T13:18:08+00:00",
      "url": null
     },
     {
      "name": "lint",
      "state": "ok",
      "at": "2026-12-25T13:18:08+00:00",
      "url": null
     }
    ]
   },
   "cd": "fail",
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
   "tasks": [],
   "events": [],
   "now": "2026-12-25T13:26:08+00:00",
   "stats": {
    "days": 30,
    "tasks": 5,
    "finished": 4,
    "cancelled": 1,
    "active": 0,
    "human": {
     "tasks": 1,
     "times": 2,
     "codes": [
      {
       "code": "noci",
       "label": "проверки CI не появились",
       "n": 2
      }
     ]
    },
    "rounds": {
     "by_round": {},
     "reviewed": 4,
     "average": 1
    },
    "hours": {
     "median": 3.9,
     "p90": 8,
     "tasks": 4
    },
    "stages": [
     {
      "state": "planning",
      "label": "планирование",
      "tasks": 5,
      "median": 0.35,
      "total": 1.8
     },
     {
      "state": "plan_check",
      "label": "ревью плана",
      "tasks": 5,
      "median": 0.1,
      "total": 0.5
     },
     {
      "state": "plan_review",
      "label": "обсуждение плана",
      "tasks": 5,
      "median": 0.12,
      "total": 0.6
     },
     {
      "state": "approved",
      "label": "ждёт исполнителя",
      "tasks": 5,
      "median": 0.05,
      "total": 0.2
     },
     {
      "state": "in_progress",
      "label": "реализация",
      "tasks": 4,
      "median": 2.1,
      "total": 8.4
     },
     {
      "state": "ready",
      "label": "ждёт ревью",
      "tasks": 4,
      "median": 0.9,
      "total": 3.6
     },
     {
      "state": "in_review",
      "label": "ревью",
      "tasks": 4,
      "median": 1.15,
      "total": 4.6
     },
     {
      "state": "needs_human",
      "label": "нужен человек",
      "tasks": 1,
      "median": 2.4,
      "total": 2.4
     },
     {
      "state": "merge",
      "label": "мерж",
      "tasks": 3,
      "median": 0.4,
      "total": 1.2
     }
    ],
    "cost": {
     "total": 29,
     "median": 6,
     "tasks": 4
    },
    "cycles": []
   }
  },
  {
   "key": "mobile-app",
   "name": "mobile-app",
   "root": "~/projects/mobile-app",
   "sessions_loading": false,
   "version": "0.0.0",
   "lang": "ru",
   "repo": "mobile-app",
   "repo_url": "https://github.com/example/mobile-app",
   "base": "main",
   "cd": null,
   "paused": null,
   "review_hold": null,
   "review_lock": false,
   "concurrency": 3,
   "can_design": true,
   "monitor_pid": 4242,
   "tick_error": null,
   "usage": {},
   "cost": 0,
   "unpriced": [],
   "coordinator": null,
   "tasks": [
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
     "tokens": 21000,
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
     "usage": {
      "claude-sonnet-5-5": {
       "input": 4200,
       "output": 5250,
       "cache_read": 252000,
       "cache_write": 11550,
       "cache_write_1h": 11550,
       "cost": 0.06
      }
     },
     "cost": 0.06,
     "session": {
      "role": "planner",
      "id": "demo-planner",
      "state": "waiting",
      "waiting": true
     },
     "sessions": [],
     "session_steps": {
      "items": [],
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
     "active_at": "2026-12-25T13:16:08+00:00",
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
     "id": "offline-cache",
     "title": "Кеш ленты без сети",
     "state": "ready",
     "label": "ждёт ревью",
     "kind": "task",
     "answer": null,
     "stage": 4,
     "skipped": [],
     "complexity": "complex",
     "pr": 214,
     "pr_state": "open",
     "pr_url": "https://github.com/example/demo/pull/214",
     "rounds": 0,
     "max_rounds": 5,
     "allowed_paths": [],
     "tokens": 176000,
     "cycles": {},
     "steps": [
      {
       "step": 0,
       "minutes": 40,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 1,
       "minutes": 40,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 2,
       "minutes": 40,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 3,
       "minutes": 40,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 4,
       "minutes": 40,
       "human_minutes": 0,
       "cycles": {}
      }
     ],
     "usage": {
      "claude-sonnet-5-5": {
       "input": 35200,
       "output": 44000,
       "cache_read": 2112000,
       "cache_write": 96800,
       "cache_write_1h": 96800,
       "cost": 0.61
      }
     },
     "cost": 0.61,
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
     "ci_checks": {
      "sha": "00d6a1b2c3d4e5",
      "started_at": "2026-12-25T13:14:08+00:00",
      "url": "https://github.com/example/demo/pull/214/checks",
      "jobs": [
       {
        "status": "success",
        "name": "build",
        "workflow": "CI",
        "event": "pull_request",
        "note": null,
        "started_at": "2026-12-25T13:14:08+00:00",
        "completed_at": "2026-12-25T13:20:08+00:00",
        "run_id": 1214,
        "url": "https://github.com/example/demo/actions/runs/1214"
       },
       {
        "status": "success",
        "name": "unit",
        "workflow": "CI",
        "event": "pull_request",
        "note": null,
        "started_at": "2026-12-25T13:14:08+00:00",
        "completed_at": "2026-12-25T13:20:08+00:00",
        "run_id": 1214,
        "url": "https://github.com/example/demo/actions/runs/1214"
       },
       {
        "status": "success",
        "name": "lint",
        "workflow": "CI",
        "event": "pull_request",
        "note": null,
        "started_at": "2026-12-25T13:14:08+00:00",
        "completed_at": "2026-12-25T13:20:08+00:00",
        "run_id": 1214,
        "url": "https://github.com/example/demo/actions/runs/1214"
       },
       {
        "status": "in_progress",
        "name": "ios",
        "workflow": "CI",
        "event": "pull_request",
        "note": null,
        "started_at": "2026-12-25T13:14:08+00:00",
        "completed_at": null,
        "run_id": 1214,
        "url": "https://github.com/example/demo/actions/runs/1214"
       },
       {
        "status": "in_progress",
        "name": "android",
        "workflow": "CI",
        "event": "pull_request",
        "note": null,
        "started_at": "2026-12-25T13:14:08+00:00",
        "completed_at": null,
        "run_id": 1214,
        "url": "https://github.com/example/demo/actions/runs/1214"
       }
      ]
     },
     "step_scripts": [],
     "scripts_pending": false,
     "models": {},
     "reviewer_session": null,
     "depends_on": [],
     "state_at": "2026-12-25T12:20:08+00:00",
     "split_of": null,
     "split_into": [],
     "goal": null,
     "goal_round": null,
     "goal_info": null,
     "created_at": "2026-12-25T10:06:08+00:00",
     "updated_at": "2026-12-25T12:20:08+00:00",
     "active_at": "2026-12-25T12:20:08+00:00",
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
     "tokens": 98000,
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
     "usage": {
      "claude-sonnet-5-5": {
       "input": 19600,
       "output": 24500,
       "cache_read": 1176000,
       "cache_write": 53900,
       "cache_write_1h": 53900,
       "cost": 0.33
      }
     },
     "cost": 0.33,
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
    }
   ],
   "events": [
    {
     "at": "2026-12-25T13:16:08+00:00",
     "kind": "state",
     "task": "push-settings",
     "text": "push-settings: планирование"
    },
    {
     "at": "2026-12-25T13:08:08+00:00",
     "kind": "state",
     "task": "dark-mode",
     "text": "dark-mode: реализация"
    },
    {
     "at": "2026-12-25T12:20:08+00:00",
     "kind": "state",
     "task": "offline-cache",
     "text": "offline-cache: ждёт ревью"
    },
    {
     "at": "2026-12-24T16:00:00+00:00",
     "kind": "plan_ready",
     "task": null,
     "text": "push-settings: the plan is ready for discussion"
    },
    {
     "at": "2026-12-22T21:00:00+00:00",
     "kind": "after_merge_failed",
     "task": null,
     "text": "push-settings: after_merge failed — npm run build (exit 1)"
    }
   ],
   "now": "2026-12-25T13:26:08+00:00",
   "stats": {
    "days": 30,
    "tasks": 27,
    "finished": 22,
    "cancelled": 2,
    "active": 3,
    "human": {
     "tasks": 8,
     "times": 10,
     "codes": [
      {
       "code": "asks",
       "label": "сессия просит решения",
       "n": 5
      },
      {
       "code": "denied",
       "label": "Claude Code запретил действие",
       "n": 3
      },
      {
       "code": "rounds",
       "label": "ревьюер и исполнитель не договорились за отведённые раунды",
       "n": 2
      }
     ]
    },
    "rounds": {
     "by_round": {},
     "reviewed": 22,
     "average": 1.6
    },
    "hours": {
     "median": 11.2,
     "p90": 31,
     "tasks": 22
    },
    "stages": [
     {
      "state": "planning",
      "label": "планирование",
      "tasks": 27,
      "median": 0.35,
      "total": 9.4
     },
     {
      "state": "plan_check",
      "label": "ревью плана",
      "tasks": 27,
      "median": 0.1,
      "total": 2.7
     },
     {
      "state": "plan_review",
      "label": "обсуждение плана",
      "tasks": 27,
      "median": 0.12,
      "total": 3.2
     },
     {
      "state": "approved",
      "label": "ждёт исполнителя",
      "tasks": 27,
      "median": 0.05,
      "total": 1.4
     },
     {
      "state": "in_progress",
      "label": "реализация",
      "tasks": 25,
      "median": 2.1,
      "total": 52.5
     },
     {
      "state": "ready",
      "label": "ждёт ревью",
      "tasks": 22,
      "median": 0.9,
      "total": 19.8
     },
     {
      "state": "in_review",
      "label": "ревью",
      "tasks": 22,
      "median": 1.48,
      "total": 32.6
     },
     {
      "state": "needs_human",
      "label": "нужен человек",
      "tasks": 8,
      "median": 2.98,
      "total": 23.8
     },
     {
      "state": "merge",
      "label": "мерж",
      "tasks": 20,
      "median": 0.46,
      "total": 9.2
     }
    ],
    "cost": {
     "total": 437,
     "median": 16.8,
     "tasks": 22
    },
    "cycles": []
   }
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
    "state": "run",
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
     },
     {
      "name": "CD",
      "state": "run",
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
     "id": "login-rate-limit",
     "title": "Лимит попыток входа",
     "state": "needs_human",
     "label": "нужен человек",
     "kind": "task",
     "answer": null,
     "stage": 4,
     "skipped": [],
     "complexity": "complex",
     "pr": 57,
     "pr_state": "open",
     "pr_url": "https://github.com/example/demo/pull/57",
     "rounds": 3,
     "max_rounds": 5,
     "allowed_paths": [],
     "tokens": 96000,
     "cycles": {},
     "steps": [
      {
       "step": 0,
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
     "needs": "CI падает на test_cart_totals — тест не из этой задачи.",
     "action": "посмотрите упавший тест и решите: чинить здесь или отдельной задачей",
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
     "id": "csv-export",
     "title": "CSV-выгрузка заказов",
     "state": "plan_review",
     "label": "обсуждение плана",
     "kind": "task",
     "answer": null,
     "stage": 2,
     "skipped": [],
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
     "needs": "Обсудить и одобрить план: три варианта формата дат.",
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
     "reviewer_session": "demo-reviewer",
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
     "tokens": 37000,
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
    },
    {
     "id": "cart-legacy-api",
     "title": "Старый API корзины",
     "state": "cancelled",
     "label": "снята",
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
       "minutes": 2000,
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
     "step_scripts": [
      {
       "hook": "after_merge",
       "step": 6,
       "status": "ok",
       "busy": false,
       "scripts": [
        {
         "cmd": "npm run docs:deploy",
         "status": "ok",
         "code": 0,
         "started": "2026-12-25T03:27:08+00:00",
         "at": "2026-12-25T03:28:08+00:00",
         "log": true
        }
       ]
      }
     ],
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
     "at": "2026-12-24T16:00:00+00:00",
     "kind": "plan_ready",
     "task": null,
     "text": "login-rate-limit: the plan is ready for discussion"
    },
    {
     "at": "2026-12-24T12:26:08+00:00",
     "kind": "state",
     "task": "cart-legacy-api",
     "text": "cart-legacy-api: снята"
    },
    {
     "at": "2026-12-22T21:00:00+00:00",
     "kind": "after_merge_failed",
     "task": null,
     "text": "login-rate-limit: after_merge failed — npm run build (exit 1)"
    }
   ],
   "now": "2026-12-25T13:26:08+00:00",
   "stats": {
    "days": 30,
    "tasks": 38,
    "finished": 31,
    "cancelled": 3,
    "active": 4,
    "human": {
     "tasks": 14,
     "times": 19,
     "codes": [
      {
       "code": "asks",
       "label": "сессия просит решения",
       "n": 7
      },
      {
       "code": "ci",
       "label": "CI не удалось починить",
       "n": 5
      },
      {
       "code": "paths",
       "label": "защищённые пути",
       "n": 4
      },
      {
       "code": "silent",
       "label": "сессия закончила ход без отчёта",
       "n": 3
      }
     ]
    },
    "rounds": {
     "by_round": {},
     "reviewed": 31,
     "average": 1.9
    },
    "hours": {
     "median": 9.4,
     "p90": 26,
     "tasks": 31
    },
    "stages": [
     {
      "state": "planning",
      "label": "планирование",
      "tasks": 38,
      "median": 0.35,
      "total": 13.3
     },
     {
      "state": "plan_check",
      "label": "ревью плана",
      "tasks": 38,
      "median": 0.1,
      "total": 3.8
     },
     {
      "state": "plan_review",
      "label": "обсуждение плана",
      "tasks": 38,
      "median": 0.12,
      "total": 4.6
     },
     {
      "state": "approved",
      "label": "ждёт исполнителя",
      "tasks": 38,
      "median": 0.05,
      "total": 1.9
     },
     {
      "state": "in_progress",
      "label": "реализация",
      "tasks": 35,
      "median": 2.1,
      "total": 73.5
     },
     {
      "state": "ready",
      "label": "ждёт ревью",
      "tasks": 31,
      "median": 0.9,
      "total": 27.9
     },
     {
      "state": "in_review",
      "label": "ревью",
      "tasks": 31,
      "median": 1.64,
      "total": 51
     },
     {
      "state": "needs_human",
      "label": "нужен человек",
      "tasks": 14,
      "median": 3.41,
      "total": 47.7
     },
     {
      "state": "merge",
      "label": "мерж",
      "tasks": 28,
      "median": 0.49,
      "total": 13.7
     }
    ],
    "cost": {
     "total": 512,
     "median": 14.2,
     "tasks": 31
    },
    "cycles": []
   },
   "folders": [
    {
     "path": "C:\\Users\\me\\.aiflow\\design\\shop-panel",
     "label": "UI",
     "description": "Макет панели: сверяться при задачах по интерфейсу. Что менять — в HANDOFF.md",
     "access": "read",
     "roles": [
      "planner",
      "worker",
      "reviewer"
     ],
     "status": "ok",
     "files": 56,
     "files_capped": false,
     "modified": "2026-12-25T03:26:08+00:00"
    },
    {
     "path": "D:\\data\\shop-fixtures",
     "label": "Фикстуры заказов",
     "description": "Реальные обезличенные заказы для интеграционных тестов",
     "access": "write",
     "roles": [
      "planner",
      "worker",
      "reviewer"
     ],
     "status": "ok",
     "files": 1320,
     "files_capped": false,
     "modified": "2026-12-25T11:56:08+00:00"
    }
   ]
  }
 ]
} satisfies PanelState as PanelState;
