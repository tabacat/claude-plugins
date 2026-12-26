# Session events, format `aiflow-events/1`

The event log of a session that a holder runs (`runner: "holder"` in `<home>/sessions/hosted/<sid>.json`): one JSON
line per event in `<sid>.jsonl`. The record names the format as `format: "aiflow-events/1"`.

- `event.schema.json`: the JSON Schema of one line.
- `examples/turn.jsonl`: one turn with a tool call, a permission question and its answer, then a breakdown of the context.

Rules for a reader:

- `seq` rises through the whole file, also across restarts of the holder. A reader that follows the log asks for the
  lines after the last `seq` it has (`{"type": "chat", "sub": 1, "sid": "<sid>", "after": <seq>}` in the WebSocket
  `GET /api/live` of the panel, `aiflow session-events <sid> --follow`).
- A line with an `id` replaces an earlier line with the same `id`: a text that grows, a tool that ends. The history
  (`GET /api/session/<sid>/history`) keeps the last line of each id.
- The tokens of a turn are the sum of its `usage` lines (the last line of each id); a turn counts after its `turn_end`.
- `usage.context` is how full the context is after the step. `usage.window` is the context window of the model, only when
  the agent reports it; a reader takes the window of the last `usage` that has one.
- `context` (always with the id `context`) is a snapshot of what fills the context, written after a turn, and at most once a
  minute during it, by an adapter whose agent tells it or can estimate it. It is not a usage line: it changes neither
  tokens nor cost. Its categories are those that the agent reports. With `estimated: true` the agent told only the total
  (`used`), and the adapter estimated the split from the texts of the context (opencode without a usage route).
  `autocompact_buffer` and `free_space` are the reserve of the agent's own compaction and the free part, not content.
  Keys: `system_prompt`, `system_tools`, `mcp_tools`, `mcp_instructions`, `memory_files`, `skills`, `custom_agents`,
  `messages`, `autocompact_buffer`, `free_space`, and `opencode:<bucket id>`; a reader shows an unknown key by its
  name.
- `system` with the code `compacted` or `compact_failed` is the result of a compaction between turns; no `turn_start` and
  `turn_end` belong to it.
- A field that the reader does not know is ignored. A change that a reader of version 1 cannot ignore is version 2.

## Messages that wait

A message of the user (`source: panel`) that comes during a turn waits in the holder until the agent can take it: until the
tools of the step have ended, or until the end of the turn when the agent takes nothing before (ACP agents that do not steer).
Only then it is in the log as a `user` line. During a compaction every message waits for its end.

- `queued` of the record: the messages that wait, `{ id, text, source }`, in order. What waited in a holder that was killed
  goes to the next one first.
- `pending` of the record: the messages for a holder that starts, `{ id, text, source }`. The record is `running` from the start
  on, so a reader shows them before the log has them. The `user` line of such messages has their ids in `messages`; it is
  written before they leave `pending`, and a reader that knows the ids shows none of them twice.
- `limit_wait` of the record: `{ at, text?, resets_at?, tries, now? }` when the last turn ended at the usage limit. The holder
  puts the user's messages of that turn back into `pending`, before the ones that waited, and ends. When the agent had already
  done a part of the work, they have a `note` that asks it to go on from there. `at` is the time of the error, `text` its
  words, `resets_at` the reset in Unix seconds when the CLI told it, `tries` the attempts in a row. The service sends the
  messages after the reset; after the third attempt only the user does. With `now` they are due at once: the session has
  another model. While another attempt runs, only `at` and `tries` are left; the first turn that ends without that error
  removes the field.
- The command `{ "cmd": "unsend", "id": … }` takes one back; the reply has its `text`. When the message is on its way, the
  reply is an error.

## A changed message

The user can change their message after they stopped its answer.

- `edit` of the record: `{ turn, ref }` or null. The holder writes it when a turn ends as `interrupted`, no message waits and
  the turn has a message with the source `panel`. `turn` is the number of that turn, `ref` the agent's own id of the message
  that began it. `ref` is null when the agent cannot forget the message, or when the turn also has a message of the queue.
  The start of any turn clears `edit`; the end of the holder does not.
- While `queued` or `pending` has another message, the turn cannot be changed: that message comes first. Only an earlier edit
  of the same turn does not count; the new edit takes its place.
- A message of `pending` can have `edits` (`{ turn, ref }`): the turn whose place it takes. With a `ref` it is a **rewind**:
  the holder opens the conversation as it was before that message and then sends the new one. Without it, it is a
  **correction**: the agent keeps the old message, and the new one goes after it.
- A message of `pending` can have a `note`: words for the agent only. The agent gets the text, a blank line and the note; the
  log has only the text. With a rewind the service writes there which files the forgotten turn has changed. The holder adds
  the note of a correction itself.
- `turn_start` of the new turn has `replaces` (the number of the old turn) and `rewound`. The lines of the old turn stay in the
  log: with `rewound: true` a reader shows every turn from `replaces` on as the earlier version. Their tokens still count.
- A rewind that fails becomes a correction: the holder sets `ref` to null in `edit` and in the message before it goes on, so a
  later start does not try again, and a `system` line `rewind_failed` tells it.

| Agent | `ref` | The rewind |
| --- | --- | --- |
| Claude Code | the UUID that the holder gave the message | `resume` with `resumeSessionAt`, the entry before it; a new conversation when nothing is before it |
| Codex | the id of the turn | `thread/revert` with `beforeTurnId` after `thread/resume` |
| opencode 1 | the id of the user message | `POST /session/{id}/fork` with `messageID`; the session goes on in the fork. `adapter_state.copied` is the id of its last copied message: nothing up to it is logged again |
| the others | null | |

## The compaction threshold

The record of the session holds the threshold in tokens:

- `window`: the threshold of this session; 0 or absent: `window_default` applies.
- `window_source`: `project` (the launcher wrote `window`) or `session` (the user chose it for this session). A launch or a
  resume does not overwrite a `session` value.
- `window_default`: the threshold of the role from the project settings; `window_setting`: the name of that setting
  (`planner_context`, `designer_context`, `worker_context` or empty).
- `compact`: whether the holder can ask the agent to compact. The holder writes it at its start, and writes false when the
  agent answers that it has no such route.
- `compact_missing`: the agent and its version that gave that answer. `compact` stays false for the next holders until
  `launch.version` (without it `launch.major`) is another one.
- `compacting`: true while a compaction runs; the status is `running` then.

After a `turn_end` with the reason `stop`, when the last `usage.context` of the turn reached the threshold, the holder asks
the agent to compact once. A message that comes meanwhile waits and starts the next turn.

## The model

- `model`, `effort`: what the next launch of the session runs on; empty: the default of the CLI.
- `model_source`: `project` or absent (the launcher takes both from the project settings and the task) or `session` (the
  user chose them for this session). A launch or a resume does not overwrite a `session` choice, also an empty one.

A holder keeps the model that it started with. To change it, the service closes an idle holder (`close` with `if_idle`),
writes the record, and the next message starts a holder that resumes the same conversation.

## A chat from another CLI

The user can move a chat to another CLI between turns. It goes on in a new session there, and the old one is `stopped`: no
CLI reads the conversation of another one.

- `previous` of the new record: the old session, whose events a reader shows above its own.
- `handover` of the new record: `{ from, path }`, the sid of the old session and the file with the conversation as text
  (`conversation.md` in the job folder of the new session). The new session starts with its first message, whoever sends it:
  the service puts the end of that text (60,000 characters at most) and the path into the `note` of this message.
- The service removes `handover` before the next start after the agent has answered. Until then (the start failed, the turn
  ended without a word) each start carries the text again. The holder does not read the field.

## The launch

The service writes `launch` into the record, the holder reads it: `serve_argv`, `cwd` and `env` start the agent,
`version` (when present) is the full version text of the CLI for the errors, and `harness` picks the adapter:

- `opencode` (or no field): the holder starts `launch.serve_argv` (`opencode serve`) and talks to its HTTP server;
  `launch.major` picks the adapter of opencode 2 or 1.
- `codex`: `launch.serve_argv` is `codex app-server`, which speaks JSON-RPC on stdio (verified on codex-cli 0.179.0).
  `launch.codex.thread` holds the params of `thread/start` and `thread/resume` (the folder, the model, the sandbox,
  the approval policy, the developer instructions and `config` with typed values under dotted keys) and
  `launch.codex.turn` the extras of `turn/start` (`effort`); the holder passes them on unchanged.
- `acp`: `launch.serve_argv` is an agent that speaks the Agent Client Protocol v1 on stdio (`cursor-agent … acp`,
  `qwen --acp …`, `agy acp …`) and `launch.dialect` (`cursor`, `qwen` or `antigravity`) picks its extensions and its login. `launch.preface` (when
  present) goes before the first prompt of a new conversation: the line that names the rules file. `launch.prompt_dir`
  is the folder for the long prompts of Cursor, which go through a file. The log has the user's own words without both.
  `thread_id` is the ACP `sessionId`; a restarted holder continues it with `session/load`, and the updates that this
  call replays are not logged. With `antigravity` the holder calls `session/resume` when the agent offers it, and sets
  the session before its first prompt: `launch.mode` with `session/set_mode` (absent when the command line decides the
  mode), `launch.model` and `launch.effort` with `session/set_config_option`. A value that the agent does not offer
  fails the session with the values that it offers.
- `claude`: `launch.serve_argv` is the installed Claude Code (the program, or node and its script), which the holder starts
  through the Claude Agent SDK. `launch.claude` holds the options of the SDK: `agent`, `systemPrompt` (without it the
  preset `claude_code`), `settings`, `permissionMode`, `additionalDirectories`, `model`, `effort`, `allowedTools`, and
  `autocompact` (tokens, at least 100000), the flag `--autocompact` of the CLI. The user, project and local settings are
  always loaded: the installed plugins come from them. The CLI gets the environment of the holder with `launch.env` over
  it; an empty value removes the variable. `thread_id` is the session id of Claude Code: a UUID that the service writes or
  the holder makes before the first message. `adapter_state.started` says that the CLI knows this id: without it the
  conversation starts under the id, with it the CLI resumes it. `adapter_state.rate_limits`
  holds the usage windows (`five_hour`, `seven_day`: `percent`, `resets_at` in Unix seconds) and
  `adapter_state.rate_limits_at` the ISO time they came. An `agent` that the CLI does not list, or a
  conversation that it refuses to resume, fails the start with that reason.

Records of an older aiflow can have the harness `antigravity` (agy in stream-json mode). Their logs are in this format
and stay readable; the next message writes a new `launch`, and `thread_id` is resumed over ACP.

How the codex adapter writes its events:

- `turn/started` and `turn/completed` (`completed`, `interrupted`, `failed`): `turn_start` and `turn_end` with
  `stop`, `interrupted` or `error` and the error message.
- Items, at `item/completed`: `agentMessage` and `plan` are `text`; `reasoning` is `reasoning` (the summary, else the
  content); `commandExecution` is the `tool` `shell` (the command, the output, the exit code as the status);
  `fileChange` is the `tool` `apply_patch` with `diff`; `mcpToolCall` is the `tool` `<server>.<tool>`; `webSearch` is
  `web_search`; `dynamicToolCall` keeps its name; `contextCompaction` is a `system` line. `item/started` of a tool is
  the same `id` with the status `running`. `userMessage` is skipped (the holder writes `user` itself); deltas are not
  logged.
- `thread/tokenUsage/updated`: one `usage` line per turn (`<turnId>:usage`, replaced as the turn goes): the totals
  minus the totals before the turn; `input` counts the cached tokens too (as opencode), `output` is without the
  reasoning, `context` is the input of the last request; `cost` is 0.
- Command, file-change and permissions approvals are `ask` `permission` (`once`, `always`, `reject`);
  `item/tool/requestUserInput` is `ask` `question`. A text reply to a permission declines it and goes into the turn.
  `serverRequest/resolved` is `answer` from elsewhere. An MCP elicitation is declined at once with a `system` line.
- `account/rateLimits/updated` is no event: the usage windows of the subscription go into `adapter_state.rate_limits`,
  `{"<window>": {"percent", "resets_at", "at"}}` with `five_hour` and `week`, `resets_at` in Unix seconds and `at`, the ISO
  time when codex told this window. An update without a window leaves the window as it was; limits of single models are skipped.

How the ACP adapter writes its events:

- One `session/prompt` is one turn. Its stop reason ends it: `end_turn` is `stop`, `cancelled` is `interrupted`;
  `refusal`, `max_tokens` and `max_turn_requests` are `stop` after a `system` line (`stop_<reason>`); an error of the
  request is `error` with its message. A message during a turn waits and is the next prompt; with `antigravity` it is a prompt
  into the running turn, and the turn ends when every prompt of it has its response.
- The message and thought chunks are `text` and `reasoning`, written whole when something else follows them.
- `tool_call` and `tool_call_update` are one `tool` (`<turn>:<toolCallId>`): `name` is the ACP kind (`read`, `edit`,
  `execute`, …), `title` the ACP title, `diff` comes from the diff content. The output of a running tool is written
  with its end.
- `plan` and Cursor's `cursor/update_todos` are `plan`: the whole list of steps, with the fixed id `plan`.
- `usage_update` is one `usage` line per turn (`<turn>:usage`, replaced as the turn goes): `context` is `used`, `cost`
  the cost of this turn (the agent reports the cost of the session; the last value is in `adapter_state.cost`). ACP
  has no token counts there: they are 0. An agent that sends no `usage_update` has no `usage` lines.
- `session/request_permission` and `cursor/create_plan` are `ask` `permission`, `cursor/ask_question` is `ask`
  `question`. Several at once are asked one after another. ACP has no words for a refusal: a text reply to a permission
  rejects it and becomes the next prompt (with `antigravity`: a prompt into the same turn). An interrupt answers what
  waits with `cancelled`. An ask that is still open when its turn ends gets an `answer` with the reply `cancel`.
- `resume_unsupported` (`system`): the agent cannot load the earlier conversation; a new one started.
  `message_not_delivered` (`system`): the session ended while a message still waited for the end of the turn, or the
  agent refused a message into the running turn.

How the claude adapter writes its events:

- A turn begins with the message and ends at a `result` with no queued message and no live background task. When the
  last background task ends, the CLI tells the agent by itself, and the turn waits for that reply. The reason is `stop`,
  `interrupted`, or `error` with the text of the CLI (an API error, a usage limit). A failed `result` with messages still
  queued is a `system` line `turn_error`, and the turn goes on. A message during a turn joins it.
- `text` and `reasoning` have the id `<message uuid>:<block>`. A tool call is one `tool` with the id and the name that
  Claude Code gives it (`Bash`, `Read`, `Edit`, …); an edit has its `diff`. The steps of a subagent are not logged: its
  call is one tool.
- `usage`: one line per message of the main conversation (`input` counts the cached tokens too, `cost` is 0). Each
  `result` adds one more line with the rest (subagents, helper calls, reasoning) and the cost, as differences of the
  totals that the CLI reports; the last totals are in `adapter_state.totals`. `window` is the window of the model.
- `context` comes from the context usage of the CLI, which answers also while a turn runs.
- A permission request is `ask` `permission` (`once`, `always` when the CLI suggests a rule, `reject`); `AskUserQuestion`
  is `ask` `question`. A finished plan (`ExitPlanMode`) is a `plan` line and a permission with the plan as its text.
  Several at once are asked one after another. With the mode `dontAsk` the CLI refuses by itself and nothing is asked.
- A question of any harness may have `descriptions`, the explanations of its options in their order. A message of the
  queue (`send` with the source `queue`) never answers a question: it ends with the `answer` `cancel`, the agent is told
  that a message came, and the message goes into the turn.
- The compaction of the holder is the command `/compact`. A compaction that the CLI starts by itself is a `system` line
  `context_compaction`.
- The usage windows of the subscription are in `adapter_state.rate_limits`: `{"<window>": {"percent", "resets_at"}}` with
  Unix seconds.

`aiflow-holder once --launch <launch.json> --log <events.jsonl>` runs one turn of any harness with the prompt from
stdin and no record or channel: it writes the events to `--log`, declines every ask, prints the last `text` of the
turn and exits non-zero when the turn fails. The codex reviewer runs this way.

`aiflow-holder codex-limits --cwd <folder> -- <words of codex app-server>` asks codex for the usage of its account, without a
thread, and prints one JSON object: `{ state, plan, windows }`. `state` is `ok`, `no_login`, `no_limits` (the account is not
ChatGPT, for example an API key) or `unavailable` (the provider in the settings of codex tells no usage); `windows` is
`{"<window>": {"percent", "resets_at"}}` as above. When codex does not answer, the cause goes to stderr and the exit code is 1.

## The holder channel, protocol 1

A named pipe (Windows) or a Unix socket `aiflow-holder-<sid>`, for the current user only; the record has its path in
`holder.channel` and a token in `holder.token`. JSON lines; each command gets one reply `{"ok": true}` or
`{"ok": false, "error": "…"}`.

1. `{"cmd": "hello", "protocol": 1, "token": "<holder.token>"}` first.
2. `{"cmd": "send", "text": "…", "source": "queue" | "panel"}`: a message; during a turn the agent gets it in the turn
   (Qwen Code and Cursor CLI: after the turn; the `user` event is written when the message goes in). With
   `"edits": {"turn": 4}` it is a correction of the stopped turn 4: the holder refuses it (`"busy": true`) unless it is idle
   and its `edit` has this turn. A rewind never goes over the channel, it needs a new holder.
3. `{"cmd": "answer", "ask_id": "…", "reply": "once" | "always" | "reject" | ["<label>", …], "text": "…"}`.
4. `{"cmd": "interrupt"}`: stops the turn; the session waits for the next message.
5. `{"cmd": "status"}`: the state of the holder.
6. `{"cmd": "close"}`: stops the agent's server and the holder. With `"if_idle": true` a holder with a turn, a question, a
   compaction or a waiting message refuses (`"busy": true` in the reply) and goes on; after it agrees it takes no more
   messages. `"why": "…"` is the text of the `holder_end` line.
7. `{"cmd": "window", "tokens": 200000}`: sets the compaction threshold of this session; it applies from the next turn end.
   An error when the adapter cannot compact, and from a holder that does not know the command yet.
