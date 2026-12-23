import { afterEach, expect, test } from "bun:test";
import { readFileSync } from "node:fs";
import { join } from "node:path";
import { InlinePrompt } from "../src/acp-cursor";
import { Withdrawn } from "../src/adapter";
import { type AcpRig, acpRig, type Turn } from "./fake-acp";
import { until } from "./fake";

const rigs: AcpRig[] = [];

afterEach(async () => {
  for (const r of rigs.splice(0)) {
    await r.holder.end("test");
  }
});

async function play(turn: Turn, prompt = "do it", launch = {}): Promise<AcpRig> {
  const r = acpRig({ dialect: "cursor", ...launch }, { pending_prompt: prompt });
  rigs.push(r);
  r.fake.turn = turn;
  await r.holder.start();
  return r;
}

const ended = (r: AcpRig) => until(() => r.of("turn_end").length === 1);
const waiting = (r: AcpRig) => until(() => r.record().status === "waiting");

const question = {
  toolCallId: "q1",
  title: "Database",
  questions: [
    { id: "db", prompt: "Which one?", options: [{ id: "pg", label: "Postgres" }, { id: "my", label: "MySQL" }], allowMultiple: false },
    { id: "orm", prompt: "An ORM?", options: [{ id: "y", label: "Yes" }, { id: "n", label: "No" }] },
  ],
};

test.each([
  [["MySQL", "No"], undefined, { outcome: "answered", answers: [{ questionId: "db", selectedOptionIds: ["my"] }, { questionId: "orm", selectedOptionIds: ["n"] }] }],
  [["Postgres"], undefined, { outcome: "answered", answers: [{ questionId: "db", selectedOptionIds: ["pg"] }] }],
  [[], "take SQLite", { outcome: "skipped", reason: "take SQLite" }],
  [["SQLite"], undefined, { outcome: "skipped", reason: "SQLite" }],
  [[], undefined, { outcome: "cancelled" }],
] as [string[], string | undefined, object][])("the question answer %j with the text %p", async (reply, text, outcome) => {
  let answer: unknown;
  const r = await play(async (agent) => {
    answer = (await agent.request("cursor/ask_question", question)).result;
    return "end_turn";
  });
  await waiting(r);
  const ask = r.of("ask")[0];
  expect(ask).toMatchObject({ ask_kind: "question", text: "Which one?\nAn ORM?", options: ["Postgres", "MySQL"] });
  expect(ask.questions).toMatchObject([
    { key: "db", text: "Which one?", options: ["Postgres", "MySQL"], multiple: false },
    { key: "orm", options: ["Yes", "No"] },
  ]);
  await r.holder.answer(String(ask.id), reply, text);
  await ended(r);
  expect(answer).toEqual({ outcome });
});

test("several choices of one question", async () => {
  let answer: unknown;
  const r = await play(async (agent) => {
    answer = (await agent.request("cursor/ask_question", { questions: [{ ...question.questions[0], allowMultiple: true }] })).result;
    return "end_turn";
  });
  await waiting(r);
  await r.holder.answer(String(r.of("ask")[0].id), ["Postgres", "MySQL"]);
  await ended(r);
  expect(answer).toEqual({ outcome: { outcome: "answered", answers: [{ questionId: "db", selectedOptionIds: ["pg", "my"] }] } });
});

test("a message of the queue skips the open and the queued question and reaches the agent", async () => {
  const answers: unknown[] = [];
  const r = await play(async (agent, prompt) => {
    if (prompt === "do it") {
      const asked = [agent.request("cursor/ask_question", question), agent.request("cursor/ask_question", question)];
      answers.push(...(await Promise.all(asked)).map((a) => a.result));
    }
    return "end_turn";
  });
  await waiting(r);

  await r.holder.send("the user amended the task", "queue");
  await until(() => r.fake.prompts().includes("the user amended the task"));
  const skipped = { outcome: { outcome: "skipped", reason: Withdrawn } };
  expect(answers).toEqual([skipped, skipped]);
  expect(r.of("ask")).toHaveLength(1);
  expect(r.of("answer")).toMatchObject([{ reply: "cancel" }]);
  expect(r.of("answer")[0].text).toBeUndefined();
  expect(r.of("user").map((u) => u.source)).not.toContain("answer");
});

test.each([
  ["once", undefined, { outcome: "accepted" }],
  ["always", undefined, { outcome: "accepted" }],
  ["reject", "split it", { outcome: "rejected", reason: "split it" }],
] as [string, string | undefined, object][])("a plan waits for the person: %s", async (reply, text, outcome) => {
  let answer: unknown;
  const r = await play(async (agent) => {
    answer = (
      await agent.request("cursor/create_plan", {
        toolCallId: "p1",
        name: "Cache",
        plan: "1. Add a cache",
        todos: [{ id: "a", content: "Add a cache", status: "pending" }],
      })
    ).result;
    return "end_turn";
  });
  await waiting(r);
  expect(r.of("plan")).toMatchObject([{ id: "plan", text: "1. Add a cache", entries: [{ content: "Add a cache", status: "pending" }] }]);
  expect(r.of("ask")[0]).toMatchObject({ ask_kind: "permission" });
  expect(r.of("ask")[0].text).toContain("1. Add a cache");
  await r.holder.answer(String(r.of("ask")[0].id), reply, text);
  await ended(r);
  expect(answer).toEqual({ outcome });
});

test("an interrupt answers the question that waits", async () => {
  let answer: unknown;
  const r = await play(async (agent) => {
    answer = (await agent.request("cursor/ask_question", question)).result;
    return "cancelled";
  });
  await waiting(r);
  await r.holder.interrupt();
  await ended(r);
  expect(answer).toEqual({ outcome: { outcome: "cancelled" } });
});

test("todos come as a request or a notification; merge changes only the listed ones", async () => {
  let answer: Record<string, unknown> = {};
  const r = await play(async (agent) => {
    answer = await agent.request("cursor/update_todos", {
      merge: false,
      todos: [
        { id: "a", content: "first", status: "in_progress" },
        { id: "b", content: "second", status: "pending" },
      ],
    });
    agent.notify("cursor/update_todos", { merge: true, todos: [{ id: "a", status: "completed" }, { id: "c", content: "third", status: "cancelled" }] });
    return "end_turn";
  });
  await ended(r);
  expect(answer.error).toBeUndefined();
  expect(r.of("ask")).toEqual([]);
  expect(r.of("plan").at(-1)?.entries).toEqual([
    { content: "first", status: "completed" },
    { content: "second", status: "pending" },
    { content: "third", status: "cancelled" },
  ]);
});

test("a long prompt goes through a file of the job folder; the rules line stays in the message", async () => {
  const long = "x".repeat(InlinePrompt + 1);
  const dir = join(acpRig().home, "job");
  const r = await play(() => "end_turn", long, { preface: "Rules: /r.md\n\n", prompt_dir: dir });
  await ended(r);
  const sent = r.fake.prompts()[0];
  expect(sent.startsWith("Rules: /r.md\n\nYour message is in the file ")).toBe(true);
  const path = /the file (.*\.md)\. Read/.exec(sent)?.[1] ?? "";
  expect(path.startsWith(dir)).toBe(true);
  expect(readFileSync(path, "utf8")).toBe(long);
  expect(r.of("user")[0].text).toBe(long);
});

test("the extensions of Cursor are unknown to another agent", async () => {
  let code = 0;
  const r = await play(
    async (agent) => {
      code = ((await agent.request("cursor/create_plan", { plan: "x" })).error as { code: number }).code;
      return "end_turn";
    },
    "do it",
    { dialect: "qwen" },
  );
  await ended(r);
  expect(code).toBe(-32601);
});
