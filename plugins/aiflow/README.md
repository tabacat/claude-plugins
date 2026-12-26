# aiflow

A Claude Code plugin that takes a batch of tasks through the pipeline "plan → implementation →
AI review → merge into `master`" in agent sessions. Each role (designer, planner, worker, reviewer
and the others) runs in the agent CLI you pick for it: Claude Code, opencode, Codex, Qwen Code or a CLI you add;
Antigravity CLI and Cursor CLI work for the session roles but cannot review. You write the tasks in one
message to the orchestrator, discuss the plans in the PR or in the planner's session, approve them,
and the rest goes by itself. The queue, the limits, the review order and the restarts are run by the
`aiflow` program, not by a model: it works as a separate service and tells you what needs your
decision through desktop notifications and the panel.

## What is inside

| Component | What it does |
| --- | --- |
| `agents/orchestrator.md` | The interface: takes tasks, answers about the queue, reacts to events |
| `agents/designer.md` | The interface designer: draws the interface with you as real components before the planner, only when you ask for it (section “Interface design first”) |
| `agents/planner.md` | Opus: assesses a task, hands it to the worker or does it itself. The plan and conversation rules are built into the app (`~/.aiflow/app/<version>/prompts/`); the planner reads them only when it needs them |
| `agents/worker.md` | The worker: implements the plan and takes the PR through review in its turn. The model follows the planner's estimate: Haiku, Sonnet or Opus |
| `agents/session.md` | The interactive session (`kind: session`): works with you in its chat, the task text is the scenario; dev servers through `aiflow serve` |
| `agents/explorer.md`, `agents/researcher.md` | Haiku: answers to specific questions about the code and the documentation |
| `skills/intake` | `/aiflow:intake <tasks>`: parse the tasks, put them into the queue, start the monitor |
| `skills/resume` | `/aiflow:resume`: bring the service up after a reboot |
| `skills/discuss` | `/aiflow:discuss <PR>`: discuss a plan in a fresh session |
| `skills/ui` | `/aiflow:ui`: open the panel in the browser |
| `monitors/monitors.json` | `aiflow run --events` in the orchestrator session: bring the service up, relay answers to the chat |
| `hooks/hooks.json` | `aiflow hook …`: the search guard of a task's main session, the message guard (`SendMessage`: no session writes to the chat `aiflow-home`, aiflow sessions write only to their own subagents), the record of your messages, the delivery of amendments to a running session; at session start the environment check (`aiflow doctor --hook --min-version …`) and the `gh` account of the project |
| `.mcp.json` | The MCP server `aiflow mcp` |

The plugin is text only: no binary and no scripts. Its hooks, monitors and MCP server call the `aiflow` app from
`PATH`. The app (the CLI, the queue, the review round, the service, the panel, the hub that nodes connect to) is
the .NET solution in [`dotnet/`](../../dotnet/README.md) of this repository, installed by its own installer (see
“Installation”).

## Requirements

Claude Code 2.1.354 or newer (`aiflow doctor` checks it), `git`, `gh`
(signed in), and a CLI with a connected model for reviews: `opencode` by default (for example with DeepSeek);
any other CLI of `reviewer_tool` works too (see “Preparing a repository”). A separate GitHub
bot account is needed only in the `review_identity: bot` mode (see below).

No Python: the CLI, the hooks, the service, the panel, the node (it needs no `openssl` either) and the desktop
entries (autostart, the `aiflow://` address, the Start menu item, the tray item “Остановить aiflow”, the MCP entry of
the Claude app) run the app `aiflow`. It is built for Windows x64 and Linux x64/arm64; macOS has no build.

aiflow looks for opencode in this order: the `opencode` path in `~/.aiflow/config.json`, the CLI bundled
with OpenCode Desktop (`%LOCALAPPDATA%\Programs\@opencode-aidesktop\resources\opencode-cli.exe` on
Windows), then `opencode` on `PATH`. With opencode 2 the reviewer runs with `--standalone`, so it does
not go through the desktop app's background service and keeps aiflow's own agent config.

## Installation

Two parts: the app and the plugin.

1. **The app.** Windows: open the latest release of this repository (`releases/latest`), download `aiflow-<version>-win-x64-Setup.exe` and run
   it. It installs into `%LocalAppData%\aiflow` for the current user (no administrator rights), puts `aiflow` on the
   user's PATH, registers the `aiflow://` address, the autostart of the service at sign-in and the Start menu item
   **aiflow** (it opens the panel), and starts the service. It is removed in Windows settings (“Apps”); `~/.aiflow`
   with your settings stays. Linux (x64, arm64):

   ```bash
   curl -fsSL https://github.com/tabacat/claude-plugins/releases/latest/download/install.sh | sh
   ```

   It unpacks the app into `~/.local/share/aiflow` (checked against the release's `SHA256SUMS`) and links
   it as `aiflow` in `~/.local/bin`. Open a new terminal and check: `aiflow --version`.
2. **The plugin.**

   ```bash
   claude plugin marketplace add /path/to/aiflow-marketplace
   claude plugin install aiflow@aiflow-local
   ```

   The plugin also declares the read-only MCP server for Claude Code. For the Claude app (Claude Desktop) add it
   with `aiflow mcp install --harness claude-desktop` (section “In the Claude chat”).
3. **Other agent CLIs (optional).** For your own work in Codex, Qwen Code or opencode:
   `aiflow plugin install --harness codex|qwen|opencode`, or «Установить» in the plugin row of that CLI
   under “Tools” in the panel (section “Other agent CLIs”).

The plugin needs a minimum app version: when the app is older, every new session says so at start
(`aiflow update`, see “Updating”).

## Preparing a repository (once)

1. **Whose account.** By default (`review_identity: self`) reviews and merges come from your `gh`:
   the review is posted as a comment (GitHub does not let you approve your own PR), and `aiflow review`
   merges after an approve verdict and green CI. If you need a hard boundary, where GitHub itself
   requires an approval, set `review_identity: bot` and create a bot: a fine-grained token for the
   repository (Contents, Pull requests, Issues: read/write) in `~/.config/ai-review/token` or in
   `REVIEW_BOT_TOKEN`.

   A project that lives under another GitHub account than the active one in `gh`: sign that account in
   too (`gh auth login`, then `gh auth switch` back) and set `"gh_account": "<login>"` in
   `.aiflow/config.json`. Then every `gh` call of aiflow and of the task sessions in this project goes from
   that account; if it is not signed in, `gh` refuses instead of falling back to the active one. `git`
   over SSH is not affected: point the remote at an SSH host with that account's key.
2. **GitHub.** There is no intermediate branch: approved PRs are merged straight into `master`
   (`base_branch` in `.aiflow/config.json`). Settings → General: Allow squash merging. Protecting
   `master` is optional (private repositories on the free plan do not have it): PR, required checks
   from `ci.yml`, "Require branches to be up to date", Allow auto-merge; a required approval only in
   the `bot` mode. Do not turn on CODEOWNERS or "Require approval of the most recent push".
3. **Initialization.** In a Claude Code session at the repository root: `! aiflow init`. The command
   creates `.aiflow/config.json` and the templates `.github/workflows/ci.yml` and
   `docs/ARCHITECTURE.md`, adds permissions for the sessions to `.claude/settings.json`, and
   creates the labels `plan-approved`, `needs-human`, `retry`.
4. **Settings.** Pick the reviewer's tool and model in the project settings of the panel (section
   «Модели») or write `reviewer_tool` (default `opencode`; also `claude`, `codex`, `qwen`
   or an added CLI connected in «Инструменты») and `reviewer_model` in `.aiflow/config.json`
   (for opencode: an id from `opencode models`). The model is optional: without it the reviewer runs the
   default model of its CLI. For opencode that is `model` of your opencode config, else opencode chooses,
   and it can take the model you used last. The reviewer on opencode, Claude Code and Qwen Code is a
   read-only session that the panel shows as a chat; on Codex and an added CLI it is one non-interactive, read-only
   process per round, and a malformed answer is repaired by a new run. Claude Code must be 2.1.354 or newer for this
   (`npm install -g @anthropic-ai/claude-code`). The reviewer on opencode and Claude Code runs with
   aiflow's settings and your own login, provider and default model; the project's settings of that CLI do not apply
   to it. On Qwen Code, Codex and an added CLI the reviewer still loads what that CLI reads in the repository. A
   provider that only the project's `opencode.json` defines must be in your own opencode config. Optionally put your own
   reviewer instructions in `.opencode/aiflow-reviewer.md` on the base branch (the default is the plugin's
   `templates/reviewer.md`; aiflow runs it as the `aiflow-reviewer` agent through a separate opencode
   config, so it does not mix with the project's agents). Fill in `ci.yml` and add allow rules for the
   project's build and tests to `.claude/settings.json` (otherwise the sessions wait for your
   permission). Commit everything except `.aiflow/`.
5. **Folder trust.** Open `claude` in the repository interactively at least once and accept the
   trust prompt, otherwise aiflow does not start sessions of Claude Code there.
6. **Check.** `! aiflow doctor`.

To call `aiflow` from a normal terminal, add the plugin's `bin` folder to PATH (the path is in
`claude plugin list`, the "Read from" line).

## Working

1. Open the orchestrator chat: the “Give a task” button in the panel or `aiflow chat` in the repository. The
   aiflow service runs the queue, so the chat does not have to stay open. A chat that you start yourself in a
   terminal (`claude --agent aiflow:orchestrator`) also gets the events of the queue as they come.
2. In that session: `/aiflow:intake 1) CSV export of reports 2) fix the API pagination …`
3. The monitor tells you when the plans are ready. Discuss a plan in the PR (a comment wakes the
   planner), in the planner's session (the button in the panel) or with `/aiflow:discuss <PR>`. Approval:
   the `plan-approved` label, the button in the panel, or `! aiflow approve <id>`.
4. Implementation and review go without you. Up to `review_concurrency` PRs are in review at once,
   including PRs with shared files. Merges always go one at a time and only from a branch that is not
   behind `master`: a PR whose base moved on while it was in review merges `master` in and waits for
   CI; if its changes stayed the same, there is no second review.
5. On “needs you” the orchestrator explains the cause. If the review round limit (`max_rounds`) is
   used up, write in the PR how to settle the dispute and press “Retry”: a retry gives `retry_rounds`
   more rounds (2 by default). Retry: `aiflow retry <id>`, the `retry` label, or the button in the
   panel. A retry first resumes the same session (with its context and uncommitted edits) in the same
   stage; a new session starts only if resuming fails. You can also answer the session itself (grant
   access, "all fine"): when it works again or sends a report, the monitor returns the task to its
   stage by itself.
6. Approved PRs with green CI are squash-merged into `master` by themselves. Check `master` after the
   merges; send what you find as a new batch through `/aiflow:intake`, or `git revert`.

### Goals: leave it for the night

Tell the orchestrator a result instead of a change ("a notes app with sign-in, go on until it works, I
leave it for the night"). It queues a task with `kind: goal`. A goal session (Opus) studies the project,
writes the acceptance criteria and queues a round of ordinary tasks (`aiflow enqueue --goal <id>`).
aiflow plans, implements, reviews and merges them, and **approves their plans itself**
(`goal_auto_approve`): a plan with open questions goes back to its planner to decide them. When the
round is finished, the goal session checks the base branch against the criteria and queues the next
round, until it reports the goal as reached (a notification with the final report) or needs you. At
most `goal_max_rounds` (10) rounds; Retry gives more.

While you are away, aiflow also gets the goal over obstacles: it queues a task that repairs a red base
branch without asking, allows the goal's tasks the protected paths they ask for, retries a crashed
session itself and lets the goal session decide about any other stopped task. A task gets at most two
such retries, then it waits for you. Some paths only you allow (`goal_keep_paths`: secrets, agent
settings, payments, infrastructure). Details: section 12a of
[the workflow](../../docs/aiflow-workflow.md).

### Interactive sessions

Some work is easier together: UI edits you dictate while you watch the page, a bug you look at with
the agent. Ask the orchestrator for it ("interactively, sonnet: bring up vite, I will dictate the UI
edits, a PR at the end"). It queues a task with `kind: session`: there is no planner and no plan, a
worker session (agent `aiflow:session`, model from `worker_model`) starts at once in the task worktree
(`.claude/worktrees/<id>`, created by aiflow) and does what your text says. Open it with «Open session»
in the panel and talk to it there. The session takes no `concurrency` slot.

Long-running processes — a dev server, storybook, a mock API — run through `aiflow serve`, not as a
background command of the session (a silent background command counts as hung, and an idle session is
stopped): `aiflow serve <id> -- npm run dev -- --port {port} --strictPort`. aiflow picks a free port
(5173–5299), waits until it opens, prints the URL and shows it in the panel. The service restarts a
process that exits (up to 3 times) and stops all of them when the task is finished or cancelled. Set
`dev_server` in `.aiflow/config.json` and `aiflow serve <id>` needs no command. Any session can use it,
not only an interactive one.

In an ordinary task the planner and the worker start Storybook, a dev server or a browser only to check a change of
the look, and stop it in the same turn. The browser of a session has no window: aiflow starts every session with
`PLAYWRIGHT_MCP_HEADLESS=true` for the Playwright MCP server. Codex gives its MCP servers only the variables that its
own config names: add `env = { PLAYWRIGHT_MCP_HEADLESS = "true" }` to the server there. A desktop application that a
session starts for a check does not show its windows either.

On the local panel the page of such a process opens next to the chat of the task: the «Preview» button in the
header of the console tab puts it in the place of the board, and a link in the chat to the address of a running
process opens there too (Ctrl+click opens the browser). The bar of the preview reloads the page, opens it in the
browser, moves it to a window of its own and collapses it. After a restart of the process the page comes back by
itself. An application that forbids to be shown inside another page (`X-Frame-Options`, `frame-ancestors`), or that
needs its login cookie, does not work there: open it in the browser.

How the session finishes is your call in the chat: a PR into the usual review and merge
(`ready_for_review`), a PR left open without review (`done --pr N`), tasks for the queue, or nothing.
An ordinary task with `"interactive": true` goes through the planner as usual; its worker then waits
for you after the implementation instead of going to review on its own.

### Interface design first

For a task where the look matters you can settle the interface before the plan. Ask the orchestrator
("draw the interface first"), tick “Interface design first” in the task form of the server panel, or say it
to the planner while its plan is not approved. aiflow never does it on its own.

A designer session (agent `aiflow:designer`) starts first. It makes real components with their states in the task
branch, without logic and data, and you look at them in the UI preview of the project and answer in its chat. On the
local panel the running preview opens together with the chat, next to it, until you collapse it for this task. When
you say that the design is ready, a new planner starts with a clean context, the note of the designer and the
branch; the worker then connects these components. The task takes no `concurrency` slot in this stage.

The project needs the setting `ui_preview` in `.aiflow/config.json` (in the panel: “UI preview” in the project
settings):

```json
"ui_preview": {"command": "npm run storybook -- --port {port} --exact-port", "dir": "web", "notes": "components are in web/src/ui, their stories beside them"}
```

`command` is started with `aiflow serve <id>`, the only process that `aiflow serve` runs in this stage; `dir` is a
folder of the repository (empty: its root); `notes` go to the designer. The command stays on the machine: the
server panel only knows whether the project has a preview. Without `command` there is no stage: aiflow says so, and
the task goes straight to the planner. Tasks of a goal never have it.

### External events

Other tools can send a message to the session of a task: a UI note, a failed test of a watcher, a
CI result. aiflow turns the event into an amendment of the task, so it is delivered as amendments
are: a working session gets it through the hook, an idle one is woken at once. The event names its
task by hints, in this order:

- `task` (and `project` when the id is not unique), or `branch` `ai/<id>`;
- `path`: an absolute file or folder inside the task worktree;
- `port`: a port that an `aiflow serve` process of the task listens on.

If no hint matches, the event goes to the only running interactive task (`fallback: false` turns that
off). `source` and `key` identify the event: a repeat with the same pair is not delivered. `created`
(ms, s or ISO) keeps an event older than the task away from it. The ways in:

- `aiflow notify <text> [--task ID | --path P | --port N | --branch B] [--source S --key K]`. With no
  hint, the hint is the current folder, so a script in a task worktree needs none.
- `POST http://127.0.0.1:<ui_port>/api/notify` on the service: an event as JSON, or a list. The token is
  `~/.aiflow/notify.token`, in the `X-Aiflow-Token` header or in `?token=` (for webhooks that cannot
  set headers). It allows nothing else. `?source=<adapter>` takes the body in that source's webhook format.
- Source adapters that the service runs itself: `sources` in `~/.aiflow/config.json`, by default
  `[{"type": "agentation"}]`; `[]` turns them off.

**agentation.** UI notes from [agentation](https://agentation.dev) come to the session by themselves,
as each new annotation and each of your replies in its thread. The adapter subscribes to the event
stream of the agentation server. Its address is `url` in the source, otherwise it is read from the
MCP configuration of agentation (`--port`, `--http-url` in `~/.claude.json` or `.mcp.json`), otherwise
`http://localhost:4747`. From the MCP configuration only an address of this computer counts
(`127.0.0.1`, `localhost`, `[::1]`): a server on another computer is set with `url` in the source. The adapter
does not follow redirects. The server starts with any Claude Code session that has the agentation MCP
server. Without the server, use the webhooks of the toolbar: Webhook URL in its settings (or the
`webhookUrl` prop) `http://127.0.0.1:8765/api/notify?source=agentation&token=<notify.token>`. Both ways
give the same annotation once. The task is found by the port of the page and by an absolute
`sourceFile`. The agent answers in the annotation thread (`agentation_reply`/`agentation_resolve`); it
does not need an `agentation_watch_annotations` loop, and the chat stays free.

### The service and several projects

The aiflow service runs the queues: one background process per user for all projects in
`~/.aiflow/projects.json`. It does not depend on Claude sessions: closing the orchestrator session
does not stop it. A project joins the service on `aiflow init` or `aiflow up` in its folder. The
monitor of the orchestrator session (`/aiflow:intake`, `/aiflow:resume`) starts the service if it is
not running and restarts it if it is older than the installed app; the monitor itself only relays
the events of its project to the chat.

```bash
aiflow up               # start the service and add the current project to it
aiflow up --autostart   # and start the service at login (--no-autostart turns it off)
aiflow projects         # the service's projects, its version and the panel address
aiflow forget [path]    # remove a project from the service (tasks and PRs are not touched)
aiflow down             # stop the service; background Claude sessions keep working
```

With autostart there is nothing to do after a reboot; without it, run `aiflow up` or
`/aiflow:resume` in the orchestrator session. Claude Code does not start the plugin's monitor again in
a session continued with `claude --resume`: `/aiflow:resume` then only brings the service up
(`aiflow up`), and answers to questions do not come to that session's chat by themselves; ask the
orchestrator. Autostart runs the installed app. On
Windows it is two entries at once, a value in `HKCU\…\Run` and the `aiflow service` shortcut in the
Startup folder: other programs sometimes remove the first one at sign-in. The choice is kept in
`~/.aiflow/config.json` (`"autostart"`), and every service start puts back a part that has gone.
`aiflow down` stops the service until you start it yourself: session monitors do not bring it up. The
port of the shared panel is `ui_port` in `~/.aiflow/config.json` (8765 by default, `0` for no panel), and
the interval of the queue passes is `tick_seconds` there (45 s by default, at least 10). Both are set on the
panel's Settings page, "General"; a new port moves the panel without a restart and the page follows it.

**Defaults for all projects.** `~/.aiflow/config.json` also holds the defaults of the project options
(models, review, CI, sessions, storage; not the project-only ones such as the base branch or the test
commands). `aiflow init` writes them into a new project's `.aiflow/config.json`, and an aiflow update
adds them for options the project does not have yet. A project's own values never change. Edit them on
the Settings page: "Project defaults".

The monitor resumes sessions that stopped or disappeared (reboot, closing) by itself, once in a row
(`auto_resume` in `.aiflow/config.json`, `0` turns it off); if a session stops again without
progress, the task goes to “needs you”. A session you stopped on purpose is resumed too: to keep a
task from going on, pause the queue or close the PR.

The service tells you what waits for you through desktop notifications (Windows, macOS, Linux with
`notify-send`) and in the panel: a plan is ready or updated, a question has an answer, a session waits
for an answer, a task needs you, merged, pause and its end, errors, batch done. To turn notifications
off: `desktop_notify: false` in `.aiflow/config.json`. A failure of the `after_merge` commands comes
with a sound, and it stays in the notification center when you work on that task in the panel.

On Windows a task notification has buttons: “Approve plan”, “Retry”, “Open chat”, “Open PR”. The first
three lead to an `aiflow://…` address: the service does the action itself and reports the result in
another notification, no window opens. Clicking the notification itself opens the panel, as the
installed app if there is one. The service registers the `aiflow://` address at start in the current
user's registry (`HKCU\Software\Classes\aiflow`); `aiflow app --remove` removes the entry.

By default the monitor writes to the orchestrator (and so wakes it, which costs tokens) only the answer
to your question (`kind: ask`). The orchestrator tells you about the rest when you write to it: on any
message it first looks at `aiflow status --active`. The `notify` setting in `.aiflow/config.json`: `answers`
(default); `important`: everything that waits for you, and cancelled tasks; `all`: every event;
`none`: nothing.

### A node of aiflow-server

aiflow-server shows the projects of several machines in one web panel and sends actions to them. Each
machine's service is a node: it sends the server a snapshot of its projects and runs the server's
commands. The node client runs as two threads inside the service, so queue passes never wait for the
network. The protocol is in `protocol/README.md`.

```bash
aiflow node join https://aiflow.example.com --name build-box   # prints node_id and the fingerprint
aiflow node status            # one line; --json for scripts
aiflow node leave             # delete the key and the node settings
```

The local panel does the same in Settings → “aiflow server” (address, Connect, fingerprint, Disconnect); once
joined, the server address is shown under the aiflow title.

`join` is non-interactive. It makes a P-256 key (no `openssl` needed), signs in and exits 0 when the node waits for approval (`202`) or is already approved (`409`);
otherwise it exits non-zero. Compare the fingerprint with the one the server shows, then approve the node
there. A running service picks the join up without a restart. A node the server revoked makes a new key
on the next `join`; `--new-key` makes one on purpose. `https` is required; plain `http` only for
`localhost`. TLS uses the system's default certificate check and has no switch to turn it off: for a
server with your own certificate authority, set `SSL_CERT_FILE` to its certificate for the service.

`aiflow node status --json` prints `node_id`, `origin`, `name`, `status` (`not_joined`, `pending`,
`approved`, `revoked`), `last_ok_at`, `last_error` (`{at, message}` or `null`), `last_state_at`, `seq`,
`last_pass_at`, `passes` (project passes since the service start, failed ones included) and
`service_running`. The files are in `~/.aiflow/node/` (`AIFLOW_HOME` moves `~/.aiflow`): `key.pem` (only
the user can read it), `node.json`, `status.json`, `passes.json`, `seen.json`.

What the server gets and may do:
- A snapshot of each project, as the local panel sees it, without the project path (`<project>`), the
  home folder (`~`), environment values, the test command and the worktree setup. It is sent after a
  queue pass that changed something and at least once a minute.
- Commands: pause, resume, retry, approve, undo, cancel, hold (pause a task), unhold, amend, after, a new
  task, the description, the search agent and the reviewer model of a project. Queue events name the server user (`remote: <user>`).
  Terminal windows, allowed paths, the test command and the interface language stay local.
- `"remote": false` in a project's `.aiflow/config.json` hides the project from the server.

A headless node needs only `git` and the app (`install.sh`, see “Installation”): no Claude Code, `gh` or browser.

```bash
git init webshop && cd webshop
aiflow init
aiflow node join https://aiflow.example.com --name ci-node
aiflow up --foreground
```

Without `claude` and `gh` a pass still applies pause, resume, retry and amend; the missing tool is one
error event and the pass error on the project card. Actions that need a tool (approve needs `gh`) answer
with an error.

Intervals, in seconds (the service reads them at start; tests shorten them):

| Variable | Default | Meaning |
| --- | --- | --- |
| `AIFLOW_NODE_HEARTBEAT` | 60 | A snapshot at least this often, also without changes (the server marks a node offline after 90 s without requests) |
| `AIFLOW_NODE_PENDING_RETRY` | 60 | While the node waits for approval: how often to ask for a token |
| `AIFLOW_NODE_WAIT` | 25 | Long-poll wait for commands, at most 30 |
| `AIFLOW_NODE_RETRY` | 5 | First pause after a network error; it doubles up to 60 |

### Interface language

The panel, notifications, queue events, chat widgets and command output are in English or Russian.
The language is one for the whole service: “Interface language” in the panel's “Settings”, or `lang`
(`en` or `ru`) in `~/.aiflow/config.json`; the environment variable `AIFLOW_LANG` overrides it. A new
installation starts in English; an installation from before the setting existed keeps Russian.
Texts already written (events, PR comments, task history) stay in the language they were written in.
Prompts to the models are always in English.

### The app

The app `aiflow` is one single-file binary built from `dotnet/` and published with each `<version>` release
(`MAJOR.MINOR.PATCH`; `aiflow --version` prints it). Platforms: `win-x64`, `linux-x64`, `linux-arm64`; macOS has no
build. The texts the sessions read (the planner rules, the worker instructions, the project templates) are built
into the app; it writes them to `~/.aiflow/app/<version>/` when a session needs them. A local build from `dotnet/` is
the version `0.0.0-dev`: it never asks for an update and the plugin never warns about it.

`aiflow doctor` shows the binary line (`engine: dotnet — <binary> (aiflow <version>)`). The hooks exit at once when
they have nothing to do and never fail a Claude turn.

The earlier delivery (the binary in `~/.aiflow/bin/`, the terminal command written by `aiflow app`, the Start menu
shortcut of the panel window) is removed by the installer and at every service start; `~/.aiflow/config.json`,
`projects.json` and `node/` stay.

## The panel

The service serves it: `http://127.0.0.1:8765/`. `aiflow ui --open --detach` (or `/aiflow:ui`) starts
the service if needed and opens the panel in a separate window (Edge or Chrome app mode, otherwise a
browser tab). The panel listens only on loopback, reading it requires a sign-in, and actions are also protected
by a page token.

**Sign-in.** `aiflow ui --open`, the tray, notifications and the aiflow window open the panel signed in. For another
browser run `aiflow ui`: it prints a one-time link that works for 5 minutes; open it, or paste it on the page that the
panel shows without a sign-in. A browser stays signed in for 400 days after its last visit, also after a restart of
the service or an update. A script reads the panel API with the token of `~/.aiflow/panel.token` in the header
`X-Aiflow-Token`. To sign every browser out, stop the service, delete that file and start the service again.

The panel has tabs: **Tasks**, **Usage**, **Statistics**, **Events** and **Settings**. The “Tasks” tab
carries a badge with the number of tasks that wait for you. The panel remembers the open tab, and the address shows it
(`#tasks`, `#usage`, `#stats`, `#events`, `#settings`), so a tab can be bookmarked; the arrow keys,
Home and End move between tabs. Clicking a notification opens the “Tasks” tab.

The header with the tabs stays on top while you scroll.

The **Tasks** tab:

- **Waiting for you**: tasks of all projects that need your decision. A “needs you” item has the cause
  and a “What to do” line. Buttons: approve the plan, retry, open the session. By default (`session_open: panel`)
  the session opens as a tab of the panel's console in the right column; “In an external terminal” in
  the task's “⋯” menu opens the same chat in a terminal (in Windows Terminal, as a tab of the shared
  `aiflow` window with the task name in the title). When a task needs permission to change protected paths (it says so in “needs you”, or
  its plan asks for `aiflow allow-path <id> <glob>`), the item has an **“Allow paths…”** button. While
  the service is busy with a pass, the permission is queued as a command and applied right after the
  pass; until then the task shows as busy and its buttons are disabled.
- **Projects.** Each has its own pause and a “Give a task” button. The button opens the chat with the
  project's coordinator in a console tab named after the project; if there is no coordinator, it
  starts one.
- **The task board by stage**, in each project:
  - The “Merge” step: the reviewer approved the PR, and it waits for green CI and the merge into the
    base branch.
  - The last step is “Done”. Every finished task stands on it, including an answered question and a
    task done without a PR.
  - Steps a task skipped are drawn as a pale dashed line. Three or more passed steps fold into one
    brick; a click unfolds it.
  - A task that starts after another one has an “after …” chip with that task; a task that others wait
    for has a “holds N” chip. A click on a chip highlights the related tasks. A task with a PR shows
    a CI chip (passed, running or failed checks).
  - The actions of a task are in its “⋯” menu: Reviewer, In an external terminal, Allow paths…, After…,
    Add files…, Amend…, Pause / Resume and Cancel. Questions that used to be browser prompts (amend, add files,
    after, cancel, remove a project) open as panel dialogs.
  - When the service stops answering, a banner shows the time of the last data and a “Retry now”
    button.
  - Under the task name: when it was created and when it last changed. The same dates are in the
    “created” and “updated” columns of `aiflow status`.
  - Hover over a step of a task on the board: the tooltip says how long the task spent on that step
    (and how much of it waiting for you) and how many model cycles ran there, for the planner, the
    worker, the reviewer and subagents. A cycle is one model call with the whole session context and
    its answer (text or tool calls); session time is cycles times the model's answer time plus the
    tools' work. The task's total cycles are in the tooltip of its tokens and in the “cycles” column of
    `aiflow status`; per model in the “Token usage” table; the median per role in the statistics.
  - A task that waits for you (approve the plan, answer the planner's questions, settle “needs you”)
    says “waiting for you: …” in its row, the same as in “Waiting for you” at the top of the page.
  - A task in review says what the review is doing: waiting for CI to start; waiting for CI and how
    many checks passed; the opencode reviewer is working (what it reads or runs, which step, how many
    tokens, how many CI checks passed meanwhile); the reviewer answered and CI is still running;
    merging; the worker is fixing the code.
  - Clicking the task name opens its session; “Reviewer” in the menu opens the reviewer's session, which you
    can only read. “Cancel” stops the task's sessions and closes the PR.
  - A session of the task (the planner, the worker, earlier attempts) opens in a console tab of the
    panel from the step brick (it shows ×N when the step has several sessions) or from the “All steps”
    window. A tab is the chat of the session (a terminal for a CLI that you added yourself); the picker in
    its header switches between the sessions of the task.
  - The arrow next to a project's name collapses the project to its header line: the board is hidden,
    the line shows how many tasks are in progress and how many wait for you. The panel remembers it.
The **Usage** tab:

- **Token usage** by project, task and model: input, output, cache reads and writes, together with
  subagents and the opencode reviewer (opencode reports its usage and price itself). A project has a
  total and a price estimate at API rates; a project in the table collapses to one row. Your own rates:
  `prices` in `~/.aiflow/config.json`.
The **Statistics** tab:

- **Charts by day** for the last 7, 30 or 90 days, for all projects or one:
  - cost in dollars per day, stacked by role (planner, designer, worker, reviewer, coordinator);
  - tokens per day by the same roles;
  - tokens per task: the average tokens of the tasks finished that day, by role (planner, designer, worker, reviewer);
  - tasks per day: created, finished, cancelled.

  Above the charts are the period's totals; hovering over a day shows every series for it; “Table by
  day” under the charts has the same numbers. Usage is taken from the sessions' transcripts by the
  time of each message (subagents included, a message copied into a resumed session counts once);
  the reviewer's usage and price come from its opencode runs. Days are in local time. Questions and
  discussions are not counted as tasks. The data: `GET /api/daily?days=N&project=<key>`.
- **Summary for 30 days**: see [Statistics](#statistics).

The **Events** tab: the queue's event feed.

The **Settings** tab:
  - **General**: interface language for the whole service, the panel port and the poll interval.
  - **Version and updates**, **aiflow server**, **Session console** and **Limits**: the app version and update
    channel, the connection to a hub, the console, and the limit settings, with the thresholds for
    [your permission](#your-permission-at-a-limit).
  - **Project defaults**: the same settings as a project's, for new projects.
  - **Tools** (local panel only): the agent CLIs of this computer — Claude Code, opencode, Codex, Qwen Code,
    Antigravity CLI, Cursor CLI and CLIs you add (a name, a run command with `{prompt}`, an optional models command,
    and for the session roles a continuation command with `{session}` and `{prompt}` plus the regular expression
    whose first group finds the session id in the output). Each row
    shows the state (connected, sign-in needed, not installed, error, off), the version, the path, the sign-in and
    the models, with the actions for that state: sign in (opens a terminal), copy the install command, check again,
    refresh the models, enable or disable. A CLI that roles run cannot be disabled. The rows of Claude Code, Codex,
    Qwen Code and opencode also show the aiflow plugin: not installed (Claude Code: the command to copy;
    the others: «Установить»), or its version with «Обновить плагин», and «устарел» when it is older than the app.
    The choice is kept in `tools` of `~/.aiflow/config.json`; on the first start
    the panel asks once which found CLIs to enable (`tools_setup`).
- **Project settings** (the gear of a project): who searches the code in task sessions, `explorer` in
  `.aiflow/config.json` (`aiflow`: the `aiflow:explorer` subagent; `project`: the project's own agents and
  rules, then aiflow tells the session nothing about search, so as not to argue with the project's
  `CLAUDE.md`); and the tool, model and effort of each role, the reviewer included: `reviewer_tool` and
  `reviewer_model` in `.aiflow/config.json` (for opencode the model is picked from the `opencode models`
  list or typed as `provider/model`). They apply from the next review round.

## Statistics

```bash
aiflow stats             # tasks created in the last 30 days
aiflow stats --days 0    # all time
aiflow stats --json
```

The command and the summary on the panel's “Statistics” tab show per project:

- how many tasks went to “needs you” and why (tool failure, protected paths, CI, review round limit
  and others);
- how many review rounds it took to approve;
- time from queueing to done and the median time in each stage;
- the price of a finished task at API rates.

Questions and discussions (`kind: ask`, `discuss`) are not counted. The reason a task went to a human
is written as a code into the task history (`history[].code` in `.aiflow/<id>/task.json`). Records made
before version 0.2.107 have no code: it is derived from the reason text.

## Search in past work

```bash
aiflow search csv export                 # tasks of this project that have both words
aiflow search '"export limit"' --days 30 # an exact phrase, only messages of the last 30 days
aiflow search csv export --all           # every project; --project NAME: one of them
aiflow search --around <ref>             # the messages around a hit
```

The project coordinator uses it for questions such as "when did we do the export" or "what did we decide about
it": ask in the chat. The command finds tasks by the words of their title, text, amendments and last report, and
of the messages in their chats and in the coordinator chats. It prints the link of each task, its state, dates
and PR, and dated snippets. All the words must occur in the task, not in one message; other endings match, `ё`
is `е`. With few full matches the tasks with only some of the words follow, marked as partial.

The service keeps the index in `~/.aiflow/search.db`, on this machine only; the search calls no model and no
network. The first fill can take some minutes, and the output says how much is left. The text of a chat stays in the index after its session is
removed (`session_keep_days`), until the project leaves the service (`aiflow forget`). Tool calls and the chats
of the reviewer are not in it.

## The panel as an app

The panel installs as a separate app (PWA) from Edge or Chrome:

```bash
aiflow app
```

Once, from any folder. The command turns on the service autostart at login (the installer already did it on
Windows) and opens the panel in a browser tab. In the panel press **“Install app”** (the button at the top right; the install icon in the
address bar does the same). The app is signed in together with the browser it was installed from. If its window asks
for a sign-in, run `aiflow ui` and paste the link there. After that:

- **aiflow** is in the Start menu and the app list, with its own window and taskbar icon;
- the icon shows the number of tasks waiting for you;
- if the service is stopped, the window says so and opens the panel by itself when the service answers.

On Windows there is also a service icon next to the clock. Blue: everything goes by itself; orange with
a number: that many tasks wait for you. A click opens the app. The right-click menu has the tasks that
wait for you (a click opens the task's chat), the coordinator chat of each project, and “Stop aiflow”:
it asks first, then stops the service, and the icon goes away with it.

A right click on the taskbar button of the aiflow window lists up to eight projects, those you open most often
first: a click opens the project's coordinator chat. “Add project” is below them. Both work with the window closed
or the service stopped: it is started first. A project that you remove from the list comes back when you open it again.

A task's chat opens in the aiflow window from the panel, a notification or the icon menu; with
`"session_open": "terminal"` in `~/.aiflow/config.json`, in an external terminal. To turn
autostart off: `aiflow app --remove`; the panel app itself is removed in its window (the “…” menu) or in
Windows settings. No icon next to the clock: `"tray": false` in `~/.aiflow/config.json`.

## Linked tasks and several repositories

A task can be put after another one. Its planner starts when that one goes to review, reads its PR and
writes the plan on it; the work (a worker, a goal, a task without a plan, an interactive session)
starts when that one is merged, from the updated main branch, and gets its result (title, PR, summary).
While the dependency is not merged, the planner does not do the task itself: it writes a plan or hands
the task to a worker that waits for the merge. For example, a README update after a feature.

```bash
aiflow after readme-update tag-colors           # after a task of this project
aiflow after app-icons shared-lib/icon-set   # after a task of another project
aiflow after readme-update tag-colors --remove  # remove the link
```

“After…” in the “⋯” menu of a task in the panel does the same, and so does the coordinator if you write
"after such-and-such".

A task of another project counts as done when it is merged and the workflows on its merge commit have
finished: that is usually where a package is published. The planner of the dependent task still starts
when that task goes to review; the work waits for the publish. If a workflow fails, the dependent task goes
to “Waiting for you”. To wait only for the merge: `"wait_workflows": false` in `.aiflow/config.json` of
the project that publishes the package.

There is one service for all projects (`aiflow projects`), and the planner knows the neighbours: the
folder name and the “About the project” line from the panel settings. If work is needed in another
repository, it queues a task there itself (`aiflow enqueue --project <name> --then <own task>`) and
plans its own part; the worker starts after the publication. By hand the same way:
`aiflow enqueue --project shared-lib` from any project of the service.

## In the Claude chat

`aiflow mcp` is a read-only MCP server: the tools `aiflow_tasks` (the task board, all
projects or one) and `aiflow_usage` (token usage by day and model) with a built-in interface (MCP
Apps) drawn right in the Claude app chat. `aiflow mcp install --harness claude-desktop` adds the entry
`mcpServers.aiflow` to every `claude_desktop_config.json` it finds (the regular install and the Microsoft Store
one on Windows, `~/.config/Claude` on Linux) and keeps the rest of the file; a second run changes nothing. When
no config file exists yet, it lists the searched paths: open the app's Settings → Developer → Edit Config once and
run it again. Restart the app right away after it: a running app overwrites the file when it saves its own
settings. `aiflow mcp --config` only prints the entry, for an edit by hand. The same interface without the app:
`http://127.0.0.1:8765/app-preview?view=tasks` and `?view=usage`, in a browser that is signed in to the panel.

In Claude Code the plugin declares the server itself: `aiflow mcp install --harness claude-code` then says so and
changes nothing. Without the plugin it runs `claude mcp add --scope user aiflow -- …`.

### Other agent CLIs

For your own work in Codex, Gemini CLI, Qwen Code and opencode aiflow has a plugin too (the aiflow sessions on
these CLIs do not need it: they get the instructions, hooks and MCP at each start). The sources are in
`plugins/aiflow/cli/<cli>/` with the shared `skills/` and the guide `cli/AIFLOW.md`; the app carries them and
`aiflow plugin install --harness <cli>` writes the package of that CLI into `~/.aiflow/plugins/<cli>/` (with the
stamp `aiflow-version`), then installs it with the CLI's own command:

| CLI | What is installed | How |
| --- | --- | --- |
| Codex | skills, the MCP server, hooks (inbox, prompt, search-guard, session-end), `AIFLOW.md` | the local marketplace `aiflow-local`: `codex plugin marketplace add`, then `codex plugin add aiflow@aiflow-local`. Codex runs the plugin hooks only after you trust them in Codex |
| Gemini CLI | extension: skills, the MCP server, hooks, `AIFLOW.md` as its context file | `gemini extensions install <folder> --consent`; an update: `gemini extensions update aiflow` |
| Qwen Code | the same extension in the Qwen format | `qwen extensions install <folder>`; an update: `qwen extensions update aiflow` |
| opencode | skills, the MCP server, the agent `aiflow` (its prompt is `AIFLOW.md`); no hooks: opencode hooks need a JS plugin | entries in the global config: `OPENCODE_CONFIG`, else `~/.config/opencode/opencode.json` (`mcp.aiflow`, `agent.aiflow`, `skills.paths`). A config with comments is not edited: the command prints the entries to add by hand |

Limits: the hooks of Gemini CLI and Qwen Code are installed but do nothing until aiflow learns the hook format of
these CLIs. In an aiflow session on a CLI with the plugin the plugin hooks step aside (`--plugin` with
`AIFLOW_SESSION` set), so no prompt or inbox line comes twice; the MCP server may then run twice, which is harmless.
The installed version is shown in “Tools”; after an app update the row says «устарел» until «Обновить плагин».

### In Claude Desktop

`aiflow init` adds two configurations for the Browser pane of the Code tab to `.claude/launch.json`:
`aiflow` attaches to the service's panel, and `aiflow (start the service)` runs the service in the
foreground. Open a session in the repository folder, pick the configuration in the server list of the
session's pane (or open the Browser pane: Ctrl+Shift+B / Cmd+Shift+B) and pin the pane next to the chat.
The second configuration contains your machine's paths: after a plugin update run `aiflow init` again,
and better not commit this file to a shared repository. If `launch.json` has comments, init does not
touch it: add the entries by hand, copying them from `aiflow init` in a clean repository.

To stop the service together with the panel: `aiflow down` (continue: `aiflow up`). Pausing the queue
(`aiflow pause` or the button in the panel) does not touch running sessions, it only keeps new ones
from starting. A running turn is stopped with the stop button of the session's chat; `aiflow cancel <id>` stops
all sessions of a task.

Every session of Claude Code runs in the program `aiflow-holder`. The panel and
`aiflow session-events <session id> --chat` in a terminal write to it. To continue a conversation in Claude Code
itself, run `claude --resume <uuid>` in its folder, but only when the session is closed (the last line of its log is
“closed”): two programs that write to one conversation spoil it. Sessions that an older aiflow started in the
background go on in the holder at their next turn, with the same conversation.

Status line in Claude Code (`~/.claude/settings.json`):

```json
{ "statusLine": { "type": "command", "command": "aiflow statusline" } }
```

## Commands

| Command | Purpose |
| --- | --- |
| `aiflow init` / `doctor` | Prepare the repository / check the environment; `doctor` also names settings left at defaults of earlier versions |
| `aiflow status [--active] [--json]` | Queue state; `--active`: only the unfinished tasks, with their links |
| `aiflow stats [--days N] [--json]` | Statistics: why tasks went to a human, review rounds, time by stage, price |
| `aiflow search <words…> [--project NAME\|--all] [--task ID] [--days N] [--limit N] [--json]` / `--around REF` | Find past work by the words of the tasks and their chats (section “Search in past work”) |
| `aiflow approve <id>` | Approve a plan |
| `aiflow retry <id>` | Retry a task in `needs_human` |
| `aiflow allow-path <id> <glob>…` | Allow a task to change protected paths (a human only; a task in “needs you” continues) |
| `aiflow notify <text> [--task/--path/--port/--branch] [--source S --key K]` | An external event to the session of the task that the hints find (section “External events”) |
| `aiflow amend <id> <text>` / `--file F` | Amend a running task: its current session gets the change (planner or worker, even mid-work, through a hook); in the panel: “Amend”. A normal PR comment after implementation starts works the same way |
| `aiflow attach <id> <files…> [--note T]` | Attach files to a running task: copies go to `.aiflow/<id>/files`, and the task's session gets their full paths as an amendment. In the panel: “Add files…” in the task menu. The files are deleted `files_keep_days` (30) days after the task ends |
| `aiflow model <id> [--planner M] [--designer M] [--worker M] [--planner-effort E] [--designer-effort E] [--worker-effort E]` | Set the model and effort of a task (`fable`, `opus`, `sonnet`, `haiku` or a full id; `default`: as in the project). The orchestrator does it itself when you name a model: "let fable make the plan" |
| `aiflow cancel <id>… [--keep-pr]` | Cancel tasks at any stage: stop their sessions, close the PR (the branch stays); in the panel: “Cancel”. `<project>/<id>` for a task of another project |
| `aiflow serve <id> [--name N] [--port P] [-- <command>]` / `--list` / `--stop` | A long-running process of a task (dev server): started apart from the session, kept by the service, stopped when the task is finished; `{port}` in the command is a free port |
| `aiflow after <id> <other> [--remove]` | Start a task after another one (`<project>/<id>` for another project, in either argument) |
| `aiflow pause [reason]` / `resume` | Pause the queue / resume it |
| `aiflow resume --red` | Continue review and merge though the base branch is red |
| `aiflow fix-base` | Add a task that fixes the red base branch |
| `aiflow hold <id> [--reason R]` / `unhold <id>` | Pause one task / resume it; in the panel: “Pause” / “Resume”. The queue does not start or wake its sessions and does not take its reports and reviews; a running session turn finishes. The task keeps no concurrency slot |
| `aiflow up [--open] [--autostart\|--no-autostart]` | Start the service, add the current project to it |
| `aiflow down [--no-autostart]` / `aiflow stop` | Stop the service and the panel |
| `aiflow projects` / `forget [path]` | The service's projects / remove a project |
| `aiflow app [--remove]` | Autostart and the installable panel app |
| `aiflow update [--check] [--harness NAME]…` | The newest app release: `--check` only names it; without it Windows installs it (the app restarts), Linux prints the `install.sh` command. Each `--harness` then updates the plugin there, also when the app is already the latest |
| `aiflow plugin update --harness NAME` | Update the aiflow plugin in a harness: `claude-code` (the marketplace it came from, then the plugin), or `codex`, `gemini`, `qwen`, `opencode` (the app writes the new version, the CLI installs it). Open sessions keep the old hooks until they are restarted |
| `aiflow plugin install --harness NAME` | Install the aiflow plugin in `codex`, `gemini`, `qwen` or `opencode` (section “Other agent CLIs”); `claude-code` and `claude-desktop` are refused with what to use instead |
| `aiflow mcp install --harness NAME` | Add the MCP server to a harness: `claude-desktop` (its config files), `claude-code` or `opencode` (`mcp.aiflow` of its config); `codex`, `gemini`, `qwen` are refused: their MCP comes with the plugin |
| `aiflow --version` | The app version |
| `aiflow ui [--open] [--detach]` | Print the panel address and a one-time sign-in link, or open the panel (as an app window with `--open`) |
| `aiflow chat` | Chat with the project's coordinator in this terminal; the tab is named after the project and is not renamed |
| `aiflow tick` | One queue pass by hand |
| `aiflow node join <origin> [--name N] [--new-key]` / `status [--json]` / `leave` | Make the service a node of aiflow-server (section “A node of aiflow-server”) |
| `aiflow enqueue` | Queue tasks (JSON from stdin; used by intake) |
| `aiflow report`, `review`, `reply` | Commands for the agents |

## How it works

Task states: `new → planning → plan_check → plan_review → approved → in_progress → ready → in_review →
merged`, plus `designing` before the planner (section “Interface design first”), `needs_human` and `cancelled` (`plan_check`: the reviewer checks the plan; `approved`:
the plan is approved and the task waits for a worker slot). Every transition is a verifiable signal: a
session report (`aiflow report`), a PR label, the session state in the records of the holder, the PR
status. `concurrency` limits planning and implementation sessions; review goes on top of the limit, up
to `review_concurrency` PRs at once. Goals and the tasks without a goal share the limit: a free slot
goes to the one that holds the fewest, so a long goal does not keep the other tasks waiting. PRs with shared files are reviewed at the same time too: the one
that merges second merges the base branch in, like any PR whose base moved on during its review, and
on a conflict or changed neighbouring lines it gets one more review round. To review such PRs one at a
time (the second waits until the first is merged), set `"review_shared_files": "in_turn"`. Pause
reasons are independent, and a pause stops not only new sessions but also merges.

A red `master` after a merge is not a pause: tasks are planned and written as usual, only review and
merge wait. A broken base branch does not get in the way of writing code (before review the task
branch takes the fresh `master` anyway), but merging on top of it is not allowed. Review and merge
continue by themselves when the `master` build turns green; “Resume queue” and `aiflow resume` do not
affect this. A worker started meanwhile is told that another task fixes the base branch's failing
tests.

What aiflow does then is the `base_fix` setting in `.aiflow/config.json` (`ask` by default):

1. It reruns the failed build jobs (`gh run rerun --failed`): a flaky test usually passes the second
   time, and that costs no tokens. How many times: `base_fix_reruns` (1 by default; `0`: no rerun).
2. If the jobs fail again, it asks you in a loud notification. You answer with a button in the
   notification or in the panel, or with a command:
   - “Add a fix task” (`aiflow fix-base`): aiflow queues a `fix-base-<commit>` task. Its text has the
     build address, the failed part of the log and the tasks merged last. It has no plan; the worker
     starts at once. The red branch does not hold this task's review and merge. A manual pause and
     the usage limit stop it too.
   - “Continue review and merge” (`aiflow resume --red`): review and merge go on though the branch
     is red. Use it when the PR of another task already has the fix, or when the build fails for a
     reason outside the code. The decision is for this red commit: if the next commit turns red, the
     pause returns.
3. After the fix is merged, the `master` build turns green, and the other PRs go to review. A new red
   commit starts it all over.

When GitHub itself failed, the code is not at fault: if every failed job has a network error in the log
of its failed step (`Failed to connect to github.com port 443`, `Could not resolve host`, a timeout and
the like), aiflow adds no task and asks nothing. It reruns the failed jobs every
`base_infra_rerun_minutes` minutes (30 by default, at least 5) with no limit, until the build passes;
review and merge wait meanwhile. The panel shows the cause, the number of reruns and the time of the next
one. The reruns are not counted in the limit of jobs without a runner. If a rerun fails for another
reason, the usual way goes on. `aiflow resume --red` stops the loop.

`base_fix: auto`: aiflow does not ask and queues the fix task itself after the rerun. If you cancel
that task while the branch is still red, the two buttons and the two commands are there as well.
While a goal is at work, `ask` works the same way: nobody is there to answer. After three fix tasks
without a green build aiflow asks you again.

Next to the queue the panel shows what is going on. While the rerun is running: “Review and merge
wait: rerunning the master build”, the failed test (“failed test CycleTests.Two_concurrent_…
(TimeoutException)”) and a link to the build. After that: “master is red”, which task is fixing it,
and a link to the failed build. If the fix task needs you, it appears in “Waiting for you” like any
other. `base_fix: off`: aiflow reruns nothing and asks nothing; the buttons and the commands work.

Plan review. The code reviewer checks the code against the plan and does not argue with the plan's
decisions, so a code review does not catch a mistake in the plan itself. Before you see the plan, the
same opencode reviewer (a different model from the planner's) checks it: do the named files and
functions exist, are the acceptance criteria covered, are all the places listed where a changed
interface is used, does the plan do what was asked, are the project's rules followed. It writes its
findings as a PR comment. The planner answers them once, fixing the plan or disagreeing, and only then
does the “plan ready” notification come, with the review's outcome. The review is advisory: the plan
reaches you in any case, including when the reviewer did not start or the planner did not answer
within `plan_check_wait_minutes`. Later changes to the plan (your answers, comments, amendments) are
not reviewed again: the plan waits for your approval. Settings in `.aiflow/config.json`: `plan_check`:
`advisory` (default) or `off`; `plan_check_rounds`: how many times the reviewer looks at the plan (1 by
default). Your own plan reviewer instructions: `.opencode/aiflow-plan-reviewer.md` on the base branch (the default is the
plugin's `templates/plan-reviewer.md`).

The planner's questions. A decision only you can make (product behaviour, task boundaries) the planner
does not make itself: it writes it into the “Open questions” section of the plan with the options and
its recommendation. While the section has items, the plan cannot be approved: the panel shows the
questions and an “Answer” button instead of “Approve plan”, `aiflow approve` refuses with the list of
questions, and the queue removes a `plan-approved` label set on GitHub and says why. Answer in the PR
or in the task chat; "decide yourself" is an answer too. The planner writes the decisions into the
plan, removes the questions, and the plan can be approved.

An amendment that is not in the plan yet. If you amend a task while the planner writes or reworks the
plan, the amendment can reach it after the “plan ready” report. Such a plan does not count as ready:
no notification with “Approve plan” comes, the panel says “the planner is adding amendment No. N to the
plan”, and an approval (button, `aiflow approve`, label on GitHub) is not accepted. “Plan ready” comes
when the planner reports with the amendment in the plan.

Tasks in different repositories. A task can wait for a task of a neighbouring project of the service:
in `depends_on` it is written as `<project>/<id>` (`aiflow after <id> <project>/<id>` for a task
already queued). If `depends_on` names a bare id that is not in the task's project, aiflow looks for it
in the neighbours (first in the project the command was called from) and records the dependency as
`<project>/<id>` itself. The planning of the task starts when that one goes to review, the work when it
is merged and its publishing workflows passed.

Code search in a task session. A question like "where is X declared, who calls it" is not for `grep`:
its output stays in the main session's context, and a text match confuses things with the same name.
The worker's instructions split such questions: before the first edit, everything that needs finding
in one message with parallel calls of the search subagent (`explorer`); one symbol in the middle of the
work, the LSP tool in the session itself (one call, a few exact lines); a bigger question, the
subagent again. Sessions still often search themselves, so a hook reminds them of the rule: after a
search for a symbol (class, method, function name) across a folder or the whole tree (`git grep`,
`grep -r`, `rg`, the Grep tool), a reminder of what to use next time is added to the command's output.
The command still runs: refusing it would cost a model cycle for a call that is already written. Not
affected: subagents, reading files, searching named files (`git grep X -- path/file`), searching for a
string (a message, a route, a settings key), logs, output filters, and any session that is not from the
aiflow queue. The `search_guard` setting in `.aiflow/config.json`: `note`: the reminder (default);
`deny`: the command is refused; `off`: the hook is silent.

Tests. By default a session runs the project's tests itself, on this computer. When that gets in the way
(the tests open browser windows, need Linux, or need services), set `test_command` in
`.aiflow/config.json` or in the panel settings: the command that runs the tests elsewhere, for example
in a container, with `{args}` where the session puts the test runner's arguments (a test project, a
filter); without `{args}` they go at the end. Example:
`MSYS_NO_PATHCONV=1 docker run --rm -v "$(pwd -W):/src:ro" project-tests {args}`. The sessions of a
task get the command in their first message, and the same hook refuses a test runner run directly
(`dotnet test`, `pytest`, `python -m pytest`, `npm test`, `npm run test…`, `vitest`, `jest`, `go test`,
`cargo test`, `gradle test` and the like), in the task's subagents too. The build, the linter and the
type check run as usual. Sessions that are not from the aiflow queue are not affected. A `test_command`
that itself runs a test runner on this computer (`dotnet test Server.sln {args}`) only tells the sessions
which command to use: the hook then refuses nothing, or it would refuse that command too.

Worktrees. Every task works in its own copy of the repository, `.claude/worktrees/<id>`. aiflow fetches
the base branch right before it creates the copy, so a task starts from what origin has now. The base
branch in your main checkout is moved forward at the same moment (fast-forward only), when it is checked
out, has no uncommitted changes and no commits of its own; otherwise your folder stays as it is and the
log says why. With its
build output and `node_modules` a copy takes gigabytes. An hour after a task ends (merged, done or
cancelled), when none of its sessions is working or waits for your answer and no review is running, aiflow removes the copy in
a background process, one at a time per project. The `ai/<id>` branch stays. Uncommitted work (and new
files, except ignored ones) goes to `git stash` with the message "aiflow: <id>: uncommitted changes
from the worktree before it was removed". If the stash cannot
save everything (changes inside a submodule, a repository nested in the copy), the copy stays. The session's
conversation stays: “Open chat” in the panel continues it with `claude --resume <id>` from the
repository root. How long to wait: `worktree_keep_hours` in `.aiflow/config.json` (`0`: at once; below
zero: never remove). If the copy's files are held by another program, the removal is retried after
half an hour and an hour; after the third failure the panel says that the copy must be removed by hand.

Usage limit (5-hour and weekly). A session that hits the limit ends its turn with the error "You've
hit your session limit · resets 1:50pm". aiflow recognizes it in the session journal, pauses the
queue until the reset time from that message (plus a couple of minutes) and remembers which sessions
stopped. Such a session counts neither as a question to you nor as a turn without a report. When the
pause ends (or you press “Resume queue”), aiflow wakes every stopped session and asks it to continue
where it left off. If the reset time cannot be read, the pause lasts `rate_limit_pause_minutes`; if the
limit has not reset yet, the session stops again and the pause is extended.

<a id="your-permission-at-a-limit"></a>
Your permission at a limit. You can stop the work before a limit is used up: Settings → Limits →
“Wait for permission from” sets a percent for each window of a subscription: Claude (5 hours, week),
opencode Go (5 hours, week, month) and Codex (5 hours, week). All thresholds are off by default. When the
use reaches the threshold:

- No task of any project on this computer starts a new agent turn on that subscription. A turn or a
  review round that already runs finishes, so the real use goes somewhat above the threshold.
- Tasks whose next step runs on another subscription go on, and so does a merge that needs no agent.
  opencode without a named model counts as opencode Go when its key is set.
- You get one notification. The panel shows the subscription above the limits, the waiting tasks say
  “waits for your permission”, and `aiflow status` lists them.
- Press “Allow the work” in the panel: every waiting step starts once, in the next pass. The permission is
  valid until the reset of the windows that you allowed; the next window can stop the work again.

The reset of the window, a restart of the service, `aiflow resume` and “Resume queue” do not end this wait;
switching the threshold off does. What you write in a chat yourself is always sent. The setting is
`limits_approval` in `~/.aiflow/config.json` (whole percents from 1 to 99):

```json
{ "limits_approval": { "claude": { "five_hour": 80, "week": 60 }, "opencode": { "month": 90 }, "codex": { "week": 85 } } }
```

The use of Codex comes from Codex itself: while it is enabled in Settings → Tools, aiflow asks the installed
Codex once in 5 minutes and also takes what the Codex sessions report. aiflow does not read or keep the login
of Codex. A plan can have only one of the two windows; then only that one is shown. With an API key
there are no subscription limits: the panel says so, nothing is held, and a wait that began on a subscription ends.

Splitting into several PRs. If a task is too big for one PR (more than about 1500 lines of diff, or
several independent parts), the planner says so in the plan and proposes parts. You decide: answer
"split" or "keep one PR" in the PR or in the task chat. When split, the task stays the first part,
with the same id, branch and PR; the plan in it narrows to that part, and the task title changes to
the part's title. The planner queues the other parts itself (`aiflow enqueue --split-of <id>`): into
each it carries the decisions of the original plan that concern it, and into `depends_on` the parts
after whose merge it starts. Each part has its own plan and PR; the design (`ui`, a link to a design artifact) and the model choice
pass to it from the original task.

Review is fail-closed: an unknown finding severity counts as blocking, a truncated diff without the
reviewer's confirmation blocks, changes to protected paths are blocked without calling the model. Red
CI goes back to the worker without a review and does not use up a round (at most `max_ci_fixes` times
in a row). The reviewer reads the PR while CI runs, not after it: the build and reading the diff take
5–10 minutes each, and in sequence a round would take twice as long. The reviewer's answer is
published only if CI is green; if the build failed, the reviewer is stopped, its answer is thrown away
(the run is paid for), and the worker gets `ci_failed` as before. To make the reviewer wait for CI to
finish, set `"review_during_ci": false`.

Rounds after the first go in the reviewer's session of the previous round (opencode, Claude Code, Qwen Code): the reviewer has already read
the plan, the diff and the code around the changes, so it gets only what changed since its previous
round (`git diff <previous commit> <new>`), the worker's replies and the open threads. On a real PR the
second round took 2 minutes and 7 steps this way, instead of 10 minutes and 52 steps in a new session,
with the same blocking finding. If the session cannot be continued (it is gone, the previous round ran
without the model, the commit is not in the worktree), the round goes in a new session with the full
assignment. The price: the look at the PR after the first round is not independent, since the reviewer
remembers its conclusions. To have every round read the PR from scratch, set
`"reviewer_session": "fresh"`.

No CI checks while workflows exist is an error, not "passed"; a job skipped by an `if` condition does
not count as a check. Do not skip jobs on draft PRs this way: the worker pushes and immediately takes
the PR out of draft, and the "draft" build can cancel the real one (see the comment in the `ci.yml`
template). When no check appears within `ci_appear_minutes`, the review pushes one empty commit on top of
the PR head through the GitHub API (GitHub sometimes loses the PR event, in an outage for good) and waits
once more. If there is still nothing and githubstatus.com reports an outage of Actions, Webhooks or Pull
Requests, review and merge pause (`github_outage`) instead of handing the task to you; the pause lifts
when GitHub recovers, and tasks that went to you without CI before that are retried. For a task without a plan, the contract for the reviewer is its text and the planner's
instructions. Session reports are verified: the PR must come from the `ai/<id>` branch.

Findings in the PR. A finding on a diff line is an inline comment with its own thread: the worker
answers in it ("fixed: …" or "disagree: …"), the reviewer answers "Accepted: …" in the next round and
resolves the thread, or "Not accepted: …". GitHub does not attach a finding to a line that is not in
the diff; if the file is in the PR, aiflow attaches it to the whole file: the thread is the same, and
the line number is in the text. Only findings on files that are not in the PR, and protected path
violations, stay as a list in the review text.

A reviewer answer in the wrong form. If the reviewer worked but ended its turn without an answer (for
example on a refused tool call) or answered with something other than one JSON object, aiflow does not
start the review over: it asks the same opencode session to send the answer in the right form, since
everything it read is already in its context. An answer that differs only in key names (`findings`
instead of `comments`, `issue` instead of `text`) is accepted as is. An answer without a list of
findings does not count as an approval.

The planner's estimate picks the worker's model (`worker_model` and `worker_effort` in
`.aiflow/config.json`: a dict by level or one string for all tasks):

| Estimate | When | Default |
| --- | --- | --- |
| `trivial` | an easy task without a plan: a mechanical edit by the planner's exact instructions | Haiku, effort `high` |
| `simple` | a simple task without a plan, or a plan that leaves only routine work | Sonnet, effort `medium` |
| `complex` | a plan whose implementation is hard in itself or large (more than about 600 changed lines) | Opus, effort `worker_opus_effort` (`medium`) |

The model of a single task: `aiflow model <id> --worker M`.

The context window of a single task: `aiflow model <id> --worker-context 200k` (also `--planner-context`, `--designer-context`), or the
task fields `planner_context`, `designer_context` and `worker_context`; it wins over the project settings of the same names. The value
is a number of tokens from 100000 to 1000000, also with `k` or `m`. It is the size at which the session compacts its
context, and Claude Code caps it at the model's own window: `1M` needs a model with a 1M window (for Opus 4.6 and
Sonnet 4.6 the name with `[1m]`). opencode does not use it.

Each role also has a tool key: `planner_tool`, `designer_tool`, `worker_tool`, `discuss_tool`, `ask_tool`, `coordinator_tool`,
`goal_tool` (all `claude`) and `reviewer_tool` (`opencode`), next to `<role>_model` and `<role>_effort`
(`reviewer_effort` is new; `""` is the tool's default). The planner has two rows: `planner_tool`, `planner_model`
and `planner_effort` are dicts `{complex, simple}`. `.complex` drives the first planner turn, `.simple` the later
turns of a task already assessed `trivial` or `simple`; an old scalar value applies to both. A save is refused
for an unknown or not connected tool, or an effort the tool does not have. `worker_opus_effort` applies only when
the worker's tool is `claude`.

`planner_cache_ttl`, `worker_cache_ttl` and `reviewer_cache_ttl` set how long Claude Code keeps the prompt cache of the
role: `"5m"`, `"1h"` or `""` (the default: as Claude Code decides, one hour on a subscription). A five-minute cache
write costs less than a one-hour one, but after a longer pause the whole context is written again. aiflow gives the value
to each start of the session as `CLAUDE_CODE_PROMPT_CACHE_TTL`; `reviewer_cache_ttl` applies to PR review rounds and to
the plan check. Goals, discussions, questions, interactive sessions, the designer, the coordinators and other CLIs have
no such setting. `FORCE_PROMPT_CACHING_5M` in your environment still wins.

Session roles (designer, planner, worker, session, discuss, ask, coordinator, goal) run on Claude Code, Codex, Qwen Code,
Antigravity CLI, opencode, Cursor CLI or a CLI you added with a continuation command (an added CLI without one is
refused for them). The home coordinator follows `coordinator_tool` of the defaults. A session remembers its
CLI: a wake, stop, attach or removal uses that CLI even after the setting changes, so one task can mix CLIs (for
example the planner on Codex, the worker on Claude Code); a new setting applies from the next new session.

On opencode (2 or 1), Codex, Antigravity CLI, Qwen Code and Cursor CLI a small program, `aiflow-holder`, holds the
session: it runs its own `opencode serve`, `codex app-server`, `qwen --acp`, `cursor-agent acp`
or `agy acp`, writes every message, tool call and
question into one event log and keeps working when the aiflow service restarts. An amendment to a working session
goes into it at once (on Codex and Antigravity CLI into the running turn; Qwen Code and Cursor CLI: see below). A question of the agent (a permission or a choice) puts the session in the state "waiting" until
it gets an answer, and the answer goes back into the same turn. A session without messages for
`session_idle_minutes` (30 by default) closes; the next message opens it again on the same conversation. Outside
the panel `aiflow session-events <sid> --follow` shows the session read-only.

On Codex aiflow creates the worktree `.claude/worktrees/<id>` with `git worktree add`, passes the role model, the
effort (only levels of the catalogue), the context ceiling and a short preamble, and wakes the queue when a turn
ends. The panel shows the conversation and the task usage of the session; tokens come from the event log, and the
cost appears only when `prices` has the model. A Claude model left in the role row (`opus`, `sonnet`, `claude-…`)
is not passed to Codex: it keeps its default model. There is no `codex exec` and no `codex resume` console any more;
the logs of older Codex sessions stay readable.

Limitations on Codex:
- The sandbox is `workspace-write` with network access, the job folder and the attached folders writable, and the
  approval policy `on-request`: Codex asks before it leaves the sandbox, and the session waits for a human answer.
  `bypassPermissions` gives `danger-full-access` with no approvals. An MCP server's request for input is declined.
- The search guard is off (Codex has no language server tool and no subagents). The write boundary and the test
  command run through `aiflow hook … --cli codex` only if the installed Codex runs the hooks passed to it.
- Verified on codex-cli 0.179.0; the app-server of Codex is marked experimental. A Codex without it fails the session
  with its version and the error of the server.

Qwen Code, Antigravity CLI and Cursor CLI share the worktree, the wake at the end of a turn and the panel with Codex.
Nothing is written into your home folder. All three speak the Agent Client Protocol (ACP) and are not yet
tried on a real install. On Qwen Code and Cursor CLI a message sent during a turn goes to the agent after that turn. They keep the login of the
CLI itself: when it is missing, the session fails with the command that logs you in.
- Qwen Code: the holder runs `qwen --acp --approval-mode <mode>`. The mode of the session gives the approval mode:
  `bypassPermissions` → `yolo`, `acceptEdits` → `auto-edit`, `plan` → `plan`, else `default`; what the mode does not
  allow waits for your answer in the panel. The settings of the session (the aiflow hooks, the aiflow MCP server, the
  system settings of the machine kept) are a file of the session, given through `QWEN_CODE_SYSTEM_SETTINGS_PATH`; the
  rules are `QWEN.md` of the session folder, added to the CLI's own prompt. Qwen Code has no effort setting.
- Cursor CLI (`cursor-agent`): the holder runs `cursor-agent --trust acp`, with `--force` only in
  `bypassPermissions`. Its questions, plans and permission requests wait for your answer in the panel. The first
  message opens with a line that names the rules file of the session; a long message goes through a file of the
  session folder. The allow rules of the session are written into `.cursor/cli.json` of the worktree, which goes into
  `.git/info/exclude`. aiflow refuses to start when git tracks that file; the removal of a session takes only its own
  rules out. No aiflow hooks: no search guard and no write boundary.
- Antigravity CLI (`agy` 1.5.31 or newer, with the command `acp`): the holder runs `agy acp`. The mode of the session
  selects what agy asks: `acceptEdits` → `accept-edits`, `plan` → `plan`, else `default`; `bypassPermissions` runs
  with `--dangerously-skip-permissions` and asks nothing. The `permissions` rules of your own agy settings also count.
  A request waits for your answer in the panel with no time limit; words sent instead of an answer refuse the action
  and go into the same turn. A message to a working session goes into its turn. The model and the effort must be ones
  that agy offers, else the session fails and names what it offers. A session of an older aiflow goes on by its id;
  when agy does not know it, a new conversation starts and the chat says so. Without a login the session fails: run
  `agy acp --login` once. When agy does not trust the folder, open the folder once in `agy` and confirm it. The rules
  open the first message (long rules: the message names their file). The aiflow hooks and MCP server are the group `aiflow` of `.agents/hooks.json` and
  `.agents/mcp_config.json` in the working folder: aiflow merges the group (your groups stay), adds both files to
  `.git/info/exclude` unless the project tracks them, and the hooks have no opinion outside an aiflow session.
  Antigravity CLI (it has no read-only one-shot run) and Cursor CLI (its read-only run is not verified) cannot be
  the reviewer; the panel and the settings refuse them.
- On Qwen Code and Antigravity CLI the search guard is off; the write boundary, the test command and the amendments inbox run through
  `aiflow hook … --cli qwen|antigravity`.

opencode and added CLIs run without hooks: no search guard, no write boundary. An added CLI runs in aiflow's own host,
one process for each turn, and gets amendments with the next turn.
- opencode: a turn is `opencode run --format json` with the prompt on stdin, the next one adds `--session <id>`,
  the console runs `opencode -s <id>`. The rules, the aiflow MCP server and the permissions (folders outside the
  worktree allowed only in `bypassPermissions`) are a config file of the session given through `OPENCODE_CONFIG`;
  your own config stays. `plan` runs with `--agent plan`; the effort goes as `--variant` when the installed
  opencode has it. Tokens are the sum of the steps of a turn.
- An added CLI: the first turn runs its run command with `{prompt}` the file of the rules and the prompt; the
  expression finds the session id in its output, and the next turn runs the continuation command with `{session}`.
  Without an id the next turn is a new run whose file carries the earlier conversation. The output is plain text:
  the panel shows its lines, and the answer of a turn is its last lines. aiflow does not limit what it writes. Its
  console is not available.

Gemini CLI left the catalogue: Antigravity CLI replaces it for Google accounts. A saved `gemini` value (a role or
the reviewer) is an unknown CLI: the panel shows it as unavailable, the role or the review does not start and the
reason names the setting.

Preparing the worktree. A fresh worktree has neither restored packages nor `node_modules`. The
language server (LSP) answers incompletely there or does not start at all, and the worker's first build
starts with a restore. aiflow runs the commands from `worktree_setup` in `.aiflow/config.json` in the
worktree folder once, in the background, right after the task's first session starts:

```json
{ "worktree_setup": ["dotnet restore", "npm ci --prefix frontend"] }
```

The commands run one after another; after a failure the next ones do not run. On Windows each command
runs in PowerShell (`pwsh` when it is on PATH, otherwise Windows PowerShell 5.1), on other systems in
the system shell. Write commands for PowerShell: `cmd.exe` syntax (`set X=1 && …`, `%VAR%`) does not
work, a program by a quoted path is called with `&` (`& "C:\Tools\x.exe" --flag`), and Windows
PowerShell 5.1 has no `&&`: use `;` or separate commands. The exit code of a command is the exit code
of its last program; a failed cmdlet gives 1. A command that PowerShell cannot parse (an old `cmd.exe`
command such as `if not exist node_modules mklink /J node_modules frontend\node_modules`) runs in
`cmd.exe` instead, and the log says so; a valid PowerShell command always runs in PowerShell. A setup failure does not stop the task: an event in the panel reports it, and the commands' output
is in `.aiflow/<id>/setup.log`. The language server itself cannot be started in advance: every Claude
Code session starts its own, and its state lives in that process's memory. Only what is on disk can be
prepared.

After the merge. aiflow runs the commands from `after_merge` in `.aiflow/config.json` in the project
folder after each merged task, for example to install the merged result on this machine:

```json
{ "after_merge": ["aiflow plugin update --harness claude-code"] }
```

They run in the background, one task at a time in a project, one command after another, in the same
shell as `worktree_setup` (PowerShell on Windows); after a failure the next ones do not run, and an
event in the panel reports it. The environment has
`AIFLOW_TASK`, `AIFLOW_PR` and `AIFLOW_BASE`. Until they succeed the task stays on the step "Merge"
with an `after_merge` chip (like the CI chip); the chip stays on the finished task (step "Done"). Its
window lists every command as its own row (status, exit code, time, duration) with an "Output" and a
rerun button; a rerun starts at the chosen script and continues with the later ones that are not
done. Only tasks merged with this feature are tracked. The output of each command (stdout and stderr)
is in `.aiflow/<id>/after_merge/<i>.log`, `<i>` being the position in the list, and a rerun of a command
replaces only its file; `.aiflow/<id>/after_merge.log` keeps the command lines and exit codes. The
project folder is the user's own checkout: a command that changes files there should work in a
temporary worktree instead.

Together with the plan the planner writes notes for the worker (`.aiflow/<id>/notes.md`): where things
are in the code, signatures, working build and test commands, pitfalls. The worker reads them first and
does not repeat the planner's search. The notes do not go into the PR.

## Code

The code is the .NET solution `dotnet/Aiflow.slnx`; its projects and what each holds are in
[`dotnet/README.md`](../../dotnet/README.md) (“Code”). A user-visible text is written in both languages at the place
where it is used: `L("план готов", "plan ready")` in C#, `T("…", "…")` in the panel's JavaScript.

## Tests

```bash
cd dotnet
dotnet test
```

The tests run the queue (`Dispatcher`) and the review round on fakes of `claude` and `gh`: no network and no models
are needed. The repository CI (`.github/workflows/dotnet.yml`) runs the format check on Linux and the build
and the tests on Windows and Linux; on `master` it also installs the app with `Setup.exe` and `install.sh`, checks what
the install leaves and publishes the release `<version>`.

## Updating

The app: the service looks for a newer release every 6 hours and names it in its log and in the panel (“Settings”);
nothing is installed by itself. Install it with “Update to …” in the panel or `aiflow update` (Windows); on Linux run
`install.sh` again. The plugin: `aiflow plugin update --harness claude-code` (or both at once:
`aiflow update --harness claude-code`), or the button “Update Claude Code plugin” under “Update to …” in the panel.
The harness is always named: aiflow does not guess where the plugin is installed. An unknown or missing name is
an error that lists the known ones (`claude-code`, `claude-desktop`, `codex`, `gemini`, `qwen`, `opencode`); a
harness without the operation is an error before anything runs, with what to use instead (the Claude app has no
plugin; the Claude Code plugin is installed in Claude Code; the MCP of Codex, Gemini CLI and Qwen Code comes with
their plugin). When the CLI is not found or a step fails, the command prints the commands to run by hand and exits
with 1; the app update stays applied. The plugin of the other CLIs is written by the app itself: after an app update
`aiflow plugin update --harness <cli>` (or «Обновить плагин» in “Tools”) installs the new version.

What changed in each version, and what to do when moving from an old one, is in
[CHANGELOG.md](CHANGELOG.md). Settings that appear in a new version are added to
`.aiflow/config.json` by the service itself. Values that were defaults of earlier versions it does not
change (you might have chosen them yourself); it reports each one once with an event in the panel, and
`aiflow doctor` lists them on every run.

## What to check on the first run

- The service runs: the first line of `aiflow status` has no “monitor is not running” mark (else
  `aiflow up`). The plugin monitor, which relays events to the chat, starts only in a chat in a terminal
  (`claude`), on the first `/aiflow:intake`: Claude Code runs no plugin monitors for the chats of the panel and of
  `aiflow chat`. There the coordinator reads `aiflow status` on every message.
- A test task gets to `ready` without hanging on permission prompts.
- The AI review appears in the PR, and after approve the PR is merged into `master`.

## Limitations

- The holder uses the Claude Agent SDK, which is made for one version of Claude Code: an older one is refused.
- Sessions are local: shutting the machine down stops them; the service resumes them when it runs again
  (`aiflow up`).
- Deny rules protect against accidents, not against malice. In the `self` mode the agents work with
  your `gh`, and only deny rules (`gh pr merge`, `gh api`) and instructions keep them from merging
  around the review; the hard boundary is the `bot` mode with a required approval in branch protection.
- The app must be on `PATH` for Claude Code: after the first install, restart Claude Code (and the terminal it
  runs in) so that it sees the new PATH.
