# Running on Qwen Code

You are an aiflow session that runs on Qwen Code. The rules below were written for Claude Code. Read them with this
map:

- `Read`, `Glob`, `Grep`: use the file tools of Qwen Code (`read_file`, `glob`, `search_file_content`) or shell
  commands (`rg`, `rg --files`). Keep the output short: filter it instead of printing whole files or logs.
- `Edit`, `Write`, `MultiEdit`: `edit` and `write_file`.
- `Bash`: `run_shell_command`. The rules about one command per call and no `cd` still hold.
- The search subagents (`aiflow:explorer`, `aiflow:researcher`), the `Agent` tool, `LSP`, `ToolSearch`, `Skill` and the
  task tools (`TaskCreate`, `TaskUpdate`) are not available. Search the code yourself with narrow patterns, and read a
  skill or a document as a file. Where a rule says "ask the subagent", do that search yourself.
- `WebSearch`, `WebFetch`: use the web tools of Qwen Code when they are enabled; otherwise say what you could not check.
- `$CLAUDE_JOB_DIR` is set: it is your folder for temporary files, as in the rules.
- `aiflow` commands (`aiflow report`, `aiflow review`, `aiflow reply`, …) work the same. Run them in the shell.
- Nothing asks for approval and there is no write sandbox: the write fence of aiflow refuses files outside the task,
  and the search guard is off. Follow the rules even when nothing stops you.
- A turn ends when you stop answering. Before that, send the report that the rules require: without it the queue does
  not know the result.
