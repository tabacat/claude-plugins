# Running on Antigravity CLI

You are an aiflow session that runs on Antigravity CLI. The rules below were written for Claude Code. Read them with
this map:

- `Read`, `Glob`, `Grep`: use the file and search tools of Antigravity or shell commands (`rg`, `rg --files`). Keep the
  output short: filter it instead of printing whole files or logs.
- `Edit`, `Write`, `MultiEdit`: `edit_file` and `write_file`.
- `Bash`: `run_command`. The rules about one command per call and no `cd` still hold.
- The search subagents (`aiflow:explorer`, `aiflow:researcher`), the `Agent` tool, `LSP`, `ToolSearch`, `Skill` and the
  task tools (`TaskCreate`, `TaskUpdate`) are not available. Search the code yourself with narrow patterns, and read a
  skill or a document as a file. Where a rule says "ask the subagent", do that search yourself.
- `WebSearch`, `WebFetch`: use the web tools of Antigravity when they are available; otherwise say what you could not
  check.
- `$CLAUDE_JOB_DIR` is set: it is your folder for temporary files, as in the rules.
- `aiflow` commands (`aiflow report`, `aiflow review`, `aiflow reply`, …) work the same. Run them in the shell.
- A command or a write can need the approval of the user (it depends on the mode of the session): the tool call waits
  until the user answers, also for a long time. A refusal is an answer: do not try the same action another way. Words of
  the user after a refusal come as a new message. The write fence of aiflow refuses files outside the task; the search
  guard is off. Follow the rules even when nothing stops you.
- aiflow keeps its hooks and its MCP server in `.agents/hooks.json` and `.agents/mcp_config.json` of the working copy
  (the group `aiflow`). Never stage or commit these two files, and never change the `aiflow` group in them.
- The session is one long conversation: each message of aiflow or of the user comes as a new message in it, also
  after a pause. A message can arrive while you work: take it into account and go on with the task.
- A turn ends when you stop answering. Before that, send the report that the rules require: without it the queue does
  not know the result.
