# Session events, format `aiflow-events/1`

The event log of a session that a holder runs (`runner: "holder"` in `<home>/sessions/hosted/<sid>.json`): one JSON
line per event in `<sid>.jsonl`. The record names the format as `format: "aiflow-events/1"`.

- `event.schema.json`: the JSON Schema of one line.
- `examples/turn.jsonl`: one turn with a tool call, a permission question and its answer, then a breakdown of the context.

Rules for a reader:

- `seq` rises through the whole file, also across restarts of the holder. A reader that follows the log asks for the
  lines after the last `seq` it has (`GET /api/session/<sid>/events?after=<seq>`, `aiflow session-events <sid>
  --follow`).
- A line with an `id` replaces an earlier line with the same `id`: a text that grows, a tool that ends. The history
  (`GET /api/session/<sid>/history`) keeps the last line of each id.
- The tokens of a turn are the sum of its `usage` lines (the last line of each id); a turn counts after its `turn_end`.
- `usage.context` is how full the context is after the step. `usage.window` is the context window of the model, only when
  the agent reports it; a reader takes the window of the last `usage` that has one.
- `context` (always with the id `context`) is a snapshot of what fills the context, written after a turn by an adapter
  whose agent tells it. It is not a usage line: it changes neither tokens nor cost. Its categories are only those that the
  agent reports; `autocompact_buffer` and `free_space` are the reserve of the agent's own compaction and the free part, not
  content. Keys: `system_prompt`, `system_tools`, `mcp_tools`, `mcp_instructions`, `memory_files`, `skills`,
  `custom_agents`, `messages`, `autocompact_buffer`, `free_space`, and `opencode:<bucket id>`; a reader shows an unknown
  key by its name.
- `system` with the code `compacted` or `compact_failed` is the result of a compaction between turns; no `turn_start` and
  `turn_end` belong to it.
- A field that the reader does not know is ignored. A change that a reader of version 1 cannot ignore is version 2.

## The compaction threshold

The record of the session holds the threshold in tokens:

- `window`: the threshold of this session; 0 or absent: `window_default` applies.
- `window_source`: `project` (the launcher wrote `window`) or `session` (the user chose it for this session). A launch or a
  resume does not overwrite a `session` value.
- `window_default`: the threshold of the role from the project settings; `window_setting`: the name of that setting
  (`planner_context`, `worker_context` or empty).
- `compact`: written by the holder at its start, whether its adapter can ask the agent to compact.
- `compacting`: true while a compaction runs; the status is `running` then.

After a `turn_end` with the reason `stop`, when the last `usage.context` of the turn reached the threshold, the holder asks
the agent to compact once. A message that comes meanwhile waits and starts the next turn.

## The launch

The service writes `launch` into the record, the holder reads it. `launch.harness` picks the adapter:

- `opencode` (or no field): the holder starts `launch.serve_argv` (`opencode serve`) and talks to its HTTP server;
  `launch.major` picks the adapter of opencode 2 or 1.
- `antigravity`: `launch.serve_argv` is `agy --input-format stream-json --output-format stream-json …`. The holder
  runs it as the session's own process and writes a message as one line `{"event": "user", "message": {"content":
  "…"}}` on its stdin. After a restart of the holder, `--conversation <thread_id>` continues the conversation. agy
  takes a message only between turns: a message during a turn waits for the end of the turn. agy reports cumulative
  tokens per process; the holder keeps the last totals in `adapter_state.usage_base` of the record and writes the
  difference as the `usage` of the turn. agy asks no questions (no `ask` events), and a tool call that its policy
  refuses comes as a `system` event with `code: "soft_deny"`.

## The holder channel, protocol 1

A named pipe (Windows) or a Unix socket `aiflow-holder-<sid>`, for the current user only; the record has its path in
`holder.channel` and a token in `holder.token`. JSON lines; each command gets one reply `{"ok": true}` or
`{"ok": false, "error": "…"}`.

1. `{"cmd": "hello", "protocol": 1, "token": "<holder.token>"}` first.
2. `{"cmd": "send", "text": "…", "source": "queue" | "panel"}`: a message; during a turn the agent gets it in the turn
   (agy: after the turn; the `user` event is written when the message goes in).
3. `{"cmd": "answer", "ask_id": "…", "reply": "once" | "always" | "reject" | ["<label>", …], "text": "…"}`.
4. `{"cmd": "interrupt"}`: stops the turn; the session waits for the next message.
5. `{"cmd": "status"}`: the state of the holder.
6. `{"cmd": "close"}`: stops the agent's server (agy: its process) and the holder.
7. `{"cmd": "window", "tokens": 200000}`: sets the compaction threshold of this session; it applies from the next turn end.
   An error when the adapter cannot compact, and from a holder that does not know the command yet.
