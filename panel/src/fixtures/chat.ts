// Captured from the demo panel by `npm run fixtures`: do not edit.
import type { History } from "../sections/console/chat/types.ts";

export default {
 "sid": "opencode-5e1a2b3c",
 "status": {
  "status": "waiting",
  "waiting_for": {
   "id": "que_1",
   "text": "Как сортировать подсказки?"
  },
  "model": "deepseek/deepseek-v4",
  "effort": "high",
  "model_source": "project",
  "mode": null,
  "thread_id": "ses_demo",
  "turn_at": "2026-12-25T13:23:09+00:00",
  "ended_at": null,
  "error": null,
  "window": 200000,
  "window_default": 200000,
  "window_setting": "",
  "compact": true,
  "compacting": false,
  "queued": [],
  "live": true
 },
 "events": [
  {
   "v": 1,
   "seq": 1,
   "at": "2026-12-25T13:14:09+00:00",
   "turn": 1,
   "kind": "turn_start",
   "model": "deepseek/deepseek-v4",
   "effort": "high",
   "agent": "build"
  },
  {
   "v": 1,
   "seq": 2,
   "at": "2026-12-25T13:14:09+00:00",
   "turn": 1,
   "kind": "user",
   "id": "msg_u1",
   "text": "Задача search-suggest: подсказки в поиске товаров. План — в PR #61.",
   "source": "queue"
  },
  {
   "v": 1,
   "seq": 3,
   "at": "2026-12-25T13:15:09+00:00",
   "turn": 1,
   "kind": "text",
   "id": "prt_x1",
   "text": "Читаю план и код поиска: подсказки строятся в `search/suggest.py`, индекс — в `search/index.py`."
  },
  {
   "v": 1,
   "seq": 4,
   "at": "2026-12-25T13:15:09+00:00",
   "turn": 1,
   "kind": "tool",
   "id": "prt_t1",
   "name": "read",
   "title": "search/suggest.py",
   "input": {
    "filePath": "search/suggest.py"
   },
   "status": "done",
   "output": "def suggest(prefix, limit=8):\n    rows = index.scan(prefix)\n    return rows[:limit]"
  },
  {
   "v": 1,
   "seq": 5,
   "at": "2026-12-25T13:17:09+00:00",
   "turn": 1,
   "kind": "tool",
   "id": "prt_t2",
   "name": "edit",
   "title": "search/suggest.py",
   "input": {
    "filePath": "search/suggest.py"
   },
   "status": "done",
   "output": "",
   "diff": [
    {
     "path": "search/suggest.py",
     "added": 5,
     "removed": 2,
     "patch": "@@ -12,8 +12,22 @@ def suggest(prefix, limit=8):\n-    rows = index.scan(prefix)\n-    return rows[:limit]\n+    prefix = prefix.strip().lower()\n+    if len(prefix) < 2:\n+        return []\n+    rows = index.prefix(prefix, limit * 4)\n+    return rank(rows)[:limit]\n"
    }
   ]
  },
  {
   "v": 1,
   "seq": 6,
   "at": "2026-12-25T13:19:09+00:00",
   "turn": 1,
   "kind": "tool",
   "id": "prt_t3",
   "name": "bash",
   "title": "Тесты поиска",
   "input": {
    "command": "pytest tests/search -q"
   },
   "status": "done",
   "output": "............\n12 passed in 1.84s"
  },
  {
   "v": 1,
   "seq": 7,
   "at": "2026-12-25T13:19:09+00:00",
   "turn": 1,
   "kind": "usage",
   "id": "step_1",
   "input": 74300,
   "output": 920,
   "reasoning": 0,
   "cache_read": 37150,
   "cache_write": 0,
   "cost": 0.012,
   "context": 74300,
   "window": 1000000
  },
  {
   "v": 1,
   "seq": 8,
   "at": "2026-12-25T13:20:09+00:00",
   "turn": 1,
   "kind": "system",
   "code": "restarted",
   "text": "Держатель перезапущен — сессия продолжается"
  },
  {
   "v": 1,
   "seq": 9,
   "at": "2026-12-25T13:22:09+00:00",
   "turn": 1,
   "kind": "text",
   "id": "prt_x2",
   "text": "Подсказки работают по префиксу от двух букв, тесты проходят. Осталось решить, как их **сортировать** и что в них показывать."
  },
  {
   "v": 1,
   "seq": 10,
   "at": "2026-12-25T13:23:09+00:00",
   "turn": 1,
   "kind": "ask",
   "id": "que_1",
   "ask_kind": "question",
   "text": "Как сортировать подсказки?",
   "options": [],
   "questions": [
    {
     "key": "sort",
     "header": "Сортировка",
     "text": "Как сортировать подсказки?",
     "options": [
      "По популярности",
      "По алфавиту",
      "Сначала новые товары"
     ],
     "multiple": false,
     "custom": true
    },
    {
     "key": "kinds",
     "header": "Что показывать",
     "text": "Что показывать в подсказках?",
     "options": [
      "Товары",
      "Категории",
      "Бренды"
     ],
     "multiple": true,
     "custom": false
    }
   ]
  },
  {
   "v": 1,
   "seq": 11,
   "at": "2026-12-25T13:23:09+00:00",
   "turn": 1,
   "kind": "usage",
   "id": "step_2",
   "input": 82400,
   "output": 310,
   "reasoning": 0,
   "cache_read": 41200,
   "cache_write": 0,
   "cost": 0.006,
   "context": 82400,
   "window": 1000000
  },
  {
   "v": 1,
   "seq": 12,
   "at": "2026-12-25T13:23:09+00:00",
   "turn": 1,
   "kind": "context",
   "id": "context",
   "used": 82400,
   "window": 1000000,
   "categories": [
    {
     "key": "messages",
     "tokens": 41800
    },
    {
     "key": "mcp_tools",
     "tokens": 14600
    },
    {
     "key": "system_tools",
     "tokens": 13200
    },
    {
     "key": "system_prompt",
     "tokens": 6400
    },
    {
     "key": "skills",
     "tokens": 3400
    },
    {
     "key": "memory_files",
     "tokens": 2500
    },
    {
     "key": "custom_agents",
     "tokens": 500
    },
    {
     "key": "autocompact_buffer",
     "tokens": 13000
    }
   ],
   "groups": {
    "mcp_tools": [
     {
      "server": "aiflow",
      "tools": 12,
      "tokens": 6100
     },
     {
      "server": "playwright",
      "tools": 21,
      "tokens": 8500
     }
    ],
    "memory_files": [
     {
      "path": "AGENTS.md",
      "tokens": 1700
     },
     {
      "path": "search/AGENTS.md",
      "tokens": 800
     }
    ],
    "agents": [
     {
      "name": "aiflow:explorer",
      "tokens": 300
     },
     {
      "name": "aiflow:researcher",
      "tokens": 200
     }
    ],
    "skills": [
     {
      "name": "code-review",
      "tokens": 1900
     },
     {
      "name": "simplify",
      "tokens": 1500
     }
    ],
    "mcp_deferred": [
     {
      "server": "browser",
      "tools": 34
     }
    ]
   }
  }
 ]
} satisfies History as History;
