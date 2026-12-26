namespace Aiflow.Core;

/// <summary>
/// The keys of a queue task, <c>.aiflow/&lt;id&gt;/task.json</c>. The code works with a task as a <c>JsonObject</c>;
/// this is the list of its keys, what each means and who writes it. A test keeps <see cref="All"/> and the constants
/// together.
/// </summary>
public static class TaskKeys
{
    // -- set when the task is added (aiflow enqueue)

    /// <summary>Also the branch <c>ai/&lt;id&gt;</c> and the folder <c>.aiflow/&lt;id&gt;/</c>.</summary>
    public const string Id = "id";

    public const string Title = "title";

    /// <summary>The task text from the user.</summary>
    public const string Text = "text";

    /// <summary>The user's messages word for word, when the coordinator retold them in <c>text</c>.</summary>
    public const string UserMessage = "user_message";

    /// <summary>task | discuss | ask | session | goal.</summary>
    public const string Kind = "kind";

    /// <summary>The worker works with the user in its session (always for kind session).</summary>
    public const string Interactive = "interactive";

    /// <summary>How many independent small items the task has.</summary>
    public const string Items = "items";

    /// <summary>Whose merge it starts after: <c>&lt;id&gt;</c> or <c>&lt;project&gt;/&lt;id&gt;</c>.</summary>
    public const string DependsOn = "depends_on";

    /// <summary>A link to the design artifact of a task with an interface; goes to the parts when split.</summary>
    public const string Ui = "ui";

    /// <summary>The user asked for the stage "interface design" before the planner (only kind task, not of a goal).</summary>
    public const string Design = "design";

    /// <summary>What the planner found before it sent the task to the designer.</summary>
    public const string DesignBrief = "design_brief";

    /// <summary>The designer's note: decided, rejected, left to connect.</summary>
    public const string DesignNotes = "design_notes";

    /// <summary>When the designer finished: the stage does not start again unless a planner reports <c>design</c>.</summary>
    public const string DesignDoneAt = "design_done_at";

    /// <summary>The model for this task instead of the project setting.</summary>
    public const string PlannerModel = "planner_model";

    public const string PlannerEffort = "planner_effort";

    /// <summary>The context window size of the planner's session in tokens.</summary>
    public const string PlannerContext = "planner_context";

    public const string DesignerModel = "designer_model";

    public const string DesignerEffort = "designer_effort";

    public const string DesignerContext = "designer_context";

    public const string WorkerModel = "worker_model";

    public const string WorkerEffort = "worker_effort";

    public const string WorkerContext = "worker_context";

    /// <summary>Protected paths a person allowed to this task.</summary>
    public const string AllowedProtectedPaths = "allowed_protected_paths";

    public const string CreatedAt = "created_at";

    /// <summary>The id of the original task, when this is a part of a split into several PRs.</summary>
    public const string SplitOf = "split_of";

    /// <summary>The parts this task was split into (it is the first).</summary>
    public const string SplitInto = "split_into";

    /// <summary>A task of a goal: the id of the goal; the queue approves its plan.</summary>
    public const string Goal = "goal";

    /// <summary>A goal task: its round; the goal itself: the last round added.</summary>
    public const string GoalRound = "goal_round";

    /// <summary>A goal: its own number of rounds instead of the setting.</summary>
    public const string GoalMaxRounds = "goal_max_rounds";

    /// <summary>A goal: rounds given by Retry after they ran out.</summary>
    public const string GoalExtraRounds = "goal_extra_rounds";

    /// <summary>A goal: its rounds (round, at, summary, tasks).</summary>
    public const string GoalLog = "goal_log";

    /// <summary>How many times the queue woke the planner of a goal task to answer the plan questions itself.</summary>
    public const string GoalQuestionWakes = "goal_question_wakes";

    /// <summary>The plan questions of a goal task stayed after that: it waits for a person.</summary>
    public const string GoalQuestionsLeft = "goal_questions_left";

    /// <summary>
    /// Protected paths aiflow itself allowed to this task of a goal; the files of <c>goal_keep_paths</c> stay closed.
    /// </summary>
    public const string GoalAllowedPaths = "goal_allowed_paths";

    /// <summary>A goal: the fix tasks for a red base branch since the last green build.</summary>
    public const string GoalBaseFixes = "goal_base_fixes";

    /// <summary>How many times the queue or the goal session retried this stopped task; a person's Retry resets it.</summary>
    public const string GoalRetries = "goal_retries";

    /// <summary>
    /// The task stopped and aiflow handles the stop: at, code, by (queue: it retries; goal: the goal session decides),
    /// told_at (the goal session has it).
    /// </summary>
    public const string GoalStop = "goal_stop";

    /// <summary>A goal: the actions of its session that the queue refused, for the next prompt to it.</summary>
    public const string GoalRefused = "goal_refused";

    // -- where the task is now

    /// <summary>The stage: <see cref="TaskStates.Station"/> and <see cref="TaskStates.SideStates"/>.</summary>
    public const string State = "state";

    /// <summary>When it came to the stage; also moves when a session is woken.</summary>
    public const string StateAt = "state_at";

    /// <summary>The last <see cref="TaskStates.HistoryKeep"/> transitions.</summary>
    public const string History = "history";

    /// <summary>The board steps the task went through (the history may be cut).</summary>
    public const string Stations = "stations";

    public const string Pr = "pr";

    /// <summary>trivial | simple | complex: the planner's estimate.</summary>
    public const string Complexity = "complexity";

    public const string PlanApproved = "plan_approved";

    /// <summary>"self": the planner does the task itself, without a worker.</summary>
    public const string Route = "route";

    /// <summary>What the planner does itself: a line for the panel.</summary>
    public const string RouteNote = "route_note";

    /// <summary>The planner did it itself and leads the review of its PR.</summary>
    public const string SelfExecuted = "self_executed";

    /// <summary>No plan: the worker works by the planner's instructions.</summary>
    public const string Direct = "direct";

    /// <summary>Those instructions.</summary>
    public const string Brief = "brief";

    /// <summary>The task fixes a red base branch; the pause does not hold it.</summary>
    public const string BaseFix = "base_fix";

    /// <summary>The answer to a question (kind ask): summary, details, at.</summary>
    public const string Answer = "answer";

    // -- sessions

    /// <summary>By role: planner, designer, worker.</summary>
    public const string Sessions = "sessions";

    /// <summary>A session is starting: role, name, at; if the start breaks, it is found by its name.</summary>
    public const string Launching = "launching";

    /// <summary>Tokens used by the sessions and the reviewer.</summary>
    public const string Usage = "usage";

    /// <summary>A session waits for a person's answer: sid and its last words.</summary>
    public const string Waits = "waits";

    /// <summary>The worktree setup by <c>worktree_setup</c> commands: wanted, pid, at, dir, status.</summary>
    public const string Setup = "setup";

    /// <summary>The attached files (<c>.aiflow/&lt;id&gt;/files</c>) were deleted or there were none.</summary>
    public const string FilesDropped = "files_dropped";

    /// <summary>The after_merge commands: wanted, from, scripts, pid, at, status, done_at.</summary>
    public const string AfterMerge = "after_merge";

    // -- session reports (aiflow report)

    /// <summary>The rid of the last handled report.</summary>
    public const string ReportSeen = "report_seen";

    /// <summary>The rid before it: the fallback when GitHub did not answer.</summary>
    public const string ReportPrev = "report_prev";

    /// <summary>How many times in a row a role's report was rejected (wrong PR).</summary>
    public const string Bounced = "bounced";

    /// <summary>How many times a role was reminded that its turn ended without a report.</summary>
    public const string Nudged = "nudged";

    /// <summary>How many times in a row a role's session was resumed without a person.</summary>
    public const string AutoResumed = "auto_resumed";

    /// <summary>Ids of background commands the session hung on and was continued anew.</summary>
    public const string HungJobs = "hung_jobs";

    /// <summary>How many usage-limit pauses in a row one session gave: sid, n.</summary>
    public const string LimitHits = "limit_hits";

    /// <summary>The session stopped on the usage limit: sid, role, at; it is woken after the reset.</summary>
    public const string LimitStopped = "limit_stopped";

    /// <summary>
    /// The next step of the task waits for the user's permission to spend a subscription: provider, role, at
    /// (<see cref="Aiflow.Core.LimitHolds"/>); it goes when the step is not held any more.
    /// </summary>
    public const string LimitHold = "limit_hold";

    /// <summary>API connection failures by session: sid → n (in a row), error_at.</summary>
    public const string ApiRetries = "api_retries";

    // -- plan

    /// <summary>The plan review by another model: phase, runs, pid, result.</summary>
    public const string PlanCheck = "plan_check";

    /// <summary>Up to which PR comment the planner has seen the discussion.</summary>
    public const string PlanSeenAt = "plan_seen_at";

    /// <summary>The planner's open questions from the plan: the plan is not approved with them.</summary>
    public const string PlanQuestions = "plan_questions";

    /// <summary>The task pause (aiflow hold): at, reason, auto_merge_on (not turned off yet); the queue does not move it.</summary>
    public const string Hold = "hold";

    /// <summary>The time of the planner's last plan_ready report.</summary>
    public const string PlanAt = "plan_at";

    /// <summary>"Plan ready" is not told yet: waits until the amendment is in the plan.</summary>
    public const string PlanOwed = "plan_owed";

    /// <summary>The planner was woken by a comment and revises the plan.</summary>
    public const string Revising = "revising";

    /// <summary>The plan was approved while the planner revised it: since when it waits.</summary>
    public const string ApproveHold = "approve_hold";

    /// <summary>
    /// The attached folders at the planner launch: normalised path → last modification (ISO UTC); the reviewer marks a
    /// folder changed after it.
    /// </summary>
    public const string FolderTimes = "folder_times";

    // -- the user's amendments and PR comments

    /// <summary>Amendments: n, text, source, author, at, delivered_at.</summary>
    public const string Amendments = "amendments";

    /// <summary>Already told that an amendment came after the merge.</summary>
    public const string AmendLostTold = "amend_lost_told";

    /// <summary>Up to which PR comment the search for amendments has looked.</summary>
    public const string CommentsSeenAt = "comments_seen_at";

    /// <summary>Older comments are the plan discussion: the code review does not touch them.</summary>
    public const string CommentsFloor = "comments_floor";

    /// <summary>The ids of outside accounts' comments already told by a <c>foreign_comment</c> event; every id, no cap.</summary>
    public const string ForeignTold = "foreign_told";

    // -- commands of the panel and the CLI

    /// <summary>
    /// The <c>cid</c> of the last command whose repeat would add something (<c>amend</c>, <c>goal_rounds</c>), written
    /// together with its effect: a pass that stopped before it saved the queue does not apply the command twice.
    /// </summary>
    public const string LastCommand = "last_command";

    // -- dependencies

    /// <summary>The last check of a dependency from another project: at, status, note.</summary>
    public const string DepsChecked = "deps_checked";

    /// <summary>Dependencies whose workflows on the merge commit passed.</summary>
    public const string DepsPublished = "deps_published";

    /// <summary>
    /// The planner stopped because a dependency is not merged yet: the task waits for the merge (and publish), not
    /// only for the review of the dependency. The planner launch, a retry and a change of the dependencies remove it.
    /// </summary>
    public const string DepsWaitMerge = "deps_wait_merge";

    // -- review and merge

    /// <summary>When the PR joined the review queue: the order of review.</summary>
    public const string ReadyAt = "ready_at";

    /// <summary>Why the PR still waits for review (shared files with another PR): a line for the panel.</summary>
    public const string ReviewWait = "review_wait";

    /// <summary>A review started by aiflow itself, without waking the worker: pid, at, head.</summary>
    public const string AutoReview = "auto_review";

    /// <summary>A review tool failure was already retried: the next one goes to a person.</summary>
    public const string ReviewRetried = "review_retried";

    /// <summary>Review rounds beyond max_rounds, given by a person with Retry.</summary>
    public const string ExtraRounds = "extra_rounds";

    /// <summary>The PR files at a commit: not to ask GitHub on each pass.</summary>
    public const string FilesCache = "files_cache";

    /// <summary>The CI summary of the last commit.</summary>
    public const string Ci = "ci";

    /// <summary>The CI checks of the head commit by job (the checks window of the panel).</summary>
    public const string CiChecks = "ci_checks";

    /// <summary>The lines of the merged PR, or why there are none; valid while pr equals the task's pr.</summary>
    public const string PrLines = "pr_lines";

    /// <summary>The last seen PR state: open, draft, merged, closed.</summary>
    public const string PrState = "pr_state";

    /// <summary>The commit whose red CI already woke the worker.</summary>
    public const string CiWake = "ci_wake";

    /// <summary>The commit the reviewer approved: the <c>head</c> of approved.json.</summary>
    public const string ApprovedSha = "approved_sha";

    public const string ApprovedAt = "approved_at";

    /// <summary>Exactly this commit is approved and CI is not red: the board step "Merge".</summary>
    public const string AwaitingMerge = "awaiting_merge";

    // -- needs a person

    /// <summary>What happened.</summary>
    public const string HumanReason = "human_reason";

    /// <summary>What to do.</summary>
    public const string HumanAction = "human_action";

    /// <summary>What the session was: if it works again, the task returns to its stage.</summary>
    public const string HumanWatch = "human_watch";

    /// <summary>A person pressed Retry.</summary>
    public const string RetryRequested = "retry_requested";

    /// <summary>The retry waits for a free worker slot.</summary>
    public const string RetryPending = "retry_pending";

    /// <summary>What to tell the session on retry.</summary>
    public const string RetryNote = "retry_note";

    /// <summary>Protected paths the session asked for.</summary>
    public const string PathRequest = "path_request";

    /// <summary>The session asked for a protected path: the panel shows "Allow paths…".</summary>
    public const string PathAsked = "path_asked";

    /// <summary>Protected paths the user allowed, not told to the session yet.</summary>
    public const string PathsToTell = "paths_to_tell";

    // -- notifications and cleanup

    /// <summary>Keys of events already sent: the same one is not sent twice.</summary>
    public const string Notified = "notified";

    /// <summary>The task was in the "batch finished" message.</summary>
    public const string BatchAnnounced = "batch_announced";

    /// <summary>The sessions of the finished task were cleaned up.</summary>
    public const string Cleaned = "cleaned";

    /// <summary>The worktree of the finished task is being removed: pid, at, tries.</summary>
    public const string WorktreeDrop = "worktree_drop";

    /// <summary>The worktree of the finished task is gone: when that became known.</summary>
    public const string WorktreeDropped = "worktree_dropped";

    /// <summary>A removed worktree of the finished task is there again: since when, for its next removal.</summary>
    public const string WorktreeBack = "worktree_back";

    /// <summary>Every key, in the order of the description.</summary>
    public static readonly IReadOnlyList<string> All =
    [
        Id, Title, Text, UserMessage, Kind, Interactive, Items, DependsOn, Ui, Design, DesignBrief, DesignNotes,
        DesignDoneAt, PlannerModel, PlannerEffort,
        PlannerContext, DesignerModel, DesignerEffort, DesignerContext, WorkerModel, WorkerEffort, WorkerContext, AllowedProtectedPaths, CreatedAt, SplitOf, SplitInto, Goal, GoalRound,
        GoalMaxRounds, GoalExtraRounds, GoalLog, GoalQuestionWakes, GoalQuestionsLeft,
        GoalAllowedPaths, GoalBaseFixes, GoalRetries, GoalStop, GoalRefused,
        State, StateAt, History, Stations, Pr, Complexity, PlanApproved, Route, RouteNote, SelfExecuted, Direct,
        Brief, BaseFix, Answer,
        Sessions, Launching, Usage, Waits, Setup, FilesDropped, AfterMerge,
        ReportSeen, ReportPrev, Bounced, Nudged, AutoResumed, HungJobs, LimitHits, LimitStopped, LimitHold, ApiRetries,
        PlanCheck, PlanSeenAt, PlanQuestions, Hold, PlanAt, PlanOwed, Revising, ApproveHold, FolderTimes,
        Amendments, AmendLostTold, CommentsSeenAt, CommentsFloor, ForeignTold, LastCommand,
        DepsChecked, DepsPublished, DepsWaitMerge,
        ReadyAt, ReviewWait, AutoReview, ReviewRetried, ExtraRounds, FilesCache, Ci, CiChecks, PrLines, PrState,
        CiWake, ApprovedSha, ApprovedAt, AwaitingMerge,
        HumanReason, HumanAction, HumanWatch, RetryRequested, RetryPending, RetryNote, PathRequest, PathAsked,
        PathsToTell,
        Notified, BatchAnnounced, Cleaned, WorktreeDrop, WorktreeDropped,
        WorktreeBack,
    ];

    /// <summary>The keys of a history entry: a transition; the first entry is the creation.</summary>
    public static readonly IReadOnlyList<string> HistoryKeys = ["at", "from", "to", "note", "code", "event", "by"];

    /// <summary>The keys of a background session of one role.</summary>
    public static readonly IReadOnlyList<string> SessionKeys =
        ["id", "name", "started_at", "session_id", "cwd", "model", "effort", "resumed_at", "why"];
}
