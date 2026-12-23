// What fills the context of an opencode session, estimated: opencode tells only the size of each step's prompt. The size
// is exact, the split into categories comes from the length of the texts.
import type { ContextEvent } from "./events";

/** A piece of the context: its category and its text. */
export interface ContextPart {
  key: string;
  text: string;
}

/**
 * A message of the context, or one step of an assistant message. `total` is the measured size of the step's prompt
 * (input + cache read + cache write); its own parts are not in that prompt, only in the ones after it.
 */
export interface ContextEntry {
  parts: ContextPart[];
  total?: number;
}

const TOOLS: Record<string, string> = {
  read: "files",
  write: "files",
  edit: "files",
  multiedit: "files",
  patch: "files",
  apply_patch: "files",
  grep: "files",
  glob: "files",
  list: "files",
  bash: "shell",
  shell: "shell",
  task: "agents",
  subagent: "agents",
  execute: "codemode",
  skill: "skills",
};

/** A tool call: its input and what came back (the output, or the error). */
export function toolPart(name: string, input: unknown, output: string): ContextPart {
  return { key: `opencode:${TOOLS[name] ?? "other_tools"}`, text: JSON.stringify(input ?? {}) + output };
}

const estimate = (parts: ContextPart[]) => parts.reduce((sum, p) => sum + p.text.length / 4, 0);

/**
 * The breakdown of the context at the last measured step; `entries` in order, from the last compaction on. The system
 * prompt and the tool definitions are what the first measured step had beyond its messages. Null without a measured step
 * or a window.
 */
export function estimatedContext(entries: ContextEntry[], window: number | undefined): ContextEvent | null {
  const measured = (e: ContextEntry) => (e.total ?? 0) > 0;
  const first = entries.findIndex(measured);
  const last = entries.map(measured).lastIndexOf(true);
  if (last < 0 || !window) {
    return null;
  }
  const used = entries[last].total!;
  const before = (end: number) => entries.slice(0, end).flatMap((e) => e.parts);
  const baseline = Math.max(entries[first].total! - estimate(before(first)), 0);
  const sizes = new Map<string, number>();
  for (const part of before(last)) {
    sizes.set(part.key, (sizes.get(part.key) ?? 0) + part.text.length / 4);
  }
  const all = estimate(before(last));
  // old tool outputs can be pruned: then even the baseline is over the size, and it shrinks with the rest
  const factor = used < baseline ? used / (baseline + all) : all ? (used - baseline) / all : 0;
  const parts = [...sizes]
    .map(([key, size]) => ({ key, tokens: Math.floor(size * factor) }))
    .filter((c) => c.tokens > 0);
  const rest = used - parts.reduce((sum, c) => sum + c.tokens, 0); // with the rounding remainder
  return {
    kind: "context",
    id: "context",
    used,
    window,
    estimated: true,
    categories: [...(rest > 0 ? [{ key: "opencode:baseline", tokens: rest }] : []), ...parts],
  };
}

/** The measured size of a step's prompt from its token counts `{input, cache: {read, write}}`. */
export function promptSize(tokens: unknown): number {
  const t = (tokens ?? {}) as { input?: unknown; cache?: { read?: unknown; write?: unknown } };
  return [t.input, t.cache?.read, t.cache?.write].reduce<number>((sum, n) => sum + (typeof n === "number" ? n : 0), 0);
}
