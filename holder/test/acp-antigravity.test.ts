import { afterEach, expect, test } from "bun:test";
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
  const r = acpRig({ dialect: "antigravity", mode: "default", ...launch }, record);
  r.fake.capabilities = { loadSession: true, sessionCapabilities: { resume: {} } };
  r.fake.opened = {
    modes: { currentModeId: "default", availableModes: ["default", "accept-edits", "plan"].map((id) => ({ id, name: id })) },
  };
  rigs.push(r);
  return r;
}

async function play(turn: Turn, launch: Partial<Launch> = {}): Promise<AcpRig> {
  const r = rig(launch, { pending_prompt: "do it" });
  r.fake.turn = turn;
  await r.holder.start();
  return r;
}

const ended = (r: AcpRig, count = 1) => until(() => r.of("turn_end").length >= count);
const settled = (r: AcpRig, status: string) => until(() => r.record().status === status);

const all: [string, string][] = [
  ["yes", "allow_once"],
  ["ever", "allow_always"],
  ["no", "reject_once"],
];

/** Something that a turn of the fake waits for. */
function gate(): { wait: Promise<void>; open: () => void } {
  let open: () => void = () => {};
  const wait = new Promise<void>((resolve) => {
    open = resolve;
  });
  return { wait, open };
}

const select = (id: string, currentValue: string, options: unknown[]) => ({ id, name: id, category: id, type: "select", currentValue, options });
const values = (...names: string[]) => names.map((value) => ({ value, name: value }));

// --- asks ---

test("an ask keeps the session waiting past the idle time; the answer goes on with the same turn", async () => {
  let answer: unknown;
  const r = await play(
    async (agent) => {
      answer = (await agent.permission(all)).result;
      return "end_turn";
    },
    { idle_minutes: 0.001 },
  );
  await settled(r, "waiting");
  await new Promise((resolve) => setTimeout(resolve, 200));
  expect(r.exits).toEqual([]);
  const ask = r.of("ask")[0];
  expect(r.record().waiting_for).toMatchObject({ id: ask.id, kind: "permission" });
  await r.holder.answer(String(ask.id), "once");
  await ended(r);
  expect(answer).toEqual({ outcome: { outcome: "selected", optionId: "yes" } });
  expect(r.of("turn_start").length).toBe(1);
});

test("a message to a waiting permission rejects it and joins the same turn", async () => {
  const told = gate();
  let answer: unknown;
  const r = await play(async (agent, prompt) => {
    if (prompt === "do it") {
      answer = (await agent.permission(all)).result;
      await told.wait;
    } else {
      told.open();
    }
    return "end_turn";
  });
  await settled(r, "waiting");
  await r.holder.send("use another folder", "panel");
  await ended(r);
  expect(answer).toEqual({ outcome: { outcome: "selected", optionId: "no" } });
  expect(r.fake.prompts()).toEqual(["do it", "use another folder"]);
  expect(r.lines().map((l) => l.kind).filter((k) => k !== "tool")).toEqual(["turn_start", "user", "ask", "user", "answer", "turn_end"]);
});

test("the words of a rejection that ended the turn open the next one", async () => {
  const r = await play(async (agent, prompt) => {
    if (prompt === "do it") {
      await agent.permission(all);
    }
    return "end_turn";
  });
  await settled(r, "waiting");
  await r.holder.send("use another folder", "panel");
  await settled(r, "idle");
  await until(() => r.fake.prompts().length === 2);
  expect(r.of("user").map((l) => l.text)).toEqual(["do it", "use another folder"]);
});

test("a request that the agent withdraws closes its ask, and the next one is asked", async () => {
  const r = await play(async (agent) => {
    const second = agent.permission(all, { toolCallId: "t2", title: "second" });
    const first = agent.permission(all, { toolCallId: "t3", title: "third" });
    agent.withdraw();
    await Promise.all([second, first]);
    return "end_turn";
  });
  await settled(r, "waiting");
  await new Promise((resolve) => setTimeout(resolve, 50));
  expect(r.of("ask").map((l) => l.text)).toEqual(["second"]); // the third left the queue unseen
  r.fake.notify("$/cancel_request", { requestId: 100 });
  await ended(r);
  expect(r.of("answer")).toMatchObject([{ ask_id: r.of("ask")[0].id, reply: "cancel" }]);
  await settled(r, "idle");
  expect(r.record().waiting_for).toBeNull();
});

test("a turn that ends during an ask closes the ask", async () => {
  const r = await play((agent) => {
    void agent.permission(all);
    return new Promise((resolve) => setTimeout(() => resolve("end_turn"), 100));
  });
  await settled(r, "waiting");
  await settled(r, "idle");
  expect(r.of("answer")).toMatchObject([{ reply: "cancel" }]);
  expect(r.record().waiting_for).toBeNull();
});

test("an interrupt during an ask cancels it, and the next message is a new turn", async () => {
  let answer: unknown;
  const r = await play(async (agent, prompt) => {
    if (prompt !== "do it") {
      return "end_turn";
    }
    answer = (await agent.permission(all)).result;
    await agent.cancelled;
    return "cancelled";
  });
  await settled(r, "waiting");
  await r.holder.interrupt();
  await ended(r);
  expect(answer).toEqual({ outcome: { outcome: "cancelled" } });
  expect(r.of("turn_end")[0].reason).toBe("interrupted");
  await r.holder.send("next", "panel");
  await ended(r, 2);
  expect(r.of("turn_end")[1].reason).toBe("stop");
});

test("a close during an ask cancels it and keeps the conversation for the next holder", async () => {
  let answer: unknown;
  const r = await play(async (agent) => {
    answer = (await agent.permission(all)).result;
    return "end_turn";
  });
  await settled(r, "waiting");
  await r.holder.end("closed");
  await until(() => answer !== undefined);
  expect(answer).toEqual({ outcome: { outcome: "cancelled" } });
  expect(r.of("answer")).toMatchObject([{ reply: "cancel" }]);
  expect(r.record()).toMatchObject({ status: "idle", waiting_for: null, thread_id: "acp_1" });
});

test("the exit of the agent during an ask fails the session and closes the ask", async () => {
  const r = await play(async (agent) => {
    await agent.permission(all);
    return "end_turn";
  });
  await settled(r, "waiting");
  r.serverExit(2, "panic: out of memory");
  await until(() => r.exits.length === 1);
  expect(r.of("answer")).toMatchObject([{ reply: "cancel" }]);
  expect(r.record()).toMatchObject({ status: "failed", waiting_for: null });
  expect(r.record().error).toContain("Antigravity CLI exited (code 2)");
  expect(r.record().error).toContain("panic: out of memory");
});

// --- steering ---

test("a message to a running turn joins it: one turn, which ends with the last response", async () => {
  const first = gate();
  const second = gate();
  const r = await play(async (agent, prompt) => {
    if (prompt === "do it") {
      agent.update({ sessionUpdate: "tool_call", toolCallId: "t1", title: "sleep", kind: "execute", status: "in_progress" });
      await first.wait;
    } else {
      await second.wait;
      agent.text("done both");
    }
    return "end_turn";
  });
  await until(() => r.of("tool").length === 1);
  await r.holder.send("and this", "queue");
  await until(() => r.fake.prompts().length === 2);
  expect(r.fake.prompts()).toEqual(["do it", "and this"]);
  first.open();
  await new Promise((resolve) => setTimeout(resolve, 50));
  expect(r.of("turn_end")).toEqual([]);
  second.open();
  await ended(r);
  expect(r.lines().map((l) => l.kind)).toEqual(["turn_start", "user", "tool", "user", "text", "tool", "turn_end"]);
  await settled(r, "idle");
});

test("a message that the running turn does not take is named in the log, and the turn goes on", async () => {
  const first = gate();
  const r = await play(async (_agent, prompt) => {
    if (prompt !== "do it") {
      throw new Refusal(-32603, "too many prompts");
    }
    await first.wait;
    return "end_turn";
  });
  await until(() => r.fake.prompts().length === 1);
  await r.holder.send("and this", "queue");
  await until(() => r.of("system").length === 1);
  expect(r.of("system")[0]).toMatchObject({ code: "message_not_delivered" });
  expect(String(r.of("system")[0].text)).toContain("and this");
  first.open();
  await ended(r);
  expect(r.of("turn_end")[0].reason).toBe("stop");
});

test("a message after an interrupt waits for the end of the turn and becomes the next one", async () => {
  const stop = gate();
  const r = await play(async (_agent, prompt) => {
    if (prompt === "do it") {
      await stop.wait;
      return "cancelled";
    }
    return "end_turn";
  });
  await until(() => r.fake.prompts().length === 1);
  await r.holder.interrupt();
  await r.holder.send("start again", "panel");
  expect(r.fake.prompts()).toEqual(["do it"]);
  stop.open();
  await ended(r, 2);
  expect(r.of("turn_end").map((l) => l.reason)).toEqual(["interrupted", "stop"]);
});

// --- the session ---

test("a known conversation resumes by its id, without the rules", async () => {
  const r = rig({ preface: "RULES\n" }, { thread_id: "old_1", pending_prompt: "go on" });
  await r.holder.start();
  await ended(r);
  expect(r.fake.params("session/resume")).toEqual([{ sessionId: "old_1", cwd: r.home, mcpServers: [] }]);
  expect(r.fake.params("session/load")).toEqual([]);
  expect(r.fake.prompts()).toEqual(["go on"]);
  expect(r.record().thread_id).toBe("old_1");
});

test("without resume a known conversation is loaded", async () => {
  const r = rig({}, { thread_id: "old_1", pending_prompt: "go on" });
  r.fake.capabilities = { loadSession: true };
  await r.holder.start();
  await ended(r);
  expect(r.fake.params("session/load").length).toBe(1);
  expect(r.record().thread_id).toBe("old_1");
});

test("an id that the agent does not know gives a new session with the rules in its first message", async () => {
  const r = rig({ preface: "RULES\n" }, { thread_id: "gone_1", pending_prompt: "go on" });
  r.fake.routes.set("session/resume", () => {
    throw new Refusal(-32002, "Session not found: gone_1");
  });
  await r.holder.start();
  await ended(r);
  expect(r.fake.prompts()).toEqual(["RULES\ngo on"]);
  expect(r.of("system")).toMatchObject([{ code: "resume_unsupported" }]);
  expect(r.record().thread_id).toBe("acp_1");
});

test("the mode, the model and the effort are set before the first prompt; the model decides the efforts", async () => {
  const r = rig({ mode: "plan", model: "Pro Large", effort: "high" }, { pending_prompt: "do it" });
  const model = select("model", "flash", [
    { group: "g", name: "G", options: [{ value: "flash", name: "Flash" }, { value: "pro-l", name: "Pro Large" }] },
  ]);
  r.fake.opened = { ...r.fake.opened, configOptions: [model] };
  r.fake.routes.set("session/set_config_option", () => ({ configOptions: [model, select("thought_level", "low", values("low", "high"))] }));
  await r.holder.start();
  await ended(r);
  expect(r.fake.seen.map((s) => s.method)).toEqual([
    "initialize",
    "session/new",
    "session/set_mode",
    "session/set_config_option",
    "session/set_config_option",
    "session/prompt",
  ]);
  expect(r.fake.params("session/set_mode")).toEqual([{ sessionId: "acp_1", modeId: "plan" }]);
  expect(r.fake.params("session/set_config_option")).toEqual([
    { sessionId: "acp_1", configId: "model", value: "pro-l" },
    { sessionId: "acp_1", configId: "thought_level", value: "high" },
  ]);
});

test("the effort xhigh is found under the name Extra", async () => {
  const r = rig({ effort: "xhigh" }, { pending_prompt: "do it" });
  const effort = select("thought_level", "low", [{ value: "low", name: "Low" }, { value: "e3", name: "Extra" }]);
  r.fake.opened = { ...r.fake.opened, configOptions: [effort] };
  r.fake.routes.set("session/set_config_option", () => ({ configOptions: [effort] }));
  await r.holder.start();
  await ended(r);
  expect(r.fake.params("session/set_config_option")).toEqual([{ sessionId: "acp_1", configId: "thought_level", value: "e3" }]);
});

test.each([
  [{ mode: "auto" }, 'no mode "auto"'],
  [{ model: "other" }, 'does not offer the model "other" (offered: flash)'],
  [{ effort: "high" }, "offers no choice of the effort"],
] as [Partial<Launch>, string][])("a setting that the agent does not offer fails the launch: %j", async (launch, error) => {
  const r = rig(launch, { pending_prompt: "do it" });
  r.fake.opened = { ...r.fake.opened, configOptions: [select("model", "flash", values("flash"))] };
  await r.holder.start();
  expect(r.record().status).toBe("failed");
  expect(r.record().error).toContain(error);
  expect(r.fake.prompts()).toEqual([]);
});

test("without a login the session fails with the command to run; no login starts by itself", async () => {
  const r = rig({}, { pending_prompt: "do it" });
  r.fake.authMethods = [{ id: "oauth-personal", name: "Google" }, { id: "gemini-api-key", name: "API key" }];
  r.fake.routes.set("session/new", () => {
    throw new Refusal(-32000, "Authentication required");
  });
  await r.holder.start();
  expect(r.fake.params("authenticate")).toEqual([]);
  expect(r.record().status).toBe("failed");
  expect(r.record().error).toContain("agy acp --login");
});

test("an untrusted folder is an error that says how to trust it", async () => {
  const r = rig({}, { pending_prompt: "do it" });
  r.fake.routes.set("session/new", () => {
    throw new Refusal(-32603, "workspace is not trusted");
  });
  await r.holder.start();
  expect(r.record().error).toContain("open this folder once in `agy`");
});
