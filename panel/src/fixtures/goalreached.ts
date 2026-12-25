// Captured from the demo panel by `npm run fixtures`: do not edit.
import type { PanelState } from "../lib/types.ts";

export default {
 "version": "0.0.0",
 "lang": "ru",
 "service": true,
 "now": "2026-12-25T13:26:08+00:00",
 "node": null,
 "limits": null,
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
     "state": "done",
     "label": "выполнено",
     "kind": "goal",
     "answer": null,
     "stage": 7,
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
       "minutes": 200,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 1,
       "minutes": 200,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 2,
       "minutes": 200,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 3,
       "minutes": 200,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 4,
       "minutes": 200,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 5,
       "minutes": 200,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 6,
       "minutes": 200,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 7,
       "minutes": 200,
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
      "state": "reached",
      "round": 3,
      "max": 10,
      "tasks": 7,
      "finished": 7,
      "text": "цель достигнута за 3 круга",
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
        "merged": 2,
        "running": 0,
        "human": 0,
        "dropped": 0
       },
       {
        "round": 3,
        "summary": "Страница дашборда и алерты по падению конверсии.",
        "tasks": [
         "funnel-page",
         "funnel-alerts"
        ],
        "at": "2026-12-25T05:06:08+00:00",
        "total": 2,
        "merged": 2,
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
     "state": "merged",
     "label": "смержено",
     "kind": "task",
     "answer": null,
     "stage": 7,
     "skipped": [],
     "complexity": "complex",
     "pr": 303,
     "pr_state": "merged",
     "pr_url": "https://github.com/example/demo/pull/303",
     "rounds": 1,
     "max_rounds": 5,
     "allowed_paths": [],
     "tokens": 0,
     "cycles": {},
     "steps": [
      {
       "step": 0,
       "minutes": 65,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 1,
       "minutes": 65,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 2,
       "minutes": 65,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 3,
       "minutes": 65,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 4,
       "minutes": 65,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 5,
       "minutes": 65,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 6,
       "minutes": 65,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 7,
       "minutes": 65,
       "human_minutes": 0,
       "cycles": {}
      }
     ],
     "usage": {},
     "cost": 0,
     "session": null,
     "sessions": [
      {
       "id": "c-weekly-report-plan",
       "role": "planner",
       "n": 1,
       "started_at": "2026-12-25T03:56:08+00:00",
       "state": "ended",
       "model": "claude-sonnet-5-5",
       "context": 18,
       "cost": 0.09,
       "tokens": 48000
      },
      {
       "id": "c-weekly-report-work",
       "role": "worker",
       "n": 2,
       "started_at": "2026-12-25T04:26:08+00:00",
       "state": "ended",
       "model": "claude-sonnet-5-5",
       "context": 18,
       "cost": 0.09,
       "tokens": 48000
      },
      {
       "id": "c-weekly-report-r1-review",
       "role": "reviewer",
       "n": 3,
       "started_at": "2026-12-25T06:16:08+00:00",
       "state": "ended",
       "model": "deepseek-v4 · opencode"
      },
      {
       "id": "c-weekly-report-r1-fix",
       "role": "worker",
       "n": 4,
       "started_at": "2026-12-25T06:31:08+00:00",
       "state": "ended",
       "model": "claude-sonnet-5-5",
       "context": 41,
       "cost": 0.89,
       "tokens": 211000
      },
      {
       "id": "c-weekly-report-r2-review",
       "role": "reviewer",
       "n": 5,
       "started_at": "2026-12-25T06:51:08+00:00",
       "state": "ended",
       "model": "deepseek-v4 · opencode"
      }
     ],
     "session_steps": {
      "items": [
       {
        "key": "plan",
        "kind": "claude",
        "sid": "c-weekly-report-plan",
        "role": "planner",
        "step": 1,
        "round": null,
        "half": null,
        "label": "План",
        "started_at": "2026-12-25T03:56:08+00:00",
        "state": "ended"
       },
       {
        "key": "work",
        "kind": "claude",
        "sid": "c-weekly-report-work",
        "role": "worker",
        "step": 3,
        "round": null,
        "half": null,
        "label": "Реализация",
        "started_at": "2026-12-25T04:26:08+00:00",
        "state": "ended"
       },
       {
        "key": "r1-review",
        "kind": "reviewer",
        "sid": "c-weekly-report-r1-review",
        "role": "reviewer",
        "step": 5,
        "round": 1,
        "half": "review",
        "label": "р1 · ревью",
        "started_at": "2026-12-25T06:16:08+00:00",
        "state": "ended"
       },
       {
        "key": "r1-fix",
        "kind": "claude",
        "sid": "c-weekly-report-r1-fix",
        "role": "worker",
        "step": 5,
        "round": 1,
        "half": "fix",
        "label": "р1 · правки",
        "started_at": "2026-12-25T06:31:08+00:00",
        "state": "ended"
       },
       {
        "key": "r2-review",
        "kind": "reviewer",
        "sid": "c-weekly-report-r2-review",
        "role": "reviewer",
        "step": 5,
        "round": 2,
        "half": "review",
        "label": "р2 · ревью",
        "started_at": "2026-12-25T06:51:08+00:00",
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
     "state_at": "2026-12-25T07:16:08+00:00",
     "split_of": null,
     "split_into": [],
     "goal": "funnel-dashboard",
     "goal_round": 2,
     "goal_info": null,
     "created_at": "2026-12-25T04:46:08+00:00",
     "updated_at": "2026-12-25T07:16:08+00:00",
     "active_at": "2026-12-25T10:33:08+00:00",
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
     "state": "merged",
     "label": "смержено",
     "kind": "task",
     "answer": null,
     "stage": 7,
     "skipped": [],
     "complexity": "complex",
     "pr": 304,
     "pr_state": "merged",
     "pr_url": "https://github.com/example/demo/pull/304",
     "rounds": 1,
     "max_rounds": 5,
     "allowed_paths": [],
     "tokens": 0,
     "cycles": {},
     "steps": [
      {
       "step": 0,
       "minutes": 62,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 1,
       "minutes": 62,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 2,
       "minutes": 62,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 3,
       "minutes": 62,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 4,
       "minutes": 62,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 5,
       "minutes": 62,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 6,
       "minutes": 62,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 7,
       "minutes": 62,
       "human_minutes": 0,
       "cycles": {}
      }
     ],
     "usage": {},
     "cost": 0,
     "session": null,
     "sessions": [
      {
       "id": "c-funnel-sql-plan",
       "role": "planner",
       "n": 1,
       "started_at": "2026-12-25T04:16:08+00:00",
       "state": "ended",
       "model": "claude-sonnet-5-5",
       "context": 18,
       "cost": 0.09,
       "tokens": 48000
      },
      {
       "id": "c-funnel-sql-work",
       "role": "worker",
       "n": 2,
       "started_at": "2026-12-25T04:46:08+00:00",
       "state": "ended",
       "model": "claude-sonnet-5-5",
       "context": 18,
       "cost": 0.09,
       "tokens": 48000
      },
      {
       "id": "c-funnel-sql-r1-review",
       "role": "reviewer",
       "n": 3,
       "started_at": "2026-12-25T06:36:08+00:00",
       "state": "ended",
       "model": "deepseek-v4 · opencode"
      },
      {
       "id": "c-funnel-sql-r1-fix",
       "role": "worker",
       "n": 4,
       "started_at": "2026-12-25T06:51:08+00:00",
       "state": "ended",
       "model": "claude-sonnet-5-5",
       "context": 41,
       "cost": 0.89,
       "tokens": 211000
      },
      {
       "id": "c-funnel-sql-r2-review",
       "role": "reviewer",
       "n": 5,
       "started_at": "2026-12-25T07:11:08+00:00",
       "state": "ended",
       "model": "deepseek-v4 · opencode"
      }
     ],
     "session_steps": {
      "items": [
       {
        "key": "plan",
        "kind": "claude",
        "sid": "c-funnel-sql-plan",
        "role": "planner",
        "step": 1,
        "round": null,
        "half": null,
        "label": "План",
        "started_at": "2026-12-25T04:16:08+00:00",
        "state": "ended"
       },
       {
        "key": "work",
        "kind": "claude",
        "sid": "c-funnel-sql-work",
        "role": "worker",
        "step": 3,
        "round": null,
        "half": null,
        "label": "Реализация",
        "started_at": "2026-12-25T04:46:08+00:00",
        "state": "ended"
       },
       {
        "key": "r1-review",
        "kind": "reviewer",
        "sid": "c-funnel-sql-r1-review",
        "role": "reviewer",
        "step": 5,
        "round": 1,
        "half": "review",
        "label": "р1 · ревью",
        "started_at": "2026-12-25T06:36:08+00:00",
        "state": "ended"
       },
       {
        "key": "r1-fix",
        "kind": "claude",
        "sid": "c-funnel-sql-r1-fix",
        "role": "worker",
        "step": 5,
        "round": 1,
        "half": "fix",
        "label": "р1 · правки",
        "started_at": "2026-12-25T06:51:08+00:00",
        "state": "ended"
       },
       {
        "key": "r2-review",
        "kind": "reviewer",
        "sid": "c-funnel-sql-r2-review",
        "role": "reviewer",
        "step": 5,
        "round": 2,
        "half": "review",
        "label": "р2 · ревью",
        "started_at": "2026-12-25T07:11:08+00:00",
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
     "state_at": "2026-12-25T07:36:08+00:00",
     "split_of": null,
     "split_into": [],
     "goal": "funnel-dashboard",
     "goal_round": 2,
     "goal_info": null,
     "created_at": "2026-12-25T05:06:08+00:00",
     "updated_at": "2026-12-25T07:36:08+00:00",
     "active_at": "2026-12-25T10:40:08+00:00",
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
     "id": "funnel-page",
     "title": "Страница дашборда воронки",
     "state": "merged",
     "label": "смержено",
     "kind": "task",
     "answer": null,
     "stage": 7,
     "skipped": [],
     "complexity": "complex",
     "pr": 305,
     "pr_state": "merged",
     "pr_url": "https://github.com/example/demo/pull/305",
     "rounds": 1,
     "max_rounds": 5,
     "allowed_paths": [],
     "tokens": 0,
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
      },
      {
       "step": 5,
       "minutes": 40,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 6,
       "minutes": 40,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 7,
       "minutes": 40,
       "human_minutes": 0,
       "cycles": {}
      }
     ],
     "usage": {},
     "cost": 0,
     "session": null,
     "sessions": [
      {
       "id": "c-funnel-page-plan",
       "role": "planner",
       "n": 1,
       "started_at": "2026-12-25T07:26:08+00:00",
       "state": "ended",
       "model": "claude-sonnet-5-5",
       "context": 18,
       "cost": 0.09,
       "tokens": 48000
      },
      {
       "id": "c-funnel-page-work",
       "role": "worker",
       "n": 2,
       "started_at": "2026-12-25T07:56:08+00:00",
       "state": "ended",
       "model": "claude-sonnet-5-5",
       "context": 18,
       "cost": 0.09,
       "tokens": 48000
      },
      {
       "id": "c-funnel-page-r1-review",
       "role": "reviewer",
       "n": 3,
       "started_at": "2026-12-25T09:46:08+00:00",
       "state": "ended",
       "model": "deepseek-v4 · opencode"
      },
      {
       "id": "c-funnel-page-r1-fix",
       "role": "worker",
       "n": 4,
       "started_at": "2026-12-25T10:01:08+00:00",
       "state": "ended",
       "model": "claude-sonnet-5-5",
       "context": 41,
       "cost": 0.89,
       "tokens": 211000
      },
      {
       "id": "c-funnel-page-r2-review",
       "role": "reviewer",
       "n": 5,
       "started_at": "2026-12-25T10:21:08+00:00",
       "state": "ended",
       "model": "deepseek-v4 · opencode"
      }
     ],
     "session_steps": {
      "items": [
       {
        "key": "plan",
        "kind": "claude",
        "sid": "c-funnel-page-plan",
        "role": "planner",
        "step": 1,
        "round": null,
        "half": null,
        "label": "План",
        "started_at": "2026-12-25T07:26:08+00:00",
        "state": "ended"
       },
       {
        "key": "work",
        "kind": "claude",
        "sid": "c-funnel-page-work",
        "role": "worker",
        "step": 3,
        "round": null,
        "half": null,
        "label": "Реализация",
        "started_at": "2026-12-25T07:56:08+00:00",
        "state": "ended"
       },
       {
        "key": "r1-review",
        "kind": "reviewer",
        "sid": "c-funnel-page-r1-review",
        "role": "reviewer",
        "step": 5,
        "round": 1,
        "half": "review",
        "label": "р1 · ревью",
        "started_at": "2026-12-25T09:46:08+00:00",
        "state": "ended"
       },
       {
        "key": "r1-fix",
        "kind": "claude",
        "sid": "c-funnel-page-r1-fix",
        "role": "worker",
        "step": 5,
        "round": 1,
        "half": "fix",
        "label": "р1 · правки",
        "started_at": "2026-12-25T10:01:08+00:00",
        "state": "ended"
       },
       {
        "key": "r2-review",
        "kind": "reviewer",
        "sid": "c-funnel-page-r2-review",
        "role": "reviewer",
        "step": 5,
        "round": 2,
        "half": "review",
        "label": "р2 · ревью",
        "started_at": "2026-12-25T10:21:08+00:00",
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
     "state_at": "2026-12-25T10:46:08+00:00",
     "split_of": null,
     "split_into": [],
     "goal": "funnel-dashboard",
     "goal_round": 3,
     "goal_info": null,
     "created_at": "2026-12-25T08:06:08+00:00",
     "updated_at": "2026-12-25T10:46:08+00:00",
     "active_at": "2026-12-25T11:40:08+00:00",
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
     "id": "funnel-alerts",
     "title": "Алерты при падении конверсии",
     "state": "merged",
     "label": "смержено",
     "kind": "task",
     "answer": null,
     "stage": 7,
     "skipped": [],
     "complexity": "complex",
     "pr": 306,
     "pr_state": "merged",
     "pr_url": "https://github.com/example/demo/pull/306",
     "rounds": 1,
     "max_rounds": 5,
     "allowed_paths": [],
     "tokens": 0,
     "cycles": {},
     "steps": [
      {
       "step": 0,
       "minutes": 37,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 1,
       "minutes": 37,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 2,
       "minutes": 37,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 3,
       "minutes": 37,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 4,
       "minutes": 37,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 5,
       "minutes": 37,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 6,
       "minutes": 37,
       "human_minutes": 0,
       "cycles": {}
      },
      {
       "step": 7,
       "minutes": 37,
       "human_minutes": 0,
       "cycles": {}
      }
     ],
     "usage": {},
     "cost": 0,
     "session": null,
     "sessions": [
      {
       "id": "c-funnel-alerts-plan",
       "role": "planner",
       "n": 1,
       "started_at": "2026-12-25T07:54:08+00:00",
       "state": "ended",
       "model": "claude-sonnet-5-5",
       "context": 18,
       "cost": 0.09,
       "tokens": 48000
      },
      {
       "id": "c-funnel-alerts-work",
       "role": "worker",
       "n": 2,
       "started_at": "2026-12-25T08:24:08+00:00",
       "state": "ended",
       "model": "claude-sonnet-5-5",
       "context": 18,
       "cost": 0.09,
       "tokens": 48000
      },
      {
       "id": "c-funnel-alerts-r1-review",
       "role": "reviewer",
       "n": 3,
       "started_at": "2026-12-25T10:14:08+00:00",
       "state": "ended",
       "model": "deepseek-v4 · opencode"
      },
      {
       "id": "c-funnel-alerts-r1-fix",
       "role": "worker",
       "n": 4,
       "started_at": "2026-12-25T10:29:08+00:00",
       "state": "ended",
       "model": "claude-sonnet-5-5",
       "context": 41,
       "cost": 0.89,
       "tokens": 211000
      },
      {
       "id": "c-funnel-alerts-r2-review",
       "role": "reviewer",
       "n": 5,
       "started_at": "2026-12-25T10:49:08+00:00",
       "state": "ended",
       "model": "deepseek-v4 · opencode"
      }
     ],
     "session_steps": {
      "items": [
       {
        "key": "plan",
        "kind": "claude",
        "sid": "c-funnel-alerts-plan",
        "role": "planner",
        "step": 1,
        "round": null,
        "half": null,
        "label": "План",
        "started_at": "2026-12-25T07:54:08+00:00",
        "state": "ended"
       },
       {
        "key": "work",
        "kind": "claude",
        "sid": "c-funnel-alerts-work",
        "role": "worker",
        "step": 3,
        "round": null,
        "half": null,
        "label": "Реализация",
        "started_at": "2026-12-25T08:24:08+00:00",
        "state": "ended"
       },
       {
        "key": "r1-review",
        "kind": "reviewer",
        "sid": "c-funnel-alerts-r1-review",
        "role": "reviewer",
        "step": 5,
        "round": 1,
        "half": "review",
        "label": "р1 · ревью",
        "started_at": "2026-12-25T10:14:08+00:00",
        "state": "ended"
       },
       {
        "key": "r1-fix",
        "kind": "claude",
        "sid": "c-funnel-alerts-r1-fix",
        "role": "worker",
        "step": 5,
        "round": 1,
        "half": "fix",
        "label": "р1 · правки",
        "started_at": "2026-12-25T10:29:08+00:00",
        "state": "ended"
       },
       {
        "key": "r2-review",
        "kind": "reviewer",
        "sid": "c-funnel-alerts-r2-review",
        "role": "reviewer",
        "step": 5,
        "round": 2,
        "half": "review",
        "label": "р2 · ревью",
        "started_at": "2026-12-25T10:49:08+00:00",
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
     "state_at": "2026-12-25T11:14:08+00:00",
     "split_of": null,
     "split_into": [],
     "goal": "funnel-dashboard",
     "goal_round": 3,
     "goal_info": null,
     "created_at": "2026-12-25T08:26:08+00:00",
     "updated_at": "2026-12-25T11:14:08+00:00",
     "active_at": "2026-12-25T11:46:08+00:00",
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
   "events": [],
   "now": "2026-12-25T13:26:08+00:00",
   "stats": null,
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
  }
 ]
} satisfies PanelState as PanelState;
