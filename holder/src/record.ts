import { readFileSync, renameSync, rmSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import type { ClaudeOptions } from "./claude";
import { whileInUse, withLock } from "./lock";

/** What the service writes for the holder: how to start the agent's server and the session in it. */
export interface Launch {
  serve_argv: string[];
  cwd: string;
  env?: Record<string, string>;
  model?: string | null;
  agent?: string | null;
  variant?: string | null;
  effort?: string | null;
  idle_minutes?: number | null;
  /**
   * The agent: `opencode` (an HTTP server, the default for records without it), `codex` (`codex app-server`, JSON-RPC on
   * stdio), `acp` (the Agent Client Protocol on stdio) or `claude` (Claude Code over the Claude Agent SDK).
   */
  harness?: Harness;
  /** acp: whose extensions, login and words the agent has. */
  dialect?: "antigravity" | "cursor" | "qwen";
  /** acp: the mode of the session by the agent's own id; absent when the command line decides it. */
  mode?: string | null;
  /** acp: words before the first prompt of a new conversation (the line that names the rules file). */
  preface?: string | null;
  /** acp: the folder for the prompts that go through a file. */
  prompt_dir?: string | null;
  /** The major version of opencode: picks its adapter; not used by other harnesses. */
  major?: number;
  /** The agent's own version (codex: the line of `codex --version`), for error messages and `agentVersion`. */
  version?: string | null;
  /** codex: the params of `thread/start` / `thread/resume` and the extras of `turn/start`, ready from the service. */
  codex?: { thread?: Record<string, unknown>; turn?: Record<string, unknown> } | null;
  /** claude: the options of the Claude Agent SDK, ready from the service. */
  claude?: ClaudeOptions | null;
}

export type Harness = "opencode" | "codex" | "acp" | "claude";

/** The harness of a launch; a record of an older aiflow has none and is opencode. */
export function harnessOf(launch: Launch): Harness {
  return launch.harness || "opencode";
}

/** The agent and its version, as exact as the launch tells: another version can have other routes. */
export function agentVersion(launch: Launch): string {
  return `${harnessOf(launch)} ${launch.version?.trim() || launch.major || "?"}`;
}

export interface WaitingFor {
  id: string;
  kind: "permission" | "question";
  text: string;
  options: string[];
}

/**
 * The last turn of the session, whose answer the user stopped, as something that they can change: `turn` is its number in
 * the log, `ref` the agent's own id of the message that began it. Without `ref` the agent keeps the old message, and the
 * new one goes to it as a correction.
 */
export interface EditRef {
  turn: number;
  ref: string | null;
}

/** A message that the agent has not accepted yet. */
export interface PendingMessage {
  id: string;
  text: string;
  source: string;
  /** Words for the agent only, after the text; the log does not have them. */
  note?: string;
  /** The turn that this message takes the place of. With `ref` the conversation is opened before that message. */
  edits?: EditRef;
}

/** The fields of a message that the record keeps. */
export function kept({ id, text, source, note, edits }: PendingMessage): PendingMessage {
  return { id, text, source, ...(note ? { note } : {}), ...(edits ? { edits } : {}) };
}

/** The usage limit stopped the last turn: the service sends the messages of `pending` after the reset. */
export interface LimitWait {
  at: string;
  /** The words of the error; absent while the service makes another attempt. */
  text?: string;
  /** When the limit is reset, in Unix seconds, if the CLI told it. */
  resets_at?: number;
  /** The attempts in a row that ended at the limit. */
  tries: number;
  /** Due at once: the session has another model now. */
  now?: boolean;
}

/** The session record `<home>/sessions/hosted/<sid>.json`; only the fields that the holder reads or writes. */
export interface SessionRecord {
  sid: string;
  runner?: string;
  format?: string;
  status?: string;
  thread_id?: string | null;
  launch?: Launch;
  /** The claim of a start: only the holder that got this `id` as `--start` may take the session. */
  starting?: { id: string; pid: number; at: string } | null;
  /** The messages that the agent has not accepted yet, in order (`pendingOf`). */
  pending?: PendingMessage[] | null;
  /** The messages that wait in the holder until the agent can take them, in order; the user can take them back. */
  queued?: PendingMessage[] | null;
  /** The usage limit is reached; a turn that ends without that error clears it. */
  limit_wait?: LimitWait | null;
  /** The launch does not change with the settings (a reviewer): its owner repeats a failed turn itself. */
  launch_fixed?: boolean;
  /** The stopped turn that the user can change; the start of any turn clears it. */
  edit?: EditRef | null;
  /** The first message of a record of an older aiflow. */
  pending_prompt?: string | null;
  pending_source?: string | null;
  holder?: { pid: number; channel: string; protocol: number; exe: string; token: string } | null;
  pid?: number | null;
  server_pid?: number | null;
  waiting_for?: WaitingFor | null;
  turn_at?: string | null;
  ended_at?: string | null;
  error?: string | null;
  /** The compaction threshold of the session in tokens; 0 or absent: `window_default`. */
  window?: number;
  /** Who set `window`: the project settings at the launch, or the user for this session. */
  window_source?: "project" | "session";
  window_default?: number;
  /** Who set `model` and `effort` of the record: the project settings at the launch, or the user for this session. */
  model_source?: "project" | "session";
  /** The holder can compact this session: its adapter has `compact` and the agent has the route for it. */
  compact?: boolean;
  /** The version of the agent that answered that it has no route for a compaction (`agentVersion`). */
  compact_missing?: string | null;
  /** A compaction runs now. */
  compacting?: boolean;
  /** What the adapter keeps across holder restarts (acp: `cost`, `preface_due`; claude: `started`, `totals`,
   * `window`, `rate_limits`, `rate_limits_at`; codex: `rate_limits` with a time in each window; opencode 1: `copied`). */
  adapter_state?: Record<string, unknown> | null;
  [key: string]: unknown;
}

export const Stopped = "stopped";

/** The unsent messages of the record; the one of an older aiflow counts as the first. */
export function pendingOf(record: SessionRecord): PendingMessage[] {
  const list = Array.isArray(record.pending) ? record.pending : [];
  return record.pending_prompt
    ? [{ id: "pending_prompt", text: record.pending_prompt, source: record.pending_source ?? "queue" }, ...list]
    : list;
}

export function setPending(record: SessionRecord, messages: PendingMessage[]): void {
  record.pending = messages;
  if (record.pending_prompt) {
    record.pending_prompt = null; // `messages` has it, unless it was accepted
    record.pending_source = null;
  }
}

/** What waited in a holder that is gone (it was killed) goes first to the agent of the next one. */
export function takeQueued(record: SessionRecord): void {
  if (record.queued?.length) {
    setPending(record, [...record.queued, ...pendingOf(record)]);
  }
  record.queued = [];
}

/** The rewind did not work: the next holder must find a correction and not try it again. */
export function forgetRewind(record: SessionRecord): void {
  const correction = (m: PendingMessage): PendingMessage =>
    m.edits?.ref ? { id: m.id, text: m.text, source: m.source, edits: { turn: m.edits.turn, ref: null } } : m;
  record.pending = record.pending?.map(correction);
  record.queued = record.queued?.map(correction);
  if (record.edit) {
    record.edit = { turn: record.edit.turn, ref: null };
  }
}

export class RecordStore {
  constructor(
    readonly home: string,
    readonly sid: string,
  ) {}

  get dir(): string {
    return join(this.home, "sessions", "hosted");
  }

  get path(): string {
    return join(this.dir, `${this.sid}.json`);
  }

  get log(): string {
    return join(this.dir, `${this.sid}.jsonl`);
  }

  /** The record; null only when there is no file. A file that stays in use or is not JSON is an error. */
  read(): SessionRecord | null {
    try {
      return JSON.parse(whileInUse(() => readFileSync(this.path, "utf8"))) as SessionRecord;
    } catch (e) {
      if ((e as NodeJS.ErrnoException).code === "ENOENT") {
        return null;
      }
      throw e;
    }
  }

  /**
   * Changes the record under the lock that the service also takes; null when there is no record, or when `change`
   * returned false: then nothing is written. A record that the user stopped keeps its status: the holder may still
   * write other fields while it ends. Rejects when the change could not be written.
   */
  async update(change: (record: SessionRecord) => void | false): Promise<SessionRecord | null> {
    return withLock(`${this.path}.lock`, () => {
      const record = this.read();
      if (!record) {
        return null;
      }
      const stopped = record.status === Stopped;
      if (change(record) === false) {
        return null;
      }
      if (stopped) {
        record.status = Stopped;
      }
      const tmp = `${this.path}.${process.pid}.tmp`;
      writeFileSync(tmp, JSON.stringify(record, null, 2), "utf8");
      try {
        whileInUse(() => renameSync(tmp, this.path)); // Windows refuses it while another process reads the record
      } catch (e) {
        rmSync(tmp, { force: true });
        throw e;
      }
      return record;
    });
  }
}
