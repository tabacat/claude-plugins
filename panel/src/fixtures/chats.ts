// The chats of StoryService: a history for each session, and what the user sends stays in it.
import type { SessionModels, SessionTools, Task } from "../lib/types.ts";
import type { History, SessionEvent, SessionStatus } from "../sections/console/chat/types.ts";
import type { FakeConnections } from "./connections.ts";
import { chatFixture } from "./index.ts";

type Request = Record<string, unknown>;

/** The status of a chat for the state of a session in the list of its task. */
const STATUS: Record<string, string> = { working: "running", waiting: "waiting", idle: "idle", failed: "failed" };

function coordinatorHistory(sid: string): History {
  const { status, events } = chatFixture();
  const at = (minutes: number) => new Date(Date.now() - minutes * 60_000).toISOString();
  return {
    sid,
    status: { ...status, status: "running", waiting_for: null, model: "claude-sonnet-5-6", effort: "medium", turn_at: at(1) },
    events: [
      { v: 1, seq: 1, at: at(12), turn: 1, kind: "turn_start", model: "claude-sonnet-5-6", effort: "medium" },
      { v: 1, seq: 2, at: at(12), turn: 1, kind: "user", id: "u1", text: "Добавь в корзину кэш итогов и посмотри, что ждёт меня." },
      { v: 1, seq: 3, at: at(12), turn: 1, kind: "tool", id: "t1", name: "Bash", title: "takt status --active", input: { command: "takt status --active" }, status: "done", output: "cache-cart-totals  in_progress" },
      { v: 1, seq: 4, at: at(11), turn: 1, kind: "text", id: "x1", text: "Поставил задачу `cache-cart-totals`.\n\nЖдут вас:\n\n- **push-settings** — вопрос планировщика" },
      { v: 1, seq: 5, at: at(11), turn: 1, kind: "turn_end", reason: "stop" },
      { v: 1, seq: 6, at: at(2), turn: 2, kind: "tool", id: `${sid}-bg1`, name: "agent", title: "Explore Dock.svelte layout", status: "running", input: { role: "Panel Layout Explorer" } },
      { v: 1, seq: 7, at: at(2), turn: 2, kind: "tool", id: `${sid}-bg2`, name: "bash", title: "npm run dev -- --port 5173", status: "running", input: { run_in_background: true }, output: "VITE v8.4.5  ready in 312 ms\n  ➜  Local:   http://localhost:5173/" },
      { v: 1, seq: 8, at: at(3), turn: 2, kind: "tool", id: `${sid}-bg3`, name: "agent", title: "Check Storybook stories", status: "done", input: { role: "Stories Explorer" }, output: "Found 54 *.stories.svelte files." },
      { v: 1, seq: 9, at: at(4), turn: 2, kind: "tool", id: `${sid}-bg4`, name: "bash", title: "vitest run src/kit/dock.test.ts", status: "error", input: { run_in_background: true }, output: "FAIL src/kit/dock.test.ts > arrange > flexible stack\nAssertionError: expected 1224 to be 1200" },
      ...events.filter((event) => event.kind === "context").map((event) => ({ ...event, seq: 10, at: at(1) })),
    ],
  };
}

/** The captured chat, as the session `sid` of this task. Only a session that waits has the question. */
function taskHistory(sid: string, task: Task): History {
  const { status, events } = chatFixture();
  const state = task.session?.id === sid ? task.session.state : task.session_steps?.items.findLast((item) => item.sid === sid)?.state;
  const now = STATUS[state ?? ""] ?? "stopped";
  const at = status.turn_at ?? new Date().toISOString();
  const baseSeq = events.reduce((max, event) => Math.max(max, event.seq), 0);
  const turn = events.reduce((max, event) => Math.max(max, event.turn), 1);
  const bg: SessionEvent[] = now === "running" || now === "waiting" ? [
    { v: 1, seq: baseSeq + 1, turn, kind: "tool", id: `${sid}-bg1`, at, name: "agent", title: "Explore Dock.svelte layout", status: now === "running" ? "running" : "done", input: { role: "Panel Layout Explorer" } },
    { v: 1, seq: baseSeq + 2, turn, kind: "tool", id: `${sid}-bg2`, at, name: "bash", title: "npm run dev -- --port 5173", status: now === "running" ? "running" : "done", input: { run_in_background: true }, output: "VITE v8.4.5  ready in 312 ms\n  ➜  Local:   http://localhost:5173/" },
    { v: 1, seq: baseSeq + 3, turn, kind: "tool", id: `${sid}-bg3`, at, name: "bash", title: "vitest run src/kit/dock.test.ts", status: "error", input: { run_in_background: true }, output: "FAIL src/kit/dock.test.ts > arrange > flexible stack\nAssertionError: expected 1224 to be 1200" },
    { v: 1, seq: baseSeq + 4, turn, kind: "plan", id: "plan", at, entries: [
      { title: "Redesign dock tabs in Visual Studio style", status: "done" },
      { title: "Add collapsible background tasks sidebar", status: now === "running" ? "in_progress" : "done" },
    ] },
  ] : [];
  return {
    sid,
    status: { ...status, status: now, ...(now !== "waiting" && { waiting_for: null }) },
    events: [
      ...events.filter((event) => event.kind !== "ask" || now === "waiting")
        .map((event) => (event.kind === "user" ? { ...event, text: `Задача ${task.id}: ${task.title ?? ""}` } : event)),
      ...bg,
    ],
  };
}

const HARNESSES = [{ id: "claude", name: "Claude Code" }, { id: "opencode", name: "opencode" }];
const harnessOf = (sid: string): string => (sid.startsWith("opencode-") ? "opencode" : "claude");

/** The CLIs that can take the chat for `session_tools`: that of the session first. */
export function sessionTools(sid: string): SessionTools {
  const tool = harnessOf(sid);
  return { tool, tools: HARNESSES.toSorted((a, b) => Number(b.id === tool) - Number(a.id === tool)) };
}

/** What a CLI, without `tool` that of the session, offers for `session_models`. */
export function sessionModels(sid: string, tool = harnessOf(sid)): SessionModels {
  const list = (...models: string[]) => models.map((one) => ({ value: one, label: one }));
  return tool === "opencode"
    ? {
      tool, name: "opencode", model_format: "provider/model", efforts: ["low", "medium", "high"],
      models: list("deepseek-v4", "deepseek-chat", "gpt-5", "gpt-5-mini", "qwen3-coder", "qwen3-max", "kimi-k2", "glm-5", "grok-code"),
    }
    : { tool, name: "Claude Code", model_format: "alias", models: list("opus", "sonnet", "haiku", "fable"), efforts: ["low", "medium", "high", "xhigh", "max"] };
}

export class StoryChats {
  readonly #connections: FakeConnections;
  readonly #histories = new Map<string, History>();

  constructor(connections: FakeConnections) {
    this.#connections = connections;
  }

  has = (sid: string): boolean => this.#histories.has(sid);

  /** Without a task it is the chat of a coordinator. */
  history(sid: string, task?: Task): History {
    let history = this.#histories.get(sid);
    if (!history) this.#histories.set(sid, (history = task ? taskHistory(sid, task) : coordinatorHistory(sid)));
    return history;
  }

  /** What the user sends or answers comes back as an event. No agent goes on with it. */
  readonly actions: Record<string, (request: Request) => object> = {
    session_send: ({ value }) => {
      const { sid, text } = value as { sid: string; text: string };
      return this.#add(sid, { kind: "user", text });
    },
    session_answer: ({ value }) => {
      const { sid, ...answer } = value as { sid: string; ask_id: string; reply: string | string[]; text?: string };
      return this.#add(sid, { kind: "answer", ...answer }, "running");
    },
    session_interrupt: ({ value }) => {
      const { sid } = value as { sid: string };
      const turn = this.#histories.get(sid)?.events.at(-1)?.turn;
      const said = this.#histories.get(sid)?.events.filter((event) => event.kind === "user" && event.turn === turn) ?? [];
      const own = said.filter((event) => event.kind === "user" && event.source !== "queue");
      const rewind = own.length === said.length && /^(claude|codex|opencode)-/.test(sid);
      return this.#add(sid, { kind: "turn_end", reason: "interrupted" }, "idle", own.length && turn ? { turn, rewind } : null);
    },
    session_edit: ({ value }) => {
      const { sid, turn, text } = value as { sid: string; turn: number; text: string };
      const rewound = !!this.#histories.get(sid)?.status.edit?.rewind;
      this.#add(sid, { kind: "turn_start", turn: turn + 1, replaces: turn, rewound }, "running");
      return this.#add(sid, { kind: "user", text });
    },
    session_continue: ({ value }) => this.#add((value as { sid: string }).sid, { kind: "turn_start" }, "running"),
    session_tools: ({ value }) => sessionTools((value as { sid: string }).sid),
    session_models: ({ value }) => {
      const { sid, tool } = value as { sid: string; tool?: string };
      return sessionModels(sid, tool);
    },
    session_model: ({ value }) => {
      const { sid, tool, model, effort } = value as { sid: string; tool?: string; model: string; effort: string };
      if (tool && tool !== harnessOf(sid)) return this.#move(sid, tool, model, effort);
      const history = this.#histories.get(sid);
      if (history) history.status = { ...history.status, model, effort, model_source: "session" };
      return this.#add(sid, { kind: "system", code: "holder_end", text: `Модель чата изменена: ${[model || "модель по умолчанию", effort].filter(Boolean).join(" · ")}` });
    },
  };

  /** The chat goes on in a new session, which has no messages yet and shows those of the old one above. */
  #move(from: string, tool: string, model: string, effort: string): object {
    const sid = `${tool}-moved-${this.#histories.size}`;
    const old = this.#histories.get(from);
    if (old) old.status = { ...old.status, status: "stopped" };
    const status = { ...old?.status, status: "idle", model, effort, model_source: "session" as const, previous: from, started_at: new Date().toISOString(), turn_at: null, edit: null };
    this.#histories.set(sid, { sid, status, events: [] });
    return { sid, moved: from, tool, model, effort };
  }

  /** With a new status the message that the user can change is `edit`, or none. */
  #add(sid: string, body: object, status?: string, edit: SessionStatus["edit"] = null): object {
    const history = this.#histories.get(sid);
    if (!history) return { ok: true };
    const last = history.events.at(-1);
    const event = { v: 1, seq: (last?.seq ?? 0) + 1, at: new Date().toISOString(), turn: last?.turn ?? 1, ...body } as SessionEvent;
    history.events.push(event);
    if (status) history.status = { ...history.status, status, waiting_for: null, edit };
    for (const chat of this.#connections.live.openChats) {
      if (chat.sid !== sid) continue;
      chat.events(event);
      chat.session(history.status);
    }
    return { ok: true };
  }
}
