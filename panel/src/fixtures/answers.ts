// Captured from the demo panel by `npm run fixtures`: do not edit.
import type { Limits } from "../lib/types.ts";
import type { ConfigAnswer } from "../sections/project-settings/types.ts";
import type { MachineSettings, ToolsAnswer, VersionInfo } from "../sections/settings/types.ts";
import type { DailyReport } from "../sections/stats/stats.ts";
import type { UsageReport } from "../sections/usage/usage.ts";

export const capturedAt = "2026-12-25T13:26:09.058Z";

export const usage = {
 "period": "week",
 "since": "2026-12-21T05:00:00+00:00",
 "projects": [
  {
   "key": "analytics",
   "name": "analytics"
  },
  {
   "key": "billing-worker",
   "name": "billing-worker"
  },
  {
   "key": "design-tokens",
   "name": "design-tokens"
  },
  {
   "key": "docs-site",
   "name": "docs-site"
  },
  {
   "key": "infra",
   "name": "infra"
  },
  {
   "key": "mobile-app",
   "name": "mobile-app"
  },
  {
   "key": "shop-api",
   "name": "shop-api"
  }
 ],
 "unpriced": [],
 "totals": {
  "claude_tokens": 2986040,
  "opencode_tokens": 580680,
  "opencode_tasks": 8,
  "input": 393840,
  "output": 1009680,
  "cache_read": 34599200,
  "cache_write": 2163200,
  "cache_percent": 93,
  "cost": 66.3658
 },
 "rows": [
  {
   "project": "analytics",
   "name": "analytics",
   "tasks": [
    {
     "id": "funnel-events",
     "label": "funnel-events",
     "kind": "task",
     "model": "claude-opus-5-5",
     "cycles": 34,
     "input": 23400,
     "output": 58800,
     "cache_read": 1952000,
     "cache_write": 130000,
     "cost": 10.1265
    },
    {
     "id": "funnel-tests",
     "label": "funnel-tests",
     "kind": "task",
     "model": "claude-sonnet-5-5",
     "cycles": 47,
     "input": 35100,
     "output": 86100,
     "cache_read": 2745000,
     "cache_write": 197600,
     "cost": 2.9613
    },
    {
     "id": "funnel-sql",
     "label": "funnel-sql",
     "kind": "task",
     "model": "claude-sonnet-5-5",
     "cycles": 42,
     "input": 30600,
     "output": 75600,
     "cache_read": 2440000,
     "cache_write": 171600,
     "cost": 2.6013
    },
    {
     "id": "weekly-report",
     "label": "weekly-report",
     "kind": "task",
     "model": "claude-opus-5-5",
     "cycles": 13,
     "input": 4500,
     "output": 14700,
     "cache_read": 671000,
     "cache_write": 20800,
     "cost": 2.5665
    },
    {
     "id": "funnel-mart",
     "label": "funnel-mart",
     "kind": "task",
     "model": "claude-sonnet-5-5",
     "cycles": 31,
     "input": 20700,
     "output": 52500,
     "cache_read": 1769000,
     "cache_write": 114400,
     "cost": 1.8093
    },
    {
     "id": null,
     "label": "координатор",
     "kind": "coordinator",
     "model": "claude-sonnet-5-5",
     "cycles": 7,
     "input": 3240,
     "output": 9240,
     "cache_read": 366000,
     "cache_write": 16640,
     "cost": 0.3205
    },
    {
     "id": "funnel-tests",
     "label": "funnel-tests · ревью",
     "kind": "reviewer",
     "model": "deepseek-v4 · opencode",
     "cycles": 17,
     "input": 11340,
     "output": 28980,
     "cache_read": 988200,
     "cache_write": 62400,
     "cost": 0.0999
    },
    {
     "id": "funnel-events",
     "label": "funnel-events · ревью",
     "kind": "reviewer",
     "model": "deepseek-v4 · opencode",
     "cycles": 14,
     "input": 8100,
     "output": 21420,
     "cache_read": 768600,
     "cache_write": 43680,
     "cost": 0.074
    },
    {
     "id": "funnel-mart",
     "label": "funnel-mart · ревью",
     "kind": "reviewer",
     "model": "deepseek-v4 · opencode",
     "cycles": 13,
     "input": 7020,
     "output": 18900,
     "cache_read": 695400,
     "cache_write": 37440,
     "cost": 0.0654
    }
   ]
  },
  {
   "project": "shop-api",
   "name": "shop-api",
   "tasks": [
    {
     "id": "cache-cart-totals",
     "label": "cache-cart-totals",
     "kind": "task",
     "model": "claude-opus-5-5",
     "cycles": 26,
     "input": 16200,
     "output": 42000,
     "cache_read": 1464000,
     "cache_write": 88400,
     "cost": 7.2465
    },
    {
     "id": "login-rate-limit",
     "label": "login-rate-limit",
     "kind": "task",
     "model": "claude-opus-5-5",
     "cycles": 19,
     "input": 9900,
     "output": 27300,
     "cache_read": 1037000,
     "cache_write": 52000,
     "cost": 4.7265
    },
    {
     "id": "api-pagination-fix",
     "label": "api-pagination-fix",
     "kind": "task",
     "model": "claude-sonnet-5-5",
     "cycles": 33,
     "input": 22500,
     "output": 56700,
     "cache_read": 1891000,
     "cache_write": 124800,
     "cost": 1.9533
    },
    {
     "id": "cart-legacy-api",
     "label": "cart-legacy-api",
     "kind": "task",
     "model": "claude-sonnet-5-5",
     "cycles": 28,
     "input": 18000,
     "output": 46200,
     "cache_read": 1586000,
     "cache_write": 98800,
     "cost": 1.5933
    },
    {
     "id": "csv-export",
     "label": "csv-export",
     "kind": "task",
     "model": "claude-sonnet-5-5",
     "cycles": 27,
     "input": 17100,
     "output": 44100,
     "cache_read": 1525000,
     "cache_write": 93600,
     "cost": 1.5213
    },
    {
     "id": "orders-index",
     "label": "orders-index",
     "kind": "task",
     "model": "claude-sonnet-5-5",
     "cycles": 27,
     "input": 17100,
     "output": 44100,
     "cache_read": 1525000,
     "cache_write": 93600,
     "cost": 1.5213
    },
    {
     "id": null,
     "label": "координатор",
     "kind": "coordinator",
     "model": "claude-sonnet-5-5",
     "cycles": 7,
     "input": 3240,
     "output": 9240,
     "cache_read": 366000,
     "cache_write": 16640,
     "cost": 0.3205
    },
    {
     "id": "api-pagination-fix",
     "label": "api-pagination-fix · ревью",
     "kind": "reviewer",
     "model": "deepseek-v4 · opencode",
     "cycles": 13,
     "input": 7560,
     "output": 20160,
     "cache_read": 732000,
     "cache_write": 40560,
     "cost": 0.0697
    },
    {
     "id": "orders-index",
     "label": "orders-index · ревью",
     "kind": "reviewer",
     "model": "deepseek-v4 · opencode",
     "cycles": 11,
     "input": 5940,
     "output": 16380,
     "cache_read": 622200,
     "cache_write": 31200,
     "cost": 0.0567
    },
    {
     "id": "login-rate-limit",
     "label": "login-rate-limit · ревью",
     "kind": "reviewer",
     "model": "deepseek-v4 · opencode",
     "cycles": 9,
     "input": 3780,
     "output": 11340,
     "cache_read": 475800,
     "cache_write": 18720,
     "cost": 0.0394
    }
   ]
  },
  {
   "project": "billing-worker",
   "name": "billing-worker",
   "tasks": [
    {
     "id": "invoice-pdf",
     "label": "invoice-pdf",
     "kind": "task",
     "model": "claude-opus-5-5",
     "cycles": 47,
     "input": 35100,
     "output": 86100,
     "cache_read": 2745000,
     "cache_write": 197600,
     "cost": 14.8065
    },
    {
     "id": "invoice-pdf",
     "label": "invoice-pdf · ревью",
     "kind": "reviewer",
     "model": "deepseek-v4 · opencode",
     "cycles": 17,
     "input": 11340,
     "output": 28980,
     "cache_read": 988200,
     "cache_write": 62400,
     "cost": 0.0999
    }
   ]
  },
  {
   "project": "mobile-app",
   "name": "mobile-app",
   "tasks": [
    {
     "id": "push-settings",
     "label": "push-settings",
     "kind": "task",
     "model": "claude-opus-5-5",
     "cycles": 17,
     "input": 8100,
     "output": 23100,
     "cache_read": 915000,
     "cache_write": 41600,
     "cost": 4.0065
    },
    {
     "id": "dark-mode",
     "label": "dark-mode",
     "kind": "task",
     "model": "claude-sonnet-5-5",
     "cycles": 45,
     "input": 33300,
     "output": 81900,
     "cache_read": 2623000,
     "cache_write": 187200,
     "cost": 2.8173
    },
    {
     "id": "offline-cache",
     "label": "offline-cache",
     "kind": "task",
     "model": "claude-sonnet-5-5",
     "cycles": 38,
     "input": 27000,
     "output": 67200,
     "cache_read": 2196000,
     "cache_write": 150800,
     "cost": 2.3133
    },
    {
     "id": "offline-cache",
     "label": "offline-cache · ревью",
     "kind": "reviewer",
     "model": "deepseek-v4 · opencode",
     "cycles": 15,
     "input": 9180,
     "output": 23940,
     "cache_read": 841800,
     "cache_write": 49920,
     "cost": 0.0826
    }
   ]
  },
  {
   "project": "docs-site",
   "name": "docs-site",
   "tasks": [
    {
     "id": "search-index-rebuild",
     "label": "search-index-rebuild",
     "kind": "task",
     "model": "claude-opus-5-5",
     "cycles": 13,
     "input": 4500,
     "output": 14700,
     "cache_read": 671000,
     "cache_write": 20800,
     "cost": 2.5665
    }
   ]
  }
 ]
} satisfies UsageReport as UsageReport;

export const daily = {
 "days": 30,
 "rows": [
  {
   "date": "2026-11-26",
   "created": 5,
   "finished": 1,
   "cancelled": 0,
   "cost": {
    "planner": 0.8,
    "designer": 0.24,
    "worker": 2.4,
    "reviewer": 0.62,
    "coordinator": 0.1
   },
   "tokens": {
    "planner": 64000,
    "designer": 32000,
    "worker": 256000,
    "reviewer": 50000,
    "coordinator": 8000
   },
   "finished_tokens": {
    "planner": 35000,
    "designer": 12000,
    "worker": 140000,
    "reviewer": 25000
   },
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "tokens": 64000,
      "cost": 0.8
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "tokens": 32000,
      "cost": 0.24
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "tokens": 204800,
      "cost": 1.92
     },
     "claude-sonnet-5-5": {
      "tokens": 51200,
      "cost": 0.48
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "tokens": 50000,
      "cost": 0.62
     }
    },
    "coordinator": {
     "claude-sonnet-5-5": {
      "tokens": 8000,
      "cost": 0.1
     }
    }
   },
   "cache": {
    "input": 28000,
    "cache_read": 1220000,
    "cache_write": 60000
   },
   "cache_claude": {
    "input": 21400,
    "cache_read": 940000,
    "cache_write": 45000
   },
   "cache_reviewer": {
    "input": 6600,
    "cache_read": 280000,
    "cache_write": 15000
   },
   "lines": {
    "added": 780,
    "deleted": 200,
    "prs": 1,
    "kinds": {
     "code": 390,
     "tests": 195,
     "docs": 78,
     "other": 117
    }
   }
  },
  {
   "date": "2026-11-27",
   "created": 3,
   "finished": 4,
   "cancelled": 0,
   "cost": {
    "planner": 0.45,
    "designer": 0.03,
    "worker": 1.35,
    "reviewer": 0.34,
    "coordinator": 0.1
   },
   "tokens": {
    "planner": 43000,
    "designer": 4000,
    "worker": 172000,
    "reviewer": 32500,
    "coordinator": 8000
   },
   "finished_tokens": {
    "planner": 140000,
    "designer": 48000,
    "worker": 560000,
    "reviewer": 100000
   },
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "tokens": 43000,
      "cost": 0.45
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "tokens": 4000,
      "cost": 0.03
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "tokens": 137600,
      "cost": 1.08
     },
     "claude-sonnet-5-5": {
      "tokens": 34400,
      "cost": 0.27
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "tokens": 32500,
      "cost": 0.34
     }
    },
    "coordinator": {
     "claude-sonnet-5-5": {
      "tokens": 8000,
      "cost": 0.1
     }
    }
   },
   "cache": {
    "input": 21000,
    "cache_read": 940000,
    "cache_write": 60000
   },
   "cache_claude": {
    "input": 15800,
    "cache_read": 730000,
    "cache_write": 45000
   },
   "cache_reviewer": {
    "input": 5200,
    "cache_read": 210000,
    "cache_write": 15000
   },
   "lines": {
    "added": 360,
    "deleted": 95,
    "prs": 4,
    "kinds": {
     "code": 180,
     "tests": 90,
     "docs": 36,
     "other": 54
    }
   }
  },
  {
   "date": "2026-11-28",
   "created": 2,
   "finished": 3,
   "cancelled": 0,
   "cost": {
    "planner": 0.65,
    "designer": 0.15,
    "worker": 1.95,
    "reviewer": 0.5,
    "coordinator": 0.1
   },
   "tokens": {
    "planner": 55000,
    "designer": 20000,
    "worker": 220000,
    "reviewer": 42500,
    "coordinator": 8000
   },
   "finished_tokens": {
    "planner": 105000,
    "designer": 36000,
    "worker": 420000,
    "reviewer": 75000
   },
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "tokens": 55000,
      "cost": 0.65
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "tokens": 20000,
      "cost": 0.15
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "tokens": 176000,
      "cost": 1.56
     },
     "claude-sonnet-5-5": {
      "tokens": 44000,
      "cost": 0.39
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "tokens": 42500,
      "cost": 0.5
     }
    },
    "coordinator": {
     "claude-sonnet-5-5": {
      "tokens": 8000,
      "cost": 0.1
     }
    }
   },
   "cache": {
    "input": 25000,
    "cache_read": 1100000,
    "cache_write": 60000
   },
   "cache_claude": {
    "input": 19000,
    "cache_read": 850000,
    "cache_write": 45000
   },
   "cache_reviewer": {
    "input": 6000,
    "cache_read": 250000,
    "cache_write": 15000
   },
   "lines": {
    "added": 600,
    "deleted": 155,
    "prs": 3,
    "kinds": {
     "code": 300,
     "tests": 150,
     "docs": 60,
     "other": 90
    }
   }
  },
  {
   "date": "2026-11-29",
   "created": 6,
   "finished": 2,
   "cancelled": 0,
   "cost": {
    "planner": 0.85,
    "designer": 0.27,
    "worker": 2.55,
    "reviewer": 0.66,
    "coordinator": 0.1
   },
   "tokens": {
    "planner": 67000,
    "designer": 36000,
    "worker": 268000,
    "reviewer": 52500,
    "coordinator": 8000
   },
   "finished_tokens": {
    "planner": 70000,
    "designer": 24000,
    "worker": 280000,
    "reviewer": 50000
   },
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "tokens": 67000,
      "cost": 0.85
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "tokens": 36000,
      "cost": 0.27
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "tokens": 214400,
      "cost": 2.04
     },
     "claude-sonnet-5-5": {
      "tokens": 53600,
      "cost": 0.51
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "tokens": 52500,
      "cost": 0.66
     }
    },
    "coordinator": {
     "claude-sonnet-5-5": {
      "tokens": 8000,
      "cost": 0.1
     }
    }
   },
   "cache": {
    "input": 29000,
    "cache_read": 1260000,
    "cache_write": 60000
   },
   "cache_claude": {
    "input": 22200,
    "cache_read": 970000,
    "cache_write": 45000
   },
   "cache_reviewer": {
    "input": 6800,
    "cache_read": 290000,
    "cache_write": 15000
   },
   "lines": {
    "added": 840,
    "deleted": 215,
    "prs": 2,
    "kinds": {
     "code": 420,
     "tests": 210,
     "docs": 84,
     "other": 126
    }
   }
  },
  {
   "date": "2026-11-30",
   "created": 4,
   "finished": 5,
   "cancelled": 0,
   "cost": {
    "planner": 0.5,
    "designer": 0.06,
    "worker": 1.5,
    "reviewer": 0.38,
    "coordinator": 0.1
   },
   "tokens": {
    "planner": 46000,
    "designer": 8000,
    "worker": 184000,
    "reviewer": 35000,
    "coordinator": 8000
   },
   "finished_tokens": {
    "planner": 175000,
    "designer": 60000,
    "worker": 700000,
    "reviewer": 125000
   },
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "tokens": 46000,
      "cost": 0.5
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "tokens": 8000,
      "cost": 0.06
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "tokens": 147200,
      "cost": 1.2
     },
     "claude-sonnet-5-5": {
      "tokens": 36800,
      "cost": 0.3
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "tokens": 35000,
      "cost": 0.38
     }
    },
    "coordinator": {
     "claude-sonnet-5-5": {
      "tokens": 8000,
      "cost": 0.1
     }
    }
   },
   "cache": {
    "input": 22000,
    "cache_read": 980000,
    "cache_write": 60000
   },
   "cache_claude": {
    "input": 16600,
    "cache_read": 760000,
    "cache_write": 45000
   },
   "cache_reviewer": {
    "input": 5400,
    "cache_read": 220000,
    "cache_write": 15000
   },
   "lines": {
    "added": 420,
    "deleted": 110,
    "prs": 5,
    "kinds": {
     "code": 210,
     "tests": 105,
     "docs": 42,
     "other": 63
    }
   }
  },
  {
   "date": "2026-12-01",
   "created": 3,
   "finished": 4,
   "cancelled": 0,
   "cost": {
    "planner": 0.7,
    "designer": 0.18,
    "worker": 2.1,
    "reviewer": 0.54,
    "coordinator": 0.1
   },
   "tokens": {
    "planner": 58000,
    "designer": 24000,
    "worker": 232000,
    "reviewer": 45000,
    "coordinator": 8000
   },
   "finished_tokens": {
    "planner": 140000,
    "designer": 48000,
    "worker": 560000,
    "reviewer": 100000
   },
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "tokens": 58000,
      "cost": 0.7
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "tokens": 24000,
      "cost": 0.18
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "tokens": 185600,
      "cost": 1.68
     },
     "claude-sonnet-5-5": {
      "tokens": 46400,
      "cost": 0.42
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "tokens": 45000,
      "cost": 0.54
     }
    },
    "coordinator": {
     "claude-sonnet-5-5": {
      "tokens": 8000,
      "cost": 0.1
     }
    }
   },
   "cache": {
    "input": 26000,
    "cache_read": 1140000,
    "cache_write": 60000
   },
   "cache_claude": {
    "input": 19800,
    "cache_read": 880000,
    "cache_write": 45000
   },
   "cache_reviewer": {
    "input": 6200,
    "cache_read": 260000,
    "cache_write": 15000
   },
   "lines": {
    "added": 660,
    "deleted": 170,
    "prs": 4,
    "kinds": {
     "code": 330,
     "tests": 165,
     "docs": 66,
     "other": 99
    }
   }
  },
  {
   "date": "2026-12-02",
   "created": 2,
   "finished": 3,
   "cancelled": 0,
   "cost": {
    "planner": 0.9,
    "designer": 0.3,
    "worker": 2.7,
    "reviewer": 0.7,
    "coordinator": 0.1
   },
   "tokens": {
    "planner": 70000,
    "designer": 40000,
    "worker": 280000,
    "reviewer": 55000,
    "coordinator": 8000
   },
   "finished_tokens": {
    "planner": 105000,
    "designer": 36000,
    "worker": 420000,
    "reviewer": 75000
   },
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "tokens": 70000,
      "cost": 0.9
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "tokens": 40000,
      "cost": 0.3
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "tokens": 224000,
      "cost": 2.16
     },
     "claude-sonnet-5-5": {
      "tokens": 56000,
      "cost": 0.54
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "tokens": 55000,
      "cost": 0.7
     }
    },
    "coordinator": {
     "claude-sonnet-5-5": {
      "tokens": 8000,
      "cost": 0.1
     }
    }
   },
   "cache": {
    "input": 30000,
    "cache_read": 1300000,
    "cache_write": 60000
   },
   "cache_claude": {
    "input": 23000,
    "cache_read": 1000000,
    "cache_write": 45000
   },
   "cache_reviewer": {
    "input": 7000,
    "cache_read": 300000,
    "cache_write": 15000
   },
   "lines": {
    "added": 900,
    "deleted": 230,
    "prs": 3,
    "kinds": {
     "code": 450,
     "tests": 225,
     "docs": 90,
     "other": 135
    }
   }
  },
  {
   "date": "2026-12-03",
   "created": 5,
   "finished": 1,
   "cancelled": 0,
   "cost": {
    "planner": 0.55,
    "designer": 0.09,
    "worker": 1.65,
    "reviewer": 0.42,
    "coordinator": 0.1
   },
   "tokens": {
    "planner": 49000,
    "designer": 12000,
    "worker": 196000,
    "reviewer": 37500,
    "coordinator": 8000
   },
   "finished_tokens": {
    "planner": 35000,
    "designer": 12000,
    "worker": 140000,
    "reviewer": 25000
   },
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "tokens": 49000,
      "cost": 0.55
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "tokens": 12000,
      "cost": 0.09
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "tokens": 156800,
      "cost": 1.32
     },
     "claude-sonnet-5-5": {
      "tokens": 39200,
      "cost": 0.33
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "tokens": 37500,
      "cost": 0.42
     }
    },
    "coordinator": {
     "claude-sonnet-5-5": {
      "tokens": 8000,
      "cost": 0.1
     }
    }
   },
   "cache": {
    "input": 23000,
    "cache_read": 1020000,
    "cache_write": 60000
   },
   "cache_claude": {
    "input": 17400,
    "cache_read": 790000,
    "cache_write": 45000
   },
   "cache_reviewer": {
    "input": 5600,
    "cache_read": 230000,
    "cache_write": 15000
   },
   "lines": {
    "added": 480,
    "deleted": 125,
    "prs": 1,
    "kinds": {
     "code": 240,
     "tests": 120,
     "docs": 48,
     "other": 72
    }
   }
  },
  {
   "date": "2026-12-04",
   "created": 4,
   "finished": 5,
   "cancelled": 0,
   "cost": {
    "planner": 0.75,
    "designer": 0.21,
    "worker": 2.25,
    "reviewer": 0.58,
    "coordinator": 0.1
   },
   "tokens": {
    "planner": 61000,
    "designer": 28000,
    "worker": 244000,
    "reviewer": 47500,
    "coordinator": 8000
   },
   "finished_tokens": {
    "planner": 175000,
    "designer": 60000,
    "worker": 700000,
    "reviewer": 125000
   },
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "tokens": 61000,
      "cost": 0.75
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "tokens": 28000,
      "cost": 0.21
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "tokens": 195200,
      "cost": 1.8
     },
     "claude-sonnet-5-5": {
      "tokens": 48800,
      "cost": 0.45
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "tokens": 47500,
      "cost": 0.58
     }
    },
    "coordinator": {
     "claude-sonnet-5-5": {
      "tokens": 8000,
      "cost": 0.1
     }
    }
   },
   "cache": {
    "input": 27000,
    "cache_read": 1180000,
    "cache_write": 60000
   },
   "cache_claude": {
    "input": 20600,
    "cache_read": 910000,
    "cache_write": 45000
   },
   "cache_reviewer": {
    "input": 6400,
    "cache_read": 270000,
    "cache_write": 15000
   },
   "lines": {
    "added": 720,
    "deleted": 185,
    "prs": 5,
    "kinds": {
     "code": 360,
     "tests": 180,
     "docs": 72,
     "other": 108
    }
   }
  },
  {
   "date": "2026-12-05",
   "created": 2,
   "finished": 3,
   "cancelled": 0,
   "cost": {
    "planner": 0.4,
    "designer": 0,
    "worker": 1.2,
    "reviewer": 0.3,
    "coordinator": 0.1
   },
   "tokens": {
    "planner": 40000,
    "designer": 0,
    "worker": 160000,
    "reviewer": 30000,
    "coordinator": 8000
   },
   "finished_tokens": {
    "planner": 105000,
    "designer": 36000,
    "worker": 420000,
    "reviewer": 75000
   },
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "tokens": 40000,
      "cost": 0.4
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "tokens": 128000,
      "cost": 0.96
     },
     "claude-sonnet-5-5": {
      "tokens": 32000,
      "cost": 0.24
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "tokens": 30000,
      "cost": 0.3
     }
    },
    "coordinator": {
     "claude-sonnet-5-5": {
      "tokens": 8000,
      "cost": 0.1
     }
    }
   },
   "cache": {
    "input": 20000,
    "cache_read": 900000,
    "cache_write": 60000
   },
   "cache_claude": {
    "input": 15000,
    "cache_read": 700000,
    "cache_write": 45000
   },
   "cache_reviewer": {
    "input": 5000,
    "cache_read": 200000,
    "cache_write": 15000
   },
   "lines": {
    "added": 300,
    "deleted": 80,
    "prs": 3,
    "kinds": {
     "code": 150,
     "tests": 75,
     "docs": 30,
     "other": 45
    }
   }
  },
  {
   "date": "2026-12-06",
   "created": 6,
   "finished": 2,
   "cancelled": 1,
   "cost": {
    "planner": 0.6,
    "designer": 0.12,
    "worker": 1.8,
    "reviewer": 0.46,
    "coordinator": 0.1
   },
   "tokens": {
    "planner": 52000,
    "designer": 16000,
    "worker": 208000,
    "reviewer": 40000,
    "coordinator": 8000
   },
   "finished_tokens": {
    "planner": 70000,
    "designer": 24000,
    "worker": 280000,
    "reviewer": 50000
   },
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "tokens": 52000,
      "cost": 0.6
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "tokens": 16000,
      "cost": 0.12
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "tokens": 166400,
      "cost": 1.44
     },
     "claude-sonnet-5-5": {
      "tokens": 41600,
      "cost": 0.36
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "tokens": 40000,
      "cost": 0.46
     }
    },
    "coordinator": {
     "claude-sonnet-5-5": {
      "tokens": 8000,
      "cost": 0.1
     }
    }
   },
   "cache": {
    "input": 24000,
    "cache_read": 1060000,
    "cache_write": 60000
   },
   "cache_claude": {
    "input": 18200,
    "cache_read": 820000,
    "cache_write": 45000
   },
   "cache_reviewer": {
    "input": 5800,
    "cache_read": 240000,
    "cache_write": 15000
   },
   "lines": {
    "added": 540,
    "deleted": 140,
    "prs": 2,
    "kinds": {
     "code": 270,
     "tests": 135,
     "docs": 54,
     "other": 81
    }
   }
  },
  {
   "date": "2026-12-07",
   "created": 5,
   "finished": 1,
   "cancelled": 0,
   "cost": {
    "planner": 0.8,
    "designer": 0.24,
    "worker": 2.4,
    "reviewer": 0.62,
    "coordinator": 0.1
   },
   "tokens": {
    "planner": 64000,
    "designer": 32000,
    "worker": 256000,
    "reviewer": 50000,
    "coordinator": 8000
   },
   "finished_tokens": {
    "planner": 35000,
    "designer": 12000,
    "worker": 140000,
    "reviewer": 25000
   },
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "tokens": 64000,
      "cost": 0.8
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "tokens": 32000,
      "cost": 0.24
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "tokens": 204800,
      "cost": 1.92
     },
     "claude-sonnet-5-5": {
      "tokens": 51200,
      "cost": 0.48
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "tokens": 50000,
      "cost": 0.62
     }
    },
    "coordinator": {
     "claude-sonnet-5-5": {
      "tokens": 8000,
      "cost": 0.1
     }
    }
   },
   "cache": {
    "input": 28000,
    "cache_read": 1220000,
    "cache_write": 60000
   },
   "cache_claude": {
    "input": 21400,
    "cache_read": 940000,
    "cache_write": 45000
   },
   "cache_reviewer": {
    "input": 6600,
    "cache_read": 280000,
    "cache_write": 15000
   },
   "lines": {
    "added": 780,
    "deleted": 200,
    "prs": 1,
    "kinds": {
     "code": 390,
     "tests": 195,
     "docs": 78,
     "other": 117
    }
   }
  },
  {
   "date": "2026-12-08",
   "created": 3,
   "finished": 4,
   "cancelled": 0,
   "cost": {
    "planner": 0.45,
    "designer": 0.03,
    "worker": 1.35,
    "reviewer": 0.34,
    "coordinator": 0.1
   },
   "tokens": {
    "planner": 43000,
    "designer": 4000,
    "worker": 172000,
    "reviewer": 32500,
    "coordinator": 8000
   },
   "finished_tokens": {
    "planner": 140000,
    "designer": 48000,
    "worker": 560000,
    "reviewer": 100000
   },
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "tokens": 43000,
      "cost": 0.45
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "tokens": 4000,
      "cost": 0.03
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "tokens": 137600,
      "cost": 1.08
     },
     "claude-sonnet-5-5": {
      "tokens": 34400,
      "cost": 0.27
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "tokens": 32500,
      "cost": 0.34
     }
    },
    "coordinator": {
     "claude-sonnet-5-5": {
      "tokens": 8000,
      "cost": 0.1
     }
    }
   },
   "cache": {
    "input": 21000,
    "cache_read": 940000,
    "cache_write": 60000
   },
   "cache_claude": {
    "input": 15800,
    "cache_read": 730000,
    "cache_write": 45000
   },
   "cache_reviewer": {
    "input": 5200,
    "cache_read": 210000,
    "cache_write": 15000
   },
   "lines": {
    "added": 360,
    "deleted": 95,
    "prs": 4,
    "kinds": {
     "code": 180,
     "tests": 90,
     "docs": 36,
     "other": 54
    }
   }
  },
  {
   "date": "2026-12-09",
   "created": 2,
   "finished": 3,
   "cancelled": 0,
   "cost": {
    "planner": 0.65,
    "designer": 0.15,
    "worker": 1.95,
    "reviewer": 0.5,
    "coordinator": 0.1
   },
   "tokens": {
    "planner": 55000,
    "designer": 20000,
    "worker": 220000,
    "reviewer": 42500,
    "coordinator": 8000
   },
   "finished_tokens": {
    "planner": 105000,
    "designer": 36000,
    "worker": 420000,
    "reviewer": 75000
   },
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "tokens": 55000,
      "cost": 0.65
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "tokens": 20000,
      "cost": 0.15
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "tokens": 176000,
      "cost": 1.56
     },
     "claude-sonnet-5-5": {
      "tokens": 44000,
      "cost": 0.39
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "tokens": 42500,
      "cost": 0.5
     }
    },
    "coordinator": {
     "claude-sonnet-5-5": {
      "tokens": 8000,
      "cost": 0.1
     }
    }
   },
   "cache": {
    "input": 25000,
    "cache_read": 1100000,
    "cache_write": 60000
   },
   "cache_claude": {
    "input": 19000,
    "cache_read": 850000,
    "cache_write": 45000
   },
   "cache_reviewer": {
    "input": 6000,
    "cache_read": 250000,
    "cache_write": 15000
   },
   "lines": {
    "added": 600,
    "deleted": 155,
    "prs": 3,
    "kinds": {
     "code": 300,
     "tests": 150,
     "docs": 60,
     "other": 90
    }
   }
  },
  {
   "date": "2026-12-10",
   "created": 6,
   "finished": 2,
   "cancelled": 0,
   "cost": {
    "planner": 0.85,
    "designer": 0.27,
    "worker": 2.55,
    "reviewer": 0.66,
    "coordinator": 0.1
   },
   "tokens": {
    "planner": 67000,
    "designer": 36000,
    "worker": 268000,
    "reviewer": 52500,
    "coordinator": 8000
   },
   "finished_tokens": {
    "planner": 70000,
    "designer": 24000,
    "worker": 280000,
    "reviewer": 50000
   },
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "tokens": 67000,
      "cost": 0.85
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "tokens": 36000,
      "cost": 0.27
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "tokens": 214400,
      "cost": 2.04
     },
     "claude-sonnet-5-5": {
      "tokens": 53600,
      "cost": 0.51
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "tokens": 52500,
      "cost": 0.66
     }
    },
    "coordinator": {
     "claude-sonnet-5-5": {
      "tokens": 8000,
      "cost": 0.1
     }
    }
   },
   "cache": {
    "input": 29000,
    "cache_read": 1260000,
    "cache_write": 60000
   },
   "cache_claude": {
    "input": 22200,
    "cache_read": 970000,
    "cache_write": 45000
   },
   "cache_reviewer": {
    "input": 6800,
    "cache_read": 290000,
    "cache_write": 15000
   },
   "lines": {
    "added": 840,
    "deleted": 215,
    "prs": 2,
    "kinds": {
     "code": 420,
     "tests": 210,
     "docs": 84,
     "other": 126
    }
   }
  },
  {
   "date": "2026-12-11",
   "created": 4,
   "finished": 5,
   "cancelled": 0,
   "cost": {
    "planner": 0.5,
    "designer": 0.06,
    "worker": 1.5,
    "reviewer": 0.38,
    "coordinator": 0.1
   },
   "tokens": {
    "planner": 46000,
    "designer": 8000,
    "worker": 184000,
    "reviewer": 35000,
    "coordinator": 8000
   },
   "finished_tokens": {
    "planner": 140000,
    "designer": 48000,
    "worker": 560000,
    "reviewer": 100000
   },
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "tokens": 46000,
      "cost": 0.5
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "tokens": 8000,
      "cost": 0.06
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "tokens": 147200,
      "cost": 1.2
     },
     "claude-sonnet-5-5": {
      "tokens": 36800,
      "cost": 0.3
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "tokens": 35000,
      "cost": 0.38
     }
    },
    "coordinator": {
     "claude-sonnet-5-5": {
      "tokens": 8000,
      "cost": 0.1
     }
    }
   },
   "cache": {
    "input": 22000,
    "cache_read": 980000,
    "cache_write": 60000
   },
   "cache_claude": {
    "input": 16600,
    "cache_read": 760000,
    "cache_write": 45000
   },
   "cache_reviewer": {
    "input": 5400,
    "cache_read": 220000,
    "cache_write": 15000
   },
   "lines": {
    "added": 420,
    "deleted": 110,
    "prs": 5,
    "kinds": {
     "code": 210,
     "tests": 105,
     "docs": 42,
     "other": 63
    }
   }
  },
  {
   "date": "2026-12-12",
   "created": 3,
   "finished": 4,
   "cancelled": 0,
   "cost": {
    "planner": 0.7,
    "designer": 0.18,
    "worker": 2.1,
    "reviewer": 0.54,
    "coordinator": 0.1
   },
   "tokens": {
    "planner": 58000,
    "designer": 24000,
    "worker": 232000,
    "reviewer": 45000,
    "coordinator": 8000
   },
   "finished_tokens": {
    "planner": 112000,
    "designer": 38400,
    "worker": 448000,
    "reviewer": 80000
   },
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "tokens": 58000,
      "cost": 0.7
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "tokens": 24000,
      "cost": 0.18
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "tokens": 185600,
      "cost": 1.68
     },
     "claude-sonnet-5-5": {
      "tokens": 46400,
      "cost": 0.42
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "tokens": 45000,
      "cost": 0.54
     }
    },
    "coordinator": {
     "claude-sonnet-5-5": {
      "tokens": 8000,
      "cost": 0.1
     }
    }
   },
   "cache": {
    "input": 26000,
    "cache_read": 1140000,
    "cache_write": 60000
   },
   "cache_claude": {
    "input": 19800,
    "cache_read": 880000,
    "cache_write": 45000
   },
   "cache_reviewer": {
    "input": 6200,
    "cache_read": 260000,
    "cache_write": 15000
   },
   "lines": {
    "added": 660,
    "deleted": 170,
    "prs": 4,
    "kinds": {
     "code": 330,
     "tests": 165,
     "docs": 66,
     "other": 99
    }
   }
  },
  {
   "date": "2026-12-13",
   "created": 2,
   "finished": 3,
   "cancelled": 0,
   "cost": {
    "planner": 0.9,
    "designer": 0.3,
    "worker": 2.7,
    "reviewer": 0.7,
    "coordinator": 0.1
   },
   "tokens": {
    "planner": 70000,
    "designer": 40000,
    "worker": 280000,
    "reviewer": 55000,
    "coordinator": 8000
   },
   "finished_tokens": {
    "planner": 84000,
    "designer": 28800,
    "worker": 336000,
    "reviewer": 60000
   },
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "tokens": 70000,
      "cost": 0.9
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "tokens": 40000,
      "cost": 0.3
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "tokens": 224000,
      "cost": 2.16
     },
     "claude-sonnet-5-5": {
      "tokens": 56000,
      "cost": 0.54
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "tokens": 55000,
      "cost": 0.7
     }
    },
    "coordinator": {
     "claude-sonnet-5-5": {
      "tokens": 8000,
      "cost": 0.1
     }
    }
   },
   "cache": {
    "input": 30000,
    "cache_read": 1300000,
    "cache_write": 60000
   },
   "cache_claude": {
    "input": 23000,
    "cache_read": 1000000,
    "cache_write": 45000
   },
   "cache_reviewer": {
    "input": 7000,
    "cache_read": 300000,
    "cache_write": 15000
   },
   "lines": {
    "added": 900,
    "deleted": 230,
    "prs": 3,
    "kinds": {
     "code": 450,
     "tests": 225,
     "docs": 90,
     "other": 135
    }
   }
  },
  {
   "date": "2026-12-14",
   "created": 5,
   "finished": 1,
   "cancelled": 0,
   "cost": {
    "planner": 0.55,
    "designer": 0.09,
    "worker": 1.65,
    "reviewer": 0.42,
    "coordinator": 0.1
   },
   "tokens": {
    "planner": 49000,
    "designer": 12000,
    "worker": 196000,
    "reviewer": 37500,
    "coordinator": 8000
   },
   "finished_tokens": {
    "planner": 28000,
    "designer": 9600,
    "worker": 112000,
    "reviewer": 20000
   },
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "tokens": 49000,
      "cost": 0.55
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "tokens": 12000,
      "cost": 0.09
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "tokens": 156800,
      "cost": 1.32
     },
     "claude-sonnet-5-5": {
      "tokens": 39200,
      "cost": 0.33
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "tokens": 37500,
      "cost": 0.42
     }
    },
    "coordinator": {
     "claude-sonnet-5-5": {
      "tokens": 8000,
      "cost": 0.1
     }
    }
   },
   "cache": {
    "input": 23000,
    "cache_read": 1020000,
    "cache_write": 60000
   },
   "cache_claude": {
    "input": 17400,
    "cache_read": 790000,
    "cache_write": 45000
   },
   "cache_reviewer": {
    "input": 5600,
    "cache_read": 230000,
    "cache_write": 15000
   },
   "lines": {
    "added": 480,
    "deleted": 125,
    "prs": 1,
    "kinds": {
     "code": 240,
     "tests": 120,
     "docs": 48,
     "other": 72
    }
   }
  },
  {
   "date": "2026-12-15",
   "created": 4,
   "finished": 5,
   "cancelled": 0,
   "cost": {
    "planner": 0.75,
    "designer": 0.21,
    "worker": 2.25,
    "reviewer": 0.58,
    "coordinator": 0.1
   },
   "tokens": {
    "planner": 61000,
    "designer": 28000,
    "worker": 244000,
    "reviewer": 47500,
    "coordinator": 8000
   },
   "finished_tokens": {
    "planner": 140000,
    "designer": 48000,
    "worker": 560000,
    "reviewer": 100000
   },
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "tokens": 61000,
      "cost": 0.75
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "tokens": 28000,
      "cost": 0.21
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "tokens": 195200,
      "cost": 1.8
     },
     "claude-sonnet-5-5": {
      "tokens": 48800,
      "cost": 0.45
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "tokens": 47500,
      "cost": 0.58
     }
    },
    "coordinator": {
     "claude-sonnet-5-5": {
      "tokens": 8000,
      "cost": 0.1
     }
    }
   },
   "cache": {
    "input": 27000,
    "cache_read": 1180000,
    "cache_write": 60000
   },
   "cache_claude": {
    "input": 20600,
    "cache_read": 910000,
    "cache_write": 45000
   },
   "cache_reviewer": {
    "input": 6400,
    "cache_read": 270000,
    "cache_write": 15000
   },
   "lines": {
    "added": 720,
    "deleted": 185,
    "prs": 5,
    "kinds": {
     "code": 360,
     "tests": 180,
     "docs": 72,
     "other": 108
    }
   }
  },
  {
   "date": "2026-12-16",
   "created": 2,
   "finished": 3,
   "cancelled": 0,
   "cost": {
    "planner": 0.4,
    "designer": 0,
    "worker": 1.2,
    "reviewer": 0.3,
    "coordinator": 0.1
   },
   "tokens": {
    "planner": 40000,
    "designer": 0,
    "worker": 160000,
    "reviewer": 30000,
    "coordinator": 8000
   },
   "finished_tokens": {
    "planner": 84000,
    "designer": 28800,
    "worker": 336000,
    "reviewer": 60000
   },
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "tokens": 40000,
      "cost": 0.4
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "tokens": 128000,
      "cost": 0.96
     },
     "claude-sonnet-5-5": {
      "tokens": 32000,
      "cost": 0.24
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "tokens": 30000,
      "cost": 0.3
     }
    },
    "coordinator": {
     "claude-sonnet-5-5": {
      "tokens": 8000,
      "cost": 0.1
     }
    }
   },
   "cache": {
    "input": 20000,
    "cache_read": 900000,
    "cache_write": 60000
   },
   "cache_claude": {
    "input": 15000,
    "cache_read": 700000,
    "cache_write": 45000
   },
   "cache_reviewer": {
    "input": 5000,
    "cache_read": 200000,
    "cache_write": 15000
   },
   "lines": {
    "added": 300,
    "deleted": 80,
    "prs": 3,
    "kinds": {
     "code": 150,
     "tests": 75,
     "docs": 30,
     "other": 45
    }
   }
  },
  {
   "date": "2026-12-17",
   "created": 6,
   "finished": 2,
   "cancelled": 1,
   "cost": {
    "planner": 0.6,
    "designer": 0.12,
    "worker": 1.8,
    "reviewer": 0.46,
    "coordinator": 0.1
   },
   "tokens": {
    "planner": 52000,
    "designer": 16000,
    "worker": 208000,
    "reviewer": 40000,
    "coordinator": 8000
   },
   "finished_tokens": {
    "planner": 56000,
    "designer": 19200,
    "worker": 224000,
    "reviewer": 40000
   },
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "tokens": 52000,
      "cost": 0.6
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "tokens": 16000,
      "cost": 0.12
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "tokens": 166400,
      "cost": 1.44
     },
     "claude-sonnet-5-5": {
      "tokens": 41600,
      "cost": 0.36
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "tokens": 40000,
      "cost": 0.46
     }
    },
    "coordinator": {
     "claude-sonnet-5-5": {
      "tokens": 8000,
      "cost": 0.1
     }
    }
   },
   "cache": {
    "input": 24000,
    "cache_read": 1060000,
    "cache_write": 60000
   },
   "cache_claude": {
    "input": 18200,
    "cache_read": 820000,
    "cache_write": 45000
   },
   "cache_reviewer": {
    "input": 5800,
    "cache_read": 240000,
    "cache_write": 15000
   },
   "lines": {
    "added": 540,
    "deleted": 140,
    "prs": 2,
    "kinds": {
     "code": 270,
     "tests": 135,
     "docs": 54,
     "other": 81
    }
   }
  },
  {
   "date": "2026-12-18",
   "created": 5,
   "finished": 1,
   "cancelled": 0,
   "cost": {
    "planner": 0.8,
    "designer": 0.24,
    "worker": 2.4,
    "reviewer": 0.62,
    "coordinator": 0.1
   },
   "tokens": {
    "planner": 64000,
    "designer": 32000,
    "worker": 256000,
    "reviewer": 50000,
    "coordinator": 8000
   },
   "finished_tokens": {
    "planner": 28000,
    "designer": 9600,
    "worker": 112000,
    "reviewer": 20000
   },
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "tokens": 64000,
      "cost": 0.8
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "tokens": 32000,
      "cost": 0.24
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "tokens": 204800,
      "cost": 1.92
     },
     "claude-sonnet-5-5": {
      "tokens": 51200,
      "cost": 0.48
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "tokens": 50000,
      "cost": 0.62
     }
    },
    "coordinator": {
     "claude-sonnet-5-5": {
      "tokens": 8000,
      "cost": 0.1
     }
    }
   },
   "cache": {
    "input": 28000,
    "cache_read": 1220000,
    "cache_write": 60000
   },
   "cache_claude": {
    "input": 21400,
    "cache_read": 940000,
    "cache_write": 45000
   },
   "cache_reviewer": {
    "input": 6600,
    "cache_read": 280000,
    "cache_write": 15000
   },
   "lines": {
    "added": 780,
    "deleted": 200,
    "prs": 1,
    "kinds": {
     "code": 390,
     "tests": 195,
     "docs": 78,
     "other": 117
    }
   }
  },
  {
   "date": "2026-12-19",
   "created": 3,
   "finished": 4,
   "cancelled": 0,
   "cost": {
    "planner": 0.45,
    "designer": 0.03,
    "worker": 1.35,
    "reviewer": 0.34,
    "coordinator": 0.1
   },
   "tokens": {
    "planner": 43000,
    "designer": 4000,
    "worker": 172000,
    "reviewer": 32500,
    "coordinator": 8000
   },
   "finished_tokens": {
    "planner": 112000,
    "designer": 38400,
    "worker": 448000,
    "reviewer": 80000
   },
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "tokens": 43000,
      "cost": 0.45
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "tokens": 4000,
      "cost": 0.03
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "tokens": 137600,
      "cost": 1.08
     },
     "claude-sonnet-5-5": {
      "tokens": 34400,
      "cost": 0.27
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "tokens": 32500,
      "cost": 0.34
     }
    },
    "coordinator": {
     "claude-sonnet-5-5": {
      "tokens": 8000,
      "cost": 0.1
     }
    }
   },
   "cache": {
    "input": 21000,
    "cache_read": 940000,
    "cache_write": 60000
   },
   "cache_claude": {
    "input": 15800,
    "cache_read": 730000,
    "cache_write": 45000
   },
   "cache_reviewer": {
    "input": 5200,
    "cache_read": 210000,
    "cache_write": 15000
   },
   "lines": {
    "added": 360,
    "deleted": 95,
    "prs": 4,
    "kinds": {
     "code": 180,
     "tests": 90,
     "docs": 36,
     "other": 54
    }
   }
  },
  {
   "date": "2026-12-20",
   "created": 2,
   "finished": 3,
   "cancelled": 0,
   "cost": {
    "planner": 0.65,
    "designer": 0.15,
    "worker": 1.95,
    "reviewer": 0.5,
    "coordinator": 0.1
   },
   "tokens": {
    "planner": 55000,
    "designer": 20000,
    "worker": 220000,
    "reviewer": 42500,
    "coordinator": 8000
   },
   "finished_tokens": {
    "planner": 84000,
    "designer": 28800,
    "worker": 336000,
    "reviewer": 60000
   },
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "tokens": 55000,
      "cost": 0.65
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "tokens": 20000,
      "cost": 0.15
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "tokens": 176000,
      "cost": 1.56
     },
     "claude-sonnet-5-5": {
      "tokens": 44000,
      "cost": 0.39
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "tokens": 42500,
      "cost": 0.5
     }
    },
    "coordinator": {
     "claude-sonnet-5-5": {
      "tokens": 8000,
      "cost": 0.1
     }
    }
   },
   "cache": {
    "input": 25000,
    "cache_read": 1100000,
    "cache_write": 60000
   },
   "cache_claude": {
    "input": 19000,
    "cache_read": 850000,
    "cache_write": 45000
   },
   "cache_reviewer": {
    "input": 6000,
    "cache_read": 250000,
    "cache_write": 15000
   },
   "lines": {
    "added": 600,
    "deleted": 155,
    "prs": 3,
    "kinds": {
     "code": 300,
     "tests": 150,
     "docs": 60,
     "other": 90
    }
   }
  },
  {
   "date": "2026-12-21",
   "created": 6,
   "finished": 2,
   "cancelled": 0,
   "cost": {
    "planner": 0.85,
    "designer": 0.27,
    "worker": 2.55,
    "reviewer": 0.66,
    "coordinator": 0.1
   },
   "tokens": {
    "planner": 67000,
    "designer": 36000,
    "worker": 268000,
    "reviewer": 52500,
    "coordinator": 8000
   },
   "finished_tokens": {
    "planner": 56000,
    "designer": 19200,
    "worker": 224000,
    "reviewer": 40000
   },
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "tokens": 67000,
      "cost": 0.85
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "tokens": 36000,
      "cost": 0.27
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "tokens": 214400,
      "cost": 2.04
     },
     "claude-sonnet-5-5": {
      "tokens": 53600,
      "cost": 0.51
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "tokens": 52500,
      "cost": 0.66
     }
    },
    "coordinator": {
     "claude-sonnet-5-5": {
      "tokens": 8000,
      "cost": 0.1
     }
    }
   },
   "cache": {
    "input": 29000,
    "cache_read": 1260000,
    "cache_write": 60000
   },
   "cache_claude": {
    "input": 22200,
    "cache_read": 970000,
    "cache_write": 45000
   },
   "cache_reviewer": {
    "input": 6800,
    "cache_read": 290000,
    "cache_write": 15000
   },
   "lines": {
    "added": 840,
    "deleted": 215,
    "prs": 2,
    "kinds": {
     "code": 420,
     "tests": 210,
     "docs": 84,
     "other": 126
    }
   }
  },
  {
   "date": "2026-12-22",
   "created": 4,
   "finished": 5,
   "cancelled": 0,
   "cost": {
    "planner": 0.5,
    "designer": 0.06,
    "worker": 1.5,
    "reviewer": 0.38,
    "coordinator": 0.1
   },
   "tokens": {
    "planner": 46000,
    "designer": 8000,
    "worker": 184000,
    "reviewer": 35000,
    "coordinator": 8000
   },
   "finished_tokens": {
    "planner": 140000,
    "designer": 48000,
    "worker": 560000,
    "reviewer": 100000
   },
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "tokens": 46000,
      "cost": 0.5
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "tokens": 8000,
      "cost": 0.06
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "tokens": 147200,
      "cost": 1.2
     },
     "claude-sonnet-5-5": {
      "tokens": 36800,
      "cost": 0.3
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "tokens": 35000,
      "cost": 0.38
     }
    },
    "coordinator": {
     "claude-sonnet-5-5": {
      "tokens": 8000,
      "cost": 0.1
     }
    }
   },
   "cache": {
    "input": 22000,
    "cache_read": 980000,
    "cache_write": 60000
   },
   "cache_claude": {
    "input": 16600,
    "cache_read": 760000,
    "cache_write": 45000
   },
   "cache_reviewer": {
    "input": 5400,
    "cache_read": 220000,
    "cache_write": 15000
   },
   "lines": {
    "added": 420,
    "deleted": 110,
    "prs": 5,
    "kinds": {
     "code": 210,
     "tests": 105,
     "docs": 42,
     "other": 63
    }
   }
  },
  {
   "date": "2026-12-23",
   "created": 3,
   "finished": 4,
   "cancelled": 0,
   "cost": {
    "planner": 0.7,
    "designer": 0.18,
    "worker": 2.1,
    "reviewer": 0.54,
    "coordinator": 0.1
   },
   "tokens": {
    "planner": 58000,
    "designer": 24000,
    "worker": 232000,
    "reviewer": 45000,
    "coordinator": 8000
   },
   "finished_tokens": {
    "planner": 112000,
    "designer": 38400,
    "worker": 448000,
    "reviewer": 80000
   },
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "tokens": 58000,
      "cost": 0.7
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "tokens": 24000,
      "cost": 0.18
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "tokens": 185600,
      "cost": 1.68
     },
     "claude-sonnet-5-5": {
      "tokens": 46400,
      "cost": 0.42
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "tokens": 45000,
      "cost": 0.54
     }
    },
    "coordinator": {
     "claude-sonnet-5-5": {
      "tokens": 8000,
      "cost": 0.1
     }
    }
   },
   "cache": {
    "input": 26000,
    "cache_read": 1140000,
    "cache_write": 60000
   },
   "cache_claude": {
    "input": 19800,
    "cache_read": 880000,
    "cache_write": 45000
   },
   "cache_reviewer": {
    "input": 6200,
    "cache_read": 260000,
    "cache_write": 15000
   },
   "lines": {
    "added": 660,
    "deleted": 170,
    "prs": 4,
    "kinds": {
     "code": 330,
     "tests": 165,
     "docs": 66,
     "other": 99
    }
   }
  },
  {
   "date": "2026-12-24",
   "created": 2,
   "finished": 3,
   "cancelled": 0,
   "cost": {
    "planner": 0.9,
    "designer": 0.3,
    "worker": 2.7,
    "reviewer": 0.7,
    "coordinator": 0.1
   },
   "tokens": {
    "planner": 70000,
    "designer": 40000,
    "worker": 280000,
    "reviewer": 55000,
    "coordinator": 8000
   },
   "finished_tokens": {
    "planner": 84000,
    "designer": 28800,
    "worker": 336000,
    "reviewer": 60000
   },
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "tokens": 70000,
      "cost": 0.9
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "tokens": 40000,
      "cost": 0.3
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "tokens": 224000,
      "cost": 2.16
     },
     "claude-sonnet-5-5": {
      "tokens": 56000,
      "cost": 0.54
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "tokens": 55000,
      "cost": 0.7
     }
    },
    "coordinator": {
     "claude-sonnet-5-5": {
      "tokens": 8000,
      "cost": 0.1
     }
    }
   },
   "cache": {
    "input": 30000,
    "cache_read": 1300000,
    "cache_write": 60000
   },
   "cache_claude": {
    "input": 23000,
    "cache_read": 1000000,
    "cache_write": 45000
   },
   "cache_reviewer": {
    "input": 7000,
    "cache_read": 300000,
    "cache_write": 15000
   },
   "lines": {
    "added": 900,
    "deleted": 230,
    "prs": 3,
    "kinds": {
     "code": 450,
     "tests": 225,
     "docs": 90,
     "other": 135
    }
   }
  },
  {
   "date": "2026-12-25",
   "created": 5,
   "finished": 1,
   "cancelled": 0,
   "cost": {
    "planner": 0.55,
    "designer": 0.09,
    "worker": 1.65,
    "reviewer": 0.42,
    "coordinator": 0.1
   },
   "tokens": {
    "planner": 49000,
    "designer": 12000,
    "worker": 196000,
    "reviewer": 37500,
    "coordinator": 8000
   },
   "finished_tokens": {
    "planner": 28000,
    "designer": 9600,
    "worker": 112000,
    "reviewer": 20000
   },
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "tokens": 49000,
      "cost": 0.55
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "tokens": 12000,
      "cost": 0.09
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "tokens": 156800,
      "cost": 1.32
     },
     "claude-sonnet-5-5": {
      "tokens": 39200,
      "cost": 0.33
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "tokens": 37500,
      "cost": 0.42
     }
    },
    "coordinator": {
     "claude-sonnet-5-5": {
      "tokens": 8000,
      "cost": 0.1
     }
    }
   },
   "cache": {
    "input": 23000,
    "cache_read": 1020000,
    "cache_write": 60000
   },
   "cache_claude": {
    "input": 17400,
    "cache_read": 790000,
    "cache_write": 45000
   },
   "cache_reviewer": {
    "input": 5600,
    "cache_read": 230000,
    "cache_write": 15000
   },
   "lines": {
    "added": 480,
    "deleted": 125,
    "prs": 1,
    "kinds": {
     "code": 240,
     "tests": 120,
     "docs": 48,
     "other": 72
    }
   }
  }
 ],
 "unpriced": [],
 "projects": [
  {
   "key": "analytics",
   "name": "analytics"
  },
  {
   "key": "billing-worker",
   "name": "billing-worker"
  },
  {
   "key": "design-tokens",
   "name": "design-tokens"
  },
  {
   "key": "docs-site",
   "name": "docs-site"
  },
  {
   "key": "infra",
   "name": "infra"
  },
  {
   "key": "mobile-app",
   "name": "mobile-app"
  },
  {
   "key": "shop-api",
   "name": "shop-api"
  }
 ],
 "finished_tasks": [
  {
   "at": "2026-11-26T01:00:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "output": 6300,
      "tokens": 31500,
      "all_tokens": 756000,
      "cost": 0.441
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "output": 2160,
      "tokens": 10800,
      "all_tokens": 259200,
      "cost": 0.1512
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "output": 20160,
      "tokens": 100800,
      "all_tokens": 2419200,
      "cost": 1.4112
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 25200,
      "all_tokens": 604800,
      "cost": 0.2016
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 4500,
      "tokens": 22500,
      "all_tokens": 540000,
      "cost": 0.0068
     }
    }
   }
  },
  {
   "at": "2026-11-27T01:00:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "output": 6300,
      "tokens": 31500,
      "all_tokens": 756000,
      "cost": 0.441
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "output": 2160,
      "tokens": 10800,
      "all_tokens": 259200,
      "cost": 0.1512
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "output": 20160,
      "tokens": 100800,
      "all_tokens": 2419200,
      "cost": 1.4112
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 25200,
      "all_tokens": 604800,
      "cost": 0.2016
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 4500,
      "tokens": 22500,
      "all_tokens": 540000,
      "cost": 0.0068
     }
    }
   }
  },
  {
   "at": "2026-11-27T01:01:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "output": 7000,
      "tokens": 35000,
      "all_tokens": 840000,
      "cost": 0.49
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "output": 2400,
      "tokens": 12000,
      "all_tokens": 288000,
      "cost": 0.168
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "output": 22400,
      "tokens": 112000,
      "all_tokens": 2688000,
      "cost": 1.568
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 28000,
      "all_tokens": 672000,
      "cost": 0.224
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 5000,
      "tokens": 25000,
      "all_tokens": 600000,
      "cost": 0.0075
     }
    }
   }
  },
  {
   "at": "2026-11-27T01:02:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "output": 7700,
      "tokens": 38500,
      "all_tokens": 924000,
      "cost": 0.539
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "output": 2640,
      "tokens": 13200,
      "all_tokens": 316800,
      "cost": 0.1848
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "output": 24640,
      "tokens": 123200,
      "all_tokens": 2956800,
      "cost": 1.7248
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 30800,
      "all_tokens": 739200,
      "cost": 0.2464
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 5500,
      "tokens": 27500,
      "all_tokens": 660000,
      "cost": 0.0082
     }
    }
   }
  },
  {
   "at": "2026-11-27T01:03:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "output": 6300,
      "tokens": 31500,
      "all_tokens": 756000,
      "cost": 0.441
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "output": 2160,
      "tokens": 10800,
      "all_tokens": 259200,
      "cost": 0.1512
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "output": 20160,
      "tokens": 100800,
      "all_tokens": 2419200,
      "cost": 1.4112
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 25200,
      "all_tokens": 604800,
      "cost": 0.2016
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 4500,
      "tokens": 22500,
      "all_tokens": 540000,
      "cost": 0.0068
     }
    }
   }
  },
  {
   "at": "2026-11-28T01:00:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "output": 6300,
      "tokens": 31500,
      "all_tokens": 756000,
      "cost": 0.441
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "output": 2160,
      "tokens": 10800,
      "all_tokens": 259200,
      "cost": 0.1512
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "output": 20160,
      "tokens": 100800,
      "all_tokens": 2419200,
      "cost": 1.4112
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 25200,
      "all_tokens": 604800,
      "cost": 0.2016
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 4500,
      "tokens": 22500,
      "all_tokens": 540000,
      "cost": 0.0068
     }
    }
   }
  },
  {
   "at": "2026-11-28T01:01:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "output": 7000,
      "tokens": 35000,
      "all_tokens": 840000,
      "cost": 0.49
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "output": 2400,
      "tokens": 12000,
      "all_tokens": 288000,
      "cost": 0.168
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "output": 22400,
      "tokens": 112000,
      "all_tokens": 2688000,
      "cost": 1.568
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 28000,
      "all_tokens": 672000,
      "cost": 0.224
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 5000,
      "tokens": 25000,
      "all_tokens": 600000,
      "cost": 0.0075
     }
    }
   }
  },
  {
   "at": "2026-11-28T01:02:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "output": 7700,
      "tokens": 38500,
      "all_tokens": 924000,
      "cost": 0.539
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "output": 2640,
      "tokens": 13200,
      "all_tokens": 316800,
      "cost": 0.1848
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "output": 24640,
      "tokens": 123200,
      "all_tokens": 2956800,
      "cost": 1.7248
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 30800,
      "all_tokens": 739200,
      "cost": 0.2464
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 5500,
      "tokens": 27500,
      "all_tokens": 660000,
      "cost": 0.0082
     }
    }
   }
  },
  {
   "at": "2026-11-29T01:00:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "output": 6300,
      "tokens": 31500,
      "all_tokens": 756000,
      "cost": 0.441
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "output": 2160,
      "tokens": 10800,
      "all_tokens": 259200,
      "cost": 0.1512
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "output": 20160,
      "tokens": 100800,
      "all_tokens": 2419200,
      "cost": 1.4112
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 25200,
      "all_tokens": 604800,
      "cost": 0.2016
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 4500,
      "tokens": 22500,
      "all_tokens": 540000,
      "cost": 0.0068
     }
    }
   }
  },
  {
   "at": "2026-11-29T01:01:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "output": 7000,
      "tokens": 35000,
      "all_tokens": 840000,
      "cost": 0.49
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "output": 2400,
      "tokens": 12000,
      "all_tokens": 288000,
      "cost": 0.168
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "output": 22400,
      "tokens": 112000,
      "all_tokens": 2688000,
      "cost": 1.568
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 28000,
      "all_tokens": 672000,
      "cost": 0.224
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 5000,
      "tokens": 25000,
      "all_tokens": 600000,
      "cost": 0.0075
     }
    }
   }
  },
  {
   "at": "2026-11-30T01:00:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "output": 6300,
      "tokens": 31500,
      "all_tokens": 756000,
      "cost": 0.441
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "output": 2160,
      "tokens": 10800,
      "all_tokens": 259200,
      "cost": 0.1512
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "output": 20160,
      "tokens": 100800,
      "all_tokens": 2419200,
      "cost": 1.4112
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 25200,
      "all_tokens": 604800,
      "cost": 0.2016
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 4500,
      "tokens": 22500,
      "all_tokens": 540000,
      "cost": 0.0068
     }
    }
   }
  },
  {
   "at": "2026-11-30T01:01:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "output": 7000,
      "tokens": 35000,
      "all_tokens": 840000,
      "cost": 0.49
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "output": 2400,
      "tokens": 12000,
      "all_tokens": 288000,
      "cost": 0.168
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "output": 22400,
      "tokens": 112000,
      "all_tokens": 2688000,
      "cost": 1.568
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 28000,
      "all_tokens": 672000,
      "cost": 0.224
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 5000,
      "tokens": 25000,
      "all_tokens": 600000,
      "cost": 0.0075
     }
    }
   }
  },
  {
   "at": "2026-11-30T01:02:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "output": 7700,
      "tokens": 38500,
      "all_tokens": 924000,
      "cost": 0.539
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "output": 2640,
      "tokens": 13200,
      "all_tokens": 316800,
      "cost": 0.1848
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "output": 24640,
      "tokens": 123200,
      "all_tokens": 2956800,
      "cost": 1.7248
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 30800,
      "all_tokens": 739200,
      "cost": 0.2464
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 5500,
      "tokens": 27500,
      "all_tokens": 660000,
      "cost": 0.0082
     }
    }
   }
  },
  {
   "at": "2026-11-30T01:03:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "output": 6300,
      "tokens": 31500,
      "all_tokens": 756000,
      "cost": 0.441
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "output": 2160,
      "tokens": 10800,
      "all_tokens": 259200,
      "cost": 0.1512
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "output": 20160,
      "tokens": 100800,
      "all_tokens": 2419200,
      "cost": 1.4112
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 25200,
      "all_tokens": 604800,
      "cost": 0.2016
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 4500,
      "tokens": 22500,
      "all_tokens": 540000,
      "cost": 0.0068
     }
    }
   }
  },
  {
   "at": "2026-11-30T01:04:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "output": 7000,
      "tokens": 35000,
      "all_tokens": 840000,
      "cost": 0.49
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "output": 2400,
      "tokens": 12000,
      "all_tokens": 288000,
      "cost": 0.168
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "output": 22400,
      "tokens": 112000,
      "all_tokens": 2688000,
      "cost": 1.568
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 28000,
      "all_tokens": 672000,
      "cost": 0.224
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 5000,
      "tokens": 25000,
      "all_tokens": 600000,
      "cost": 0.0075
     }
    }
   }
  },
  {
   "at": "2026-12-01T01:00:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "output": 6300,
      "tokens": 31500,
      "all_tokens": 756000,
      "cost": 0.441
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "output": 2160,
      "tokens": 10800,
      "all_tokens": 259200,
      "cost": 0.1512
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "output": 20160,
      "tokens": 100800,
      "all_tokens": 2419200,
      "cost": 1.4112
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 25200,
      "all_tokens": 604800,
      "cost": 0.2016
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 4500,
      "tokens": 22500,
      "all_tokens": 540000,
      "cost": 0.0068
     }
    }
   }
  },
  {
   "at": "2026-12-01T01:01:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "output": 7000,
      "tokens": 35000,
      "all_tokens": 840000,
      "cost": 0.49
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "output": 2400,
      "tokens": 12000,
      "all_tokens": 288000,
      "cost": 0.168
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "output": 22400,
      "tokens": 112000,
      "all_tokens": 2688000,
      "cost": 1.568
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 28000,
      "all_tokens": 672000,
      "cost": 0.224
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 5000,
      "tokens": 25000,
      "all_tokens": 600000,
      "cost": 0.0075
     }
    }
   }
  },
  {
   "at": "2026-12-01T01:02:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "output": 7700,
      "tokens": 38500,
      "all_tokens": 924000,
      "cost": 0.539
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "output": 2640,
      "tokens": 13200,
      "all_tokens": 316800,
      "cost": 0.1848
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "output": 24640,
      "tokens": 123200,
      "all_tokens": 2956800,
      "cost": 1.7248
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 30800,
      "all_tokens": 739200,
      "cost": 0.2464
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 5500,
      "tokens": 27500,
      "all_tokens": 660000,
      "cost": 0.0082
     }
    }
   }
  },
  {
   "at": "2026-12-01T01:03:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "output": 6300,
      "tokens": 31500,
      "all_tokens": 756000,
      "cost": 0.441
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "output": 2160,
      "tokens": 10800,
      "all_tokens": 259200,
      "cost": 0.1512
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "output": 20160,
      "tokens": 100800,
      "all_tokens": 2419200,
      "cost": 1.4112
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 25200,
      "all_tokens": 604800,
      "cost": 0.2016
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 4500,
      "tokens": 22500,
      "all_tokens": 540000,
      "cost": 0.0068
     }
    }
   }
  },
  {
   "at": "2026-12-02T01:00:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "output": 6300,
      "tokens": 31500,
      "all_tokens": 756000,
      "cost": 0.441
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "output": 2160,
      "tokens": 10800,
      "all_tokens": 259200,
      "cost": 0.1512
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "output": 20160,
      "tokens": 100800,
      "all_tokens": 2419200,
      "cost": 1.4112
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 25200,
      "all_tokens": 604800,
      "cost": 0.2016
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 4500,
      "tokens": 22500,
      "all_tokens": 540000,
      "cost": 0.0068
     }
    }
   }
  },
  {
   "at": "2026-12-02T01:01:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "output": 7000,
      "tokens": 35000,
      "all_tokens": 840000,
      "cost": 0.49
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "output": 2400,
      "tokens": 12000,
      "all_tokens": 288000,
      "cost": 0.168
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "output": 22400,
      "tokens": 112000,
      "all_tokens": 2688000,
      "cost": 1.568
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 28000,
      "all_tokens": 672000,
      "cost": 0.224
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 5000,
      "tokens": 25000,
      "all_tokens": 600000,
      "cost": 0.0075
     }
    }
   }
  },
  {
   "at": "2026-12-02T01:02:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "output": 7700,
      "tokens": 38500,
      "all_tokens": 924000,
      "cost": 0.539
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "output": 2640,
      "tokens": 13200,
      "all_tokens": 316800,
      "cost": 0.1848
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "output": 24640,
      "tokens": 123200,
      "all_tokens": 2956800,
      "cost": 1.7248
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 30800,
      "all_tokens": 739200,
      "cost": 0.2464
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 5500,
      "tokens": 27500,
      "all_tokens": 660000,
      "cost": 0.0082
     }
    }
   }
  },
  {
   "at": "2026-12-03T01:00:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "output": 6300,
      "tokens": 31500,
      "all_tokens": 756000,
      "cost": 0.441
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "output": 2160,
      "tokens": 10800,
      "all_tokens": 259200,
      "cost": 0.1512
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "output": 20160,
      "tokens": 100800,
      "all_tokens": 2419200,
      "cost": 1.4112
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 25200,
      "all_tokens": 604800,
      "cost": 0.2016
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 4500,
      "tokens": 22500,
      "all_tokens": 540000,
      "cost": 0.0068
     }
    }
   }
  },
  {
   "at": "2026-12-04T01:00:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "output": 6300,
      "tokens": 31500,
      "all_tokens": 756000,
      "cost": 0.441
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "output": 2160,
      "tokens": 10800,
      "all_tokens": 259200,
      "cost": 0.1512
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "output": 20160,
      "tokens": 100800,
      "all_tokens": 2419200,
      "cost": 1.4112
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 25200,
      "all_tokens": 604800,
      "cost": 0.2016
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 4500,
      "tokens": 22500,
      "all_tokens": 540000,
      "cost": 0.0068
     }
    }
   }
  },
  {
   "at": "2026-12-04T01:01:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "output": 7000,
      "tokens": 35000,
      "all_tokens": 840000,
      "cost": 0.49
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "output": 2400,
      "tokens": 12000,
      "all_tokens": 288000,
      "cost": 0.168
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "output": 22400,
      "tokens": 112000,
      "all_tokens": 2688000,
      "cost": 1.568
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 28000,
      "all_tokens": 672000,
      "cost": 0.224
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 5000,
      "tokens": 25000,
      "all_tokens": 600000,
      "cost": 0.0075
     }
    }
   }
  },
  {
   "at": "2026-12-04T01:02:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "output": 7700,
      "tokens": 38500,
      "all_tokens": 924000,
      "cost": 0.539
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "output": 2640,
      "tokens": 13200,
      "all_tokens": 316800,
      "cost": 0.1848
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "output": 24640,
      "tokens": 123200,
      "all_tokens": 2956800,
      "cost": 1.7248
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 30800,
      "all_tokens": 739200,
      "cost": 0.2464
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 5500,
      "tokens": 27500,
      "all_tokens": 660000,
      "cost": 0.0082
     }
    }
   }
  },
  {
   "at": "2026-12-04T01:03:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "output": 6300,
      "tokens": 31500,
      "all_tokens": 756000,
      "cost": 0.441
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "output": 2160,
      "tokens": 10800,
      "all_tokens": 259200,
      "cost": 0.1512
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "output": 20160,
      "tokens": 100800,
      "all_tokens": 2419200,
      "cost": 1.4112
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 25200,
      "all_tokens": 604800,
      "cost": 0.2016
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 4500,
      "tokens": 22500,
      "all_tokens": 540000,
      "cost": 0.0068
     }
    }
   }
  },
  {
   "at": "2026-12-04T01:04:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "output": 7000,
      "tokens": 35000,
      "all_tokens": 840000,
      "cost": 0.49
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "output": 2400,
      "tokens": 12000,
      "all_tokens": 288000,
      "cost": 0.168
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "output": 22400,
      "tokens": 112000,
      "all_tokens": 2688000,
      "cost": 1.568
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 28000,
      "all_tokens": 672000,
      "cost": 0.224
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 5000,
      "tokens": 25000,
      "all_tokens": 600000,
      "cost": 0.0075
     }
    }
   }
  },
  {
   "at": "2026-12-05T01:00:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "output": 6300,
      "tokens": 31500,
      "all_tokens": 756000,
      "cost": 0.441
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "output": 2160,
      "tokens": 10800,
      "all_tokens": 259200,
      "cost": 0.1512
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "output": 20160,
      "tokens": 100800,
      "all_tokens": 2419200,
      "cost": 1.4112
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 25200,
      "all_tokens": 604800,
      "cost": 0.2016
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 4500,
      "tokens": 22500,
      "all_tokens": 540000,
      "cost": 0.0068
     }
    }
   }
  },
  {
   "at": "2026-12-05T01:01:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "output": 7000,
      "tokens": 35000,
      "all_tokens": 840000,
      "cost": 0.49
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "output": 2400,
      "tokens": 12000,
      "all_tokens": 288000,
      "cost": 0.168
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "output": 22400,
      "tokens": 112000,
      "all_tokens": 2688000,
      "cost": 1.568
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 28000,
      "all_tokens": 672000,
      "cost": 0.224
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 5000,
      "tokens": 25000,
      "all_tokens": 600000,
      "cost": 0.0075
     }
    }
   }
  },
  {
   "at": "2026-12-05T01:02:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "output": 7700,
      "tokens": 38500,
      "all_tokens": 924000,
      "cost": 0.539
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "output": 2640,
      "tokens": 13200,
      "all_tokens": 316800,
      "cost": 0.1848
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "output": 24640,
      "tokens": 123200,
      "all_tokens": 2956800,
      "cost": 1.7248
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 30800,
      "all_tokens": 739200,
      "cost": 0.2464
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 5500,
      "tokens": 27500,
      "all_tokens": 660000,
      "cost": 0.0082
     }
    }
   }
  },
  {
   "at": "2026-12-06T01:00:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "output": 6300,
      "tokens": 31500,
      "all_tokens": 756000,
      "cost": 0.441
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "output": 2160,
      "tokens": 10800,
      "all_tokens": 259200,
      "cost": 0.1512
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "output": 20160,
      "tokens": 100800,
      "all_tokens": 2419200,
      "cost": 1.4112
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 25200,
      "all_tokens": 604800,
      "cost": 0.2016
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 4500,
      "tokens": 22500,
      "all_tokens": 540000,
      "cost": 0.0068
     }
    }
   }
  },
  {
   "at": "2026-12-06T01:01:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "output": 7000,
      "tokens": 35000,
      "all_tokens": 840000,
      "cost": 0.49
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "output": 2400,
      "tokens": 12000,
      "all_tokens": 288000,
      "cost": 0.168
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "output": 22400,
      "tokens": 112000,
      "all_tokens": 2688000,
      "cost": 1.568
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 28000,
      "all_tokens": 672000,
      "cost": 0.224
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 5000,
      "tokens": 25000,
      "all_tokens": 600000,
      "cost": 0.0075
     }
    }
   }
  },
  {
   "at": "2026-12-07T01:00:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "output": 6300,
      "tokens": 31500,
      "all_tokens": 756000,
      "cost": 0.441
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "output": 2160,
      "tokens": 10800,
      "all_tokens": 259200,
      "cost": 0.1512
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "output": 20160,
      "tokens": 100800,
      "all_tokens": 2419200,
      "cost": 1.4112
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 25200,
      "all_tokens": 604800,
      "cost": 0.2016
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 4500,
      "tokens": 22500,
      "all_tokens": 540000,
      "cost": 0.0068
     }
    }
   }
  },
  {
   "at": "2026-12-08T01:00:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "output": 6300,
      "tokens": 31500,
      "all_tokens": 756000,
      "cost": 0.441
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "output": 2160,
      "tokens": 10800,
      "all_tokens": 259200,
      "cost": 0.1512
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "output": 20160,
      "tokens": 100800,
      "all_tokens": 2419200,
      "cost": 1.4112
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 25200,
      "all_tokens": 604800,
      "cost": 0.2016
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 4500,
      "tokens": 22500,
      "all_tokens": 540000,
      "cost": 0.0068
     }
    }
   }
  },
  {
   "at": "2026-12-08T01:01:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "output": 7000,
      "tokens": 35000,
      "all_tokens": 840000,
      "cost": 0.49
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "output": 2400,
      "tokens": 12000,
      "all_tokens": 288000,
      "cost": 0.168
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "output": 22400,
      "tokens": 112000,
      "all_tokens": 2688000,
      "cost": 1.568
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 28000,
      "all_tokens": 672000,
      "cost": 0.224
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 5000,
      "tokens": 25000,
      "all_tokens": 600000,
      "cost": 0.0075
     }
    }
   }
  },
  {
   "at": "2026-12-08T01:02:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "output": 7700,
      "tokens": 38500,
      "all_tokens": 924000,
      "cost": 0.539
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "output": 2640,
      "tokens": 13200,
      "all_tokens": 316800,
      "cost": 0.1848
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "output": 24640,
      "tokens": 123200,
      "all_tokens": 2956800,
      "cost": 1.7248
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 30800,
      "all_tokens": 739200,
      "cost": 0.2464
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 5500,
      "tokens": 27500,
      "all_tokens": 660000,
      "cost": 0.0082
     }
    }
   }
  },
  {
   "at": "2026-12-08T01:03:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "output": 6300,
      "tokens": 31500,
      "all_tokens": 756000,
      "cost": 0.441
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "output": 2160,
      "tokens": 10800,
      "all_tokens": 259200,
      "cost": 0.1512
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "output": 20160,
      "tokens": 100800,
      "all_tokens": 2419200,
      "cost": 1.4112
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 25200,
      "all_tokens": 604800,
      "cost": 0.2016
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 4500,
      "tokens": 22500,
      "all_tokens": 540000,
      "cost": 0.0068
     }
    }
   }
  },
  {
   "at": "2026-12-09T01:00:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "output": 6300,
      "tokens": 31500,
      "all_tokens": 756000,
      "cost": 0.441
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "output": 2160,
      "tokens": 10800,
      "all_tokens": 259200,
      "cost": 0.1512
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "output": 20160,
      "tokens": 100800,
      "all_tokens": 2419200,
      "cost": 1.4112
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 25200,
      "all_tokens": 604800,
      "cost": 0.2016
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 4500,
      "tokens": 22500,
      "all_tokens": 540000,
      "cost": 0.0068
     }
    }
   }
  },
  {
   "at": "2026-12-09T01:01:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "output": 7000,
      "tokens": 35000,
      "all_tokens": 840000,
      "cost": 0.49
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "output": 2400,
      "tokens": 12000,
      "all_tokens": 288000,
      "cost": 0.168
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "output": 22400,
      "tokens": 112000,
      "all_tokens": 2688000,
      "cost": 1.568
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 28000,
      "all_tokens": 672000,
      "cost": 0.224
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 5000,
      "tokens": 25000,
      "all_tokens": 600000,
      "cost": 0.0075
     }
    }
   }
  },
  {
   "at": "2026-12-09T01:02:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "output": 7700,
      "tokens": 38500,
      "all_tokens": 924000,
      "cost": 0.539
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "output": 2640,
      "tokens": 13200,
      "all_tokens": 316800,
      "cost": 0.1848
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "output": 24640,
      "tokens": 123200,
      "all_tokens": 2956800,
      "cost": 1.7248
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 30800,
      "all_tokens": 739200,
      "cost": 0.2464
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 5500,
      "tokens": 27500,
      "all_tokens": 660000,
      "cost": 0.0082
     }
    }
   }
  },
  {
   "at": "2026-12-10T01:00:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "output": 6300,
      "tokens": 31500,
      "all_tokens": 756000,
      "cost": 0.441
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "output": 2160,
      "tokens": 10800,
      "all_tokens": 259200,
      "cost": 0.1512
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "output": 20160,
      "tokens": 100800,
      "all_tokens": 2419200,
      "cost": 1.4112
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 25200,
      "all_tokens": 604800,
      "cost": 0.2016
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 4500,
      "tokens": 22500,
      "all_tokens": 540000,
      "cost": 0.0068
     }
    }
   }
  },
  {
   "at": "2026-12-10T01:01:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-5": {
      "output": 7000,
      "tokens": 35000,
      "all_tokens": 840000,
      "cost": 0.49
     }
    },
    "designer": {
     "claude-opus-5-5": {
      "output": 2400,
      "tokens": 12000,
      "all_tokens": 288000,
      "cost": 0.168
     }
    },
    "worker": {
     "claude-opus-5-5": {
      "output": 22400,
      "tokens": 112000,
      "all_tokens": 2688000,
      "cost": 1.568
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 28000,
      "all_tokens": 672000,
      "cost": 0.224
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 5000,
      "tokens": 25000,
      "all_tokens": 600000,
      "cost": 0.0075
     }
    }
   }
  },
  {
   "at": "2026-12-11T01:00:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "output": 5040,
      "tokens": 25200,
      "all_tokens": 604800,
      "cost": 0.3528
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "output": 1728,
      "tokens": 8640,
      "all_tokens": 207360,
      "cost": 0.121
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "output": 16128,
      "tokens": 80640,
      "all_tokens": 1935360,
      "cost": 1.129
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 20160,
      "all_tokens": 483840,
      "cost": 0.1613
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 3600,
      "tokens": 18000,
      "all_tokens": 432000,
      "cost": 0.0054
     }
    }
   }
  },
  {
   "at": "2026-12-11T01:01:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "output": 5600,
      "tokens": 28000,
      "all_tokens": 672000,
      "cost": 0.392
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "output": 1920,
      "tokens": 9600,
      "all_tokens": 230400,
      "cost": 0.1344
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "output": 17920,
      "tokens": 89600,
      "all_tokens": 2150400,
      "cost": 1.2544
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 22400,
      "all_tokens": 537600,
      "cost": 0.1792
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 4000,
      "tokens": 20000,
      "all_tokens": 480000,
      "cost": 0.006
     }
    }
   }
  },
  {
   "at": "2026-12-11T01:02:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "output": 6160,
      "tokens": 30800,
      "all_tokens": 739200,
      "cost": 0.4312
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "output": 2112,
      "tokens": 10560,
      "all_tokens": 253440,
      "cost": 0.1478
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "output": 19712,
      "tokens": 98560,
      "all_tokens": 2365440,
      "cost": 1.3798
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 24640,
      "all_tokens": 591360,
      "cost": 0.1971
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 4400,
      "tokens": 22000,
      "all_tokens": 528000,
      "cost": 0.0066
     }
    }
   }
  },
  {
   "at": "2026-12-11T01:03:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "output": 5040,
      "tokens": 25200,
      "all_tokens": 604800,
      "cost": 0.3528
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "output": 1728,
      "tokens": 8640,
      "all_tokens": 207360,
      "cost": 0.121
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "output": 16128,
      "tokens": 80640,
      "all_tokens": 1935360,
      "cost": 1.129
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 20160,
      "all_tokens": 483840,
      "cost": 0.1613
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 3600,
      "tokens": 18000,
      "all_tokens": 432000,
      "cost": 0.0054
     }
    }
   }
  },
  {
   "at": "2026-12-11T01:04:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "output": 5600,
      "tokens": 28000,
      "all_tokens": 672000,
      "cost": 0.392
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "output": 1920,
      "tokens": 9600,
      "all_tokens": 230400,
      "cost": 0.1344
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "output": 17920,
      "tokens": 89600,
      "all_tokens": 2150400,
      "cost": 1.2544
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 22400,
      "all_tokens": 537600,
      "cost": 0.1792
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 4000,
      "tokens": 20000,
      "all_tokens": 480000,
      "cost": 0.006
     }
    }
   }
  },
  {
   "at": "2026-12-12T01:00:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "output": 5040,
      "tokens": 25200,
      "all_tokens": 604800,
      "cost": 0.3528
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "output": 1728,
      "tokens": 8640,
      "all_tokens": 207360,
      "cost": 0.121
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "output": 16128,
      "tokens": 80640,
      "all_tokens": 1935360,
      "cost": 1.129
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 20160,
      "all_tokens": 483840,
      "cost": 0.1613
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 3600,
      "tokens": 18000,
      "all_tokens": 432000,
      "cost": 0.0054
     }
    }
   }
  },
  {
   "at": "2026-12-12T01:01:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "output": 5600,
      "tokens": 28000,
      "all_tokens": 672000,
      "cost": 0.392
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "output": 1920,
      "tokens": 9600,
      "all_tokens": 230400,
      "cost": 0.1344
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "output": 17920,
      "tokens": 89600,
      "all_tokens": 2150400,
      "cost": 1.2544
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 22400,
      "all_tokens": 537600,
      "cost": 0.1792
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 4000,
      "tokens": 20000,
      "all_tokens": 480000,
      "cost": 0.006
     }
    }
   }
  },
  {
   "at": "2026-12-12T01:02:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "output": 6160,
      "tokens": 30800,
      "all_tokens": 739200,
      "cost": 0.4312
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "output": 2112,
      "tokens": 10560,
      "all_tokens": 253440,
      "cost": 0.1478
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "output": 19712,
      "tokens": 98560,
      "all_tokens": 2365440,
      "cost": 1.3798
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 24640,
      "all_tokens": 591360,
      "cost": 0.1971
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 4400,
      "tokens": 22000,
      "all_tokens": 528000,
      "cost": 0.0066
     }
    }
   }
  },
  {
   "at": "2026-12-12T01:03:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "output": 5040,
      "tokens": 25200,
      "all_tokens": 604800,
      "cost": 0.3528
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "output": 1728,
      "tokens": 8640,
      "all_tokens": 207360,
      "cost": 0.121
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "output": 16128,
      "tokens": 80640,
      "all_tokens": 1935360,
      "cost": 1.129
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 20160,
      "all_tokens": 483840,
      "cost": 0.1613
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 3600,
      "tokens": 18000,
      "all_tokens": 432000,
      "cost": 0.0054
     }
    }
   }
  },
  {
   "at": "2026-12-13T01:00:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "output": 5040,
      "tokens": 25200,
      "all_tokens": 604800,
      "cost": 0.3528
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "output": 1728,
      "tokens": 8640,
      "all_tokens": 207360,
      "cost": 0.121
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "output": 16128,
      "tokens": 80640,
      "all_tokens": 1935360,
      "cost": 1.129
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 20160,
      "all_tokens": 483840,
      "cost": 0.1613
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 3600,
      "tokens": 18000,
      "all_tokens": 432000,
      "cost": 0.0054
     }
    }
   }
  },
  {
   "at": "2026-12-13T01:01:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "output": 5600,
      "tokens": 28000,
      "all_tokens": 672000,
      "cost": 0.392
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "output": 1920,
      "tokens": 9600,
      "all_tokens": 230400,
      "cost": 0.1344
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "output": 17920,
      "tokens": 89600,
      "all_tokens": 2150400,
      "cost": 1.2544
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 22400,
      "all_tokens": 537600,
      "cost": 0.1792
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 4000,
      "tokens": 20000,
      "all_tokens": 480000,
      "cost": 0.006
     }
    }
   }
  },
  {
   "at": "2026-12-13T01:02:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "output": 6160,
      "tokens": 30800,
      "all_tokens": 739200,
      "cost": 0.4312
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "output": 2112,
      "tokens": 10560,
      "all_tokens": 253440,
      "cost": 0.1478
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "output": 19712,
      "tokens": 98560,
      "all_tokens": 2365440,
      "cost": 1.3798
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 24640,
      "all_tokens": 591360,
      "cost": 0.1971
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 4400,
      "tokens": 22000,
      "all_tokens": 528000,
      "cost": 0.0066
     }
    }
   }
  },
  {
   "at": "2026-12-14T01:00:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "output": 5040,
      "tokens": 25200,
      "all_tokens": 604800,
      "cost": 0.3528
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "output": 1728,
      "tokens": 8640,
      "all_tokens": 207360,
      "cost": 0.121
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "output": 16128,
      "tokens": 80640,
      "all_tokens": 1935360,
      "cost": 1.129
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 20160,
      "all_tokens": 483840,
      "cost": 0.1613
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 3600,
      "tokens": 18000,
      "all_tokens": 432000,
      "cost": 0.0054
     }
    }
   }
  },
  {
   "at": "2026-12-15T01:00:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "output": 5040,
      "tokens": 25200,
      "all_tokens": 604800,
      "cost": 0.3528
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "output": 1728,
      "tokens": 8640,
      "all_tokens": 207360,
      "cost": 0.121
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "output": 16128,
      "tokens": 80640,
      "all_tokens": 1935360,
      "cost": 1.129
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 20160,
      "all_tokens": 483840,
      "cost": 0.1613
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 3600,
      "tokens": 18000,
      "all_tokens": 432000,
      "cost": 0.0054
     }
    }
   }
  },
  {
   "at": "2026-12-15T01:01:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "output": 5600,
      "tokens": 28000,
      "all_tokens": 672000,
      "cost": 0.392
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "output": 1920,
      "tokens": 9600,
      "all_tokens": 230400,
      "cost": 0.1344
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "output": 17920,
      "tokens": 89600,
      "all_tokens": 2150400,
      "cost": 1.2544
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 22400,
      "all_tokens": 537600,
      "cost": 0.1792
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 4000,
      "tokens": 20000,
      "all_tokens": 480000,
      "cost": 0.006
     }
    }
   }
  },
  {
   "at": "2026-12-15T01:02:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "output": 6160,
      "tokens": 30800,
      "all_tokens": 739200,
      "cost": 0.4312
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "output": 2112,
      "tokens": 10560,
      "all_tokens": 253440,
      "cost": 0.1478
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "output": 19712,
      "tokens": 98560,
      "all_tokens": 2365440,
      "cost": 1.3798
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 24640,
      "all_tokens": 591360,
      "cost": 0.1971
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 4400,
      "tokens": 22000,
      "all_tokens": 528000,
      "cost": 0.0066
     }
    }
   }
  },
  {
   "at": "2026-12-15T01:03:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "output": 5040,
      "tokens": 25200,
      "all_tokens": 604800,
      "cost": 0.3528
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "output": 1728,
      "tokens": 8640,
      "all_tokens": 207360,
      "cost": 0.121
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "output": 16128,
      "tokens": 80640,
      "all_tokens": 1935360,
      "cost": 1.129
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 20160,
      "all_tokens": 483840,
      "cost": 0.1613
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 3600,
      "tokens": 18000,
      "all_tokens": 432000,
      "cost": 0.0054
     }
    }
   }
  },
  {
   "at": "2026-12-15T01:04:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "output": 5600,
      "tokens": 28000,
      "all_tokens": 672000,
      "cost": 0.392
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "output": 1920,
      "tokens": 9600,
      "all_tokens": 230400,
      "cost": 0.1344
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "output": 17920,
      "tokens": 89600,
      "all_tokens": 2150400,
      "cost": 1.2544
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 22400,
      "all_tokens": 537600,
      "cost": 0.1792
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 4000,
      "tokens": 20000,
      "all_tokens": 480000,
      "cost": 0.006
     }
    }
   }
  },
  {
   "at": "2026-12-16T01:00:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "output": 5040,
      "tokens": 25200,
      "all_tokens": 604800,
      "cost": 0.3528
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "output": 1728,
      "tokens": 8640,
      "all_tokens": 207360,
      "cost": 0.121
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "output": 16128,
      "tokens": 80640,
      "all_tokens": 1935360,
      "cost": 1.129
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 20160,
      "all_tokens": 483840,
      "cost": 0.1613
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 3600,
      "tokens": 18000,
      "all_tokens": 432000,
      "cost": 0.0054
     }
    }
   }
  },
  {
   "at": "2026-12-16T01:01:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "output": 5600,
      "tokens": 28000,
      "all_tokens": 672000,
      "cost": 0.392
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "output": 1920,
      "tokens": 9600,
      "all_tokens": 230400,
      "cost": 0.1344
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "output": 17920,
      "tokens": 89600,
      "all_tokens": 2150400,
      "cost": 1.2544
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 22400,
      "all_tokens": 537600,
      "cost": 0.1792
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 4000,
      "tokens": 20000,
      "all_tokens": 480000,
      "cost": 0.006
     }
    }
   }
  },
  {
   "at": "2026-12-16T01:02:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "output": 6160,
      "tokens": 30800,
      "all_tokens": 739200,
      "cost": 0.4312
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "output": 2112,
      "tokens": 10560,
      "all_tokens": 253440,
      "cost": 0.1478
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "output": 19712,
      "tokens": 98560,
      "all_tokens": 2365440,
      "cost": 1.3798
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 24640,
      "all_tokens": 591360,
      "cost": 0.1971
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 4400,
      "tokens": 22000,
      "all_tokens": 528000,
      "cost": 0.0066
     }
    }
   }
  },
  {
   "at": "2026-12-17T01:00:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "output": 5040,
      "tokens": 25200,
      "all_tokens": 604800,
      "cost": 0.3528
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "output": 1728,
      "tokens": 8640,
      "all_tokens": 207360,
      "cost": 0.121
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "output": 16128,
      "tokens": 80640,
      "all_tokens": 1935360,
      "cost": 1.129
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 20160,
      "all_tokens": 483840,
      "cost": 0.1613
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 3600,
      "tokens": 18000,
      "all_tokens": 432000,
      "cost": 0.0054
     }
    }
   }
  },
  {
   "at": "2026-12-17T01:01:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "output": 5600,
      "tokens": 28000,
      "all_tokens": 672000,
      "cost": 0.392
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "output": 1920,
      "tokens": 9600,
      "all_tokens": 230400,
      "cost": 0.1344
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "output": 17920,
      "tokens": 89600,
      "all_tokens": 2150400,
      "cost": 1.2544
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 22400,
      "all_tokens": 537600,
      "cost": 0.1792
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 4000,
      "tokens": 20000,
      "all_tokens": 480000,
      "cost": 0.006
     }
    }
   }
  },
  {
   "at": "2026-12-18T01:00:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "output": 5040,
      "tokens": 25200,
      "all_tokens": 604800,
      "cost": 0.3528
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "output": 1728,
      "tokens": 8640,
      "all_tokens": 207360,
      "cost": 0.121
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "output": 16128,
      "tokens": 80640,
      "all_tokens": 1935360,
      "cost": 1.129
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 20160,
      "all_tokens": 483840,
      "cost": 0.1613
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 3600,
      "tokens": 18000,
      "all_tokens": 432000,
      "cost": 0.0054
     }
    }
   }
  },
  {
   "at": "2026-12-19T01:00:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "output": 5040,
      "tokens": 25200,
      "all_tokens": 604800,
      "cost": 0.3528
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "output": 1728,
      "tokens": 8640,
      "all_tokens": 207360,
      "cost": 0.121
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "output": 16128,
      "tokens": 80640,
      "all_tokens": 1935360,
      "cost": 1.129
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 20160,
      "all_tokens": 483840,
      "cost": 0.1613
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 3600,
      "tokens": 18000,
      "all_tokens": 432000,
      "cost": 0.0054
     }
    }
   }
  },
  {
   "at": "2026-12-19T01:01:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "output": 5600,
      "tokens": 28000,
      "all_tokens": 672000,
      "cost": 0.392
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "output": 1920,
      "tokens": 9600,
      "all_tokens": 230400,
      "cost": 0.1344
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "output": 17920,
      "tokens": 89600,
      "all_tokens": 2150400,
      "cost": 1.2544
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 22400,
      "all_tokens": 537600,
      "cost": 0.1792
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 4000,
      "tokens": 20000,
      "all_tokens": 480000,
      "cost": 0.006
     }
    }
   }
  },
  {
   "at": "2026-12-19T01:02:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "output": 6160,
      "tokens": 30800,
      "all_tokens": 739200,
      "cost": 0.4312
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "output": 2112,
      "tokens": 10560,
      "all_tokens": 253440,
      "cost": 0.1478
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "output": 19712,
      "tokens": 98560,
      "all_tokens": 2365440,
      "cost": 1.3798
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 24640,
      "all_tokens": 591360,
      "cost": 0.1971
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 4400,
      "tokens": 22000,
      "all_tokens": 528000,
      "cost": 0.0066
     }
    }
   }
  },
  {
   "at": "2026-12-19T01:03:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "output": 5040,
      "tokens": 25200,
      "all_tokens": 604800,
      "cost": 0.3528
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "output": 1728,
      "tokens": 8640,
      "all_tokens": 207360,
      "cost": 0.121
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "output": 16128,
      "tokens": 80640,
      "all_tokens": 1935360,
      "cost": 1.129
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 20160,
      "all_tokens": 483840,
      "cost": 0.1613
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 3600,
      "tokens": 18000,
      "all_tokens": 432000,
      "cost": 0.0054
     }
    }
   }
  },
  {
   "at": "2026-12-20T01:00:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "output": 5040,
      "tokens": 25200,
      "all_tokens": 604800,
      "cost": 0.3528
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "output": 1728,
      "tokens": 8640,
      "all_tokens": 207360,
      "cost": 0.121
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "output": 16128,
      "tokens": 80640,
      "all_tokens": 1935360,
      "cost": 1.129
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 20160,
      "all_tokens": 483840,
      "cost": 0.1613
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 3600,
      "tokens": 18000,
      "all_tokens": 432000,
      "cost": 0.0054
     }
    }
   }
  },
  {
   "at": "2026-12-20T01:01:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "output": 5600,
      "tokens": 28000,
      "all_tokens": 672000,
      "cost": 0.392
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "output": 1920,
      "tokens": 9600,
      "all_tokens": 230400,
      "cost": 0.1344
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "output": 17920,
      "tokens": 89600,
      "all_tokens": 2150400,
      "cost": 1.2544
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 22400,
      "all_tokens": 537600,
      "cost": 0.1792
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 4000,
      "tokens": 20000,
      "all_tokens": 480000,
      "cost": 0.006
     }
    }
   }
  },
  {
   "at": "2026-12-20T01:02:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "output": 6160,
      "tokens": 30800,
      "all_tokens": 739200,
      "cost": 0.4312
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "output": 2112,
      "tokens": 10560,
      "all_tokens": 253440,
      "cost": 0.1478
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "output": 19712,
      "tokens": 98560,
      "all_tokens": 2365440,
      "cost": 1.3798
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 24640,
      "all_tokens": 591360,
      "cost": 0.1971
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 4400,
      "tokens": 22000,
      "all_tokens": 528000,
      "cost": 0.0066
     }
    }
   }
  },
  {
   "at": "2026-12-21T01:00:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "output": 5040,
      "tokens": 25200,
      "all_tokens": 604800,
      "cost": 0.3528
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "output": 1728,
      "tokens": 8640,
      "all_tokens": 207360,
      "cost": 0.121
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "output": 16128,
      "tokens": 80640,
      "all_tokens": 1935360,
      "cost": 1.129
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 20160,
      "all_tokens": 483840,
      "cost": 0.1613
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 3600,
      "tokens": 18000,
      "all_tokens": 432000,
      "cost": 0.0054
     }
    }
   }
  },
  {
   "at": "2026-12-21T01:01:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "output": 5600,
      "tokens": 28000,
      "all_tokens": 672000,
      "cost": 0.392
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "output": 1920,
      "tokens": 9600,
      "all_tokens": 230400,
      "cost": 0.1344
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "output": 17920,
      "tokens": 89600,
      "all_tokens": 2150400,
      "cost": 1.2544
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 22400,
      "all_tokens": 537600,
      "cost": 0.1792
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 4000,
      "tokens": 20000,
      "all_tokens": 480000,
      "cost": 0.006
     }
    }
   }
  },
  {
   "at": "2026-12-22T01:00:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "output": 5040,
      "tokens": 25200,
      "all_tokens": 604800,
      "cost": 0.3528
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "output": 1728,
      "tokens": 8640,
      "all_tokens": 207360,
      "cost": 0.121
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "output": 16128,
      "tokens": 80640,
      "all_tokens": 1935360,
      "cost": 1.129
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 20160,
      "all_tokens": 483840,
      "cost": 0.1613
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 3600,
      "tokens": 18000,
      "all_tokens": 432000,
      "cost": 0.0054
     }
    }
   }
  },
  {
   "at": "2026-12-22T01:01:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "output": 5600,
      "tokens": 28000,
      "all_tokens": 672000,
      "cost": 0.392
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "output": 1920,
      "tokens": 9600,
      "all_tokens": 230400,
      "cost": 0.1344
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "output": 17920,
      "tokens": 89600,
      "all_tokens": 2150400,
      "cost": 1.2544
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 22400,
      "all_tokens": 537600,
      "cost": 0.1792
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 4000,
      "tokens": 20000,
      "all_tokens": 480000,
      "cost": 0.006
     }
    }
   }
  },
  {
   "at": "2026-12-22T01:02:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "output": 6160,
      "tokens": 30800,
      "all_tokens": 739200,
      "cost": 0.4312
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "output": 2112,
      "tokens": 10560,
      "all_tokens": 253440,
      "cost": 0.1478
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "output": 19712,
      "tokens": 98560,
      "all_tokens": 2365440,
      "cost": 1.3798
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 24640,
      "all_tokens": 591360,
      "cost": 0.1971
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 4400,
      "tokens": 22000,
      "all_tokens": 528000,
      "cost": 0.0066
     }
    }
   }
  },
  {
   "at": "2026-12-22T01:03:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "output": 5040,
      "tokens": 25200,
      "all_tokens": 604800,
      "cost": 0.3528
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "output": 1728,
      "tokens": 8640,
      "all_tokens": 207360,
      "cost": 0.121
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "output": 16128,
      "tokens": 80640,
      "all_tokens": 1935360,
      "cost": 1.129
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 20160,
      "all_tokens": 483840,
      "cost": 0.1613
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 3600,
      "tokens": 18000,
      "all_tokens": 432000,
      "cost": 0.0054
     }
    }
   }
  },
  {
   "at": "2026-12-22T01:04:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "output": 5600,
      "tokens": 28000,
      "all_tokens": 672000,
      "cost": 0.392
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "output": 1920,
      "tokens": 9600,
      "all_tokens": 230400,
      "cost": 0.1344
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "output": 17920,
      "tokens": 89600,
      "all_tokens": 2150400,
      "cost": 1.2544
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 22400,
      "all_tokens": 537600,
      "cost": 0.1792
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 4000,
      "tokens": 20000,
      "all_tokens": 480000,
      "cost": 0.006
     }
    }
   }
  },
  {
   "at": "2026-12-23T01:00:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "output": 5040,
      "tokens": 25200,
      "all_tokens": 604800,
      "cost": 0.3528
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "output": 1728,
      "tokens": 8640,
      "all_tokens": 207360,
      "cost": 0.121
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "output": 16128,
      "tokens": 80640,
      "all_tokens": 1935360,
      "cost": 1.129
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 20160,
      "all_tokens": 483840,
      "cost": 0.1613
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 3600,
      "tokens": 18000,
      "all_tokens": 432000,
      "cost": 0.0054
     }
    }
   }
  },
  {
   "at": "2026-12-23T01:01:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "output": 5600,
      "tokens": 28000,
      "all_tokens": 672000,
      "cost": 0.392
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "output": 1920,
      "tokens": 9600,
      "all_tokens": 230400,
      "cost": 0.1344
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "output": 17920,
      "tokens": 89600,
      "all_tokens": 2150400,
      "cost": 1.2544
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 22400,
      "all_tokens": 537600,
      "cost": 0.1792
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 4000,
      "tokens": 20000,
      "all_tokens": 480000,
      "cost": 0.006
     }
    }
   }
  },
  {
   "at": "2026-12-23T01:02:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "output": 6160,
      "tokens": 30800,
      "all_tokens": 739200,
      "cost": 0.4312
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "output": 2112,
      "tokens": 10560,
      "all_tokens": 253440,
      "cost": 0.1478
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "output": 19712,
      "tokens": 98560,
      "all_tokens": 2365440,
      "cost": 1.3798
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 24640,
      "all_tokens": 591360,
      "cost": 0.1971
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 4400,
      "tokens": 22000,
      "all_tokens": 528000,
      "cost": 0.0066
     }
    }
   }
  },
  {
   "at": "2026-12-23T01:03:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "output": 5040,
      "tokens": 25200,
      "all_tokens": 604800,
      "cost": 0.3528
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "output": 1728,
      "tokens": 8640,
      "all_tokens": 207360,
      "cost": 0.121
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "output": 16128,
      "tokens": 80640,
      "all_tokens": 1935360,
      "cost": 1.129
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 20160,
      "all_tokens": 483840,
      "cost": 0.1613
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 3600,
      "tokens": 18000,
      "all_tokens": 432000,
      "cost": 0.0054
     }
    }
   }
  },
  {
   "at": "2026-12-24T01:00:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "output": 5040,
      "tokens": 25200,
      "all_tokens": 604800,
      "cost": 0.3528
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "output": 1728,
      "tokens": 8640,
      "all_tokens": 207360,
      "cost": 0.121
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "output": 16128,
      "tokens": 80640,
      "all_tokens": 1935360,
      "cost": 1.129
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 20160,
      "all_tokens": 483840,
      "cost": 0.1613
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 3600,
      "tokens": 18000,
      "all_tokens": 432000,
      "cost": 0.0054
     }
    }
   }
  },
  {
   "at": "2026-12-24T01:01:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "output": 5600,
      "tokens": 28000,
      "all_tokens": 672000,
      "cost": 0.392
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "output": 1920,
      "tokens": 9600,
      "all_tokens": 230400,
      "cost": 0.1344
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "output": 17920,
      "tokens": 89600,
      "all_tokens": 2150400,
      "cost": 1.2544
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 22400,
      "all_tokens": 537600,
      "cost": 0.1792
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 4000,
      "tokens": 20000,
      "all_tokens": 480000,
      "cost": 0.006
     }
    }
   }
  },
  {
   "at": "2026-12-24T01:02:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "output": 6160,
      "tokens": 30800,
      "all_tokens": 739200,
      "cost": 0.4312
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "output": 2112,
      "tokens": 10560,
      "all_tokens": 253440,
      "cost": 0.1478
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "output": 19712,
      "tokens": 98560,
      "all_tokens": 2365440,
      "cost": 1.3798
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 24640,
      "all_tokens": 591360,
      "cost": 0.1971
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 4400,
      "tokens": 22000,
      "all_tokens": 528000,
      "cost": 0.0066
     }
    }
   }
  },
  {
   "at": "2026-12-25T01:00:00+00:00",
   "models": {
    "planner": {
     "claude-opus-5-6": {
      "output": 5040,
      "tokens": 25200,
      "all_tokens": 604800,
      "cost": 0.3528
     }
    },
    "designer": {
     "claude-opus-5-6": {
      "output": 1728,
      "tokens": 8640,
      "all_tokens": 207360,
      "cost": 0.121
     }
    },
    "worker": {
     "claude-opus-5-6": {
      "output": 16128,
      "tokens": 80640,
      "all_tokens": 1935360,
      "cost": 1.129
     },
     "claude-sonnet-5-5": {
      "output": 0,
      "tokens": 20160,
      "all_tokens": 483840,
      "cost": 0.1613
     }
    },
    "reviewer": {
     "opencode-go/deepseek-v4.1-flash": {
      "output": 3600,
      "tokens": 18000,
      "all_tokens": 432000,
      "cost": 0.0054
     }
    }
   }
  }
 ]
} satisfies DailyReport as DailyReport;

export const limitsEdge = {
 "warn_percent": 90,
 "providers": [
  {
   "id": "claude",
   "name": "Claude",
   "plan": null,
   "source": "claude_code",
   "status": "no_data",
   "reason": "no_snapshot",
   "note": "Нет снимка лимитов: он появится после первого ответа сессии Claude Code, запущенной aiflow.",
   "fetched_at": null,
   "state": null,
   "windows": [
    {
     "id": "five_hour",
     "state": "no_data",
     "used_percent": null,
     "resets_at": null,
     "window_seconds": 18000,
     "started_at": null,
     "elapsed": null,
     "target_percent": null,
     "runs_out_at": null
    },
    {
     "id": "week",
     "state": "no_data",
     "used_percent": null,
     "resets_at": null,
     "window_seconds": 604800,
     "started_at": null,
     "elapsed": null,
     "target_percent": null,
     "runs_out_at": null
    }
   ]
  },
  {
   "id": "opencode",
   "name": "opencode",
   "plan": "Go",
   "source": "opencode_api",
   "status": "error",
   "reason": "network",
   "note": "Не удалось связаться с opencode: показаны данные двухчасовой давности.",
   "fetched_at": "2026-12-25T11:21:08+00:00",
   "state": "ok",
   "windows": [
    {
     "id": "five_hour",
     "state": "ok",
     "used_percent": 22,
     "resets_at": "2026-12-25T15:56:08+00:00",
     "window_seconds": 18000,
     "started_at": "2026-12-25T10:56:08+00:00",
     "elapsed": 0.5,
     "target_percent": 50,
     "runs_out_at": null
    },
    {
     "id": "week",
     "state": "ok",
     "used_percent": 41,
     "resets_at": "2026-12-28T08:38:08+00:00",
     "window_seconds": 604800,
     "started_at": "2026-12-21T08:38:08+00:00",
     "elapsed": 0.6,
     "target_percent": 60,
     "runs_out_at": null
    },
    {
     "id": "month",
     "state": "no_data",
     "used_percent": null,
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
   "plan": null,
   "source": "codex_app_server",
   "status": "no_data",
   "reason": "no_limits",
   "note": "вход по ключу API: лимитов подписки нет",
   "fetched_at": "2026-12-25T13:24:08+00:00",
   "state": null,
   "windows": [
    {
     "id": "five_hour",
     "state": "no_data",
     "used_percent": null,
     "resets_at": null,
     "window_seconds": 18000,
     "started_at": null,
     "elapsed": null,
     "target_percent": null,
     "runs_out_at": null
    },
    {
     "id": "week",
     "state": "no_data",
     "used_percent": null,
     "resets_at": null,
     "window_seconds": 604800,
     "started_at": null,
     "elapsed": null,
     "target_percent": null,
     "runs_out_at": null
    }
   ]
  }
 ],
 "holds": [
  {
   "provider": "opencode",
   "name": "opencode",
   "at": "2026-12-25T11:16:08+00:00",
   "windows": [
    {
     "id": "week",
     "used_percent": 41,
     "threshold_percent": 40,
     "resets_at": "2026-12-28T08:38:08+00:00"
    }
   ],
   "waiting": 1
  }
 ]
} satisfies Limits as Limits;

export const version = {
 "build": "0.0.0",
 "release_url": null,
 "channel": "stable",
 "can_update": true,
 "reason": "",
 "harnesses": [
  {
   "name": "claude",
   "title": "Claude Code",
   "installed": true,
   "plugin": true
  }
 ]
} satisfies VersionInfo as VersionInfo;

export const machine = {
 "ui_port": 8765,
 "tick_seconds": 45,
 "session_open": "panel",
 "console_keep_tabs": true,
 "console_close_finished": false,
 "limits_warn_percent": 90,
 "limits_pace_notify": true,
 "limits_on_exhausted": "pause",
 "limits_approval": {
  "claude": {
   "week": 80
  },
  "opencode": {
   "week": 40
  }
 },
 "claude_usage_poll": true,
 "update_channel": "stable",
 "opencode_key_set": true
} satisfies MachineSettings as MachineSettings;

export const tools = {
 "tools": [
  {
   "id": "claude",
   "name": "Claude Code",
   "abbr": "CC",
   "custom": false,
   "enabled": true,
   "state": "ok",
   "why": "",
   "efforts": [
    "low",
    "medium",
    "high",
    "xhigh",
    "max"
   ],
   "session": true,
   "reviews": true,
   "version": "2.1.4",
   "path": "C:\\Users\\…\\.local\\bin\\claude.exe",
   "login": "выполнен",
   "install": "npm install -g @anthropic-ai/claude-code",
   "error": null,
   "models": [
    "opus",
    "sonnet",
    "haiku",
    "fable"
   ],
   "models_at": null,
   "models_error": null,
   "plugin": {
    "installed": true,
    "version": "3f9c2e1"
   },
   "used_by": [
    {
     "project": null,
     "role": "planner"
    },
    {
     "project": null,
     "role": "designer"
    },
    {
     "project": null,
     "role": "worker"
    },
    {
     "project": null,
     "role": "discuss"
    },
    {
     "project": null,
     "role": "ask"
    },
    {
     "project": null,
     "role": "coordinator"
    },
    {
     "project": null,
     "role": "goal"
    }
   ]
  },
  {
   "id": "opencode",
   "name": "opencode",
   "abbr": "oc",
   "custom": false,
   "enabled": true,
   "state": "ok",
   "why": "",
   "efforts": [
    "low",
    "medium",
    "high"
   ],
   "session": true,
   "reviews": true,
   "version": "1.4.2",
   "path": "C:\\Users\\…\\AppData\\Roaming\\npm\\opencode.cmd",
   "login": "ключ opencode Go",
   "install": "npm i -g opencode-ai@latest",
   "error": null,
   "models": [
    "opencode-go/deepseek-v4.1-flash",
    "opencode-go/kimi-k2.5",
    "opencode-go/glm-5",
    "openrouter/qwen3-coder"
   ],
   "models_at": "2026-12-20T09:40:00+00:00",
   "models_error": null,
   "plugin": null,
   "used_by": [
    {
     "project": null,
     "role": "reviewer"
    }
   ]
  },
  {
   "id": "codex",
   "name": "Codex",
   "abbr": "Cx",
   "custom": false,
   "enabled": true,
   "state": "ok",
   "why": "",
   "efforts": [
    "minimal",
    "low",
    "medium",
    "high",
    "xhigh"
   ],
   "session": true,
   "reviews": true,
   "version": "0.64.0",
   "path": "C:\\Users\\…\\AppData\\Roaming\\npm\\codex.cmd",
   "login": "выполнен",
   "install": "npm install -g @openai/codex",
   "error": null,
   "models": [
    "gpt-5.2-codex",
    "gpt-5.2",
    "gpt-5.2-mini"
   ],
   "models_at": "2026-12-20T09:40:00+00:00",
   "models_error": null,
   "plugin": null,
   "used_by": []
  },
  {
   "id": "qwen",
   "name": "Qwen Code",
   "abbr": "Qw",
   "custom": false,
   "enabled": false,
   "state": "missing",
   "why": "не установлен",
   "efforts": null,
   "session": true,
   "reviews": true,
   "version": null,
   "path": null,
   "login": null,
   "install": "npm install -g @qwen-code/qwen-code@latest",
   "error": null,
   "models": [],
   "models_at": null,
   "models_error": null,
   "plugin": null,
   "used_by": []
  },
  {
   "id": "antigravity",
   "name": "Antigravity CLI",
   "abbr": "Ag",
   "custom": false,
   "enabled": true,
   "state": "login",
   "why": "нужен вход",
   "efforts": [
    "low",
    "medium",
    "high",
    "xhigh",
    "max"
   ],
   "session": true,
   "reviews": false,
   "version": "1.2.0",
   "path": "C:\\Users\\…\\AppData\\Local\\Programs\\agy\\agy.exe",
   "login": "нужен вход",
   "install": "irm https://antigravity.google/cli/install.ps1 | iex",
   "error": null,
   "models": [
    "gemini-3-pro",
    "gemini-3-flash"
   ],
   "models_at": "2026-12-20T09:40:00+00:00",
   "models_error": null,
   "plugin": null,
   "used_by": []
  },
  {
   "id": "cursor",
   "name": "Cursor CLI",
   "abbr": "Cu",
   "custom": false,
   "enabled": true,
   "state": "error",
   "why": "ошибка запуска",
   "efforts": null,
   "session": true,
   "reviews": false,
   "version": null,
   "path": "C:\\Users\\…\\AppData\\Local\\cursor-agent\\cursor-agent.exe",
   "login": "выполнен",
   "install": "irm 'https://cursor.com/install?win32=true' | iex",
   "error": "cursor-agent --version не ответил за 10 с. Проверьте, что он запускается из терминала, и нажмите «Повторить».",
   "models": [],
   "models_at": null,
   "models_error": null,
   "plugin": null,
   "used_by": []
  }
 ],
 "setup_done": true
} satisfies ToolsAnswer as ToolsAnswer;

export const toolsSetup = {
 "tools": [
  {
   "id": "claude",
   "name": "Claude Code",
   "abbr": "CC",
   "custom": false,
   "enabled": true,
   "state": "ok",
   "why": "",
   "efforts": [
    "low",
    "medium",
    "high",
    "xhigh",
    "max"
   ],
   "session": true,
   "reviews": true,
   "version": "2.1.4",
   "path": "C:\\Users\\…\\.local\\bin\\claude.exe",
   "login": "выполнен",
   "install": "npm install -g @anthropic-ai/claude-code",
   "error": null,
   "models": [
    "opus",
    "sonnet",
    "haiku",
    "fable"
   ],
   "models_at": null,
   "models_error": null,
   "plugin": {
    "installed": true,
    "version": "3f9c2e1"
   },
   "used_by": [
    {
     "project": null,
     "role": "planner"
    },
    {
     "project": null,
     "role": "designer"
    },
    {
     "project": null,
     "role": "worker"
    },
    {
     "project": null,
     "role": "discuss"
    },
    {
     "project": null,
     "role": "ask"
    },
    {
     "project": null,
     "role": "coordinator"
    },
    {
     "project": null,
     "role": "goal"
    }
   ]
  },
  {
   "id": "opencode",
   "name": "opencode",
   "abbr": "oc",
   "custom": false,
   "enabled": true,
   "state": "ok",
   "why": "",
   "efforts": [
    "low",
    "medium",
    "high"
   ],
   "session": true,
   "reviews": true,
   "version": "1.4.2",
   "path": "C:\\Users\\…\\AppData\\Roaming\\npm\\opencode.cmd",
   "login": "ключ opencode Go",
   "install": "npm i -g opencode-ai@latest",
   "error": null,
   "models": [
    "opencode-go/deepseek-v4.1-flash",
    "opencode-go/kimi-k2.5",
    "opencode-go/glm-5",
    "openrouter/qwen3-coder"
   ],
   "models_at": "2026-12-20T09:40:00+00:00",
   "models_error": null,
   "plugin": null,
   "used_by": [
    {
     "project": null,
     "role": "reviewer"
    }
   ]
  },
  {
   "id": "codex",
   "name": "Codex",
   "abbr": "Cx",
   "custom": false,
   "enabled": false,
   "state": "off",
   "why": "отключён",
   "efforts": [
    "minimal",
    "low",
    "medium",
    "high",
    "xhigh"
   ],
   "session": true,
   "reviews": true,
   "version": "0.64.0",
   "path": "C:\\Users\\…\\AppData\\Roaming\\npm\\codex.cmd",
   "login": "выполнен",
   "install": "npm install -g @openai/codex",
   "error": null,
   "models": [
    "gpt-5.2-codex",
    "gpt-5.2",
    "gpt-5.2-mini"
   ],
   "models_at": "2026-12-20T09:40:00+00:00",
   "models_error": null,
   "plugin": null,
   "used_by": []
  },
  {
   "id": "qwen",
   "name": "Qwen Code",
   "abbr": "Qw",
   "custom": false,
   "enabled": false,
   "state": "missing",
   "why": "не установлен",
   "efforts": null,
   "session": true,
   "reviews": true,
   "version": null,
   "path": null,
   "login": null,
   "install": "npm install -g @qwen-code/qwen-code@latest",
   "error": null,
   "models": [],
   "models_at": null,
   "models_error": null,
   "plugin": null,
   "used_by": []
  },
  {
   "id": "antigravity",
   "name": "Antigravity CLI",
   "abbr": "Ag",
   "custom": false,
   "enabled": false,
   "state": "off",
   "why": "отключён",
   "efforts": [
    "low",
    "medium",
    "high",
    "xhigh",
    "max"
   ],
   "session": true,
   "reviews": false,
   "version": "1.2.0",
   "path": "C:\\Users\\…\\AppData\\Local\\Programs\\agy\\agy.exe",
   "login": "нужен вход",
   "install": "irm https://antigravity.google/cli/install.ps1 | iex",
   "error": null,
   "models": [
    "gemini-3-pro",
    "gemini-3-flash"
   ],
   "models_at": "2026-12-20T09:40:00+00:00",
   "models_error": null,
   "plugin": null,
   "used_by": []
  },
  {
   "id": "cursor",
   "name": "Cursor CLI",
   "abbr": "Cu",
   "custom": false,
   "enabled": false,
   "state": "missing",
   "why": "не установлен",
   "efforts": null,
   "session": true,
   "reviews": false,
   "version": null,
   "path": null,
   "login": null,
   "install": "irm 'https://cursor.com/install?win32=true' | iex",
   "error": null,
   "models": [],
   "models_at": null,
   "models_error": null,
   "plugin": null,
   "used_by": []
  }
 ],
 "setup_done": false
} satisfies ToolsAnswer as ToolsAnswer;

export const toolsStates = {
 "tools": [
  {
   "id": "claude",
   "name": "Claude Code",
   "abbr": "CC",
   "custom": false,
   "enabled": true,
   "state": "ok",
   "why": "",
   "efforts": [
    "low",
    "medium",
    "high",
    "xhigh",
    "max"
   ],
   "session": true,
   "reviews": true,
   "version": "2.1.4",
   "path": "C:\\Users\\…\\.local\\bin\\claude.exe",
   "login": "выполнен",
   "install": "npm install -g @anthropic-ai/claude-code",
   "error": null,
   "models": [
    "opus",
    "sonnet",
    "haiku",
    "fable"
   ],
   "models_at": null,
   "models_error": null,
   "plugin": {
    "installed": true,
    "version": "3f9c2e1"
   },
   "used_by": [
    {
     "project": null,
     "role": "planner"
    },
    {
     "project": null,
     "role": "designer"
    },
    {
     "project": null,
     "role": "worker"
    },
    {
     "project": null,
     "role": "discuss"
    },
    {
     "project": null,
     "role": "ask"
    },
    {
     "project": null,
     "role": "coordinator"
    },
    {
     "project": null,
     "role": "goal"
    }
   ]
  },
  {
   "id": "opencode",
   "name": "opencode",
   "abbr": "oc",
   "custom": false,
   "enabled": true,
   "state": "ok",
   "why": "",
   "efforts": [
    "low",
    "medium",
    "high"
   ],
   "session": true,
   "reviews": true,
   "version": "1.4.2",
   "path": "C:\\Users\\…\\AppData\\Roaming\\npm\\opencode.cmd",
   "login": "ключ opencode Go",
   "install": "npm i -g opencode-ai@latest",
   "error": null,
   "models": [
    "opencode-go/deepseek-v4.1-flash",
    "opencode-go/kimi-k2.5",
    "opencode-go/glm-5",
    "openrouter/qwen3-coder"
   ],
   "models_at": "2026-12-20T09:40:00+00:00",
   "models_error": null,
   "plugin": null,
   "used_by": [
    {
     "project": null,
     "role": "reviewer"
    }
   ]
  },
  {
   "id": "codex",
   "name": "Codex",
   "abbr": "Cx",
   "custom": false,
   "enabled": false,
   "state": "off",
   "why": "отключён",
   "efforts": [
    "minimal",
    "low",
    "medium",
    "high",
    "xhigh"
   ],
   "session": true,
   "reviews": true,
   "version": "0.64.0",
   "path": "C:\\Users\\…\\AppData\\Roaming\\npm\\codex.cmd",
   "login": "выполнен",
   "install": "npm install -g @openai/codex",
   "error": null,
   "models": [
    "gpt-5.2-codex",
    "gpt-5.2",
    "gpt-5.2-mini"
   ],
   "models_at": "2026-12-20T09:40:00+00:00",
   "models_error": null,
   "plugin": null,
   "used_by": []
  },
  {
   "id": "qwen",
   "name": "Qwen Code",
   "abbr": "Qw",
   "custom": false,
   "enabled": false,
   "state": "missing",
   "why": "не установлен",
   "efforts": null,
   "session": true,
   "reviews": true,
   "version": null,
   "path": null,
   "login": null,
   "install": "npm install -g @qwen-code/qwen-code@latest",
   "error": null,
   "models": [],
   "models_at": null,
   "models_error": null,
   "plugin": null,
   "used_by": []
  },
  {
   "id": "antigravity",
   "name": "Antigravity CLI",
   "abbr": "Ag",
   "custom": false,
   "enabled": true,
   "state": "login",
   "why": "нужен вход",
   "efforts": [
    "low",
    "medium",
    "high",
    "xhigh",
    "max"
   ],
   "session": true,
   "reviews": false,
   "version": "1.2.0",
   "path": "C:\\Users\\…\\AppData\\Local\\Programs\\agy\\agy.exe",
   "login": "нужен вход",
   "install": "irm https://antigravity.google/cli/install.ps1 | iex",
   "error": null,
   "models": [
    "gemini-3-pro",
    "gemini-3-flash"
   ],
   "models_at": "2026-12-20T09:40:00+00:00",
   "models_error": null,
   "plugin": null,
   "used_by": []
  },
  {
   "id": "cursor",
   "name": "Cursor CLI",
   "abbr": "Cu",
   "custom": false,
   "enabled": true,
   "state": "error",
   "why": "ошибка запуска",
   "efforts": null,
   "session": true,
   "reviews": false,
   "version": null,
   "path": "C:\\Users\\…\\AppData\\Local\\cursor-agent\\cursor-agent.exe",
   "login": "выполнен",
   "install": "irm 'https://cursor.com/install?win32=true' | iex",
   "error": "cursor-agent --version не ответил за 10 с. Проверьте, что он запускается из терминала, и нажмите «Повторить».",
   "models": [],
   "models_at": null,
   "models_error": null,
   "plugin": null,
   "used_by": []
  },
  {
   "id": "custom-aider",
   "name": "Aider",
   "abbr": "AI",
   "custom": true,
   "enabled": true,
   "state": "ok",
   "why": "",
   "efforts": null,
   "session": false,
   "reviews": true,
   "version": null,
   "path": "C:\\Users\\…\\AppData\\Roaming\\Python\\Scripts\\aider.exe",
   "login": null,
   "install": null,
   "error": null,
   "models": [],
   "models_at": null,
   "models_error": null,
   "plugin": null,
   "used_by": [],
   "run": "aider --model {model} --message-file {prompt}",
   "models_command": null
  }
 ],
 "setup_done": true
} satisfies ToolsAnswer as ToolsAnswer;

export const projectConfig = {
 "file": ".aiflow/config.json",
 "mode": "project",
 "sections": [
  {
   "id": "gen",
   "title": "Общее",
   "intro": "Как проект представлен службе и GitHub и сколько задач идёт сразу.",
   "fields": [
    {
     "label": "О проекте",
     "hint": "Одна строка. Её видят планировщики соседних проектов службы, когда решают, куда поставить задачу. Пусто — они видят только имя проекта.",
     "kind": "controls",
     "project_only": true,
     "controls": [
      {
       "key": "description",
       "kind": "text",
       "mono": false,
       "width": 640,
       "placeholder": "Например: интернет-магазин — каталог, корзина, оплата",
       "max": 160
      }
     ]
    },
    {
     "label": "Базовая ветка",
     "hint": "От неё ответвляются ветки задач ai/<id>, в неё мержатся их PR.",
     "kind": "controls",
     "project_only": true,
     "controls": [
      {
       "key": "base_branch",
       "kind": "text",
       "mono": true,
       "width": 220,
       "placeholder": "master",
       "max": 200
      }
     ]
    },
    {
     "label": "Аккаунт GitHub",
     "hint": "Логин GitHub, когда в gh их несколько: PR, ревью и мерж идут от него. Пусто — активный аккаунт gh. Git по SSH он не меняет: remote проекта должен вести на ключ того же аккаунта.",
     "kind": "controls",
     "project_only": true,
     "controls": [
      {
       "key": "gh_account",
       "kind": "text",
       "mono": true,
       "width": 260,
       "placeholder": "активный аккаунт gh",
       "max": 39
      }
     ]
    },
    {
     "label": "Разрешения сессий",
     "hint": "auto — безопасные действия одобряет классификатор Claude Code, без вопросов вам; запреты из .claude/settings.json действуют и в нём. acceptEdits — спрашивать о каждой команде вне allow.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "permission_mode",
       "kind": "seg",
       "choices": [
        {
         "value": "auto",
         "label": "auto — решает классификатор"
        },
        {
         "value": "acceptEdits",
         "label": "acceptEdits — спрашивать"
        }
       ]
      }
     ]
    },
    {
     "label": "Задач одновременно",
     "hint": "Столько сессий задач работают сразу. Интерактивная задача и обсуждение, которые ждут вас, слот не занимают.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "concurrency",
       "kind": "num",
       "min": 1,
       "unit": "задачи"
      }
     ]
    },
    {
     "label": "Закрывать простаивающую сессию",
     "hint": "Сессия opencode держит свой сервер, пока ждёт следующего сообщения. Через столько минут без хода он закрывается; следующее сообщение открывает сессию снова, с той же беседой.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "session_idle_minutes",
       "kind": "num",
       "min": 1,
       "unit": "минут"
      }
     ]
    },
    {
     "label": "Показывать проект серверу aiflow",
     "hint": "Нода, вошедшая в сервер aiflow, показывает ему этот проект и берёт его команды.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "remote",
       "kind": "bool"
      }
     ]
    }
   ]
  },
  {
   "id": "folders",
   "title": "Папки",
   "intro": "Папки вне репозитория, о которых должны знать сессии задач: макет, данные, спецификации. Сессия получает путь и описание и читает папку сама, когда нужно.",
   "fields": [
    {
     "label": "Подключённые папки",
     "hint": "Хранится в .aiflow/config.json этого компьютера — в репозиторий не попадает. Содержимое в задание не копируется: только путь, метка и описание; папка передаётся сессии как доступная для чтения. Запись — только если разрешена. Папки нет на диске — задачи идут без неё, на странице проекта она красная. Папки видны на странице проекта под заголовком — щелчок открывает их в проводнике.",
     "kind": "folders",
     "project_only": true,
     "controls": [
      {
       "key": "folders",
       "kind": "folders"
      }
     ]
    }
   ]
  },
  {
   "id": "models",
   "title": "Модели",
   "intro": "Для каждой роли: инструмент, затем модель из доступных в нём, затем effort. Действует на сессии, запущенные после изменения.",
   "fields": [
    {
     "label": "Планировщик — сложные задачи",
     "hint": "Каждую задачу сначала получает планировщик: пишет план, поручает исполнителю или делает сам.",
     "kind": "role",
     "project_only": false,
     "controls": [
      {
       "key": "planner_tool.complex",
       "kind": "tool",
       "session": true
      },
      {
       "key": "planner_model.complex",
       "kind": "model",
       "tool_key": "planner_tool.complex",
       "required": true
      },
      {
       "key": "planner_effort.complex",
       "kind": "effort",
       "tool_key": "planner_tool.complex"
      }
     ],
     "group": "planner"
    },
    {
     "label": "Планировщик — простые задачи",
     "hint": "Задачи, которые планировщик оценил как простые.",
     "kind": "role",
     "project_only": false,
     "controls": [
      {
       "key": "planner_tool.simple",
       "kind": "tool",
       "session": true
      },
      {
       "key": "planner_model.simple",
       "kind": "model",
       "tool_key": "planner_tool.simple",
       "required": true
      },
      {
       "key": "planner_effort.simple",
       "kind": "effort",
       "tool_key": "planner_tool.simple"
      }
     ],
     "group": "planner"
    },
    {
     "label": "Окно контекста планировщика",
     "hint": "Для любого инструмента планировщика. Дойдя до него, сессия сжимает контекст. 0 — как решит сам инструмент (у Claude Code с Sonnet и Opus это ~1 млн). Это только потолок: ход оплачивается по фактическому контексту.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "planner_context",
       "kind": "num",
       "min": 0,
       "unit": "токенов"
      }
     ],
     "group": "planner"
    },
    {
     "label": "Срок кэша планировщика",
     "hint": "Только для Claude Code: сколько живёт кэш промпта. Запись на 5 минут дешевле, но после паузы дольше весь контекст пишется заново.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "planner_cache_ttl",
       "kind": "seg",
       "choices": [
        {
         "value": "",
         "label": "Как решит Claude Code"
        },
        {
         "value": "5m",
         "label": "5 минут"
        },
        {
         "value": "1h",
         "label": "1 час"
        }
       ]
      }
     ],
     "group": "planner"
    },
    {
     "label": "Дизайнер интерфейса",
     "hint": "Этап «дизайн интерфейса» перед планировщиком: только когда вы его попросили и у проекта задан предпросмотр интерфейса.",
     "kind": "role",
     "project_only": false,
     "controls": [
      {
       "key": "designer_tool",
       "kind": "tool",
       "session": true
      },
      {
       "key": "designer_model",
       "kind": "model",
       "tool_key": "designer_tool",
       "required": true
      },
      {
       "key": "designer_effort",
       "kind": "effort",
       "tool_key": "designer_tool"
      }
     ],
     "group": "designer"
    },
    {
     "label": "Окно контекста дизайнера",
     "hint": "Для любого инструмента дизайнера. Дойдя до него, сессия сжимает контекст; 0 — как решит сам инструмент.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "designer_context",
       "kind": "num",
       "min": 0,
       "unit": "токенов"
      }
     ],
     "group": "designer"
    },
    {
     "label": "Исполнитель — лёгкие задачи",
     "hint": "trivial: механическая правка по точным указаниям, без плана.",
     "kind": "role",
     "project_only": false,
     "controls": [
      {
       "key": "worker_tool.trivial",
       "kind": "tool",
       "session": true
      },
      {
       "key": "worker_model.trivial",
       "kind": "model",
       "tool_key": "worker_tool.trivial",
       "required": true
      },
      {
       "key": "worker_effort.trivial",
       "kind": "effort",
       "tool_key": "worker_tool.trivial"
      }
     ],
     "group": "worker"
    },
    {
     "label": "Исполнитель — обычные задачи",
     "hint": "simple: обычная задача.",
     "kind": "role",
     "project_only": false,
     "controls": [
      {
       "key": "worker_tool.simple",
       "kind": "tool",
       "session": true
      },
      {
       "key": "worker_model.simple",
       "kind": "model",
       "tool_key": "worker_tool.simple",
       "required": true
      },
      {
       "key": "worker_effort.simple",
       "kind": "effort",
       "tool_key": "worker_tool.simple"
      }
     ],
     "group": "worker"
    },
    {
     "label": "Исполнитель — сложные задачи",
     "hint": "complex: сложная реализация по плану.",
     "kind": "role",
     "project_only": false,
     "controls": [
      {
       "key": "worker_tool.complex",
       "kind": "tool",
       "session": true
      },
      {
       "key": "worker_model.complex",
       "kind": "model",
       "tool_key": "worker_tool.complex",
       "required": true
      },
      {
       "key": "worker_effort.complex",
       "kind": "effort",
       "tool_key": "worker_tool.complex"
      }
     ],
     "group": "worker"
    },
    {
     "label": "Effort исполнителя на Opus",
     "hint": "Когда исполнитель — Claude Code с Opus, этот effort перекрывает effort по сложности.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "worker_opus_effort",
       "kind": "seg",
       "choices": [
        {
         "value": "",
         "label": "по умолчанию"
        },
        {
         "value": "low",
         "label": "low"
        },
        {
         "value": "medium",
         "label": "medium"
        },
        {
         "value": "high",
         "label": "high"
        },
        {
         "value": "xhigh",
         "label": "xhigh"
        },
        {
         "value": "max",
         "label": "max"
        }
       ]
      }
     ],
     "group": "worker"
    },
    {
     "label": "Окно контекста исполнителя",
     "hint": "Для любого инструмента исполнителя. Дойдя до него, сессия сжимает контекст; 0 — как решит сам инструмент. 220 000: сжатий вдвое меньше, чем при 180 000, а цена почти та же. Выше 260 000 заметно дороже.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "worker_context",
       "kind": "num",
       "min": 0,
       "unit": "токенов"
      }
     ],
     "group": "worker"
    },
    {
     "label": "Срок кэша исполнителя",
     "hint": "Только для Claude Code: сколько живёт кэш промпта. Запись на 5 минут дешевле, но после паузы дольше весь контекст пишется заново.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "worker_cache_ttl",
       "kind": "seg",
       "choices": [
        {
         "value": "",
         "label": "Как решит Claude Code"
        },
        {
         "value": "5m",
         "label": "5 минут"
        },
        {
         "value": "1h",
         "label": "1 час"
        }
       ]
      }
     ],
     "group": "worker"
    },
    {
     "label": "Ревьюер",
     "hint": "Ревьюит PR и, если включена проверка плана, план до вас. Лучше брать модель другого семейства, чем у исполнителя. Применяется со следующего раунда ревью.",
     "kind": "role",
     "project_only": false,
     "controls": [
      {
       "key": "reviewer_tool",
       "kind": "tool",
       "session": false
      },
      {
       "key": "reviewer_model",
       "kind": "model",
       "tool_key": "reviewer_tool",
       "required": false
      },
      {
       "key": "reviewer_effort",
       "kind": "effort",
       "tool_key": "reviewer_tool"
      }
     ],
     "group": "reviewer"
    },
    {
     "label": "Срок кэша ревьюера",
     "hint": "Только для Claude Code: сколько живёт кэш промпта. Запись на 5 минут дешевле, но после паузы дольше весь контекст пишется заново.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "reviewer_cache_ttl",
       "kind": "seg",
       "choices": [
        {
         "value": "",
         "label": "Как решит Claude Code"
        },
        {
         "value": "5m",
         "label": "5 минут"
        },
        {
         "value": "1h",
         "label": "1 час"
        }
       ]
      }
     ],
     "group": "reviewer"
    },
    {
     "label": "Обсуждение идеи",
     "hint": "Сессия задачи «Обсудить».",
     "kind": "role",
     "project_only": false,
     "controls": [
      {
       "key": "discuss_tool",
       "kind": "tool",
       "session": true
      },
      {
       "key": "discuss_model",
       "kind": "model",
       "tool_key": "discuss_tool",
       "required": true
      },
      {
       "key": "discuss_effort",
       "kind": "effort",
       "tool_key": "discuss_tool"
      }
     ],
     "group": "talk"
    },
    {
     "label": "Вопрос о коде",
     "hint": "Сессия задачи «Спросить».",
     "kind": "role",
     "project_only": false,
     "controls": [
      {
       "key": "ask_tool",
       "kind": "tool",
       "session": true
      },
      {
       "key": "ask_model",
       "kind": "model",
       "tool_key": "ask_tool",
       "required": true
      },
      {
       "key": "ask_effort",
       "kind": "effort",
       "tool_key": "ask_tool"
      }
     ],
     "group": "talk"
    },
    {
     "label": "Координатор — чат «Дать задачу»",
     "hint": "Сменили — следующее нажатие «Дать задачу» запустит чат заново.",
     "kind": "role",
     "project_only": false,
     "controls": [
      {
       "key": "coordinator_tool",
       "kind": "tool",
       "session": true
      },
      {
       "key": "coordinator_model",
       "kind": "model",
       "tool_key": "coordinator_tool",
       "required": true
      },
      {
       "key": "coordinator_effort",
       "kind": "effort",
       "tool_key": "coordinator_tool"
      }
     ],
     "group": "coordinator"
    },
    {
     "label": "Цель",
     "hint": "Сессия цели: кругами ставит задачи и решает, что делать дальше.",
     "kind": "role",
     "project_only": false,
     "controls": [
      {
       "key": "goal_tool",
       "kind": "tool",
       "session": true
      },
      {
       "key": "goal_model",
       "kind": "model",
       "tool_key": "goal_tool",
       "required": true
      },
      {
       "key": "goal_effort",
       "kind": "effort",
       "tool_key": "goal_tool"
      }
     ],
     "group": "goal"
    }
   ],
   "groups": [
    {
     "id": "planner",
     "title": "Планировщик"
    },
    {
     "id": "designer",
     "title": "Дизайнер"
    },
    {
     "id": "worker",
     "title": "Исполнитель"
    },
    {
     "id": "reviewer",
     "title": "Ревьюер"
    },
    {
     "id": "talk",
     "title": "Обсуждение и вопросы"
    },
    {
     "id": "coordinator",
     "title": "Координатор"
    },
    {
     "id": "goal",
     "title": "Цель"
    }
   ]
  },
  {
   "id": "goals",
   "title": "Цели",
   "intro": "Задачи, которые ведёт их сессия: ставит задачи кругами.",
   "fields": [
    {
     "label": "Кругов у цели",
     "hint": "Пройдя столько кругов, цель ждёт человека. «Повторить» даёт ещё столько же.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "goal_max_rounds",
       "kind": "num",
       "min": 1,
       "unit": "кругов"
      }
     ]
    },
    {
     "label": "Планы задач цели одобряет очередь",
     "hint": "Выключено — планы задач цели приходят на одобрение вам, как обычные.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "goal_auto_approve",
       "kind": "bool"
      }
     ]
    }
   ]
  },
  {
   "id": "review",
   "title": "План и ревью",
   "intro": "Проверка плана до вас и ревью PR. Модель ревьюера — в разделе «Модели».",
   "fields": [
    {
     "label": "Проверка плана другой моделью",
     "hint": "Замечания ревьюера: ревьюер пишет замечания, планировщик один раз отвечает на них, и план идёт к вам в любом случае.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "plan_check",
       "kind": "seg",
       "choices": [
        {
         "value": "advisory",
         "label": "Замечания ревьюера"
        },
        {
         "value": "off",
         "label": "Выключена"
        }
       ]
      }
     ]
    },
    {
     "label": "Сколько раз ревьюер смотрит план",
     "hint": "На одну задачу.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "plan_check_rounds",
       "kind": "num",
       "min": 1,
       "unit": "раз"
      }
     ]
    },
    {
     "label": "Ждать ответа планировщика",
     "hint": "Столько ждать ответа на замечания, прежде чем показать план вам.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "plan_check_wait_minutes",
       "kind": "num",
       "min": 0,
       "unit": "мин"
      }
     ]
    },
    {
     "label": "От чьего имени ревью и мерж",
     "hint": "Бот — ревью и мерж от бота с токеном REVIEW_BOT_TOKEN.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "review_identity",
       "kind": "seg",
       "choices": [
        {
         "value": "self",
         "label": "Мой gh"
        },
        {
         "value": "bot",
         "label": "Бот — REVIEW_BOT_TOKEN"
        }
       ]
      }
     ]
    },
    {
     "label": "Раундов ревью",
     "hint": "Столько раундов ревью получает PR, потом он ждёт человека.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "max_rounds",
       "kind": "num",
       "min": 1,
       "unit": "раундов"
      }
     ]
    },
    {
     "label": "Раундов после «Повторить»",
     "hint": "Сколько раундов ревью даёт «Повторить», когда основные кончились.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "retry_rounds",
       "kind": "num",
       "min": 0,
       "unit": "раундов"
      }
     ]
    },
    {
     "label": "Раундов, где nit блокирует",
     "hint": "В первых раундах nit блокирует одобрение; дальше PR одобряется, если blocking нет.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "nit_rounds",
       "kind": "num",
       "min": 0,
       "unit": "раундов"
      }
     ]
    },
    {
     "label": "Сессия ревьюера в следующих раундах",
     "hint": "Продолжать: ревьюер уже прочитал план, дифф и код и смотрит только изменения — минуты вместо десяти. Новая: независимый взгляд, но раунд идёт как первый.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "reviewer_session",
       "kind": "seg",
       "choices": [
        {
         "value": "continue",
         "label": "Продолжать прошлую"
        },
        {
         "value": "fresh",
         "label": "Новая каждый раунд"
        }
       ]
      }
     ]
    },
    {
     "label": "Ревьюер молчит",
     "hint": "Ревьюер не присылает событий дольше этого — завис, его останавливают.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "reviewer_idle_minutes",
       "kind": "num",
       "min": 1,
       "unit": "мин"
      }
     ]
    },
    {
     "label": "Предел одного прогона ревьюера",
     "hint": "Большой PR читается долго.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "reviewer_timeout_minutes",
       "kind": "num",
       "min": 1,
       "unit": "мин"
      }
     ]
    },
    {
     "label": "Запускать ревью без исполнителя",
     "hint": "Ветка PR не отстаёт от базовой — aiflow запускает ревью сам и не будит сессию исполнителя: пробуждение модели стоит загрузки всего её контекста.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "auto_review",
       "kind": "bool"
      }
     ]
    },
    {
     "label": "Ревью во время CI",
     "hint": "Ревьюер читает PR, пока идёт CI: раунд короче на время сборки. Итог публикуется только при зелёном CI, при красном прогон выброшен и оплачен.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "review_during_ci",
       "kind": "bool"
      }
     ]
    },
    {
     "label": "PR на ревью сразу",
     "hint": "Сколько PR ревьюятся одновременно.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "review_concurrency",
       "kind": "num",
       "min": 1,
       "unit": "PR"
      }
     ]
    },
    {
     "label": "PR с общими файлами",
     "hint": "Одновременно: второй после мержа первого вливает базовую ветку, при том же диффе — без повторного ревью. По очереди: второй ждёт, пока первый смержится.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "review_shared_files",
       "kind": "seg",
       "choices": [
        {
         "value": "together",
         "label": "Одновременно"
        },
        {
         "value": "in_turn",
         "label": "По очереди"
        }
       ]
      }
     ]
    },
    {
     "label": "Предел диффа для ревьюера",
     "hint": "Самый большой дифф PR, который ревьюер получает целиком.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "max_diff_chars",
       "kind": "num",
       "min": 0,
       "unit": "символов"
      }
     ]
    }
   ]
  },
  {
   "id": "ci",
   "title": "CI и мерж",
   "intro": "Проверки на PR, мерж и что делать, если базовая ветка покраснела.",
   "fields": [
    {
     "label": "Проверки CI обязательны",
     "hint": "Если есть workflow — обязательны, когда в репозитории есть workflow GitHub Actions.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "require_ci",
       "kind": "seg",
       "choices": [
        {
         "value": "auto",
         "label": "Если есть workflow"
        },
        {
         "value": true,
         "label": "Всегда"
        },
        {
         "value": false,
         "label": "Нет"
        }
       ]
      }
     ]
    },
    {
     "label": "Ждать появления проверок",
     "hint": "GitHub создаёт запуск не сразу, под нагрузкой — через несколько минут после push.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "ci_appear_minutes",
       "kind": "num",
       "min": 0,
       "unit": "мин"
      }
     ]
    },
    {
     "label": "Ждать окончания CI",
     "hint": "Дольше — CI считается зависшим.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "ci_timeout_minutes",
       "kind": "num",
       "min": 1,
       "unit": "мин"
      }
     ]
    },
    {
     "label": "Попыток починить CI",
     "hint": "Сколько раз подряд ревью возвращает «CI упал», прежде чем звать человека.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "max_ci_fixes",
       "kind": "num",
       "min": 0,
       "unit": "раз"
      }
     ]
    },
    {
     "label": "Ждать мержа",
     "hint": "Одобренный PR не смержился за это время — к человеку, очередь ревью идёт дальше.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "merge_wait_minutes",
       "kind": "num",
       "min": 0,
       "unit": "мин"
      }
     ]
    },
    {
     "label": "Ждать workflow после мержа",
     "hint": "Задачи других проектов, поставленные «после» задачи этого, ждут и workflow на коммите мержа (публикацию пакета). Упали — задача уходит к человеку.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "wait_workflows",
       "kind": "bool"
      }
     ]
    },
    {
     "label": "Следить за базовой веткой",
     "hint": "Проверять CI базовой ветки после мержей; покраснела — очередь на паузе, дальше по настройке ниже.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "watch_integration",
       "kind": "bool"
      }
     ]
    },
    {
     "label": "Базовая ветка покраснела после мержа",
     "hint": "Чинить самому: aiflow перезапускает упавшие задания сборки, а если они падают снова, ставит задачу на починку — она идёт несмотря на паузу.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "base_fix",
       "kind": "seg",
       "choices": [
        {
         "value": "auto",
         "label": "Чинить самому"
        },
        {
         "value": "ask",
         "label": "Спросить меня"
        },
        {
         "value": "off",
         "label": "Только пауза"
        }
       ]
      }
     ]
    },
    {
     "label": "Перезапусков до задачи на починку",
     "hint": "0 — сразу задача.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "base_fix_reruns",
       "kind": "num",
       "min": 0,
       "unit": "раз"
      }
     ]
    },
    {
     "label": "Перезапуск при сбое раннера",
     "hint": "Сборка базовой ветки упала из-за раннера, а не кода — столько минут между перезапусками. Не меньше 5.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "base_infra_rerun_minutes",
       "kind": "num",
       "min": 5,
       "unit": "мин"
      }
     ]
    },
    {
     "label": "Команды после мержа",
     "hint": "Выполняются по очереди в папке проекта, в фоне, по одной задаче за раз. Например, выкатить смерженное на свою машину. В окружении — AIFLOW_TASK, AIFLOW_PR, AIFLOW_BASE.",
     "kind": "list",
     "project_only": false,
     "controls": [
      {
       "key": "after_merge",
       "kind": "list",
       "mono": true,
       "width": 640,
       "placeholder": "например: docker compose up -d --build",
       "max": 1000,
       "empty": "Команд нет."
      }
     ]
    },
    {
     "label": "Метки PR",
     "hint": "Метки GitHub, которыми aiflow отмечает состояние PR.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "labels.approved",
       "kind": "text",
       "mono": true,
       "width": 170,
       "placeholder": "",
       "max": 50,
       "cap": "план одобрен"
      },
      {
       "key": "labels.needs_human",
       "kind": "text",
       "mono": true,
       "width": 170,
       "placeholder": "",
       "max": 50,
       "cap": "нужен человек"
      },
      {
       "key": "labels.retry",
       "kind": "text",
       "mono": true,
       "width": 170,
       "placeholder": "",
       "max": 50,
       "cap": "повторить"
      }
     ]
    }
   ]
  },
  {
   "id": "sessions",
   "title": "Сессии задач",
   "intro": "Как сессии ищут по коду, запускают тесты и что делать с зависшими.",
   "fields": [
    {
     "label": "Поиск по коду",
     "hint": "Как принято в проекте — агенты из .claude/agents и CLAUDE.md; aiflow перестаёт подсказывать своего агента поиска.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "explorer",
       "kind": "seg",
       "choices": [
        {
         "value": "aiflow",
         "label": "Агент плагина — aiflow:explorer"
        },
        {
         "value": "project",
         "label": "Как принято в проекте"
        }
       ]
      }
     ]
    },
    {
     "label": "Поиск символа текстом",
     "hint": "Сессия ищет класс или метод через grep, rg или Grep по дереву кода. Напоминать — к выводу добавляется подсказка искать через LSP или сабагент; отклонять — команда не выполняется. Строки, логи и названные файлы не затронуты.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "search_guard",
       "kind": "seg",
       "choices": [
        {
         "value": "note",
         "label": "Напоминать"
        },
        {
         "value": "deny",
         "label": "Отклонять"
        },
        {
         "value": "off",
         "label": "Не следить"
        }
       ]
      }
     ]
    },
    {
     "label": "Команда тестов",
     "hint": "На место {args} сессия ставит то, что дала бы раннеру тестов. Когда команда задана, прямой dotnet test, pytest, npm test aiflow отклоняет. Пусто — тесты как обычно.",
     "kind": "controls",
     "project_only": true,
     "controls": [
      {
       "key": "test_command",
       "kind": "text",
       "mono": true,
       "width": 760,
       "placeholder": "например: docker run --rm -v …:/src:ro project-tests {args}",
       "max": 1000
      }
     ]
    },
    {
     "label": "Команда dev-сервера",
     "hint": "Для aiflow serve без команды; {port} заменяется свободным портом. Пусто — команду называет сессия.",
     "kind": "controls",
     "project_only": true,
     "controls": [
      {
       "key": "dev_server",
       "kind": "text",
       "mono": true,
       "width": 520,
       "placeholder": "npm run dev -- --port {port} --strictPort",
       "max": 1000
      }
     ]
    },
    {
     "label": "Предпросмотр интерфейса",
     "hint": "Команда, которая показывает компоненты в браузере, например Storybook; {port} заменяется свободным портом. С ней доступен этап «дизайн интерфейса» перед планировщиком. Пусто — этапа нет.",
     "kind": "controls",
     "project_only": true,
     "controls": [
      {
       "key": "ui_preview.command",
       "kind": "text",
       "mono": true,
       "width": 520,
       "placeholder": "npm run storybook -- --port {port} --exact-port",
       "max": 1000
      }
     ]
    },
    {
     "label": "Папка предпросмотра",
     "hint": "Где запускать команду предпросмотра: путь от корня репозитория. Пусто — корень.",
     "kind": "controls",
     "project_only": true,
     "controls": [
      {
       "key": "ui_preview.dir",
       "kind": "text",
       "mono": true,
       "width": 320,
       "placeholder": "например: web",
       "max": 1000
      }
     ]
    },
    {
     "label": "Указания дизайнеру",
     "hint": "Одна строка в задание дизайнеру: где лежат компоненты и их истории, чем пользоваться.",
     "kind": "controls",
     "project_only": true,
     "controls": [
      {
       "key": "ui_preview.notes",
       "kind": "text",
       "mono": false,
       "width": 640,
       "placeholder": "например: компоненты в web/src/ui, истории рядом с ними",
       "max": 1000
      }
     ]
    },
    {
     "label": "Подготовка рабочей копии",
     "hint": "Выполняются по очереди в новой копии задачи, в фоне, сразу после старта первой сессии. Без них LSP в копии отвечает неполно, а первая сборка начинается с восстановления.",
     "kind": "list",
     "project_only": false,
     "controls": [
      {
       "key": "worktree_setup",
       "kind": "list",
       "mono": true,
       "width": 640,
       "placeholder": "например: dotnet restore",
       "max": 1000,
       "empty": "Команд нет — свежая копия без пакетов."
      }
     ]
    },
    {
     "label": "Фоновая команда зависла",
     "hint": "Сессия ждёт фоновую команду, а та столько минут молчит — сессию останавливают и продолжают с объяснением. 0 — не следить.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "background_idle_minutes",
       "kind": "num",
       "min": 0,
       "unit": "мин"
      }
     ]
    },
    {
     "label": "Возобновлять сессию сам",
     "hint": "Сколько раз подряд монитор сам возобновляет остановленную или пропавшую сессию. 0 — никогда.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "auto_resume",
       "kind": "num",
       "min": 0,
       "unit": "раз подряд"
      }
     ]
    },
    {
     "label": "Пауза при исчерпанном лимите",
     "hint": "Когда время сброса лимита не прочитать, очередь стоит столько.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "rate_limit_pause_minutes",
       "kind": "num",
       "min": 1,
       "unit": "мин"
      }
     ]
    },
    {
     "label": "Закрывать отвеченный вопрос",
     "hint": "Вопрос с ответом без продолжения закрывается сам через столько часов.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "answered_ttl_hours",
       "kind": "num",
       "min": 0,
       "unit": "ч"
      }
     ]
    }
   ]
  },
  {
   "id": "paths",
   "title": "Защищённые пути",
   "intro": "Шаблоны glob от корня репозитория.",
   "fields": [
    {
     "label": "Только человек, и в режиме цели",
     "hint": "Задаче цели aiflow сам разрешает защищённый путь, который ей нужен: ночью спросить некого. Эти пути он не разрешает никогда. «**» — не разрешать ничего.",
     "kind": "list",
     "project_only": false,
     "controls": [
      {
       "key": "goal_keep_paths",
       "kind": "list",
       "mono": true,
       "width": 640,
       "placeholder": "например: src/Server/Auth/**",
       "max": 1000,
       "empty": "Задаче цели aiflow разрешит любой путь."
      }
     ]
    },
    {
     "label": "Защищённые пути",
     "hint": "PR, который меняет эти пути, aiflow не мержит сам — он ждёт человека. «**/auth/**» здесь нет намеренно: он задевает и экран входа во фронтенде; серверную аутентификацию защищайте путём проекта.",
     "kind": "list",
     "project_only": false,
     "controls": [
      {
       "key": "protected_paths",
       "kind": "list",
       "mono": true,
       "width": 640,
       "placeholder": "например: src/Server/Auth/**",
       "max": 1000,
       "empty": "Защищённых путей нет."
      }
     ]
    }
   ]
  },
  {
   "id": "notify",
   "title": "Уведомления",
   "intro": "Кого и о чём будит очередь.",
   "fields": [
    {
     "label": "Что монитор пишет оркестратору",
     "hint": "Каждая строка будит модель оркестратора. Только ответы — ответы на ваши вопросы о коде.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "notify",
       "kind": "seg",
       "choices": [
        {
         "value": "answers",
         "label": "Только ответы"
        },
        {
         "value": "important",
         "label": "Всё, что ждёт вас"
        },
        {
         "value": "all",
         "label": "Все события"
        },
        {
         "value": "none",
         "label": "Ничего"
        }
       ]
      }
     ]
    },
    {
     "label": "Системные уведомления",
     "hint": "О том, что ждёт вас: план готов, нужен ответ, смержено. Со звуком — только когда ждут вашего решения. От настройки выше не зависят.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "desktop_notify",
       "kind": "bool"
      }
     ]
    }
   ]
  },
  {
   "id": "keep",
   "title": "Хранение",
   "intro": "Когда удалять то, что осталось от законченных задач.",
   "fields": [
    {
     "label": "Рабочая копия законченной задачи",
     "hint": "Сборка и пакеты занимают гигабайты. Ветка ai/<id> остаётся, незакоммиченное уходит в git stash. -1 — не удалять.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "worktree_keep_hours",
       "kind": "num",
       "min": -1,
       "unit": "ч"
      }
     ]
    },
    {
     "label": "Сессии законченной задачи",
     "hint": "Столько дней их можно читать и продолжать. 0 — не удалять.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "session_keep_days",
       "kind": "num",
       "min": 0,
       "unit": "дн."
      }
     ]
    },
    {
     "label": "Приложенные файлы",
     "hint": "Файлы из «Добавить файлы» и aiflow attach. 0 — не удалять.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "files_keep_days",
       "kind": "num",
       "min": 0,
       "unit": "дн."
      }
     ]
    }
   ]
  }
 ],
 "claude_models": [
  [
   "opus",
   "Opus"
  ],
  [
   "sonnet",
   "Sonnet"
  ],
  [
   "haiku",
   "Haiku"
  ],
  [
   "fable",
   "Fable"
  ]
 ],
 "efforts": [
  "low",
  "medium",
  "high",
  "xhigh",
  "max"
 ],
 "options": [
  {
   "key": "description",
   "value": "Интернет-магазин — каталог, корзина, оплата",
   "default": "",
   "is_set": true
  },
  {
   "key": "base_branch",
   "value": "master",
   "default": "master",
   "is_set": false
  },
  {
   "key": "gh_account",
   "value": "",
   "default": "",
   "is_set": false
  },
  {
   "key": "permission_mode",
   "value": "auto",
   "default": "auto",
   "is_set": false
  },
  {
   "key": "concurrency",
   "value": 2,
   "default": 2,
   "is_set": false
  },
  {
   "key": "session_idle_minutes",
   "value": 30,
   "default": 30,
   "is_set": false
  },
  {
   "key": "remote",
   "value": true,
   "default": true,
   "is_set": false
  },
  {
   "key": "folders",
   "value": [
    {
     "path": "C:\\Users\\me\\.aiflow\\design\\shop-panel",
     "label": "UI",
     "description": "Макет панели: сверяться при задачах по интерфейсу. Что менять — в HANDOFF.md",
     "access": "read",
     "roles": [
      "planner",
      "worker",
      "reviewer"
     ]
    },
    {
     "path": "D:\\datasets\\order-samples",
     "label": "Примеры заказов",
     "description": "Обезличенные заказы по типам (оплачен, возврат, отмена) — для тестов выгрузки и отчётов. Большие файлы, не копировать в репозиторий.",
     "access": "read",
     "roles": [
      "worker"
     ]
    },
    {
     "path": "D:\\specs\\shop-api",
     "label": "Спека API",
     "description": "OpenAPI и договорённости с клиентами по формату ответов.",
     "access": "read",
     "roles": [
      "planner",
      "reviewer"
     ]
    }
   ],
   "default": null,
   "is_set": true
  },
  {
   "key": "planner_tool.complex",
   "value": "claude",
   "default": "claude",
   "is_set": false
  },
  {
   "key": "planner_model.complex",
   "value": "sonnet",
   "default": "opus",
   "is_set": true
  },
  {
   "key": "planner_effort.complex",
   "value": "medium",
   "default": "medium",
   "is_set": false
  },
  {
   "key": "planner_tool.simple",
   "value": "claude",
   "default": "claude",
   "is_set": false
  },
  {
   "key": "planner_model.simple",
   "value": "sonnet",
   "default": "opus",
   "is_set": true
  },
  {
   "key": "planner_effort.simple",
   "value": "medium",
   "default": "medium",
   "is_set": false
  },
  {
   "key": "planner_context",
   "value": 400000,
   "default": 400000,
   "is_set": false
  },
  {
   "key": "planner_cache_ttl",
   "value": "",
   "default": "",
   "is_set": false
  },
  {
   "key": "designer_tool",
   "value": "claude",
   "default": "claude",
   "is_set": false
  },
  {
   "key": "designer_model",
   "value": "opus",
   "default": "opus",
   "is_set": false
  },
  {
   "key": "designer_effort",
   "value": "medium",
   "default": "medium",
   "is_set": false
  },
  {
   "key": "designer_context",
   "value": 220000,
   "default": 220000,
   "is_set": false
  },
  {
   "key": "worker_tool.trivial",
   "value": "claude",
   "default": "claude",
   "is_set": false
  },
  {
   "key": "worker_model.trivial",
   "value": "haiku",
   "default": "haiku",
   "is_set": false
  },
  {
   "key": "worker_effort.trivial",
   "value": "high",
   "default": "high",
   "is_set": false
  },
  {
   "key": "worker_tool.simple",
   "value": "claude",
   "default": "claude",
   "is_set": false
  },
  {
   "key": "worker_model.simple",
   "value": "sonnet",
   "default": "sonnet",
   "is_set": false
  },
  {
   "key": "worker_effort.simple",
   "value": "medium",
   "default": "medium",
   "is_set": false
  },
  {
   "key": "worker_tool.complex",
   "value": "claude",
   "default": "claude",
   "is_set": false
  },
  {
   "key": "worker_model.complex",
   "value": "opus",
   "default": "opus",
   "is_set": false
  },
  {
   "key": "worker_effort.complex",
   "value": "high",
   "default": "high",
   "is_set": false
  },
  {
   "key": "worker_opus_effort",
   "value": "medium",
   "default": "medium",
   "is_set": false
  },
  {
   "key": "worker_context",
   "value": 220000,
   "default": 220000,
   "is_set": false
  },
  {
   "key": "worker_cache_ttl",
   "value": "",
   "default": "",
   "is_set": false
  },
  {
   "key": "reviewer_tool",
   "value": "opencode",
   "default": "opencode",
   "is_set": false
  },
  {
   "key": "reviewer_model",
   "value": "opencode-go/deepseek-v4.1-flash",
   "default": "opencode-go/deepseek-v4.1-flash",
   "is_set": true
  },
  {
   "key": "reviewer_effort",
   "value": "",
   "default": "",
   "is_set": false
  },
  {
   "key": "reviewer_cache_ttl",
   "value": "",
   "default": "",
   "is_set": false
  },
  {
   "key": "discuss_tool",
   "value": "claude",
   "default": "claude",
   "is_set": false
  },
  {
   "key": "discuss_model",
   "value": "opus",
   "default": "opus",
   "is_set": false
  },
  {
   "key": "discuss_effort",
   "value": "high",
   "default": "high",
   "is_set": false
  },
  {
   "key": "ask_tool",
   "value": "claude",
   "default": "claude",
   "is_set": false
  },
  {
   "key": "ask_model",
   "value": "sonnet",
   "default": "sonnet",
   "is_set": false
  },
  {
   "key": "ask_effort",
   "value": "medium",
   "default": "medium",
   "is_set": false
  },
  {
   "key": "coordinator_tool",
   "value": "claude",
   "default": "claude",
   "is_set": false
  },
  {
   "key": "coordinator_model",
   "value": "sonnet",
   "default": "sonnet",
   "is_set": false
  },
  {
   "key": "coordinator_effort",
   "value": "",
   "default": "",
   "is_set": false
  },
  {
   "key": "goal_tool",
   "value": "claude",
   "default": "claude",
   "is_set": false
  },
  {
   "key": "goal_model",
   "value": "opus",
   "default": "opus",
   "is_set": false
  },
  {
   "key": "goal_effort",
   "value": "high",
   "default": "high",
   "is_set": false
  },
  {
   "key": "goal_max_rounds",
   "value": 10,
   "default": 10,
   "is_set": false
  },
  {
   "key": "goal_auto_approve",
   "value": true,
   "default": true,
   "is_set": false
  },
  {
   "key": "plan_check",
   "value": "advisory",
   "default": "advisory",
   "is_set": false
  },
  {
   "key": "plan_check_rounds",
   "value": 1,
   "default": 1,
   "is_set": false
  },
  {
   "key": "plan_check_wait_minutes",
   "value": 20,
   "default": 20,
   "is_set": false
  },
  {
   "key": "review_identity",
   "value": "self",
   "default": "self",
   "is_set": false
  },
  {
   "key": "max_rounds",
   "value": 5,
   "default": 5,
   "is_set": false
  },
  {
   "key": "retry_rounds",
   "value": 2,
   "default": 2,
   "is_set": false
  },
  {
   "key": "nit_rounds",
   "value": 1,
   "default": 1,
   "is_set": false
  },
  {
   "key": "reviewer_session",
   "value": "continue",
   "default": "continue",
   "is_set": false
  },
  {
   "key": "reviewer_idle_minutes",
   "value": 5,
   "default": 5,
   "is_set": false
  },
  {
   "key": "reviewer_timeout_minutes",
   "value": 45,
   "default": 45,
   "is_set": false
  },
  {
   "key": "auto_review",
   "value": true,
   "default": true,
   "is_set": false
  },
  {
   "key": "review_during_ci",
   "value": true,
   "default": true,
   "is_set": false
  },
  {
   "key": "review_concurrency",
   "value": 2,
   "default": 2,
   "is_set": false
  },
  {
   "key": "review_shared_files",
   "value": "together",
   "default": "together",
   "is_set": false
  },
  {
   "key": "max_diff_chars",
   "value": 150000,
   "default": 150000,
   "is_set": false
  },
  {
   "key": "require_ci",
   "value": "auto",
   "default": "auto",
   "is_set": false
  },
  {
   "key": "ci_appear_minutes",
   "value": 10,
   "default": 10,
   "is_set": false
  },
  {
   "key": "ci_timeout_minutes",
   "value": 45,
   "default": 45,
   "is_set": false
  },
  {
   "key": "max_ci_fixes",
   "value": 5,
   "default": 5,
   "is_set": false
  },
  {
   "key": "merge_wait_minutes",
   "value": 60,
   "default": 60,
   "is_set": false
  },
  {
   "key": "wait_workflows",
   "value": true,
   "default": true,
   "is_set": false
  },
  {
   "key": "watch_integration",
   "value": true,
   "default": true,
   "is_set": false
  },
  {
   "key": "base_fix",
   "value": "ask",
   "default": "ask",
   "is_set": false
  },
  {
   "key": "base_fix_reruns",
   "value": 1,
   "default": 1,
   "is_set": false
  },
  {
   "key": "base_infra_rerun_minutes",
   "value": 30,
   "default": 30,
   "is_set": false
  },
  {
   "key": "after_merge",
   "value": [],
   "default": [],
   "is_set": false
  },
  {
   "key": "labels.approved",
   "value": "plan-approved",
   "default": "plan-approved",
   "is_set": false
  },
  {
   "key": "labels.needs_human",
   "value": "needs-human",
   "default": "needs-human",
   "is_set": false
  },
  {
   "key": "labels.retry",
   "value": "retry",
   "default": "retry",
   "is_set": false
  },
  {
   "key": "explorer",
   "value": "aiflow",
   "default": "aiflow",
   "is_set": false
  },
  {
   "key": "search_guard",
   "value": "deny",
   "default": "deny",
   "is_set": false
  },
  {
   "key": "test_command",
   "value": "docker run --rm -v \"$(pwd)\":/src:ro webshop-tests {args}",
   "default": "",
   "is_set": true
  },
  {
   "key": "dev_server",
   "value": "",
   "default": "",
   "is_set": false
  },
  {
   "key": "ui_preview.command",
   "value": "",
   "default": "",
   "is_set": false
  },
  {
   "key": "ui_preview.dir",
   "value": "",
   "default": "",
   "is_set": false
  },
  {
   "key": "ui_preview.notes",
   "value": "",
   "default": "",
   "is_set": false
  },
  {
   "key": "worktree_setup",
   "value": [],
   "default": [],
   "is_set": false
  },
  {
   "key": "background_idle_minutes",
   "value": 30,
   "default": 30,
   "is_set": false
  },
  {
   "key": "auto_resume",
   "value": 1,
   "default": 1,
   "is_set": false
  },
  {
   "key": "rate_limit_pause_minutes",
   "value": 30,
   "default": 30,
   "is_set": false
  },
  {
   "key": "answered_ttl_hours",
   "value": 24,
   "default": 24,
   "is_set": false
  },
  {
   "key": "goal_keep_paths",
   "value": [
    ".aiflow/**",
    ".claude/**",
    ".opencode/**",
    "**/*.env*",
    "**/payments/**",
    "infra/**"
   ],
   "default": [
    ".aiflow/**",
    ".claude/**",
    ".opencode/**",
    "**/*.env*",
    "**/payments/**",
    "infra/**"
   ],
   "is_set": false
  },
  {
   "key": "protected_paths",
   "value": [
    ".github/**",
    ".claude/**",
    ".opencode/**",
    ".aiflow/**",
    "design/**",
    "components/ui/**",
    "**/migrations/**",
    "package-lock.json",
    "pnpm-lock.yaml",
    "yarn.lock",
    "poetry.lock",
    "pyproject.toml",
    "package.json",
    "tsconfig*.json",
    ".eslintrc*",
    "eslint.config.*",
    "jest.config*",
    "vitest.config*",
    "pytest.ini",
    "setup.cfg",
    "**/payments/**",
    "infra/**",
    "**/*.env*"
   ],
   "default": [
    ".github/**",
    ".claude/**",
    ".opencode/**",
    ".aiflow/**",
    "design/**",
    "components/ui/**",
    "**/migrations/**",
    "package-lock.json",
    "pnpm-lock.yaml",
    "yarn.lock",
    "poetry.lock",
    "pyproject.toml",
    "package.json",
    "tsconfig*.json",
    ".eslintrc*",
    "eslint.config.*",
    "jest.config*",
    "vitest.config*",
    "pytest.ini",
    "setup.cfg",
    "**/payments/**",
    "infra/**",
    "**/*.env*"
   ],
   "is_set": false
  },
  {
   "key": "notify",
   "value": "answers",
   "default": "answers",
   "is_set": false
  },
  {
   "key": "desktop_notify",
   "value": true,
   "default": true,
   "is_set": false
  },
  {
   "key": "worktree_keep_hours",
   "value": 1,
   "default": 1,
   "is_set": false
  },
  {
   "key": "session_keep_days",
   "value": 14,
   "default": 14,
   "is_set": false
  },
  {
   "key": "files_keep_days",
   "value": 30,
   "default": 30,
   "is_set": false
  }
 ],
 "models": {
  "opencode": [
   "deepseek/deepseek-chat",
   "opencode-go/deepseek-v4.1-flash",
   "opencode-go/glm-5",
   "opencode-go/kimi-k2.5",
   "openrouter/deepseek-v4.1",
   "openrouter/qwen3-coder"
  ],
  "opencode_error": "",
  "tools": [
   {
    "id": "claude",
    "name": "Claude Code",
    "state": "ok",
    "why": "",
    "models": [
     "opus",
     "sonnet",
     "haiku",
     "fable"
    ],
    "models_at": null,
    "models_error": null,
    "efforts": [
     "low",
     "medium",
     "high",
     "xhigh",
     "max"
    ],
    "session": true
   },
   {
    "id": "opencode",
    "name": "opencode",
    "state": "ok",
    "why": "",
    "models": [
     "opencode-go/deepseek-v4.1-flash",
     "opencode-go/kimi-k2.5",
     "opencode-go/glm-5",
     "openrouter/qwen3-coder"
    ],
    "models_at": "2026-12-20T09:40:00+00:00",
    "models_error": null,
    "efforts": [
     "low",
     "medium",
     "high"
    ],
    "session": true
   },
   {
    "id": "codex",
    "name": "Codex",
    "state": "ok",
    "why": "",
    "models": [
     "gpt-5.2-codex",
     "gpt-5.2",
     "gpt-5.2-mini"
    ],
    "models_at": "2026-12-20T09:40:00+00:00",
    "models_error": null,
    "efforts": [
     "minimal",
     "low",
     "medium",
     "high",
     "xhigh"
    ],
    "session": true
   },
   {
    "id": "qwen",
    "name": "Qwen Code",
    "state": "missing",
    "why": "не установлен",
    "models": [],
    "models_at": null,
    "models_error": null,
    "efforts": null,
    "session": true
   },
   {
    "id": "antigravity",
    "name": "Antigravity CLI",
    "state": "login",
    "why": "нужен вход",
    "models": [
     "gemini-3-pro",
     "gemini-3-flash"
    ],
    "models_at": "2026-12-20T09:40:00+00:00",
    "models_error": null,
    "efforts": [
     "low",
     "medium",
     "high",
     "xhigh",
     "max"
    ],
    "session": true
   },
   {
    "id": "cursor",
    "name": "Cursor CLI",
    "state": "error",
    "why": "ошибка запуска",
    "models": [],
    "models_at": null,
    "models_error": null,
    "efforts": null,
    "session": true
   }
  ]
 }
} satisfies ConfigAnswer as ConfigAnswer;

export const projectConfigTools = {
 "file": ".aiflow/config.json",
 "mode": "project",
 "sections": [
  {
   "id": "gen",
   "title": "Общее",
   "intro": "Как проект представлен службе и GitHub и сколько задач идёт сразу.",
   "fields": [
    {
     "label": "О проекте",
     "hint": "Одна строка. Её видят планировщики соседних проектов службы, когда решают, куда поставить задачу. Пусто — они видят только имя проекта.",
     "kind": "controls",
     "project_only": true,
     "controls": [
      {
       "key": "description",
       "kind": "text",
       "mono": false,
       "width": 640,
       "placeholder": "Например: интернет-магазин — каталог, корзина, оплата",
       "max": 160
      }
     ]
    },
    {
     "label": "Базовая ветка",
     "hint": "От неё ответвляются ветки задач ai/<id>, в неё мержатся их PR.",
     "kind": "controls",
     "project_only": true,
     "controls": [
      {
       "key": "base_branch",
       "kind": "text",
       "mono": true,
       "width": 220,
       "placeholder": "master",
       "max": 200
      }
     ]
    },
    {
     "label": "Аккаунт GitHub",
     "hint": "Логин GitHub, когда в gh их несколько: PR, ревью и мерж идут от него. Пусто — активный аккаунт gh. Git по SSH он не меняет: remote проекта должен вести на ключ того же аккаунта.",
     "kind": "controls",
     "project_only": true,
     "controls": [
      {
       "key": "gh_account",
       "kind": "text",
       "mono": true,
       "width": 260,
       "placeholder": "активный аккаунт gh",
       "max": 39
      }
     ]
    },
    {
     "label": "Разрешения сессий",
     "hint": "auto — безопасные действия одобряет классификатор Claude Code, без вопросов вам; запреты из .claude/settings.json действуют и в нём. acceptEdits — спрашивать о каждой команде вне allow.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "permission_mode",
       "kind": "seg",
       "choices": [
        {
         "value": "auto",
         "label": "auto — решает классификатор"
        },
        {
         "value": "acceptEdits",
         "label": "acceptEdits — спрашивать"
        }
       ]
      }
     ]
    },
    {
     "label": "Задач одновременно",
     "hint": "Столько сессий задач работают сразу. Интерактивная задача и обсуждение, которые ждут вас, слот не занимают.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "concurrency",
       "kind": "num",
       "min": 1,
       "unit": "задачи"
      }
     ]
    },
    {
     "label": "Закрывать простаивающую сессию",
     "hint": "Сессия opencode держит свой сервер, пока ждёт следующего сообщения. Через столько минут без хода он закрывается; следующее сообщение открывает сессию снова, с той же беседой.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "session_idle_minutes",
       "kind": "num",
       "min": 1,
       "unit": "минут"
      }
     ]
    },
    {
     "label": "Показывать проект серверу aiflow",
     "hint": "Нода, вошедшая в сервер aiflow, показывает ему этот проект и берёт его команды.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "remote",
       "kind": "bool"
      }
     ]
    }
   ]
  },
  {
   "id": "folders",
   "title": "Папки",
   "intro": "Папки вне репозитория, о которых должны знать сессии задач: макет, данные, спецификации. Сессия получает путь и описание и читает папку сама, когда нужно.",
   "fields": [
    {
     "label": "Подключённые папки",
     "hint": "Хранится в .aiflow/config.json этого компьютера — в репозиторий не попадает. Содержимое в задание не копируется: только путь, метка и описание; папка передаётся сессии как доступная для чтения. Запись — только если разрешена. Папки нет на диске — задачи идут без неё, на странице проекта она красная. Папки видны на странице проекта под заголовком — щелчок открывает их в проводнике.",
     "kind": "folders",
     "project_only": true,
     "controls": [
      {
       "key": "folders",
       "kind": "folders"
      }
     ]
    }
   ]
  },
  {
   "id": "models",
   "title": "Модели",
   "intro": "Для каждой роли: инструмент, затем модель из доступных в нём, затем effort. Действует на сессии, запущенные после изменения.",
   "fields": [
    {
     "label": "Планировщик — сложные задачи",
     "hint": "Каждую задачу сначала получает планировщик: пишет план, поручает исполнителю или делает сам.",
     "kind": "role",
     "project_only": false,
     "controls": [
      {
       "key": "planner_tool.complex",
       "kind": "tool",
       "session": true
      },
      {
       "key": "planner_model.complex",
       "kind": "model",
       "tool_key": "planner_tool.complex",
       "required": true
      },
      {
       "key": "planner_effort.complex",
       "kind": "effort",
       "tool_key": "planner_tool.complex"
      }
     ],
     "group": "planner"
    },
    {
     "label": "Планировщик — простые задачи",
     "hint": "Задачи, которые планировщик оценил как простые.",
     "kind": "role",
     "project_only": false,
     "controls": [
      {
       "key": "planner_tool.simple",
       "kind": "tool",
       "session": true
      },
      {
       "key": "planner_model.simple",
       "kind": "model",
       "tool_key": "planner_tool.simple",
       "required": true
      },
      {
       "key": "planner_effort.simple",
       "kind": "effort",
       "tool_key": "planner_tool.simple"
      }
     ],
     "group": "planner"
    },
    {
     "label": "Окно контекста планировщика",
     "hint": "Для любого инструмента планировщика. Дойдя до него, сессия сжимает контекст. 0 — как решит сам инструмент (у Claude Code с Sonnet и Opus это ~1 млн). Это только потолок: ход оплачивается по фактическому контексту.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "planner_context",
       "kind": "num",
       "min": 0,
       "unit": "токенов"
      }
     ],
     "group": "planner"
    },
    {
     "label": "Срок кэша планировщика",
     "hint": "Только для Claude Code: сколько живёт кэш промпта. Запись на 5 минут дешевле, но после паузы дольше весь контекст пишется заново.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "planner_cache_ttl",
       "kind": "seg",
       "choices": [
        {
         "value": "",
         "label": "Как решит Claude Code"
        },
        {
         "value": "5m",
         "label": "5 минут"
        },
        {
         "value": "1h",
         "label": "1 час"
        }
       ]
      }
     ],
     "group": "planner"
    },
    {
     "label": "Дизайнер интерфейса",
     "hint": "Этап «дизайн интерфейса» перед планировщиком: только когда вы его попросили и у проекта задан предпросмотр интерфейса.",
     "kind": "role",
     "project_only": false,
     "controls": [
      {
       "key": "designer_tool",
       "kind": "tool",
       "session": true
      },
      {
       "key": "designer_model",
       "kind": "model",
       "tool_key": "designer_tool",
       "required": true
      },
      {
       "key": "designer_effort",
       "kind": "effort",
       "tool_key": "designer_tool"
      }
     ],
     "group": "designer"
    },
    {
     "label": "Окно контекста дизайнера",
     "hint": "Для любого инструмента дизайнера. Дойдя до него, сессия сжимает контекст; 0 — как решит сам инструмент.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "designer_context",
       "kind": "num",
       "min": 0,
       "unit": "токенов"
      }
     ],
     "group": "designer"
    },
    {
     "label": "Исполнитель — лёгкие задачи",
     "hint": "trivial: механическая правка по точным указаниям, без плана.",
     "kind": "role",
     "project_only": false,
     "controls": [
      {
       "key": "worker_tool.trivial",
       "kind": "tool",
       "session": true
      },
      {
       "key": "worker_model.trivial",
       "kind": "model",
       "tool_key": "worker_tool.trivial",
       "required": true
      },
      {
       "key": "worker_effort.trivial",
       "kind": "effort",
       "tool_key": "worker_tool.trivial"
      }
     ],
     "group": "worker"
    },
    {
     "label": "Исполнитель — обычные задачи",
     "hint": "simple: обычная задача.",
     "kind": "role",
     "project_only": false,
     "controls": [
      {
       "key": "worker_tool.simple",
       "kind": "tool",
       "session": true
      },
      {
       "key": "worker_model.simple",
       "kind": "model",
       "tool_key": "worker_tool.simple",
       "required": true
      },
      {
       "key": "worker_effort.simple",
       "kind": "effort",
       "tool_key": "worker_tool.simple"
      }
     ],
     "group": "worker"
    },
    {
     "label": "Исполнитель — сложные задачи",
     "hint": "complex: сложная реализация по плану.",
     "kind": "role",
     "project_only": false,
     "controls": [
      {
       "key": "worker_tool.complex",
       "kind": "tool",
       "session": true
      },
      {
       "key": "worker_model.complex",
       "kind": "model",
       "tool_key": "worker_tool.complex",
       "required": true
      },
      {
       "key": "worker_effort.complex",
       "kind": "effort",
       "tool_key": "worker_tool.complex"
      }
     ],
     "group": "worker"
    },
    {
     "label": "Effort исполнителя на Opus",
     "hint": "Когда исполнитель — Claude Code с Opus, этот effort перекрывает effort по сложности.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "worker_opus_effort",
       "kind": "seg",
       "choices": [
        {
         "value": "",
         "label": "по умолчанию"
        },
        {
         "value": "low",
         "label": "low"
        },
        {
         "value": "medium",
         "label": "medium"
        },
        {
         "value": "high",
         "label": "high"
        },
        {
         "value": "xhigh",
         "label": "xhigh"
        },
        {
         "value": "max",
         "label": "max"
        }
       ]
      }
     ],
     "group": "worker"
    },
    {
     "label": "Окно контекста исполнителя",
     "hint": "Для любого инструмента исполнителя. Дойдя до него, сессия сжимает контекст; 0 — как решит сам инструмент. 220 000: сжатий вдвое меньше, чем при 180 000, а цена почти та же. Выше 260 000 заметно дороже.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "worker_context",
       "kind": "num",
       "min": 0,
       "unit": "токенов"
      }
     ],
     "group": "worker"
    },
    {
     "label": "Срок кэша исполнителя",
     "hint": "Только для Claude Code: сколько живёт кэш промпта. Запись на 5 минут дешевле, но после паузы дольше весь контекст пишется заново.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "worker_cache_ttl",
       "kind": "seg",
       "choices": [
        {
         "value": "",
         "label": "Как решит Claude Code"
        },
        {
         "value": "5m",
         "label": "5 минут"
        },
        {
         "value": "1h",
         "label": "1 час"
        }
       ]
      }
     ],
     "group": "worker"
    },
    {
     "label": "Ревьюер",
     "hint": "Ревьюит PR и, если включена проверка плана, план до вас. Лучше брать модель другого семейства, чем у исполнителя. Применяется со следующего раунда ревью.",
     "kind": "role",
     "project_only": false,
     "controls": [
      {
       "key": "reviewer_tool",
       "kind": "tool",
       "session": false
      },
      {
       "key": "reviewer_model",
       "kind": "model",
       "tool_key": "reviewer_tool",
       "required": false
      },
      {
       "key": "reviewer_effort",
       "kind": "effort",
       "tool_key": "reviewer_tool"
      }
     ],
     "group": "reviewer"
    },
    {
     "label": "Срок кэша ревьюера",
     "hint": "Только для Claude Code: сколько живёт кэш промпта. Запись на 5 минут дешевле, но после паузы дольше весь контекст пишется заново.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "reviewer_cache_ttl",
       "kind": "seg",
       "choices": [
        {
         "value": "",
         "label": "Как решит Claude Code"
        },
        {
         "value": "5m",
         "label": "5 минут"
        },
        {
         "value": "1h",
         "label": "1 час"
        }
       ]
      }
     ],
     "group": "reviewer"
    },
    {
     "label": "Обсуждение идеи",
     "hint": "Сессия задачи «Обсудить».",
     "kind": "role",
     "project_only": false,
     "controls": [
      {
       "key": "discuss_tool",
       "kind": "tool",
       "session": true
      },
      {
       "key": "discuss_model",
       "kind": "model",
       "tool_key": "discuss_tool",
       "required": true
      },
      {
       "key": "discuss_effort",
       "kind": "effort",
       "tool_key": "discuss_tool"
      }
     ],
     "group": "talk"
    },
    {
     "label": "Вопрос о коде",
     "hint": "Сессия задачи «Спросить».",
     "kind": "role",
     "project_only": false,
     "controls": [
      {
       "key": "ask_tool",
       "kind": "tool",
       "session": true
      },
      {
       "key": "ask_model",
       "kind": "model",
       "tool_key": "ask_tool",
       "required": true
      },
      {
       "key": "ask_effort",
       "kind": "effort",
       "tool_key": "ask_tool"
      }
     ],
     "group": "talk"
    },
    {
     "label": "Координатор — чат «Дать задачу»",
     "hint": "Сменили — следующее нажатие «Дать задачу» запустит чат заново.",
     "kind": "role",
     "project_only": false,
     "controls": [
      {
       "key": "coordinator_tool",
       "kind": "tool",
       "session": true
      },
      {
       "key": "coordinator_model",
       "kind": "model",
       "tool_key": "coordinator_tool",
       "required": true
      },
      {
       "key": "coordinator_effort",
       "kind": "effort",
       "tool_key": "coordinator_tool"
      }
     ],
     "group": "coordinator"
    },
    {
     "label": "Цель",
     "hint": "Сессия цели: кругами ставит задачи и решает, что делать дальше.",
     "kind": "role",
     "project_only": false,
     "controls": [
      {
       "key": "goal_tool",
       "kind": "tool",
       "session": true
      },
      {
       "key": "goal_model",
       "kind": "model",
       "tool_key": "goal_tool",
       "required": true
      },
      {
       "key": "goal_effort",
       "kind": "effort",
       "tool_key": "goal_tool"
      }
     ],
     "group": "goal"
    }
   ],
   "groups": [
    {
     "id": "planner",
     "title": "Планировщик"
    },
    {
     "id": "designer",
     "title": "Дизайнер"
    },
    {
     "id": "worker",
     "title": "Исполнитель"
    },
    {
     "id": "reviewer",
     "title": "Ревьюер"
    },
    {
     "id": "talk",
     "title": "Обсуждение и вопросы"
    },
    {
     "id": "coordinator",
     "title": "Координатор"
    },
    {
     "id": "goal",
     "title": "Цель"
    }
   ]
  },
  {
   "id": "goals",
   "title": "Цели",
   "intro": "Задачи, которые ведёт их сессия: ставит задачи кругами.",
   "fields": [
    {
     "label": "Кругов у цели",
     "hint": "Пройдя столько кругов, цель ждёт человека. «Повторить» даёт ещё столько же.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "goal_max_rounds",
       "kind": "num",
       "min": 1,
       "unit": "кругов"
      }
     ]
    },
    {
     "label": "Планы задач цели одобряет очередь",
     "hint": "Выключено — планы задач цели приходят на одобрение вам, как обычные.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "goal_auto_approve",
       "kind": "bool"
      }
     ]
    }
   ]
  },
  {
   "id": "review",
   "title": "План и ревью",
   "intro": "Проверка плана до вас и ревью PR. Модель ревьюера — в разделе «Модели».",
   "fields": [
    {
     "label": "Проверка плана другой моделью",
     "hint": "Замечания ревьюера: ревьюер пишет замечания, планировщик один раз отвечает на них, и план идёт к вам в любом случае.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "plan_check",
       "kind": "seg",
       "choices": [
        {
         "value": "advisory",
         "label": "Замечания ревьюера"
        },
        {
         "value": "off",
         "label": "Выключена"
        }
       ]
      }
     ]
    },
    {
     "label": "Сколько раз ревьюер смотрит план",
     "hint": "На одну задачу.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "plan_check_rounds",
       "kind": "num",
       "min": 1,
       "unit": "раз"
      }
     ]
    },
    {
     "label": "Ждать ответа планировщика",
     "hint": "Столько ждать ответа на замечания, прежде чем показать план вам.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "plan_check_wait_minutes",
       "kind": "num",
       "min": 0,
       "unit": "мин"
      }
     ]
    },
    {
     "label": "От чьего имени ревью и мерж",
     "hint": "Бот — ревью и мерж от бота с токеном REVIEW_BOT_TOKEN.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "review_identity",
       "kind": "seg",
       "choices": [
        {
         "value": "self",
         "label": "Мой gh"
        },
        {
         "value": "bot",
         "label": "Бот — REVIEW_BOT_TOKEN"
        }
       ]
      }
     ]
    },
    {
     "label": "Раундов ревью",
     "hint": "Столько раундов ревью получает PR, потом он ждёт человека.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "max_rounds",
       "kind": "num",
       "min": 1,
       "unit": "раундов"
      }
     ]
    },
    {
     "label": "Раундов после «Повторить»",
     "hint": "Сколько раундов ревью даёт «Повторить», когда основные кончились.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "retry_rounds",
       "kind": "num",
       "min": 0,
       "unit": "раундов"
      }
     ]
    },
    {
     "label": "Раундов, где nit блокирует",
     "hint": "В первых раундах nit блокирует одобрение; дальше PR одобряется, если blocking нет.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "nit_rounds",
       "kind": "num",
       "min": 0,
       "unit": "раундов"
      }
     ]
    },
    {
     "label": "Сессия ревьюера в следующих раундах",
     "hint": "Продолжать: ревьюер уже прочитал план, дифф и код и смотрит только изменения — минуты вместо десяти. Новая: независимый взгляд, но раунд идёт как первый.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "reviewer_session",
       "kind": "seg",
       "choices": [
        {
         "value": "continue",
         "label": "Продолжать прошлую"
        },
        {
         "value": "fresh",
         "label": "Новая каждый раунд"
        }
       ]
      }
     ]
    },
    {
     "label": "Ревьюер молчит",
     "hint": "Ревьюер не присылает событий дольше этого — завис, его останавливают.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "reviewer_idle_minutes",
       "kind": "num",
       "min": 1,
       "unit": "мин"
      }
     ]
    },
    {
     "label": "Предел одного прогона ревьюера",
     "hint": "Большой PR читается долго.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "reviewer_timeout_minutes",
       "kind": "num",
       "min": 1,
       "unit": "мин"
      }
     ]
    },
    {
     "label": "Запускать ревью без исполнителя",
     "hint": "Ветка PR не отстаёт от базовой — aiflow запускает ревью сам и не будит сессию исполнителя: пробуждение модели стоит загрузки всего её контекста.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "auto_review",
       "kind": "bool"
      }
     ]
    },
    {
     "label": "Ревью во время CI",
     "hint": "Ревьюер читает PR, пока идёт CI: раунд короче на время сборки. Итог публикуется только при зелёном CI, при красном прогон выброшен и оплачен.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "review_during_ci",
       "kind": "bool"
      }
     ]
    },
    {
     "label": "PR на ревью сразу",
     "hint": "Сколько PR ревьюятся одновременно.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "review_concurrency",
       "kind": "num",
       "min": 1,
       "unit": "PR"
      }
     ]
    },
    {
     "label": "PR с общими файлами",
     "hint": "Одновременно: второй после мержа первого вливает базовую ветку, при том же диффе — без повторного ревью. По очереди: второй ждёт, пока первый смержится.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "review_shared_files",
       "kind": "seg",
       "choices": [
        {
         "value": "together",
         "label": "Одновременно"
        },
        {
         "value": "in_turn",
         "label": "По очереди"
        }
       ]
      }
     ]
    },
    {
     "label": "Предел диффа для ревьюера",
     "hint": "Самый большой дифф PR, который ревьюер получает целиком.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "max_diff_chars",
       "kind": "num",
       "min": 0,
       "unit": "символов"
      }
     ]
    }
   ]
  },
  {
   "id": "ci",
   "title": "CI и мерж",
   "intro": "Проверки на PR, мерж и что делать, если базовая ветка покраснела.",
   "fields": [
    {
     "label": "Проверки CI обязательны",
     "hint": "Если есть workflow — обязательны, когда в репозитории есть workflow GitHub Actions.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "require_ci",
       "kind": "seg",
       "choices": [
        {
         "value": "auto",
         "label": "Если есть workflow"
        },
        {
         "value": true,
         "label": "Всегда"
        },
        {
         "value": false,
         "label": "Нет"
        }
       ]
      }
     ]
    },
    {
     "label": "Ждать появления проверок",
     "hint": "GitHub создаёт запуск не сразу, под нагрузкой — через несколько минут после push.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "ci_appear_minutes",
       "kind": "num",
       "min": 0,
       "unit": "мин"
      }
     ]
    },
    {
     "label": "Ждать окончания CI",
     "hint": "Дольше — CI считается зависшим.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "ci_timeout_minutes",
       "kind": "num",
       "min": 1,
       "unit": "мин"
      }
     ]
    },
    {
     "label": "Попыток починить CI",
     "hint": "Сколько раз подряд ревью возвращает «CI упал», прежде чем звать человека.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "max_ci_fixes",
       "kind": "num",
       "min": 0,
       "unit": "раз"
      }
     ]
    },
    {
     "label": "Ждать мержа",
     "hint": "Одобренный PR не смержился за это время — к человеку, очередь ревью идёт дальше.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "merge_wait_minutes",
       "kind": "num",
       "min": 0,
       "unit": "мин"
      }
     ]
    },
    {
     "label": "Ждать workflow после мержа",
     "hint": "Задачи других проектов, поставленные «после» задачи этого, ждут и workflow на коммите мержа (публикацию пакета). Упали — задача уходит к человеку.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "wait_workflows",
       "kind": "bool"
      }
     ]
    },
    {
     "label": "Следить за базовой веткой",
     "hint": "Проверять CI базовой ветки после мержей; покраснела — очередь на паузе, дальше по настройке ниже.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "watch_integration",
       "kind": "bool"
      }
     ]
    },
    {
     "label": "Базовая ветка покраснела после мержа",
     "hint": "Чинить самому: aiflow перезапускает упавшие задания сборки, а если они падают снова, ставит задачу на починку — она идёт несмотря на паузу.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "base_fix",
       "kind": "seg",
       "choices": [
        {
         "value": "auto",
         "label": "Чинить самому"
        },
        {
         "value": "ask",
         "label": "Спросить меня"
        },
        {
         "value": "off",
         "label": "Только пауза"
        }
       ]
      }
     ]
    },
    {
     "label": "Перезапусков до задачи на починку",
     "hint": "0 — сразу задача.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "base_fix_reruns",
       "kind": "num",
       "min": 0,
       "unit": "раз"
      }
     ]
    },
    {
     "label": "Перезапуск при сбое раннера",
     "hint": "Сборка базовой ветки упала из-за раннера, а не кода — столько минут между перезапусками. Не меньше 5.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "base_infra_rerun_minutes",
       "kind": "num",
       "min": 5,
       "unit": "мин"
      }
     ]
    },
    {
     "label": "Команды после мержа",
     "hint": "Выполняются по очереди в папке проекта, в фоне, по одной задаче за раз. Например, выкатить смерженное на свою машину. В окружении — AIFLOW_TASK, AIFLOW_PR, AIFLOW_BASE.",
     "kind": "list",
     "project_only": false,
     "controls": [
      {
       "key": "after_merge",
       "kind": "list",
       "mono": true,
       "width": 640,
       "placeholder": "например: docker compose up -d --build",
       "max": 1000,
       "empty": "Команд нет."
      }
     ]
    },
    {
     "label": "Метки PR",
     "hint": "Метки GitHub, которыми aiflow отмечает состояние PR.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "labels.approved",
       "kind": "text",
       "mono": true,
       "width": 170,
       "placeholder": "",
       "max": 50,
       "cap": "план одобрен"
      },
      {
       "key": "labels.needs_human",
       "kind": "text",
       "mono": true,
       "width": 170,
       "placeholder": "",
       "max": 50,
       "cap": "нужен человек"
      },
      {
       "key": "labels.retry",
       "kind": "text",
       "mono": true,
       "width": 170,
       "placeholder": "",
       "max": 50,
       "cap": "повторить"
      }
     ]
    }
   ]
  },
  {
   "id": "sessions",
   "title": "Сессии задач",
   "intro": "Как сессии ищут по коду, запускают тесты и что делать с зависшими.",
   "fields": [
    {
     "label": "Поиск по коду",
     "hint": "Как принято в проекте — агенты из .claude/agents и CLAUDE.md; aiflow перестаёт подсказывать своего агента поиска.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "explorer",
       "kind": "seg",
       "choices": [
        {
         "value": "aiflow",
         "label": "Агент плагина — aiflow:explorer"
        },
        {
         "value": "project",
         "label": "Как принято в проекте"
        }
       ]
      }
     ]
    },
    {
     "label": "Поиск символа текстом",
     "hint": "Сессия ищет класс или метод через grep, rg или Grep по дереву кода. Напоминать — к выводу добавляется подсказка искать через LSP или сабагент; отклонять — команда не выполняется. Строки, логи и названные файлы не затронуты.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "search_guard",
       "kind": "seg",
       "choices": [
        {
         "value": "note",
         "label": "Напоминать"
        },
        {
         "value": "deny",
         "label": "Отклонять"
        },
        {
         "value": "off",
         "label": "Не следить"
        }
       ]
      }
     ]
    },
    {
     "label": "Команда тестов",
     "hint": "На место {args} сессия ставит то, что дала бы раннеру тестов. Когда команда задана, прямой dotnet test, pytest, npm test aiflow отклоняет. Пусто — тесты как обычно.",
     "kind": "controls",
     "project_only": true,
     "controls": [
      {
       "key": "test_command",
       "kind": "text",
       "mono": true,
       "width": 760,
       "placeholder": "например: docker run --rm -v …:/src:ro project-tests {args}",
       "max": 1000
      }
     ]
    },
    {
     "label": "Команда dev-сервера",
     "hint": "Для aiflow serve без команды; {port} заменяется свободным портом. Пусто — команду называет сессия.",
     "kind": "controls",
     "project_only": true,
     "controls": [
      {
       "key": "dev_server",
       "kind": "text",
       "mono": true,
       "width": 520,
       "placeholder": "npm run dev -- --port {port} --strictPort",
       "max": 1000
      }
     ]
    },
    {
     "label": "Предпросмотр интерфейса",
     "hint": "Команда, которая показывает компоненты в браузере, например Storybook; {port} заменяется свободным портом. С ней доступен этап «дизайн интерфейса» перед планировщиком. Пусто — этапа нет.",
     "kind": "controls",
     "project_only": true,
     "controls": [
      {
       "key": "ui_preview.command",
       "kind": "text",
       "mono": true,
       "width": 520,
       "placeholder": "npm run storybook -- --port {port} --exact-port",
       "max": 1000
      }
     ]
    },
    {
     "label": "Папка предпросмотра",
     "hint": "Где запускать команду предпросмотра: путь от корня репозитория. Пусто — корень.",
     "kind": "controls",
     "project_only": true,
     "controls": [
      {
       "key": "ui_preview.dir",
       "kind": "text",
       "mono": true,
       "width": 320,
       "placeholder": "например: web",
       "max": 1000
      }
     ]
    },
    {
     "label": "Указания дизайнеру",
     "hint": "Одна строка в задание дизайнеру: где лежат компоненты и их истории, чем пользоваться.",
     "kind": "controls",
     "project_only": true,
     "controls": [
      {
       "key": "ui_preview.notes",
       "kind": "text",
       "mono": false,
       "width": 640,
       "placeholder": "например: компоненты в web/src/ui, истории рядом с ними",
       "max": 1000
      }
     ]
    },
    {
     "label": "Подготовка рабочей копии",
     "hint": "Выполняются по очереди в новой копии задачи, в фоне, сразу после старта первой сессии. Без них LSP в копии отвечает неполно, а первая сборка начинается с восстановления.",
     "kind": "list",
     "project_only": false,
     "controls": [
      {
       "key": "worktree_setup",
       "kind": "list",
       "mono": true,
       "width": 640,
       "placeholder": "например: dotnet restore",
       "max": 1000,
       "empty": "Команд нет — свежая копия без пакетов."
      }
     ]
    },
    {
     "label": "Фоновая команда зависла",
     "hint": "Сессия ждёт фоновую команду, а та столько минут молчит — сессию останавливают и продолжают с объяснением. 0 — не следить.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "background_idle_minutes",
       "kind": "num",
       "min": 0,
       "unit": "мин"
      }
     ]
    },
    {
     "label": "Возобновлять сессию сам",
     "hint": "Сколько раз подряд монитор сам возобновляет остановленную или пропавшую сессию. 0 — никогда.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "auto_resume",
       "kind": "num",
       "min": 0,
       "unit": "раз подряд"
      }
     ]
    },
    {
     "label": "Пауза при исчерпанном лимите",
     "hint": "Когда время сброса лимита не прочитать, очередь стоит столько.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "rate_limit_pause_minutes",
       "kind": "num",
       "min": 1,
       "unit": "мин"
      }
     ]
    },
    {
     "label": "Закрывать отвеченный вопрос",
     "hint": "Вопрос с ответом без продолжения закрывается сам через столько часов.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "answered_ttl_hours",
       "kind": "num",
       "min": 0,
       "unit": "ч"
      }
     ]
    }
   ]
  },
  {
   "id": "paths",
   "title": "Защищённые пути",
   "intro": "Шаблоны glob от корня репозитория.",
   "fields": [
    {
     "label": "Только человек, и в режиме цели",
     "hint": "Задаче цели aiflow сам разрешает защищённый путь, который ей нужен: ночью спросить некого. Эти пути он не разрешает никогда. «**» — не разрешать ничего.",
     "kind": "list",
     "project_only": false,
     "controls": [
      {
       "key": "goal_keep_paths",
       "kind": "list",
       "mono": true,
       "width": 640,
       "placeholder": "например: src/Server/Auth/**",
       "max": 1000,
       "empty": "Задаче цели aiflow разрешит любой путь."
      }
     ]
    },
    {
     "label": "Защищённые пути",
     "hint": "PR, который меняет эти пути, aiflow не мержит сам — он ждёт человека. «**/auth/**» здесь нет намеренно: он задевает и экран входа во фронтенде; серверную аутентификацию защищайте путём проекта.",
     "kind": "list",
     "project_only": false,
     "controls": [
      {
       "key": "protected_paths",
       "kind": "list",
       "mono": true,
       "width": 640,
       "placeholder": "например: src/Server/Auth/**",
       "max": 1000,
       "empty": "Защищённых путей нет."
      }
     ]
    }
   ]
  },
  {
   "id": "notify",
   "title": "Уведомления",
   "intro": "Кого и о чём будит очередь.",
   "fields": [
    {
     "label": "Что монитор пишет оркестратору",
     "hint": "Каждая строка будит модель оркестратора. Только ответы — ответы на ваши вопросы о коде.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "notify",
       "kind": "seg",
       "choices": [
        {
         "value": "answers",
         "label": "Только ответы"
        },
        {
         "value": "important",
         "label": "Всё, что ждёт вас"
        },
        {
         "value": "all",
         "label": "Все события"
        },
        {
         "value": "none",
         "label": "Ничего"
        }
       ]
      }
     ]
    },
    {
     "label": "Системные уведомления",
     "hint": "О том, что ждёт вас: план готов, нужен ответ, смержено. Со звуком — только когда ждут вашего решения. От настройки выше не зависят.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "desktop_notify",
       "kind": "bool"
      }
     ]
    }
   ]
  },
  {
   "id": "keep",
   "title": "Хранение",
   "intro": "Когда удалять то, что осталось от законченных задач.",
   "fields": [
    {
     "label": "Рабочая копия законченной задачи",
     "hint": "Сборка и пакеты занимают гигабайты. Ветка ai/<id> остаётся, незакоммиченное уходит в git stash. -1 — не удалять.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "worktree_keep_hours",
       "kind": "num",
       "min": -1,
       "unit": "ч"
      }
     ]
    },
    {
     "label": "Сессии законченной задачи",
     "hint": "Столько дней их можно читать и продолжать. 0 — не удалять.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "session_keep_days",
       "kind": "num",
       "min": 0,
       "unit": "дн."
      }
     ]
    },
    {
     "label": "Приложенные файлы",
     "hint": "Файлы из «Добавить файлы» и aiflow attach. 0 — не удалять.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "files_keep_days",
       "kind": "num",
       "min": 0,
       "unit": "дн."
      }
     ]
    }
   ]
  }
 ],
 "claude_models": [
  [
   "opus",
   "Opus"
  ],
  [
   "sonnet",
   "Sonnet"
  ],
  [
   "haiku",
   "Haiku"
  ],
  [
   "fable",
   "Fable"
  ]
 ],
 "efforts": [
  "low",
  "medium",
  "high",
  "xhigh",
  "max"
 ],
 "options": [
  {
   "key": "description",
   "value": "Интернет-магазин — каталог, корзина, оплата",
   "default": "",
   "is_set": true
  },
  {
   "key": "base_branch",
   "value": "master",
   "default": "master",
   "is_set": false
  },
  {
   "key": "gh_account",
   "value": "",
   "default": "",
   "is_set": false
  },
  {
   "key": "permission_mode",
   "value": "auto",
   "default": "auto",
   "is_set": false
  },
  {
   "key": "concurrency",
   "value": 2,
   "default": 2,
   "is_set": false
  },
  {
   "key": "session_idle_minutes",
   "value": 30,
   "default": 30,
   "is_set": false
  },
  {
   "key": "remote",
   "value": true,
   "default": true,
   "is_set": false
  },
  {
   "key": "folders",
   "value": [
    {
     "path": "C:\\Users\\me\\.aiflow\\design\\shop-panel",
     "label": "UI",
     "description": "Макет панели: сверяться при задачах по интерфейсу. Что менять — в HANDOFF.md",
     "access": "read",
     "roles": [
      "planner",
      "worker",
      "reviewer"
     ]
    },
    {
     "path": "D:\\datasets\\order-samples",
     "label": "Примеры заказов",
     "description": "Обезличенные заказы по типам (оплачен, возврат, отмена) — для тестов выгрузки и отчётов. Большие файлы, не копировать в репозиторий.",
     "access": "read",
     "roles": [
      "worker"
     ]
    },
    {
     "path": "D:\\specs\\shop-api",
     "label": "Спека API",
     "description": "OpenAPI и договорённости с клиентами по формату ответов.",
     "access": "read",
     "roles": [
      "planner",
      "reviewer"
     ]
    }
   ],
   "default": null,
   "is_set": true
  },
  {
   "key": "planner_tool.complex",
   "value": "claude",
   "default": "claude",
   "is_set": false
  },
  {
   "key": "planner_model.complex",
   "value": "sonnet",
   "default": "opus",
   "is_set": true
  },
  {
   "key": "planner_effort.complex",
   "value": "medium",
   "default": "medium",
   "is_set": false
  },
  {
   "key": "planner_tool.simple",
   "value": "claude",
   "default": "claude",
   "is_set": false
  },
  {
   "key": "planner_model.simple",
   "value": "sonnet",
   "default": "opus",
   "is_set": true
  },
  {
   "key": "planner_effort.simple",
   "value": "medium",
   "default": "medium",
   "is_set": false
  },
  {
   "key": "planner_context",
   "value": 400000,
   "default": 400000,
   "is_set": false
  },
  {
   "key": "planner_cache_ttl",
   "value": "",
   "default": "",
   "is_set": false
  },
  {
   "key": "designer_tool",
   "value": "claude",
   "default": "claude",
   "is_set": false
  },
  {
   "key": "designer_model",
   "value": "opus",
   "default": "opus",
   "is_set": false
  },
  {
   "key": "designer_effort",
   "value": "medium",
   "default": "medium",
   "is_set": false
  },
  {
   "key": "designer_context",
   "value": 220000,
   "default": 220000,
   "is_set": false
  },
  {
   "key": "worker_tool.trivial",
   "value": "claude",
   "default": "claude",
   "is_set": false
  },
  {
   "key": "worker_model.trivial",
   "value": "haiku",
   "default": "haiku",
   "is_set": false
  },
  {
   "key": "worker_effort.trivial",
   "value": "high",
   "default": "high",
   "is_set": false
  },
  {
   "key": "worker_tool.simple",
   "value": "claude",
   "default": "claude",
   "is_set": false
  },
  {
   "key": "worker_model.simple",
   "value": "sonnet",
   "default": "sonnet",
   "is_set": false
  },
  {
   "key": "worker_effort.simple",
   "value": "medium",
   "default": "medium",
   "is_set": false
  },
  {
   "key": "worker_tool.complex",
   "value": "claude",
   "default": "claude",
   "is_set": false
  },
  {
   "key": "worker_model.complex",
   "value": "opus",
   "default": "opus",
   "is_set": false
  },
  {
   "key": "worker_effort.complex",
   "value": "high",
   "default": "high",
   "is_set": false
  },
  {
   "key": "worker_opus_effort",
   "value": "medium",
   "default": "medium",
   "is_set": false
  },
  {
   "key": "worker_context",
   "value": 220000,
   "default": 220000,
   "is_set": false
  },
  {
   "key": "worker_cache_ttl",
   "value": "",
   "default": "",
   "is_set": false
  },
  {
   "key": "reviewer_tool",
   "value": "custom-aider",
   "default": "opencode",
   "is_set": true
  },
  {
   "key": "reviewer_model",
   "value": "",
   "default": "opencode-go/deepseek-v4.1-flash",
   "is_set": true
  },
  {
   "key": "reviewer_effort",
   "value": "",
   "default": "",
   "is_set": false
  },
  {
   "key": "reviewer_cache_ttl",
   "value": "",
   "default": "",
   "is_set": false
  },
  {
   "key": "discuss_tool",
   "value": "claude",
   "default": "claude",
   "is_set": false
  },
  {
   "key": "discuss_model",
   "value": "opus",
   "default": "opus",
   "is_set": false
  },
  {
   "key": "discuss_effort",
   "value": "high",
   "default": "high",
   "is_set": false
  },
  {
   "key": "ask_tool",
   "value": "claude",
   "default": "claude",
   "is_set": false
  },
  {
   "key": "ask_model",
   "value": "sonnet",
   "default": "sonnet",
   "is_set": false
  },
  {
   "key": "ask_effort",
   "value": "medium",
   "default": "medium",
   "is_set": false
  },
  {
   "key": "coordinator_tool",
   "value": "claude",
   "default": "claude",
   "is_set": false
  },
  {
   "key": "coordinator_model",
   "value": "sonnet",
   "default": "sonnet",
   "is_set": false
  },
  {
   "key": "coordinator_effort",
   "value": "",
   "default": "",
   "is_set": false
  },
  {
   "key": "goal_tool",
   "value": "claude",
   "default": "claude",
   "is_set": false
  },
  {
   "key": "goal_model",
   "value": "opus",
   "default": "opus",
   "is_set": false
  },
  {
   "key": "goal_effort",
   "value": "high",
   "default": "high",
   "is_set": false
  },
  {
   "key": "goal_max_rounds",
   "value": 10,
   "default": 10,
   "is_set": false
  },
  {
   "key": "goal_auto_approve",
   "value": true,
   "default": true,
   "is_set": false
  },
  {
   "key": "plan_check",
   "value": "advisory",
   "default": "advisory",
   "is_set": false
  },
  {
   "key": "plan_check_rounds",
   "value": 1,
   "default": 1,
   "is_set": false
  },
  {
   "key": "plan_check_wait_minutes",
   "value": 20,
   "default": 20,
   "is_set": false
  },
  {
   "key": "review_identity",
   "value": "self",
   "default": "self",
   "is_set": false
  },
  {
   "key": "max_rounds",
   "value": 5,
   "default": 5,
   "is_set": false
  },
  {
   "key": "retry_rounds",
   "value": 2,
   "default": 2,
   "is_set": false
  },
  {
   "key": "nit_rounds",
   "value": 1,
   "default": 1,
   "is_set": false
  },
  {
   "key": "reviewer_session",
   "value": "continue",
   "default": "continue",
   "is_set": false
  },
  {
   "key": "reviewer_idle_minutes",
   "value": 5,
   "default": 5,
   "is_set": false
  },
  {
   "key": "reviewer_timeout_minutes",
   "value": 45,
   "default": 45,
   "is_set": false
  },
  {
   "key": "auto_review",
   "value": true,
   "default": true,
   "is_set": false
  },
  {
   "key": "review_during_ci",
   "value": true,
   "default": true,
   "is_set": false
  },
  {
   "key": "review_concurrency",
   "value": 2,
   "default": 2,
   "is_set": false
  },
  {
   "key": "review_shared_files",
   "value": "together",
   "default": "together",
   "is_set": false
  },
  {
   "key": "max_diff_chars",
   "value": 150000,
   "default": 150000,
   "is_set": false
  },
  {
   "key": "require_ci",
   "value": "auto",
   "default": "auto",
   "is_set": false
  },
  {
   "key": "ci_appear_minutes",
   "value": 10,
   "default": 10,
   "is_set": false
  },
  {
   "key": "ci_timeout_minutes",
   "value": 45,
   "default": 45,
   "is_set": false
  },
  {
   "key": "max_ci_fixes",
   "value": 5,
   "default": 5,
   "is_set": false
  },
  {
   "key": "merge_wait_minutes",
   "value": 60,
   "default": 60,
   "is_set": false
  },
  {
   "key": "wait_workflows",
   "value": true,
   "default": true,
   "is_set": false
  },
  {
   "key": "watch_integration",
   "value": true,
   "default": true,
   "is_set": false
  },
  {
   "key": "base_fix",
   "value": "ask",
   "default": "ask",
   "is_set": false
  },
  {
   "key": "base_fix_reruns",
   "value": 1,
   "default": 1,
   "is_set": false
  },
  {
   "key": "base_infra_rerun_minutes",
   "value": 30,
   "default": 30,
   "is_set": false
  },
  {
   "key": "after_merge",
   "value": [],
   "default": [],
   "is_set": false
  },
  {
   "key": "labels.approved",
   "value": "plan-approved",
   "default": "plan-approved",
   "is_set": false
  },
  {
   "key": "labels.needs_human",
   "value": "needs-human",
   "default": "needs-human",
   "is_set": false
  },
  {
   "key": "labels.retry",
   "value": "retry",
   "default": "retry",
   "is_set": false
  },
  {
   "key": "explorer",
   "value": "aiflow",
   "default": "aiflow",
   "is_set": false
  },
  {
   "key": "search_guard",
   "value": "deny",
   "default": "deny",
   "is_set": false
  },
  {
   "key": "test_command",
   "value": "docker run --rm -v \"$(pwd)\":/src:ro webshop-tests {args}",
   "default": "",
   "is_set": true
  },
  {
   "key": "dev_server",
   "value": "",
   "default": "",
   "is_set": false
  },
  {
   "key": "ui_preview.command",
   "value": "",
   "default": "",
   "is_set": false
  },
  {
   "key": "ui_preview.dir",
   "value": "",
   "default": "",
   "is_set": false
  },
  {
   "key": "ui_preview.notes",
   "value": "",
   "default": "",
   "is_set": false
  },
  {
   "key": "worktree_setup",
   "value": [],
   "default": [],
   "is_set": false
  },
  {
   "key": "background_idle_minutes",
   "value": 30,
   "default": 30,
   "is_set": false
  },
  {
   "key": "auto_resume",
   "value": 1,
   "default": 1,
   "is_set": false
  },
  {
   "key": "rate_limit_pause_minutes",
   "value": 30,
   "default": 30,
   "is_set": false
  },
  {
   "key": "answered_ttl_hours",
   "value": 24,
   "default": 24,
   "is_set": false
  },
  {
   "key": "goal_keep_paths",
   "value": [
    ".aiflow/**",
    ".claude/**",
    ".opencode/**",
    "**/*.env*",
    "**/payments/**",
    "infra/**"
   ],
   "default": [
    ".aiflow/**",
    ".claude/**",
    ".opencode/**",
    "**/*.env*",
    "**/payments/**",
    "infra/**"
   ],
   "is_set": false
  },
  {
   "key": "protected_paths",
   "value": [
    ".github/**",
    ".claude/**",
    ".opencode/**",
    ".aiflow/**",
    "design/**",
    "components/ui/**",
    "**/migrations/**",
    "package-lock.json",
    "pnpm-lock.yaml",
    "yarn.lock",
    "poetry.lock",
    "pyproject.toml",
    "package.json",
    "tsconfig*.json",
    ".eslintrc*",
    "eslint.config.*",
    "jest.config*",
    "vitest.config*",
    "pytest.ini",
    "setup.cfg",
    "**/payments/**",
    "infra/**",
    "**/*.env*"
   ],
   "default": [
    ".github/**",
    ".claude/**",
    ".opencode/**",
    ".aiflow/**",
    "design/**",
    "components/ui/**",
    "**/migrations/**",
    "package-lock.json",
    "pnpm-lock.yaml",
    "yarn.lock",
    "poetry.lock",
    "pyproject.toml",
    "package.json",
    "tsconfig*.json",
    ".eslintrc*",
    "eslint.config.*",
    "jest.config*",
    "vitest.config*",
    "pytest.ini",
    "setup.cfg",
    "**/payments/**",
    "infra/**",
    "**/*.env*"
   ],
   "is_set": false
  },
  {
   "key": "notify",
   "value": "answers",
   "default": "answers",
   "is_set": false
  },
  {
   "key": "desktop_notify",
   "value": true,
   "default": true,
   "is_set": false
  },
  {
   "key": "worktree_keep_hours",
   "value": 1,
   "default": 1,
   "is_set": false
  },
  {
   "key": "session_keep_days",
   "value": 14,
   "default": 14,
   "is_set": false
  },
  {
   "key": "files_keep_days",
   "value": 30,
   "default": 30,
   "is_set": false
  }
 ],
 "models": {
  "opencode": [
   "deepseek/deepseek-chat",
   "opencode-go/deepseek-v4.1-flash",
   "opencode-go/glm-5",
   "opencode-go/kimi-k2.5",
   "openrouter/deepseek-v4.1",
   "openrouter/qwen3-coder"
  ],
  "opencode_error": "",
  "tools": [
   {
    "id": "claude",
    "name": "Claude Code",
    "state": "ok",
    "why": "",
    "models": [
     "opus",
     "sonnet",
     "haiku",
     "fable"
    ],
    "models_at": null,
    "models_error": null,
    "efforts": [
     "low",
     "medium",
     "high",
     "xhigh",
     "max"
    ],
    "session": true
   },
   {
    "id": "opencode",
    "name": "opencode",
    "state": "ok",
    "why": "",
    "models": [
     "opencode-go/deepseek-v4.1-flash",
     "opencode-go/kimi-k2.5",
     "opencode-go/glm-5",
     "openrouter/qwen3-coder"
    ],
    "models_at": "2026-12-20T09:40:00+00:00",
    "models_error": null,
    "efforts": [
     "low",
     "medium",
     "high"
    ],
    "session": true
   },
   {
    "id": "codex",
    "name": "Codex",
    "state": "off",
    "why": "отключён",
    "models": [
     "gpt-5.2-codex",
     "gpt-5.2",
     "gpt-5.2-mini"
    ],
    "models_at": "2026-12-20T09:40:00+00:00",
    "models_error": null,
    "efforts": [
     "minimal",
     "low",
     "medium",
     "high",
     "xhigh"
    ],
    "session": true
   },
   {
    "id": "qwen",
    "name": "Qwen Code",
    "state": "missing",
    "why": "не установлен",
    "models": [],
    "models_at": null,
    "models_error": null,
    "efforts": null,
    "session": true
   },
   {
    "id": "antigravity",
    "name": "Antigravity CLI",
    "state": "login",
    "why": "нужен вход",
    "models": [
     "gemini-3-pro",
     "gemini-3-flash"
    ],
    "models_at": "2026-12-20T09:40:00+00:00",
    "models_error": null,
    "efforts": [
     "low",
     "medium",
     "high",
     "xhigh",
     "max"
    ],
    "session": true
   },
   {
    "id": "cursor",
    "name": "Cursor CLI",
    "state": "error",
    "why": "ошибка запуска",
    "models": [],
    "models_at": null,
    "models_error": null,
    "efforts": null,
    "session": true
   },
   {
    "id": "custom-aider",
    "name": "Aider",
    "state": "ok",
    "why": "",
    "models": [],
    "models_at": null,
    "models_error": null,
    "efforts": null,
    "session": false
   }
  ]
 }
} satisfies ConfigAnswer as ConfigAnswer;

export const defaultConfig = {
 "file": "~/.aiflow/config.json",
 "mode": "defaults",
 "sections": [
  {
   "id": "gen",
   "title": "Общее",
   "intro": "Как проект представлен службе и GitHub и сколько задач идёт сразу.",
   "fields": [
    {
     "label": "Разрешения сессий",
     "hint": "auto — безопасные действия одобряет классификатор Claude Code, без вопросов вам; запреты из .claude/settings.json действуют и в нём. acceptEdits — спрашивать о каждой команде вне allow.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "permission_mode",
       "kind": "seg",
       "choices": [
        {
         "value": "auto",
         "label": "auto — решает классификатор"
        },
        {
         "value": "acceptEdits",
         "label": "acceptEdits — спрашивать"
        }
       ]
      }
     ]
    },
    {
     "label": "Задач одновременно",
     "hint": "Столько сессий задач работают сразу. Интерактивная задача и обсуждение, которые ждут вас, слот не занимают.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "concurrency",
       "kind": "num",
       "min": 1,
       "unit": "задачи"
      }
     ]
    },
    {
     "label": "Закрывать простаивающую сессию",
     "hint": "Сессия opencode держит свой сервер, пока ждёт следующего сообщения. Через столько минут без хода он закрывается; следующее сообщение открывает сессию снова, с той же беседой.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "session_idle_minutes",
       "kind": "num",
       "min": 1,
       "unit": "минут"
      }
     ]
    },
    {
     "label": "Показывать проект серверу aiflow",
     "hint": "Нода, вошедшая в сервер aiflow, показывает ему этот проект и берёт его команды.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "remote",
       "kind": "bool"
      }
     ]
    }
   ]
  },
  {
   "id": "models",
   "title": "Модели",
   "intro": "Для каждой роли: инструмент, затем модель из доступных в нём, затем effort. Действует на сессии, запущенные после изменения.",
   "fields": [
    {
     "label": "Планировщик — сложные задачи",
     "hint": "Каждую задачу сначала получает планировщик: пишет план, поручает исполнителю или делает сам.",
     "kind": "role",
     "project_only": false,
     "controls": [
      {
       "key": "planner_tool.complex",
       "kind": "tool",
       "session": true
      },
      {
       "key": "planner_model.complex",
       "kind": "model",
       "tool_key": "planner_tool.complex",
       "required": true
      },
      {
       "key": "planner_effort.complex",
       "kind": "effort",
       "tool_key": "planner_tool.complex"
      }
     ],
     "group": "planner"
    },
    {
     "label": "Планировщик — простые задачи",
     "hint": "Задачи, которые планировщик оценил как простые.",
     "kind": "role",
     "project_only": false,
     "controls": [
      {
       "key": "planner_tool.simple",
       "kind": "tool",
       "session": true
      },
      {
       "key": "planner_model.simple",
       "kind": "model",
       "tool_key": "planner_tool.simple",
       "required": true
      },
      {
       "key": "planner_effort.simple",
       "kind": "effort",
       "tool_key": "planner_tool.simple"
      }
     ],
     "group": "planner"
    },
    {
     "label": "Окно контекста планировщика",
     "hint": "Для любого инструмента планировщика. Дойдя до него, сессия сжимает контекст. 0 — как решит сам инструмент (у Claude Code с Sonnet и Opus это ~1 млн). Это только потолок: ход оплачивается по фактическому контексту.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "planner_context",
       "kind": "num",
       "min": 0,
       "unit": "токенов"
      }
     ],
     "group": "planner"
    },
    {
     "label": "Срок кэша планировщика",
     "hint": "Только для Claude Code: сколько живёт кэш промпта. Запись на 5 минут дешевле, но после паузы дольше весь контекст пишется заново.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "planner_cache_ttl",
       "kind": "seg",
       "choices": [
        {
         "value": "",
         "label": "Как решит Claude Code"
        },
        {
         "value": "5m",
         "label": "5 минут"
        },
        {
         "value": "1h",
         "label": "1 час"
        }
       ]
      }
     ],
     "group": "planner"
    },
    {
     "label": "Дизайнер интерфейса",
     "hint": "Этап «дизайн интерфейса» перед планировщиком: только когда вы его попросили и у проекта задан предпросмотр интерфейса.",
     "kind": "role",
     "project_only": false,
     "controls": [
      {
       "key": "designer_tool",
       "kind": "tool",
       "session": true
      },
      {
       "key": "designer_model",
       "kind": "model",
       "tool_key": "designer_tool",
       "required": true
      },
      {
       "key": "designer_effort",
       "kind": "effort",
       "tool_key": "designer_tool"
      }
     ],
     "group": "designer"
    },
    {
     "label": "Окно контекста дизайнера",
     "hint": "Для любого инструмента дизайнера. Дойдя до него, сессия сжимает контекст; 0 — как решит сам инструмент.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "designer_context",
       "kind": "num",
       "min": 0,
       "unit": "токенов"
      }
     ],
     "group": "designer"
    },
    {
     "label": "Исполнитель — лёгкие задачи",
     "hint": "trivial: механическая правка по точным указаниям, без плана.",
     "kind": "role",
     "project_only": false,
     "controls": [
      {
       "key": "worker_tool.trivial",
       "kind": "tool",
       "session": true
      },
      {
       "key": "worker_model.trivial",
       "kind": "model",
       "tool_key": "worker_tool.trivial",
       "required": true
      },
      {
       "key": "worker_effort.trivial",
       "kind": "effort",
       "tool_key": "worker_tool.trivial"
      }
     ],
     "group": "worker"
    },
    {
     "label": "Исполнитель — обычные задачи",
     "hint": "simple: обычная задача.",
     "kind": "role",
     "project_only": false,
     "controls": [
      {
       "key": "worker_tool.simple",
       "kind": "tool",
       "session": true
      },
      {
       "key": "worker_model.simple",
       "kind": "model",
       "tool_key": "worker_tool.simple",
       "required": true
      },
      {
       "key": "worker_effort.simple",
       "kind": "effort",
       "tool_key": "worker_tool.simple"
      }
     ],
     "group": "worker"
    },
    {
     "label": "Исполнитель — сложные задачи",
     "hint": "complex: сложная реализация по плану.",
     "kind": "role",
     "project_only": false,
     "controls": [
      {
       "key": "worker_tool.complex",
       "kind": "tool",
       "session": true
      },
      {
       "key": "worker_model.complex",
       "kind": "model",
       "tool_key": "worker_tool.complex",
       "required": true
      },
      {
       "key": "worker_effort.complex",
       "kind": "effort",
       "tool_key": "worker_tool.complex"
      }
     ],
     "group": "worker"
    },
    {
     "label": "Effort исполнителя на Opus",
     "hint": "Когда исполнитель — Claude Code с Opus, этот effort перекрывает effort по сложности.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "worker_opus_effort",
       "kind": "seg",
       "choices": [
        {
         "value": "",
         "label": "по умолчанию"
        },
        {
         "value": "low",
         "label": "low"
        },
        {
         "value": "medium",
         "label": "medium"
        },
        {
         "value": "high",
         "label": "high"
        },
        {
         "value": "xhigh",
         "label": "xhigh"
        },
        {
         "value": "max",
         "label": "max"
        }
       ]
      }
     ],
     "group": "worker"
    },
    {
     "label": "Окно контекста исполнителя",
     "hint": "Для любого инструмента исполнителя. Дойдя до него, сессия сжимает контекст; 0 — как решит сам инструмент. 220 000: сжатий вдвое меньше, чем при 180 000, а цена почти та же. Выше 260 000 заметно дороже.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "worker_context",
       "kind": "num",
       "min": 0,
       "unit": "токенов"
      }
     ],
     "group": "worker"
    },
    {
     "label": "Срок кэша исполнителя",
     "hint": "Только для Claude Code: сколько живёт кэш промпта. Запись на 5 минут дешевле, но после паузы дольше весь контекст пишется заново.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "worker_cache_ttl",
       "kind": "seg",
       "choices": [
        {
         "value": "",
         "label": "Как решит Claude Code"
        },
        {
         "value": "5m",
         "label": "5 минут"
        },
        {
         "value": "1h",
         "label": "1 час"
        }
       ]
      }
     ],
     "group": "worker"
    },
    {
     "label": "Ревьюер",
     "hint": "Ревьюит PR и, если включена проверка плана, план до вас. Лучше брать модель другого семейства, чем у исполнителя. Применяется со следующего раунда ревью.",
     "kind": "role",
     "project_only": false,
     "controls": [
      {
       "key": "reviewer_tool",
       "kind": "tool",
       "session": false
      },
      {
       "key": "reviewer_model",
       "kind": "model",
       "tool_key": "reviewer_tool",
       "required": false
      },
      {
       "key": "reviewer_effort",
       "kind": "effort",
       "tool_key": "reviewer_tool"
      }
     ],
     "group": "reviewer"
    },
    {
     "label": "Срок кэша ревьюера",
     "hint": "Только для Claude Code: сколько живёт кэш промпта. Запись на 5 минут дешевле, но после паузы дольше весь контекст пишется заново.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "reviewer_cache_ttl",
       "kind": "seg",
       "choices": [
        {
         "value": "",
         "label": "Как решит Claude Code"
        },
        {
         "value": "5m",
         "label": "5 минут"
        },
        {
         "value": "1h",
         "label": "1 час"
        }
       ]
      }
     ],
     "group": "reviewer"
    },
    {
     "label": "Обсуждение идеи",
     "hint": "Сессия задачи «Обсудить».",
     "kind": "role",
     "project_only": false,
     "controls": [
      {
       "key": "discuss_tool",
       "kind": "tool",
       "session": true
      },
      {
       "key": "discuss_model",
       "kind": "model",
       "tool_key": "discuss_tool",
       "required": true
      },
      {
       "key": "discuss_effort",
       "kind": "effort",
       "tool_key": "discuss_tool"
      }
     ],
     "group": "talk"
    },
    {
     "label": "Вопрос о коде",
     "hint": "Сессия задачи «Спросить».",
     "kind": "role",
     "project_only": false,
     "controls": [
      {
       "key": "ask_tool",
       "kind": "tool",
       "session": true
      },
      {
       "key": "ask_model",
       "kind": "model",
       "tool_key": "ask_tool",
       "required": true
      },
      {
       "key": "ask_effort",
       "kind": "effort",
       "tool_key": "ask_tool"
      }
     ],
     "group": "talk"
    },
    {
     "label": "Координатор — чат «Дать задачу»",
     "hint": "Сменили — следующее нажатие «Дать задачу» запустит чат заново.",
     "kind": "role",
     "project_only": false,
     "controls": [
      {
       "key": "coordinator_tool",
       "kind": "tool",
       "session": true
      },
      {
       "key": "coordinator_model",
       "kind": "model",
       "tool_key": "coordinator_tool",
       "required": true
      },
      {
       "key": "coordinator_effort",
       "kind": "effort",
       "tool_key": "coordinator_tool"
      }
     ],
     "group": "coordinator"
    },
    {
     "label": "Цель",
     "hint": "Сессия цели: кругами ставит задачи и решает, что делать дальше.",
     "kind": "role",
     "project_only": false,
     "controls": [
      {
       "key": "goal_tool",
       "kind": "tool",
       "session": true
      },
      {
       "key": "goal_model",
       "kind": "model",
       "tool_key": "goal_tool",
       "required": true
      },
      {
       "key": "goal_effort",
       "kind": "effort",
       "tool_key": "goal_tool"
      }
     ],
     "group": "goal"
    }
   ],
   "groups": [
    {
     "id": "planner",
     "title": "Планировщик"
    },
    {
     "id": "designer",
     "title": "Дизайнер"
    },
    {
     "id": "worker",
     "title": "Исполнитель"
    },
    {
     "id": "reviewer",
     "title": "Ревьюер"
    },
    {
     "id": "talk",
     "title": "Обсуждение и вопросы"
    },
    {
     "id": "coordinator",
     "title": "Координатор"
    },
    {
     "id": "goal",
     "title": "Цель"
    }
   ]
  },
  {
   "id": "goals",
   "title": "Цели",
   "intro": "Задачи, которые ведёт их сессия: ставит задачи кругами.",
   "fields": [
    {
     "label": "Кругов у цели",
     "hint": "Пройдя столько кругов, цель ждёт человека. «Повторить» даёт ещё столько же.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "goal_max_rounds",
       "kind": "num",
       "min": 1,
       "unit": "кругов"
      }
     ]
    },
    {
     "label": "Планы задач цели одобряет очередь",
     "hint": "Выключено — планы задач цели приходят на одобрение вам, как обычные.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "goal_auto_approve",
       "kind": "bool"
      }
     ]
    }
   ]
  },
  {
   "id": "review",
   "title": "План и ревью",
   "intro": "Проверка плана до вас и ревью PR. Модель ревьюера — в разделе «Модели».",
   "fields": [
    {
     "label": "Проверка плана другой моделью",
     "hint": "Замечания ревьюера: ревьюер пишет замечания, планировщик один раз отвечает на них, и план идёт к вам в любом случае.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "plan_check",
       "kind": "seg",
       "choices": [
        {
         "value": "advisory",
         "label": "Замечания ревьюера"
        },
        {
         "value": "off",
         "label": "Выключена"
        }
       ]
      }
     ]
    },
    {
     "label": "Сколько раз ревьюер смотрит план",
     "hint": "На одну задачу.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "plan_check_rounds",
       "kind": "num",
       "min": 1,
       "unit": "раз"
      }
     ]
    },
    {
     "label": "Ждать ответа планировщика",
     "hint": "Столько ждать ответа на замечания, прежде чем показать план вам.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "plan_check_wait_minutes",
       "kind": "num",
       "min": 0,
       "unit": "мин"
      }
     ]
    },
    {
     "label": "От чьего имени ревью и мерж",
     "hint": "Бот — ревью и мерж от бота с токеном REVIEW_BOT_TOKEN.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "review_identity",
       "kind": "seg",
       "choices": [
        {
         "value": "self",
         "label": "Мой gh"
        },
        {
         "value": "bot",
         "label": "Бот — REVIEW_BOT_TOKEN"
        }
       ]
      }
     ]
    },
    {
     "label": "Раундов ревью",
     "hint": "Столько раундов ревью получает PR, потом он ждёт человека.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "max_rounds",
       "kind": "num",
       "min": 1,
       "unit": "раундов"
      }
     ]
    },
    {
     "label": "Раундов после «Повторить»",
     "hint": "Сколько раундов ревью даёт «Повторить», когда основные кончились.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "retry_rounds",
       "kind": "num",
       "min": 0,
       "unit": "раундов"
      }
     ]
    },
    {
     "label": "Раундов, где nit блокирует",
     "hint": "В первых раундах nit блокирует одобрение; дальше PR одобряется, если blocking нет.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "nit_rounds",
       "kind": "num",
       "min": 0,
       "unit": "раундов"
      }
     ]
    },
    {
     "label": "Сессия ревьюера в следующих раундах",
     "hint": "Продолжать: ревьюер уже прочитал план, дифф и код и смотрит только изменения — минуты вместо десяти. Новая: независимый взгляд, но раунд идёт как первый.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "reviewer_session",
       "kind": "seg",
       "choices": [
        {
         "value": "continue",
         "label": "Продолжать прошлую"
        },
        {
         "value": "fresh",
         "label": "Новая каждый раунд"
        }
       ]
      }
     ]
    },
    {
     "label": "Ревьюер молчит",
     "hint": "Ревьюер не присылает событий дольше этого — завис, его останавливают.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "reviewer_idle_minutes",
       "kind": "num",
       "min": 1,
       "unit": "мин"
      }
     ]
    },
    {
     "label": "Предел одного прогона ревьюера",
     "hint": "Большой PR читается долго.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "reviewer_timeout_minutes",
       "kind": "num",
       "min": 1,
       "unit": "мин"
      }
     ]
    },
    {
     "label": "Запускать ревью без исполнителя",
     "hint": "Ветка PR не отстаёт от базовой — aiflow запускает ревью сам и не будит сессию исполнителя: пробуждение модели стоит загрузки всего её контекста.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "auto_review",
       "kind": "bool"
      }
     ]
    },
    {
     "label": "Ревью во время CI",
     "hint": "Ревьюер читает PR, пока идёт CI: раунд короче на время сборки. Итог публикуется только при зелёном CI, при красном прогон выброшен и оплачен.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "review_during_ci",
       "kind": "bool"
      }
     ]
    },
    {
     "label": "PR на ревью сразу",
     "hint": "Сколько PR ревьюятся одновременно.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "review_concurrency",
       "kind": "num",
       "min": 1,
       "unit": "PR"
      }
     ]
    },
    {
     "label": "PR с общими файлами",
     "hint": "Одновременно: второй после мержа первого вливает базовую ветку, при том же диффе — без повторного ревью. По очереди: второй ждёт, пока первый смержится.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "review_shared_files",
       "kind": "seg",
       "choices": [
        {
         "value": "together",
         "label": "Одновременно"
        },
        {
         "value": "in_turn",
         "label": "По очереди"
        }
       ]
      }
     ]
    },
    {
     "label": "Предел диффа для ревьюера",
     "hint": "Самый большой дифф PR, который ревьюер получает целиком.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "max_diff_chars",
       "kind": "num",
       "min": 0,
       "unit": "символов"
      }
     ]
    }
   ]
  },
  {
   "id": "ci",
   "title": "CI и мерж",
   "intro": "Проверки на PR, мерж и что делать, если базовая ветка покраснела.",
   "fields": [
    {
     "label": "Проверки CI обязательны",
     "hint": "Если есть workflow — обязательны, когда в репозитории есть workflow GitHub Actions.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "require_ci",
       "kind": "seg",
       "choices": [
        {
         "value": "auto",
         "label": "Если есть workflow"
        },
        {
         "value": true,
         "label": "Всегда"
        },
        {
         "value": false,
         "label": "Нет"
        }
       ]
      }
     ]
    },
    {
     "label": "Ждать появления проверок",
     "hint": "GitHub создаёт запуск не сразу, под нагрузкой — через несколько минут после push.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "ci_appear_minutes",
       "kind": "num",
       "min": 0,
       "unit": "мин"
      }
     ]
    },
    {
     "label": "Ждать окончания CI",
     "hint": "Дольше — CI считается зависшим.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "ci_timeout_minutes",
       "kind": "num",
       "min": 1,
       "unit": "мин"
      }
     ]
    },
    {
     "label": "Попыток починить CI",
     "hint": "Сколько раз подряд ревью возвращает «CI упал», прежде чем звать человека.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "max_ci_fixes",
       "kind": "num",
       "min": 0,
       "unit": "раз"
      }
     ]
    },
    {
     "label": "Ждать мержа",
     "hint": "Одобренный PR не смержился за это время — к человеку, очередь ревью идёт дальше.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "merge_wait_minutes",
       "kind": "num",
       "min": 0,
       "unit": "мин"
      }
     ]
    },
    {
     "label": "Ждать workflow после мержа",
     "hint": "Задачи других проектов, поставленные «после» задачи этого, ждут и workflow на коммите мержа (публикацию пакета). Упали — задача уходит к человеку.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "wait_workflows",
       "kind": "bool"
      }
     ]
    },
    {
     "label": "Следить за базовой веткой",
     "hint": "Проверять CI базовой ветки после мержей; покраснела — очередь на паузе, дальше по настройке ниже.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "watch_integration",
       "kind": "bool"
      }
     ]
    },
    {
     "label": "Базовая ветка покраснела после мержа",
     "hint": "Чинить самому: aiflow перезапускает упавшие задания сборки, а если они падают снова, ставит задачу на починку — она идёт несмотря на паузу.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "base_fix",
       "kind": "seg",
       "choices": [
        {
         "value": "auto",
         "label": "Чинить самому"
        },
        {
         "value": "ask",
         "label": "Спросить меня"
        },
        {
         "value": "off",
         "label": "Только пауза"
        }
       ]
      }
     ]
    },
    {
     "label": "Перезапусков до задачи на починку",
     "hint": "0 — сразу задача.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "base_fix_reruns",
       "kind": "num",
       "min": 0,
       "unit": "раз"
      }
     ]
    },
    {
     "label": "Перезапуск при сбое раннера",
     "hint": "Сборка базовой ветки упала из-за раннера, а не кода — столько минут между перезапусками. Не меньше 5.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "base_infra_rerun_minutes",
       "kind": "num",
       "min": 5,
       "unit": "мин"
      }
     ]
    },
    {
     "label": "Команды после мержа",
     "hint": "Выполняются по очереди в папке проекта, в фоне, по одной задаче за раз. Например, выкатить смерженное на свою машину. В окружении — AIFLOW_TASK, AIFLOW_PR, AIFLOW_BASE.",
     "kind": "list",
     "project_only": false,
     "controls": [
      {
       "key": "after_merge",
       "kind": "list",
       "mono": true,
       "width": 640,
       "placeholder": "например: docker compose up -d --build",
       "max": 1000,
       "empty": "Команд нет."
      }
     ]
    },
    {
     "label": "Метки PR",
     "hint": "Метки GitHub, которыми aiflow отмечает состояние PR.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "labels.approved",
       "kind": "text",
       "mono": true,
       "width": 170,
       "placeholder": "",
       "max": 50,
       "cap": "план одобрен"
      },
      {
       "key": "labels.needs_human",
       "kind": "text",
       "mono": true,
       "width": 170,
       "placeholder": "",
       "max": 50,
       "cap": "нужен человек"
      },
      {
       "key": "labels.retry",
       "kind": "text",
       "mono": true,
       "width": 170,
       "placeholder": "",
       "max": 50,
       "cap": "повторить"
      }
     ]
    }
   ]
  },
  {
   "id": "sessions",
   "title": "Сессии задач",
   "intro": "Как сессии ищут по коду, запускают тесты и что делать с зависшими.",
   "fields": [
    {
     "label": "Поиск по коду",
     "hint": "Как принято в проекте — агенты из .claude/agents и CLAUDE.md; aiflow перестаёт подсказывать своего агента поиска.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "explorer",
       "kind": "seg",
       "choices": [
        {
         "value": "aiflow",
         "label": "Агент плагина — aiflow:explorer"
        },
        {
         "value": "project",
         "label": "Как принято в проекте"
        }
       ]
      }
     ]
    },
    {
     "label": "Поиск символа текстом",
     "hint": "Сессия ищет класс или метод через grep, rg или Grep по дереву кода. Напоминать — к выводу добавляется подсказка искать через LSP или сабагент; отклонять — команда не выполняется. Строки, логи и названные файлы не затронуты.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "search_guard",
       "kind": "seg",
       "choices": [
        {
         "value": "note",
         "label": "Напоминать"
        },
        {
         "value": "deny",
         "label": "Отклонять"
        },
        {
         "value": "off",
         "label": "Не следить"
        }
       ]
      }
     ]
    },
    {
     "label": "Подготовка рабочей копии",
     "hint": "Выполняются по очереди в новой копии задачи, в фоне, сразу после старта первой сессии. Без них LSP в копии отвечает неполно, а первая сборка начинается с восстановления.",
     "kind": "list",
     "project_only": false,
     "controls": [
      {
       "key": "worktree_setup",
       "kind": "list",
       "mono": true,
       "width": 640,
       "placeholder": "например: dotnet restore",
       "max": 1000,
       "empty": "Команд нет — свежая копия без пакетов."
      }
     ]
    },
    {
     "label": "Фоновая команда зависла",
     "hint": "Сессия ждёт фоновую команду, а та столько минут молчит — сессию останавливают и продолжают с объяснением. 0 — не следить.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "background_idle_minutes",
       "kind": "num",
       "min": 0,
       "unit": "мин"
      }
     ]
    },
    {
     "label": "Возобновлять сессию сам",
     "hint": "Сколько раз подряд монитор сам возобновляет остановленную или пропавшую сессию. 0 — никогда.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "auto_resume",
       "kind": "num",
       "min": 0,
       "unit": "раз подряд"
      }
     ]
    },
    {
     "label": "Пауза при исчерпанном лимите",
     "hint": "Когда время сброса лимита не прочитать, очередь стоит столько.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "rate_limit_pause_minutes",
       "kind": "num",
       "min": 1,
       "unit": "мин"
      }
     ]
    },
    {
     "label": "Закрывать отвеченный вопрос",
     "hint": "Вопрос с ответом без продолжения закрывается сам через столько часов.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "answered_ttl_hours",
       "kind": "num",
       "min": 0,
       "unit": "ч"
      }
     ]
    }
   ]
  },
  {
   "id": "paths",
   "title": "Защищённые пути",
   "intro": "Шаблоны glob от корня репозитория.",
   "fields": [
    {
     "label": "Только человек, и в режиме цели",
     "hint": "Задаче цели aiflow сам разрешает защищённый путь, который ей нужен: ночью спросить некого. Эти пути он не разрешает никогда. «**» — не разрешать ничего.",
     "kind": "list",
     "project_only": false,
     "controls": [
      {
       "key": "goal_keep_paths",
       "kind": "list",
       "mono": true,
       "width": 640,
       "placeholder": "например: src/Server/Auth/**",
       "max": 1000,
       "empty": "Задаче цели aiflow разрешит любой путь."
      }
     ]
    },
    {
     "label": "Защищённые пути",
     "hint": "PR, который меняет эти пути, aiflow не мержит сам — он ждёт человека. «**/auth/**» здесь нет намеренно: он задевает и экран входа во фронтенде; серверную аутентификацию защищайте путём проекта.",
     "kind": "list",
     "project_only": false,
     "controls": [
      {
       "key": "protected_paths",
       "kind": "list",
       "mono": true,
       "width": 640,
       "placeholder": "например: src/Server/Auth/**",
       "max": 1000,
       "empty": "Защищённых путей нет."
      }
     ]
    }
   ]
  },
  {
   "id": "notify",
   "title": "Уведомления",
   "intro": "Кого и о чём будит очередь.",
   "fields": [
    {
     "label": "Что монитор пишет оркестратору",
     "hint": "Каждая строка будит модель оркестратора. Только ответы — ответы на ваши вопросы о коде.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "notify",
       "kind": "seg",
       "choices": [
        {
         "value": "answers",
         "label": "Только ответы"
        },
        {
         "value": "important",
         "label": "Всё, что ждёт вас"
        },
        {
         "value": "all",
         "label": "Все события"
        },
        {
         "value": "none",
         "label": "Ничего"
        }
       ]
      }
     ]
    },
    {
     "label": "Системные уведомления",
     "hint": "О том, что ждёт вас: план готов, нужен ответ, смержено. Со звуком — только когда ждут вашего решения. От настройки выше не зависят.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "desktop_notify",
       "kind": "bool"
      }
     ]
    }
   ]
  },
  {
   "id": "keep",
   "title": "Хранение",
   "intro": "Когда удалять то, что осталось от законченных задач.",
   "fields": [
    {
     "label": "Рабочая копия законченной задачи",
     "hint": "Сборка и пакеты занимают гигабайты. Ветка ai/<id> остаётся, незакоммиченное уходит в git stash. -1 — не удалять.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "worktree_keep_hours",
       "kind": "num",
       "min": -1,
       "unit": "ч"
      }
     ]
    },
    {
     "label": "Сессии законченной задачи",
     "hint": "Столько дней их можно читать и продолжать. 0 — не удалять.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "session_keep_days",
       "kind": "num",
       "min": 0,
       "unit": "дн."
      }
     ]
    },
    {
     "label": "Приложенные файлы",
     "hint": "Файлы из «Добавить файлы» и aiflow attach. 0 — не удалять.",
     "kind": "controls",
     "project_only": false,
     "controls": [
      {
       "key": "files_keep_days",
       "kind": "num",
       "min": 0,
       "unit": "дн."
      }
     ]
    }
   ]
  }
 ],
 "claude_models": [
  [
   "opus",
   "Opus"
  ],
  [
   "sonnet",
   "Sonnet"
  ],
  [
   "haiku",
   "Haiku"
  ],
  [
   "fable",
   "Fable"
  ]
 ],
 "efforts": [
  "low",
  "medium",
  "high",
  "xhigh",
  "max"
 ],
 "options": [
  {
   "key": "permission_mode",
   "value": "auto",
   "default": "auto",
   "is_set": false
  },
  {
   "key": "concurrency",
   "value": 2,
   "default": 2,
   "is_set": false
  },
  {
   "key": "session_idle_minutes",
   "value": 30,
   "default": 30,
   "is_set": false
  },
  {
   "key": "remote",
   "value": true,
   "default": true,
   "is_set": false
  },
  {
   "key": "planner_tool.complex",
   "value": "claude",
   "default": "claude",
   "is_set": false
  },
  {
   "key": "planner_model.complex",
   "value": "opus",
   "default": "opus",
   "is_set": false
  },
  {
   "key": "planner_effort.complex",
   "value": "medium",
   "default": "medium",
   "is_set": false
  },
  {
   "key": "planner_tool.simple",
   "value": "claude",
   "default": "claude",
   "is_set": false
  },
  {
   "key": "planner_model.simple",
   "value": "opus",
   "default": "opus",
   "is_set": false
  },
  {
   "key": "planner_effort.simple",
   "value": "medium",
   "default": "medium",
   "is_set": false
  },
  {
   "key": "planner_context",
   "value": 400000,
   "default": 400000,
   "is_set": false
  },
  {
   "key": "planner_cache_ttl",
   "value": "",
   "default": "",
   "is_set": false
  },
  {
   "key": "designer_tool",
   "value": "claude",
   "default": "claude",
   "is_set": false
  },
  {
   "key": "designer_model",
   "value": "opus",
   "default": "opus",
   "is_set": false
  },
  {
   "key": "designer_effort",
   "value": "medium",
   "default": "medium",
   "is_set": false
  },
  {
   "key": "designer_context",
   "value": 220000,
   "default": 220000,
   "is_set": false
  },
  {
   "key": "worker_tool.trivial",
   "value": "claude",
   "default": "claude",
   "is_set": false
  },
  {
   "key": "worker_model.trivial",
   "value": "haiku",
   "default": "haiku",
   "is_set": false
  },
  {
   "key": "worker_effort.trivial",
   "value": "high",
   "default": "high",
   "is_set": false
  },
  {
   "key": "worker_tool.simple",
   "value": "claude",
   "default": "claude",
   "is_set": false
  },
  {
   "key": "worker_model.simple",
   "value": "sonnet",
   "default": "sonnet",
   "is_set": false
  },
  {
   "key": "worker_effort.simple",
   "value": "medium",
   "default": "medium",
   "is_set": false
  },
  {
   "key": "worker_tool.complex",
   "value": "claude",
   "default": "claude",
   "is_set": false
  },
  {
   "key": "worker_model.complex",
   "value": "opus",
   "default": "opus",
   "is_set": false
  },
  {
   "key": "worker_effort.complex",
   "value": "high",
   "default": "high",
   "is_set": false
  },
  {
   "key": "worker_opus_effort",
   "value": "medium",
   "default": "medium",
   "is_set": false
  },
  {
   "key": "worker_context",
   "value": 220000,
   "default": 220000,
   "is_set": false
  },
  {
   "key": "worker_cache_ttl",
   "value": "",
   "default": "",
   "is_set": false
  },
  {
   "key": "reviewer_tool",
   "value": "opencode",
   "default": "opencode",
   "is_set": false
  },
  {
   "key": "reviewer_model",
   "value": "opencode-go/deepseek-v4.1-flash",
   "default": "",
   "is_set": true
  },
  {
   "key": "reviewer_effort",
   "value": "",
   "default": "",
   "is_set": false
  },
  {
   "key": "reviewer_cache_ttl",
   "value": "",
   "default": "",
   "is_set": false
  },
  {
   "key": "discuss_tool",
   "value": "claude",
   "default": "claude",
   "is_set": false
  },
  {
   "key": "discuss_model",
   "value": "opus",
   "default": "opus",
   "is_set": false
  },
  {
   "key": "discuss_effort",
   "value": "high",
   "default": "high",
   "is_set": false
  },
  {
   "key": "ask_tool",
   "value": "claude",
   "default": "claude",
   "is_set": false
  },
  {
   "key": "ask_model",
   "value": "sonnet",
   "default": "sonnet",
   "is_set": false
  },
  {
   "key": "ask_effort",
   "value": "medium",
   "default": "medium",
   "is_set": false
  },
  {
   "key": "coordinator_tool",
   "value": "claude",
   "default": "claude",
   "is_set": false
  },
  {
   "key": "coordinator_model",
   "value": "sonnet",
   "default": "sonnet",
   "is_set": false
  },
  {
   "key": "coordinator_effort",
   "value": "",
   "default": "",
   "is_set": false
  },
  {
   "key": "goal_tool",
   "value": "claude",
   "default": "claude",
   "is_set": false
  },
  {
   "key": "goal_model",
   "value": "opus",
   "default": "opus",
   "is_set": false
  },
  {
   "key": "goal_effort",
   "value": "high",
   "default": "high",
   "is_set": false
  },
  {
   "key": "goal_max_rounds",
   "value": 10,
   "default": 10,
   "is_set": false
  },
  {
   "key": "goal_auto_approve",
   "value": true,
   "default": true,
   "is_set": false
  },
  {
   "key": "plan_check",
   "value": "advisory",
   "default": "advisory",
   "is_set": false
  },
  {
   "key": "plan_check_rounds",
   "value": 1,
   "default": 1,
   "is_set": false
  },
  {
   "key": "plan_check_wait_minutes",
   "value": 20,
   "default": 20,
   "is_set": false
  },
  {
   "key": "review_identity",
   "value": "self",
   "default": "self",
   "is_set": false
  },
  {
   "key": "max_rounds",
   "value": 5,
   "default": 5,
   "is_set": false
  },
  {
   "key": "retry_rounds",
   "value": 2,
   "default": 2,
   "is_set": false
  },
  {
   "key": "nit_rounds",
   "value": 1,
   "default": 1,
   "is_set": false
  },
  {
   "key": "reviewer_session",
   "value": "continue",
   "default": "continue",
   "is_set": false
  },
  {
   "key": "reviewer_idle_minutes",
   "value": 5,
   "default": 5,
   "is_set": false
  },
  {
   "key": "reviewer_timeout_minutes",
   "value": 45,
   "default": 45,
   "is_set": false
  },
  {
   "key": "auto_review",
   "value": true,
   "default": true,
   "is_set": false
  },
  {
   "key": "review_during_ci",
   "value": true,
   "default": true,
   "is_set": false
  },
  {
   "key": "review_concurrency",
   "value": 2,
   "default": 2,
   "is_set": false
  },
  {
   "key": "review_shared_files",
   "value": "together",
   "default": "together",
   "is_set": false
  },
  {
   "key": "max_diff_chars",
   "value": 150000,
   "default": 150000,
   "is_set": false
  },
  {
   "key": "require_ci",
   "value": "auto",
   "default": "auto",
   "is_set": false
  },
  {
   "key": "ci_appear_minutes",
   "value": 10,
   "default": 10,
   "is_set": false
  },
  {
   "key": "ci_timeout_minutes",
   "value": 45,
   "default": 45,
   "is_set": false
  },
  {
   "key": "max_ci_fixes",
   "value": 5,
   "default": 5,
   "is_set": false
  },
  {
   "key": "merge_wait_minutes",
   "value": 60,
   "default": 60,
   "is_set": false
  },
  {
   "key": "wait_workflows",
   "value": true,
   "default": true,
   "is_set": false
  },
  {
   "key": "watch_integration",
   "value": true,
   "default": true,
   "is_set": false
  },
  {
   "key": "base_fix",
   "value": "ask",
   "default": "ask",
   "is_set": false
  },
  {
   "key": "base_fix_reruns",
   "value": 1,
   "default": 1,
   "is_set": false
  },
  {
   "key": "base_infra_rerun_minutes",
   "value": 30,
   "default": 30,
   "is_set": false
  },
  {
   "key": "after_merge",
   "value": [],
   "default": [],
   "is_set": false
  },
  {
   "key": "labels.approved",
   "value": "plan-approved",
   "default": "plan-approved",
   "is_set": false
  },
  {
   "key": "labels.needs_human",
   "value": "needs-human",
   "default": "needs-human",
   "is_set": false
  },
  {
   "key": "labels.retry",
   "value": "retry",
   "default": "retry",
   "is_set": false
  },
  {
   "key": "explorer",
   "value": "aiflow",
   "default": "aiflow",
   "is_set": false
  },
  {
   "key": "search_guard",
   "value": "deny",
   "default": "deny",
   "is_set": false
  },
  {
   "key": "worktree_setup",
   "value": [],
   "default": [],
   "is_set": false
  },
  {
   "key": "background_idle_minutes",
   "value": 30,
   "default": 30,
   "is_set": false
  },
  {
   "key": "auto_resume",
   "value": 1,
   "default": 1,
   "is_set": false
  },
  {
   "key": "rate_limit_pause_minutes",
   "value": 30,
   "default": 30,
   "is_set": false
  },
  {
   "key": "answered_ttl_hours",
   "value": 24,
   "default": 24,
   "is_set": false
  },
  {
   "key": "goal_keep_paths",
   "value": [
    ".aiflow/**",
    ".claude/**",
    ".opencode/**",
    "**/*.env*",
    "**/payments/**",
    "infra/**"
   ],
   "default": [
    ".aiflow/**",
    ".claude/**",
    ".opencode/**",
    "**/*.env*",
    "**/payments/**",
    "infra/**"
   ],
   "is_set": false
  },
  {
   "key": "protected_paths",
   "value": [
    ".github/**",
    ".claude/**",
    ".opencode/**",
    ".aiflow/**",
    "design/**",
    "components/ui/**",
    "**/migrations/**",
    "package-lock.json",
    "pnpm-lock.yaml",
    "yarn.lock",
    "poetry.lock",
    "pyproject.toml",
    "package.json",
    "tsconfig*.json",
    ".eslintrc*",
    "eslint.config.*",
    "jest.config*",
    "vitest.config*",
    "pytest.ini",
    "setup.cfg",
    "**/payments/**",
    "infra/**",
    "**/*.env*"
   ],
   "default": [
    ".github/**",
    ".claude/**",
    ".opencode/**",
    ".aiflow/**",
    "design/**",
    "components/ui/**",
    "**/migrations/**",
    "package-lock.json",
    "pnpm-lock.yaml",
    "yarn.lock",
    "poetry.lock",
    "pyproject.toml",
    "package.json",
    "tsconfig*.json",
    ".eslintrc*",
    "eslint.config.*",
    "jest.config*",
    "vitest.config*",
    "pytest.ini",
    "setup.cfg",
    "**/payments/**",
    "infra/**",
    "**/*.env*"
   ],
   "is_set": false
  },
  {
   "key": "notify",
   "value": "answers",
   "default": "answers",
   "is_set": false
  },
  {
   "key": "desktop_notify",
   "value": true,
   "default": true,
   "is_set": false
  },
  {
   "key": "worktree_keep_hours",
   "value": 1,
   "default": 1,
   "is_set": false
  },
  {
   "key": "session_keep_days",
   "value": 14,
   "default": 14,
   "is_set": false
  },
  {
   "key": "files_keep_days",
   "value": 30,
   "default": 30,
   "is_set": false
  }
 ],
 "models": {
  "opencode": [
   "deepseek/deepseek-chat",
   "opencode-go/deepseek-v4.1-flash",
   "opencode-go/glm-5",
   "opencode-go/kimi-k2.5",
   "openrouter/deepseek-v4.1",
   "openrouter/qwen3-coder"
  ],
  "opencode_error": "",
  "tools": [
   {
    "id": "claude",
    "name": "Claude Code",
    "state": "ok",
    "why": "",
    "models": [
     "opus",
     "sonnet",
     "haiku",
     "fable"
    ],
    "models_at": null,
    "models_error": null,
    "efforts": [
     "low",
     "medium",
     "high",
     "xhigh",
     "max"
    ],
    "session": true
   },
   {
    "id": "opencode",
    "name": "opencode",
    "state": "ok",
    "why": "",
    "models": [
     "opencode-go/deepseek-v4.1-flash",
     "opencode-go/kimi-k2.5",
     "opencode-go/glm-5",
     "openrouter/qwen3-coder"
    ],
    "models_at": "2026-12-20T09:40:00+00:00",
    "models_error": null,
    "efforts": [
     "low",
     "medium",
     "high"
    ],
    "session": true
   },
   {
    "id": "codex",
    "name": "Codex",
    "state": "ok",
    "why": "",
    "models": [
     "gpt-5.2-codex",
     "gpt-5.2",
     "gpt-5.2-mini"
    ],
    "models_at": "2026-12-20T09:40:00+00:00",
    "models_error": null,
    "efforts": [
     "minimal",
     "low",
     "medium",
     "high",
     "xhigh"
    ],
    "session": true
   },
   {
    "id": "qwen",
    "name": "Qwen Code",
    "state": "missing",
    "why": "не установлен",
    "models": [],
    "models_at": null,
    "models_error": null,
    "efforts": null,
    "session": true
   },
   {
    "id": "antigravity",
    "name": "Antigravity CLI",
    "state": "login",
    "why": "нужен вход",
    "models": [
     "gemini-3-pro",
     "gemini-3-flash"
    ],
    "models_at": "2026-12-20T09:40:00+00:00",
    "models_error": null,
    "efforts": [
     "low",
     "medium",
     "high",
     "xhigh",
     "max"
    ],
    "session": true
   },
   {
    "id": "cursor",
    "name": "Cursor CLI",
    "state": "error",
    "why": "ошибка запуска",
    "models": [],
    "models_at": null,
    "models_error": null,
    "efforts": null,
    "session": true
   }
  ]
 }
} satisfies ConfigAnswer as ConfigAnswer;
