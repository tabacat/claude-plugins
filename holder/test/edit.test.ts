import { afterEach, describe, expect, test } from "bun:test";
import type { Adapter, Rewound, Sink } from "../src/adapter";
import { CorrectionNote, Holder } from "../src/holder";
import type { PendingMessage, SessionRecord } from "../src/record";
import { kinds, type Rig, rig, until } from "./fake";
import { claudeRig } from "./fake-claude";
import { codexRig } from "./fakeCodex";

/** An agent that can forget a message; a test takes the members away or lets them fail. */
class FakeAdapter implements Adapter {
  sink: Sink | null = null;
  readonly sent: string[] = [];
  readonly opened: (string | null)[] = [];
  readonly rewinds: string[][] = [];
  closed = false;
  refuses = false;
  turnRef?: () => string | null = () => `ref-${this.sent.length}`;
  rewind?: (thread: string, ref: string) => Promise<Rewound> = async (thread, ref) => {
    this.rewinds.push([thread, ref]);
    return { thread, rewound: true };
  };

  async open(thread: string | null): Promise<string> {
    this.opened.push(thread);
    return thread ?? "thr";
  }
  watch(sink: Sink): void {
    this.sink = sink;
  }
  async send(text: string): Promise<"sent"> {
    if (this.refuses) {
      throw new Error("no more messages");
    }
    this.sent.push(text);
    return "sent";
  }
  async interrupt(): Promise<void> {
    this.sink?.turnEnded("interrupted");
  }
  async reply(): Promise<void> {}
  async close(): Promise<void> {
    this.closed = true;
  }
}

const rigs: Rig[] = [];
afterEach(async () => {
  for (const r of rigs.splice(0)) {
    await r.holder.end("test end");
    r.fake.stop();
  }
});

/** A holder over fake adapters: each start of the agent takes the next one, the last one stays. */
function over(adapters: FakeAdapter[], record: Partial<SessionRecord> = {}): Rig {
  const r = rig(2, {}, record);
  let starts = 0;
  r.holder.deps.adapter = () => adapters[Math.min(starts++, adapters.length - 1)];
  rigs.push(r);
  return r;
}

/** The next holder of the session. */
async function again(r: Rig, ...adapters: FakeAdapter[]): Promise<void> {
  await r.holder.end("the next one");
  let starts = 0;
  r.holder = new Holder(r.store, { ...r.holder.deps, adapter: () => adapters[Math.min(starts++, adapters.length - 1)] });
  await r.holder.start();
}

const edited = (more: Partial<PendingMessage> = {}): Partial<SessionRecord> => ({
  thread_id: "thr",
  edit: { turn: 4, ref: "ref-old" },
  pending: [{ id: "m1", text: "new words", source: "panel", note: "for the agent", edits: { turn: 4, ref: "ref-old" }, ...more }],
});
const starts = (r: { lines(): Record<string, unknown>[] }) => r.lines().filter((l) => l.kind === "turn_start");
const users = (r: { lines(): Record<string, unknown>[] }) => r.lines().filter((l) => l.kind === "user").map((l) => l.text);

describe("the stopped turn that the user can change", () => {
  test("it has their message only; it outlives the holder and ends with the next turn", async () => {
    const agent = new FakeAdapter();
    const r = over([agent]);
    await r.holder.start();
    await r.holder.send("do it", "panel");
    await r.holder.interrupt();
    await until(() => r.record().status === "idle");
    expect(r.record().edit).toEqual({ turn: 1, ref: "ref-1" });

    await again(r, agent); // without a message: no turn starts
    expect(r.record().edit).toEqual({ turn: 1, ref: "ref-1" });

    await r.holder.send("something else", "panel");
    await until(() => r.record().status === "running");
    expect(r.record().edit).toBeNull();
  });

  test("the end of the holder in a turn stops the turn too", async () => {
    const r = over([new FakeAdapter()]);
    await r.holder.start();
    await r.holder.send("do it", "panel");
    await r.holder.end("closed");
    expect(r.record().edit).toEqual({ turn: 1, ref: "ref-1" });
  });

  test("with a message of the queue it can only be corrected; without one of the user there is nothing to change", async () => {
    const r = over([new FakeAdapter()]);
    await r.holder.start();
    await r.holder.send("mine", "panel");
    await r.holder.send("of the queue", "queue");
    await r.holder.interrupt();
    await until(() => r.record().status === "idle");
    expect(r.record().edit).toEqual({ turn: 1, ref: null });

    await r.holder.send("of the queue", "queue");
    await r.holder.interrupt();
    await until(() => r.record().status === "idle");
    expect(r.record().edit).toBeNull();
  });

  test("a message of the queue that the log shows under the one of the user counts too", async () => {
    const message = (id: string, source: string) => ({ id, text: id, source });
    const r = over([new FakeAdapter()], { pending: [message("mine", "panel"), message("instructions", "queue")] });
    await r.holder.start();
    await r.holder.interrupt();
    await until(() => r.record().status === "idle");
    expect(r.record().edit).toEqual({ turn: 1, ref: null });
  });

  test("a turn that the agent began itself is only corrected", async () => {
    const agent = new FakeAdapter();
    const r = over([agent]);
    await r.holder.start();
    agent.sink?.turnStarted();
    await r.holder.send("and this", "panel");
    expect(await r.holder.free()).toBe(true);
    await r.holder.interrupt();
    await until(() => r.record().status === "idle");
    expect(r.record().edit).toEqual({ turn: 1, ref: null });
  });

  test("a message that waits comes after it: the next turn starts and there is nothing to change", async () => {
    const r = over([new FakeAdapter()]);
    await r.holder.start();
    await r.holder.send("first", "panel");
    await r.holder.send("second", "panel");
    await r.holder.interrupt();
    await until(() => starts(r).length === 2);
    await until(() => r.record().status === "running");
    expect(r.record().edit).toBeNull();
  });

  test.each(["stop", "error"] as const)("a turn that ended with %s is not one", async (reason) => {
    const agent = new FakeAdapter();
    const r = over([agent]);
    await r.holder.start();
    await r.holder.send("do it", "panel");
    agent.sink?.turnEnded(reason, reason === "error" ? "no luck" : undefined);
    await until(() => ["idle", "failed"].includes(String(r.record().status)));
    expect(r.record().edit).toBeNull();
  });

  test("an agent that cannot forget gives no ref", async () => {
    const agent = new FakeAdapter();
    agent.rewind = undefined;
    const r = over([agent]);
    await r.holder.start();
    await r.holder.send("do it", "panel");
    await r.holder.interrupt();
    await until(() => r.record().status === "idle");
    expect(r.record().edit).toEqual({ turn: 1, ref: null });
  });
});

describe("a start with a changed message", () => {
  test("opens the session before the old one; the note goes to the agent and not to the log", async () => {
    const agent = new FakeAdapter();
    agent.rewind = async () => ({ thread: "thr-2", rewound: true, state: { copied: "x" } });
    const r = over([agent], { ...edited(), adapter_state: { kept: 1 } });
    await r.holder.start();

    expect(agent.opened).toEqual([]);
    expect(agent.sent).toEqual(["new words\n\nfor the agent"]);
    expect(users(r)).toEqual(["new words"]);
    expect(starts(r)[0]).toMatchObject({ replaces: 4, rewound: true });
    expect(r.record()).toMatchObject({ thread_id: "thr-2", adapter_state: { kept: 1, copied: "x" }, pending: [], edit: null });
  });

  test("each message keeps its own note", async () => {
    const agent = new FakeAdapter();
    const record = edited();
    record.pending?.push({ id: "m2", text: "and this", source: "panel" });
    const r = over([agent], record);
    await r.holder.start();
    expect(agent.sent).toEqual(["new words\n\nfor the agent\n\nand this"]);
    expect(users(r)).toEqual(["new words\n\nand this"]);
  });

  test("a rewind that fails becomes a correction in a new process of the agent", async () => {
    const [first, second] = [new FakeAdapter(), new FakeAdapter()];
    first.rewind = async () => {
      throw new Error("no such message");
    };
    const r = over([first, second], edited());
    await r.holder.start();

    expect(first.closed).toBe(true);
    expect(r.killed.value).toBe(true);
    expect(second.opened).toEqual(["thr"]);
    expect(second.sent).toEqual([`new words\n\n${CorrectionNote}`]);
    expect(users(r)).toEqual(["new words"]);
    expect(starts(r)[0]).toMatchObject({ replaces: 4, rewound: false });
    const told = r.lines().find((l) => l.code === "rewind_failed");
    expect(String(told?.text)).toContain("no such message");
    expect(kinds(r.lines()).slice(0, 2)).toEqual(["system", "turn_start"]);
  });

  test("an agent that opened the session without the rewind goes on in the same process", async () => {
    const agent = new FakeAdapter();
    agent.rewind = async (thread) => ({ thread, rewound: false, error: "too old" });
    const r = over([agent], edited());
    await r.holder.start();
    expect(r.killed.value).toBe(false);
    expect(agent.sent).toEqual([`new words\n\n${CorrectionNote}`]);
    expect(starts(r)[0]).toMatchObject({ rewound: false });
  });

  test("an agent of another version that cannot forget gets a correction", async () => {
    const agent = new FakeAdapter();
    agent.rewind = undefined;
    const r = over([agent], edited());
    await r.holder.start();
    expect(agent.opened).toEqual(["thr"]);
    expect(agent.sent).toEqual([`new words\n\n${CorrectionNote}`]);
  });

  test("a start after a failed rewind does not try it again", async () => {
    const [first, second, third] = [new FakeAdapter(), new FakeAdapter(), new FakeAdapter()];
    first.rewind = async () => {
      throw new Error("no such message");
    };
    second.open = async () => {
      throw new Error("the process did not come up");
    };
    const r = over([first, second], edited());
    await r.holder.start();
    expect(r.record().status).toBe("failed");
    expect(r.record().edit).toEqual({ turn: 4, ref: null });
    expect(r.record().pending).toEqual([{ id: "m1", text: "new words", source: "panel", edits: { turn: 4, ref: null } }]);

    await again(r, third);
    expect(third.rewinds).toEqual([]);
    expect(third.sent).toEqual([`new words\n\n${CorrectionNote}`]);
  });

  test("a start after a rewind whose message did not arrive does it again", async () => {
    const [first, second] = [new FakeAdapter(), new FakeAdapter()];
    first.refuses = true;
    const r = over([first], edited());
    await r.holder.start();
    expect(r.record().status).toBe("failed");

    await again(r, second);
    expect(second.rewinds).toEqual([["thr", "ref-old"]]);
    expect(second.sent).toEqual(["new words\n\nfor the agent"]);
    expect(starts(r).map((l) => [l.replaces, l.rewound])).toEqual([[4, true], [4, true]]);
  });
});

describe("a correction over the channel", () => {
  async function stopped(): Promise<{ r: Rig; agent: FakeAdapter }> {
    const agent = new FakeAdapter();
    agent.rewind = undefined;
    const r = over([agent]);
    await r.holder.start();
    await r.holder.send("old words", "panel");
    await r.holder.interrupt();
    return { r, agent };
  }
  const correct = (r: Rig, turn: number) => r.holder.command({ cmd: "send", text: "new words", source: "panel", edits: { turn } });

  test("an idle holder starts a turn in the place of the stopped one", async () => {
    const { r, agent } = await stopped();
    expect(await correct(r, 1)).toEqual({ ok: true });
    expect(agent.sent.at(-1)).toBe(`new words\n\n${CorrectionNote}`);
    expect(users(r)).toEqual(["old words", "new words"]);
    expect(starts(r)[1]).toMatchObject({ turn: 2, replaces: 1, rewound: false });
  });

  test("a turn that runs and an old number are refused, and nothing is sent", async () => {
    const { r, agent } = await stopped();
    expect(await correct(r, 7)).toMatchObject({ ok: false, busy: true });
    await r.holder.send("something else", "panel");
    expect(await correct(r, 1)).toMatchObject({ ok: false, busy: true });
    expect(agent.sent).toEqual(["old words", "something else"]);
  });
});

describe("Claude Code", () => {
  const record = { ...edited(), adapter_state: { started: true, totals: { input: 50, cost: 2 } } };
  async function open(history: string[] | Error, more: Partial<SessionRecord> = {}) {
    const r = claudeRig({}, { ...record, ...more });
    r.fake.history = history;
    r.fake.turn = () => {};
    await r.holder.start();
    await until(() => r.fake.prompts.length === 1);
    return r;
  }

  test("the ref is the id that the holder gave the first message of the turn", async () => {
    const r = claudeRig();
    r.fake.turn = () => {};
    await r.holder.start();
    await r.holder.send("one", "panel");
    await r.holder.send("two", "panel");
    await r.holder.free();
    await until(() => r.fake.uuids.length === 2);
    await r.holder.interrupt();
    await until(() => r.record().edit != null);
    expect(r.fake.uuids[0]).not.toBe(r.fake.uuids[1]);
    expect(r.record().edit).toEqual({ turn: 1, ref: r.fake.uuids[0]! });
    await r.holder.end("test end");
  });

  test("it resumes at the entry before the message, under the same id", async () => {
    const r = await open(["a", "b", "ref-old", "c"]);
    expect(r.fake.options).toMatchObject({ resume: "thr", resumeSessionAt: "b" });
    expect(r.record()).toMatchObject({ thread_id: "thr", adapter_state: record.adapter_state });
    expect(r.of("turn_start")[0]).toMatchObject({ rewound: true });
    await r.holder.end("test end");
  });

  test("the first message of a conversation starts a new one that counts from zero", async () => {
    const r = await open(["ref-old", "c"]);
    const thread = r.record().thread_id;
    expect(thread).not.toBe("thr");
    expect(r.fake.options).toMatchObject({ sessionId: thread as string });
    expect(r.fake.options.resume).toBeUndefined();
    expect(r.record().adapter_state).toMatchObject({ started: false, totals: { input: 0, cost: 0 } });
    await r.holder.end("test end");
  });

  test("a message that is not there any more was removed already", async () => {
    const r = await open(["a", "b"]);
    expect(r.fake.options.resume).toBe("thr");
    expect(r.fake.options.resumeSessionAt).toBeUndefined();
    expect(r.of("turn_start")[0]).toMatchObject({ rewound: true });
    await r.holder.end("test end");
  });

  test.each([["is not found", []], ["cannot be read", new Error("disk")]])("a conversation that %s gives a correction", async (_, history) => {
    const r = await open(history as string[] | Error);
    expect(r.fake.options.resume).toBe("thr");
    expect(r.fake.prompts).toEqual([`new words\n\n${CorrectionNote}`]);
    await r.holder.end("test end");
  });
});

describe("codex", () => {
  test("the ref is the turn; an interrupt leaves it in the record", async () => {
    const r = codexRig();
    await r.holder.start();
    await r.holder.send("one", "panel");
    r.fake.notify("turn/started", { threadId: "thr_1", turn: { id: "turn_1" } });
    r.fake.notify("turn/completed", { threadId: "thr_1", turn: { id: "turn_1", status: "interrupted" } });
    await until(() => r.record().edit != null);
    expect(r.record().edit).toEqual({ turn: 1, ref: "turn_1" });
    await r.holder.end("test end");
  });

  test("it drops the turn after the resume", async () => {
    const r = codexRig({}, edited());
    await r.holder.start();
    expect(r.fake.calls("thread/revert")).toEqual([{ threadId: "thr", beforeTurnId: "ref-old" }]);
    const order = r.fake.seen.map((s) => s.method).filter((m) => /^(thread|turn)\//.test(m));
    expect(order).toEqual(["thread/resume", "thread/revert", "turn/start"]);
    expect(starts(r)[0]).toMatchObject({ rewound: true });
    await r.holder.end("test end");
  });

  test.each([
    ["turn not found: ref-old", true],
    ["unknown variant `thread/revert`", false],
  ])("the answer “%s”: removed is %p", async (error, rewound) => {
    const r = codexRig({}, edited());
    r.fake.on("thread/revert", () => {
      throw new Error(error);
    });
    await r.holder.start();
    expect(starts(r)[0]).toMatchObject({ replaces: 4, rewound });
    const [{ input }] = r.fake.calls("turn/start") as { input: { text: string }[] }[];
    expect(input[0].text).toBe(`new words\n\n${rewound ? "for the agent" : CorrectionNote}`);
    await r.holder.end("test end");
  });
});

describe("opencode 1", () => {
  const text = (id: string, message: string, words: string) => ({ id, messageID: message, type: "text", text: words, time: { start: 1, end: 2 } });
  const reply = (id: string, words: string, completed: number) => ({ info: { id, role: "assistant", time: { created: 1, completed } }, parts: [text(`p-${id}`, id, words)] });
  const ask = (id: string, created = 1) => ({ info: { id, role: "user", time: { created } }, parts: [text(`p-${id}`, id, "words")] });

  /** The session `thr` with an earlier turn and the stopped one, and its fork before the stopped one. */
  function forked(record: Partial<SessionRecord> = edited()): Rig {
    const r = rig(1, {}, record);
    rigs.push(r);
    r.fake.on("GET", "/session/thr/message", () => [ask("u1"), reply("a1", "earlier", 5), ask("ref-old"), reply("a2", "stopped", 9)]);
    r.fake.on("POST", "/session/thr/fork", () => ({ id: "fork" }));
    r.fake.on("GET", "/session/fork/message", () => copies);
    return r;
  }
  const copies = [ask("c1"), reply("c2", "earlier", 5)];
  async function open(r: Rig): Promise<void> {
    const stream = r.fake.nextStream();
    await r.holder.start();
    await stream;
  }
  async function reconnect(r: Rig): Promise<void> {
    const stream = r.fake.nextStream();
    r.fake.drop();
    await stream;
    await Bun.sleep(100);
  }
  const texts = (r: Rig) => r.lines().filter((l) => l.kind === "text").map((l) => l.text);

  test("the ref is the message that opencode made for the text, not an older one", async () => {
    const r = rig(1);
    rigs.push(r);
    await open(r);
    await r.holder.send("one", "panel");
    for (const info of [ask("old").info, ask("mine", Date.now()).info, ask("next", Date.now()).info]) {
      r.fake.push({ type: "message.updated", properties: { sessionID: "ses_new", info } });
    }
    r.fake.push({ type: "session.error", properties: { sessionID: "ses_new", error: { name: "MessageAbortedError" } } });
    await until(() => r.record().edit != null);
    expect(r.record().edit).toEqual({ turn: 1, ref: "mine" });
  });

  test("the session goes on in a fork, whose copies are never logged, also by the next holder", async () => {
    const r = forked();
    await open(r);
    expect(r.fake.calls("POST", "/session/thr/fork")[0].body).toEqual({ messageID: "ref-old" });
    expect(r.fake.calls("POST", "/session/fork/prompt_async")).toHaveLength(1);
    expect(r.record()).toMatchObject({ thread_id: "fork", adapter_state: { copied: "c2" } });

    await reconnect(r);
    expect(texts(r)).toEqual([]);
    expect(kinds(r.lines())).not.toContain("turn_end"); // the end of a copied message is not the end of this turn

    // the next holder knows the fork from the record, and catches up on the new turn
    await r.holder.end("the next one");
    r.holder = new Holder(r.store, r.holder.deps);
    await open(r);
    await r.holder.send("go on", "panel");
    r.fake.on("GET", "/session/fork/message", () => [...copies, ask("n1", Date.now()), reply("n2", "new answer", Date.now() + 1000)]);
    await reconnect(r);
    await until(() => texts(r).length > 0);
    expect(texts(r)).toEqual(["new answer"]);
    r.fake.push({ type: "message.part.updated", properties: { sessionID: "fork", part: { sessionID: "fork", ...copies[1].parts[0] } } });
    await Bun.sleep(50);
    expect(texts(r)).toEqual(["new answer"]);
  });

  test("a fork that fails leaves the session as it is", async () => {
    const r = forked();
    r.fake.on("POST", "/session/thr/fork", () => new Response("no", { status: 500 }));
    await open(r);
    expect(r.record().thread_id).toBe("thr");
    const [{ body }] = r.fake.calls("POST", "/session/thr/prompt_async");
    expect(body).toMatchObject({ parts: [{ text: `new words\n\n${CorrectionNote}` }] });
  });

  test("a message that is not there any more was removed already", async () => {
    const r = forked(edited({ edits: { turn: 4, ref: "gone" } }));
    await open(r);
    expect(r.fake.calls("POST", "/session/thr/fork")).toEqual([]);
    expect(starts(r)[0]).toMatchObject({ rewound: true });
  });
});
