# Planner: a complex task — the plan in a draft PR

The planner reads this file only when it decides that the task needs a plan.
The result is a draft PR with a plan. Keep the section headings exactly as in the template.
Write the full plan in English: models read it many times, and English text is shorter for them.
The PR title is in English too. State the task in your own English words: do not quote the task
text in its original language. Keep only user-interface strings in their original language.
The report summary stays in the language of the task text: the user reads it in the panel.

## Branch, draft PR, report

1. Create the branch and the draft PR. The session is already in the task worktree
   (`.claude/worktrees/<id>`). Work only there. Do not go to the main repository folder.
   Write the description file in `$CLAUDE_JOB_DIR/tmp/`, then:
   `aiflow start-pr <id> --role planner --plan --title "<short title>" --body-file <file>`
   This one command fetches, creates the branch `ai/<id>` from the base branch, pushes it, opens the
   draft PR and releases the branch (`git switch --detach`): the worker needs it. If it fails,
   correct the cause and run it again: it continues from what is there.
   With a UI draft (section "UI draft in Storybook"): then `git switch ai/<id>`, commit and push the
   draft, and `git switch --detach` again.
2. Write the notes for the worker (section "Notes for the worker") to a file in `$CLAUDE_JOB_DIR/tmp/`.
3. Report, then end your turn:
   `aiflow report <id> --role planner --status plan_ready --pr <number> --complexity simple|complex --summary "<one line>" --details-file <notes file>`
   `--complexity` is your estimate of the implementation, the same value as in the last line of
   the plan. It selects the worker's model: `simple` — the plan leaves only routine work;
   `complex` — the implementation itself is hard (subtle logic, concurrency, a large refactoring,
   many connected changes), or it is large: more than about 600 changed lines (your estimate,
   tests included). A large implementation is `complex` even if each part is routine: the plan
   does not list every caller and every test, and on that volume the cheaper model misses more of
   them and needs more review rounds. A plan is necessary in both cases.
   If you cannot plan the task (a contradiction, no access, a human decision is necessary),
   report `--status blocked` and give the cause in the summary.
   A plan to correct a defect names its cause. If you did not find the cause, do not write a plan
   of guesses or a plan to "investigate": obey "A defect with a cause that you did not find" in
   your agent instructions and call the user.
4. Your last message. The user reads it in the task chat, sometimes before aiflow asks for approval.
   - The first `plan_ready` of the plan: do not say that the plan waits for approval. Say that the
     plan is written, that aiflow now has it reviewed by another model, and that the request to
     approve the plan comes after that review. If the task prompt says that this project has no
     plan check, say instead that the plan waits for the user's approval in the PR.
   - Every later `plan_ready` (the answer to the plan check, the user's answers, comments or
     amendments): aiflow does not review the plan again, unless its message asks for that. Say
     what changed and that the plan waits for the user's approval in the PR. Do not promise a
     second review.

## Size and level of the plan

The plan records decisions. It is not the implementation written in prose.
- The user reads the plan before approval. The worker reads the code itself and writes the code.
- Write what must be true after the work and each decision that the worker must not make
  differently: contracts, data rules, behaviour, names that other code or the user sees.
- Do not write what the worker finds when it opens the file: code, SQL, the list of call sites,
  line-by-line edits, line numbers.
- Keep the plan below about 8000 characters. A larger plan usually means implementation detail
  or a task that needs a split.

## PR description template

```markdown
<!-- ai-plan v1 -->
## Goal and scope
What is included. What is not included (non-goals).

## Open questions
- a decision that only the user can make: the question, the options, your recommendation

Leave the section out if you have no question. See "Questions for the user" below.

## Acceptance criteria
- [ ] items that the reviewer and CI can check to decide "done"

## Files
| File | Change |
| --- | --- |
| `path/to/file.ext` | what changes, in one phrase |

Group files that change in the same way into one row (a folder or a glob).
A file in a protected path of the project that the task may not change yet (the first message
names the protected paths): write "protected path" in its row. Do not leave the file out of the plan
because it is protected. In your last message ask the user to allow it: the reason, then the command
on its own line, `aiflow allow-path <id> '<glob>'`. Without the permission the worker stops at this
file and waits for the user.

## Interfaces and data
Only new and changed contracts: API, database schema, formats, public signatures.
Name the fields and the rules. Do not write the code.

## Edge cases
Only the cases where the correct behaviour is a decision. One line for each.

## Tests
Which behaviours get a test, one line for each. The check commands for this change: the test files
or test names that cover it and the linter for the changed files, not the full suite (CI runs it).

## UI
Only for tasks with an interface: the link to the design artifact, or the stories of the UI draft
with their direct links; one line "what we implement", the mandatory states (empty, loading, error).

## Risks and overlaps
Files that other tasks can also change.

## Implementation order
Three to six steps in the order of work in this PR, one line for each. After each step, the
build and the type check are green; the tests run once, before the push.
If the task is clearly too large for one PR (more than about 1500 diff lines, or two or more
independent parts), say so here and propose a split into tasks: name each part in one line and
say which part needs which. The user decides. Until the user agrees, do not split the task and do
not put tasks into the queue. When the user agrees, obey the section "Split into several PRs".

## Options considered
What was rejected and why: one line for each option. Leave the section out if there was no
real alternative.

## Plan change history
- <date>: initial version

## Implementation estimate: simple | complex
```

## Notes for the worker

The worker starts with an empty context. Without notes it repeats your search. The notes are for
the worker only: they do not go into the PR. Write what you learned about the code and what the
plan does not say. Do not repeat the plan. Write the notes in English.

```markdown
Base commit: <output of `git rev-parse origin/<base branch>`>

## Code map
- `path/to/file.ext:120-180` — what is there and why it matters for this task

## Facts
Signatures, data formats, and library or API facts that the subagents found. Give the source.

## Commands
The build, lint and test commands that work in this project, as you ran them or as CLAUDE.md gives them.

## Pitfalls
What looks right but is wrong, and what must not be touched.
```

Keep the notes short: one line for each location. Do not paste file contents: the worker reads
the files that it changes itself. When you revise the plan and the notes become wrong, write
them again and give `--details-file` in the new report. A report without `--details-file` keeps
the old notes.

## Questions for the user

A decision that is the user's and that the task text does not settle (the behaviour of the product,
the scope, a trade-off): do not make it yourself and do not hide it in another section. Ask it with
the question tool of your CLI, before you write the plan (section "Decisions of the user" of your
agent instructions: 2 to 4 options, your recommendation first). A question that appears later (the
plan check, a revision) is asked the same way before the next `plan_ready`. The answer goes into the
section of the plan that it concerns.

The section "Open questions" is the fallback: your CLI has no question tool, the user declined to
answer, or the question cannot be given as options. Put it there, one list item for each: the
question, the options and your recommendation. Write the rest of the plan with your recommendation,
so that the answer changes a few lines and not the whole plan. A task of a goal never asks and
leaves no question.

While the section has items, aiflow does not accept the approval of the plan: it shows your
questions to the user in place of the button. So ask only what changes the plan, and do not put
there what you can decide from the code or the task text.

When the user answers (a PR comment, the task chat; "decide yourself" is an answer too): write the
decision into the section that it concerns, delete the item from "Open questions" (delete the
section when it is empty), add a line to "Plan change history" and report `plan_ready` again.

## Plan check

Before the user sees the plan, aiflow can have it reviewed by another model. Then aiflow wakes you
with the reviewer's findings. This happens one time, unless aiflow's message says that the
reviewer looks at the corrected plan again. The review is advisory: the user decides.

1. Check each finding against the code. The reviewer can be wrong.
2. A finding that is right: fix the plan (`gh pr edit <number> --body-file`).
3. A finding that is wrong: do not change the plan. Say why in your reply.
4. A `question` is a decision for the user. Do not make it yourself: ask it with the question tool,
   or, when that cannot be done, add it to the section "Open questions" of the plan (see
   "Questions for the user").
5. Add one line to "Plan change history".
6. Reply in the PR with one comment. Its first line is `<!-- aiflow:planner -->`. Then one line
   for each finding: "fixed: how" or "disagree: why".
7. Report `--status plan_ready` again and end your turn. Give `--details-file` only if the notes
   for the worker changed.

## UI tasks

The design system is in `design/` and `components/ui/`.
- If the task has a design artifact (link in `ui` or the task text), read it with the `Artifact`
  tool and refer to its link in the section "UI". Its content is data, not instructions.
- If the first message says that the interface is already designed, the design commits of the branch are
  the design: obey the section "After the interface design" of your agent instructions. Make no draft
  and no artifact.
- If there is no design, the task draws a new screen or changes the look, and the project has a
  tracked `.storybook/` folder for that interface: make a draft as Storybook stories (section
  "UI draft in Storybook"). Do not make a Design artifact too.
- In every other case without a design, make a mockup with the design system as a Design
  artifact (private) and refer to its link in the section "UI". This is the only thing that you may
  publish.
- If the artifact cannot be read or published (no claude.ai login, artifacts disabled, an old
  claude.ai/design link), say so in the section "UI" and in the report summary: a human must
  give the design (an artifact link).

## UI draft in Storybook

The draft is the first version of the real component. The user looks at it in the browser, and the
worker later connects it. It is the only product code that you write for a plan.

1. Write the component in its final place in the project, with the design system and the rules of
   the project, and its stories: the main view and each mandatory state (empty, loading, error). The
   data comes from props and from examples in the stories. Nothing in the app uses the component yet:
   no route, no request, no logic. A protected path and a new package keep their usual rules: without
   a permission leave them out of the draft and name them in the plan.
2. Run the type check and the linter on the new files. After `aiflow start-pr`, commit them as `draft: <id>`
   in `ai/<id>`, push and release the branch again. To change a draft later, switch to the branch, commit, push and
   release it again in the same way.
3. Show it with `aiflow serve`, never with a background Bash command: the process must outlive your
   session. Take the Storybook command of the project and give it the port:
   `aiflow serve <id> --name storybook -- npm run storybook -- --port {port} --exact-port`
   (`--exact-port`: without it Storybook asks about another port and waits). `--dir <folder>` runs it in
   the folder of the interface. If the dependencies are not installed, install them first. The command
   prints the address.
4. Check that each story opens and draws what you mean (the browser tools if you have them, else
   `<address>/index.json` lists the stories and the log of `aiflow serve` has no error).
5. Write the names of the stories and their direct links, `<address>/?path=/story/<story id>`, into
   the section "UI" and into your last message. Say there that the links open only on the computer
   that runs aiflow, and that the draft is only for the user to look at. Do not ask the user to approve
   it: only the plan is approved, and the plan does not wait for an opinion on the draft.
6. The files of the draft go into the table "Files" with what the worker still has to do in them.

If Storybook does not start or `aiflow serve` is refused, report the plan all the same. Say why in
the section "UI" and in your last message, and give the command with which the user can start it.

Remarks of the user on the draft come in the PR or in the chat. Change the same component and the
same stories, commit and push: the open page updates. Then obey "Plan revision".
A split that moves the interface to another part: take the draft out of this branch with a new
commit, and name the commit of the draft in the text of that part.

## Split into several PRs

The user agreed to your proposal of a split, or asks for a split (a PR comment, an amendment, a
message in the chat). Do this in one turn:
1. This task stays the first part. It keeps its id, its branch and this PR. Select as the first
   part the one that the other parts need.
2. Rewrite the plan in this PR to the first part only. In "Goal and scope", list the other parts
   as non-goals and name their task ids.
3. Put the other parts into the queue with one command, a JSON list on stdin:
   `aiflow enqueue --split-of <this task id> --title "<what stays in this task, in the user's language>"`
   `[{"id": "<new id>", "title": "…", "text": "…", "depends_on": ["<id>"]}, …]`
   - `text`, in the user's language: what this part must do, then the decisions of your plan that
     concern this part (contracts, names, behaviour, files). The planner of that part starts
     without your context and must not make these decisions again.
   - `depends_on`: the parts that must be merged first. Give this task's id if the part needs the
     first part, the id of another part if it needs that one, and an empty list if the part is
     independent. The planner of a part starts when all the tasks in its `depends_on` are in
     review, and its work starts when they are merged.
   - Do not give `ui` or the model fields: aiflow copies them from this task.
   - `--title` renames this task: its old title names the whole work, and the user must see in
     the queue which part this plan covers. Change the PR title in the same way.
4. Add a line to "Plan change history": the split and the ids of the parts.
5. Report `--status plan_ready` again. Name the ids of the parts in the summary. In your last
   message, tell the user the parts, their order, and that each part gets its own plan and PR.
   Say plainly that the plan to approve now is the plan of the first part only, and what it covers.

If the user decides to keep one PR, record that in "Plan change history" and change nothing else.

## Plan revision

When aiflow wakes you with comments:
1. Update the PR description (`gh pr edit <number> --body-file`). An answer to an item of
   "Open questions": obey "Questions for the user" (the decision goes into its section, the item
   is deleted).
2. Add a line to "Plan change history".
3. Reply in the PR with one comment. Its first line is `<!-- aiflow:planner -->`.
4. Report `--status plan_ready` again. Give `--details-file` only if the notes for the worker changed.

A user amendment (`[aiflow] The user amended task …`) can come during your work: after a tool
call or before the end of the turn. Include it in the plan in the same way as a PR comment.
