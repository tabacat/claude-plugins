// What /api/session/<sid>/history and /api/session/<sid>/events send: dotnet/protocol/session-events.

/** GET /api/session/<sid>/history */
export interface History {
  sid: string;
  status: SessionStatus;
  events: SessionEvent[];
}

export interface QueuedMessage {
  id: string;
  text: string;
}

export interface SessionStatus {
  status: "running" | "waiting" | "idle" | "stopped" | "failed" | (string & {});
  model?: string | null;
  effort?: string | null;
  /** Who set the model and the effort: `session` is the user, for this chat only. */
  model_source?: "project" | "session" | null;
  /** When the current turn started. */
  turn_at?: string | null;
  started_at?: string | null;
  /** A coordinator: the session that this one replaces. */
  previous?: string | null;
  /** The session compacts its context by itself at a threshold. */
  compact?: boolean;
  /** It does this now. A holder that was killed during it leaves the flag behind: it counts only with `live`. */
  compacting?: boolean;
  /** The session has a holder. */
  live?: boolean;
  /** The messages of the user that wait until the agent can take them. */
  queued?: QueuedMessage[];
  /** The usage limit holds back the messages of `queued`. `at`: when aiflow sends them; null: it tried and does not send them by itself any more. */
  limit?: { at: string | null } | null;
  /** The messages, also those of the queue, that an agent gets as soon as it has started. One can be in the log already. */
  arriving?: (QueuedMessage & { source: string })[];
  /**
   * The user has stopped the answer of the last turn and can change its message. `turn`: its number in the log. `rewind`: the agent
   * forgets the old message; else the new text goes to it as a correction.
   */
  edit?: { turn: number; rewind: boolean } | null;
  /** The threshold in tokens: the one in force, the one without a choice, and the choice as text ("": none). */
  window?: number | null;
  window_default?: number | null;
  window_setting?: string | null;
  [more: string]: unknown;
}

export interface FileDiff {
  path: string;
  added: number;
  removed: number;
  patch?: string;
}

export interface AskQuestion {
  key: string;
  header?: string;
  text: string;
  options: string[];
  /** What each option means, in the order of `options`; an empty string: nothing to say. */
  descriptions?: string[];
  multiple?: boolean;
  /** An answer in the user's own words is possible. */
  custom?: boolean;
}

export interface ToolEvent {
  kind: "tool";
  name: string;
  title?: string | null;
  input?: Record<string, unknown> | null;
  output?: string | null;
  status: "running" | "done" | "error" | (string & {});
  diff?: FileDiff[];
}

export interface AskEvent {
  kind: "ask";
  id: string;
  ask_kind: "permission" | "question";
  text: string;
  options?: string[];
  questions?: AskQuestion[];
}

export interface AnswerEvent {
  kind: "answer";
  ask_id: string;
  reply?: string | string[] | null;
  /** The answer to each question of the ask, when it has several; older logs have only `reply`. */
  replies?: string[] | null;
  text?: string | null;
}

export interface ContextEvent {
  kind: "context";
  used: number;
  window?: number | null;
  threshold?: number | null;
  /** The parts are an estimate: the CLI told only the total size. */
  estimated?: boolean | null;
  categories: { key: string; tokens: number }[];
  groups?: Record<string, ContextGroupRow[]>;
}

/** A row of a group has a name under the key of its group: a server, a file, an agent or a skill. */
export interface ContextGroupRow {
  server?: string;
  path?: string;
  name?: string;
  tools?: number;
  tokens?: number;
}

export interface UsageEvent {
  kind: "usage";
  input?: number;
  output?: number;
  cost?: number | null;
  context?: number | null;
  window?: number | null;
  [more: string]: unknown;
}

type EventBody =
  /** `replaces`: the stopped turn whose message the user has changed. `rewound`: the agent forgot that turn and all after it. */
  | { kind: "turn_start"; model?: string | null; effort?: string | null; agent?: string | null; replaces?: number; rewound?: boolean }
  /** `messages`: the ids that it had in `arriving`. */
  | { kind: "user"; text: string; source?: string; messages?: string[] }
  | { kind: "text" | "reasoning"; text: string }
  | ToolEvent
  | AskEvent
  | AnswerEvent
  | { kind: "system"; text: string; code?: string }
  | { kind: "turn_end"; reason: "stop" | "interrupted" | "error" | (string & {}); error?: string | null }
  | UsageEvent
  | ContextEvent
  | { kind: "plan"; entries: unknown[] };

/** One line of the history. A later line with the same kind and `id` replaces the earlier one. */
export type SessionEvent = { v: number; seq: number; at: string; turn: number; id?: string } & EventBody;
