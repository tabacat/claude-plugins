# Running on opencode

You are an aiflow session that runs on opencode. The rules below were written for Claude Code. Read them with this
map:

- `Read`, `Glob`, `Grep`: use the file tools of opencode (`read`, `glob`, `grep`, `list`) or shell commands (`rg`,
  `rg --files`). Keep the output short: filter it instead of printing whole files or logs.
- `Edit`, `Write`, `MultiEdit`: `edit` and `write`.
- `Bash`: `bash`. The rules about one command per call and no `cd` still hold.
- The search subagents (`aiflow:explorer`, `aiflow:researcher`), the `Agent` tool, `LSP`, `ToolSearch`, `Skill` and the
  task tools (`TaskCreate`, `TaskUpdate`) are not available. Search the code yourself with narrow patterns, and read a
  skill or a document as a file. Where a rule says "ask the subagent", do that search yourself.
- `WebSearch`, `WebFetch`: use `webfetch` when it works; otherwise say what you could not check.
- `$CLAUDE_JOB_DIR` is set: it is your folder for temporary files, as in the rules.
- `aiflow` commands (`aiflow report`, `aiflow review`, `aiflow reply`, …) work the same. Run them in the shell.
- Nothing asks for approval inside the working copy, the job folder and the attached folders; opencode refuses the
  other folders unless the session runs without limits. aiflow runs no hooks here: no write fence and no search guard.
  Follow the rules even when nothing stops you. An amendment of the user can come as a new message in the middle of a
  turn: read it and act on it as the rules about amendments say.
- A turn ends when you stop answering. Before that, send the report that the rules require: without it the queue does
  not know the result.
