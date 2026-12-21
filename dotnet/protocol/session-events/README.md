# Session events, format `aiflow-events/1`

The event log of a session that a holder runs (`runner: "holder"` in `<home>/sessions/hosted/<sid>.json`): one JSON
line per event in `<sid>.jsonl`. The record names the format as `format: "aiflow-events/1"`.

- `event.schema.json`: the JSON Schema of one line.
- `examples/turn.jsonl`: one turn with a tool call, a permission question and its answer.

Rules for a reader:

- `seq` rises through the whole file, also across restarts of the holder. A reader that follows the log asks for the
  lines after the last `seq` it has (`GET /api/session/<sid>/events?after=<seq>`, `aiflow session-events <sid>
  --follow`).
- A line with an `id` replaces an earlier line with the same `id`: a text that grows, a tool that ends. The history
  (`GET /api/session/<sid>/history`) keeps the last line of each id.
- The tokens of a turn are the sum of its `usage` lines (the last line of each id); a turn counts after its `turn_end`.
- A field that the reader does not know is ignored. A change that a reader of version 1 cannot ignore is version 2.

## The holder channel, protocol 1

A named pipe (Windows) or a Unix socket `aiflow-holder-<sid>`, for the current user only; the record has its path in
`holder.channel` and a token in `holder.token`. JSON lines; each command gets one reply `{"ok": true}` or
`{"ok": false, "error": "…"}`.

1. `{"cmd": "hello", "protocol": 1, "token": "<holder.token>"}` first.
2. `{"cmd": "send", "text": "…", "source": "queue" | "panel"}`: a message; during a turn the agent gets it in the turn.
3. `{"cmd": "answer", "ask_id": "…", "reply": "once" | "always" | "reject" | ["<label>", …], "text": "…"}`.
4. `{"cmd": "interrupt"}`: stops the turn; the session waits for the next message.
5. `{"cmd": "status"}`: the state of the holder.
6. `{"cmd": "close"}`: stops the agent's server and the holder.
