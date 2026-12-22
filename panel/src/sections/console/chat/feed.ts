// The rows of the feed, made from the events of the session.
import { T } from "../../../lib/lang.svelte.ts";
import type { AnswerEvent, AskEvent, SessionEvent, SessionStatus, ToolEvent } from "./types.ts";

/** `key` stays with the row: a new event draws only its own row. */
export type Row = { key: string } & (
  | { kind: "head"; model: string | null; effort: string | null }
  | { kind: "user"; text: string }
  | { kind: "text"; text: string }
  | { kind: "tool"; tool: ToolEvent }
  | { kind: "ask"; ask: AskEvent; answer: AnswerEvent | undefined }
  | { kind: "pill"; text: string; tone: "" | "system" | "error" }
);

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

export function feedRows(events: SessionEvent[]): Row[] {
  const answers = answersOf(events);
  const rows: Row[] = [];
  let model: string | null = null;
  let effort: string | null = null;
  // The name of the role stands before the first row of the model, after a message of the user and after a change of the model.
  let needsHead = true;
  for (const event of events) {
    const key = eventKey(event);
    const head = () => {
      if (needsHead) rows.push({ key: `h${key}`, kind: "head", model, effort });
      needsHead = false;
    };
    switch (event.kind) {
      case "turn_start":
        needsHead ||= (event.model ?? null) !== model || (event.effort ?? null) !== effort;
        model = event.model ?? null;
        effort = event.effort ?? null;
        break;
      case "user":
        if (event.source === "answer") break; // the card of the question shows it
        rows.push({ key, kind: "user", text: event.text });
        needsHead = true;
        break;
      case "text":
        head();
        rows.push({ key, kind: "text", text: event.text });
        break;
      case "tool":
        head();
        rows.push({ key, kind: "tool", tool: event });
        break;
      case "ask":
        head();
        rows.push({ key, kind: "ask", ask: event, answer: answers.get(event.id) });
        break;
      case "system":
        rows.push({ key, kind: "pill", text: event.text || event.code || "", tone: "system" });
        break;
      case "turn_end":
        if (event.reason === "interrupted") rows.push({ key, kind: "pill", text: T("Ход остановлен", "Turn stopped"), tone: "" });
        if (event.reason === "error")
          rows.push({ key, kind: "pill", text: event.error || T("Ход закончился ошибкой", "The turn ended with an error"), tone: "error" });
    }
  }
  return rows;
}

/** What the turn does now. */
export function currentWork(events: SessionEvent[], status: SessionStatus | null): string {
  if (status?.compacting) return T("Сжимаю контекст", "Compacting the context");
  const tool = events.findLast((event): event is SessionEvent & ToolEvent => event.kind === "tool" && event.status === "running");
  return tool ? tool.title || tool.name || T("Команда", "Command") : T("Думаю", "Thinking");
}

const finite = (value: unknown): number => (Number.isFinite(value) ? (value as number) : 0);

/** The model of the session and what it has spent. */
export function totals(events: SessionEvent[], status: SessionStatus | null): { model: string; cost: number; tokens: number } {
  let cost = 0;
  let tokens = 0;
  for (const event of events) {
    if (event.kind !== "usage") continue;
    cost += finite(event.cost);
    tokens += finite(event.input) + finite(event.output);
  }
  const turn = events.findLast((event) => event.kind === "turn_start");
  return { model: [status?.model || turn?.model, status?.effort || turn?.effort].filter(Boolean).join(" · "), cost, tokens };
}

/** The input of a tool in one line. */
export function toolArgument({ title, input }: ToolEvent): string {
  const known = title || input?.command || input?.filePath || input?.path || input?.pattern || input?.url;
  return String(known || (input ? JSON.stringify(input) : "")).split("\n")[0]!;
}
