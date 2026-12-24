# aiflow

A task queue for coding agents: you write tasks in one message, and they go through the pipeline
by themselves in agent sessions. Each role runs in the agent CLI you choose: Claude Code, opencode,
Codex, Qwen Code or a CLI of your own; Antigravity CLI and Cursor CLI work for the session roles but
cannot review. aiflow ships as a Claude Code plugin plus a standalone app.

```
task → plan (draft PR) → your approval → implementation → AI review → merge into the main branch
```

The queue, the review order, restarts and merges are run by the `aiflow` program, not by a model.
You do two things: approve plans and answer when a task is stuck.

![aiflow panel in three columns: projects with their state bars on the left, task rows with the current step, dependency and CI chips in the centre, and “Current steps” on the right, where the tasks that wait for you come first with their buttons](docs/img/panel.png)

<sub>All screenshots show made-up projects, such as `shop-api` and `analytics`.</sub>

## How it works

1. **You give a task** to the coordinator: `/aiflow:intake fix the pagination and add CSV export`.
   Small items from one message go as one task and one PR.
2. **The planner** (Opus) reads the code and decides: it does a simple task itself or hands it to
   the worker; for a complex one it writes a short plan in a draft PR.
3. **The reviewer checks the plan** before you see it: files and functions that do not exist,
   missed callers, acceptance criteria. The planner answers once. The reviewer is any agent CLI
   you choose (`opencode` by default; Claude Code, Codex, Qwen Code or a CLI of your own work too;
   Antigravity CLI and Cursor CLI cannot review).
4. **You approve the plan**: a button in the panel or in the notification, or the `plan-approved`
   label on the PR. Discuss the plan in a PR comment or right in the planner's chat.
5. **The worker** writes the code and the tests. Its model follows the planner's estimate:
   Haiku, Sonnet or Opus.
6. **The reviewer** checks the PR against the plan while CI runs. The worker fixes the findings
   itself, up to five rounds.
7. **Merge**: automatic, after the reviewer approves and CI is green.

More kinds of work:

- **A goal**: you name a result, and its own planner session queues rounds of tasks until the
  result is reached; the queue approves their plans, you look at the outcome.
- **An interactive session**: a worker starts at once, without a planner, and you lead it in its
  chat with the task text as the scenario.
- **Interface design first**: before the planner a designer draws the interface with you as real
  components, shown in the preview of your project (Storybook, for example); then the plan follows it.

When something needs you, a desktop notification comes with buttons (“Approve plan”, “Open chat”,
“Open PR”), and the task appears in the panel under “Waiting for you”.

## The panel

The header with the tabs stays on top; the badge on the **Tasks** tab counts the tasks that need you.
The **Tasks** tab (the picture above) lists them first, then the board of every task: a state
dot, the title, the state, tokens and the green PR button, and below it the current step with a
short status line; “All steps” opens the whole chain, and a session of any step opens in the
console; a click on a task whose session asks you something opens that session. A task that starts after
another shows “Starts after” with that task, a task that others wait for has a “holds N” chip, and a click
on a chip highlights the related tasks. A task with a PR has a CI chip (passed, running or failed checks). The project header has a CI chip for the base
branch; the “?” button next to “Coordinator” explains the indicators.
The “⋯” menu of a task has “Reviewer”, “In an external terminal”, “Allow paths…”, “After…”,
“Add files…”, “Amend…”, “Pause” / “Resume” and “Cancel”; the questions of these actions open as dialogs
in the panel.
“Give a task” opens the coordinator's chat with the cursor already in the message field.

![Statistics tab: cost, tokens, tasks and lines of code per day](docs/img/stats.png)

<sub>**Statistics**: cost and tokens by role, tokens per task, tasks per day and lines of code added and
deleted by merged PRs, for this week, 30 or 90 days.</sub>

![The console: the chat of a task session next to the board, with a question card with options](docs/img/console.png)

<sub>**The console**: the right column holds tabs. A task's session, its reviewer and the coordinator open there as
chats: messages, folded tool calls, question cards with options and attached files. The picker in the header switches
between the sessions of the task. A CLI that you added yourself opens as a terminal.</sub>

| Writing and editing | Model and effort |
| --- | --- |
| ![A chat with an Edit button under a stopped message and a new message with bold text, code and a quote in the field](docs/img/chat.png) | ![The model and effort window, opened from the footer of a chat](docs/img/chat-model.png) |

<sub>Text is formatted while you type. If you stop an answer, you can edit your message and send it again: Claude Code,
Codex and opencode 1 forget the old version, the other agents get a correction. You change the model and the effort of
one chat from its footer. Messages that you send while the agent works wait above the field.</sub>

![Settings with the Tools card](docs/img/settings.png)

<sub>**Tools**: the agent CLIs of this computer (Claude Code, opencode, Codex, Qwen Code, Antigravity CLI,
Cursor CLI and CLIs you add) with their state, version, sign-in and models. In the project settings
each role picks a tool, a model and an effort. On the first run a wizard
walks through the same checks.</sub>

aiflow also looks after itself: a red main branch gets its failed jobs rerun and then aiflow asks you whether to add a fix task
(with `base_fix: auto` it queues the fix task itself);
a session that hit the usage limit continues when the limit resets; the worktree of a finished
task is removed after an hour.

## In the Claude chat

In the Claude app you can ask for the task board and token usage right in the chat:
"show aiflow tasks", "token usage for the week".

| Tasks | Usage |
| --- | --- |
| ![Task board in the chat](docs/img/chat-tasks.png) | ![Token usage in the chat](docs/img/chat-usage.png) |

To connect it: Settings → Developer → Edit Config, add to `mcpServers` the entry that the command
below prints, and restart the app right away.

```bash
aiflow mcp --config
```

## Installation

Requirements: Claude Code, `git`, `gh` (signed in), and a CLI with a model for reviews (`opencode` by
default; other CLIs for session roles are optional); Windows x64 or Linux
x64/arm64 (macOS has no build). No Python.

First the app. Windows: open the
[latest release](https://github.com/tabacat/claude-plugins/releases/latest) and run
`aiflow-<version>-win-x64-Setup.exe`; it installs for the current user, puts
`aiflow` on PATH and adds **aiflow** to the Start menu. Linux:

```bash
curl -fsSL https://github.com/tabacat/claude-plugins/releases/latest/download/install.sh | sh
```

Then the plugin (restart Claude Code first, so that it sees the new PATH):

```bash
claude plugin marketplace add /path/to/claude-plugins
claude plugin install aiflow@aiflow-local
```

`aiflow update` installs a newer app; the panel shows when one is out.

Then, once, in the project repository:

```bash
aiflow init      # settings, CI template, permissions for the sessions
aiflow doctor    # check the environment
aiflow up        # start the service and the panel: http://127.0.0.1:8765/
aiflow ui --open # open the panel, signed in
```

The panel asks for a sign-in once per browser. `aiflow ui --open`, the tray and the aiflow window sign in by
themselves; for a browser that you open yourself, run `aiflow ui` and open the one-time link that it prints.

On Windows the package carries the aiflow window (`desktop\aiflow-desktop.exe` next to
`aiflow.exe`): the panel in its own frameless window, with the panel header as the title bar and
Windows Snap Layouts on the maximize button. The tray, `aiflow app` and `aiflow up --open` open
it; while the service is down it shows a waiting page and loads the panel as soon as the service
answers. Links out of the panel open in the default browser. A right click on its taskbar button opens
the coordinator chat of a project that you often use, or “Add project”.

Without that window (Linux, a build from source), `aiflow app` turns on the service autostart and
opens the panel. Its “Install app” button installs it as a separate app (PWA): its own window, an
icon in the Start menu and on the taskbar, and a badge with the number of tasks waiting for you.

The interface is in English or Russian: Settings → General in the panel, or `"lang": "en"`
in `~/.aiflow/config.json`.

## Every day

| What | How |
| --- | --- |
| Give a task | `/aiflow:intake <text>` in the coordinator's chat |
| Chat with the coordinator | `aiflow chat` or “Give a task” in the panel |
| Open the panel | `aiflow ui --open` or `/aiflow:ui` |
| Queue state | `aiflow status` |
| Approve a plan | the button in the panel or `aiflow approve <id>` |
| Amend a running task | “Amend” or `aiflow amend <id> <text>` |
| Start after another task | “After…” or `aiflow after <id> <other>`; another project — `<project>/<id>` |
| Retry after a failure | “Retry” or `aiflow retry <id>` |
| Pause and resume | `aiflow pause` / `aiflow resume` |
| After a reboot | `/aiflow:resume` or `aiflow up` |

## More

- [Plugin README](plugins/aiflow/README.md): installation, preparing the repository, every command and setting.
- [Workflow](docs/aiflow-workflow.md): stages, roles and queue rules.
- [Changelog](plugins/aiflow/CHANGELOG.md): what changed and what to do on an update.
- [The app](dotnet/README.md): how it is built, released and installed.
- [The panel page](panel/README.md): how to develop it and how to open its Storybook.
