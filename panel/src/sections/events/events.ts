import { lang, T } from "../../lib/lang.svelte.ts";
import { projectName } from "../../lib/tasks.ts";
import type { PanelEvent, Project } from "../../lib/types.ts";

const SHOWN = 60;

export interface ShownEvent extends PanelEvent {
  key: string;
  project: string;
}

/** The newest events of all projects. */
export function latestEvents(projects: Project[]): ShownEvent[] {
  const all = projects.flatMap((project) => (project.events ?? []).map((event) => ({ ...event, project: projectName(project), key: project.key })));
  const seen = new Map<string, number>();
  return all.sort((a, b) => b.at.localeCompare(a.at)).slice(0, SHOWN).map((event) => {
    // The service gives no ids, and two equal events can come in one moment.
    const id = [event.key, event.at, event.kind, event.task, event.text].join(" ");
    const n = seen.get(id) ?? 0;
    seen.set(id, n + 1);
    return { ...event, key: `${id} ${n}` };
  });
}

export interface EventDay {
  key: string;
  title: string;
  events: ShownEvent[];
}

/** Groups by the local calendar day, in the order of the events. */
export function byDay(events: ShownEvent[], now = new Date()): EventDay[] {
  const days = new Map<string, EventDay>();
  for (const event of events) {
    const at = new Date(event.at);
    const valid = !Number.isNaN(at.getTime());
    const key = valid ? `${at.getFullYear()}-${at.getMonth()}-${at.getDate()}` : "";
    let day = days.get(key);
    if (!day) days.set(key, (day = { key, title: valid ? dayTitle(at, now) : "—", events: [] }));
    day.events.push(event);
  }
  return [...days.values()];
}

/** Сегодня, 19 декабря; Вчера, 18 декабря; 17 декабря; the year only when it is another one. */
function dayTitle(at: Date, now: Date): string {
  const midnight = (date: Date) => new Date(date.getFullYear(), date.getMonth(), date.getDate()).getTime();
  const ago = Math.round((midnight(now) - midnight(at)) / 864e5);
  const date = at.toLocaleDateString(lang() === "ru" ? "ru-RU" : "en-US", {
    day: "numeric", month: "long", ...(at.getFullYear() !== now.getFullYear() && { year: "numeric" }),
  });
  return (ago === 0 ? T("Сегодня, ", "Today, ") : ago === 1 ? T("Вчера, ", "Yesterday, ") : "") + date;
}
