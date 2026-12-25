import { afterEach, describe, expect, test } from "bun:test";
import { LimitNote } from "../src/holder";
import type { PendingMessage, SessionRecord } from "../src/record";
import { rig, type Rig, started, until } from "./fake";
import { acpRig } from "./fake-acp";
import { claudeRig, type ClaudeRig } from "./fake-claude";
import { codexRig } from "./fakeCodex";

const S = "ses_new";
const Words = "You've hit your usage limit. Resets at 5pm.";
const rigs: Rig[] = [];
afterEach(() => {
  for (const r of rigs.splice(0)) {
    r.fake.stop();
  }
});

const ev = (type: string, data: Record<string, unknown> = {}) => ({ type, data: { sessionID: S, ...data } });
const prompts = (r: Rig) => r.fake.calls("POST", `/api/session/${S}/prompt`).map((c) => (c.body as { text: string }).text);
const fails = (r: Rig, message = Words) => r.fake.push(ev("session.execution.failed", { error: { message } }));
const message = (text: string, rest: Partial<PendingMessage> = {}): PendingMessage => ({ id: text, text, source: "panel", ...rest });
const waiting = (r: { record(): SessionRecord }) => (r.record().pending ?? []).map(({ text, source, note }) => ({ text, source, ...(note ? { note } : {}) }));

async function opened(record: Partial<SessionRecord> = {}): Promise<Rig> {
  const r = rig(2, {}, record);
  rigs.push(r);
  await started(r);
  return r;
}

const ended = (r: { exits: number[] }) => until(() => r.exits.length > 0);

/** The agent runs a tool in the turn. */
async function works(r: Rig): Promise<void> {
  r.fake.push(ev("session.tool.input.started", { assistantMessageID: "m", id: "t", name: "shell" }));
  r.fake.push(ev("session.tool.called", { assistantMessageID: "m", id: "t", input: { command: "ls" } }));
  await until(() => r.lines().some((l) => l.kind === "tool"));
}

describe("a turn that ends at the usage limit", () => {
  test("gives the message back as it was when the agent did nothing", async () => {
    const r = await opened();
    await r.holder.send("fix it", "panel");
    fails(r);
    await ended(r);
    expect(waiting(r)).toEqual([{ text: "fix it", source: "panel" }]);
    const record = r.record();
    expect(record).toMatchObject({ status: "failed", error: Words, holder: null, queued: [], limit_wait: { text: Words, tries: 1 } });
    expect(Date.now() - Date.parse(record.limit_wait!.at)).toBeLessThan(60_000);
    expect(r.lines().find((l) => l.kind === "turn_end")).toMatchObject({ reason: "error", error: Words });
  });

  test("gives it back with a note when a part of the work is done, and with what the user wrote meanwhile", async () => {
    const r = await opened();
    await r.holder.send("fix it", "panel");
    await works(r);
    await r.holder.send("and this", "panel");
    await until(() => r.record().queued?.length === 1);
    fails(r);
    await ended(r);
    expect(waiting(r)).toEqual([
      { text: "fix it", source: "panel", note: LimitNote },
      { text: "and this", source: "panel" },
    ]);
  });

  test("keeps the messages of a start in progress in order, once each, and the note of the first attempt", async () => {
    const r = rig(
      2,
      {},
      {
        pending: [message("one", { note: LimitNote }), message("two", { note: LimitNote, edits: { turn: 3, ref: null } }), message("go on", { source: "queue" })],
        limit_wait: { at: "2026-12-01T10:00:00Z", tries: 2 },
      },
    );
    rigs.push(r);
    const route = `/api/session/${S}/prompt`;
    r.fake.on("POST", route, async () => {
      await r.store.update((x) => {
        x.pending = [...(x.pending ?? []), message("late")]; // it came while the agent took the first ones
      });
      return new Response(Words, { status: 429 });
    });
    await started(r);
    await ended(r);
    // the second is a correction: that note is its own
    expect(prompts(r)[0].split(LimitNote).length).toBe(2);
    expect(waiting(r)).toEqual([
      { text: "one", source: "panel", note: LimitNote },
      { text: "two", source: "panel", note: LimitNote },
      { text: "late", source: "panel" },
    ]);
    expect(r.record().limit_wait?.tries).toBe(2);
  });

  test("leaves nothing to send after a message of the queue, but the wait is recorded", async () => {
    const r = await opened();
    await r.holder.send("continue", "queue");
    fails(r);
    await ended(r);
    expect(waiting(r)).toEqual([]);
    expect(r.record().limit_wait).toMatchObject({ text: Words, tries: 1 });
  });

  test("a stop by the user leaves no wait", async () => {
    const r = await opened();
    await r.holder.send("fix it", "panel");
    await r.holder.interrupt();
    fails(r);
    await until(() => r.lines().some((l) => l.kind === "turn_end"));
    await r.holder.end("closed");
    expect(waiting(r)).toEqual([]);
    expect(r.record().limit_wait).toBeUndefined();
  });

  test("a reviewer keeps its holder and gets no wait: its owner repeats the turn", async () => {
    const r = await opened({ launch_fixed: true });
    await r.holder.send("review", "queue");
    fails(r);
    await until(() => r.record().status === "failed");
    expect(r.record().limit_wait).toBeUndefined();
    expect(r.exits).toEqual([]);
  });
});

test("the same note of several messages goes to the agent once, after the last of them", async () => {
  const r = await opened({ pending: [message("one", { note: LimitNote }), message("two", { note: LimitNote })] });
  expect(prompts(r)).toEqual([`one\n\ntwo\n\n${LimitNote}`]);
});

test("another error keeps the holder and loses the wait", async () => {
  const r = await opened({ limit_wait: { at: "2026-12-01T10:00:00Z", tries: 2 } });
  await r.holder.send("fix it", "panel");
  fails(r, "the model is not found");
  await until(() => r.record().status === "failed" && r.record().limit_wait === null);
  expect(r.exits).toEqual([]);
  expect(waiting(r)).toEqual([]);
});

test("a finished turn ends the wait", async () => {
  const r = await opened({ pending: [message("one")], limit_wait: { at: "2026-12-01T10:00:00Z", tries: 2 } });
  expect(r.record().limit_wait).toMatchObject({ tries: 2 });
  r.fake.push(ev("session.execution.succeeded"));
  await until(() => r.record().status === "idle");
  expect(r.record().limit_wait).toBeNull();
});

test("a message that the adapter keeps for the next turn goes back too", async () => {
  const r = acpRig({ dialect: "cursor" });
  let refuse = (_: Error) => {};
  r.fake.turn = () => new Promise<string>((_, reject) => (refuse = reject));
  await r.holder.start();
  await r.holder.send("fix it", "panel");
  await until(() => r.fake.seen.some((s) => s.method === "session/prompt"));
  await r.holder.send("the result of the review", "queue");
  refuse(new Error("usage limit reached"));
  await ended(r);
  expect(waiting(r)).toEqual([
    { text: "fix it", source: "panel" },
    { text: "the result of the review", source: "queue" },
  ]);
  expect(r.of("system").some((l) => l.code === "message_not_delivered")).toBe(false);
});

describe("Claude Code names the cause", () => {
  async function after(kind: string | null, text: string, before: (r: ClaudeRig) => void = () => {}): Promise<ClaudeRig> {
    const r = claudeRig();
    r.fake.turn = (cli) => {
      cli.init();
      before(r);
      if (kind) {
        cli.send({ type: "assistant", parent_tool_use_id: null, error: kind, message: { id: "e", model: "<synthetic>", content: [{ type: "text", text }], usage: {} } });
      }
      cli.result({ is_error: true, result: text });
    };
    await r.holder.start();
    await r.holder.send("fix it", "panel");
    await until(() => r.record().status === "failed");
    return r;
  }
  const limits = (r: ClaudeRig, rate_limit_info: object) => r.fake.send({ type: "rate_limit_event", rate_limit_info });

  test("the time of the refusal", async () => {
    const r = await after("rate_limit", "Try again later", (x) => limits(x, { status: "rejected", resetsAt: 1_798_000_000 }));
    expect(r.record().limit_wait).toMatchObject({ text: "Try again later", resets_at: 1_798_000_000 });
    await until(() => waiting(r).length === 1);
  });

  test("the time of the used-up window, the latest one", async () => {
    const r = await after("rate_limit", "Try again later", (x) =>
      limits(x, {
        status: "allowed",
        unifiedWindows: {
          five_hour: { utilization: 1, resetsAt: 1_798_000_000 },
          seven_day: { utilization: 1, resetsAt: 1_798_500_000 },
          other: { utilization: 0.4, resetsAt: 1_799_000_000 },
        },
      }),
    );
    expect(r.record().limit_wait?.resets_at).toBe(1_798_500_000);
  });

  test("another cause is no limit, whatever its words; without a cause the words decide", async () => {
    expect((await after("overloaded", "rate limit of the server")).record().limit_wait).toBeUndefined();
    expect((await after(null, Words)).record().limit_wait).toMatchObject({ text: Words });
    expect((await after("unknown", Words)).record().limit_wait).toMatchObject({ text: Words });
  });
});

test("codex names the cause", async () => {
  const after = async (error: object) => {
    const r = codexRig();
    await r.holder.start();
    await r.holder.send("fix it", "panel");
    r.fake.notify("turn/completed", { threadId: "thr_1", turn: { id: "turn_1", status: "failed", error } });
    await until(() => r.record().status === "failed");
    return r.record().limit_wait;
  };
  expect(await after({ message: "stopped", codexErrorInfo: "usageLimitExceeded" })).toMatchObject({ text: "stopped", tries: 1 });
  expect(await after({ message: "http 429", codexErrorInfo: "serverOverloaded" })).toBeUndefined();
  expect(await after({ message: Words, codexErrorInfo: null })).toMatchObject({ text: Words });
});
