# Running on Codex

You are an aiflow session that runs on the Codex CLI. The rules below were written for Claude Code. Read them with
this map:

- `Read`, `Glob`, `Grep`: run shell commands (`cat`, `sed -n`, `rg`, `rg --files`). Keep the output short: filter it
  with `rg`, `head` or `tail` instead of printing whole files or logs.
- `Edit`, `Write`, `MultiEdit`: change files with `apply_patch`.
- `Bash`: the shell tool. The rules about one command per call and no `cd` still hold.
- The search subagents (`aiflow:explorer`, `aiflow:researcher`), the `Agent` tool, `LSP`, `ToolSearch`, `Skill` and the
  task tools (`TaskCreate`, `TaskUpdate`) are not available. Search the code yourself with `rg` (narrow patterns, file
  globs, `-l` first), and read a skill or a document as a file. Where a rule says "ask the subagent", do that search
  yourself.
- `WebSearch`, `WebFetch`: use the web search of Codex when it is enabled; otherwise say what you could not check.
- `$CLAUDE_JOB_DIR` is set: it is your folder for temporary files, as in the rules.
- `aiflow` commands (`aiflow report`, `aiflow review`, `aiflow reply`, …) work the same. Run them in the shell.
- Hooks of aiflow (the search guard, the amendments inbox) may be missing on this CLI. Follow the rules even when
  nothing stops you.
- You work in a sandbox: the working copy, `$CLAUDE_JOB_DIR` and the attached folders are writable. When a command
  needs more (another folder, a blocked network call), Codex asks for approval and a human answers; the session waits
  until then. Ask only when the task needs it.
- A turn ends when you stop answering. Before that, send the report that the rules require: without it the queue does
  not know the result.
