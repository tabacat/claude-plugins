import { afterEach, describe, expect, test } from "bun:test";
import type { HookInput } from "@anthropic-ai/claude-agent-sdk";
import { rig, type Rig, started, until } from "./fake";
import { claudeRig, type ClaudeRig } from "./fake-claude";

const S = "ses_new";
const rigs: Rig[] = [];
afterEach(() => {
  for (const r of rigs.splice(0)) {
    r.fake.stop();
  }
});

/** opencode 2 in a running turn. */
async function busy(): Promise<Rig> {
  const r = rig(2);
  rigs.push(r);
  await started(r);
  await r.holder.send("go", "queue");
  return r;
}
const ev = (type: string, data: Record<string, unknown>) => ({ type, data: { sessionID: S, ...data } });
const tool = (r: Rig, id: string) => {
  r.fake.push(ev("session.tool.input.started", { assistantMessageID: "m", id, name: "shell" }));
  r.fake.push(ev("session.tool.called", { assistantMessageID: "m", id, input: { command: id } }));
};
const toolEnd = (r: Rig, id: string) => r.fake.push(ev("session.tool.success", { assistantMessageID: "m", id, content: [{ type: "text", text: "x" }] }));
const running = (r: Rig) => r.lines().filter((l) => l.kind === "tool" && l.status === "running").length;
const prompts = (r: Rig) => r.fake.calls("POST", `/api/session/${S}/prompt`).map((c) => (c.body as { text: string }).text);
const queued = (r: Rig | ClaudeRig) => (r.record().queued ?? []).map((m) => m.text);
const said = (r: Rig | ClaudeRig) => r.lines().filter((l) => l.kind === "user").map((l) => l.text);
const turns = (r: Rig) => r.lines().filter((l) => l.kind === "turn_start").length;

describe("a message of the user during a turn", () => {
  test("waits until all tools of the step have ended", async () => {
    const r = await busy();
    tool(r, "a");
    tool(r, "b");
    await until(() => running(r) === 2);
    await r.holder.send("also this", "panel");
    await until(() => queued(r).length === 1);
    toolEnd(r, "a");
    await until(() => r.lines().some((l) => l.kind === "tool" && l.status === "done"));
    expect(prompts(r)).toEqual(["go"]);
    expect(said(r)).toEqual(["go"]);
    toolEnd(r, "b");
    await until(() => said(r).length === 2);
    expect(prompts(r)).toEqual(["go", "also this"]);
    expect(turns(r)).toBe(1);
    await until(() => queued(r).length === 0);
  });

  test("starts the next turn when the turn has no more tools; the session is not idle between them", async () => {
    const r = await busy();
    await r.holder.send("one", "panel");
    await r.holder.send("two", "panel");
    await until(() => queued(r).length === 2);
    r.fake.push(ev("session.execution.interrupted", {}));
    await until(() => prompts(r).length === 2);
    expect(prompts(r)).toEqual(["go", "one\n\ntwo"]);
    expect(turns(r)).toBe(2);
    await until(() => queued(r).length === 0);
    expect(r.record().status).toBe("running");
  });

  test("the user takes it back, but not after it has gone", async () => {
    const r = await busy();
    tool(r, "a");
    await until(() => running(r) === 1);
    await r.holder.send("wrong", "panel");
    await r.holder.send("right", "panel");
    await until(() => queued(r).length === 2);
    const [wrong, right] = r.record().queued!;
    expect(await r.holder.command({ cmd: "unsend", id: wrong.id })).toEqual({ ok: true, text: "wrong" });
    toolEnd(r, "a");
    await until(() => said(r).length === 2);
    expect(prompts(r)).toEqual(["go", "right"]);
    expect((await r.holder.command({ cmd: "unsend", id: right.id })).ok).toBe(false);
  });

  test("a message that the running turn refuses goes after it", async () => {
    const r = await busy();
    tool(r, "a");
    await until(() => running(r) === 1);
    await r.holder.send("also", "panel");
    r.fake.on("POST", `/api/session/${S}/prompt`, () => new Response("busy", { status: 500 }));
    toolEnd(r, "a");
    await until(() => prompts(r).length === 2);
    await until(() => queued(r).length === 1);
    r.fake.on("POST", `/api/session/${S}/prompt`, () => ({}));
    r.fake.push(ev("session.execution.interrupted", {}));
    await until(() => turns(r) === 2);
    expect(said(r)).toEqual(["go", "also"]);
  });

  test("what waits when the agent is gone stays in the record", async () => {
    const r = await busy();
    await r.holder.send("later", "panel");
    r.serverExit(1, "killed");
    await until(() => r.exits.length > 0);
    expect(r.record()).toMatchObject({ pending: [{ text: "later", source: "panel" }], queued: [] });
  });

  test("what waited in a holder that was killed goes first to the agent of the next one", async () => {
    const message = (text: string) => ({ id: text, text, source: "panel" });
    const r = rig(2, {}, { queued: [message("earlier")], pending: [message("later")] });
    rigs.push(r);
    await started(r);
    expect(prompts(r)).toEqual(["earlier\n\nlater"]);
    expect(r.record()).toMatchObject({ pending: [], queued: [] });
  });
});

describe("Claude Code", () => {
  const step = (r: ClaudeRig, more: object = {}) =>
    r.fake.options.hooks!.PostToolBatch![0].hooks[0]({ hook_event_name: "PostToolBatch", tool_calls: [], ...more } as unknown as HookInput, undefined, {
      signal: new AbortController().signal,
    });
  async function working(turn: (r: ClaudeRig) => void = () => {}): Promise<ClaudeRig> {
    const r = claudeRig();
    r.fake.turn = (cli) => {
      cli.init();
      turn(r);
    };
    await r.holder.start();
    await r.holder.send("go", "queue");
    await until(() => r.fake.prompts.length === 1);
    return r;
  }

  test("a message goes before the next request of the main loop, not at a step of a subagent", async () => {
    const r = await working();
    await r.holder.send("also", "panel");
    await step(r, { agent_id: "sub" });
    expect(r.fake.prompts).toEqual(["go"]);
    await step(r);
    expect(r.fake.prompts).toEqual(["go", "also"]);
    expect(said(r)).toEqual(["go", "also"]);
  });

  test("while the turn only waits for a background task, a message goes at once", async () => {
    const r = await working((it) => {
      it.fake.tasks("t1");
      it.fake.result();
    });
    await Bun.sleep(30);
    r.fake.turn = () => {};
    await r.holder.send("meanwhile", "panel");
    await until(() => r.fake.prompts.length === 2);
    expect(queued(r)).toEqual([]);
  });
});
