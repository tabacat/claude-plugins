import {
  type Adapter,
  type Ask,
  CompactionStopped,
  DefaultRequestTimeouts,
  Http,
  keepStreaming,
  num,
  type RequestTimeouts,
  type Rewound,
  type Server,
  type Sink,
  sleep,
  toolTitle,
  usageOf,
} from "./adapter";
import { type ContextEvent, explained, type Question } from "./events";
import { diffOf, errorText, perQuestion, splitModel } from "./opencode2";
import { type ContextEntry, type ContextPart, estimatedContext, promptSize, toolPart } from "./opencodeContext";
import type { Launch } from "./record";

type Obj = Record<string, unknown>;

const obj = (v: unknown): Obj => (v && typeof v === "object" ? (v as Obj) : {});
const str = (v: unknown): string => (typeof v === "string" ? v : v == null ? "" : String(v));

/**
 * opencode 1 (verified on 1.19.5): the classic surface of `opencode serve`. Parts come from `message.part.updated`
 * (a part is complete when its time has an end, a tool when its state is completed or error), turns from
 * `session.status`/`session.idle`/`session.error`, asks from `permission.asked` and `question.asked`. A compaction
 * is an assistant message with `summary: true`: it is not a reply, so its parts are not reported. It has no route for
 * what fills the context: that is estimated from the messages.
 *
 * A rewind goes on in a fork of the session, which holds copies of the earlier messages under new ids. The log has the
 * originals, so nothing of a copy is reported: `copied` of the state is the id of the last one.
 */
export class Opencode1 implements Adapter {
  readonly http: Http;
  private session = "";
  private readonly abort = new AbortController();
  private readonly roles = new Map<string, string>();
  private readonly sent = new Set<string>();
  private readonly summaries = new Set<string>();
  /** The context window per `provider/model`, from the server's provider list. */
  private readonly limits = new Map<string, number>();
  /** The model of the last assistant message, `provider/model`. */
  private model: string | null = null;
  /** The running compaction: whether it started, what failed, and the call that ends the wait. */
  private compaction: { busy: boolean; error: string; idle: () => void } | null = null;
  private sink: Sink | null = null;
  /** The id of the message that began the turn; null until opencode has told it. */
  private ref: string | null = null;
  /** When that message was sent. */
  private sentAt = 0;
  /** The messages that the fork of a rewind has copied. */
  private copies = new Set<string>();

  constructor(
    readonly launch: Launch,
    server: Server,
    readonly timeouts: RequestTimeouts = DefaultRequestTimeouts,
    readonly state: Record<string, unknown> = {},
  ) {
    this.http = new Http(server.url, server.password, timeouts.call);
    this.model = launch.model ?? null;
  }

  private async loadLimits(): Promise<void> {
    if (this.limits.size) {
      return;
    }
    const list = obj(await this.http.call("GET", `/config/providers${this.q()}`)).providers;
    for (const provider of (Array.isArray(list) ? list : []).map(obj)) {
      for (const [id, model] of Object.entries(obj(provider.models))) {
        const limit = num(obj(obj(model).limit).context);
        if (limit > 0) {
          this.limits.set(`${str(provider.id)}/${id}`, limit);
        }
      }
    }
  }

  async compact(): Promise<{ after?: number }> {
    const model = splitModel(this.model);
    if (!model) {
      throw new Error("the model of the session is not known");
    }
    let idle = () => {};
    const ended = new Promise<void>((resolve) => {
      idle = resolve;
    });
    const state = { busy: false, error: "", idle };
    this.compaction = state;
    try {
      // the answer comes when the summary is ready (or the session was aborted); the session's idle follows at once
      const body = { providerID: model.provider, modelID: model.id };
      await this.http.call("POST", `/session/${this.session}/summarize${this.q()}`, body, this.timeouts.compact);
      await Promise.race([ended, sleep(2000)]);
      if (state.error) {
        await sleep(300); // an abort reports idle twice
        throw new Error(state.error);
      }
      // the size of the summary is not the size of the context (the system prompt and the tools are not in it), so
      // the size after the compaction is not known until the next turn
      return {};
    } finally {
      this.compaction = null;
    }
  }

  /** Estimated from the messages of the session, from the summary of the last compaction on. */
  async contextUsage(): Promise<ContextEvent | null> {
    try {
      const list = await this.http.call("GET", `/session/${this.session}/message${this.q()}`);
      await this.loadLimits();
      const all = (Array.isArray(list) ? list : []).map(obj);
      const summary = all.map((m) => obj(m.info).summary === true && obj(m.info).role === "assistant").lastIndexOf(true);
      const messages = all.slice(Math.max(summary, 0));
      const last = messages.map((m) => obj(m.info)).reverse().find((i) => i.role === "assistant" && i.summary !== true) ?? {};
      const model = this.model ?? `${str(last.providerID)}/${str(last.modelID)}`;
      return estimatedContext(messages.flatMap(entriesOf), this.limits.get(model));
    } catch {
      return null;
    }
  }

  private q(): string {
    return `?directory=${encodeURIComponent(this.launch.cwd)}`;
  }

  async open(threadId: string | null): Promise<string> {
    if (threadId) {
      await this.http.call("GET", `/session/${encodeURIComponent(threadId)}${this.q()}`, undefined, this.timeouts.open);
      this.session = threadId;
      if (this.state.copied) {
        const ids = await this.messageIds(threadId);
        this.copies = new Set(ids.slice(0, ids.indexOf(str(this.state.copied)) + 1));
      }
      return threadId;
    }
    const created = obj(await this.http.call("POST", `/session${this.q()}`, {}, this.timeouts.open));
    this.session = str(created.id);
    if (!this.session) {
      throw new Error("opencode did not return a session id");
    }
    return this.session;
  }

  private async messageIds(session: string): Promise<string[]> {
    const messages = await this.http.call("GET", `/session/${encodeURIComponent(session)}/message${this.q()}`, undefined, this.timeouts.open);
    return (Array.isArray(messages) ? messages : []).map((m) => str(obj(obj(m).info).id));
  }

  turnRef(): string | null {
    return this.ref;
  }

  /** The session goes on in a fork without the message. Not `/revert`: that one also takes the files back. */
  async rewind(threadId: string, ref: string): Promise<Rewound> {
    const thread = await this.open(threadId);
    if (!(await this.messageIds(thread)).includes(ref)) {
      return { thread, rewound: true };
    }
    try {
      const path = `/session/${encodeURIComponent(thread)}/fork${this.q()}`;
      const fork = str(obj(await this.http.call("POST", path, { messageID: ref }, this.timeouts.open)).id);
      if (!fork) {
        throw new Error("opencode did not return the id of the fork");
      }
      const copies = await this.messageIds(fork);
      this.session = fork;
      this.copies = new Set(copies);
      return { thread: fork, rewound: true, state: { copied: copies.at(-1) ?? null } };
    } catch (e) {
      return { thread, rewound: false, error: e instanceof Error ? e.message : String(e) }; // the session itself did not change
    }
  }

  watch(sink: Sink): void {
    this.sink = sink;
    void this.loadLimits().catch(() => {}); // without it the usage has no window; the next send tries again
    keepStreaming(this.http, `/event${this.q()}`, (e) => this.onEvent(e), () => this.resync(), sink, this.abort.signal);
  }

  async send(text: string, busy: boolean): Promise<"sent"> {
    // a prompt to a busy session waits in opencode's queue and runs after the current step
    this.sent.add(text);
    if (!busy) {
      this.ref = null;
      this.sentAt = Date.now();
    }
    void this.loadLimits().catch(() => {});
    const body: Obj = { parts: [{ type: "text", text }] };
    const model = splitModel(this.launch.model);
    if (model) {
      body.model = { providerID: model.provider, modelID: model.id };
    }
    if (this.launch.agent) {
      body.agent = this.launch.agent;
    }
    if (this.launch.variant) {
      body.variant = this.launch.variant;
    }
    await this.http.call("POST", `/session/${this.session}/prompt_async${this.q()}`, body, this.timeouts.accept);
    return "sent";
  }

  async interrupt(): Promise<void> {
    await this.http.call("POST", `/session/${this.session}/abort${this.q()}`);
  }

  async reply(ask: Ask, reply: string | string[], text?: string): Promise<void> {
    if (ask.kind === "permission") {
      const decision = ["once", "always", "reject"].includes(str(reply)) ? str(reply) : "reject";
      await this.http.call("POST", `/permission/${ask.id}/reply${this.q()}`, {
        reply: decision,
        ...(text ? { message: text } : {}),
      });
      return;
    }
    if (reply === "reject" && !text) {
      await this.http.call("POST", `/question/${ask.id}/reject${this.q()}`);
      return;
    }
    const answers = perQuestion(ask.questions ?? [], reply, text);
    while (answers.length < (ask.questions ?? []).length) {
      answers.push([]);
    }
    await this.http.call("POST", `/question/${ask.id}/reply${this.q()}`, { answers });
  }

  async close(): Promise<void> {
    this.abort.abort();
  }

  onEvent(event: Obj): void {
    const sink = this.sink;
    const type = str(event.type);
    const p = obj(event.properties);
    const sid = p.sessionID ?? obj(p.part).sessionID ?? obj(p.info).sessionID;
    if (!sink || sid !== this.session) {
      return;
    }
    if (this.compaction && this.compacting(this.compaction, type, p)) {
      return;
    }
    switch (type) {
      case "message.updated": {
        const info = obj(p.info);
        this.message(info);
        break;
      }
      case "message.part.updated":
        this.part(obj(p.part));
        break;
      case "session.status": {
        const status = str(obj(p.status).type);
        if (status === "busy") {
          sink.turnStarted();
        } else if (status === "idle") {
          sink.turnEnded("stop");
        }
        break;
      }
      case "session.idle":
        sink.turnEnded("stop");
        break;
      case "session.compacted": // by opencode itself, during a turn
        sink.part({ kind: "system", code: "compacted", text: "Контекст сжат" });
        break;
      case "session.error": {
        const error = obj(p.error);
        if (error.name === "MessageAbortedError") {
          sink.turnEnded("interrupted");
        } else {
          sink.turnEnded("error", errorText(error) || str(error.name) || "opencode reported an error");
        }
        break;
      }
      case "permission.asked":
        sink.asked(permissionAsk(p));
        break;
      case "permission.replied":
        sink.answered(str(p.requestID), str(p.reply));
        break;
      case "question.asked":
        sink.asked(questionAsk(p));
        break;
      case "question.replied":
        sink.answered(str(p.requestID), "answer");
        break;
      case "question.rejected":
        sink.answered(str(p.requestID), "reject");
        break;
    }
  }

  private message(info: Obj): void {
    const id = str(info.id);
    this.roles.set(id, str(info.role));
    // opencode can report an older message of the user again
    if (info.role === "user" && !this.ref && this.sentAt && num(obj(info.time).created) >= this.sentAt) {
      this.ref = id;
    }
    if (info.summary === true) {
      this.summaries.add(id);
    } else if (info.role === "assistant" && info.providerID && info.modelID) {
      this.model = `${str(info.providerID)}/${str(info.modelID)}`;
    }
  }

  /** The state events of a compaction are not a turn; true when the event was one of them. */
  private compacting(state: { busy: boolean; error: string; idle: () => void }, type: string, p: Obj): boolean {
    switch (type) {
      case "session.status":
        state.busy ||= str(obj(p.status).type) === "busy";
        return true;
      case "session.idle":
        // the turn before the compaction can report its idle late
        if (state.busy) {
          state.idle();
        }
        return true;
      case "session.error": {
        const error = obj(p.error);
        state.error =
          error.name === "MessageAbortedError"
            ? CompactionStopped
            : errorText(error) || str(error.name) || "opencode reported an error";
        return true;
      }
      case "session.compacted":
        return true;
      default:
        return false;
    }
  }

  private part(part: Obj): void {
    const sink = this.sink;
    if (!sink || part.synthetic || this.summaries.has(str(part.messageID)) || this.copies.has(str(part.messageID))) {
      return;
    }
    const role = this.roles.get(str(part.messageID));
    const type = str(part.type);
    const id = str(part.id);
    if (role === "user") {
      return;
    }
    if (type === "text" && obj(part.time).end && str(part.text)) {
      if (role === undefined && this.sent.has(str(part.text))) {
        return; // the user's own prompt, its message not announced yet
      }
      sink.part({ kind: "text", id, text: str(part.text) });
    } else if (type === "reasoning" && obj(part.time).end && str(part.text).trim()) {
      sink.part({ kind: "reasoning", id, text: str(part.text) });
    } else if (type === "tool") {
      const state = obj(part.state);
      const status = str(state.status);
      const name = str(part.tool);
      const title = str(state.title) || toolTitle(name, state.input);
      if (status === "running") {
        sink.part({ kind: "tool", id, name, title, input: state.input ?? {}, status: "running", output: "" });
      } else if (status === "completed" || status === "error") {
        const diff = diffOf(state.metadata);
        sink.part({
          kind: "tool",
          id,
          name,
          title,
          input: state.input ?? {},
          status: status === "completed" ? "done" : "error",
          output: status === "completed" ? str(state.output) : str(state.error),
          ...(diff ? { diff } : {}),
        });
      }
    } else if (type === "step-finish") {
      sink.part(usageOf(part.tokens, part.cost, id, this.limits.get(this.model ?? "")));
    }
  }

  /** Reads the session's messages again and reports the complete parts; ends the turn if the session is idle. */
  async resync(): Promise<void> {
    const sink = this.sink;
    if (!sink || !this.session) {
      return;
    }
    const list = await this.http.call("GET", `/session/${this.session}/message${this.q()}`);
    let lastDone = 0;
    for (const m of (Array.isArray(list) ? list : []).map(obj)) {
      const info = obj(m.info);
      this.message(info);
      for (const part of (Array.isArray(m.parts) ? m.parts : []).map(obj)) {
        this.part(part);
      }
      if (info.role === "assistant" && !this.copies.has(str(info.id))) {
        lastDone = typeof obj(info.time).completed === "number" ? (obj(info.time).completed as number) : 0;
      }
    }
    const status = obj(await this.http.call("GET", `/session/status${this.q()}`));
    const mine = str(obj(status[this.session]).type);
    if ((mine === "" || mine === "idle") && lastDone) {
      sink.turnEnded("stop", undefined, lastDone);
    }
  }
}

/** A message of the session as parts of the context, cut at the end of each step: a step's tokens are of its prompt. */
function entriesOf(message: Obj): ContextEntry[] {
  const info = obj(message.info);
  const summary = info.role === "assistant" && info.summary === true;
  const entries: ContextEntry[] = [];
  let parts: ContextPart[] = [];
  for (const p of (Array.isArray(message.parts) ? message.parts : []).map(obj)) {
    const state = obj(p.state);
    if (p.type === "step-finish" && !summary) {
      // the tokens of a summary are of the compaction's own request
      entries.push({ parts, total: promptSize(p.tokens) });
      parts = [];
    } else if (p.type === "text") {
      const key = summary ? "compaction" : p.synthetic ? "notices" : "chat";
      parts.push({ key: `opencode:${key}`, text: str(p.text) });
    } else if (p.type === "reasoning" && !summary) {
      parts.push({ key: "opencode:reasoning", text: str(p.text) });
    } else if (p.type === "tool") {
      // the output of an old call is pruned from the context
      const output = obj(state.time).compacted ? "" : str(state.output) + str(state.error);
      parts.push(toolPart(str(p.tool), state.input, output));
    }
  }
  return [...entries, { parts }];
}

function permissionAsk(p: Obj): Ask {
  const patterns = (Array.isArray(p.patterns) ? p.patterns : []).map(str);
  const permission = str(p.permission);
  return {
    id: str(p.id),
    kind: "permission",
    text: patterns.length ? `${permission}: ${patterns.join(", ")}` : permission,
    options: ["once", "always", "reject"],
  };
}

function questionAsk(p: Obj): Ask {
  const questions: Question[] = (Array.isArray(p.questions) ? p.questions : []).map(obj).map((q, i) => ({
    key: `q${i}`,
    header: str(q.header),
    text: str(q.question),
    options: (Array.isArray(q.options) ? q.options : []).map(obj).map((o) => str(o.label)),
    ...explained(Array.isArray(q.options) ? q.options : []),
    multiple: q.multiple === true,
    custom: q.custom !== false,
  }));
  return {
    id: str(p.id),
    kind: "question",
    text: questions.map((q) => q.text || q.header).join("\n"),
    options: questions[0]?.options ?? [],
    questions,
  };
}
