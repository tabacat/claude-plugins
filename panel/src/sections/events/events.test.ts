import { screen } from "@testing-library/svelte";
import { beforeEach, expect, test, vi } from "vitest";
import { fixture } from "../../fixtures/index.ts";
import { nextState, openSection, testPage } from "../../fixtures/testing.ts";
import { setLang } from "../../lib/lang.svelte.ts";
import type { PanelEvent, PanelState, Project } from "../../lib/types.ts";
import { byDay, latestEvents } from "./events.ts";
import { EventsPage } from "./index.ts";

testPage();
beforeEach(() => void vi.setSystemTime(new Date(2027, 0, 1, 9, 0)));
/** Local time, as the user sees it. */
const at = (year: number, month: number, day: number, hour = 12, minute = 0) => new Date(year, month - 1, day, hour, minute).toISOString();
const event = (when: string, text = "started", more: Partial<PanelEvent> = {}): PanelEvent => ({ at: when, kind: "started", task: "t", text, ...more }) as PanelEvent;
const project = (name: string, ...events: PanelEvent[]) => ({ key: name, name, events }) as unknown as Project;

test("the newest of all projects come first, at most 60, also when two are equal", () => {
  const many = Array.from({ length: 70 }, (_, index) => event(at(2026, 12, 20, 10, index % 60), String(index)));
  const twice = event(at(2026, 12, 31));
  const events = latestEvents([project("a", ...many), project("b", twice, twice), {} as Project]);
  expect(events).toHaveLength(60);
  expect(events[0]!.project).toBe("b");
  expect(new Set(events.map(({ key }) => key)).size).toBe(60);
  expect(events.map(({ at }) => at)).toEqual(events.map(({ at }) => at).toSorted().reverse());
});

test("a day ends at the local midnight, and another year is named", () => {
  const events = latestEvents([project("a", event(at(2027, 1, 1, 0, 1)), event(at(2026, 12, 31, 23, 59)), event(at(2026, 12, 30)), event(at(2026, 12, 30, 1)))]);
  expect(byDay(events).map(({ title, events }) => [title, events.length])).toEqual([["Today, January 1", 1], ["Yesterday, December 31, 2026", 1], ["December 30, 2026", 2]]);
  setLang("ru");
  expect(byDay(events)[0]!.title).toBe("Сегодня, 1 января");
});

test("a date that cannot be read has a day of its own", () => {
  expect(byDay(latestEvents([project("a", event("soon"))])).map(({ title }) => title)).toEqual(["—"]);
});

test("the page shows the events of all projects, and an unchanged row stays the same element", async () => {
  const state: PanelState = fixture("board");
  state.projects = [project("shop-api", event(at(2027, 1, 1, 8), "asks a question", { kind: "needs_human" })), project("infra", event(at(2026, 12, 31), "merged"))];
  const panel = await openSection(EventsPage, {}, { tab: "events", state: () => state, prepare: ({ ui }) => (ui.project = "infra") });
  const row = screen.getByText("asks a question").closest("li")!;
  expect(row.textContent).toContain("shop-api");
  expect(screen.getByText("last 2 events")).toBeTruthy();
  state.projects[1]!.events!.push(event(at(2027, 1, 1, 8, 30), "a new one"));
  await nextState(panel);
  expect(screen.getAllByRole("listitem")).toHaveLength(3);
  expect(screen.getByText("asks a question").closest("li")).toBe(row);
});

test("no events", async () => {
  await openSection(EventsPage, {}, { tab: "events", state: () => fixture("noprojects") });
  expect(screen.getByText("No events yet.")).toBeTruthy();
});
