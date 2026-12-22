import { type Adapter, type Ask, num, type Server, type Sink, type Source, toolTitle } from "./adapter";
import type { Event } from "./events";
import { type StdioProcess, startProcess } from "./process";
import type { Launch } from "./record";

type Obj = Record<string, unknown>;

const obj = (v: unknown): Obj => (v && typeof v === "object" && !Array.isArray(v) ? (v as Obj) : {});
const str = (v: unknown): string => (typeof v === "string" ? v : v == null ? "" : String(v));

/** The cumulative token counts of an agy `result`. */
export interface Totals {
  input: number;
  output: number;
  thinking: number;
  cache_read: number;
}

const zero: Totals = { input: 0, output: 0, thinking: 0, cache_read: 0 };

export interface AntigravityOptions {
  /** A turn whose agy prints nothing for this long ends with an error and agy starts again. */
  silenceMs?: number;
  /** How long `close` waits for agy to end after its stdin closed. */
  closeWaitMs?: number;
  /** Starts a process; tests put a fake in. */
  start?: typeof startProcess;
}

/** The step of the current turn that text and tool updates belong to. */
interface Step {
  text: string;
  /** Who took the plain id `<turn>:<step>`: the first of the text and the tool; the other one adds a suffix. */
  plain: "text" | "tool" | null;
  /** The text last written for the step: an unchanged text is not written again. */
  written: string;
}

// a line of agy's stderr that says a tool was refused without asking (no approvals in headless mode)
const softDeny = /soft[- ]?den|\bdenied\b|requires? (user )?approval|not (allowed|permitted)/i;

/**
 * Antigravity CLI (`agy`) over stream-json: one `agy --input-format stream-json --output-format stream-json` process
 * per open session. Each user message is one stdin line `{"event":"user","message":{"content":"…"}}` and each turn ends
 * with its own `result`; closing stdin ends agy. agy sends no permission or question event and takes no control
 * message, so there are no asks. The adapter owns the process: interrupt and the silence limit kill it and start a new
 * one on the same conversation (`--conversation <id>`), and only an exit that nobody asked for reaches the holder.
 */
export class Antigravity implements Adapter {
  readonly server: Server;
  private proc: StdioProcess | null = null;
  private thread: string | null = null;
  private sink: Sink | null = null;
  private early: ((sink: Sink) => void)[] = [];
  private busy = false;
  private queue: { text: string; source: Source }[] = [];
  private steps = new Map<number, Step>();
  private lastStep: number | null = null;
  private turnTag = 0;
  private silence: ReturnType<typeof setTimeout> | null = null;
  private closing = false;
  private base: Totals;
  private unexpected!: (exit: { code: number | null; tail: string }) => void;
  private readonly silenceMs: number;
  private readonly closeWaitMs: number;
  private readonly start: typeof startProcess;

  constructor(
    readonly launch: Launch,
    state: Record<string, unknown> = {},
    options: AntigravityOptions = {},
  ) {
    this.silenceMs = options.silenceMs ?? 20 * 60_000;
    this.closeWaitMs = options.closeWaitMs ?? 10_000;
    this.start = options.start ?? startProcess;
    this.base = totalsOf(state.usage_base);
    const exited = new Promise<{ code: number | null; tail: string }>((resolve) => {
      this.unexpected = resolve;
    });
    const self = this;
    this.server = {
      url: "",
      password: null,
      get pid() {
        return self.proc?.pid ?? 0;
      },
      exited,
      kill: () => {
        this.closing = true;
        this.proc?.kill();
      },
    };
  }

  async open(threadId: string | null): Promise<string | null> {
    this.thread = threadId;
    this.spawn();
    return threadId;
  }

  watch(sink: Sink): void {
    this.sink = sink;
    const early = this.early;
    this.early = [];
    for (const report of early) {
      report(sink);
    }
  }

  async send(text: string, busy: boolean, source: Source): Promise<"sent" | "queued"> {
    if (busy || this.busy) {
      // agy takes the next message after its turn: it becomes the next turn
      this.queue.push({ text, source });
      return "queued";
    }
    this.write(text);
    return "sent";
  }

  async interrupt(): Promise<void> {
    if (!this.busy) {
      return;
    }
    // stream-json has no interrupt message: end this agy and go on with a new one on the same conversation
    this.restart();
    this.report((s) => s.turnEnded("interrupted"));
    this.deliverQueued();
  }

  async reply(_ask: Ask, _reply: string | string[], _text?: string): Promise<void> {
    throw new Error("agy asks nothing in headless mode");
  }

  async close(): Promise<void> {
    this.closing = true;
    this.clearSilence();
    const proc = this.proc;
    if (!proc) {
      return;
    }
    proc.endInput();
    const ended = await Promise.race([
      proc.exited.then(() => true),
      new Promise<boolean>((r) => setTimeout(() => r(false), this.closeWaitMs)),
    ]);
    if (!ended) {
      proc.kill();
    }
  }

  // --- the process ---

  private spawn(): void {
    const argv = [...this.launch.serve_argv, ...(this.thread ? ["--conversation", this.thread] : [])];
    const proc = this.start(
      argv,
      this.launch.cwd,
      this.launch.env,
      (line) => {
        if (this.proc === proc) {
          this.onLine(line);
        }
      },
      (line) => {
        if (this.proc === proc && softDeny.test(line)) {
          this.report((s) => s.part({ kind: "system", code: "soft_deny", text: line.trim() }));
        }
      },
    );
    this.proc = proc;
    this.report((s) => s.process(proc.pid));
    void proc.exited.then((exit) => {
      if (this.proc === proc && !this.closing) {
        this.clearSilence();
        this.unexpected(exit);
      }
    });
  }

  /** Ends the current agy (an expected exit) and starts a new one on the same conversation. */
  private restart(): void {
    const old = this.proc;
    this.proc = null; // its exit and its last lines are not reported
    this.clearSilence();
    this.busy = false;
    old?.kill();
    this.spawn();
  }

  private write(text: string): void {
    const line = JSON.stringify({ event: "user", message: { content: text } });
    // a message before agy is ready waits in the stdin pipe until agy reads it
    if (!this.proc?.write(line)) {
      throw new Error("agy is not running");
    }
    this.busy = true;
    this.turnTag = this.sink?.turn ?? this.turnTag + 1;
    this.steps.clear();
    this.lastStep = null;
    this.armSilence();
  }

  private deliverQueued(): void {
    if (!this.queue.length || this.busy) {
      return;
    }
    const queued = this.queue;
    this.queue = [];
    const text = queued.map((q) => q.text).join("\n\n");
    for (const q of queued) {
      this.report((s) => s.delivered(q.text, q.source));
    }
    try {
      this.write(text);
    } catch (e) {
      this.report((s) => s.turnEnded("error", `could not send the message: ${e instanceof Error ? e.message : String(e)}`));
    }
  }

  private armSilence(): void {
    this.clearSilence();
    this.silence = setTimeout(() => {
      if (!this.busy) {
        return;
      }
      const minutes = Math.round(this.silenceMs / 60_000);
      const span = minutes ? `${minutes} min` : `${this.silenceMs / 1000} s`;
      const tail = this.proc?.tail() ?? "";
      this.restart();
      this.report((s) => s.turnEnded("error", `agy sent nothing for ${span}${tail ? `: ${tail.slice(-400)}` : ""}`));
      this.deliverQueued();
    }, this.silenceMs);
  }

  private clearSilence(): void {
    if (this.silence) {
      clearTimeout(this.silence);
      this.silence = null;
    }
  }

  /** Reports to the sink, or keeps the report until `watch` gives one. */
  private report(fn: (sink: Sink) => void): void {
    if (this.sink) {
      fn(this.sink);
    } else {
      this.early.push(fn);
    }
  }

  // --- the events ---

  onLine(line: string): void {
    let event: Obj;
    try {
      event = obj(JSON.parse(line));
    } catch {
      return; // not an event of stream-json
    }
    if (this.busy) {
      this.armSilence();
    }
    // the name of the event is in `event`, its data in the object of the same name; `init` has its conversation_id
    // beside that object, the other events inside it
    const name = str(event.event);
    const data = obj(event[name]);
    const conversation = str(event.conversation_id ?? data.conversation_id);
    if (conversation && conversation !== this.thread) {
      this.thread = conversation;
      this.report((s) => s.thread(conversation));
    }
    switch (name) {
      case "step_update":
        this.step(data);
        break;
      case "result":
        this.result(data);
        break;
    }
  }

  private id(step: number, suffix = ""): string {
    return `${this.turnTag}:${step}${suffix}`;
  }

  private step(event: Obj): void {
    const index = typeof event.step_index === "number" ? event.step_index : (this.lastStep ?? 0);
    if (this.lastStep !== null && this.lastStep !== index) {
      this.flushText(this.lastStep);
    }
    this.lastStep = index;
    let step = this.steps.get(index);
    if (!step) {
      step = { text: "", plain: null, written: "" };
      this.steps.set(index, step);
    }
    const delta = str(event.text_delta);
    if (delta) {
      step.text += delta;
    }
    const state = str(event.state).toUpperCase();
    const info = obj(event.tool_info);
    if (Object.keys(info).length) {
      const id = this.partId(step, index, "tool");
      const name = str(info.name) || str(event.tool_name) || "tool";
      const input = info.parameters ?? {};
      const error = obj(info.error);
      const failed = Object.keys(error).length > 0 || (typeof info.error === "string" && info.error !== "");
      const status = state === "DONE" ? (failed ? "error" : "done") : "running";
      const output = failed ? str(error.message ?? error.type ?? info.error) : str(info.output);
      this.report((s) =>
        s.part({
          kind: "tool",
          id,
          name,
          title: toolTitle(name, input),
          input,
          status,
          output,
        }),
      );
    }
    if (state === "DONE") {
      this.flushText(index);
    }
  }

  private flushText(index: number): void {
    const step = this.steps.get(index);
    if (!step || !step.text.trim() || step.text === step.written) {
      return;
    }
    const text = step.text;
    step.written = text;
    const id = this.partId(step, index, "text");
    this.report((s) => s.part({ kind: "text", id, text }));
  }

  // the id of the text or the tool of a step: the first of them keeps `<turn>:<step>`, the other adds its kind, and
  // the id of a step never changes
  private partId(step: Step, index: number, part: "text" | "tool"): string {
    step.plain ??= part;
    return this.id(index, step.plain === part ? "" : `:${part}`);
  }

  private result(event: Obj): void {
    for (const index of this.steps.keys()) {
      this.flushText(index);
    }
    this.clearSilence();
    // a result without usage says nothing about the tokens: no usage, and the base stays
    if (event.usage && typeof event.usage === "object") {
      this.usage(totalsOf(event.usage));
    }
    this.busy = false;
    const status = str(event.status);
    if (status === "SUCCESS") {
      this.report((s) => s.turnEnded("stop"));
    } else {
      const error = errorOf(event.error) || (status ? `agy ended the turn: ${status.toLowerCase()}` : "agy ended the turn without a status");
      this.report((s) => s.turnEnded("error", error));
    }
    this.deliverQueued();
  }

  private usage(totals: Totals): void {
    // result.usage is cumulative: the turn is the difference to the previous result; a count that went down started again
    const base = (Object.keys(zero) as (keyof Totals)[]).some((k) => totals[k] < this.base[k]) ? zero : this.base;
    const input = totals.input - base.input;
    const usage: Event = {
      kind: "usage",
      id: `${this.turnTag}:usage`,
      input,
      output: totals.output - base.output,
      reasoning: totals.thinking - base.thinking,
      cache_read: totals.cache_read - base.cache_read,
      cache_write: 0,
      cost: 0,
      context: input,
    };
    this.base = totals;
    const saved = { ...totals };
    this.report((s) => {
      s.part(usage);
      s.state({ usage_base: saved });
    });
  }
}

/** The token counts of an agy `usage` object (or of a saved base). */
export function totalsOf(usage: unknown): Totals {
  const u = obj(usage);
  return {
    input: num(u.input_tokens ?? u.input),
    output: num(u.output_tokens ?? u.output),
    thinking: num(u.thinking_tokens ?? u.thinking),
    cache_read: num(u.cache_read_tokens ?? u.cache_read),
  };
}

function errorOf(error: unknown): string {
  if (typeof error === "string") {
    return error;
  }
  const e = obj(error);
  return str(e.message ?? e.type ?? "");
}
