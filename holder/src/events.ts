import { createHash } from "node:crypto";
import { appendFileSync, closeSync, existsSync, openSync, readSync } from "node:fs";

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
  // `messages`: the ids that the messages of this line had in `pending` of the record
  | { kind: "user"; id?: string; text: string; source: "queue" | "panel" | "answer"; messages?: string[] }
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
  // `replies`: the answer to each question of the ask, in their order, when it has several
  | { kind: "answer"; id?: string; ask_id: string; reply: string; replies?: string[]; text?: string }
  // the agent's list of steps, always the whole list; `text` is the plan in words when the agent wrote one
  | { kind: "plan"; id: "plan"; entries: PlanEntry[]; text?: string }
  | { kind: "system"; id?: string; code: string; text: string }
  | {
      kind: "turn_start";
      model: string | null;
      effort: string | null;
      agent: string | null;
      /** The number of the turn whose message the user has changed: this turn takes its place. */
      replaces?: number;
      /** With `replaces`: the agent does not know the replaced turn, nor any turn after it, any more. */
      rewound?: boolean;
    }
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

/**
 * What fills the context now; a later line replaces the earlier one. What the agent reports, or, with `estimated`, a split
 * that the holder estimated: the size is the agent's, the parts are not.
 */
export interface ContextEvent {
  kind: "context";
  id: "context";
  used: number;
  window: number;
  /** The size at which the agent compacts by itself. */
  threshold?: number;
  estimated?: boolean;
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
  /** The explanations of the options, in their order, `""` for one without; absent when no option has one. */
  descriptions?: string[];
  multiple: boolean;
  custom: boolean;
}

/** The `descriptions` of a question from what the CLI says about its options. */
export function explained(options: unknown[]): { descriptions?: string[] } {
  const descriptions = options.map((o) => {
    const description = (o as { description?: unknown } | null)?.description;
    return typeof description === "string" ? description : "";
  });
  return descriptions.some(Boolean) ? { descriptions } : {};
}

/**
 * Appends events to `<sid>.jsonl`. `seq` goes on from the last line of the file, so it keeps rising across holder
 * restarts; `turn` too. A part with an id is written again only when it changed: a later line with the same id
 * replaces the earlier one for the reader. Only a digest of each part stays in memory, for the life of the holder: a
 * reconnect reads the whole session again.
 */
export class EventLog {
  seq = 0;
  turn = 0;
  private readonly seen = new Map<string, string>();

  /** `chunk`: how many bytes of the existing log are read at once. */
  constructor(
    readonly path: string,
    chunk = 1 << 20,
  ) {
    if (existsSync(path)) {
      readLines(path, chunk, (line) => this.known(line));
    }
  }

  private known(line: string): void {
    if (!line.trim()) {
      return;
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
        this.seen.set(row.id, digest(row));
      }
    } catch {
      // a torn last line
    }
  }

  /** Whether an event with this id was already written. */
  has(id: string): boolean {
    return this.seen.has(id);
  }

  /** Writes the event; false when a part with the same id and the same content is already in the log. */
  write(event: Event): boolean {
    const row: Record<string, unknown> = { v: FormatVersion, seq: 0, at: new Date().toISOString(), turn: this.turn };
    Object.assign(row, event);
    if (typeof row.id === "string") {
      const now = digest(row);
      if (this.seen.get(row.id) === now) {
        return false;
      }
      this.seen.set(row.id, now);
    }
    row.seq = ++this.seq;
    appendFileSync(this.path, `${JSON.stringify(row)}\n`, "utf8");
    return true;
  }
}

/** The content of a line without the fields of the writer, as a string of one length for any content. */
function digest(row: Record<string, unknown>): string {
  const { v: _v, seq: _seq, at: _at, turn: _turn, ...rest } = row;
  return createHash("sha256").update(JSON.stringify(rest)).digest("base64");
}

/** The lines of a file, read in parts: only one part and one line are in memory. */
function readLines(path: string, chunk: number, take: (line: string) => void): void {
  const fd = openSync(path, "r");
  try {
    const buffer = Buffer.alloc(chunk);
    let open: Buffer[] = []; // the start of a line whose end is in a later part; decoded only when it is whole
    for (;;) {
      const size = readSync(fd, buffer, 0, chunk, null);
      if (size === 0) {
        break;
      }
      let from = 0;
      let end = buffer.indexOf(10);
      while (end >= 0 && end < size) {
        open.push(buffer.subarray(from, end));
        take(Buffer.concat(open).toString("utf8"));
        open = [];
        from = end + 1;
        end = buffer.indexOf(10, from);
      }
      if (from < size) {
        open.push(Buffer.from(buffer.subarray(from, size)));
      }
    }
    take(Buffer.concat(open).toString("utf8"));
  } finally {
    closeSync(fd);
  }
}
