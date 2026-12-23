import { afterEach, describe, expect, test } from "bun:test";
import { kinds, type Rig, rig, started, until } from "./fake";

const S = "ses_new";
const ev = (type: string, data: Record<string, unknown>) => ({ id: `evt_${type}`, type, data: { sessionID: S, ...data } });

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

describe("opencode 2", () => {
  test("creates the session with model and directory, records the thread and the channel", async () => {
    const r = make(2, { model: "prov/model-x", variant: "high", agent: "build" });
    await started(r);
    const create = r.fake.calls("POST", "/api/session")[0];
    expect(create.body).toEqual({
      location: { directory: r.home },
      model: { id: "model-x", providerID: "prov", variant: "high" },
      agent: "build",
    });
    const rec = r.record();
    expect(rec.thread_id).toBe(S);
    expect(rec.status).toBe("idle");
    expect(rec.holder?.pid).toBe(process.pid);
    expect(rec.holder?.protocol).toBe(1);
    expect(rec.server_pid).toBe(4242);
  });

  test("maps a turn into complete events and ends it on execution.succeeded", async () => {
    const r = make(2);
    await started(r);
    await r.holder.send("do it", "queue");
    expect(r.fake.calls("POST", `/api/session/${S}/prompt`)[0].body).toEqual({ text: "do it", delivery: "steer" });
    await until(() => r.record().status === "running");

    const m = "msg_a";
    r.fake.push(ev("session.execution.started", {}));
    r.fake.push(ev("session.reasoning.delta", { assistantMessageID: m, ordinal: 0, delta: "thin" }));
    r.fake.push(ev("session.reasoning.ended", { assistantMessageID: m, ordinal: 0, text: "thinking" }));
    r.fake.push(ev("session.tool.input.started", { assistantMessageID: m, id: "call_1", name: "shell" }));
    r.fake.push(ev("session.tool.called", { assistantMessageID: m, id: "call_1", input: { command: "echo hi" } }));
    r.fake.push(
      ev("session.tool.success", {
        assistantMessageID: m,
        id: "call_1",
        content: [{ type: "text", text: "hi\n" }],
        metadata: { exit: 0 },
      }),
    );
    r.fake.push(ev("session.text.ended", { assistantMessageID: m, ordinal: 0, text: "done" }));
    r.fake.push(
      ev("session.step.ended", {
        assistantMessageID: m,
        finish: "stop",
        tokens: { input: 100, output: 10, reasoning: 5, cache: { read: 50, write: 0 } },
        cost: 0.01,
      }),
    );
    r.fake.push(ev("session.execution.succeeded", {}));
    await until(() => kinds(r.lines()).includes("turn_end"));

    const lines = r.lines();
    expect(kinds(lines)).toEqual(["turn_start", "user", "reasoning", "tool", "tool", "text", "usage", "turn_end"]);
    expect(lines.map((l) => l.seq)).toEqual([1, 2, 3, 4, 5, 6, 7, 8]);
    expect(lines.every((l) => l.v === 1 && l.turn === 1 && typeof l.at === "string")).toBe(true);
    expect(lines[1]).toMatchObject({ text: "do it", source: "queue" });
    expect(lines[3]).toMatchObject({ id: "call_1", name: "shell", title: "echo hi", status: "running" });
    expect(lines[4]).toMatchObject({ id: "call_1", status: "done", output: "hi\n", input: { command: "echo hi" } });
    expect(lines[5]).toMatchObject({ id: `${m}:t0`, text: "done" });
    expect(lines[6]).toMatchObject({ input: 150, output: 10, reasoning: 5, cache_read: 50, cost: 0.01, context: 150 });
    expect(lines[7]).toMatchObject({ reason: "stop" });
    await until(() => r.record().status === "idle");
  });

  test("a failed execution fails the session with the error", async () => {
    const r = make(2);
    await started(r);
    await r.holder.send("go", "queue");
    r.fake.push(ev("session.execution.failed", { error: { message: "model overloaded" } }));
    await until(() => r.record().status === "failed");
    expect(r.record().error).toBe("model overloaded");
    expect(r.lines().at(-1)).toMatchObject({ kind: "turn_end", reason: "error", error: "model overloaded" });
  });

  test("a permission makes the session wait; the answer goes back and the turn goes on", async () => {
    const r = make(2);
    await started(r);
    await r.holder.send("go", "queue");
    r.fake.push(
      ev("permission.asked", { id: "per_1", action: "shell", resources: ["rm -rf x"], save: ["rm *"] }),
    );
    await until(() => r.record().status === "waiting");
    expect(r.record().waiting_for).toEqual({
      id: "per_1",
      kind: "permission",
      text: "shell: rm -rf x",
      options: ["once", "always", "reject"],
    });
    expect(r.lines().at(-1)).toMatchObject({ kind: "ask", id: "per_1", ask_kind: "permission" });

    const reply = await r.holder.command({ cmd: "answer", ask_id: "per_1", reply: "once" });
    expect(reply).toEqual({ ok: true });
    expect(r.fake.calls("POST", `/api/session/${S}/permission/per_1/reply`)[0].body).toEqual({ decision: "once" });
    await until(() => r.record().status === "running");
    expect(r.record().waiting_for).toBeNull();
    // the server's own echo of the reply is not logged twice
    r.fake.push(ev("permission.replied", { requestID: "per_1", reply: "once" }));
    await Bun.sleep(50);
    expect(r.lines().filter((l) => l.kind === "answer")).toHaveLength(1);
  });

  test("a message while a permission waits rejects it with the text", async () => {
    const r = make(2);
    await started(r);
    await r.holder.send("go", "queue");
    r.fake.push(ev("permission.asked", { id: "per_2", action: "edit", resources: ["a.txt"] }));
    await until(() => r.record().status === "waiting");
    await r.holder.send("no, edit b.txt instead", "panel");
    expect(r.fake.calls("POST", `/api/session/${S}/permission/per_2/reply`)[0].body).toEqual({
      decision: "reject",
      message: "no, edit b.txt instead",
    });
    expect(r.fake.calls("POST", `/api/session/${S}/prompt`)).toHaveLength(1);
  });

  test("a question form: the panel answers with a label; a message answers with a custom text", async () => {
    const r = make(2);
    await started(r);
    await r.holder.send("go", "queue");
    const form = {
      id: "frm_1",
      sessionID: S,
      title: "Questions",
      metadata: { kind: "question" },
      fields: [
        {
          key: "q0",
          title: "Color",
          description: "Which color?",
          type: "string",
          options: [
            { value: "Red", label: "Red", description: "warm" },
            { value: "Blue", label: "Blue" },
          ],
          custom: true,
        },
      ],
    };
    r.fake.push({ type: "form.created", data: { form } });
    await until(() => r.record().status === "waiting");
    expect(r.record().waiting_for).toEqual({ id: "frm_1", kind: "question", text: "Which color?", options: ["Red", "Blue"] });
    const ask = r.lines().at(-1);
    expect(ask).toMatchObject({ kind: "ask", ask_kind: "question", options: ["Red", "Blue"] });
    expect((ask?.questions as unknown[])[0]).toMatchObject({ key: "q0", header: "Color", multiple: false, descriptions: ["warm", ""] });

    await r.holder.command({ cmd: "answer", ask_id: "frm_1", reply: ["Blue"] });
    expect(r.fake.calls("POST", `/api/session/${S}/form/frm_1/reply`)[0].body).toEqual({ answer: { q0: "Blue" } });

    r.fake.push({ type: "form.created", data: { form: { ...form, id: "frm_2" } } });
    await until(() => r.record().waiting_for?.id === "frm_2");
    await r.holder.send("green", "panel");
    expect(r.fake.calls("POST", `/api/session/${S}/form/frm_2/reply`)[0].body).toEqual({ answer: { q0: "green" } });
    const last = r.lines().slice(-2);
    expect(last[0]).toMatchObject({ kind: "user", text: "green", source: "answer" });
    expect(last[1]).toMatchObject({ kind: "answer", ask_id: "frm_2", text: "green" });
  });

  test("a message to a running turn steers it without a new turn", async () => {
    const r = make(2);
    await started(r);
    await r.holder.send("first", "queue");
    r.fake.push(ev("session.execution.started", {}));
    await r.holder.send("also this", "queue");
    const prompts = r.fake.calls("POST", `/api/session/${S}/prompt`);
    expect(prompts.map((p) => p.body)).toEqual([
      { text: "first", delivery: "steer" },
      { text: "also this", delivery: "steer" },
    ]);
    expect(kinds(r.lines()).filter((k) => k === "turn_start")).toHaveLength(1);
  });

  test("interrupt ends the turn as interrupted and the session stays usable", async () => {
    const r = make(2);
    await started(r);
    await r.holder.send("go", "queue");
    await r.holder.command({ cmd: "interrupt" });
    expect(r.fake.calls("POST", `/api/session/${S}/interrupt`)).toHaveLength(1);
    r.fake.push(ev("session.execution.interrupted", {}));
    await until(() => r.lines().some((l) => l.kind === "turn_end"));
    expect(r.lines().at(-1)).toMatchObject({ kind: "turn_end", reason: "interrupted" });
    await until(() => r.record().status === "idle");
    await r.holder.send("next", "panel");
    expect(r.lines().filter((l) => l.kind === "turn_start").map((l) => l.turn)).toEqual([1, 2]);
  });

  test("after a stream drop it re-reads the messages and logs only the parts it did not have", async () => {
    const r = make(2);
    await started(r);
    await r.holder.send("go", "queue");
    r.fake.push(ev("session.text.ended", { assistantMessageID: "msg_1", ordinal: 0, text: "first" }));
    await until(() => r.lines().some((l) => l.kind === "text"));
    r.fake.on("GET", `/api/session/${S}/message`, () => ({
      data: [
        { id: "msg_idle", type: "idle", outcome: "succeeded", time: { created: Date.now() + 1000 } },
        {
          id: "msg_1",
          type: "assistant",
          time: { created: 1, completed: 2 },
          content: [
            { type: "text", text: "first" },
            { type: "tool", id: "call_9", name: "read", state: { status: "completed", input: { filePath: "a.ts" }, content: [{ type: "text", text: "x" }] } },
            { type: "text", text: "second" },
          ],
          tokens: { input: 1, output: 2, reasoning: 0, cache: { read: 0, write: 0 } },
          cost: 0,
        },
        { id: "msg_u", type: "user", text: "go", time: { created: 0 } },
      ],
    }));
    const reopened = r.fake.nextStream();
    r.fake.drop();
    await reopened;
    await until(() => r.lines().some((l) => l.kind === "turn_end"));
    const lines = r.lines();
    expect(lines.filter((l) => l.kind === "text").map((l) => l.text)).toEqual(["first", "second"]);
    expect(lines.filter((l) => l.kind === "tool")).toHaveLength(1);
    expect(lines.filter((l) => l.kind === "user")).toHaveLength(1);
  });

  test("events of other sessions are ignored", async () => {
    const r = make(2);
    await started(r);
    await r.holder.send("go", "queue");
    r.fake.push({ type: "session.text.ended", data: { sessionID: "ses_other", assistantMessageID: "m", ordinal: 0, text: "x" } });
    r.fake.push({ type: "session.execution.succeeded", data: { sessionID: "ses_other" } });
    await Bun.sleep(80);
    expect(kinds(r.lines())).toEqual(["turn_start", "user"]);
  });

  test("an existing thread is opened, not created, and the pending prompt is sent and cleared", async () => {
    const r = make(2, {}, { thread_id: "ses_old", pending_prompt: "continue please", pending_source: "panel" });
    r.fake.on("GET", "/api/session/ses_old", () => ({ data: { id: "ses_old" } }));
    await started(r);
    expect(r.fake.calls("POST", "/api/session")).toHaveLength(0);
    expect(r.fake.calls("POST", "/api/session/ses_old/prompt")[0].body).toEqual({
      text: "continue please",
      delivery: "steer",
    });
    await until(() => r.record().pending_prompt === null);
    expect(r.lines().find((l) => l.kind === "user")).toMatchObject({ source: "panel" });
  });

  test("an existing thread moves to the model, the variant and the agent of the launch before the prompt", async () => {
    const r = make(
      2,
      { model: "prov/model-y", variant: "high", agent: "aiflow-reviewer" },
      { thread_id: "ses_old", pending_prompt: "round 2", pending_source: "queue" },
    );
    r.fake.on("GET", "/api/session/ses_old", () => ({
      data: { id: "ses_old", agent: "build", model: { id: "model-y", providerID: "prov", variant: "low" } },
    }));
    await started(r);
    expect(r.fake.calls("POST", "/api/session/ses_old/agent").map((c) => c.body)).toEqual([{ agent: "aiflow-reviewer" }]);
    expect(r.fake.calls("POST", "/api/session/ses_old/model").map((c) => c.body)).toEqual([
      { model: { id: "model-y", providerID: "prov", variant: "high" } },
    ]);
    const posts = r.fake.seen.filter((s) => s.method === "POST").map((s) => s.path.split("/").at(-1));
    expect(posts).toEqual(["agent", "model", "prompt"]);
  });

  test("an existing thread that already has the model and the agent of the launch is left as it is", async () => {
    const r = make(2, { model: "prov/model-x", agent: "build" }, { thread_id: "ses_old" });
    r.fake.on("GET", "/api/session/ses_old", () => ({
      data: { id: "ses_old", agent: "build", model: { id: "model-x", providerID: "prov" } },
    }));
    await started(r);
    expect(r.fake.seen.filter((s) => s.method === "POST")).toEqual([]);
  });

  test("an idle holder closes itself and keeps the session for the next turn", async () => {
    const r = make(2, { idle_minutes: 0.002 });
    await started(r);
    await until(() => r.exits.length > 0);
    expect(r.exits).toEqual([0]);
    expect(r.killed.value).toBe(true);
    const rec = r.record();
    expect(rec.status).toBe("idle");
    expect(rec.holder).toBeNull();
    expect(rec.thread_id).toBe(S);
    expect(typeof rec.ended_at).toBe("string");
  });

  test("the server's exit during a turn fails the session with its output", async () => {
    const r = make(2);
    await started(r);
    await r.holder.send("go", "queue");
    r.serverExit(3, "panic: out of memory");
    await until(() => r.exits.length > 0);
    const rec = r.record();
    expect(rec.status).toBe("failed");
    expect(rec.error).toContain("panic: out of memory");
    expect(rec.holder).toBeNull();
  });

  test("a stopped record stays stopped when the holder ends", async () => {
    const r = make(2);
    await started(r);
    await r.store.update((x) => {
      x.status = "stopped";
    });
    await r.holder.end("closed");
    expect(r.record().status).toBe("stopped");
    current = null;
    r.fake.stop();
  });

  test("basic auth: the server refuses a request without the password", async () => {
    const r = make(2);
    const res = await fetch(`${r.fake.url}/api/session`, { method: "POST", body: "{}" });
    expect(res.status).toBe(401);
    await started(r); // the holder sends the password, so its calls pass
    expect(r.record().thread_id).toBe(S);
  });
});
