import { describe, expect, test } from "bun:test";
import { readFileSync } from "node:fs";
import { Holder } from "../src/holder";
import type { PendingMessage, SessionRecord } from "../src/record";
import { kinds, until } from "./fake";
import { type CodexRig, codexRig, fakeServer } from "./fakeCodex";

const message = (id: string, text: string, source = "queue"): PendingMessage => ({ id, text, source });
const claim = (id: string) => ({ id, pid: process.pid, at: new Date().toISOString() });
const raw = (r: CodexRig) => readFileSync(r.store.path, "utf8");
const never = () => new Promise(() => {});
const textOf = (params: Record<string, unknown>) => (params.input as { text: string }[])[0].text;

/** A session as the service leaves it for a new holder, and the holder with that claim. */
function claimed(pending: PendingMessage[], record: Partial<SessionRecord> = {}, id = "s1"): CodexRig {
  const r = codexRig({}, { status: "running", starting: claim("s1"), pending, ...record });
  r.holder = new Holder(r.store, r.holder.deps, id);
  return r;
}

/** The next holder of the session, with a claim and a server of its own. */
async function next(r: CodexRig) {
  await r.store.update((x) => {
    x.starting = claim("s2");
    x.status = "running";
  });
  const { fake, server } = fakeServer();
  const holder = new Holder(r.store, { ...r.holder.deps, startServer: async () => server }, "s2");
  await holder.start();
  return { fake, holder };
}

describe("the claim of a start", () => {
  test("a holder of another claim ends without a turn and without a change", async () => {
    const r = claimed([message("a", "go")], {}, "older");
    const before = raw(r);
    await r.holder.start();
    expect(r.exits).toEqual([0]);
    expect(r.killed.value).toBe(true);
    expect(r.fake.calls("turn/start")).toHaveLength(0);
    expect(raw(r)).toBe(before);
    expect(r.lines()).toEqual([]);
  });

  test("a session that was stopped during the start stays as it is", async () => {
    const r = claimed([message("a", "go")]);
    r.fake.on("thread/start", async () => {
      await r.store.update((x) => {
        x.status = "stopped";
        x.starting = null;
        x.pending = [];
      });
      return { thread: { id: "thr_1" } };
    });
    await r.holder.start();
    expect(r.exits).toEqual([0]);
    expect(r.killed.value).toBe(true);
    expect(r.fake.calls("turn/start")).toHaveLength(0);
    expect(r.record()).toMatchObject({ status: "stopped", thread_id: null, starting: null, pending: [] });
    expect(r.record().holder).toBeUndefined();
  });

  test("a start that fails after its claim was replaced does not fail the session", async () => {
    const r = claimed([message("a", "go")], {}, "older");
    const before = raw(r);
    r.fake.on("thread/start", () => {
      throw new Error("no quota");
    });
    await r.holder.start();
    expect(r.exits).toEqual([1]);
    expect(r.killed.value).toBe(true);
    expect(raw(r)).toBe(before);
    expect(r.lines()).toEqual([]);
  });

  test("a claim replaced during the first send is not taken back", async () => {
    const r = claimed([message("a", "go")]);
    r.fake.on("turn/start", async () => {
      await r.store.update((x) => {
        x.starting = claim("other");
      });
      return { turn: { id: "turn_1" } };
    });
    await r.holder.start();
    expect(r.exits).toEqual([0]);
    expect(r.killed.value).toBe(true);
    expect(r.record()).toMatchObject({ starting: { id: "other" }, pending: [{ id: "a" }] });
    expect(r.record().holder).toBeUndefined();
  });

  test("a start that fails keeps the messages and clears the claim", async () => {
    const r = claimed([message("a", "go")]);
    r.fake.on("thread/start", () => {
      throw new Error("no quota");
    });
    await r.holder.start();
    expect(r.exits).toEqual([1]);
    expect(r.record()).toMatchObject({ status: "failed", starting: null, holder: null, pending: [message("a", "go")] });
    expect(r.record().error).toContain("no quota");
    expect(r.lines()).toMatchObject([{ kind: "system", code: "holder_error" }]);
  });

  test("a session without a message opens idle", async () => {
    const r = claimed([]);
    await r.holder.start();
    expect(r.record()).toMatchObject({ status: "idle", starting: null, thread_id: "thr_1", holder: { pid: process.pid } });
    await r.holder.end("test");
  });
});

describe("the messages of a start", () => {
  test("those before and during the first send arrive once and in order; the channel is published after the last", async () => {
    const r = claimed([message("a", "one", "panel"), message("b", "two")]);
    const holders: unknown[] = [];
    r.fake.on("turn/start", async () => {
      await r.store.update((x) => {
        x.pending?.push(message("c", "three"));
      });
      holders.push(r.record().holder);
      return { turn: { id: "turn_1" } };
    });
    r.fake.on("turn/steer", async () => {
      holders.push(r.record().holder);
      return {};
    });
    await r.holder.start();
    expect(r.fake.calls("turn/start").map(textOf)).toEqual(["one\n\ntwo"]);
    expect(r.fake.calls("turn/steer").map(textOf)).toEqual(["three"]);
    expect(holders).toEqual([undefined, undefined]);
    expect(r.record()).toMatchObject({ status: "running", starting: null, pending: [], holder: { pid: process.pid } });
    expect(r.lines().filter((l) => l.kind === "user").map((l) => [l.text, l.source, l.messages])).toEqual([
      ["one\n\ntwo", "panel", ["a", "b"]],
      ["three", "queue", ["c"]],
    ]);
    await r.holder.end("test");
  });

  test("a failed first send fails the session, stops the server and leaves the message to the next holder", async () => {
    const r = claimed([message("a", "go")]);
    r.fake.on("turn/start", () => {
      throw new Error("overloaded");
    });
    await r.holder.start();
    expect(r.exits).toEqual([1]);
    expect(r.killed.value).toBe(true);
    expect(r.record()).toMatchObject({ status: "failed", starting: null, holder: null, pending: [message("a", "go")] });
    expect(r.record().error).toContain("could not send the prompt: codex-cli 0.179.0: turn/start: overloaded");
    expect(kinds(r.lines())).toEqual(["turn_start", "user", "turn_end", "system"]);

    const second = await next(r);
    expect(second.fake.calls("turn/start").map(textOf)).toEqual(["go"]);
    expect(r.record()).toMatchObject({ status: "running", pending: [], error: null });
    await second.holder.end("test");
  });

  test("a message that fails after an accepted one is kept, the accepted one is not sent again", async () => {
    const r = claimed([message("a", "one")]);
    r.fake.on("turn/start", async () => {
      await r.store.update((x) => {
        x.pending?.push(message("b", "two"));
      });
      return { turn: { id: "turn_1" } };
    });
    r.fake.on("turn/steer", () => {
      r.fake.on("turn/start", () => {
        throw new Error("overloaded");
      });
      throw new Error("no active turn");
    });
    await r.holder.start();
    expect(r.exits).toEqual([1]);
    expect(r.record()).toMatchObject({ status: "failed", holder: null, pending: [message("b", "two")] });
  });

  test("the message is in the record until the agent accepts it, so a crash leaves it to the next holder", async () => {
    const r = claimed([message("a", "go")]);
    r.fake.on("turn/start", never);
    void r.holder.start();
    await until(() => r.fake.calls("turn/start").length === 1 && r.record().status === "running");
    await Bun.sleep(50);
    expect(r.record()).toMatchObject({ starting: { id: "s1" }, pending: [message("a", "go")], thread_id: "thr_1" });
    expect(r.record().holder).toBeUndefined();

    const second = await next(r);
    expect(second.fake.calls("turn/start").map(textOf)).toEqual(["go"]);
    expect(r.record().pending).toEqual([]);
    await second.holder.end("test");
  });

  test("a server that exits during the first send leaves the message too", async () => {
    const r = claimed([message("a", "go")]);
    r.fake.on("turn/start", never);
    const start = r.holder.start();
    await until(() => r.fake.calls("turn/start").length === 1);
    r.serverExit(3, "panic");
    await start;
    await until(() => r.exits.length > 0);
    expect(r.record()).toMatchObject({ status: "failed", starting: null, holder: null, pending: [message("a", "go")] });
    expect(r.record().error).toContain("panic");
  });
});
