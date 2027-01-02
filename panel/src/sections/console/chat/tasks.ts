// Extracts background tasks (subagents, background shell commands, and plan steps) from chat events.
import type { ChatEvent, ToolEvent } from "./types.ts";

export type BackgroundTaskKind = "agent" | "shell" | "task";
export type BackgroundTaskStatus = "running" | "done" | "error";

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
  if (!tool.input) return undefined;
  if (typeof tool.input === "string") return tool.input;
  if (typeof tool.input === "object") {
    const inp = tool.input as Record<string, unknown>;
    const pick = inp.description ?? inp.Role ?? inp.role ?? inp.command ?? inp.CommandLine ?? inp.subagent_type ?? inp.prompt;
    if (typeof pick === "string" && pick.trim()) return pick.trim();
  }
  return undefined;
}

function outputText(tool: ToolEvent): string | undefined {
  if (typeof tool.output === "string" && tool.output.trim()) return tool.output.trim();
  if (tool.output && typeof tool.output === "object") return JSON.stringify(tool.output, null, 2);
  return undefined;
}

function planStatus(raw: unknown): BackgroundTaskStatus {
  const s = String(raw ?? "").toLowerCase();
  if (s === "in_progress" || s === "running" || s === "active") return "running";
  if (s === "failed" || s === "error") return "error";
  return "done";
}

/** Collects subagent calls, background/running shell commands, and plan entries from a session's chat events. */
export function backgroundTasksOf(events: ChatEvent[], sessionRunning: boolean): BackgroundTask[] {
  const tasks = new Map<string, BackgroundTask>();
  let planEntries: BackgroundTask[] = [];

  for (const event of events) {
    if (event.kind === "tool") {
      const name = event.name.toLowerCase();
      const isAgent = AGENT_TOOLS.has(name);
      const isShell = !isAgent && isBackgroundShell(event);
      if (!isAgent && !isShell) continue;
      const status: BackgroundTaskStatus = event.status === "running" && !sessionRunning ? "done" : event.status;
      const title = event.title?.trim() || inputText(event) || event.name;
      const sub = inputText(event);
      tasks.set(event.id, {
        id: event.id,
        kind: isAgent ? "agent" : "shell",
        title,
        subtitle: sub && sub !== title ? sub : undefined,
        status,
        output: outputText(event),
        at: event.at,
      });
    } else if (event.kind === "plan" && Array.isArray(event.entries)) {
      planEntries = event.entries.map((entry, index): BackgroundTask => {
        const rec = (entry && typeof entry === "object" ? entry : {}) as Record<string, unknown>;
        const title = String(rec.content ?? rec.title ?? rec.name ?? entry ?? `Step ${index + 1}`);
        return {
          id: `plan:${index}`,
          kind: "task",
          title,
          subtitle: typeof rec.note === "string" ? rec.note : undefined,
          status: planStatus(rec.status),
          at: event.at,
        };
      });
    }
  }

  const all = [...tasks.values(), ...planEntries];
  // Running items first, then errors, then completed (preserving recent order within each group).
  const order: Record<BackgroundTaskStatus, number> = { running: 0, error: 1, done: 2 };
  return all.toSorted((a, b) => order[a.status] - order[b.status]);
}
