import { randomBytes } from "node:crypto";
import { mkdirSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { type AcpDialect, type AcpHost, list, obj, str } from "./acp";
import type { PlanEntry, Question } from "./events";
import type { Launch } from "./record";

type Obj = Record<string, unknown>;

/** The longest prompt that goes to Cursor in the message; a longer one goes through a file. */
export const InlinePrompt = 6000;

const PlanStatuses = ["pending", "in_progress", "completed", "cancelled"];

/** Cursor CLI (`agent acp`): the stored login and the extensions `cursor/*`. */
export function cursor(): AcpDialect {
  let todos: Obj[] = [];
  return {
    name: "Cursor CLI",
    loginHint: "run `agent login`",
    authMethod: (methods) => methods.find((m) => m.id === "cursor_login")?.id ?? null,
    prompt: throughFile,
    extensions: {
      "cursor/ask_question": (params, host) => askQuestion(params, host),
      "cursor/create_plan": (params, host) => createPlan(params, host),
      // comes as a request or as a notification; a request gets its answer at once
      "cursor/update_todos": (params, host) => {
        const changed = list(params.todos).map(obj);
        todos = params.merge === true ? merged(todos, changed) : changed;
        host.plan(entries(todos));
        return {};
      },
    },
  };
}

/** Cursor reads `result.outcome.outcome`, the shape of the permission answer of ACP. */
const outcome = (value: Obj) => ({ outcome: value });

function throughFile(text: string, launch: Launch): string {
  if (text.length <= InlinePrompt || !launch.prompt_dir) {
    return text;
  }
  mkdirSync(launch.prompt_dir, { recursive: true });
  const stamp = new Date().toISOString().replace(/\D/g, "");
  const path = join(launch.prompt_dir, `prompt-${stamp}-${randomBytes(4).toString("hex")}.md`);
  writeFileSync(path, text, "utf8");
  return `Your message is in the file ${path}. Read the whole file first and act on it.`;
}

function askQuestion(params: Obj, host: AcpHost): Promise<unknown> {
  const asked = list(params.questions).map(obj);
  const questions: Question[] = asked.map((q) => ({
    key: str(q.id),
    header: str(params.title),
    text: str(q.prompt),
    options: list(q.options).map((o) => str(obj(o).label)),
    multiple: q.allowMultiple === true,
    custom: true,
  }));
  return host.ask(
    {
      kind: "question",
      text: questions.map((q) => q.text).join("\n") || str(params.title),
      options: questions[0]?.options ?? [],
      questions,
    },
    (reply, text) => {
      // Cursor has no place for a free text next to its options: it goes as the reason of a skipped question
      if (text) {
        return outcome({ outcome: "skipped", reason: text });
      }
      const labels = (Array.isArray(reply) ? reply : [reply]).filter(Boolean);
      const answers = asked
        .map((q, i) => ({ questionId: str(q.id), selectedOptionIds: chosen(q, labelsFor(questions, i, labels)) }))
        .filter((a) => a.selectedOptionIds.length);
      if (answers.length) {
        return outcome({ outcome: "answered", answers });
      }
      return outcome(labels.length ? { outcome: "skipped", reason: labels.join(", ") } : { outcome: "cancelled" });
    },
    outcome({ outcome: "cancelled" }),
  );
}

// one label per question when the counts agree and every question takes one; else all labels are for the first question
function labelsFor(questions: Question[], index: number, labels: string[]): string[] {
  if (questions.length > 1 && labels.length === questions.length && !questions.some((q) => q.multiple)) {
    return [labels[index]];
  }
  return index === 0 ? labels : [];
}

function chosen(question: Obj, labels: string[]): string[] {
  const options = list(question.options).map(obj);
  return labels.flatMap((label) => {
    const option = options.find((o) => str(o.label) === label) ?? options.find((o) => str(o.id) === label);
    return option ? [str(option.id)] : [];
  });
}

function createPlan(params: Obj, host: AcpHost): Promise<unknown> {
  const plan = str(params.plan).trim();
  const steps = entries(list(params.todos).map(obj));
  host.plan(steps, plan);
  const text = [str(params.name).trim(), str(params.overview).trim(), plan].filter(Boolean).join("\n\n");
  return host.ask(
    { kind: "permission", text: `approve the plan: ${text}`, options: ["once", "always", "reject"] },
    (reply, reason) => {
      const choice = Array.isArray(reply) ? reply[0] : reply;
      return choice === "once" || choice === "always"
        ? outcome({ outcome: "accepted" })
        : outcome({ outcome: "rejected", ...(reason ? { reason } : {}) });
    },
    outcome({ outcome: "cancelled" }),
  );
}

function entries(todos: Obj[]): PlanEntry[] {
  return todos.map((t) => {
    const status = str(t.status);
    return {
      content: str(t.content),
      status: (PlanStatuses.includes(status) ? status : "pending") as PlanEntry["status"],
    };
  });
}

// `merge`: the listed ones replace those with the same id or come at the end, the others stay
function merged(todos: Obj[], changed: Obj[]): Obj[] {
  const result = [...todos];
  for (const todo of changed) {
    const at = result.findIndex((t) => str(t.id) === str(todo.id));
    if (at >= 0) {
      result[at] = { ...result[at], ...todo };
    } else {
      result.push(todo);
    }
  }
  return result;
}
