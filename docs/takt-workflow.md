# The takt workflow: task → plan → implementation → review → merge into master

This is the design overview. The Claude Code plugin `takt` runs the tasks. You write tasks in one message, discuss and approve plans, and the rest runs by itself in agent sessions. Each session role runs in the agent CLI chosen for it (Claude Code, opencode, Codex, Qwen Code, Cursor CLI, Antigravity CLI or a custom CLI). A reviewer CLI (`opencode` by default; set with `reviewer_tool`; Claude Code, Codex, Qwen Code, Antigravity CLI and custom CLIs also work, Cursor CLI cannot review) reviews the plan and the code. An approved PR with green CI merges into `master` automatically.

## 1. Principles

- **State lives in files and PRs, not in a model context.** `.takt/<id>/task.json` and the PR description survive any restart. No session has to "remember" the process.
- **The program makes transitions on explicit signals.** A PR label, a session report, the session state in the records of the holder, the CI status. A model does not decide "what is next".
- **Models work inside stages.** Task intake, plan, implementation, review. Each stage is a separate session that you can open and write to.
- **The plan is the contract.** It is in the PR description, so the reviewer and the history see it. The worker starts only after you approve it (or after the queue does, for a goal and for a task with automatic approval, or an app plugin to which you gave that right, section 6).
- **Fail-closed.** Anything that cannot be checked (an unknown severity of a finding, a truncated diff, protected paths, red CI) blocks; it does not pass.
- **Code counts the limits.** Review rounds are counted from the AI reviews in the PR (marker `<!-- ai-review -->`). Concurrency and the review queue are in `takt`. A usage limit pauses the queue; a threshold that the user sets stops the turns on one subscription until the user allows them.
- **Merge one PR at a time.** Up to `review_concurrency` (default 2) PRs are in review at once, also PRs with shared files (`review_shared_files: together`). A PR merges only if its branch is not behind `master`. A PR whose base moved ahead during its review merges the base branch in: if its changes stay the same (same `git patch-id`), it gets no second review; on a conflict or changed neighbouring lines it gets one more round. `review_shared_files: in_turn` restores strict one-by-one review for PRs with shared files.

## 2. Overview

```mermaid
flowchart TD
    U["You: a message to the orchestrator<br/>(or /takt:intake …)"] --> O["Orchestrator<br/>Sonnet, chat"]
    O -->|"takt enqueue"| T[".takt/&lt;id&gt;/task.json<br/>state = new"]
    T --> A{{"takt service<br/>queue, locks, limits"}}
    A -->|"only when you asked for the design:<br/>holder session, agent takt:designer"| G["Designer<br/>Opus, components in the task branch"]
    G -->|"takt report designed"| A
    A -->|"holder session, agent takt:planner"| P["Planner<br/>Opus"]
    P -->|"draft PR with the plan"| C["Plan check<br/>opencode reviewer"]
    C --> H["You: discussion,<br/>label plan-approved"]
    H --> A
    A -->|"holder session, agent takt:worker"| W["Worker<br/>Haiku / Sonnet / Opus, PR branch"]
    W -->|"takt report ready_for_review"| A
    A -->|"review queue: runs takt review<br/>or wakes the worker"| R{{"takt review<br/>CI, path guard, rounds"}}
    W -->|"takt review --pr N"| R
    R -->|"reviewer CLI"| D["Reviewer<br/>reviewer_tool, default opencode"]
    R -->|"changes_requested / ci_failed"| W
    R -->|"approved"| M["Auto-merge into master<br/>after green CI"]
    R -->|"limit_reached / error"| N["needs human"]
```

## 3. Roles and models

| Role | Defined in | How it runs | Model | Does | Does not |
| --- | --- | --- | --- | --- | --- |
| Orchestrator (coordinator) | `agents/orchestrator.md` | chat in the panel, `takt chat` or a terminal | Sonnet | Takes tasks from your messages, answers about the queue state, relays answers to your questions | Keeps no state, does not read code, does not start agents past `takt`, does not approve plans |
| takt | the `takt` app and its service | `takt up`, or the plugin monitor starts it | — | Queue, `depends_on`, concurrency, review locks, pauses, starting and waking sessions, token accounting, panel | Makes no decisions about content |
| Designer | `agents/designer.md` | holder session, agent `takt:designer`; only when you asked for the interface design | Opus, effort `medium` | Draws the interface with you in its chat: real components and stories in the task branch, shown by the project's UI preview. Leaves a note for the planner | No logic, requests or backend, no plan, no PR; does not check if the data exists |
| Planner | `agents/planner.md`, `prompts/planner-*.md` | holder session, agent `takt:planner` | Opus, effort `medium` | Gets every task first and assesses it. Complex: questions to the code and docs, draft PR with the plan, UI draft in Storybook or UI mockup, plan revisions. Simple: instructions for the worker, or does it itself | Changes product code only in a simple task it does itself and in a UI draft; sets no labels |
| Worker | `agents/worker.md` | holder session, agent `takt:worker` | by the planner's estimate (below) | Implementation, tests, PR ready, the review cycle in its turn | Does not merge or approve, does not touch protected paths, does not rewrite pushed history |
| Explorer | `agents/explorer.md` | subagent | Haiku | Answers specific questions about the code | — |
| Researcher | `agents/researcher.md` | planner's subagent | Haiku | Extracts from the docs of external libraries and APIs | Writes no files |
| Review round | `takt review` (`ReviewRound` in `dotnet/src/Aiflow.Queue`) | `takt review --pr N` from the worker or from takt itself | — | One round: CI gate, path guard, round counter, reviewer, inline review, auto-merge; also the plan check | Takes no arguments that change limits |
| Reviewer | `templates/reviewer.md` and `templates/plan-reviewer.md` (overrides on the base branch: `.opencode/takt-reviewer.md`, `.opencode/takt-plan-reviewer.md`) | the CLI of `reviewer_tool` (default `opencode run`) | `reviewer_model` (for opencode, e.g. DeepSeek) | Reviews the plan before you see it; reviews the diff against the plan; returns JSON | Does not compare UI with the mockup; read-only |
| You | — | orchestrator chat, PR, panel | — | Tasks, plan discussion and approval, answers to the planner's open questions, `needs human` cases, checking `master` | — |

**Model selection.** The planner's estimate selects the worker's model (`worker_model` and `worker_effort` in `.takt/config.json`: a map by level or one string for all tasks):

| Estimate | When | Default |
| --- | --- | --- |
| `trivial` | simple task without a plan: a mechanical edit by exact instructions | Haiku, effort `high` |
| `simple` | simple task without a plan, or a plan that leaves only routine work | Sonnet, effort `medium` |
| `complex` | a plan whose implementation is itself hard or large (more than about 600 changed lines) | Opus, effort `high` |

A detailed plan removes the architecture decisions, so the worker mostly executes; CI and review catch misses. You can name a model for a task in your message ("let fable write the plan", "worker on opus"): the orchestrator sets `planner_model`, `planner_effort`, `worker_model`, `worker_effort` at intake, or runs `takt model <id> …` for a queued task. The setting applies to sessions that have not started. The orchestrator does not select models itself. Revisit the defaults by `rounds` and `usage` in `task.json` and by `takt stats`.

## 4. Task lifecycle

```mermaid
stateDiagram-v2
    [*] --> new: task enqueued
    new --> planning: free slot + dependencies in review or merged
    new --> designing: interface design asked for + dependencies merged
    designing --> new: designed, a new planner comes next
    planning --> new: the user asks the planner for the design
    planning --> new: blocked by an unmerged dependency; delegate before its merge
    planning --> plan_check: draft PR
    plan_check --> plan_check: reviewer findings → planner
    plan_check --> plan_review: plan check done or failed
    plan_check --> cancelled: PR closed
    plan_review --> plan_review: comment → planner
    plan_review --> approved: plan-approved
    planning --> in_progress: delegate (no plan)
    planning --> ready: planner did it itself
    planning --> done: no repository change
    approved --> in_progress: free slot
    in_progress --> ready: ready_for_review
    ready --> in_review: place in the review queue
    in_review --> ready: queue paused
    in_review --> in_progress: user amendment
    in_review --> merged: approve + CI
    in_progress --> in_progress: session stopped → resume (auto_resume)
    in_progress --> needs_human: session did not resume
    in_review --> needs_human: round limit, error
    needs_human --> in_progress: retry, same session
    needs_human --> in_progress: human replied in the session, it continued
    needs_human --> approved: retry, new worker on the same branch
    new --> cancelled: takt cancel
    in_progress --> cancelled: takt cancel / "Cancel" (sessions stop, PR closed)
    plan_review --> cancelled: PR closed
    merged --> [*]
    done --> [*]
```

**Interface design (`designing`).** A stage before the planner, only when you ask for it: the field `design: true` at intake, the checkbox in the task form, or your words to the planner before its plan is approved (`takt report <id> --role planner --status design --details-file <what it found>`). It needs `ui_preview.command` in `.takt/config.json`; without it the task goes the usual way and takt says why. A task of a goal never has it.

- The designer draws real components in the branch `ai/<id>` and you look at them in the preview. `takt serve <id>` without arguments runs `ui_preview.command` in `ui_preview.dir`; every other process is refused in this stage. On the local panel the preview opens next to the chat of the designer, and a link to it in the chat opens there too.
- The task takes no `concurrency` slot. When the turn of the designer is over, the task is in "Waiting for you": you answer in its chat, as many times as you like.
- You say that the design is ready. The designer commits it and reports `designed` with a note: what is decided, what is rejected, what is left to connect. `takt report` refuses it with uncommitted changes, on another branch or without the note.
- Then a new planner session starts with a clean context. Its first message has the note of the designer and, when an earlier planner sent the task to the design, what that planner found. The plan goes on from the commits of the branch.

Side states: `discussing` (a `kind: discuss` task), `answered` (a `kind: ask` task with an answer), `goal_working` and `goal_waiting` (a `kind: goal` task, section 12a), `needs_human`, `cancelled`.

An interactive session (`kind: session`) goes from `new` straight to `in_progress`: the worker role, agent `takt:session`, no planner. It takes no `concurrency` slot, and a turn that ends without a report is normal there (the session waits for you; takt tells you once and does not nudge it). When you confirm the changes in its chat, it leaves `in_progress` with a PR into `ready_for_review` (usual review and merge) by default, or `done` (optionally with an open PR) if you explicitly ask for it. An ordinary task with `"interactive": true` behaves the same way after `approved`. On the local panel, the docked preview pane opens automatically beside the chat for both `kind: session` and `interactive: true` tasks when a `takt serve` process runs (until collapsed), and `takt serve <id>` falls back from `dev_server` to `ui_preview` when no explicit command is given. A planner, question or discussion session that sees such work reports `--status session`: the task becomes `kind: session`, the planner stops, and the model named for it goes to the worker.

| From | To | Signal | What takt does |
| --- | --- | --- | --- |
| `new` | `planning` | free slot, every `depends_on` in `ready`, `in_review`, `merged` or `done` (publish workflows of a neighbour are not checked), queue not paused. A task whose planner stopped for an unmerged dependency (`deps_wait_merge`) waits for the merge | start the planner, store the session id; the prompt gives each dependency its status (in review: its PR to read) |
| `new` | `designing` | the user asked for the interface design, the project has `ui_preview`, every dependency merged | start the designer; the task takes no slot |
| `designing` | `new` → `planning` | designer report `designed` with its note | end the designer session, start a new planner with the note and the branch |
| `planning`, `discussing`, `answered`, `plan_review` | `new` → `designing` | planner report `design`, only at the user's request and before the approval | keep what the planner found, end its session, start the designer |
| `new` | `in_progress` | task without a plan, interactive session or goal (`goal_working`): free slot, every `depends_on` merged, and published for a neighbour | start the worker (or the goal session) |
| `planning` | `new` | planner report `blocked` while a dependency is not merged | `deps_wait_merge`: the planner starts again after the merge |
| `planning` | `planning` | planner report `self_execute` or `ready_for_review` while a dependency is not merged (and published) | the report goes back to the planner session: write a plan or delegate |
| `planning` | `plan_check` | planner report `plan_ready` with a PR number, `plan_check` is not `off` | run the plan check: the opencode reviewer checks the plan against the repository and the task text, findings go into a PR comment |
| `plan_check` | `plan_check` | the reviewer has findings | wake the planner once: fix the plan or disagree, then `plan_ready` again. The reviewer looks again only while runs < `plan_check_rounds` (default 1) |
| `plan_check` | `plan_review` | no findings; the planner answered; the reviewer did not start or failed; the planner is silent longer than `plan_check_wait_minutes` (20) | event "plan ready" with the plan check result. The check is advisory: it does not hold the plan |
| `planning` | `plan_review` | planner report `plan_ready`, `plan_check: off` | check the PR (open, branch `ai/<id>`, plan marker in the description) and store it; a wrong report goes back to the session |
| `planning` | `in_progress` | planner report `delegate` (simple task) | start the worker without a plan, with the planner's instructions; model by the estimate `trivial` or `simple`. The worker opens its own draft PR if the repository changes. While a dependency is not merged (and published), the task waits in `new` and the worker starts after the merge |
| `planning` | `planning` | planner report `self_execute` (simple, does it itself) | stage stays; the panel and `takt status` show "planner does it itself" at the implementation step |
| `planning` | `ready` | planner report `ready_for_review` (did it itself) | its session becomes the worker session: into the review queue |
| `planning` | `done` | planner report `done` (no repository change) | task done |
| `discussing` | `answered` | planner report `answered`; also the end of the turn that gave the last answer | keep the answer; without a follow-up the task closes after `answered_ttl_hours` |
| `answered` | `discussing` | a new report, a question of the session, or a working session whose turn started after the answer. The rest of the turn that gave the answer does not count | follow the session again |
| `plan_review` | `plan_review` | a new human comment in the PR | wake the planner with the comments |
| `plan_review` | `approved` | label `plan-approved` | the task waits for a worker slot. Approval is refused while the plan has "Open questions" or an amendment the plan does not include yet |
| `approved` | `in_progress` | free slot | start the worker on the PR branch |
| `in_progress` | `ready` | worker report `ready_for_review` | check the PR (open, not draft, branch `ai/<id>`), put it into the review queue (by readiness), free the slot |
| `ready` | `in_review` | a review place is free (`review_concurrency`); with `in_turn`, also no shared files with PRs in review or waiting before it | `auto_review` (default on) and the branch is not behind the base: takt runs `takt review` itself without waking the worker, and wakes it with the result only if work is needed. Otherwise: wake the worker to merge the base branch, push and run `takt review` |
| `in_review` | `ready` | `takt review` returned `paused` | the PR goes back to its place in the queue; the worker is woken after the pause |
| `in_review` | `ready` | an approved PR gets a new commit, or a new review or line comment of a trusted person; the `approved` report is not for the current commit | turn auto-merge off, start a new review round |
| `in_review` | `in_progress` | a user amendment reached the worker | turn auto-merge off, drop the approval, free the review place |
| `in_review` | `merged` | PR merged | free the review place, unblock dependants |
| `in_review` | `needs_human` | `limit_reached`, `no_ci`, a second `error` in a row (the first is retried automatically), session failed, label `needs-human`, `blocked` (a person's "changes requested" is in force on an approved PR), approved PR not merged within `merge_wait_minutes` (60) | free the review place, explain the cause |
| any with a session | same | the session ended its turn without a report | remind it once to report; if that fails, `needs_human` |
| `new`, `planning`, `plan_check`, `plan_review`, `approved` | `needs_human` | a dependency was cancelled or its publish workflow failed | name it; the plan PR stays open |
| `needs_human` | previous stage (`planning` / `in_progress` / `ready`) | label `retry`, panel button or `takt retry` | resume the same session with its context; if that fails, a new worker on the same branch (`approved`) or a new planner (`new`). After the round limit, retry gives `retry_rounds` (2) more rounds |
| queue | paused | usage limit, no base branch on origin, untrusted folder, `takt pause` | start no new sessions, take no PRs into review, merge nothing. Reasons are independent; the queue runs only when none is left. `takt resume` lifts the manual, limit and folder-trust pauses; the others lift when their condition goes |
| queue | review and merge wait | red `master` after a merge | tasks are still planned and implemented; PRs are not reviewed or merged until the `master` build is green. The task that fixes `master` is not held |

**An approval covers one commit, one diff and the input of people known at that moment** (`.takt/<id>/approved.json`). Before the worker of an approved PR gets new work (a CI fix, an amendment, allowed paths, a session you continued), takt turns GitHub auto-merge off and drops the approval. Hold, retry and a new human review turn auto-merge off too, but keep the record: the same diff needs no second review. If auto-merge cannot be turned off, the action waits, an event tells you once for each commit, and every pass tries again.

`concurrency` (default 2) limits planning and implementation sessions. Review runs on top of that limit, up to `review_concurrency` PRs. A session that waits in `ready` takes no slot. A discussion and an interface design take no slot.

The slots are shared between levels: each goal is a level, and all tasks without a goal are one more. A free slot goes to the level that holds the fewest slots; of equal ones, to the level whose last session started the earliest. Inside a level the oldest task is first. A level that has nothing to start gives its share to the others.

## 5. Intake

The orchestrator treats every message as tasks, unless it is a question about the queue or a reply. It reads the current intake rules from `takt status --intake-rules`; `/takt:intake <tasks>` gives the same rules directly. This is the only place where a model decides the scope of the work.

1. `takt doctor --quick`; stop on errors.
2. Kind of request: a discussion (`kind: discuss`), a question about the code (`kind: ask`), a continuation of a recent question or discussion (`takt amend` to that task), or work.
3. If a task cannot be planned as written, 1–3 questions in one message.
4. One task is one PR. By default one message is one task, also a list of small unrelated things: they become a numbered list in one task. Split only if you ask for separate tasks or an item is clearly a feature of its own (a new screen, a new integration, a schema change). Layers, variants and stages of one feature stay one task; if it is too large, the planner proposes a split and you decide. Ids: lowercase Latin letters, digits, hyphens. `depends_on` only when you said so, or the task describes the result of another one (`<project>/<id>` for another project).
5. The orchestrator does not assess complexity: the planner gets every task first. A `complexity: trivial` set by hand still skips the planner.
6. UI tasks get the field `ui`: a Claude Design artboard link or "no mockup". `design: true` only when you asked for the interface design first.
7. `takt enqueue` with the task JSON (`--separate` for two or more tasks).

Only a human sets `allowed_protected_paths` (`takt allow-path` or the panel button), or an app plugin with the right `paths.allow`, and that one only for paths that the task asks for (`paths_by` in `task.json` names the plugin). An agent asks for a path with `takt report … --status blocked|plan_ready --paths '<glob>'`. The panel button, the paths in its dialog and the automatic permission of a goal task or of a task with automatic approval come only from this request and from review findings on protected files: the text of an agent is not searched. A `plan_ready` report replaces the request (without `--paths` it clears it), a `blocked` report adds to it.

## 6. Planner

**Orientation.** Read `docs/ARCHITECTURE.md`, write 3–5 specific questions about the code and 1–2 about external docs, send them in parallel to the explorer and the researcher (Haiku), read the deciding files itself. The strong model asks, the cheap one searches.

**Assessment.** Complex (more than about 200 changed lines or more than 6 files, a new module, a schema or public API change, unclear requirements, a new visual language, several good options): a draft PR with a plan. Simple (an operational task, a typo, an edit of up to about 200 lines at obvious places): no plan; the planner picks the cheaper option in tokens. It delegates to the worker (`--status delegate --complexity trivial|simple`) when there is much mechanical work or its own context is already large. It does the task itself (`self_execute`, then `ready_for_review`) when it already read the files and the edit is small. No repository change ("start the container"): report `done` without a PR.

**Draft PR.** In the task worktree: `takt start-pr <id> --role planner --plan --title … --body-file …`. One command makes the branch `ai/<id>` from the fresh base branch, an empty commit, the push and the draft PR, then frees the branch for the worker (`git switch --detach`). Run again after a failure, it goes on from what is there. Without `--plan` (a simple task) it keeps the branch and reports `self_execute` (planner) or `started` (worker). A UI draft (section 9) is committed as `draft: <id>` and pushed right after it, so it is in the plan PR. The planner also writes notes for the worker (`.takt/<id>/notes.md`: code map, facts, commands, pitfalls); they do not go into the PR. Report: `takt report <id> --role planner --status plan_ready --pr N --complexity simple|complex --details-file <notes>`.

**Plan template in the PR description** (in English, under about 8000 characters; it records decisions, not the code):

```markdown
<!-- ai-plan v1 -->
## Goal and scope
## Open questions
## Acceptance criteria
- [ ] checkable items
## Files
| File | Change |
## Interfaces and data
## Edge cases
## Tests
## UI
## Risks and overlaps
## Implementation order
## Options considered
## Plan change history
## Implementation estimate: simple | complex
```

**Open questions.** A decision that only you can make goes into "Open questions" with options and a recommendation. While the section has items, the plan cannot be approved: the panel shows the questions and "Answer" instead of "Approve plan", `takt approve` refuses, and a `plan-approved` label set in GitHub is removed.

**Split.** If the task is too large for one PR (about 1500 diff lines or independent parts), the plan proposes parts and you decide. On a split the task stays the first part (same id, branch and PR); the planner queues the other parts with `takt enqueue --split-of <id>`.

**How to discuss the plan** — the result always ends up in the PR description:

| Way | When |
| --- | --- |
| The planner's session: "Open session" in the panel | Same day, the context of the code it read is useful |
| `takt session-events <session id> --chat` in a terminal | The same, without the panel |
| A comment in the draft PR — takt wakes the planner | Asynchronous, history in the PR |
| `/takt:discuss <PR>` — a fresh session from the description and comments | Simple plans or a long-idle planner; cheaper than resume |

After a chat discussion, ask the planner to update the PR and report: until it reports, takt treats the plan as under discussion.

**Plan approval** is yours: label `plan-approved`, the panel button, a notification button, or `! takt approve <id>`. Permissions deny this command to agents. There are three exceptions. For a task of a goal (section 12a, `goal_auto_approve`) and a task with automatic approval the takt service itself approves the plan once it has no open questions; no agent can. The third is an app plugin with the critical right `plans.approve`.

**App plugins** decide in your place only with a critical right to which you agreed separately at the install: `plans.approve`, `paths.allow`, `merge` (sends on a PR that stopped at the review or the merge) and `settings.security` (the rules of approval, merge and protected paths, and automatic approval of a task). The checks are those of your own act, and the history of the task and the journal name the plugin. See `docs/plugins.md`.

**Automatic approval** is a flag of one task (`auto_approve` in `task.json`), for the time when you are away. You turn it on: say it to the orchestrator ("approve the current tasks yourself"), use the menu of the task in the panel ("Approve without me"), run `takt auto-approve <id>…` or `--all`, or give `"auto_approve": true` at intake. An app plugin with the right `settings.security` can turn it on too. While it is on:

- the queue approves the plan, after the plan check and only when every amendment is in the plan; a plan that already waits is approved in the next pass. You get no "plan ready" notification;
- a question of the planner or the worker is withdrawn: the agent takes the option that it recommends and records it. Open questions left in the plan wake the planner at most twice, then you are called;
- a protected path that the task asks for is allowed by the rules of a goal task (section 12a): not one from `goal_keep_paths`. A task that already stopped for a path goes on.

The review, its round limit and the merge work as before, and any other stop still calls you. A question in the interface design or in a discussion waits for you: there you take part in the work. A goal, an interactive task and a finished task cannot have the flag; a task that becomes an interactive session loses it. The parts of a split task get it from their task. `--off` keeps what was approved and allowed before. The session of a task cannot turn the flag on: takt refuses the command and the intake field there. This is a barrier against an agent that approves its own plan, not a protection from a hostile one.

## 7. Worker and review

**Turn 1 — implementation.** Switch to `ai/<id>` in its own worktree; read the plan and the planner's notes; implement, changing only the files in the plan; run the build, linter, type check and tests (show only failures); add the sections "Decisions" and "Checks" to the PR; push, `gh pr ready`; report `ready_for_review`; end the turn.

**Turn 2 — review.** If the branch is not behind the base, takt runs the first review itself and wakes the worker only with a result that needs work. Otherwise the worker runs `git fetch`, `git merge origin/<base>` (no rebase, no force push; local checks only after a conflict), pushes, and loops on `takt review --pr N`.

**What one `takt review` call does:**

| Step | Check | If it fails |
| --- | --- | --- |
| 1 | PR is open; auto-merge from an earlier round is turned off | `already_closed`; `error` if auto-merge stays on |
| 2 | Queue is not paused (red `master` does not hold a `base_fix` task) | `paused`: the worker ends its turn, the PR goes back to the review queue |
| 3 | The diff is byte for byte the one the reviewer already approved, apart from line positions (`git patch-id --verbatim`, e.g. after merging the base), and there is no newer amendment | the round limit and the reviewer are skipped; the other checks and the merge run as usual |
| 4 | AI reviews with `<!-- ai-review -->` are fewer than `max_rounds` (plus rounds given by retry) | label `needs-human`, `limit_reached` |
| 5 | No unanswered input of trusted people: PR comments, review texts, comments in review threads. A PR comment starting with `<!-- ai-review-reply -->` answers comments and reviews; a thread is answered by a reply in it or by "Resolve" | `human_input`, no round used; the same unanswered input more than three times — `error` |
| 6 | CI: wait for checks to appear on the fresh commit (`ci_appear_minutes`, 10). No checks at all is not "passed": with `require_ci` (`auto` — if the repository has workflows) it is `no_ci`. A job skipped by an `if` condition is not a check | — |
| 7 | Changed files are outside protected paths (except `allowed_protected_paths`, and for a task of a goal or with automatic approval the paths that takt allowed itself, section 12a) | blocking review without a model call |
| 8 | Reviewer brief on stdin: PR number, round history with threads, amendments, open threads; for a task without a plan, its text and the planner's instructions. The reviewer reads the plan (`gh pr view`) and the diff (`gh pr diff`) itself; only these commands and read-only git are open to it. The project rules and the project's own reviewer instructions come from the base branch, and on opencode and Claude Code the settings of the project do not apply to the reviewer. With opencode, rounds after the first continue the reviewer's session of the last round and get only `git diff <last commit> <new>` (`reviewer_session: continue`; `fresh` — read the PR from scratch every round). Any other `reviewer_tool` CLI runs one read-only one-shot process per round | — |
| 9 | The reviewer runs while CI runs (`review_during_ci`); for opencode: `opencode run --agent takt-reviewer --format json`. Events are read live: session id, usage and cost (`.takt/<id>/reviewer.json`), current action for the panel. No events for `reviewer_idle_minutes` (5) — stop. A reply not in the form: ask the same session to resend it (a one-shot CLI: a new run); up to three attempts | `error` |
| 10 | CI result. The reviewer's answer is published only on green CI; on red CI it is discarded | `ci_failed` with job names and log tails, no round used; `max_ci_fixes` (5) times in a row — `limit_reached` |
| 11 | Normalization: unknown severity → blocking; a finding that cannot be read → blocking, with its raw text; a diff over 30,000 characters without `diff_fully_read: true` → blocking | — |
| 12 | `nit` alone blocks only in the first `nit_rounds` rounds (1) and never in the last round; after that the PR is approved with optional nits | — |
| 13 | Before an approve: input of people and amendments that came during the review | `human_input`, nothing is published |
| 14 | Review in the PR: inline comments on diff lines; a finding outside the diff is attached to the whole file if the file is in the PR. `review_identity: self` — from your account as `COMMENT` (GitHub does not let you approve your own PR); `bot` — from the bot with `APPROVE` / `REQUEST_CHANGES` | — |
| 15 | On approve, under the shared merge lock: queue not paused (`paused`), branch not behind the base (`merge_conflict`: merge the base, push, review again; no second review for the same changes), no new input of people (`human_input`), no "changes requested" of a person in force (`blocked`). Then `gh pr merge --auto --squash --match-head-commit <checked commit>`; without branch protection, `gh pr merge --squash` at once. After auto-merge is enabled the input is read once more, and new input turns it off | `merge_conflict` |

**Statuses for the worker:**

| Status | Action |
| --- | --- |
| `ci_failed` | Fix, tests, push, review again |
| `changes_requested` | Fix all findings (blocking and nit) and the threads in `open_threads`; reply to each: in its thread with `takt reply`, otherwise a comment starting with `<!-- ai-review-reply -->` ("fixed: how" or "disagree: why"); review again |
| `merge_conflict` | Conflict, or the base moved ahead: merge the base branch, resolve, push, review again (the same changes get no second review) |
| `paused` | Queue paused: end the turn, takt wakes the worker later |
| `human_input` | Do what each item asks (a PR comment, a review, a thread, an amendment); reply in the thread for an item with a `comment_id`, otherwise in a PR comment; review again |
| `approved` | Done |
| `blocked` | Approved, but a person requested changes on GitHub: stop. That person approves the PR or dismisses the review, then the task is retried |
| `limit_reached`, `already_closed`, `no_ci`, `error` | Stop, list the open findings and the likely cause |

**Reviewer rules:** blocking is only for bugs, differences from the plan and acceptance criteria, security, data loss, broken contracts, missing behaviour tests for new logic; nits are fixed too but block only in the first round; open threads from earlier rounds get "Accepted: …" (thread closed) or "Not accepted: …"; decisions in "Decisions" are not disputed unless they contradict the plan or cause a bug; a finding rejected with arguments is not raised again without new arguments; tests check behaviour, not the implementation; changes to protected paths outside the plan are always blocking; user amendments are part of the task; UI is not compared with the mockup.

## 8. Merge into master

There is no `integration` branch: an approved PR with green CI goes straight into `master` as a squash merge. What keeps `master` healthy:

- **The merge gate is `takt review`:** it waits for green CI and merges only on an approve verdict. This works without branch protection (not available for private repositories on the free GitHub plan).
- **Branch protection (if available):** required PR and required CI checks, "Require branches to be up to date". Turn on required approval only with `review_identity: bot` — you cannot approve your own PR; do not turn on CODEOWNERS or "Require approval of the most recent push".
- **Review queue:** up to `review_concurrency` PRs in review, shared files included; merge is always one at a time, only from a branch that is not behind `master`.
- **A pause stops the merge too:** `takt review` checks the pause before the review and again before the merge.
- **CI after merge** (`on: push: branches: [master]`, `watch_integration`): if `master` turns red, takt reviews and merges nothing until it is green (planning and implementation go on). With `base_fix: ask` (the default) it reruns the failed jobs (`base_fix_reruns`, 1); when every failed job died on a GitHub network error (`Failed to connect to github.com port 443` and the like in the log of the failed step), it is not the code: no task and no question, the failed jobs are rerun every `base_infra_rerun_minutes` (30) with no limit until the build passes; otherwise, if they fail again it asks the user in a loud notification: add a task `fix-base-<commit>` without a plan (`takt fix-base`; the red branch does not hold that task) or continue review and merge on the red branch (`takt resume --red`; the decision is for this red commit). `base_fix: auto` — it queues the fix task itself and does not ask. `base_fix: off` — no rerun and no question; the two commands work. While a goal is at work (section 12a), `ask` works as `auto`: nobody is there to answer.
- **Start CI/CD by hand:** a click on the CI chip next to the base branch opens the CI/CD window. Each GitHub Actions workflow with `workflow_dispatch` has the button "Run…" there: it opens a form with the inputs of the workflow, and "Run" starts it on the base branch. It works in the local panel and on the server. The workflow file must have the trigger on both the default branch and the base branch, and the user of `gh` must be able to write to the repository. A workflow that only starts by hand never turns the base branch red.
- **Squash merge:** each task is one commit; one `git revert` undoes it.

Trade-off: changes reach `master` before your manual check. Your acceptance happens after the merge, and problems become new tasks or a revert. For a manual merge, turn off auto-merge in the repository settings: the PR stays approved and you merge it; after `merge_wait_minutes` the task goes to "needs human" and closes by itself when the PR is merged.

## 9. UI and design

- **The design system is in the repository:** tokens, base components, a short `design/DESIGN.md`, sync with Claude Design through `/design-sync`. `design/` and `components/ui/` are protected paths.
- **Screens are not committed as one big HTML.** The plan section "UI" links one Claude Design artboard or names the stories of a UI draft; the worker takes the look only from there.
- **A new page or a new look without a design, in a project with Storybook** (a tracked `.storybook/`): the planner writes a draft — the real component in its final place with stories for the main view and the empty, loading and error states, on example data and not connected to the app. It runs Storybook with `takt serve`; the direct links are in the plan section "UI" and in its last message, and they open only on the computer that runs takt. The draft is only for you to look at: it has no approval, and the plan does not wait for your opinion. Remarks go to the PR or the chat, the planner changes the same story. After the plan approval the worker connects this component, and the stories stay in the project.
- **A new page without a design, in a project without Storybook:** the planner makes a mockup with `/design`, you adjust it on the canvas or by comment. If the session has no Design tools, the plan says so and you make the mockup. The worker does not guess the style from neighbouring pages; without the draft or the artboard it reports `blocked`.
- **The reviewer does not compare UI with the mockup:** only discipline in the diff — components from `components/ui/`, no hard-coded colours or inline styles, the required states exist.
- **Visual acceptance is yours.** Differences become one `simple` task "UI fixes for screens X, Y".
- **Models:** Opus where the design is born; cheaper models where it is applied.

## 10. takt: service, monitor, sessions, panel

**Holder** is the program `takt-holder` that keeps one session: it runs the agent CLI (Claude Code through the Claude Agent SDK), writes the event log and the state of the session to files, and takes messages, answers and the stop of a turn. Each session has its own holder. It closes after `session_idle_minutes` without a turn (the conversation stays on disk) and survives a restart of the service, not a shutdown; the next message starts it again.

**Service and monitor.** The takt service runs the queues of all projects in `~/.takt/projects.json`: one background process per user (`takt up`, optionally autostart at login). It also serves the shared panel. The plugin monitor (`takt run --events`, only in an orchestrator chat in a terminal: Claude Code starts no plugin monitors for a session without its own interface) starts the service if it is missing or older than the plugin, and relays events to the chat by `notify`: `answers` (default, only answers to questions), `important`, `all`, `none`. Every `tick_seconds` (45) the service makes one pass per project: read the records of the sessions and PR labels, apply transitions, start sessions, update usage. Events that need you (plan ready, needs human, a session waits for a reply, pause, batch done) go to system notifications (`desktop_notify`) and the panel. Before a session starts, `task.json` gets a `launching` mark, so a failure between the start and storing the id does not create a duplicate. If the base branch is missing on origin, the queue pauses and continues when the branch appears or `base_branch` is fixed; `takt init` takes `base_branch` from the default branch on origin.

**Usage limit.** A session that hits the 5-hour or weekly limit ends its turn with "You've hit your session limit · resets …". takt reads this from the session log, pauses the queue until the reset time (plus two minutes; `rate_limit_pause_minutes` (30) if the time is unknown) and remembers the stopped sessions. When the pause ends (or you press "Resume queue"), takt wakes each of them to continue where it stopped.

**Permission at a limit.** `limits_approval` in `~/.takt/config.json` (Settings → Limits in the panel; off by default) sets a percent for each window of a subscription: `{ "claude": { "five_hour": 80, "week": 60 }, "opencode": { "month": 90 }, "codex": { "week": 85 } }`. When the use reaches it, no project starts an agent turn on that subscription: no launch, no wake, no review round. This is not a pause of the queue: tasks on other subscriptions go on, running turns and rounds finish, and a merge without an agent turn is done. A held step is neither started nor failed: it takes no retry, nudge or resume, does not move the task to `needs_human`, and the next pass does it again from the same data; the task carries the mark `limit_hold` (subscription, role, since when). Only "Allow the work" in the panel or switching the threshold off ends the hold; the reset of the window, missing usage data, a restart and `takt resume` do not. A hold of Codex also ends when Codex reports an account without subscription limits (an API key); a missing login or a failed read does not end it. The use of Codex comes from `takt-holder codex-limits` (every 5 minutes while Codex is enabled) and from the running Codex sessions. The permission is valid until the reset of the windows it was given for. The holds are in `~/.takt/limits/approval.json`, written only by the service.

**Worktrees.** Each task works in `.takt/worktrees/<id>`. `worktree_setup` commands run there once in the background after the first session starts. `worktree_keep_hours` (1) after the task ends (merged, done or cancelled), with no session working or waiting for your answer and no review running, takt removes the worktree, one at a time per project. The branch `ai/<id>` stays; uncommitted work goes to `git stash`; the conversation stays and "Open chat" shows it. `0` — remove at once, below zero — keep. Sessions of a finished task are kept `session_keep_days` (14) after its end and after the last turn in them; one with an open question stays until you answer.

**Commands:**

| Command | Purpose |
| --- | --- |
| `takt init` / `doctor` | Prepare the repository / check the environment |
| `takt status [--active] [--json]` | Queue state; `--active`: only the unfinished tasks, with their links |
| `takt stats [--days N] [--json]` | Needs-human causes, review rounds, time by stage, cost |
| `takt approve <id>` | Approve the plan |
| `takt auto-approve <id>…` / `--all` / `--off` | Automatic approval of tasks: the queue approves their plans, the agents decide their questions (section 6) |
| `takt retry <id>` | Retry a task in `needs_human` |
| `takt allow-path <id> <glob>…` | Allow protected paths for a task (human only; also the paths that takt never allows a goal task itself) |
| `takt amend <id> <text>` / `--file F` | Amend a running task: its current session gets the amendment, also mid-work through a hook |
| `takt after <id> <other>` | Start a task after another one (`<project>/<id>` for another project) |
| `takt serve <id> [-- <command>]` / `--list` / `--stop` | A long-running process of a task (dev server) apart from the session: a free port for `{port}`, the URL in the panel; the service restarts it and stops it when the task is finished |
| `takt model <id> [--planner M] [--designer M] [--worker M] [--planner-effort E] [--designer-effort E] [--worker-effort E]` | Model and effort of a task; `default` — the project setting |
| `takt cancel <id>… [--keep-pr]` | Cancel tasks at any stage: stop their sessions, close the PR (the branch stays) |
| `takt pause [reason]` / `resume` | Pause the queue: no new sessions, running ones finish their turn |
| `takt resume --red` / `fix-base` | Red base branch: continue review and merge on it / add a task that fixes it |
| `takt up [--open] [--autostart]` | Start the service (all projects and the panel), add the current project |
| `takt down` / `takt stop` | Stop the service and the panel; `takt up` continues |
| `takt projects` / `forget [path]` | Service projects / remove a project |
| `takt ui [--open] [--detach]` / `app` / `chat` | Open the panel / install it as an app / chat with the project coordinator |
| `takt tick` | One pass by hand |
| `takt enqueue`, `report`, `review`, `reply` | Commands for agents |

**Panel.** The service serves it at `http://127.0.0.1:8765/` (port `ui_port` in `~/.takt/config.json`, `0` — no panel), one for all projects: on top, what waits for you in all projects (approve plan, answer, retry, open session); below, each project with its own pause and a task board by stage; token usage, 30-day statistics, the event feed; the console in the right column (tabs with the chats of task sessions, the reviewer and the coordinator); the "Settings" tab with General (interface language), Version and updates, Tools (the agent CLIs of the computer, with a first-run wizard), Project defaults, takt server, Session console and Limits. Who searches the code (`explorer`) and the reviewer's tool, model and effort are in the project settings. It listens only on loopback; actions need the page token. The interface language (panel, notifications, queue events, CLI output) is `lang` in `~/.takt/config.json`: `en` or `ru`, English by default (an installation from before the setting stays Russian); `TAKT_LANG` overrides it. In Claude Desktop, open the panel in the Browser pane through the `takt` entry in `.claude/launch.json` (added by `takt init`). `takt statusline` gives a status line.

**How to stop:** queue pause — the button or `takt pause`; service and panel — `takt down`; a running turn — the stop button of its chat; all sessions of a task — `takt cancel <id>`.

## 11. Plugin and repository setup

**Plugin contents:** agents `orchestrator`, `planner`, `worker`, `explorer`, `researcher`; planner rules in `prompts/`; skills `intake`, `resume`, `discuss`, `ui`; the monitor; hooks (environment check, amendment delivery, search guard); templates for the repository. The plugin is text only: its hooks, monitors and MCP server call the .NET app `takt` from `PATH` (the CLI, the queue, the review round and the panel, built from `dotnet/`).

**Install:**

```bash
claude plugin marketplace add /path/to/takt-marketplace
claude plugin install takt@takt-local
```

**Repository setup:**

1. `gh auth login` with your account: by default (`review_identity: self`) review and merge use it. A separate bot is needed only if GitHub must require approval: then `review_identity: bot`, a bot account with Write access and its token (Contents, Pull requests, Issues — read/write) in `~/.config/ai-review/token` or `REVIEW_BOT_TOKEN`.
2. Settings → General: Allow squash merging (and Allow auto-merge with branch protection). Protecting `master` is optional, as in section 8.
3. `! takt init` in a Claude Code session at the repository root: `.takt/config.json`, reviewer templates, `ci.yml`, `ARCHITECTURE.md`, permissions for the sessions, the Desktop panel entry, labels.
4. In `.takt/config.json`: `base_branch` (default `master`), `reviewer_tool` (default `opencode`) and, optionally, `reviewer_model` (for opencode, from `opencode models`; empty: the default model of the CLI); or pick them in the project settings of the panel. For the interface design: `ui_preview.command`, for example `npm run storybook -- --port {port}`, with `ui_preview.dir` and `ui_preview.notes` when needed.
5. Fill `ci.yml` with the real build and tests, also on `push` to `master`; make the job a required check.
6. Add allow rules for the project's build and tests to `.claude/settings.json`, or the sessions wait for permission.
7. Open `claude` in the repository interactively once and accept folder trust.
8. `! takt doctor`.

**Main settings in `.takt/config.json`** (defaults from `DEFAULT_CONFIG`): `concurrency` (2), `tick_seconds` (45), `base_branch`, `permission_mode` (`auto` — the Claude Code classifier approves safe actions, `deny` rules still apply; `acceptEdits` — ask for each command outside `allow`), `planner_model` / `planner_effort` (`opus` / `medium`), `worker_model` / `worker_effort` (map by level or one string), `reviewer_model`, `planner_cache_ttl` / `worker_cache_ttl` / `reviewer_cache_ttl` (`""` — as Claude Code decides; `5m`, `1h`), `review_identity` (`self`), `plan_check` (`advisory`; `off`), `plan_check_rounds` (1), `plan_check_wait_minutes` (20), `max_rounds` (5), `retry_rounds` (2), `nit_rounds` (1), `reviewer_session` (`continue`; `fresh`), `reviewer_idle_minutes` (5), `reviewer_timeout_minutes` (45), `auto_review` (`true`), `review_during_ci` (`true`), `review_concurrency` (2), `review_shared_files` (`together`; `in_turn`), `max_ci_fixes` (5), `merge_wait_minutes` (60), `require_ci` (`auto`), `ci_appear_minutes` (10), `ci_timeout_minutes` (45), `auto_resume` (1), `background_idle_minutes` (30), `notify` (`answers`), `desktop_notify` (`true`), `rate_limit_pause_minutes` (30), `watch_integration` (`true`), `base_fix` (`ask`; `auto`, `off`), `base_fix_reruns` (1), `base_infra_rerun_minutes` (30), `worktree_keep_hours` (1), `session_keep_days` (14), `goal_model` (`opus`), `goal_effort` (`high`), `goal_max_rounds` (10), `goal_auto_approve` (`true`), `goal_keep_paths` (secrets, agent settings, payments, `infra/`), `worktree_setup` (`[]`), `protected_paths`. Global settings in `~/.takt/config.json`: `ui_port` (8765), `lang`, `prices`, `tray`, `limits_approval` (off).

## 12. Your work day to day

1. Open the orchestrator chat: the panel's "Give a task" button or `takt chat` in the repository. The service runs the queue, so the chat does not have to stay open. A chat that you start in a terminal (`claude --agent takt:orchestrator`) also relays events at once.
2. Write the tasks: `1) … 2) …` (or `/takt:intake …`).
3. On "plan ready", discuss the plan, answer its open questions and approve it.
4. A question about the code ("where do we …", "how does … work"): a `kind: ask` task; a planner session (`ask_model`, Sonnet) answers, the answer comes as an event and is in the panel. Ask for a change after that and the orchestrator passes it to the same session (`takt amend`), which writes the plan. Stay silent and the question closes after `answered_ttl_hours` (24).
5. Discuss an idea before a plan ("let us discuss how to …"): a `kind: discuss` task in an Opus session (`discuss_model`, `discuss_effort`). Talk to it in its session ("Open session" in the panel). It creates a PR only when you agree: a plan, several tasks through `takt enqueue`, or a result without a task.
6. During the work: ask the orchestrator ("how is the batch?"). Amend a running task through the orchestrator, the "Amend" button, `takt amend <id> …` or a PR comment. In the plan stage the planner gets it. During implementation and review the worker gets it: mid-turn after its next tool call (plugin hook), or by a wake-up, and then a task in review goes back to implementation (auto-merge is disabled). `takt review` checks the input of people before the round, before an approve and at the merge, so an amendment that arrives during review cannot be merged past. If the PR merged before the amendment arrived, an event tells you: queue it as a new task.
7. On "needs human" the orchestrator and the panel explain the cause: fix the plan and retry, or settle the disagreement with the reviewer yourself.
8. Check `master` after merges; findings become a new batch.
9. After a reboot: with autostart nothing is needed; without it, `takt up` or `/takt:resume`. The monitor resumes interrupted sessions itself.

## 12a. Goals: work towards a result unattended

A goal (`kind: goal`) is a result to reach, not one change: "a notes app with sign-in and sync, go on until it works". You give it and leave, for example overnight. The orchestrator recognises such a message and queues one goal task (`goal_rounds` in the task sets its own number of rounds).

1. **Goal session.** An Opus session (`goal_model`, `goal_effort`, agent `takt:planner`) starts without a `concurrency` slot. It studies the project, writes checkable acceptance criteria, and queues the first round: 1–5 ordinary tasks with `takt enqueue --goal <id>` (a new repository starts with the skeleton and CI). It reports `takt report <id> --role planner --status round` with its notes (`.takt/<id>/goal-notes.md`) and ends its turn; the goal is `goal_waiting`.
2. **Round.** The tasks of the round go the usual way (planner, worker, review, merge), with two differences: their sessions are told that nobody answers questions until the morning, and **the queue approves their plans itself** (`goal_auto_approve`, default on). A plan with open questions is not approved: the planner is woken to decide them itself (the recommended option, recorded in "Options considered"); after two such wakes the task goes to "needs human". "Plan ready" events of these tasks give no system notification.
3. **Round result.** When every task of the round is finished or stopped (a task that only waits for a stopped one counts as stopped), takt wakes the goal session with the result: each task, its PR, the reason of a stop, and its notes. It checks the base branch against the criteria and queues the next round (it may `takt cancel` a stuck task and queue a replacement), or reports `done` (the goal is reached: notification, final report in the task), or `blocked` (it needs you).
4. **Limits.** At most `goal_max_rounds` (10) rounds; then the goal waits for you, and Retry gives as many again. An amendment to the goal reaches its session and changes its course. Cancelling the goal stops its session; tasks already queued keep running.

**What takt repairs without you.** A goal is at work while it decides or waits for its round and is not on hold.

- **Red base branch.** With `base_fix: ask` the fix task is added without a question and belongs to the goal (of several goals, the oldest). After 3 fix tasks without a green build in between, takt asks you again. `base_fix: off` stays off.
- **Protected paths.** A path that a task of the goal asks for (after a stop, in its session, or in its plan) is allowed by takt itself, kept apart from your permissions (`goal_allowed_paths` in `task.json`) and recorded in the history and the events. `goal_keep_paths` names the paths that only you allow: by default `.takt/**`, `.claude/**`, `.opencode/**`, `**/*.env*`, `**/payments/**`, `infra/**`. The check is per file, so a wide pattern does not open them. `["**"]` turns the automatic permission off. The setting is changed only on the computer of the project.
- **Stopped tasks.** The first stop because of a tool, a session that died or is silent, or a stuck review: the queue retries the task after 2 minutes. Any other stop, or the next one, wakes the goal session at once, also in the middle of a round: it finds the cause and reports `takt report <goal> --role planner --status resolve --details-file <file>`, a JSON list of `{"task", "action", "note", "paths"}` with the action `retry`, `allow_paths` or `leave`; it can also cancel the task and queue a replacement. The service checks each decision again and refuses what is outside the limits. A task gets at most 2 automatic retries, by the queue and the goal session together; your Retry starts the count over.
- **Left to you.** A task that a person stopped (the `needs-human` label, "changes requested"), one without retries left, one that the goal session leaves to you or does not decide. Only then does "needs human" come as a notification; until then the event is `goal_stop` and the board says who handles the stop.

The panel shows the goal on the board with its round ("round 2 of 10: running a, b"); its tasks carry the mark "goal <id> · round N". "Batch finished" comes once, when the goal ends.

## 13. Trial run on a test repository

A private repository with a small project and real tests in CI. To save tokens: `concurrency: 1`, `max_rounds: 2`, Sonnet for planning.

1. **Service and monitor:** after the first task, `takt status` without "monitor not running" and a live panel.
2. **Simple task without a plan** — the planner delegates it or does it itself; the whole path to the merge without you and without hanging on permissions.
3. **Complex task with discussion** — plan check comment, talk with the planner, PR comment, wake-up, plan update, approval.
4. **Review queue** — two tasks on one file at `concurrency: 2`: both are reviewed at once; the second to merge merges the base branch in and gets another round only on a conflict or changed neighbouring lines. With `review_shared_files: in_turn` the second waits for the first.
5. **Dependency** — B's planner starts when A goes to review and reads A's PR; B's worker does not start before A is merged.
6. **Protected paths** — a task that edits `ci.yml` is blocked without a reviewer call.
7. **Red CI** — `ci_failed` without using a round.
8. **needs_human and retry** — stop the worker, retry from the panel.
9. **Stop and recovery** — `takt down`, `takt up` or `/takt:resume`.

Tests cover the queue and the review gate with fakes for `claude` and `gh` (no network, no models): `dotnet test` in `dotnet/`.

Where to look for causes: `.takt/events.jsonl` → `.takt/<id>/log.jsonl` → `report.json` and `review.json` → the session's chat (`takt session-events <session id> --chat`).

## 14. Subscription and usage rules

takt does not read or pass on subscription tokens and does not call the API directly: it runs the official `claude` binary that you signed in to yourself, through the Claude Agent SDK. The [Claude Code rules](https://code.claude.com/docs/en/legal-and-compliance) allow a user to sign in to the unmodified binary with their own subscription, and they name the Agent SDK beside Claude Code when they speak of the limits of the plans. What is forbidden is different: a product that offers claude.ai sign-in or passes requests through the plans of its users, a tool that collects or passes on subscription tokens, and running other people's tasks through your subscription. The rules do not name a local program like takt, which offers no sign-in and starts your own Claude Code for your own tasks; for products they ask for an API key. The other grey area is volume: the limits of Pro and Max assume ordinary, individual use, so concurrency stays at 1–2. This is a reading of the published rules, not legal advice; ask Anthropic support to confirm your own case.

## 15. Caveats

| Caveat | What it means |
| --- | --- |
| The Claude Agent SDK is made for one version of Claude Code | An older Claude Code is refused (`takt doctor` shows it); all of it is in `holder/src/claude.ts` and `dotnet/src/Aiflow.Tools/Sessions/ClaudeHolderCli.cs` |
| Plugin monitors run only in a chat in a terminal | The chats of the panel and of `takt chat` get no monitor lines: the coordinator reads `takt status --active` on every message. A chat continued with `claude --resume` does not start the monitor again |
| Sessions are local | Shutdown stops them; the service resumes stopped and lost sessions (`auto_resume`, once in a row by default) |
| The service is an ordinary user process | Shutdown stops it: with `takt up --autostart` it starts at login, otherwise `takt up` or `/takt:resume`; all state is in `.takt/`, so it continues where it stopped |
| Each monitor line costs orchestrator tokens | By default only answers to questions are relayed; the rest goes to notifications and the panel |
| Plugin `userConfig` values do not reach agent commands | Settings are in `.takt/config.json`; the bot token (`bot` mode) is in a file or an environment variable |
| Deny rules can be bypassed on purpose | In `self` mode agents use your `gh`, and only deny rules (`gh pr merge`, `gh api`) and instructions keep them from merging past review. The hard boundary is `bot` mode with required approval in branch protection |
| GitHub accepts inline comments only on diff lines | `takt review` checks lines against the hunks; other findings are attached to the file or go into the review text |
| Merge without an intermediate branch | Acceptance happens after the merge; protection is CI, the review queue, the red-`master` hold, and squash for revert |
