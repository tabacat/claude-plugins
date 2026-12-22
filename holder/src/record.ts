import { readFileSync, renameSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import type { ClaudeOptions } from "./claude";
import { withLock } from "./lock";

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

/** The session record `<home>/sessions/hosted/<sid>.json`; only the fields that the holder reads or writes. */
export interface SessionRecord {
  sid: string;
  runner?: string;
  format?: string;
  status?: string;
  thread_id?: string | null;
  launch?: Launch;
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
  /** The holder can compact this session: its adapter has `compact` and the agent has the route for it. */
  compact?: boolean;
  /** The version of the agent that answered that it has no route for a compaction (`agentVersion`). */
  compact_missing?: string | null;
  /** A compaction runs now. */
  compacting?: boolean;
  /** What the adapter keeps across holder restarts (acp: `cost`, `preface_due`; claude: `started`, `totals`,
   * `window`, `rate_limits`, `rate_limits_at`). */
  adapter_state?: Record<string, unknown> | null;
  [key: string]: unknown;
}

export const Stopped = "stopped";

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

  read(): SessionRecord | null {
    try {
      return JSON.parse(readFileSync(this.path, "utf8")) as SessionRecord;
    } catch {
      return null;
    }
  }

  /**
   * Changes the record under the lock that the service also takes. A record that the user stopped keeps its status:
   * the holder may still write other fields while it ends.
   */
  async update(change: (record: SessionRecord) => void): Promise<SessionRecord | null> {
    return withLock(`${this.path}.lock`, () => {
      const record = this.read();
      if (!record) {
        return null;
      }
      const stopped = record.status === Stopped;
      change(record);
      if (stopped) {
        record.status = Stopped;
      }
      const tmp = `${this.path}.${process.pid}.tmp`;
      writeFileSync(tmp, JSON.stringify(record, null, 2), "utf8");
      renameSync(tmp, this.path);
      return record;
    });
  }
}
