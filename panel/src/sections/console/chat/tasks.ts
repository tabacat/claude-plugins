// Extracts background tasks (subagents, background shell commands, and plan/todo steps) from chat events.
import type { SessionEvent, ToolEvent } from "./types.ts";

export type BackgroundTaskKind = "agent" | "shell" | "task";
export type BackgroundTaskStatus = "running" | "pending" | "done" | "error";

export interface BackgroundTask {
  id: string;
  kind: BackgroundTaskKind;
  title: string;
  subtitle?: string;
  status: BackgroundTaskStatus;
  output?: string;
  at?: string;
}

const AGENT_TOOLS = new Set(["agent", "task", "subagent", "invoke_subagent"]);
const SHELL_TOOLS = new Set(["bash", "shell", "run_command", "terminal"]);
const TODO_TOOLS = new Set(["todowrite", "todo_write"]);

function isBackgroundShell(tool: ToolEvent): boolean {
  if (!SHELL_TOOLS.has(tool.name.toLowerCase())) return false;
  if (tool.status === "running") return true;
  if (tool.input && typeof tool.input === "object") {
    const inp = tool.input as Record<string, unknown>;
    if (inp.run_in_background || inp.background || inp.IsDaemon) return true;
  }
  return /\bbackground\b|takt serve/i.test(tool.title ?? "");
}

function inputText(tool: ToolEvent): string | undefined {
  if (!tool.input || typeof tool.input !== "object") return undefined;
  const inp = tool.input as Record<string, unknown>;
  const pick = inp.description ?? inp.Role ?? inp.role ?? inp.command ?? inp.CommandLine ?? inp.subagent_type ?? inp.prompt;
  return typeof pick === "string" && pick.trim() ? pick.trim() : undefined;
}

function outputText(tool: ToolEvent): string | undefined {
  if (typeof tool.output === "string" && tool.output.trim()) return tool.output.trim();
  return undefined;
}

function normalizeStatus(raw: unknown): BackgroundTaskStatus {
  const s = String(raw ?? "").toLowerCase();
  if (s === "in_progress" || s === "running" || s === "active") return "running";
  if (s === "pending" || s === "queued" || s === "todo") return "pending";
  if (s === "failed" || s === "error") return "error";
  return "done";
}

function toolStatus(raw: string, sessionRunning: boolean): BackgroundTaskStatus {
  if (raw === "error") return "error";
  if (raw === "running") return sessionRunning ? "running" : "done";
  return "done";
}

function readPlanEntries(entries: unknown[], at: string, prefix: string): BackgroundTask[] {
  const out: BackgroundTask[] = [];
  for (let index = 0; index < entries.length; index++) {
    const entry = entries[index];
    const rec = (entry && typeof entry === "object" ? entry : {}) as Record<string, unknown>;
    if (String(rec.status ?? "").toLowerCase() === "cancelled") continue;
    const title = String(rec.content ?? rec.title ?? rec.name ?? entry ?? `Step ${index + 1}`);
    out.push({
      id: `${prefix}:${index}`,
      kind: "task",
      title,
      subtitle: typeof rec.note === "string" ? rec.note : undefined,
      status: normalizeStatus(rec.status),
      at,
    });
  }
  return out;
}

/** Collects subagent calls, background/running shell commands, and plan/todo entries from a session's chat events. */
export function backgroundTasksOf(events: SessionEvent[], sessionRunning: boolean): BackgroundTask[] {
  const tasks = new Map<string, BackgroundTask>();
  let planEntries: BackgroundTask[] = [];

  for (const event of events) {
    if (event.kind === "tool") {
      const name = event.name.toLowerCase();
      if (TODO_TOOLS.has(name) && event.input && typeof event.input === "object" && Array.isArray((event.input as Record<string, unknown>).todos)) {
        planEntries = readPlanEntries((event.input as Record<string, unknown>).todos as unknown[], event.at, "todo");
        continue;
      }
      const isAgent = AGENT_TOOLS.has(name);
      const isShell = !isAgent && isBackgroundShell(event);
      if (!isAgent && !isShell) {
        if (event.id) tasks.delete(event.id);
        continue;
      }
      const id = event.id ?? `seq:${event.seq}`;
      const title = event.title?.trim() || inputText(event) || event.name;
      const sub = inputText(event);
      tasks.set(id, {
        id,
        kind: isAgent ? "agent" : "shell",
        title,
        subtitle: sub && sub !== title ? sub : undefined,
        status: toolStatus(event.status, sessionRunning),
        output: outputText(event),
        at: event.at,
      });
    } else if (event.kind === "plan" && Array.isArray(event.entries)) {
      planEntries = readPlanEntries(event.entries, event.at, "plan");
    }
  }

  const all = [...tasks.values(), ...planEntries];
  // Running first, then pending, then errors, then completed (preserving order within each group).
  const order: Record<BackgroundTaskStatus, number> = { running: 0, pending: 1, error: 2, done: 3 };
  return all.toSorted((a, b) => order[a.status] - order[b.status]);
}
