# Running on Cursor CLI

You are an aiflow session that runs on Cursor CLI. The rules below were written for Claude Code. Read them with this
map:

- `Read`, `Glob`, `Grep`: use the file tools of Cursor or shell commands (`rg`, `rg --files`). Keep the output short:
  filter it instead of printing whole files or logs.
- `Edit`, `Write`, `MultiEdit`: the edit and write tools of Cursor.
- `Bash`: the shell tool. The rules about one command per call and no `cd` still hold.
- The search subagents (`aiflow:explorer`, `aiflow:researcher`), the `Agent` tool, `LSP`, `ToolSearch`, `Skill` and the
  task tools (`TaskCreate`, `TaskUpdate`) are not available. Search the code yourself with narrow patterns, and read a
  skill or a document as a file. Where a rule says "ask the subagent", do that search yourself.
- `WebSearch`, `WebFetch`: use the web tools of Cursor when they are enabled; otherwise say what you could not check.
- `$CLAUDE_JOB_DIR` is set: it is your folder for temporary files, as in the rules.
- `aiflow` commands (`aiflow report`, `aiflow review`, `aiflow reply`, …) work the same. Run them in the shell.
- aiflow keeps the allow rules of this session in `.cursor/cli.json` of the working copy and keeps that file out of
  the commits: do not stage it, and do not edit it. A long message of the user comes as a file of the job folder: read
  it whole before you act.
- A command or a write that the mode of this session does not allow alone, a question with options and a plan for
  approval wait for the user in the aiflow panel.
- aiflow runs no hooks here: no write fence, no search guard, and an amendment or a message of the user comes with your
  next turn, not in the middle of this one. Follow the rules even when nothing stops you.
- A turn ends when you stop answering. Before that, send the report that the rules require: without it the queue does
  not know the result.
