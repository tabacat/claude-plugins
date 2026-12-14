# Ported to .NET

What of the Python engine (`plugins/aiflow/scripts/`) is ported to `dotnet/`, by the module map of section 4 of
`docs/aiflow-dotnet-plan.md`. A change to a ported Python module is repeated in C# in the same PR, with a test.

## Modules

| Python module | .NET project | Status |
| --- | --- | --- |
| `aiflow_core.py` | `Aiflow.Core` | partly. Interface language (`lang`, `forget_lang`, `L`, `LDict`, `aiflow_home`) → `Lang`, `LDict`, `AiflowPaths`; `BUILD`, `_manifest_version`, `in_plugin_cache` → `BuildInfo` (`Current`, `ManifestVersion`, `InPluginCache`). Time (`now`, `iso`, `parse_iso`, `after`, `age_minutes`) → `Time`. `read_json`, `write_json`, JSON lines → `PyJson`. `pid_alive`, `boot_time`, `process_start`, `owner_alive` → `ProcessInfo`. `run_tree`, `run`, `kill_tree` → `ProcessRunner`. `glob_to_re`, `path_matches` → `Globs`. `AiflowError`, `TickBusy`, `TaskErrors` → `AiflowError.cs`. States, kinds, stations, pauses (`STAGES`, `STATION`, `KINDS`, `TERMINAL`, `PAUSE_*`, `STAGE_LABEL`, `TASK_ID_RE`, `base_fix_mode`, `queue_pauses`, `kept_pauses`, `blocking_pauses`, `kept_pause_text`, `visited_stations`, `step_spans`, `step_finder`, `is_interactive`, `holds_no_slot`, `is_direct`) → `TaskStates`. `DEFAULT_CONFIG`, `NOTIFY_KINDS` and the other notification sets, `notify_level`, `should_notify`, `notify_status` → `Settings`. `EFFORTS`, `MODEL_FIELDS`, `by_complexity`, `check_model_field`, `planner_choice`, `worker_choice`, `context_choice`, `unknown_model_note` → `Models` (`MODEL_NAME_RE` → the private `Models.ModelName`). Plugin paths (inbox, plugin root, scripts, templates, prompt files) → `AiflowPaths`. `VERSION`, `install_rank` → `BuildInfo.Version`, `BuildInfo.InstallRank`. `need`, `repo_root` → `ProcessRunner.Need`, `ProcessRunner.RepoRoot` (with `ProcessRunner.Which` for `shutil.which`); `NO_WINDOW` → `CreateNoWindow` in `ProcessRunner`. CI (`CI_PASS`, `CI_FAIL`, `CI_RERUN_STATUSES`, `CI_CONTEXT_STATUS`, `BASE_CI_FAIL`, `CI_RUN_URL_RE`, `ci_summary`, `ci_job`, `ci_checks`, `base_ci_summary`, `ci_text`) → `Ci` (`Pass`, `Fail`, `RerunStatuses`, `ContextStatus`, `BaseFail`, `RunUrlRegex`, `Summary`, `Job`, `Checks`, `BaseSummary`, `CiText`). Amendments (`active_amendments`, `moved_amendments`, `amend_marker`, `amend_marker_n`, `unplanned_amendments`, `amendment_numbers`) → `Amendments` (`Active`, `Moved`, `Marker`, `MarkerNumber`, `Unplanned`, `Numbers`). `QUESTIONS_HEADING_RE`, `plan_questions`, `approve_plan` → `PlanApproval` (gh through `IPlanGh`). Protected paths (`PATH_ASK_RE`, `DENIED_RE`, `PATH_NAMED_RE`, `requested_paths`, `wanted_paths`, `apply_allowed_paths`) → `ProtectedPaths`. `WHAT_TO_DO`, `REVIEW_ACTIONS`, `HUMAN_CODES`, `HUMAN_CODE_WORDS`, `short_reason` → `HumanCodes` (`WhatToDo`, `ReviewActions`, `Codes`, `CodeWords`, `ShortReason`). Comments and markers (`MARKERS`, `HUMAN_MARKER`, `AMEND_MARKER`, `BOT_LOGINS`, `is_human_comment`, `LIMIT_RE`, `LIMIT_LOG_TAIL`, `LIMIT_HITS_MAX`) → `Comments`. `after_merge_rerun` → `AfterMerge.AfterMergeRerun`. GitHub and version helpers (`GITHUB_REPO_RE`, `SHA_RE`, `known_marketplaces_file`, `github_repo_of`, `marketplace_repo`, `version_info`) → `VersionInfo` (`version_info` → `VersionInfo.Of`). `difflib.get_close_matches` → `Py.CloseMatches`. `LABEL_SPECS`, `label_spec` → `Labels.Specs`, `Labels.Spec`. The `gh` account (`GH_LOGIN_RE`, `gh_account_for`, `gh_token`, `GH_TOKEN_TTL`, `_gh_tokens`, `is_gh`, `gh_account_env`) → `GhAccount` (`LoginRegex`, `For`, `Token`, `TokenTtlSeconds`, `ForgetTokens`, `IsGh`, `Env`); the account layer of `run_tree` → `ProcessRunner.RunTree` (the start itself is `ProcessRunner.Start`, the injectable form of a process run is the delegate `RunProcess`). `GH_NET_SAFE`, `GH_NET_ANY`, `GH_RETRY_DELAYS`, `gh_is_read`, `gh_with_retry` → `GhRetry` (`NetSafe`, `NetAny`, `Delays`, `IsRead`, `WithRetry`). `desktop_opencode`, `opencode_exe`, `opencode_major` (with `_OPENCODE_MAJOR`), `opencode_private` → `Opencode` (`Desktop`, `Exe`, `Major`, `ForgetMajors`, `Private`). `need` and the `version_info` group of amendment 1 of `dotnet-tools` were ported by `dotnet-core-rest` (see above). The engine setting (`ENGINES`, `engine`, `dotnet_expected`) is not ported |
| `aiflow_task.py` | `Aiflow.Core` | ported: the keys of `class Task`, `HISTORY_KEYS`, `SESSION_KEYS` → `TaskKeys` (a constant and an XML doc per key; the data stays `JsonObject`) |
| `aiflow_store.py` | `Aiflow.Core` | ported: `Store` → `Store`, `FileLock` → `FileLock`, `write_report` → `Reports.WriteReport`, `normalize_task` → `TaskIntake.NormalizeTask`, `stale_settings` → `Settings.StaleSettings`, `sync_queue`, `state_dir`, `migrate_state_dir` → static members of `Store` |
| `aiflow_events.py` | `Aiflow.Core` | ported, except `adapters()` (agentation, → `dotnet-hooks`): `SEEN_KEEP`, `created_ts`, `task_dirs`, `route`, `seen_key`, `was_seen`, `submit` → `Events` |
| `aiflow_tools.py` | `Aiflow.Tools` | ported: `Claude` → `IClaude`, `Claude` (`Claude.Create(root)` finds `claude` as `__init__`; `agents`, `launch`, `resume`, `logs`, `stop`, `attached`, `rm`, `_short_id`), `settled_session`, `recent_agents`, `_AGENTS` → `Claude.SettledSession`, `Claude.RecentAgents`; `SESSION_SETTINGS`, `dedupe_path`, `claude_env` and its plugin `bin` pattern → `ClaudeEnv` (`SessionSettings`, `DedupePath`, `Env`, `PluginBinRegex`); `attach_running` → `AttachProbe.Running`; `latest_commit`, `update_plugin` → `PluginUpdate`; `PR_FIELDS_QUERY`, `check_from_graphql`, `pr_from_graphql` → `PrGraphql` (`FieldsQuery`, `CheckFromGraphql`, `PrFromGraphql`); `failed_tests`, `failed_excerpt`, `unittest_name` and the log patterns → `FailedTests` (`Of`, `Excerpt`); `GH` → `IGh` (extends `IPlanGh`), `GH` (`GH.Create(root)`; every method, `GITHUB_STATUS_URL`, `OUTAGE_COMPONENTS`, `LABEL_MISSING_RE`); `gh_repo` → `GH.GhRepo` |
| `aiflow_usage.py` | `Aiflow.Tools` | ported: `PRICES`, `CACHE_WRITE_5M`, `CACHE_WRITE_1H`, `price_table`, `model_price`, `usage_cost`, `priced` → `Prices` (`BuiltIn`, `CacheWrite5M`, `CacheWrite1H`, `Table`, `ModelPrice`, `UsageCost`, `Priced`; a price is the record `Price`). `TOKEN_KINDS`, `CYCLE_ROLES`, `add_usage`, `cache_hit_rate`, `reviewer_runs`, `reviewer_usage`, `task_usage`, `coordinator_sessions`, `track_coordinator`, `collect_coordinator_usage`, `coordinator_state`, `done_note`, `task_cycles`, `task_steps`, `task_tokens`, `task_tokens_by_role` → `Usage` (`TokenKinds`, `CycleRoles`, `Add`, `CacheHitRate`, `ReviewerRuns`, `ReviewerUsage`, `TaskUsage`, `CoordinatorSessions`, `TrackCoordinator`, `CollectCoordinatorUsage`, `CoordinatorState`, `DoneNote`, `TaskCycles`, `TaskSteps`, `TaskTokens`, `TaskTokensByRole`). `MESSAGE_CHARS`, `session_messages`, `message_usage`, `last_words`, `transcript_usage`, `transcript_age_minutes`, `transcript_written_at`, `transcript_path`, `pending_background`, `tool_line`, `subagent_files`, `subagent_calls`, `transcript_messages`, `subagent_messages` → `Transcripts` (`MessageChars`, `SessionMessages`, `MessageUsage`, `LastWords`, `Usage`, `AgeMinutes`, `WrittenAt`, `Path`, `PendingBackground`, `ToolLine`, `SubagentFiles`, `SubagentCalls`, `Messages`, `SubagentMessages`; the private helpers `_file_msgs`, `_transcripts`, `_transcript_file` → the private `FileMessages`, `TranscriptFiles`, `TranscriptFile`; their caches are emptied by `ForgetCaches`). `reset_time`, `last_api_error`, `limit_error`, `transient_api_error`, `TRANSIENT_API_RE` → `ApiErrors` (`ResetTime`, `LastApiError`, `LimitError` gives the record `LimitHit`, `TransientApiError`). `opencode_db`, `opencode_messages` → `OpencodeMessages` (`Db`, `Messages`; SQLite through `Microsoft.Data.Sqlite`) |
| `aiflow_prompts.py` | `Aiflow.Queue` | not ported |
| `aiflow_dispatcher.py` | `Aiflow.Queue` | not ported |
| `review.py` | `Aiflow.Queue` | not ported |
| `aiflow_view.py` | `Aiflow.View` | not ported |
| `aiflow_ui.py` (HTTP part) | `Aiflow.Web` | not ported |
| `aiflow_actions.py` | registry: `Aiflow.Web`; handlers: `Aiflow.Service` | not ported |
| `aiflow_service.py` | `Aiflow.Service` | not ported |
| `aiflow_serve.py` | `Aiflow.Service` | partly: the read part (`serve_path`, `entries`) → `ServeFile` in `Aiflow.Core`, used by `dotnet-dispatch-flow`; starting and stopping dev servers → `dotnet-service` |
| `aiflow_pwa.py` | `Aiflow.Service` | not ported |
| `aiflow_tray.py` | `Aiflow.Service` | not ported |
| `aiflow_mcp.py` | `Aiflow.Service` | not ported |
| `aiflow_agentation.py` | `Aiflow.Service` | not ported |
| `aiflow_node.py` | `Aiflow.Service` | not ported |
| `aiflow.py` | `Aiflow` | partly: `--version`; `up --hub` starts the hub. Every other command answers "not ported" with exit code 1. `doctor` (with the engine line `engine_check`) is not ported |
| `search_guard.py` | `Aiflow` | not ported; the wrapper `bin/aiflow-guard` calls it as `aiflow hook search-guard` |
| `write_fence.py` | `Aiflow` | not ported |
| `prompt_hook.py` | `Aiflow` | not ported; the wrapper `bin/aiflow-prompt` calls it as `aiflow hook prompt` |
| `inbox_hook.py` | `Aiflow` | not ported; the wrapper `bin/aiflow-inbox` calls it as `aiflow hook inbox` |

## Wrappers

`plugins/aiflow/lib/engine.sh` and `lib/engine.cmd` choose the engine for the commands in `plugins/aiflow/bin/`
(see `dotnet/README.md`). Temporary routing to remove when the command is ported:

- `aiflow doctor` under the `dotnet` engine: the wrapper finds or downloads the binary, then runs the Python
  `aiflow.py doctor` with `AIFLOW_DOTNET_BIN=<binary>` (the engine line shows it). When the .NET CLI ports `doctor`,
  remove this routing from both wrappers and port the engine line (`engine_check`, `engine`, `dotnet_expected`).

## Tests

| Python tests | xUnit | Not ported, and why |
| --- | --- | --- |
| `test_lang.py` | `Aiflow.Core.Tests/LanguageTests`: `test_english_by_default_and_the_setting_switches` → `EnglishByDefaultAndTheSettingSwitches`, `test_env_overrides` → `EnvOverrides`; added: `UnknownOrBrokenSettingIsEnglish`, `ChangedFileIsReadAgainWithoutForget`, `ForgetDropsTheCachedLanguage`, `LDictGivesTheTextOfTheLanguage` | `test_installation_from_before_the_choice_stays_russian`, `test_new_installation_is_english`: they check `settle_lang` of the service start (`aiflow_service.py`), ported with `dotnet-service`. The setting in the ported tests is written to `config.json` directly, not through `set_lang` (service code) |
| — | `Aiflow.Core.Tests/BuildTests` (manifest version, folder in the plugin cache, `dev`, plugin root lookup) | Python has no test of `BUILD` |
| — | `Aiflow.Tests/CliTests` (`--version`, `up` with and without `--hub`, other commands, no arguments) | — |
| `test_dispatcher.py` `StateDir` | `Aiflow.Core.Tests/StateDirTests`: `test_old_folder_works_until_the_project_moves` → `OldFolderWorksUntilTheProjectMoves`, `test_move_waits_for_running_tasks` → `MoveWaitsForRunningTasks` | — |
| `test_dispatcher.py` `OldSettings` | `Aiflow.Core.Tests/OldSettingsTests`: `test_old_defaults_are_named` → `OldDefaultsAreNamed`, `test_each_advice_is_given_once_and_the_settings_stay` → `EachAdviceIsGivenOnceAndTheSettingsStay` | `test_service_tells_about_them_in_the_panel_once` checks the service start (`aiflow_service.py`) → `dotnet-service` |
| `test_dispatcher.py` `TaskSchema` | `Aiflow.Core.Tests/TaskSchemaTests`: `test_a_new_task_has_only_described_keys` → `ANewTaskHasOnlyDescribedKeys`; added: `KeysAreThePythonTaskFields` (`TaskKeys.All` equals the fields of `class Task` in `aiflow_task.py`) | `test_every_key_the_code_touches_is_described`, `test_every_described_key_is_in_the_code`: AST tests of the Python source, they stay Python-only |
| `test_dispatcher.py` `TaskDates` | — | all three tests call `aiflow_view.py` → `dotnet-view` |
| `test_events.py` | `Aiflow.Core.Tests/EventsTests`: `Route` → `TaskBranchPathAndPortFindTheirTask`, `SingleInteractiveTaskIsTheFallback`, `EventOlderThanTheTaskOrAFinishedTaskGetsNothing`; `Submit` → `RepeatOfAKeyIsNotDelivered`; added: aliases, empty text, wake, project, relative path, a path through a linked folder, `CreatedTs`, `SeenKey` | `Endpoint` (HTTP `/api/events`) → `dotnet-web-modes`/`dotnet-service`; `NotifyCli` (`aiflow notify`) → `dotnet-cli`; the hook adapter test → `dotnet-dispatch-sessions`; the old seen file test (service start) → `dotnet-service` |
| `test_ci_checks.py`, `test_version_update.py` | `Aiflow.Core.Tests/CiTests` (`ci_summary`, `ci_job`, `ci_checks`, `base_ci_summary`, `ci_text`), `VersionInfoTests` (`github_repo_of`, `marketplace_repo`, `version_info`, `install_rank`) | the dispatcher and update action tests → `dotnet-dispatch-flow`; their `ToolsTests` → `Aiflow.Tools.Tests/ToolsTests` (see below); `pr_from_graphql` → `Aiflow.Tools.Tests/GhTests.PrFromGraphqlFlattensTheChecks`; `LinesFromGraphql` (the dispatcher) → `dotnet-dispatch-flow` |
| `test_dispatcher.py` (the `aiflow_core` helpers) | `Aiflow.Core.Tests/CoreHelpersTests` (plan questions and `approve_plan`, amendments, `short_reason`, `LIMIT_RE`, protected paths, `is_human_comment`, `after_merge_rerun`, `get_close_matches`, `unknown_model_note`), `RussianTextTests` (the texts with `AIFLOW_LANG=ru`) | `PlanQuestions`, `RateLimit`, `NeedsHuman`, `BlockedSessionSaysWhy` (dispatcher behaviour) → `dotnet-dispatch-sessions`; `ReviewerModelName`, `SkippedJobsInTheSummary`, `Stats` → `dotnet-review`/`dotnet-view`; `UpdateActionsTests`, `VersionRouteTests` → `dotnet-dispatch-flow`; the helper tests that run through the Dispatcher or the CLI (`AmendmentNotInThePlanYet`, `AfterMerge*`, `UsageLimitInTheJournal`, `InReview`) → the task of their module |
| `test_amend_moved.py` | `Aiflow.Core.Tests/CoreHelpersTests` (`moved_amendments`, `amendment_numbers`) | the dispatcher part → `dotnet-dispatch-sessions` |
| `test_gh_account.py` | `Aiflow.Core.Tests/CoreHelpersTests`: `Labels.test_approval_fails_loudly_when_the_label_cannot_be_set` → `ApprovalFailsLoudlyWhenTheLabelCannotBeSet` (with `approve_plan`, fake `IPlanGh`). `Aiflow.Core.Tests/AccountTests`: the 6 tests of `Account` → `AccountIsFoundFromTheRootAndFromAWorktree`, `BadLoginIsIgnored`, `GhCallsGetTheProjectToken`, `OtherCommandsAndProjectsWithoutAnAccountAreUntouched`, `ExplicitTokenWins`, `AccountNotSignedInStopsGhInsteadOfUsingTheActiveOne`. `Aiflow.Tools.Tests/LabelsTests`: `Labels` 1-3 → `AMissingLabelIsCreatedAndSet`, `AnExistingLabelIsSetWithoutCreating`, `AFailureIsAnErrorNotSilence` (on a fake `RunProcess`) | `Reviewer` (`review.py`) → `dotnet-review`; `SessionHook` (`aiflow.py gh-env`) → `dotnet-cli` |
| `test_session_launch.py` | `Aiflow.Tools.Tests/LaunchTests`: `test_new_and_resumed_sessions_do_not_fork` → `NewAndResumedSessionsDoNotFork`; added: a failed launch, resume in a folder that is gone, `agents` (noise before the JSON, settled sessions, `recent_agents`), its error, `logs`, `settled_session` | — |
| `test_opencode2.py` | `Aiflow.Core.Tests/PickTests`: the 4 tests of `Pick` → `PathIsUsedWithoutDesktop`, `DesktopCliWinsOverPath` (Windows only, as in Python), `ExplicitPathInTheConfigWins`, `PrivateServerOnlyForOpencode2` | `Events` (`review.py`) → `dotnet-review` |
| `test_dispatcher.py` `ContextWindow` | `Aiflow.Core.Tests/ContextWindowTests`: tests 1-2 → `WindowIsSetForEachRole`, `ZeroLeavesTheDefaultWindowAndLimitsApply` (`Models.ContextChoice`) | `test_launch_passes_the_window` (the dispatcher) → `dotnet-dispatch-sessions` |
| `test_dispatcher.py` `FailedBuildLog` | `Aiflow.Tools.Tests/FailedBuildLogTests` (taken from the list of `dotnet-review`): all tests → `TheFailedTestIsTakenNotTheSummariesOfThePassed`, `LogWithoutKnownMarksGivesItsEnd`, `LogThatGhDidNotGive`, `FailedTestsAreNamedShortly`, `UnittestSummaryIsNotATestName`, `UnittestFailureGoesFirstWithItsTraceback`; added: plurals of five and more, a long name, the excerpt budget | — |
| `test_version_update.py` `ToolsTests` | `Aiflow.Tools.Tests/ToolsTests` (taken from the row of `dotnet-dispatch-flow`): `LatestCommitParsesLsRemote`, `LatestCommitFailureRaises`, `UpdateRunsBothCommandsInOrderAndStopsOnFailure` | — |
| `test_cache_hit.py` `Helper` | `Aiflow.Tools.Tests/UsageTests.CacheHitRate` | — |
| `test_transcript.py` `Transcript` | `Aiflow.Tools.Tests/TranscriptTests`: `test_messages_without_thinking_and_tool_output` → `MessagesWithoutThinkingAndToolOutput`; the `transcript_path` check of line 95 → `PathIsTheTranscriptOfTheSession`; added: `transcript_usage` (streaming, `seen`, subagents, steps), `last_words`, the age, `tool_line` | the rest of the file (the panel list, `/api/transcript`, `/api/script_log`) → `dotnet-view`/`dotnet-service` |
| `test_session_list.py` `OpencodeMessages`, `SubagentTranscript` | `Aiflow.Tools.Tests/OpencodeMessagesTests` (`NewFormat`, `OldFormat`, `UnknownSession`; the database is built in the test), `SubagentTranscriptTests` (`AgentCallLinksToTheSubagentLog`; added: `WithoutTheOldSessionTheCallHasNoLink`) | the other classes of the file (the session list of the panel) → `dotnet-view` |
| `test_dispatcher.py` `Cost` | `Aiflow.Tools.Tests/PricesTests`: `PriceDependsOnModelAndCache`, `ModelIsMatchedByTheLongestPrefix`, `OwnPricesFromTheGlobalConfig`; added: `PricedAddsTheCostAndNamesModelsWithoutAPrice` | — |
| `test_daily.py` `test_finished_tokens_by_role` (the `task_tokens_by_role` check) | `Aiflow.Tools.Tests/UsageTests.TaskTokensByRoleSumToTaskTokens`; added: `UnknownRoleIsTheWorkerAndAnOldRecordBelongsToItsModel`, `AddSumsCostsAndCycles`, `TaskCyclesByRole`, `TaskStepsHaveMinutesHumanMinutesAndCyclesByRole`, `DoneNoteIsTheLastNoteOfTheMoveToDone`, `ReviewerUsageHasTheReportedCostAndCyclesBySteps`, `CoordinatorChatIsTrackedAndItsUsageCollected` | the daily stats themselves (`aiflow_view.py`) → `dotnet-view` |
| — | `Aiflow.Tools.Tests/ApiErrorsTests` (`reset_time` with and without a date, a zone with summer time, an unknown zone, no match; `limit_error`, `transient_api_error`, `last_api_error` after a later turn), `PendingBackgroundTests` (a notified, a stopped and a running command) | Python tests these through the dispatcher → their behaviour there goes with `dotnet-dispatch-sessions` |
| `test_session_list.py`, `test_cache_hit.py`, `test_daily.py`, `test_transcript.py` (the rest) | — | the `aiflow_view` tests → `dotnet-view`; `CoordinatorUsage` → `dotnet-dispatch-sessions`; the HTTP tests (`/api/transcript`, `/api/script_log`, `/api/daily`) → `dotnet-service`; `test_cache_hit` `Panel` checks `ui.html` text only: not ported |
| — | `Aiflow.Core.Tests/GhHelpersTests` (`gh_token` cache and its time, an account that is not signed in, `is_gh`, `gh_is_read`, `gh_with_retry` safe/any/hanging read); `Aiflow.Tools.Tests/GhTests` (`prefetch` in batches of 20, `lines_batch` missing vs null, the repository slug, `push_runs`/`last_push_run`, `outage`, `behind`/`pr_files`/`runners`, `pr_from_graphql`, `infra_failure`), `ClaudeEnvTests` (`dedupe_path`, `claude_env` drops the plugin `bin`, `attach_running` on both forms of the process list), `FakesAndGuardTests` (the real-tool guard, `FakeClaude`, `FakeGh`) | unit tests of the new types |
| — | `Aiflow.Tools.Tests/CommandLines/CommandLineTests` with `CommandLines/command_lines.py` | the command lines of both engines: program, arguments, folder, time limit and `GH_TOKEN` (presence), `PATH`, `GIT_TERMINAL_PROMPT`, for every `Claude` and `GH` method that starts a program, `gh_repo`, `gh_token`, `opencode_major`, `latest_commit`, `update_plugin` and `attach_running` (Windows and POSIX). Skipped without Python 3.10+, fails without it when `AIFLOW_REQUIRE_PYTHON=1` (CI) |
| `test_settings_loading.py` | — | not ported: it checks `ui.html` only |
| — | `Aiflow.Core.Tests/PyJsonTests`, `TimeAndGlobTests`, `ModelsAndStatesTests`, `StoreTests`, `ProcessRunnerTests` | unit tests of the new types; the expected JSON texts are the output of Python's `json.dumps` |
| — | `Aiflow.Core.Tests/Compat/EngineCompatTests` with `Compat/engine_driver.py` | both engines on the same files: byte-identical JSON, tasks, queue and config; each reads the other's tasks, events, commands and reports; a lock of one holds the other, a dead owner's lock is taken over. Skipped without Python 3.10+, fails without it when `AIFLOW_REQUIRE_PYTHON=1` (CI) |
| every other `plugins/aiflow/tests/test_*.py` | — | not ported: their modules are not ported yet |

## Known divergences

- `aiflow up --hub` without `--foreground` runs the hub in the foreground the same as with it. Python `up` starts the
  local service in the background; the hub always runs in the foreground (Docker).
- `aiflow` without a command prints the usage and `the following arguments are required: cmd` like argparse, but the
  usage line is shorter: it does not list the Python commands, which are not ported.
- `BUILD` when `version` in `plugin.json` is not a string: Python takes `str(value)` of any truthy value, .NET takes the
  JSON text of a number (`1.0` stays `1.0`, `1e2` stays `1e2`, Python gives `100.0`; `0` gives `0`, for Python it is no
  version), `True` for `true` and nothing for an array or an object. Real manifests have a string version.
- `normalize_task` takes the time once: `created_at`, `state_at` and the `at` of the first history entry are always
  equal. Python calls `iso()` three times, and a second boundary between the calls gives different values.
- `parse_iso` reads what the engine writes (a date, a time with `T` or a space, a fraction up to 6 digits, `Z` or an
  offset `±HH:MM`/`±HHMM`); other forms of `datetime.fromisoformat` (week dates, `24:00`, offsets with seconds) are
  null.
- `read_json` of a file with a UTF-8 BOM, or with bytes that are not UTF-8, is null; Python is null for the BOM too, and
  for invalid UTF-8 raises `UnicodeDecodeError`. `NaN`, `Infinity` and `-Infinity` in a file are not read (null);
  Python reads them as floats. The engine never writes them.
- A float is written as Python's `repr` (shortest round trip, exponent below `1e-4` and from `1e16`), an integer with
  all its digits; `-0` is `0`, `1E+2` is `100.0`, as in Python. Checked against Python output in `PyJsonTests` and
  `EngineCompatTests`; a value at the edge of `double` precision may differ in the last digit.
- `FileLock.acquire` on a file that another process is deleting (Windows "delete pending") tries again 20 times and
  then raises; Python raises `PermissionError` at once. A lock file with an empty body is waited for by the age of the
  file on the real clock, not by the injected clock.
- `queue.json` or `config.json` that holds JSON but not an object is read as `{}`; Python fails on it.
- `str.strip` and .NET `Trim` differ for the characters U+001C..U+001F (Python strips them, .NET does not).
- `ProcessInfo.ProcessStart` is Windows-only, as in Python; `kill_tree` is `Process.Kill(entireProcessTree: true)`
  instead of `taskkill /T` and `killpg`.
- `Events.Route` resolves a path with `Path.GetFullPath`, which collapses `..` before links are followed;
  `Path.resolve` follows a link first. A link loop or another error while resolving means "not inside" (Python raises
  for a loop in strict cases).
- `Py.CloseMatches` sorts equal scores by the ordinal order of UTF-16 code units; Python compares code points. Only
  words with characters above U+FFFF can differ.
- Test helpers: `tests/helpers.py` (`FakeClaude`, `FakeGh`, the guard against real `claude`, `gh`, `opencode`,
  `opencode-cli`) → the library `tests/Aiflow.Testing` (`FakeClaude`, `FakeGh`, `ToolGuard`, `RecordingRunner` for
  the `mock.patch` of `run`, `TestPython`). The guard works through `ProcessRunner.Refuse`: a refused program is "not
  found" for `Which`, `Need`, `Start` and `Run`. The account layer of `RunTree` runs before the guard, as in Python.
- `gh_token` and `opencode_major` start their program with `ProcessRunner.Start` (no `gh` account layer), as Python's
  `subprocess.run`; a test passes its own `RunProcess`. The retry pause of `gh_with_retry` is an injectable
  `Action<TimeSpan>`, the token cache takes a `TimeProvider`, `GH.Outage` an `HttpClient`, `Opencode.Exe` a `which`
  function: tests neither wait nor go to the network.
- The version pattern of `opencode_major` matches the ASCII digits `[0-9]`; Python's `\d` also takes other Unicode
  digits, which `opencode --version` never prints.
- `aiflow_usage`: `session_messages` takes `since` as a `DateTimeOffset`, not epoch seconds; `limit_error` gives the
  record `LimitHit` (Python a dict with a `datetime` under `reset`). Folders and files of `glob` go in ordinal order
  (Python: the order of the file system, ordinal on NTFS): of several main transcripts the first is the main one.
- `reset_time` with a zone name finds it with `TimeZoneInfo.FindSystemTimeZoneById` (IANA names work on Windows and
  Linux); a wall time in a gap of the zone takes the offset of the day before, an ambiguous one the larger offset (as
  Python's `fold=0`). An unknown zone falls back to the fixed local offset at the moment said, as Python's
  `astimezone()`. The digits of the pattern are `[0-9]` (Python's `\d` takes other Unicode digits too).
- Values that Python would crash on are skipped: a usage record, a run or a history entry that is not an object, a
  token count that is a string of no number (`int()` raises; here 0). The engine never writes them.
- `round(x, n)` in `coordinator_state` and `task_steps` is `Math.Round` half to even on the binary value; Python
  rounds the exact decimal value, so a value at the very edge (`x.x5` that is not exact in binary) can differ in the
  last digit.
- opencode's database is opened with `Pooling=False`: the file is not held after the read (Python's `sqlite3`
  closes it too).
- Errors in Python: none found.
