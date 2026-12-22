import { appendFileSync, existsSync, readFileSync } from "node:fs";

/** The version of the event format; the record names it as `format: "aiflow-events/1"`. */
export const FormatVersion = 1;
export const FormatName = `aiflow-events/${FormatVersion}`;

export interface Diff {
  path: string;
  added: number;
  removed: number;
  patch?: string;
}

/** One event of a session, without the fields that the writer adds (`v`, `seq`, `at`, `turn`). */
export type Event =
  | { kind: "user"; id?: string; text: string; source: "queue" | "panel" | "answer" }
  | { kind: "text"; id?: string; text: string }
  | { kind: "reasoning"; id?: string; text: string }
  | {
      kind: "tool";
      id?: string;
      name: string;
      title: string;
      input: unknown;
      status: "running" | "done" | "error";
      output: string;
      diff?: Diff[];
    }
  // the line's own `kind` is "ask", so the kind of the ask is `ask_kind`
  | { kind: "ask"; id: string; ask_kind: "permission" | "question"; text: string; options: string[]; questions?: Question[] }
  | { kind: "answer"; id?: string; ask_id: string; reply: string; text?: string }
  // the agent's list of steps, always the whole list; `text` is the plan in words when the agent wrote one
  | { kind: "plan"; id: "plan"; entries: PlanEntry[]; text?: string }
  | { kind: "system"; id?: string; code: string; text: string }
  | { kind: "turn_start"; model: string | null; effort: string | null; agent: string | null }
  | { kind: "turn_end"; reason: "stop" | "interrupted" | "error"; error?: string }
  | {
      kind: "usage";
      id?: string;
      input: number;
      output: number;
      reasoning: number;
      cache_read: number;
      cache_write: number;
      cost: number;
      context: number;
      /** The context window of the model, when the agent reports it. */
      window?: number;
    }
  | ContextEvent;

/** What fills the context now; a later line replaces the earlier one. Only what the agent reports. */
export interface ContextEvent {
  kind: "context";
  id: "context";
  used: number;
  window: number;
  /** The size at which the agent compacts by itself. */
  threshold?: number;
  categories: { key: string; tokens: number }[];
  groups?: {
    mcp_tools?: { server: string; tools: number; tokens: number }[];
    memory_files?: { path: string; tokens: number }[];
    agents?: { name: string; tokens: number }[];
    skills?: { name: string; tokens: number }[];
    mcp_deferred?: { server: string; tools: number }[];
  };
}

export interface PlanEntry {
  content: string;
  status: "pending" | "in_progress" | "completed" | "cancelled";
  priority?: string;
}

export interface Question {
  key: string;
  header: string;
  text: string;
  options: string[];
  multiple: boolean;
  custom: boolean;
}

/**
 * Appends events to `<sid>.jsonl`. `seq` goes on from the last line of the file, so it keeps rising across holder
 * restarts; `turn` too. A part with an id is written again only when it changed: a later line with the same id
 * replaces the earlier one for the reader.
 */
export class EventLog {
  seq = 0;
  turn = 0;
  private readonly seen = new Map<string, string>();

  constructor(readonly path: string) {
    if (!existsSync(path)) {
      return;
    }
    for (const line of readFileSync(path, "utf8").split("\n")) {
      if (!line.trim()) {
        continue;
      }
      try {
        const row = JSON.parse(line);
        if (typeof row.seq === "number" && row.seq > this.seq) {
          this.seq = row.seq;
        }
        if (typeof row.turn === "number" && row.turn > this.turn) {
          this.turn = row.turn;
        }
        if (typeof row.id === "string") {
          this.seen.set(row.id, signature(row));
        }
      } catch {
        // a torn last line
      }
    }
  }

  /** Whether a part with this id was already written. */
  has(id: string): boolean {
    return this.seen.has(id);
  }

  /** Writes the event; false when a part with the same id and the same content is already in the log. */
  write(event: Event): boolean {
    const row: Record<string, unknown> = { v: FormatVersion, seq: 0, at: new Date().toISOString(), turn: this.turn };
    Object.assign(row, event);
    if (typeof row.id === "string") {
      const sig = signature(row);
      if (this.seen.get(row.id) === sig) {
        return false;
      }
      this.seen.set(row.id, sig);
    }
    row.seq = ++this.seq;
    appendFileSync(this.path, `${JSON.stringify(row)}\n`, "utf8");
    return true;
  }
}

function signature(row: Record<string, unknown>): string {
  const { v: _v, seq: _seq, at: _at, turn: _turn, ...rest } = row;
  return JSON.stringify(rest);
}
