// A fake `agy --input-format stream-json --output-format stream-json`: prints `init`, answers each stdin message with
// step_update events and a `result`, and ends when stdin closes. It appends what it got to FAKE_AGY_LOG (one JSON line
// per start, message and end), so that tests check the argv and the stdin lines.
//
// The message text picks the behaviour:
//   hang   - prints nothing more (an agy that hangs)
//   fail   - a result with status ERROR
//   crash  - exits with code 3 in the middle of the turn
//   slow   - waits 300 ms before its result
//   deny   - prints a soft-deny notice to stderr, then answers
//   late   - a tool of a step whose text was already closed by the next step
//   nousage - a result without usage
//   other  - reasoning, a tool call and a text answer
import { appendFileSync } from "node:fs";

const log = process.env.FAKE_AGY_LOG ?? "";
const note = (entry: Record<string, unknown>) => {
  if (log) {
    appendFileSync(log, `${JSON.stringify({ pid: process.pid, ...entry })}\n`);
  }
};
const out = (event: Record<string, unknown>) => process.stdout.write(`${JSON.stringify(event)}\n`);

const argv = process.argv.slice(2);
const at = argv.indexOf("--conversation");
const conversation = at >= 0 ? argv[at + 1] : "conv-new";
const base = Number(process.env.FAKE_AGY_BASE ?? 0);
let count = 0;

note({ event: "start", argv });
out({ type: "init", conversation_id: conversation, model: "fake" });

const step = (index: number, fields: Record<string, unknown>) =>
  out({ type: "step_update", conversation_id: conversation, step_index: index, ...fields });

async function answer(text: string): Promise<void> {
  count += 1;
  const n = base + count;
  const usage = {
    input_tokens: 100 * n,
    output_tokens: 10 * n,
    thinking_tokens: 5 * n,
    cache_read_tokens: 50 * n,
    total_tokens: 165 * n,
  };
  if (text === "hang") {
    step(0, { state: "ACTIVE", step_type: "PLANNER_RESPONSE", text_delta: "" });
    return;
  }
  if (text === "crash") {
    step(0, { state: "ACTIVE", step_type: "PLANNER_RESPONSE", text_delta: "start" });
    process.stderr.write("fatal: the model connection broke\n");
    setTimeout(() => process.exit(3), 20);
    return;
  }
  if (text === "late") {
    // the text of step 0 is closed by step 1, then a tool of step 0 comes
    step(0, { state: "ACTIVE", step_type: "PLANNER_RESPONSE", text_delta: "Looking" });
    step(1, { state: "ACTIVE", step_type: "PLANNER_RESPONSE", text_delta: "Done" });
    step(0, { state: "DONE", step_type: "TOOL_CALL", tool_info: { name: "list_dir", parameters: {}, output: "a.txt" } });
    out({ type: "result", conversation_id: conversation, status: "SUCCESS", usage });
    return;
  }
  if (text === "nousage") {
    step(0, { state: "DONE", step_type: "PLANNER_RESPONSE", text_delta: "no tokens" });
    count -= 1; // agy reported nothing: its total stays
    out({ type: "result", conversation_id: conversation, status: "SUCCESS" });
    return;
  }
  if (text === "fail") {
    out({ type: "result", conversation_id: conversation, status: "ERROR", usage, error: { message: "quota exceeded" } });
    return;
  }
  if (text === "deny") {
    process.stderr.write("Tool run_command was soft-denied by the permission policy\n");
  }
  step(0, { state: "ACTIVE", step_type: "THINKING", text_delta: "Let me " });
  step(0, { state: "DONE", step_type: "THINKING", text_delta: "think." });
  step(1, {
    state: "ACTIVE",
    step_type: "TOOL_CALL",
    tool_info: { name: "view_file", parameters: { AbsolutePath: "/w/a.txt" } },
  });
  step(1, {
    state: "DONE",
    step_type: "TOOL_CALL",
    tool_info: { name: "view_file", parameters: { AbsolutePath: "/w/a.txt" }, output: "hello" },
  });
  step(2, { state: "ACTIVE", step_type: "PLANNER_RESPONSE", text_delta: `Echo: ` });
  step(2, { state: "ACTIVE", step_type: "PLANNER_RESPONSE", text_delta: text });
  step(2, { state: "DONE", step_type: "PLANNER_RESPONSE", text_delta: "" });
  if (text === "slow") {
    await Bun.sleep(300);
  }
  out({ type: "result", conversation_id: conversation, status: "SUCCESS", usage });
}

let buffer = "";
let chain: Promise<void> = Promise.resolve();
process.stdin.on("data", (chunk: Buffer) => {
  buffer += chunk.toString("utf8");
  let nl = buffer.indexOf("\n");
  while (nl >= 0) {
    const line = buffer.slice(0, nl).trim();
    buffer = buffer.slice(nl + 1);
    nl = buffer.indexOf("\n");
    if (!line) {
      continue;
    }
    note({ event: "stdin", line });
    const message = JSON.parse(line) as { event?: string; message?: { content?: string } };
    if (message.event !== "user") {
      process.stderr.write(`unknown input event ${message.event}\n`);
      process.exit(2);
    }
    const content = String(message.message?.content ?? "");
    chain = chain.then(() => answer(content));
  }
});
process.stdin.on("end", () => {
  void chain.then(() => {
    note({ event: "end" });
    process.exit(0);
  });
});
