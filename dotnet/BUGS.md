# Bugs of the Python engine found during the port

**This journal is closed.** The Python engine is removed from the repository; the entries below are history, and the
rules below no longer apply. A bug of the .NET engine is fixed with its test like any other bug.

Each entry is a bug that the Python engine had while the port was running. The .NET engine must not have it.
An entry says what went wrong, how Python was fixed, where the fix is in C# and which test holds it in both engines.

Rules:

- A fix of a bug in a Python module adds an entry here in the same PR.
- If the module is already ported (`PORTED.md`), the same PR fixes C# and adds the C# test (plan, section 5).
  Otherwise the entry has "C#: not ported yet", and the task that ports the module fixes it there and updates the entry.
- `switch` checked that no entry is left with "C#: not ported yet" or "C#: open". A fix that the human defers is
  written as "C#: deferred by the human — task <id>".

## 1. Workers ignored the project's protected paths

- **What happened.** The project had `protected_paths: []`. A worker still stopped with
  `protected path .github/workflows/dotnet.yml` and waited for a human: its rules (`agents/worker.md`) listed the
  default protected paths as text (`.github/`, configs, lock files, migrations), and nothing told it the project's own list.
  The review used the setting; the worker did not.
- **Fix.** The prompts of the worker, of a task without a plan and of an interactive session name the project's list and
  the paths the task may change, or say that the project has none (`protected_note`). The rules no longer list paths.
- **Python:** `aiflow_prompts.protected_note`; test `test_dispatcher.ProtectedNote`.
- **C#:** `Prompts.Search.cs` `ProtectedNote`. Ported.
- **Lesson.** Rules of an agent never copy a value of the configuration: the prompt carries the value.

## 2. A plan of a goal task was never approved after an addition

- **What happened.** During the plan check another task's planner added an addition to the task (`aiflow amend`). The queue
  woke the planner with it and set `revising` ("the planner is revising the plan"). The planner reported `plan_ready`;
  the plan check stage consumed that report, but only the plan review stage cleared `revising`, and it never saw the
  report again. With `revising` set the queue does not approve, so the plan of a goal task waited for a human all night.
- **Fix.** Every stage that consumes a planner's `plan_ready` clears `revising`.
- **Python:** `aiflow_dispatcher.adv_plan_check`; test
  `test_goal.Goal.test_plan_revised_during_the_plan_check_is_still_approved_by_the_queue`.
- **C#:** `Dispatch/Dispatcher.Plan.cs` (plan check). Ported.
- **Lesson.** A flag set by one stage and cleared by another is cleared wherever the event that ends it is consumed.

## 3. A conflicting PR was reported as "no CI"

- **What happened.** A PR got a conflict with the base branch after another PR was merged. GitHub runs no
  `pull_request` workflow for a conflicting PR, so no check appeared. The review round waited 10 minutes, pushed an
  empty commit "Start CI again", waited again and called a human with "no CI check appeared", though the worker only had
  to merge the base branch.
- **Fix.** Before it waits for the checks, the round asks GitHub for `mergeable`. `CONFLICTING` ends the round at once
  with `merge_conflict`, which goes back to the worker; the round is not spent.
- **Python:** `review.pr_conflicting`, used in `main` before `checks_appear`; test
  `test_review.ReviewMain.test_conflict_goes_back_to_the_worker_without_waiting_for_ci`.
- **C#:** `Review/MergeHelpers.PrConflicting`, used in `ReviewRound` before `ChecksAppear`; test
  `ReviewMainTests.ConflictGoesBackToTheWorkerWithoutWaitingForCi`. Ported.
- **Lesson.** "No CI" has a cause on GitHub's side that the queue can read; read it before asking a human.
- **Again.** The read before the wait answered `UNKNOWN`: right after a push or a merge into the base GitHub computes
  `mergeable` later. The round waited for checks that could not come. Now `mergeable` is read on each turn of the wait
  for the checks (`CiChecks.ChecksAppear`, its `onWait`); test
  `ReviewMainTests.ConflictThatGithubReportsLateEndsTheWaitForCi`.

## 4. A CI job that never gets a runner kept the queue in a loop

- **What happened.** The `publish` job for `osx-arm64` on `macos-latest` was not acquired by a GitHub runner
  ("The job was not acquired by Runner of type hosted even after multiple attempts"). It failed after 15 minutes without a
  failed step. The queue took it for a runner failure: it rerun the job on every PR and paused the queue on every merge
  to master ("master is red"), again and again.
- **Fix (CI).** macOS is not built: it is not needed. CI builds win-x64, linux-x64 and linux-arm64 only.
- **Fix (queue).** The reruns of a job without a failed step are counted per project and per job in
  `.aiflow/ci_infra_reruns.json`, shared by the review round and the base-branch check; a new task or a new commit does
  not reset them, a green build does. After 3 reruns of a job the review round ends with `limit_reached` (a human, the
  label needs-human) instead of a rerun, and the base-branch check neither reruns nor pauses, but tells the human once
  (the event `ci_no_runner`). A runner failure no longer counts in the `ci_failed` streak.
- **Python:** `aiflow_store.infra_reruns` and helpers, `review.main` (`ci_gate`), `review.forget_passed_jobs`,
  `aiflow_dispatcher.runner_never_comes`, `GH.infra_jobs`; tests
  `test_review.ReviewMain.test_runner_failure_is_rerun_up_to_the_limit_and_then_goes_to_a_human`,
  `test_review.ReviewMain.test_runner_reruns_are_counted_for_the_project_and_a_red_ci_between_does_not_reset_them`,
  `test_dispatcher.BaseFix.test_job_without_a_runner_stops_at_the_limit_and_the_human_is_told_once`.
- **C#:** `CiInfraRecord` (Aiflow.Core), `Review/ReviewRound` (CI gate), `Review/CiChecks.ForgetPassedJobs`,
  `Dispatch/Dispatcher.BaseFix.RunnerNeverComes`, `IGh.InfraJobs`; tests
  `ReviewMainTests.RunnerFailureIsRerunUpToTheLimitAndThenGoesToAHuman`,
  `ReviewMainTests.RunnerRerunsAreCountedForTheProjectAndARedCiBetweenDoesNotResetThem`,
  `BaseFixTests.JobWithoutARunnerStopsAtTheLimitAndTheHumanIsToldOnce`, `StreakTests.RunnerRecordFileIsWrittenAsPythonWritesIt`.
  C#: fixed.
- **Lesson.** A count that must survive tasks and commits is kept where they all see it, not in one task.

## 5. The hub served an old panel

- **What happened.** The hub took `ui.html` from a pinned commit of the plugin (vendoring). Until somebody moved the pin
  and rebuilt the image, the hub showed an old panel.
- **Fix.** The hub is in this repository and builds the panel from the same commit (`hub-move`; since `app-install`
  the panel files are in `src/Aiflow.Web/Panel/`); one web server serves both modes (plan, section 6).
- **C#:** fixed by the design.

## 6. A PR with more than 300 files could not be reviewed

- **What happened.** A PR added the expected outputs of the parity tests: 487 files. GitHub gives no diff of such a PR
  (`gh pr diff`: HTTP 406, "the diff exceeded the maximum number of files (300)"). The review round takes the diff
  and the list of files from `gh pr diff`, so it ended with "tool failure" twice and called a human. The reviewer could
  not read the diff either: its brief told it to call `gh pr diff`.
- **Fix.** When GitHub refuses the diff for its size, the round takes it from the working copy
  (`git diff origin/<base>...<head>`, the same as the PR shows), and the brief tells the reviewer to read the diff from
  git and not to read generated files line by line. Another failure of `gh pr diff` is still an error.
- **Python:** `review.pr_diff`, `build_brief(local_diff=True)`; tests
  `test_review.ReviewMain.test_diff_of_a_pr_with_too_many_files_comes_from_git`,
  `test_reviewer_of_a_pr_with_too_many_files_reads_the_diff_from_git`.
- **C#:** `Review/MergeHelpers.PrDiff`, `ReviewTexts.BuildBrief(localDiff: true)`; tests
  `CiChecksTests.DiffOfAPrWithTooManyFilesComesFromGit`, `ReviewerOfAPrWithTooManyFilesReadsTheDiffFromGit`. Ported.
- **Lesson.** A limit of an outside service is an input of the code, not a "tool failure": the queue has the same data
  locally.

## 7. The root help shows `==SUPPRESS==` lines

- **What happened.** `aiflow.py` hides service sub-commands (`gh-env`, `service`, `url`, `setup-worktree`,
  `after-merge`, `drop-worktree`, `review-plan`, `intake-rules`) with `help=argparse.SUPPRESS`. argparse does not drop
  such a sub-command from the list of `aiflow -h`: it prints its name with the help text `==SUPPRESS==`, one line each.
  The user sees eight lines of internal names with a placeholder instead of a description.
- **Python:** open, not fixed in this port (the port does not change Python). A fix would build the sub-parsers of the
  hidden commands without `help=` and remove their entries from the choices list of the help, or set a custom `metavar`.
- **C#:** the parser in `Args/` leaves a sub-command with hidden help out of the list, so the help shows only the
  commands a user calls; the hidden commands still parse. Test `CliHelpTests.HiddenCommandsAreNotListed`. Fixed.
- **Lesson.** A placeholder value of a library (`SUPPRESS`) is checked in the output, not only in the code that sets it.
