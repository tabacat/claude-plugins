import { afterEach, describe, expect, test } from "bun:test";
import { kinds, type Rig, rig, started, until } from "./fake";

const S = "ses_new";
const ev = (type: string, properties: Record<string, unknown>) => ({ id: `e_${type}`, type, properties });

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

const part = (p: Record<string, unknown>) => ev("message.part.updated", { sessionID: S, part: { sessionID: S, ...p }, time: 1 });

describe("opencode 1", () => {
  test("sends prompts with model and agent and maps the parts of a turn", async () => {
    const r = make(1, { model: "prov/model-y", agent: "plan" });
    await started(r);
    await r.holder.send("do it", "queue");
    expect(r.fake.calls("POST", `/session/${S}/prompt_async`)[0].body).toEqual({
      parts: [{ type: "text", text: "do it" }],
      model: { providerID: "prov", modelID: "model-y" },
      agent: "plan",
    });

    r.fake.push(ev("session.status", { sessionID: S, status: { type: "busy" } }));
    r.fake.push(ev("message.updated", { sessionID: S, info: { id: "msg_u", sessionID: S, role: "user" } }));
    r.fake.push(part({ id: "p_u", messageID: "msg_u", type: "text", text: "do it", time: { start: 1, end: 2 } }));
    r.fake.push(ev("message.updated", { sessionID: S, info: { id: "msg_a", sessionID: S, role: "assistant" } }));
    r.fake.push(part({ id: "p_r", messageID: "msg_a", type: "reasoning", text: "hmm", time: { start: 1 } }));
    r.fake.push(part({ id: "p_r", messageID: "msg_a", type: "reasoning", text: "hmm, ok", time: { start: 1, end: 2 } }));
    r.fake.push(
      part({ id: "p_t", messageID: "msg_a", type: "tool", callID: "c1", tool: "edit", state: { status: "running", input: { filePath: "a.ts" }, title: "a.ts", time: { start: 1 } } }),
    );
    r.fake.push(
      part({
        id: "p_t",
        messageID: "msg_a",
        type: "tool",
        callID: "c1",
        tool: "edit",
        state: {
          status: "completed",
          input: { filePath: "a.ts" },
          output: "edited",
          title: "a.ts",
          metadata: { diff: "@@ -1 +1 @@", filediff: { file: "a.ts", additions: 1, deletions: 1 } },
          time: { start: 1, end: 2 },
        },
      }),
    );
    r.fake.push(part({ id: "p_x", messageID: "msg_a", type: "text", text: "all done", time: { start: 1, end: 3 } }));
    r.fake.push(
      part({ id: "p_s", messageID: "msg_a", type: "step-finish", reason: "stop", cost: 0.2, tokens: { input: 10, output: 3, reasoning: 1, cache: { read: 4, write: 2 } } }),
    );
    r.fake.push(ev("session.idle", { sessionID: S }));
    await until(() => kinds(r.lines()).includes("turn_end"));

    const lines = r.lines();
    expect(kinds(lines)).toEqual(["turn_start", "user", "reasoning", "tool", "tool", "text", "usage", "turn_end"]);
    expect(lines[2]).toMatchObject({ text: "hmm, ok" });
    expect(lines[4]).toMatchObject({
      status: "done",
      output: "edited",
      diff: [{ path: "a.ts", added: 1, removed: 1, patch: "@@ -1 +1 @@" }],
    });
    expect(lines[6]).toMatchObject({ input: 14, output: 3, cache_read: 4, cache_write: 2, cost: 0.2, context: 16 });
    expect(lines[7]).toMatchObject({ reason: "stop" });
    await until(() => r.record().status === "idle");
  });

  test("a question waits; labels go back as answers per question", async () => {
    const r = make(1);
    await started(r);
    await r.holder.send("go", "queue");
    r.fake.push(
      ev("question.asked", {
        id: "que_1",
        sessionID: S,
        questions: [{ question: "Which color?", header: "Color", options: [{ label: "Red", description: "warm" }, { label: "Blue", description: "" }] }],
      }),
    );
    await until(() => r.record().status === "waiting");
    expect(r.record().waiting_for).toEqual({ id: "que_1", kind: "question", text: "Which color?", options: ["Red", "Blue"] });
    expect(r.lines().at(-1)).toMatchObject({ kind: "ask", questions: [{ descriptions: ["warm", ""] }] });
    await r.holder.command({ cmd: "answer", ask_id: "que_1", reply: ["Blue"] });
    expect(r.fake.calls("POST", "/question/que_1/reply")[0].body).toEqual({ answers: [["Blue"]] });
    await until(() => r.record().status === "running");
  });

  test("a rejected question and a permission rejected by a message", async () => {
    const r = make(1);
    await started(r);
    await r.holder.send("go", "queue");
    r.fake.push(ev("question.asked", { id: "que_2", sessionID: S, questions: [{ question: "Q?", header: "Q", options: [] }] }));
    await until(() => r.record().status === "waiting");
    await r.holder.command({ cmd: "answer", ask_id: "que_2", reply: "reject" });
    expect(r.fake.calls("POST", "/question/que_2/reject")).toHaveLength(1);

    r.fake.push(ev("permission.asked", { id: "per_1", sessionID: S, permission: "bash", patterns: ["rm x"], metadata: {}, always: [] }));
    await until(() => r.record().waiting_for?.id === "per_1");
    expect(r.record().waiting_for?.text).toBe("bash: rm x");
    await r.holder.send("do not delete", "panel");
    expect(r.fake.calls("POST", "/permission/per_1/reply")[0].body).toEqual({ reply: "reject", message: "do not delete" });
  });

  test("a message to a busy session is queued in the same turn", async () => {
    const r = make(1);
    await started(r);
    await r.holder.send("first", "queue");
    r.fake.push(ev("session.status", { sessionID: S, status: { type: "busy" } }));
    await r.holder.send("second", "queue");
    expect(r.fake.calls("POST", `/session/${S}/prompt_async`)).toHaveLength(2);
    expect(kinds(r.lines()).filter((k) => k === "turn_start")).toHaveLength(1);
  });

  test("abort ends the turn as interrupted", async () => {
    const r = make(1);
    await started(r);
    await r.holder.send("go", "queue");
    await r.holder.interrupt();
    expect(r.fake.calls("POST", `/session/${S}/abort`)).toHaveLength(1);
    r.fake.push(ev("session.error", { sessionID: S, error: { name: "MessageAbortedError", data: { message: "aborted" } } }));
    r.fake.push(ev("session.idle", { sessionID: S }));
    await until(() => kinds(r.lines()).includes("turn_end"));
    expect(r.lines().filter((l) => l.kind === "turn_end")).toEqual([expect.objectContaining({ reason: "interrupted" })]);
  });

  test("a provider error fails the turn", async () => {
    const r = make(1);
    await started(r);
    await r.holder.send("go", "queue");
    r.fake.push(ev("session.error", { sessionID: S, error: { name: "APIError", data: { message: "rate limited", isRetryable: false } } }));
    await until(() => r.record().status === "failed");
    expect(r.record().error).toBe("rate limited");
  });

  test("after a stream drop it re-reads messages and the status", async () => {
    const r = make(1);
    await started(r);
    await r.holder.send("go", "queue");
    r.fake.on("GET", `/session/${S}/message`, () => [
      { info: { id: "msg_u", role: "user" }, parts: [{ id: "pu", messageID: "msg_u", type: "text", text: "go", time: { start: 1, end: 1 } }] },
      {
        info: { id: "msg_a", role: "assistant", time: { created: 1, completed: Date.now() + 1000 } },
        parts: [{ id: "pa", messageID: "msg_a", type: "text", text: "answer", time: { start: 1, end: 2 } }],
      },
    ]);
    r.fake.on("GET", "/session/status", () => ({}));
    const reopened = r.fake.nextStream();
    r.fake.drop();
    await reopened;
    await until(() => kinds(r.lines()).includes("turn_end"));
    expect(r.lines().filter((l) => l.kind === "text").map((l) => l.text)).toEqual(["answer"]);
  });
});
