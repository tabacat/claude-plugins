import { afterEach, describe, expect, test } from "bun:test";
import { Holder, short } from "../src/holder";
import { contextOf } from "../src/opencode2";
import type { Launch } from "../src/record";
import { kinds, type Rig, rig, started, until } from "./fake";
import { type CodexRig, codexRig } from "./fakeCodex";

const S = "ses_new";
const one = (type: string, properties: Record<string, unknown> = {}) => ({ id: `e_${type}`, type, properties: { sessionID: S, ...properties } });
const two = (type: string, data: Record<string, unknown> = {}) => ({ id: `evt_${type}`, type, data: { sessionID: S, ...data } });

let current: Rig | null = null;
afterEach(async () => {
  if (current) {
    await current.holder.end("test end");
    current.fake.stop();
    current = null;
  }
});

function make(...args: Parameters<typeof rig>): Rig {
  current = rig(...args);
  return current;
}

const systems = (r: Rig) => r.lines().filter((l) => l.kind === "system").map((l) => [l.code, l.text]);
const prompts = (r: Rig) => r.fake.calls("POST", `/session/${S}/prompt_async`).map((c) => (c.body as { parts: { text: string }[] }).parts[0].text);

/** A summarize route of opencode 1 that answers when the test lets it. */
function summarize(r: Rig): { release: () => void } {
  let release = () => {};
  const gate = new Promise<void>((resolve) => {
    release = resolve;
  });
  r.fake.on("POST", `/session/${S}/summarize`, async () => {
    r.fake.push(one("session.status", { status: { type: "busy" } }));
    await gate;
    return true;
  });
  return { release: () => release() };
}

let step = 0;

/** Runs one opencode 1 turn whose last step has this context size, to its end. */
async function turn(r: Rig, context: number, text = "go"): Promise<void> {
  await r.holder.send(text, "queue");
  const tokens = { input: context, output: 1, reasoning: 0, cache: { read: 0, write: 0 } };
  r.fake.push(one("message.part.updated", { part: { id: `s${++step}`, messageID: "m", type: "step-finish", tokens, cost: 0 } }));
  r.fake.push(one("session.status", { status: { type: "idle" } }));
  r.fake.push(one("session.idle"));
  await until(() => r.lines().some((l) => l.kind === "turn_end" && l.turn === r.holder.log.turn));
}

describe("the compaction threshold", () => {
  test("a turn that ends over the threshold is compacted once, without turn lines", async () => {
    const r = make(1, {}, { window: 0, window_default: 150_000 });
    const route = summarize(r);
    await started(r);
    expect(r.record().compact).toBe(true);
    await turn(r, 160_000);
    await until(() => r.record().compacting === true);
    expect(r.record().status).toBe("running");
    // the summary is a message of opencode, not a reply of the agent
    r.fake.push(one("message.updated", { info: { id: "sum", role: "assistant", summary: true } }));
    r.fake.push(one("message.part.updated", { part: { id: "x", messageID: "sum", type: "text", text: "## Objective", time: { end: 2 } } }));
    r.fake.push(one("session.compacted"));
    r.fake.push(one("session.idle"));
    route.release();
    await until(() => r.record().status === "idle");
    expect(r.fake.calls("POST", `/session/${S}/summarize`).map((c) => c.body)).toEqual([{ providerID: "prov", modelID: "model-x" }]);
    expect(kinds(r.lines())).toEqual(["turn_start", "user", "usage", "turn_end", "system"]);
    expect(systems(r)).toEqual([["compacted", "Контекст сжат: 160K"]]);
    expect(r.record().compacting).toBe(false);
  });

  test("under the threshold, or without one, nothing is compacted", async () => {
    const r = make(1, {}, { window: 200_000, window_default: 100_000 });
    await started(r);
    await turn(r, 199_999);
    await r.store.update((x) => {
      x.window = 0;
      x.window_default = 0;
    });
    await turn(r, 900_000);
    await until(() => r.record().status === "idle");
    expect(r.fake.calls("POST", `/session/${S}/summarize`)).toHaveLength(0);
  });

  test("the window command sets the threshold of the session for the next turn end", async () => {
    const r = make(1, {}, { window: 500_000, window_source: "project", window_default: 500_000 });
    summarize(r).release();
    await started(r);
    expect(await r.holder.command({ cmd: "window", tokens: 100_000 })).toEqual({ ok: true });
    expect(r.record()).toMatchObject({ window: 100_000, window_source: "session", window_default: 500_000 });
    for (const tokens of [0, -1, 1.5, "100000"]) {
      expect((await r.holder.command({ cmd: "window", tokens: tokens as number })).ok).toBe(false);
    }
    await turn(r, 100_000);
    await until(() => r.fake.calls("POST", `/session/${S}/summarize`).length === 1);
  });

  test("a close that needs an idle session is refused during a compaction", async () => {
    const r = make(1, {}, { window: 100_000 });
    const route = summarize(r);
    await started(r);
    await turn(r, 120_000);
    await until(() => r.record().compacting === true);
    expect(await r.holder.command({ cmd: "close", if_idle: true })).toMatchObject({ ok: false, busy: true });
    r.fake.push(one("session.idle"));
    route.release();
    await until(() => r.record().compacting === false);
    expect(systems(r).map(([code]) => code)).toEqual(["compacted"]);
  });

  test("messages during a compaction become one turn after it", async () => {
    const r = make(1, {}, { window: 100_000 });
    const route = summarize(r);
    await started(r);
    await turn(r, 120_000);
    await until(() => r.record().compacting === true);
    await r.holder.send("second", "panel");
    await r.holder.send("third", "queue");
    expect(prompts(r)).toEqual(["go"]);
    r.fake.push(one("session.idle"));
    route.release();
    await until(() => prompts(r).length === 2);
    expect(prompts(r)[1]).toBe("second\n\nthird");
    expect(r.lines().filter((l) => l.kind === "turn_start").map((l) => l.turn)).toEqual([1, 2]);
    expect(kinds(r.lines()).slice(-3)).toEqual(["system", "turn_start", "user"]);
    await until(() => r.record().status === "running" && r.record().compacting === false);
  });

  test("an interrupt cancels the compaction and the session stays usable", async () => {
    const r = make(1, {}, { window: 100_000 });
    const route = summarize(r);
    await started(r);
    await turn(r, 120_000);
    await until(() => r.fake.calls("POST", `/session/${S}/summarize`).length === 1);
    await r.holder.interrupt();
    expect(r.fake.calls("POST", `/session/${S}/abort`)).toHaveLength(1);
    r.fake.push(one("session.error", { error: { name: "MessageAbortedError", data: { message: "Aborted" } } }));
    r.fake.push(one("session.idle"));
    await Bun.sleep(30);
    route.release();
    await until(() => r.record().status === "idle");
    expect(systems(r)).toEqual([["compact_failed", "Не удалось сжать контекст: сжатие прервано"]]);
    await r.holder.send("next", "panel");
    expect(prompts(r)).toEqual(["go", "next"]);
  });

  test("a failed compaction is logged and tried again only at the next turn end", async () => {
    const r = make(1, {}, { window: 100_000 });
    r.fake.on("POST", `/session/${S}/summarize`, () => new Response("overloaded", { status: 500 }));
    await started(r);
    for (const n of [1, 2]) {
      await turn(r, 120_000);
      await until(() => systems(r).length === n && r.record().status === "idle");
      expect(r.fake.calls("POST", `/session/${S}/summarize`)).toHaveLength(n);
    }
    expect(r.record().compact).toBe(true);
  });

  test("a missing route turns the support off, also for the next holders of the same version", async () => {
    const r = make(1, { version: "1.2.0" }, { window: 100_000 });
    const calls = () => r.fake.calls("POST", `/session/${S}/summarize`).length;
    r.fake.on("POST", `/session/${S}/summarize`, () => new Response("no route", { status: 404 }));
    await started(r);
    await turn(r, 120_000);
    await until(() => r.record().compact === false && r.record().status === "idle");
    await turn(r, 130_000);
    await until(() => r.record().status === "idle");
    expect(calls()).toBe(1);
    expect(systems(r).map((s) => s[0])).toEqual(["compact_failed"]);
    expect((await r.holder.command({ cmd: "window", tokens: 50_000 })).ok).toBe(false);

    await r.holder.end("closed");
    r.holder = new Holder(r.store, r.holder.deps);
    await started(r);
    expect(r.record().compact).toBe(false);
    await turn(r, 140_000);
    await until(() => r.record().status === "idle");
    expect(calls()).toBe(1);

    await r.holder.end("closed");
    await r.store.update((x) => {
      x.launch = { ...(x.launch as Launch), version: "1.3.0" };
    });
    r.holder = new Holder(r.store, r.holder.deps);
    await started(r);
    expect(r.record()).toMatchObject({ compact: true, compact_missing: null });
    await turn(r, 150_000);
    await until(() => calls() === 2);
  });

  test("a message held when the holder ends goes to the next holder", async () => {
    const r = make(1, {}, { window: 100_000 });
    summarize(r);
    await started(r);
    await turn(r, 120_000);
    await until(() => r.record().compacting === true);
    await r.holder.send("later", "panel");
    r.serverExit(1, "killed");
    await until(() => r.exits.length > 0);
    expect(r.record()).toMatchObject({ pending: [{ text: "later", source: "panel" }], compacting: false, status: "idle" });
    expect(kinds(r.lines()).filter((k) => k === "turn_end")).toHaveLength(1);
  });

  test("a held message that the agent does not take ends the holder and stays in the record", async () => {
    const r = make(1, {}, { window: 100_000 });
    const route = summarize(r);
    await started(r);
    await turn(r, 120_000);
    await until(() => r.record().compacting === true);
    await r.holder.send("later", "panel");
    r.fake.on("POST", `/session/${S}/prompt_async`, () => new Response("overloaded", { status: 500 }));
    r.fake.push(one("session.idle"));
    route.release();
    await until(() => r.exits.length > 0);
    expect(r.exits).toEqual([1]);
    expect(r.killed.value).toBe(true);
    expect(r.record()).toMatchObject({ status: "failed", holder: null, pending: [{ text: "later", source: "panel" }] });
    expect(r.record().error).toContain("HTTP 500 overloaded");
    expect(kinds(r.lines()).slice(-2)).toEqual(["turn_end", "system"]);
  });

  test("sizes in the log are short", () => {
    expect([950, 18_400, 200_000, 1_000_000].map(short)).toEqual(["950", "18.4K", "200K", "1M"]);
  });
});

describe("the context window of the model", () => {
  test("opencode 1 takes it from the provider list", async () => {
    const r = make(1);
    r.fake.on("GET", "/config/providers", () => ({ providers: [{ id: "prov", models: { "model-x": { limit: { context: 400_000 } } } }] }));
    await started(r);
    await Bun.sleep(50);
    await turn(r, 12);
    expect(r.lines().find((l) => l.kind === "usage")).toMatchObject({ context: 12, window: 400_000 });
  });

  test("opencode 2 takes it from the model list, by the model of the step", async () => {
    const r = make(2);
    r.fake.on("GET", "/api/model", () => ({
      data: [
        { id: "model-x", providerID: "prov", limit: { context: 200_000 } },
        { id: "model-z", providerID: "prov", limit: { context: 300_000 } },
      ],
    }));
    await started(r);
    await Bun.sleep(50);
    await r.holder.send("go", "queue");
    r.fake.push(two("session.step.started", { assistantMessageID: "m", model: { id: "model-z", providerID: "prov" } }));
    r.fake.push(two("session.step.ended", { assistantMessageID: "m", tokens: { input: 5 }, cost: 0 }));
    await until(() => kinds(r.lines()).includes("usage"));
    expect(r.lines().at(-1)).toMatchObject({ context: 5, window: 300_000 });
  });
});

describe("opencode 2", () => {
  const usage = (total: number) => ({
    data: {
      estimatedTotal: total,
      window: { measured: total, limit: 200_000, compactionTrigger: 180_000, reserve: 20_000 },
      buckets: [
        { id: "baseline", tokens: 9000, count: 1, items: [] },
        { id: "agents_local", tokens: 700, count: 1, items: [{ id: "a", label: "AGENTS.md", tokens: 700 }] },
        { id: "skills", tokens: 0, count: 0, items: [] },
      ],
    },
  });
  const path = `/api/experimental/session/${S}/context/usage`;

  async function over(r: Rig): Promise<void> {
    await started(r);
    await r.holder.send("go", "queue");
    r.fake.push(two("session.step.ended", { assistantMessageID: "m", tokens: { input: 120_000 }, cost: 0 }));
    r.fake.push(two("session.execution.succeeded"));
    await until(() => r.fake.calls("POST", `/api/session/${S}/compact`).length === 1);
  }

  test("a compaction ends with its event; the size after it comes from the context route", async () => {
    const r = make(2, {}, { window: 100_000 });
    let size = 120_000;
    r.fake.on("GET", path, () => usage(size));
    const contexts = () => r.lines().filter((l) => l.kind === "context");
    await over(r);
    await until(() => contexts().length === 1); // the turn has told its context too
    size = 11_500;
    r.fake.push(two("session.execution.started"));
    r.fake.push(two("session.compaction.ended", { reason: "manual", text: "summary" }));
    r.fake.push(two("session.execution.succeeded"));
    await until(() => contexts().length === 2);
    expect(systems(r)).toEqual([["compacted", "Контекст сжат: 120K → 11.5K"]]);
    expect(kinds(r.lines()).filter((kind) => kind !== "context")).toEqual(["turn_start", "user", "usage", "turn_end", "system"]);
    expect(kinds(r.lines()).at(-1)).toBe("context");
  });

  test("a failed compaction is logged with its error", async () => {
    const r = make(2, {}, { window: 100_000 });
    await over(r);
    r.fake.push(two("session.compaction.failed", { reason: "manual", error: { message: "model overloaded" } }));
    r.fake.push(two("session.execution.failed", { error: { message: "model overloaded" } }));
    await until(() => r.record().status === "idle");
    expect(systems(r)).toEqual([["compact_failed", "Не удалось сжать контекст: model overloaded"]]);
  });

  test("the breakdown is logged after a turn", async () => {
    const r = make(2);
    r.fake.on("GET", path, () => usage(9700));
    await started(r);
    await r.holder.send("go", "queue");
    r.fake.push(two("session.execution.succeeded"));
    await until(() => kinds(r.lines()).includes("context"));
    expect(r.lines().at(-1)).toMatchObject({
      id: "context",
      used: 9700,
      window: 200_000,
      threshold: 180_000,
      categories: [
        { key: "opencode:baseline", tokens: 9000 },
        { key: "opencode:agents_local", tokens: 700 },
        { key: "autocompact_buffer", tokens: 20_000 },
      ],
      groups: { memory_files: [{ path: "AGENTS.md", tokens: 700 }] },
    });
  });

  const models = () => ({ data: [{ id: "model-x", providerID: "prov", limit: { context: 200_000 } }] });
  const messages = () => ({
    data: [
      { type: "system", text: "s".repeat(400), metadata: { instructionSources: ["core/codemode"] } },
      { type: "user", text: "u".repeat(400) },
      {
        type: "assistant",
        tokens: { input: 1000, cache: { read: 0, write: 0 } },
        content: [{ type: "tool", name: "bash", state: { input: {}, content: [{ type: "text", text: "o".repeat(398) }] } }],
      },
      { type: "compaction", status: "failed", summary: "no" },
      { type: "assistant", tokens: { input: 100, cache: { read: 1100, write: 0 } }, content: [{ type: "text", text: "done" }] },
    ],
  });

  test("a server without the route is asked once; the breakdown then comes from the messages", async () => {
    const r = make(2, { model: null });
    r.fake.on("GET", path, () => new Response("not found", { status: 404 }));
    r.fake.on("GET", "/api/model", models);
    r.fake.on("GET", `/api/session/${S}/context`, messages);
    await started(r);
    for (const n of [1, 2]) {
      await r.holder.send("go", "queue");
      r.fake.push(two("session.step.started", { assistantMessageID: "m", model: { id: "model-x", providerID: "prov" } }));
      r.fake.push(two("session.execution.succeeded"));
      await until(() => kinds(r.lines()).filter((k) => k === "turn_end").length === n);
      await until(() => kinds(r.lines()).includes("context"));
    }
    expect(r.fake.calls("GET", path)).toHaveLength(1);
    const context = r.lines().find((l) => l.kind === "context")!;
    expect(context).toMatchObject({ used: 1200, window: 200_000, estimated: true });
    expect((context.categories as { key: string }[]).map((c) => c.key)).toEqual([
      "opencode:baseline",
      "opencode:cm_catalog",
      "opencode:chat",
      "opencode:shell",
    ]);
  });

  test("without both routes there is no event", async () => {
    const r = make(2);
    r.fake.on("GET", path, () => new Response("not found", { status: 404 }));
    r.fake.on("GET", `/api/session/${S}/context`, () => new Response("not found", { status: 404 }));
    await started(r);
    await r.holder.send("go", "queue");
    r.fake.push(two("session.execution.succeeded"));
    await until(() => r.fake.calls("GET", `/api/session/${S}/context`).length === 1);
    await Bun.sleep(50);
    expect(kinds(r.lines())).not.toContain("context");
    expect(systems(r)).toEqual([]);
  });

  test("opencode 1 estimates it from the summary of the last compaction on; a pruned output is not counted", async () => {
    const r = make(1);
    const step = (input: number) => ({ type: "step-finish", tokens: { input, cache: { read: 0, write: 0 } } });
    r.fake.on("GET", "/config/providers", () => ({ providers: [{ id: "prov", models: { "model-x": { limit: { context: 400_000 } } } }] }));
    r.fake.on("GET", `/session/${S}/message`, () => [
      { info: { role: "user" }, parts: [{ type: "text", text: "old ".repeat(1000) }] },
      { info: { role: "assistant", summary: true }, parts: [{ type: "text", text: "s".repeat(400) }, step(90_000)] },
      {
        info: { role: "assistant" },
        parts: [
          { type: "text", synthetic: true, text: "n".repeat(400) },
          { type: "tool", tool: "read", state: { input: { filePath: "p".repeat(400) }, output: "o".repeat(4000), time: { compacted: 1 } } },
          step(1000),
        ],
      },
      { info: { role: "assistant" }, parts: [step(1200)] },
    ]);
    await started(r);
    await turn(r, 1200);
    await until(() => kinds(r.lines()).includes("context"));
    const context = r.lines().find((l) => l.kind === "context")!;
    expect(context).toMatchObject({ used: 1200, window: 400_000, estimated: true });
    const tokens = Object.fromEntries((context.categories as { key: string; tokens: number }[]).map((c) => [c.key, c.tokens]));
    expect(Object.keys(tokens)).toEqual(["opencode:baseline", "opencode:compaction", "opencode:notices", "opencode:files"]);
    expect(tokens["opencode:files"]).toBeLessThan(200); // the input only
  });

  test("an answer of another shape gives no event", () => {
    for (const answer of [null, {}, "x", { estimatedTotal: 5 }, { estimatedTotal: 5, window: { limit: 10 }, buckets: {} }]) {
      expect(contextOf(answer)).toBeNull();
    }
  });
});

describe("codex", () => {
  const tokens = (input: number, total = input) => ({ inputTokens: input, cachedInputTokens: 0, cacheWriteInputTokens: 0, outputTokens: 0, reasoningOutputTokens: 0, totalTokens: total });
  const usage = (r: CodexRig, turnId: string, last: object, total: object) =>
    r.fake.notify("thread/tokenUsage/updated", { threadId: "thr_1", turnId, tokenUsage: { last, total, modelContextWindow: 272_000 } });
  const start = (r: CodexRig, id: string) => r.fake.notify("turn/started", { threadId: "thr_1", turn: { id, status: "inProgress", items: [] } });
  const end = (r: CodexRig, id: string, status = "completed", error?: string) =>
    r.fake.notify("turn/completed", { threadId: "thr_1", turn: { id, status, items: [], ...(error ? { error: { message: error } } : {}) } });

  /** One turn that ends over the threshold; the request of the compaction has come. */
  async function over(): Promise<CodexRig> {
    const r = codexRig({}, { pending_prompt: "go", window: 100_000 });
    await r.holder.start();
    await until(() => r.fake.calls("turn/start").length === 1);
    start(r, "turn_1");
    usage(r, "turn_1", tokens(120_000), tokens(120_000));
    end(r, "turn_1");
    await until(() => r.fake.calls("thread/compact/start").length === 1);
    return r;
  }

  test("the turn of a compaction is not a turn of the session; its tokens are not in the next turn", async () => {
    const r = await over();
    expect(r.record().compact).toBe(true);
    expect(r.fake.calls("thread/compact/start")).toEqual([{ threadId: "thr_1" }]);
    start(r, "turn_c");
    const item = { type: "contextCompaction", id: "cc" };
    r.fake.notify("item/started", { threadId: "thr_1", turnId: "turn_c", item });
    usage(r, "turn_c", tokens(121_000), tokens(241_000));
    usage(r, "turn_c", tokens(0, 9_000), tokens(241_000));
    r.fake.notify("item/completed", { threadId: "thr_1", turnId: "turn_c", item });
    end(r, "turn_c");
    await until(() => r.record().status === "idle");
    expect(kinds(r.lines())).toEqual(["turn_start", "user", "usage", "turn_end", "system"]);
    expect(r.lines()[2]).toMatchObject({ context: 120_000, window: 272_000 });
    expect(r.lines().at(-1)).toMatchObject({ code: "compacted", text: "Контекст сжат: 120K → 9K" });

    await r.holder.send("next", "panel");
    await until(() => r.fake.calls("turn/start").length === 2);
    usage(r, "turn_2", tokens(10_000), tokens(251_000));
    await until(() => r.lines().filter((l) => l.kind === "usage").length === 2);
    expect(r.lines().at(-1)).toMatchObject({ input: 10_000, context: 10_000 });
    await r.holder.end("test");
  });

  test("an interrupt before the turn of the compaction starts stops it at its start", async () => {
    const r = await over();
    await r.holder.interrupt();
    expect(r.fake.calls("turn/interrupt")).toHaveLength(0);
    start(r, "turn_c");
    await until(() => r.fake.calls("turn/interrupt").length === 1);
    expect(r.fake.calls("turn/interrupt")[0]).toEqual({ threadId: "thr_1", turnId: "turn_c" });
    end(r, "turn_c", "interrupted");
    await until(() => r.record().status === "idle");
    expect(r.lines().at(-1)).toMatchObject({ code: "compact_failed", text: "Не удалось сжать контекст: сжатие прервано" });
    await r.holder.end("test");
  });

  test("a failed compaction is logged with codex's error", async () => {
    const r = await over();
    start(r, "turn_c");
    end(r, "turn_c", "failed", "usage limit reached");
    await until(() => r.record().status === "idle");
    expect(r.lines().at(-1)).toMatchObject({ code: "compact_failed", text: "Не удалось сжать контекст: usage limit reached" });
    await r.holder.end("test");
  });
});
