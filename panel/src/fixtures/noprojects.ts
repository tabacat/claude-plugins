// Captured from the demo panel by `npm run fixtures`: do not edit.
import type { PanelState } from "../lib/types.ts";

export default {
 "version": "0.0.0",
 "lang": "ru",
 "service": true,
 "now": "2026-12-22T09:39:16+00:00",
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
    "fetched_at": "2026-12-22T09:38:16+00:00",
    "state": "pace",
    "windows": [
     {
      "id": "five_hour",
      "state": "ok",
      "used_percent": 34,
      "resets_at": "2026-12-22T11:39:16+00:00",
      "window_seconds": 18000,
      "started_at": "2026-12-22T06:39:16+00:00",
      "elapsed": 0.6,
      "target_percent": 60,
      "runs_out_at": null
     },
     {
      "id": "week",
      "state": "pace",
      "used_percent": 62,
      "resets_at": "2026-12-26T06:03:16+00:00",
      "window_seconds": 604800,
      "started_at": "2026-12-19T06:03:16+00:00",
      "elapsed": 0.45,
      "target_percent": 45,
      "runs_out_at": "2026-12-24T18:39:16+00:00"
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
    "fetched_at": "2026-12-22T09:36:16+00:00",
    "state": "out",
    "windows": [
     {
      "id": "five_hour",
      "state": "high",
      "used_percent": 93,
      "resets_at": "2026-12-22T11:09:16+00:00",
      "window_seconds": 18000,
      "started_at": "2026-12-22T06:09:16+00:00",
      "elapsed": 0.7,
      "target_percent": 70,
      "runs_out_at": null
     },
     {
      "id": "week",
      "state": "out",
      "used_percent": 100,
      "resets_at": "2026-12-23T19:15:16+00:00",
      "window_seconds": 604800,
      "started_at": "2026-12-16T19:15:16+00:00",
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
   }
  ]
 },
 "project_groups": [],
 "projects": []
} satisfies PanelState as PanelState;
