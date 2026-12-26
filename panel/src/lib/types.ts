// What the backend answers: /api/state, /api/live, actions and commands. The answers of a route that only one section
// reads are in that section. `npm run check` compares these types with the captured answers in src/fixtures.

export type Mode = "local" | "server";

export interface PanelState {
  version: string;
  lang: string;
  /** False: a panel of one project without the service. */
  service: boolean;
  now: string;
  /** Local panel: the server that this node reports to. */
  node?: NodeLink | null;
  limits?: Limits | null;
  project_groups?: ProjectGroup[];
  projects: Project[];
}

export interface NodeLink {
  origin?: string;
  state?: string;
  status?: string;
  /** The last request failed: `state` has the text. */
  error?: boolean;
  /** Of the key of this computer: the owner of the server compares it. */
  fingerprint?: string | null;
}

export interface ProjectGroup {
  id: string;
  name: string;
  collapsed: boolean;
  keys: string[];
}

export interface Limits {
  warn_percent: number;
  providers: LimitProvider[];
  /** The subscriptions that wait for the permission of the user. An older service does not have it. */
  holds?: LimitHold[];
}

/** The use of a subscription reached a threshold of the user: its agents start no new turn until the user allows it. */
export interface LimitHold {
  /** The id of the provider. */
  provider: string;
  name: string;
  at: string;
  windows: LimitHoldWindow[];
  /** The tasks of all projects that wait for this permission. */
  waiting: number;
}

export interface LimitHoldWindow {
  id: string;
  used_percent: number;
  threshold_percent: number;
  resets_at: string;
}

export interface LimitProvider {
  id: string;
  name: string;
  plan: string | null;
  source: string | null;
  status: string;
  reason: string | null;
  note: string | null;
  fetched_at: string | null;
  state: string | null;
  windows: LimitWindow[];
}

export interface LimitWindow {
  id: string;
  /** `idle`: the window opens with the first request. */
  state: "ok" | "pace" | "high" | "out" | "idle" | "no_data";
  used_percent: number | null;
  resets_at: string | null;
  window_seconds: number | null;
  started_at: string | null;
  elapsed: number | null;
  target_percent: number | null;
  runs_out_at: string | null;
}

export interface Usage {
  input: number;
  output: number;
  cache_read: number;
  cache_write: number;
  cache_write_1h?: number;
  cycles?: number;
  /** Null: the model has no price. */
  cost?: number | null;
}

export type UsageByModel = Record<string, Usage>;

export interface Project {
  /** The name of the project for the API: unique in the panel. */
  key: string;
  name: string;
  root?: string;
  /** The project cannot be read: the other fields can be absent then. */
  error?: string | null;
  sessions_loading?: boolean;
  /** On the server: the node of the project. */
  node?: ProjectNode | null;
  version?: string;
  lang?: string;
  repo?: string | null;
  repo_url?: string | null;
  base?: string;
  base_ci?: BaseCi | null;
  cd?: "ok" | "fail" | "running" | null;
  paused?: Paused | null;
  review_hold?: ReviewHold | null;
  review_lock?: boolean;
  concurrency?: number;
  /** The project has a UI preview: a task can start with the interface design. */
  can_design?: boolean;
  monitor_pid?: number | null;
  tick_error?: { text: string; count?: number; since?: string } | null;
  usage?: UsageByModel;
  cost?: number;
  unpriced?: string[];
  coordinator?: { usage?: UsageByModel } | null;
  tasks?: Task[];
  events?: PanelEvent[];
  now?: string;
  stats?: Stats | null;
  folders?: ProjectFolder[];
}

export interface ProjectNode {
  id: string;
  name?: string | null;
  online?: boolean;
  last_seen?: string | null;
  plugin_version?: string | null;
}

export interface BaseCi {
  state: "ok" | "fail" | "run";
  branch: string;
  sha: string;
  checked_at: string;
  url: string | null;
  workflows: { name: string; state: string; at: string | null; url: string | null }[];
}

export interface Paused {
  reason?: string;
  reasons: string[];
  at?: string;
  until?: string | null;
  /** The reasons that "resume" does not lift, with what lifts them. */
  kept: { reason: string; lifts: string }[];
}

export interface ReviewHold {
  reasons: string[];
  at: string;
  rerun: boolean;
  ask?: boolean;
  can_fix?: boolean;
  lifts: string;
  url: string | null;
  title?: string;
}

export interface PanelEvent {
  at: string;
  kind: string;
  task: string | null;
  text: string;
}

export interface ProjectFolder {
  path: string;
  label: string;
  description: string;
  access: "read" | "write";
  roles: string[];
  status: string;
  files: number | null;
  files_capped: boolean;
  modified: string | null;
}

export type TaskState =
  | "new" | "designing" | "planning" | "plan_check" | "plan_review" | "discussing" | "approved" | "in_progress" | "ready" | "in_review"
  | "goal_working" | "goal_waiting" | "needs_human" | "merged" | "done" | "answered" | "cancelled";

/** A process that a task keeps with `aiflow serve`: its site or the preview of its interface. */
export interface ServeProcess {
  name: string;
  url: string | null;
  port: number | null;
  alive: boolean;
  status: string | null;
  /** When it was started: a new value after each restart. */
  at: string | null;
}

export interface Task {
  id: string;
  title: string;
  /** A newer service can have a state that this panel does not know. */
  state: TaskState | (string & {});
  label: string;
  kind: "task" | "goal" | (string & {});
  answer: string | null;
  /** The step of the board, 0 (queued) to 7 (done). */
  stage: number;
  skipped: number[];
  complexity: string | null;
  pr: number | null;
  pr_state: "open" | "draft" | "merged" | "closed" | null;
  pr_url: string | null;
  rounds: number;
  max_rounds: number;
  allowed_paths: string[];
  tokens: number;
  cycles: Record<string, number>;
  steps: TaskStep[];
  usage: UsageByModel;
  cost: number;
  session: { role: string; id: string | null; state: string; waiting: boolean } | null;
  sessions: TaskSession[];
  session_steps: { items: SessionStep[]; rounds: ReviewRound[] };
  session_now: { role: string; label: string } | null;
  /** The error that stopped the current session; gone when it works again. */
  session_error?: { text: string; at: string | null } | null;
  /** Actions that the queue has accepted but not done yet. */
  pending: string[];
  needs: string | null;
  action: string | null;
  hold: { at: string; reason: string } | null;
  /** The next step waits for the permission of the user at a limit of this provider. An older service does not have it. */
  limit_hold?: { provider: string; role: string; at: string } | null;
  activity: string | null;
  waits_for: string[];
  serve: ServeProcess[];
  ci: Record<string, unknown> | null;
  ci_checks: { sha: string; started_at: string | null; url: string | null; jobs: CiJob[] } | null;
  step_scripts: StepScripts[];
  scripts_pending: boolean;
  models: Record<string, unknown>;
  reviewer_session: string | null;
  depends_on: string[];
  state_at: string;
  split_of: string | null;
  split_into: string[];
  goal: string | null;
  goal_round: number | null;
  goal_info: GoalInfo | null;
  created_at: string;
  updated_at: string;
  active_at: string;
  open_url: string | null;
  launching: boolean;
  review_lock: boolean;
  amendments: number;
  amend_pending: number;
  wants_paths: string[];
  questions: string[];
  plan_approved?: boolean;
  asks_paths: boolean;
}

export interface TaskStep {
  step: number;
  minutes: number;
  human_minutes: number;
  cycles: Record<string, number>;
}

export interface TaskSession {
  id: string;
  role: string;
  n: number;
  started_at: string;
  state: string;
  model: string | null;
  context?: number;
  cost?: number;
  tokens?: number;
  chat?: boolean;
}

export interface SessionStep {
  key: string;
  kind: "claude" | "reviewer" | (string & {});
  sid: string | null;
  role: string;
  step: number;
  round: number | null;
  half: "review" | "fix" | null;
  label: string;
  started_at: string | null;
  state: string;
  /** The id of its CLI. An older service does not send it. */
  tool?: string;
  /** Null: not known, or the default of the CLI. An older service does not send them. */
  model?: string | null;
  effort?: string | null;
  /** The session whose work this one goes on with. */
  continues?: string | null;
  chat?: boolean;
}

export interface ReviewRound {
  n: number;
  review: { key: string; state: string } | null;
  fix: { key: string; state: string } | null;
  approved: boolean;
}

export interface CiJob {
  status: string;
  name: string;
  workflow: string | null;
  event: string | null;
  note: string | null;
  started_at: string | null;
  completed_at: string | null;
  run_id: number | null;
  url: string | null;
}

export interface StepScripts {
  hook: string;
  step: number;
  status: string;
  busy: boolean;
  scripts: { cmd: string; status: string; code: number | null; started: string | null; at: string | null; log: boolean }[];
}

export interface GoalInfo {
  state?: string;
  round: number;
  max: number;
  tasks: number;
  finished: number;
  text: string;
  log: GoalRound[];
}

export interface GoalRound {
  round: number;
  summary: string;
  tasks: string[];
  at?: string;
  total?: number;
  merged?: number;
  running?: number;
  human?: number;
  dropped?: number;
}

export interface Stats {
  days: number;
  tasks: number;
  finished: number;
  cancelled: number;
  active: number;
  human: { tasks: number; times: number; codes: { code: string; label: string; n: number }[] };
  rounds: { by_round: Record<string, number>; reviewed: number; average: number | null };
  hours: { median: number | null; p90: number | null; tasks: number };
  stages: { state: string; label: string; tasks: number; median: number; total: number }[];
  cost: { total: number; median: number | null; tasks: number };
  cycles: unknown[];
}

/** What the service sends in the WebSocket of the page, GET /api/live. `sub`: the number that the page gave to a chat. */
export type LiveMessage =
  | { type: "state"; rev: number; state: PanelState }
  | StatePatch
  /** The answer to `refresh`, after the state that it asked for. */
  | { type: "refreshed"; id: number }
  | { type: "error"; message: string }
  | { type: "events"; sub: number; events: unknown[] }
  | { type: "session"; sub: number; status: unknown }
  | { type: "gone"; sub: number };

/** What has changed between two rows with the same name. */
export interface RowPatch {
  set?: Record<string, unknown>;
  unset?: string[];
}

export interface ProjectPatch extends RowPatch {
  key: string;
  /** The new and the changed ones, each whole. */
  tasks?: Task[];
  /** The ids of all tasks, only when the list or its order has changed. */
  order?: string[];
}

/** Turns the state of the revision `from` into that of `rev`. `order`: the keys of all projects, as in a project. */
export interface StatePatch extends RowPatch {
  type: "patch";
  from: number;
  rev: number;
  projects: ProjectPatch[];
  order?: string[];
}

/** POST /api/action. `project` is the key of the project; `value` depends on the action. */
export interface ActionRequest {
  action: string;
  project?: string;
  id?: string;
  /** `serve_ready`: the process. */
  name?: string;
  value?: string | number | boolean | object;
  /** From a notification: the queue does it on its next pass, and until then it can be undone. */
  later?: boolean;
  sid?: string;
  /** `open_session`: the terminal of the system, not the console of the panel. */
  external?: boolean;
  /** `open_orchestrator`: the shared coordinator, not one of a project. */
  home?: boolean;
  /** `open_orchestrator`: a new coordinator session in place of the current one. */
  fresh?: boolean;
  /** `project_groups`: what to do and with which project. */
  op?: "join" | "leave" | "rename" | "collapse";
  key?: string;
  /** `project_groups`: where to, a group id or a project key. A session: "panel" opens it in a console of the panel, not in a window of the system. */
  target?: string;
  /** `rerun_script`: which script of the step. */
  hook?: string;
  index?: number;
}

/** An action of one section: its other fields have their types there. */
export interface AnyActionRequest {
  action: string;
  [field: string]: unknown;
}


export interface SessionFile {
  name: string;
  /** base64 */
  data: string;
}

/** An action on a chat. The shared coordinator has no project. */
export type SessionRequest = { project?: string } & (
  | { action: "session_send"; value: { sid: string; text: string; task?: string; files?: SessionFile[] } }
  | { action: "session_unsend"; value: { sid: string; id: string } }
  | { action: "session_edit"; value: { sid: string; turn: number; text: string } }
  | { action: "session_interrupt" | "session_continue"; value: { sid: string } }
  | { action: "session_answer"; value: { sid: string; ask_id: string; reply: string | string[]; text?: string } }
  | { action: "session_window"; value: { sid: string; tokens: number } }
  | { action: "session_tools"; value: { sid: string } }
  /** `tool`: another CLI than that of the session. */
  | { action: "session_models"; value: { sid: string; tool?: string } }
  /** With another `tool` the chat goes on in a new session of that CLI. */
  | { action: "session_model"; value: { sid: string; tool?: string; model: string; effort: string; task?: string } }
);

/** The answer to `session_tools`: the CLIs that can take the chat, that of the session (`tool`) first. */
export interface SessionTools {
  tool: string;
  tools: { id: string; name: string }[];
}

/** The answer to `session_models`: what the CLI of the session offers. */
export interface SessionModels {
  tool: string;
  /** The name of the CLI. */
  name: string;
  /** Empty: the CLI does not list its models. */
  models: { value: string; label: string }[];
  /** Null: the CLI has no effort setting. */
  efforts: string[] | null;
  /** Why a list could not be made. */
  error?: string;
}

/** What a console shows: a chat, no session yet, or a terminal with one of the ways to join a session. */
export type ConsoleKind = "chat" | "none" | "attach" | "resume" | "reviewer" | "coordinator" | "trust";

/** The answer to an action. Each action fills only its own fields. */
export interface ActionResult {
  ok?: boolean;
  /** On the server: the action goes to a node, and this is the command to wait for. In a cancel: the queue does it later. */
  queued?: boolean;
  command?: string;
  /** The demo did not run the action: why. */
  notice?: string;
  undo?: string;
  cmd?: string;
  /** `serve_ready`: the process answers on its port. */
  ready?: boolean;
  where?: string;
  started?: boolean;
  /** The asked session has ended: this one, its continuation, is open instead. */
  moved?: string | null;
  terminal?: string | null;
  kind?: ConsoleKind;
  sid?: string | null;
  role?: string | null;
  /** The coordinator's folder is not trusted yet: the terminal asks. */
  trust?: boolean;
  trusted?: boolean;
  warnings?: string[];
  cancelled?: string[];
  /** `project_groups`: all the groups after the change. */
  project_groups?: ProjectGroup[];
}

/** GET /api/commands/{id}: an action that the server gave to a node. */
export interface Command {
  id: string;
  status: "queued" | "delivered" | "done" | "failed" | "expired";
  project?: string | null;
  action?: string;
  task?: string | null;
  created_at?: string;
  expires_at?: string | null;
  delivered_at?: string | null;
  issued_by?: string | null;
  result?: { ok?: boolean; data?: (ActionResult & ErrorBody) | null; error?: string | null } | null;
}

export interface ErrorBody {
  message?: string;
  error?: string;
  /** The terminal did not open: the command that opens the session by hand. */
  command?: string;
  /** Refused options of a project config: key and reason. */
  fields?: Record<string, string>;
  /** The field of a form that was refused. */
  field?: string;
}
