// The rows of the feed, made from the events of the session.
import { isLostConnection } from "../../../lib/connection.ts";
import { T } from "../../../lib/lang.svelte.ts";
import type { PlanReviewData, ReviewRoundData } from "./reviewTypes.ts";
import type { AnswerEvent, AskEvent, QueuedMessage, SessionEvent, SessionStatus, ToolEvent } from "./types.ts";

/** A tool call with the key of its card. */
export interface ToolItem {
  key: string;
  tool: ToolEvent;
}

/** A session that the one of the chat has replaced. It is only shown. */
export interface EarlierSession {
  sid: string;
  events: SessionEvent[];
  /** The session that this one replaced. */
  previous: string | null;
  startedAt: string | null;
  /** When the session after this one started. */
  until: string;
}

/**
 * `key` stays with the row: a new event draws only its own row. `fold`: the row shows only while the fold with this key is open.
 * `version`: the same for the fold of the earlier versions of a message, which lies around the folds of its turns.
 * `past`: of an earlier session.
 */
export type Row = { key: string; fold?: string; version?: string; past?: boolean; at?: string } & (
  | { kind: "head" }
  /** `turn`: the number of its turn in the log. `replaces`: it took the place of an earlier message, which the agent forgot or keeps. */
  | { kind: "user"; text: string; own: boolean; turn: number; replaces?: "rewind" | "correction" }
  | { kind: "text"; text: string }
  /** The calls with nothing said between them. `live`: the one that runs now. `only`: its fold has no other calls and opens them too. */
  | { kind: "tools"; tools: ToolItem[]; live: ToolEvent | null; only?: boolean }
  /** The work of a finished turn, and how long it took. */
  | { kind: "fold"; ms: number }
  /** The turns that the agent forgot when the user changed a message, also those of several changes. */
  | { kind: "versions" }
  | { kind: "ask"; ask: AskEvent; answer: AnswerEvent | undefined }
  | { kind: "pill"; text: string; tone: "" | "system" | "error" }
  /** The line between two sessions. `at`: when the one below it started. */
  | { kind: "break"; at: string }
  | { kind: "review_round"; round: ReviewRoundData; at: string }
  | { kind: "plan_review"; planReview: PlanReviewData; at: string }
);

/** The key under which a run of calls is open or closed: that of its first call, so it stays when the run grows. */
export const runKey = (firstKey: string): string => `g${firstKey}`;

/** A later event with the same key replaces the earlier one in its place. */
export const eventKey = (event: SessionEvent): string => (event.id ? `i${event.kind}:${event.id}` : `s${event.seq}`);

const answersOf = (events: SessionEvent[]): Map<string, AnswerEvent> =>
  new Map(events.flatMap((event) => (event.kind === "answer" && event.ask_id ? [[event.ask_id, event] as const] : [])));

/** The question that waits for the user: the last one without an answer. */
export function pendingAsk(events: SessionEvent[], status: SessionStatus | null): AskEvent | null {
  if (status?.status && status.status !== "waiting") return null;
  const answers = answersOf(events);
  return events.findLast((event): event is SessionEvent & AskEvent => event.kind === "ask" && !answers.has(event.id!)) ?? null;
}

/** A turn, or the part of it after a message of the user. */
interface Stretch {
  turn: number;
  /** The number of the turn in the log, which counts the turns of all its holders. */
  logged: number;
  /** The key of the fold with the earlier versions of a message, when the agent forgot this turn. */
  version?: string;
  rows: Row[];
  start: number;
  end: number;
  /** How long it waited for answers of the user. */
  waited: number;
  /** The turn came to its own end. One that was stopped or broke stays open to view until the next turn starts. */
  settled: boolean;
}

/** The work goes under one line; what was said last, the questions and the notices stay. */
function folded({ rows, start, end, waited }: Stretch): Row[] {
  const first = rows.findIndex((row) => row.kind === "tools" || row.kind === "text");
  const runs = rows.filter((row) => row.kind === "tools").length;
  if (!runs) return rows;
  const answer = rows.findLast((row) => row.kind === "text");
  const key = `f${rows[first]!.key}`;
  const out = rows.map((row): Row => {
    if (row.kind === "tools") return { ...row, fold: key, only: runs === 1 };
    return row.kind === "text" && row !== answer ? { ...row, fold: key } : row;
  });
  return out.toSpliced(first, 0, { key, kind: "fold", ms: Math.max(0, end - start - waited) || 0 });
}

/** The forgotten turns go under one line in their place. */
function versioned(stretches: Stretch[]): Row[] {
  let last: string | undefined;
  return stretches.flatMap((one) => {
    const rows = one.settled ? folded(one) : one.rows;
    const { version } = one;
    if (!version || !rows.length) return rows;
    const inside = rows.map((row): Row => ({ ...row, version }));
    if (version === last) return inside;
    last = version;
    return [{ key: version, kind: "versions" }, ...inside];
  });
}

/** A lost connection says what broke and what to do; another error stays as the agent gave it. */
function errorText(error: string | null | undefined): string {
  if (!error) return T("Ход закончился ошибкой", "The turn ended with an error");
  if (!isLostConnection(error)) return error;
  return T(
    `Пропала связь с API модели, ход агента оборвался. Проверьте интернет, VPN или прокси и напишите в сессию, чтобы продолжить. (${error})`,
    `The connection to the model's API was lost and the agent's turn broke off. Check the internet, VPN or proxy and write to the session to continue. (${error})`,
  );
}

/** `active`: the last turn still runs, so its call without a result runs too. `prefix`: keeps the keys of two sessions apart. */
export function feedRows(events: SessionEvent[], active = false, prefix = ""): Row[] {
  const answers = answersOf(events);
  const asked = new Map<string, number>();
  const stretches: Stretch[] = [];
  let turn = 0;
  let logged = 0;
  let now!: Stretch;
  const begin = (at: number) => stretches.push((now = { turn, logged, rows: [], start: at, end: at, waited: 0, settled: false }));
  /** What the first message of this turn replaces. */
  let replaces: "rewind" | "correction" | undefined;
  /** The turns that replaced a forgotten one, with the key of its fold: a message that is changed again keeps one fold. */
  const versions = new Map<number, string>();
  // The name of the role stands before the first row of the agent and after a message of the user.
  let needsHead = true;
  for (const event of events) {
    const key = prefix + eventKey(event);
    const at = Date.parse(event.at);
    if (event.kind === "turn_start") {
      for (const one of stretches) one.settled = true;
      turn++;
      logged = event.turn;
      const old = event.replaces;
      replaces = old ? (event.rewound ? "rewind" : "correction") : undefined;
      if (old && event.rewound) {
        const version = versions.get(old) ?? `v${prefix}${old}`;
        versions.set(logged, version);
        for (const one of stretches) if (one.logged >= old) one.version ??= version;
      }
      begin(at);
    } else if (!now) {
      logged = event.turn;
      begin(at);
    }
    now.end = at;
    const head = () => {
      if (needsHead) now.rows.push({ key: `h${key}`, kind: "head", at: event.at });
      needsHead = false;
    };
    switch (event.kind) {
      case "user": {
        if (event.source === "answer") break; // the card of the question shows it
        if (now.rows.length) begin(at);
        const own = event.source !== "queue";
        now.rows.push({ key, kind: "user", text: event.text, own, turn: logged, at: event.at, ...(own && replaces && { replaces }) });
        if (own) replaces = undefined;
        needsHead = true;
        break;
      }
      case "text":
        head();
        now.rows.push({ key, kind: "text", text: event.text, at: event.at });
        break;
      case "tool": {
        head();
        const last = now.rows.at(-1);
        if (last?.kind === "tools") {
          last.tools.push({ key, tool: event });
          last.at = event.at;
        } else {
          now.rows.push({ key: runKey(key), kind: "tools", tools: [{ key, tool: event }], live: null, at: event.at });
        }
        break;
      }
      case "ask":
        head();
        asked.set(event.id, at);
        now.rows.push({ key, kind: "ask", ask: event, answer: answers.get(event.id), at: event.at });
        break;
      case "answer":
        now.waited += at - (asked.get(event.ask_id) ?? at);
        break;
      case "system":
        now.rows.push({ key, kind: "pill", text: event.text || event.code || "", tone: "system", at: event.at });
        break;
      case "turn_end":
        if (event.reason === "interrupted") now.rows.push({ key, kind: "pill", text: T("Ход остановлен", "Turn stopped"), tone: "", at: event.at });
        else if (event.reason === "error") now.rows.push({ key, kind: "pill", text: errorText(event.error), tone: "error", at: event.at });
        else for (const one of stretches) one.settled ||= one.turn === turn;
    }
  }
  if (active)
    for (const row of stretches.filter((one) => one.turn === turn && !one.settled).flatMap((one) => one.rows))
      if (row.kind === "tools") row.live = row.tools.findLast(({ tool }) => tool.status === "running")?.tool ?? null;
  return versioned(stretches);
}

/** Those of `messages` that the log does not have yet. */
function unlogged(events: SessionEvent[], messages: QueuedMessage[] | undefined): QueuedMessage[] {
  if (!messages?.length) return [];
  const logged = new Set(events.flatMap((event) => (event.kind === "user" ? (event.messages ?? []) : [])));
  return messages.filter(({ id }) => !logged.has(id));
}

/** The messages that the agent gets when it has started and that the log does not have yet. */
export const arriving = (events: SessionEvent[], status: SessionStatus | null): QueuedMessage[] => unlogged(events, status?.arriving);

/** The messages that wait and that the log does not have yet. */
export const waiting = (events: SessionEvent[], status: SessionStatus | null): QueuedMessage[] => unlogged(events, status?.queued);

/** The text that the user starts from when they change the message of this turn. A rewind takes all their messages of it away, so all come back. */
export function editText(events: SessionEvent[], { turn, rewind }: { turn: number; rewind: boolean }): string {
  const own = events.flatMap((event) => (event.kind === "user" && event.turn === turn && event.source !== "queue" && event.source !== "answer" ? [event.text] : []));
  return rewind ? own.join("\n\n") : (own.at(-1) ?? "");
}

/** A call that an earlier session has left without a result does not run any more. */
const over = (event: SessionEvent): SessionEvent => (event.kind === "tool" && event.status === "running" ? { ...event, status: "interrupted" } : event);

/** The rows of the earlier sessions, each with the line under it. One without messages leaves no line. */
export function pastRows(sessions: EarlierSession[]): Row[] {
  return sessions.flatMap(({ sid, events, until }) => {
    const rows = feedRows(events.map(over), false, `${sid}/`).map((row): Row => ({ ...row, past: true }));
    return rows.length ? [...rows, { key: `${sid}/break`, kind: "break" as const, at: until }] : [];
  });
}

/** What the turn does now. */
export function currentWork(events: SessionEvent[], status: SessionStatus | null): string {
  if (status?.compacting) return T("Сжимаю контекст", "Compacting the context");
  const tool = events.findLast((event): event is SessionEvent & ToolEvent => event.kind === "tool" && event.status === "running");
  return tool ? normalizeToolPath(tool.title ?? "") || tool.name || T("Команда", "Command") : T("Думаю", "Thinking");
}

const finite = (value: unknown): number => (Number.isFinite(value) ? (value as number) : 0);

/**
 * The model of the session and its effort; empty: the default of the CLI, or not known. After a choice of the user only the
 * status counts: the last turn still ran on the old ones.
 */
export function modelParts(events: SessionEvent[], status: SessionStatus | null): { model: string; effort: string } {
  const turn = status?.model_source === "session" ? undefined : events.findLast((event) => event.kind === "turn_start");
  return { model: status?.model || turn?.model || "", effort: status?.effort || turn?.effort || "" };
}

/** What the session has spent. */
export function totals(events: SessionEvent[]): { cost: number; tokens: number } {
  let cost = 0;
  let tokens = 0;
  for (const event of events) {
    if (event.kind !== "usage") continue;
    cost += finite(event.cost);
    tokens += finite(event.input) + finite(event.output);
  }
  return { cost, tokens };
}

const COMMAND_TOOLS = new Set(["bash", "powershell", "shell", "execute"]);
const READ_TOOLS = new Set(["read", "read_file", "view_file"]);

/** Strips a spurious leading slash before a Windows drive letter (`/C:/foo` → `C:/foo`). */
export function normalizeToolPath(path: string): string {
  return /^\/[A-Za-z]:[\\/]/.test(path) ? path.slice(1) : path;
}

/** The full command text of a command tool call, or empty for non-command tools. */
export function toolCommand(tool: ToolEvent): string {
  if (typeof tool.input?.command === "string" && tool.input.command.trim()) return tool.input.command;
  if (COMMAND_TOOLS.has(tool.name.toLowerCase()) && tool.title?.trim()) return tool.title;
  return "";
}

/** The normalized file path of a file-read tool call, or null if not a file read or no path is present. */
export function toolReadPath(tool: ToolEvent): string | null {
  if (!READ_TOOLS.has(tool.name.toLowerCase())) return null;
  const raw = tool.input?.file_path ?? tool.input?.filePath ?? tool.input?.path;
  if (typeof raw !== "string") return null;
  const trimmed = raw.trim();
  return trimmed ? normalizeToolPath(trimmed) : null;
}

/** The input of a tool in one line. */
export function toolArgument({ title, input }: ToolEvent): string {
  const known = title || input?.command || input?.file_path || input?.filePath || input?.path || input?.pattern || input?.url;
  const first = String(known || (input ? JSON.stringify(input) : "")).split("\n")[0]!;
  return normalizeToolPath(first);
}
