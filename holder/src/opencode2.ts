import {
  type Adapter,
  type Ask,
  CompactionStopped,
  DefaultRequestTimeouts,
  Http,
  keepStreaming,
  type RequestTimeouts,
  type Server,
  type Sink,
  sleep,
  toolTitle,
  usageOf,
} from "./adapter";
import { type ContextEvent, type Diff, explained, type Question } from "./events";
import { type ContextEntry, estimatedContext, promptSize, toolPart } from "./opencodeContext";
import type { Launch } from "./record";

type Obj = Record<string, unknown>;

const obj = (v: unknown): Obj => (v && typeof v === "object" ? (v as Obj) : {});
const str = (v: unknown): string => (typeof v === "string" ? v : v == null ? "" : String(v));

/**
 * opencode 2 (verified on 2.2.0): the `/api/...` surface of `opencode serve`. Turns come from
 * `session.execution.*`, complete parts from `session.text.ended`, `session.reasoning.ended`, `session.tool.*`,
 * usage from `session.step.ended`, asks from `permission.asked` and `form.created`. After a stream drop the session's
 * messages are read again. A compaction is asked with `/compact` and ends with `session.compaction.ended` or
 * `session.compaction.failed`. What fills the context comes from the experimental usage route; 2.2.0 has none, so it is
 * estimated from the messages of the context.
 */
export class Opencode2 implements Adapter {
  readonly http: Http;
  private session = "";
  private readonly abort = new AbortController();
  private readonly toolNames = new Map<string, string>();
  private readonly toolInputs = new Map<string, unknown>();
  /** The context window per `provider/model`, from the server's model list. */
  private readonly limits = new Map<string, number>();
  private stepModel: string | null = null;
  /** False once the server answered that it has no context-usage route. */
  private tellsContext = true;
  private compaction: Compaction | null = null;
  private sink: Sink | null = null;

  constructor(
    readonly launch: Launch,
    server: Server,
    readonly timeouts: RequestTimeouts = DefaultRequestTimeouts,
  ) {
    this.http = new Http(server.url, server.password, timeouts.call);
    this.stepModel = launch.model ?? null;
  }

  private async loadLimits(): Promise<void> {
    if (this.limits.size) {
      return;
    }
    const list = obj(await this.http.call("GET", `/api/model?location[directory]=${encodeURIComponent(this.launch.cwd)}`)).data;
    for (const model of (Array.isArray(list) ? list : []).map(obj)) {
      const limit = num(obj(model.limit).context);
      if (limit > 0) {
        this.limits.set(`${str(model.providerID)}/${str(model.id)}`, limit);
      }
    }
  }

  async compact(): Promise<{ after?: number }> {
    let finish = () => {};
    const finished = new Promise<void>((resolve) => {
      finish = resolve;
    });
    const state: Compaction = { outcome: null, error: "", since: Date.now(), finish };
    this.compaction = state;
    const limit = setTimeout(finish, this.timeouts.compact); // a compaction that never reports its end is given up
    try {
      // the request only queues the compaction, its end comes with the events
      await this.http.call("POST", `/api/session/${this.session}/compact`, {});
      await finished;
    } finally {
      clearTimeout(limit);
      this.compaction = null;
    }
    if (state.outcome !== "ended") {
      throw new Error(state.error || "opencode did not end the compaction");
    }
    const after = (await this.contextUsage())?.used;
    return after ? { after } : {};
  }

  /**
   * The breakdown from the experimental route. Its shape can change between versions: without the route, or with an
   * answer that does not match, it is estimated.
   */
  async contextUsage(): Promise<ContextEvent | null> {
    if (this.tellsContext) {
      try {
        const answer = await this.http.call(
          "GET",
          `/api/experimental/session/${this.session}/context/usage?topItems=50&includeText=false`,
        );
        const told = contextOf(obj(answer).data);
        if (told) {
          return told;
        }
      } catch (e) {
        if (!/ HTTP 40[45]\b/.test(String(e))) {
          return null;
        }
        this.tellsContext = false;
      }
    }
    return this.estimateContext();
  }

  /** From the messages of the context: the server gives them oldest first, from the last compaction on. */
  private async estimateContext(): Promise<ContextEvent | null> {
    try {
      const answer = obj(await this.http.call("GET", `/api/session/${this.session}/context`));
      await this.loadLimits();
      const messages = (Array.isArray(answer.data) ? answer.data : []).map(obj);
      const measured = obj([...messages].reverse().find((m) => m.type === "assistant" && promptSize(m.tokens) > 0)?.model);
      // a resumed session without a model in the launch: no step has told its model yet
      const model = this.stepModel ?? `${str(measured.providerID)}/${str(measured.id)}`;
      return estimatedContext(messages.map(entryOf), this.limits.get(model));
    } catch {
      return null;
    }
  }

  async open(threadId: string | null): Promise<string> {
    if (threadId) {
      const path = `/api/session/${encodeURIComponent(threadId)}`;
      const info = obj(obj(await this.http.call("GET", path, undefined, this.timeouts.open)).data);
      this.session = threadId;
      await this.follow(path, info);
      return threadId;
    }
    const body: Obj = { location: { directory: this.launch.cwd } };
    const model = this.model();
    if (model) {
      body.model = model;
    }
    if (this.launch.agent) {
      body.agent = this.launch.agent;
    }
    const created = obj(obj(await this.http.call("POST", "/api/session", body, this.timeouts.open)).data);
    this.session = str(created.id);
    if (!this.session) {
      throw new Error("opencode did not return a session id");
    }
    return this.session;
  }

  private model(): Obj | null {
    const model = splitModel(this.launch.model);
    return model && { id: model.id, providerID: model.provider, ...(this.launch.variant ? { variant: this.launch.variant } : {}) };
  }

  /** The session keeps the model and the agent it was created with: moves it to the ones of this launch. */
  private async follow(path: string, info: Obj): Promise<void> {
    if (this.launch.agent && this.launch.agent !== info.agent) {
      await this.http.call("POST", `${path}/agent`, { agent: this.launch.agent }, this.timeouts.open);
    }
    const model = this.model();
    const now = obj(info.model);
    if (model && (model.id !== now.id || model.providerID !== now.providerID || str(model.variant) !== str(now.variant))) {
      await this.http.call("POST", `${path}/model`, { model }, this.timeouts.open);
    }
  }

  watch(sink: Sink): void {
    this.sink = sink;
    void this.loadLimits().catch(() => {}); // without it the usage has no window; the next send tries again
    keepStreaming(this.http, "/api/event", (e) => this.onEvent(e), () => this.resync(), sink, this.abort.signal);
  }

  async send(text: string, _busy: boolean): Promise<"sent"> {
    void this.loadLimits().catch(() => {});
    // steer: a message to a running turn goes into it at the next step; to an idle session it starts a turn
    await this.http.call("POST", `/api/session/${this.session}/prompt`, { text, delivery: "steer" }, this.timeouts.accept);
    return "sent";
  }

  async interrupt(): Promise<void> {
    await this.http.call("POST", `/api/session/${this.session}/interrupt`);
  }

  async reply(ask: Ask, reply: string | string[], text?: string): Promise<void> {
    if (ask.kind === "permission") {
      const decision = ["once", "always", "reject"].includes(str(reply)) ? str(reply) : "reject";
      await this.http.call("POST", `/api/session/${this.session}/permission/${ask.id}/reply`, {
        decision,
        ...(text ? { message: text } : {}),
      });
      return;
    }
    if (reply === "reject" && !text) {
      await this.http.call("DELETE", `/api/session/${this.session}/form/${ask.id}`);
      return;
    }
    const answer: Obj = {};
    const per = perQuestion(ask.questions ?? [], reply, text);
    (ask.questions ?? []).forEach((q, i) => {
      const value = per[i] ?? [];
      answer[q.key] = q.multiple ? value : (value[0] ?? "");
    });
    await this.http.call("POST", `/api/session/${this.session}/form/${ask.id}/reply`, { answer });
  }

  async close(): Promise<void> {
    this.abort.abort();
  }

  private mine(data: Obj): boolean {
    const sid = data.sessionID ?? obj(data.form).sessionID;
    return sid === this.session;
  }

  onEvent(event: Obj): void {
    const sink = this.sink;
    const type = str(event.type);
    const data = obj(event.data);
    if (!sink || !this.mine(data)) {
      return;
    }
    if (this.compaction && this.compacting(this.compaction, type, data)) {
      return;
    }
    const msg = str(data.assistantMessageID);
    switch (type) {
      case "session.execution.started":
        sink.turnStarted();
        break;
      case "session.execution.succeeded":
        sink.turnEnded("stop");
        break;
      case "session.execution.interrupted":
        sink.turnEnded("interrupted");
        break;
      case "session.execution.failed":
        sink.turnEnded("error", errorText(data.error) || "opencode reported a failed turn");
        break;
      case "session.text.ended":
        sink.part({ kind: "text", id: `${msg}:t${num(data.ordinal)}`, text: str(data.text) });
        break;
      case "session.reasoning.ended":
        if (str(data.text).trim()) {
          sink.part({ kind: "reasoning", id: `${msg}:r${num(data.ordinal)}`, text: str(data.text) });
        }
        break;
      case "session.tool.input.started":
        this.toolNames.set(str(data.id), str(data.name));
        break;
      case "session.tool.called": {
        const id = str(data.id);
        this.toolInputs.set(id, data.input);
        this.tool(id, "running", data.input, "", undefined);
        break;
      }
      case "session.tool.success":
        this.tool(str(data.id), "done", this.toolInputs.get(str(data.id)), contentText(data.content), data.metadata);
        this.toolInputs.delete(str(data.id)); // it is in the log now
        break;
      case "session.tool.failed":
        this.tool(str(data.id), "error", this.toolInputs.get(str(data.id)), errorText(data.error), undefined);
        this.toolInputs.delete(str(data.id));
        break;
      case "session.step.started": {
        const model = obj(data.model);
        if (model.id && model.providerID) {
          this.stepModel = `${str(model.providerID)}/${str(model.id)}`;
        }
        break;
      }
      case "session.step.ended":
        sink.part(usageOf(data.tokens, data.cost, `${msg}:usage`, this.limits.get(this.stepModel ?? "")));
        break;
      case "session.compaction.ended": // by opencode itself, during a turn
        sink.part({ kind: "system", code: "compacted", text: "Контекст сжат" });
        break;
      case "permission.asked":
        sink.asked(permissionAsk(data));
        break;
      case "permission.replied":
        sink.answered(str(data.requestID), str(data.reply));
        break;
      case "form.created":
        sink.asked(formAsk(obj(data.form)));
        break;
      case "form.replied":
        sink.answered(str(data.id), "answer");
        break;
      case "form.cancelled":
        sink.answered(str(data.id), "reject");
        break;
    }
  }

  /** The state events of a compaction are not a turn; true when the event was one of them. */
  private compacting(state: Compaction, type: string, data: Obj): boolean {
    switch (type) {
      case "session.compaction.ended":
        this.settle(state, "ended", "");
        return true;
      case "session.compaction.failed":
        this.settle(state, "failed", errorText(data.error));
        return true;
      case "session.execution.started":
        return true;
      case "session.execution.succeeded":
        if (state.outcome) {
          state.finish();
        }
        return true;
      case "session.execution.interrupted":
        state.outcome ??= "failed";
        state.error ||= state.outcome === "failed" ? CompactionStopped : "";
        state.finish();
        return true;
      case "session.execution.failed":
        state.outcome ??= "failed";
        state.error ||= errorText(data.error);
        state.finish();
        return true;
      default:
        return false;
    }
  }

  /** The outcome is known; the end of the execution follows, but the wait for it has a limit. */
  private settle(state: Compaction, outcome: "ended" | "failed", error: string): void {
    state.outcome = outcome;
    state.error = error;
    void sleep(1000).then(state.finish);
  }

  private tool(id: string, status: "running" | "done" | "error", input: unknown, output: string, metadata: unknown) {
    const name = this.toolNames.get(id) ?? "tool";
    const diff = diffOf(metadata);
    this.sink?.part({
      kind: "tool",
      id,
      name,
      title: toolTitle(name, input),
      input: input ?? {},
      status,
      output,
      ...(diff ? { diff } : {}),
    });
  }

  /** Reads the session's messages again and reports the complete parts; the log skips those it already has. */
  async resync(): Promise<void> {
    const sink = this.sink;
    if (!sink || !this.session) {
      return;
    }
    const page = obj(await this.http.call("GET", `/api/session/${this.session}/message`));
    const messages = (Array.isArray(page.data) ? page.data : []).map(obj).reverse(); // oldest first
    for (const m of messages) {
      const made = num(obj(m.time).created);
      if (m.type === "compaction" && this.compaction && made >= this.compaction.since - 1000) {
        // the end of the compaction fell into the gap of the stream
        if (m.status === "completed" || m.status === "failed") {
          this.settle(this.compaction, m.status === "completed" ? "ended" : "failed", errorText(m.error));
        }
      }
      if (m.type !== "assistant") {
        continue;
      }
      const id = str(m.id);
      const ordinals = new Map<string, number>();
      for (const p of (Array.isArray(m.content) ? m.content : []).map(obj)) {
        const type = str(p.type);
        const n = ordinals.get(type) ?? 0;
        ordinals.set(type, n + 1);
        if (type === "text" && str(p.text)) {
          sink.part({ kind: "text", id: `${id}:t${n}`, text: str(p.text) });
        } else if (type === "reasoning" && str(p.text).trim()) {
          sink.part({ kind: "reasoning", id: `${id}:r${n}`, text: str(p.text) });
        } else if (type === "tool") {
          const state = obj(p.state);
          const status = str(state.status);
          const toolId = str(p.id);
          this.toolNames.set(toolId, str(p.name));
          if (status === "completed") {
            this.tool(toolId, "done", state.input, contentText(state.content), state.metadata);
          } else if (status === "error") {
            this.tool(toolId, "error", state.input, errorText(state.error), undefined);
          } else if (status === "running") {
            this.tool(toolId, "running", state.input, "", undefined);
          }
        }
      }
      if (m.tokens && obj(m.time).completed) {
        sink.part(usageOf(m.tokens, m.cost, `${id}:usage`, this.limits.get(this.stepModel ?? "")));
      }
    }
    const last = messages.at(-1);
    if (last?.type === "idle") {
      const outcome = str(last.outcome);
      const reason = outcome === "interrupted" ? "interrupted" : outcome === "failed" ? "error" : "stop";
      // the time tells an end of the current turn from the end of an earlier one
      sink.turnEnded(reason, undefined, num(obj(last.time).created));
    }
  }
}

interface Compaction {
  outcome: "ended" | "failed" | null;
  error: string;
  since: number;
  finish: () => void;
}

/** The `context` event of a context-usage answer; null when the answer has another shape. */
export function contextOf(answer: unknown): ContextEvent | null {
  const data = obj(answer);
  const window = obj(data.window);
  const used = num(data.estimatedTotal);
  const limit = num(window.limit);
  if (!used || !limit || !Array.isArray(data.buckets)) {
    return null;
  }
  const buckets = data.buckets.map(obj).filter((b) => str(b.id) && num(b.tokens) > 0);
  const items = (...ids: string[]) =>
    buckets
      .filter((b) => ids.includes(str(b.id)))
      .flatMap((b) => (Array.isArray(b.items) ? b.items : []).map(obj))
      .filter((i) => str(i.label))
      .map((i) => ({ label: str(i.label), tokens: num(i.tokens) }));
  const files = items("agents_global", "agents_local").map((i) => ({ path: i.label, tokens: i.tokens }));
  const skills = items("skills").map((i) => ({ name: i.label, tokens: i.tokens }));
  const threshold = num(window.compactionTrigger);
  const reserve = num(window.reserve);
  return {
    kind: "context",
    id: "context",
    used,
    window: limit,
    ...(threshold ? { threshold } : {}),
    categories: [
      ...buckets.map((b) => ({ key: `opencode:${str(b.id)}`, tokens: num(b.tokens) })),
      ...(reserve ? [{ key: "autocompact_buffer", tokens: reserve }] : []),
    ],
    ...(files.length || skills.length
      ? { groups: { ...(files.length ? { memory_files: files } : {}), ...(skills.length ? { skills } : {}) } }
      : {}),
  };
}

function num(v: unknown): number {
  return typeof v === "number" ? v : 0;
}

/** A message of `/api/session/{id}/context` as a part of the context. */
function entryOf(m: Obj): ContextEntry {
  const one = (key: string, text: string): ContextEntry => ({ parts: [{ key: `opencode:${key}`, text }] });
  switch (m.type) {
    case "user":
      return one("chat", str(m.text));
    case "assistant":
      return {
        total: promptSize(m.tokens),
        parts: (Array.isArray(m.content) ? m.content : []).map(obj).flatMap((p) => {
          if (p.type === "tool") {
            const state = obj(p.state);
            return [toolPart(str(p.name), state.input, contentText(state.content) + str(obj(state.error).message))];
          }
          if (p.type === "text" || p.type === "reasoning") {
            return [{ key: p.type === "text" ? "opencode:chat" : "opencode:reasoning", text: str(p.text) }];
          }
          return [];
        }),
      };
    case "system": {
      const sources = obj(m.metadata).instructionSources;
      return one(Array.isArray(sources) && sources.includes("core/codemode") ? "cm_catalog" : "notices", str(m.text));
    }
    case "synthetic":
      return one("notices", str(m.text));
    case "skill":
      return one("skills", str(m.text));
    case "shell":
      return one("shell", str(m.command) + str(obj(m.output).output));
    case "compaction":
      return m.status === "completed" ? one("compaction", str(m.summary)) : { parts: [] };
    default:
      return { parts: [] };
  }
}

export function splitModel(model: string | null | undefined): { provider: string; id: string } | null {
  if (!model) {
    return null;
  }
  const slash = model.indexOf("/");
  return slash > 0 ? { provider: model.slice(0, slash), id: model.slice(slash + 1) } : null;
}

export function errorText(error: unknown): string {
  if (typeof error === "string") {
    return error;
  }
  const e = obj(error);
  return str(e.message ?? obj(e.data).message ?? e.type ?? e.name ?? "");
}

function contentText(content: unknown): string {
  if (typeof content === "string") {
    return content;
  }
  return (Array.isArray(content) ? content : [])
    .map(obj)
    .filter((c) => c.type === "text")
    .map((c) => str(c.text))
    .join("");
}

/** The changed files of an edit, when the tool's metadata carries them. */
export function diffOf(metadata: unknown): Diff[] | undefined {
  const m = obj(metadata);
  const file = obj(m.filediff);
  if (file.file) {
    return [
      { path: str(file.file), added: num(file.additions), removed: num(file.deletions), patch: str(m.diff) || undefined },
    ];
  }
  if (Array.isArray(m.files)) {
    const files = m.files.map(obj).filter((f) => f.file || f.path);
    if (files.length) {
      return files.map((f) => ({
        path: str(f.file ?? f.path),
        added: num(f.additions),
        removed: num(f.deletions),
        patch: str(f.patch ?? f.diff) || undefined,
      }));
    }
  }
  return undefined;
}

function permissionAsk(data: Obj): Ask {
  const resources = (Array.isArray(data.resources) ? data.resources : []).map(str);
  const action = str(data.action);
  return {
    id: str(data.id),
    kind: "permission",
    text: resources.length ? `${action}: ${resources.join(", ")}` : action,
    options: ["once", "always", "reject"],
  };
}

function formAsk(form: Obj): Ask {
  const questions: Question[] = (Array.isArray(form.fields) ? form.fields : []).map(obj).map((f) => ({
    key: str(f.key),
    header: str(f.title),
    text: str(f.description ?? f.title),
    options: (Array.isArray(f.options) ? f.options : []).map(obj).map((o) => str(o.label ?? o.value)),
    ...explained(Array.isArray(f.options) ? f.options : []),
    multiple: f.type === "multiselect",
    custom: f.custom !== false,
  }));
  return {
    id: str(form.id),
    kind: "question",
    text: questions.map((q) => q.text || q.header).join("\n") || str(form.title),
    options: questions[0]?.options ?? [],
    questions,
  };
}

/**
 * The answer per question: a string or a list of labels goes to the first question (a list with one entry per
 * question goes one to each when there are several single-choice questions); a custom text goes to the first
 * question in place of labels.
 */
export function perQuestion(questions: Question[], reply: string | string[], text?: string): string[][] {
  const labels = Array.isArray(reply) ? reply.map(str) : reply && reply !== "answer" ? [str(reply)] : [];
  if (questions.length > 1 && labels.length === questions.length && !questions.some((q) => q.multiple)) {
    return labels.map((l) => [l]);
  }
  const first = text ? [text] : labels;
  return [first];
}
