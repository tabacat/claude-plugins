import { afterEach, expect, test } from "bun:test";
import { writeFileSync } from "node:fs";
import { join } from "node:path";
import { lineDiff } from "../src/diff";
import { runOnce } from "../src/holder";
import type { Launch, SessionRecord } from "../src/record";
import { type AcpRig, acpRig, Refusal, type Turn } from "./fake-acp";
import { until } from "./fake";

const rigs: AcpRig[] = [];

afterEach(async () => {
  for (const r of rigs.splice(0)) {
    await r.holder.end("test");
  }
});

function rig(launch: Partial<Launch> = {}, record: Partial<SessionRecord> = {}): AcpRig {
  const r = acpRig(launch, record);
  rigs.push(r);
  return r;
}

/** Starts the holder with a first prompt that `turn` plays. */
async function play(turn: Turn, launch: Partial<Launch> = {}): Promise<AcpRig> {
  const r = rig(launch, { pending_prompt: "do it" });
  r.fake.turn = turn;
  await r.holder.start();
  return r;
}

const ended = (r: AcpRig, count = 1) => until(() => r.of("turn_end").length >= count);
const settled = (r: AcpRig, status: string) => until(() => r.record().status === status);

test("a new session: the handshake, the thread id, the prompt and the end of the turn", async () => {
  const r = await play((agent) => {
    agent.text("Hel");
    agent.text("lo");
    return "end_turn";
  });
  await ended(r);
  expect(r.fake.seen.map((s) => s.method)).toEqual(["initialize", "session/new", "session/prompt"]);
  expect(r.fake.params("initialize")[0]).toMatchObject({
    protocolVersion: 1,
    clientCapabilities: { fs: { readTextFile: false, writeTextFile: false }, terminal: false },
    clientInfo: { name: "aiflow-holder" },
  });
  expect(r.fake.params("session/new")[0]).toEqual({ cwd: r.home, mcpServers: [] });
  expect(r.record().thread_id).toBe("acp_1");
  expect(r.lines().map((l) => l.kind)).toEqual(["turn_start", "user", "text", "turn_end"]);
  expect(r.of("text")[0].text).toBe("Hello");
  expect(r.of("turn_end")[0].reason).toBe("stop");
  await settled(r, "idle");
});

test("an agent of another protocol version is refused by name", async () => {
  const r = rig();
  r.fake.routes.set("initialize", () => ({ protocolVersion: 2 }));
  await r.holder.start();
  expect(r.exits).toEqual([1]);
  expect(r.record().error).toContain("Qwen Code speaks ACP version 2");
});

test("a login that the agent asks for is tried once, then the session opens", async () => {
  const r = rig();
  r.fake.authMethods = [{ id: "qwen-oauth", name: "Login" }, { id: "openai", name: "API key" }];
  let loggedIn = false;
  r.fake.routes.set("authenticate", () => {
    loggedIn = true;
    return {};
  });
  r.fake.routes.set("session/new", () => {
    if (!loggedIn) {
      throw new Refusal(-32000, "Authentication required");
    }
    return { sessionId: "acp_1" };
  });
  await r.holder.start();
  expect(r.fake.params("authenticate")).toEqual([{ methodId: "openai" }]);
  expect(r.record()).toMatchObject({ status: "idle", thread_id: "acp_1" });
});

test("a missing login fails the session with the command to run", async () => {
  const r = rig({ dialect: "cursor" });
  r.fake.authMethods = [{ id: "cursor_login", name: "Login" }];
  r.fake.routes.set("session/new", () => {
    throw new Refusal(-32000, "Authentication required");
  });
  await r.holder.start();
  expect(r.fake.params("authenticate")).toEqual([{ methodId: "cursor_login" }]);
  expect(r.fake.params("session/new").length).toBe(2);
  expect(r.record().status).toBe("failed");
  expect(r.record().error).toContain("agent login");
});

test("a login method that needs a terminal is never started", async () => {
  const r = rig();
  r.fake.authMethods = [{ id: "tui", name: "Login", type: "terminal" }];
  r.fake.routes.set("session/new", () => {
    throw new Refusal(-32000, "Authentication required");
  });
  await r.holder.start();
  expect(r.fake.params("authenticate")).toEqual([]);
  expect(r.record().error).toContain("not logged in");
});

test("a known session is loaded; the conversation it replays is not logged again", async () => {
  const r = rig({}, { thread_id: "old_1", pending_prompt: "go on" });
  r.fake.routes.set("session/load", () => {
    r.fake.session = "old_1";
    r.fake.update({ sessionUpdate: "user_message_chunk", content: { type: "text", text: "the first" } });
    r.fake.text("the old answer");
    r.fake.update({ sessionUpdate: "tool_call", toolCallId: "t0", title: "ls", kind: "execute", status: "completed" });
    return {};
  });
  r.fake.turn = (agent) => {
    agent.text("new");
    return "end_turn";
  };
  await r.holder.start();
  await ended(r);
  expect(r.fake.params("session/load")).toEqual([{ sessionId: "old_1", cwd: r.home, mcpServers: [] }]);
  expect(r.fake.params("session/new")).toEqual([]);
  expect(r.lines().map((l) => l.text).filter(Boolean)).toEqual(["go on", "new"]);
  expect(r.of("tool")).toEqual([]);
  expect(r.record().thread_id).toBe("old_1");
});

test.each([
  ["cannot load sessions", (r: AcpRig) => (r.fake.capabilities = {})],
  [
    "no longer has the session",
    (r: AcpRig) =>
      r.fake.routes.set("session/load", () => {
        throw new Refusal(-32002, "Resource not found");
      }),
  ],
])("an agent that %s starts a new session, says so and gets the rules line again", async (_name, prepare) => {
  const r = rig({ preface: "Read the rules.\n\n" }, { thread_id: "old_1", pending_prompt: "go on" });
  prepare(r);
  await r.holder.start();
  await ended(r);
  expect(r.of("system").map((l) => l.code)).toEqual(["resume_unsupported"]);
  expect(r.record().thread_id).toBe("acp_1");
  expect(r.fake.prompts()).toEqual(["Read the rules.\n\ngo on"]);
});

test("another failure to load is an error, not a new session", async () => {
  const r = rig({}, { thread_id: "old_1" });
  r.fake.routes.set("session/load", () => {
    throw new Refusal(-32603, "Internal error", { details: "the disk is full" });
  });
  await r.holder.start();
  expect(r.fake.params("session/new")).toEqual([]);
  expect(r.record().error).toContain("the disk is full");
});

test("the rules line opens only the first prompt; the log has the user's own words", async () => {
  const r = await play(() => "end_turn", { preface: "Read the rules.\n\n" });
  await ended(r);
  await r.holder.send("next", "panel");
  await ended(r, 2);
  expect(r.fake.prompts()).toEqual(["Read the rules.\n\ndo it", "next"]);
  expect(r.of("user").map((l) => l.text)).toEqual(["do it", "next"]);
});

test("thoughts, texts and tools become whole parts in their order", async () => {
  const r = await play((agent) => {
    agent.update({ sessionUpdate: "agent_thought_chunk", content: { type: "text", text: "think " } });
    agent.update({ sessionUpdate: "agent_thought_chunk", content: { type: "text", text: "more" } });
    agent.text("I edit.");
    agent.update({ sessionUpdate: "tool_call", toolCallId: "t1", title: "Edit a.txt", kind: "edit", status: "pending", rawInput: { path: "a.txt" } });
    agent.update({ sessionUpdate: "tool_call_update", toolCallId: "t1", status: "in_progress" });
    agent.update({
      sessionUpdate: "tool_call_update",
      toolCallId: "t1",
      status: "completed",
      content: [
        { type: "diff", path: "a.txt", oldText: "one\ntwo\n", newText: "one\n2\nthree\n" },
        { type: "content", content: { type: "text", text: "saved" } },
      ],
    });
    agent.update({ sessionUpdate: "something_new", value: 1 });
    agent.text("Done.");
    return "end_turn";
  });
  await ended(r);
  expect(r.lines().map((l) => l.kind)).toEqual(["turn_start", "user", "reasoning", "text", "tool", "tool", "text", "turn_end"]);
  expect(r.of("reasoning")[0].text).toBe("think more");
  const [running, done] = r.of("tool");
  expect(running).toMatchObject({ name: "edit", title: "Edit a.txt", status: "running" });
  expect(done).toMatchObject({ id: running.id, title: "Edit a.txt", input: { path: "a.txt" }, status: "done", output: "saved" });
  expect(done.diff).toMatchObject([{ path: "a.txt", added: 2, removed: 1 }]);
});

test("the growing output of a running tool writes one line; the end has all of it", async () => {
  const r = await play((agent) => {
    agent.update({ sessionUpdate: "tool_call", toolCallId: "t1", title: "npm test", kind: "execute", status: "in_progress" });
    for (const text of ["a", "ab", "abc"]) {
      agent.update({ sessionUpdate: "tool_call_update", toolCallId: "t1", content: [{ type: "content", content: { type: "text", text } }] });
    }
    agent.update({ sessionUpdate: "tool_call_update", toolCallId: "t1", status: "failed" });
    return "end_turn";
  });
  await ended(r);
  expect(r.of("tool").map((l) => [l.status, l.output])).toEqual([
    ["running", ""],
    ["error", "abc"],
  ]);
});

test("a plan replaces the plan before it", async () => {
  const r = await play((agent) => {
    agent.update({ sessionUpdate: "plan", entries: [{ content: "a", status: "in_progress", priority: "high" }] });
    agent.update({ sessionUpdate: "plan", entries: [{ content: "a", status: "completed", priority: "high" }] });
    return "end_turn";
  });
  await ended(r);
  expect(r.of("plan").map((l) => l.id)).toEqual(["plan", "plan"]);
  expect(r.of("plan")[1].entries).toEqual([{ content: "a", status: "completed", priority: "high" }]);
});

test("usage has the context and the cost of its own turn, no tokens", async () => {
  const costs = [0.1, 0.25];
  const r = await play((agent) => {
    agent.update({ sessionUpdate: "usage_update", used: 5000, size: 200000, cost: { amount: costs.shift(), currency: "USD" } });
    return "end_turn";
  });
  await ended(r);
  await r.holder.send("next", "panel");
  await ended(r, 2);
  const usage = r.of("usage");
  expect(usage.length).toBe(2);
  expect(usage[0]).toMatchObject({ context: 5000, window: 200000, cost: 0.1, input: 0, output: 0, reasoning: 0, cache_read: 0, cache_write: 0 });
  expect(usage[1].cost).toBeCloseTo(0.15);
  expect(usage[1].id).not.toBe(usage[0].id);
});

test("the cost before a restart of the holder is not counted again", async () => {
  const r = rig({}, { thread_id: "old_1", pending_prompt: "go on", adapter_state: { cost: 0.5 } });
  r.fake.turn = (agent) => {
    agent.update({ sessionUpdate: "usage_update", used: 10, size: 100, cost: { amount: 0.7, currency: "USD" } });
    return "end_turn";
  };
  await r.holder.start();
  await ended(r);
  expect(r.of("usage")[0].cost).toBeCloseTo(0.2);
});

test("an agent that reports no usage writes none", async () => {
  const r = await play(() => "end_turn");
  await ended(r);
  expect(r.of("usage")).toEqual([]);
});

test.each([
  ["refusal", "stop", ["stop_refusal"]],
  ["max_tokens", "stop", ["stop_max_tokens"]],
  ["max_turn_requests", "stop", ["stop_max_turn_requests"]],
  ["cancelled", "interrupted", []],
])("the stop reason %s ends the turn as %s", async (reason, end, codes) => {
  const r = await play(() => reason);
  await ended(r);
  expect(r.of("turn_end")[0].reason).toBe(end);
  expect(r.of("system").map((l) => l.code)).toEqual(codes);
});

test("an error of the prompt ends the turn with its message and the session stays usable", async () => {
  let failed = false;
  const r = await play((agent) => {
    if (!failed) {
      failed = true;
      throw new Refusal(-32603, "Internal error", { details: "quota exceeded" });
    }
    agent.text("ok");
    return "end_turn";
  });
  await settled(r, "failed");
  expect(r.of("turn_end")[0]).toMatchObject({ reason: "error" });
  expect(r.record().error).toContain("quota exceeded");
  await r.holder.send("again", "panel");
  await ended(r, 2);
  expect(r.of("turn_end")[1].reason).toBe("stop");
});

const all: [string, string][] = [
  ["yes", "allow_once"],
  ["ever", "allow_always"],
  ["no", "reject_once"],
  ["never", "reject_always"],
];

test.each([
  ["once", all, "yes"],
  ["always", all, "ever"],
  ["reject", all, "no"],
  ["once", [all[1], all[2]], "ever"],
  ["always", [all[0], all[2]], "yes"],
  ["reject", [all[0], all[3]], "never"],
  ["reject", [all[0]], null],
] as [string, [string, string][], string | null][])("the permission answer %s of %j selects %p", async (reply, options, optionId) => {
  let answer: unknown;
  const r = await play(async (agent) => {
    answer = (await agent.permission(options)).result;
    return "end_turn";
  });
  await settled(r, "waiting");
  const ask = r.of("ask")[0];
  expect(ask).toMatchObject({ ask_kind: "permission", text: "execute: rm -rf dist", options: ["once", "always", "reject"] });
  expect(r.record().waiting_for).toMatchObject({ id: ask.id, kind: "permission" });
  expect(await r.holder.answer(String(ask.id), reply)).toEqual({ ok: true });
  await ended(r);
  expect(answer).toEqual({ outcome: optionId ? { outcome: "selected", optionId } : { outcome: "cancelled" } });
  expect(r.of("turn_start").length).toBe(1);
  expect(r.of("answer")).toMatchObject([{ ask_id: ask.id, reply }]);
});

test("two permissions at once are asked one after the other", async () => {
  let answers: unknown[] = [];
  const r = await play(async (agent) => {
    answers = await Promise.all([
      agent.permission(all, { toolCallId: "t1", title: "first" }),
      agent.permission(all, { toolCallId: "t2", title: "second" }),
    ]);
    return "end_turn";
  });
  await until(() => r.of("ask").length === 1);
  await r.holder.answer(String(r.of("ask")[0].id), "once");
  await until(() => r.of("ask").length === 2);
  await settled(r, "waiting");
  await r.holder.answer(String(r.of("ask")[1].id), "reject");
  await ended(r);
  expect(r.of("ask").map((l) => l.text)).toEqual(["first", "second"]);
  expect(answers.map((a) => ((a as { result: { outcome: unknown } }).result.outcome as { optionId: string }).optionId)).toEqual(["yes", "no"]);
});

test("words in place of a permission reject it and become the next prompt, logged once", async () => {
  const r = await play(async (agent, prompt) => {
    if (prompt === "do it") {
      await agent.permission(all);
    }
    return "end_turn";
  });
  await settled(r, "waiting");
  await r.holder.send("use another folder", "panel");
  await ended(r, 2);
  expect(r.fake.prompts()).toEqual(["do it", "use another folder"]);
  expect(r.of("user").map((l) => l.text)).toEqual(["do it", "use another folder"]);
});

test("an interrupt cancels the turn and the asks that wait, and the session goes on", async () => {
  const answers: unknown[] = [];
  const r = await play(async (agent, prompt) => {
    if (prompt !== "do it") {
      return "end_turn";
    }
    agent.update({ sessionUpdate: "tool_call", toolCallId: "t9", title: "sleep", kind: "execute", status: "in_progress" });
    const asked = [agent.permission(all), agent.permission(all, { toolCallId: "t2", title: "x" })];
    answers.push(...(await Promise.all(asked)).map((a) => a.result));
    await agent.cancelled;
    return "cancelled";
  });
  await settled(r, "waiting");
  await r.holder.interrupt();
  await ended(r);
  expect(r.fake.params("session/cancel")).toEqual([{ sessionId: "acp_1" }]);
  expect(answers).toEqual([{ outcome: { outcome: "cancelled" } }, { outcome: { outcome: "cancelled" } }]);
  expect(r.of("answer")).toMatchObject([{ reply: "cancel" }]);
  expect(r.of("turn_end")[0].reason).toBe("interrupted");
  expect(r.of("tool").filter((l) => l.title === "sleep").at(-1)?.status).toBe("error");
  await settled(r, "idle");
  await r.holder.send("next", "panel");
  await ended(r, 2);
  expect(r.of("turn_end")[1].reason).toBe("stop");
});

test("a message to a working session waits and becomes the next prompt", async () => {
  let release: () => void = () => {};
  const wait = new Promise<void>((resolve) => {
    release = resolve;
  });
  const r = await play(async (_agent, prompt) => {
    if (prompt === "do it") {
      await wait;
    }
    return "end_turn";
  });
  await until(() => r.fake.prompts().length === 1);
  await r.holder.send("and this", "panel");
  expect(r.fake.prompts()).toEqual(["do it"]);
  expect(r.of("user").length).toBe(1);
  release();
  await ended(r, 2);
  expect(r.fake.prompts()).toEqual(["do it", "and this"]);
  expect(r.lines().map((l) => l.kind)).toEqual(["turn_start", "user", "turn_end", "turn_start", "user", "turn_end"]);
});

test("a message that never reached the agent is named in the log when the session ends", async () => {
  const r = await play(() => new Promise<string>(() => {}));
  await until(() => r.fake.prompts().length === 1);
  await r.holder.send("too late", "queue");
  await r.holder.end("closed");
  expect(r.of("system").find((l) => l.code === "message_not_delivered")?.text).toContain("too late");
});

test("the exit of the agent during a turn fails the session with the end of its stderr", async () => {
  const r = await play(() => new Promise<string>(() => {}));
  await until(() => r.fake.prompts().length === 1);
  r.serverExit(3, "out of memory");
  await until(() => r.exits.length === 1);
  expect(r.record().status).toBe("failed");
  expect(r.record().error).toContain("Qwen Code exited (code 3)");
  expect(r.record().error).toContain("out of memory");
  expect(r.of("turn_end").length).toBe(1);
});

test("a request that the holder does not know is answered with an error; a banner is skipped", async () => {
  const answers: Record<string, unknown>[] = [];
  const r = await play(async (agent) => {
    agent.raw("Welcome to the agent!");
    answers.push(await agent.request("fs/write_text_file", { sessionId: "acp_1", path: "/x", content: "" }));
    answers.push(await agent.request("vendor/unknown", {}));
    return "end_turn";
  });
  await ended(r);
  expect(answers.map((a) => (a.error as { code: number }).code)).toEqual([-32601, -32601]);
});

test("an unknown dialect is a clear launch error", async () => {
  const r = rig({ dialect: "other" as never });
  await r.holder.start();
  expect(r.record().error).toContain('the ACP dialect "other" is not supported');
});

test("a real process: the turn runs over its stdin and stdout", async () => {
  const r = acpRig();
  const script = join(r.home, "agent.ts");
  writeFileSync(
    script,
    `let buffer = "";
const out = (m) => process.stdout.write(JSON.stringify({ jsonrpc: "2.0", ...m }) + "\\n");
process.stdin.on("data", (chunk) => {
  buffer += chunk;
  for (let at = buffer.indexOf("\\n"); at >= 0; at = buffer.indexOf("\\n")) {
    const m = JSON.parse(buffer.slice(0, at));
    buffer = buffer.slice(at + 1);
    if (m.method === "initialize") out({ id: m.id, result: { protocolVersion: 1, agentCapabilities: {} } });
    if (m.method === "session/new") out({ id: m.id, result: { sessionId: "p1" } });
    if (m.method === "session/prompt") {
      out({ method: "session/update", params: { sessionId: "p1", update: { sessionUpdate: "agent_message_chunk", content: { type: "text", text: "привет " + m.params.prompt[0].text } } } });
      out({ id: m.id, result: { stopReason: "end_turn" } });
    }
  }
});
`,
  );
  const launch: Launch = { serve_argv: [process.execPath, script], cwd: r.home, harness: "acp", dialect: "qwen" };
  expect(await runOnce(launch, join(r.home, "once.jsonl"), "мир")).toEqual({ text: "привет мир", error: null });
}, 20_000);

test("the line diff counts the changed lines and keeps the context around them", () => {
  expect(lineDiff("a", "1\n2\n3\n4\n5\n", "1\n2\nX\n4\n5\n")).toEqual({
    path: "a",
    added: 1,
    removed: 1,
    patch: "@@ -1,5 +1,5 @@\n 1\n 2\n-3\n+X\n 4\n 5",
  });
  expect(lineDiff("a", null, "x\ny")).toEqual({ path: "a", added: 2, removed: 0, patch: "@@ -0,0 +1,2 @@\n+x\n+y" });
  expect(lineDiff("a", "same\n", "same\n")).toEqual({ path: "a", added: 0, removed: 0 });
});
