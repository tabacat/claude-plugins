import { afterEach, describe, expect, test } from "bun:test";
import { DefaultRequestTimeouts, Http, type RequestTimeouts } from "../src/adapter";
import { Codex } from "../src/codex";
import { Opencode1 } from "../src/opencode1";
import { Opencode2 } from "../src/opencode2";
import type { SessionRecord } from "../src/record";
import { type Rig, rig, started } from "./fake";
import { codexRig } from "./fakeCodex";

const never = () => new Promise(() => {});
const S = "ses_new";
const Second = 100; // a short limit: the error names it as 0.1 s

const stops: (() => void)[] = [];
afterEach(() => {
  for (const stop of stops.splice(0)) {
    stop();
  }
});

function codex(limits: Partial<RequestTimeouts>, record: Partial<SessionRecord> = {}) {
  const r = codexRig({}, record);
  r.holder.deps.adapter = (l, s) => new Codex(l, s, { ...DefaultRequestTimeouts, ...limits });
  return r;
}

function opencode(major: 1 | 2, limits: Partial<RequestTimeouts>, record: Partial<SessionRecord> = {}): Rig {
  const r = rig(major, {}, record);
  const timeouts = { ...DefaultRequestTimeouts, ...limits };
  r.holder.deps.adapter = (l, s) => (major === 1 ? new Opencode1(l, s, timeouts) : new Opencode2(l, s, timeouts));
  stops.push(() => r.fake.stop());
  return r;
}

describe("a codex server that does not answer", () => {
  test.each([
    ["initialize", { handshake: Second }, null],
    ["thread/start", { open: Second }, null],
    ["thread/resume", { open: Second }, "thr_old"],
  ] as [string, Partial<RequestTimeouts>, string | null][])("%s fails the session", async (method, limits, thread) => {
    const r = codex(limits, { thread_id: thread });
    r.fake.on(method, never);
    await r.holder.start();
    expect(r.exits).toEqual([1]);
    expect(r.killed.value).toBe(true);
    expect(r.record().status).toBe("failed");
    expect(r.record().error).toContain(`${method}: no answer in 0.1 s`);
  });

  test("turn/start fails the session and keeps the message", async () => {
    const r = codex({ accept: Second }, { pending: [{ id: "a", text: "go", source: "queue" }] });
    r.fake.on("turn/start", never);
    await r.holder.start();
    expect(r.killed.value).toBe(true);
    expect(r.record()).toMatchObject({ status: "failed", pending: [{ id: "a" }] });
    expect(r.record().error).toContain("turn/start: no answer in 0.1 s");
  });

  test("turn/steer is an error of the message, not a second turn", async () => {
    const r = codex({ accept: Second }, { pending_prompt: "go" });
    r.fake.on("turn/steer", never);
    await r.holder.start();
    await expect(r.holder.send("more", "queue")).rejects.toThrow("turn/steer: no answer in 0.1 s");
    expect(r.fake.calls("turn/start")).toHaveLength(1);
    await r.holder.end("test");
  });
});

describe("an opencode server that does not answer", () => {
  test.each([
    [1, "POST", "/session", null],
    [1, "GET", "/session/ses_old", "ses_old"],
    [2, "POST", "/api/session", null],
    [2, "GET", "/api/session/ses_old", "ses_old"],
    [2, "POST", "/api/session/ses_old/model", "ses_old"],
  ] as [1 | 2, string, string, string | null][])("%d.x: %s %s fails the session", async (major, method, path, thread) => {
    const r = opencode(major, { open: Second }, { thread_id: thread });
    r.fake.on(method, path, never);
    await r.holder.start();
    expect(r.exits).toEqual([1]);
    expect(r.killed.value).toBe(true);
    expect(r.record().status).toBe("failed");
    expect(r.record().error).toContain(`${method} ${path}`);
    expect(r.record().error).toContain("no answer in 0.1 s");
  });

  test.each([
    [1, `/session/${S}/prompt_async`],
    [2, `/api/session/${S}/prompt`],
  ] as [1 | 2, string][])("%d.x: the prompt fails the session and stays in the record", async (major, path) => {
    const r = opencode(major, { accept: Second }, { pending: [{ id: "a", text: "go", source: "queue" }] });
    r.fake.on("POST", path, never);
    await r.holder.start();
    expect(r.killed.value).toBe(true);
    expect(r.record()).toMatchObject({ status: "failed", pending: [{ id: "a" }] });
    expect(r.record().error).toContain("no answer in 0.1 s");
  });

  test("1.x: a compaction has a longer limit than the other calls", async () => {
    const r = opencode(1, { call: Second, compact: 5000 });
    r.fake.on("POST", `/session/${S}/summarize`, async () => {
      await Bun.sleep(3 * Second);
      return true;
    });
    await started(r);
    expect(await r.holder["need"]().compact?.()).toEqual({});
    r.fake.on("POST", `/session/${S}/abort`, never);
    await expect(r.holder["need"]().interrupt()).rejects.toThrow("no answer in 0.1 s");
    await r.holder.end("test");
  });
});

describe("the event stream", () => {
  test("a server that does not open it is an error", async () => {
    const server = Bun.serve({ port: 0, hostname: "127.0.0.1", fetch: () => new Promise<Response>(() => {}) });
    stops.push(() => server.stop(true));
    const http = new Http(`http://127.0.0.1:${server.port}`, null, Second);
    await expect(http.stream("/event", () => {}, () => {}, new AbortController().signal)).rejects.toThrow("GET /event: no answer in 0.1 s");
  });

  test("an open stream may be silent for longer than a call", async () => {
    const r = opencode(2, { call: Second });
    await started(r);
    await Bun.sleep(5 * Second);
    expect(r.fake.streamCount).toBe(1);
    r.fake.push({ type: "session.execution.started", data: { sessionID: S } });
    await Bun.sleep(Second);
    expect(r.holder.status).toBe("running");
    await r.holder.end("test");
  });
});
