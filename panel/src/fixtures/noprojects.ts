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
 "projects": []
} satisfies PanelState as PanelState;
