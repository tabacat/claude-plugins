// What fills the context of a session, as the CLI reports it; for a CLI that tells only the total size, the parts are the
// holder's estimate (`estimated`). The share is of the compaction threshold and not of the window of the model: the session
// compacts at the threshold.
import { plRu, T } from "../../../lib/lang.svelte.ts";
import type { ContextEvent, ContextGroupRow, SessionEvent, SessionStatus, UsageEvent } from "./types.ts";

const OPTIONS = [200_000, 300_000, 400_000, 500_000, 700_000, 1_000_000];
const OPENCODE_OPTIONS = [100_000, 150_000, 200_000];
const RESERVE = "autocompact_buffer";
const FREE = "free_space";
/** From this share of the threshold on the numbers are yellow. */
export const WARN = 80;

export type Colour = "messages" | "mcp" | "tools" | "prompt" | "other" | "reserve" | "free";

const CATEGORIES: Record<string, [Colour, string, string]> = {
  messages: ["messages", "Сообщения", "Messages"],
  mcp_tools: ["mcp", "Инструменты MCP", "MCP tools"],
  system_tools: ["tools", "Системные инструменты", "System tools"],
  system_prompt: ["prompt", "Системный промпт", "System prompt"],
  mcp_instructions: ["other", "Инструкции MCP-серверов", "MCP server instructions"],
  memory_files: ["other", "Файлы памяти", "Memory files"],
  skills: ["other", "Скиллы", "Skills"],
  custom_agents: ["other", "Агенты", "Agents"],
  "opencode:chat": ["messages", "Сообщения", "Messages"],
  "opencode:reasoning": ["other", "Размышления", "Reasoning"],
  "opencode:baseline": ["prompt", "Системный промпт", "System prompt"],
  "opencode:files": ["tools", "Инструменты: файлы", "Tools: files"],
  "opencode:shell": ["tools", "Инструменты: команды", "Tools: shell"],
  "opencode:agents": ["tools", "Инструменты: агенты", "Tools: agents"],
  "opencode:codemode": ["tools", "Инструменты: код", "Tools: code mode"],
  "opencode:cm_catalog": ["other", "Каталог инструментов", "Tool catalogue"],
  "opencode:other_tools": ["tools", "Инструменты: прочие", "Tools: other"],
  "opencode:mcp": ["mcp", "Инструменты MCP", "MCP tools"],
  "opencode:media": ["other", "Изображения и файлы", "Images and files"],
  "opencode:compaction": ["other", "Сводка сжатия", "Compaction summary"],
  "opencode:notices": ["other", "Служебные сообщения", "Notices"],
  "opencode:skills": ["other", "Скиллы", "Skills"],
  "opencode:agents_global": ["other", "AGENTS.md, общий", "AGENTS.md, global"],
  "opencode:agents_local": ["other", "AGENTS.md проекта", "AGENTS.md of the project"],
};

const short = (n: number): string => n.toFixed(1).replace(/\.0$/, "");

/** 950, 12.5K, 1M. */
export function kilo(value: number | null | undefined): string {
  const n = Number.isFinite(value) ? value! : 0;
  return n >= 999_950 ? `${short(n / 1e6)}M` : n >= 1000 ? `${short(n / 1000)}K` : String(n);
}

export interface ContextInfo {
  /** Null after a compaction, until the next turn tells the new size. */
  used: number | null;
  /** The window of the model; 0: not known, and then nothing is a share of it. */
  window: number;
  /** The threshold of the CLI itself. */
  own: number;
  /** 100 %: the threshold, or the window; 0 without a window. */
  base: number;
  percent: number | null;
  /** How many times the session has compacted: by the threshold of the holder, or by the CLI itself. */
  compactions: number;
  /** What the CLI has told about the parts. */
  snapshot: ContextEvent | null;
}

/**
 * Null while no turn has told its size. The newest event counts, and that is the one with the highest `seq`: an event that
 * replaces an earlier one stands in its place. `want`: the threshold that the user has just picked.
 */
export function contextInfo(events: SessionEvent[], status: SessionStatus | null, want: number | null): ContextInfo | null {
  let usage: (SessionEvent & UsageEvent) | null = null;
  let sized: (SessionEvent & UsageEvent) | null = null;
  let snapshot: (SessionEvent & ContextEvent) | null = null;
  let compacted = 0;
  let compactions = 0;
  for (const event of events) {
    if (event.kind === "usage") {
      if (event.context != null && event.seq > (usage?.seq ?? 0)) usage = event;
      if (event.window && event.seq > (sized?.seq ?? 0)) sized = event;
    } else if (event.kind === "context") {
      if (event.seq > (snapshot?.seq ?? 0)) snapshot = event;
    } else if (event.kind === "system" && (event.code === "compacted" || event.code === "context_compaction")) {
      compactions++;
      // After its own compaction the CLI tells the new size within the same turn.
      if (event.code === "compacted") compacted = Math.max(compacted, event.seq);
    }
  }
  if (!usage) return null;
  if (snapshot && snapshot.seq < compacted) snapshot = null;
  const used = usage.seq > compacted ? usage.context! : (snapshot?.used ?? null);
  const window = sized?.window || snapshot?.window || 0;
  const own = snapshot?.threshold || 0;
  const threshold = (status?.compact ? want || status.window : own) || window;
  const base = window ? threshold : 0;
  return { used, window, own, base, percent: base && used !== null ? Math.round((used / base) * 100) : null, compactions, snapshot };
}

export interface Part {
  key: string;
  colour: Colour;
  name: string;
  tokens: number;
}

const colourOf = (key: string): Colour => CATEGORIES[key]?.[0] ?? "other";
function nameOf(key: string): string {
  const category = CATEGORIES[key];
  return category ? T(category[1], category[2]) : key.replace(/^opencode:/, "");
}

/** The parts of the context: the messages first, then the bigger ones; and what is left until the compaction. */
export function contextParts({ snapshot, used, base, window }: ContextInfo): { parts: Part[]; reserve: number; free: number } {
  const all = snapshot?.categories ?? [];
  const last = (part: Part) => Number(part.colour !== "messages");
  const parts = all.filter(({ key, tokens }) => tokens > 0 && key !== FREE && key !== RESERVE)
    .map(({ key, tokens }) => ({ key, tokens, colour: colourOf(key), name: nameOf(key) }))
    .sort((a, b) => last(a) - last(b) || b.tokens - a.tokens);
  // The window of the model can be smaller than the threshold.
  const room = base && used !== null ? Math.max(Math.min(base, window) - used, 0) : 0;
  const reserve = Math.min(all.find(({ key }) => key === RESERVE)?.tokens ?? 0, room);
  return { parts, reserve, free: room - reserve };
}

/** The thresholds that the user can pick: the usual ones that fit the window, the default and the one in force. */
export function thresholds(sid: string, window: number, status: SessionStatus | null, now: number): number[] {
  const usual = (sid.startsWith("opencode-") ? OPENCODE_OPTIONS : OPTIONS).filter((value) => !window || value <= window);
  return [...new Set([...usual, status?.window_default ?? 0, now])].filter(Boolean).sort((a, b) => a - b);
}

export interface Group {
  key: string;
  name: string;
  count: number;
  note: string;
  rows: { name: string; meta: string; mono: boolean }[];
}

/** The lists of the CLI: servers, files, agents and skills. */
export function contextGroups(snapshot: ContextEvent | null): Group[] {
  const tools = (n = 0) => T(`${n} ${plRu(n, "инструмент", "инструмента", "инструментов")}`, `${n} ${n === 1 ? "tool" : "tools"}`);
  const sum = (rows: ContextGroupRow[]) => rows.reduce((all, row) => all + (row.tools ?? 0), 0);
  const size = (rows: ContextGroupRow[]) => rows.length;
  const named = (name: string | undefined, row: ContextGroupRow) => ({ name: name ?? "", meta: kilo(row.tokens), mono: true });
  const groups: [string, string, (rows: ContextGroupRow[]) => number, (row: ContextGroupRow) => Group["rows"][number]][] = [
    ["mcp_tools", T("Инструменты MCP", "MCP tools"), sum, (row) => ({ name: `${row.server} — ${tools(row.tools)}`, meta: kilo(row.tokens), mono: false })],
    ["memory_files", T("Файлы памяти", "Memory files"), size, (row) => named(row.path, row)],
    ["agents", T("Агенты", "Agents"), size, (row) => named(row.name, row)],
    ["skills", T("Скиллы", "Skills"), size, (row) => named(row.name, row)],
    ["mcp_deferred", T("Отложенные инструменты MCP", "Deferred MCP tools"), sum, (row) => ({ name: row.server ?? "", meta: tools(row.tools), mono: false })],
  ];
  return groups.flatMap(([key, name, count, line]) => {
    const rows = snapshot?.groups?.[key];
    if (!Array.isArray(rows) || !rows.length) return [];
    const note = key === "mcp_deferred" ? T("подгружаются по запросу, в контекст не входят", "loaded on demand, not in the context") : "";
    return [{ key, name, count: count(rows), note, rows: rows.map(line) }];
  });
}
