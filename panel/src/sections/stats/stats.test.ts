import { fireEvent, screen, within } from "@testing-library/svelte";
import { describe, expect, test } from "vitest";
import { json } from "../../fixtures/index.ts";
import { openSection, press, settle, testPage } from "../../fixtures/testing.ts";
import type { Project } from "../../lib/types.ts";
import { StatsPage } from "./index.ts";
import { chartShape, compact, dayShort, hours, stageTimes, totals, usd, type DailyRow } from "./stats.ts";

testPage();
const row = (date: string, more: Partial<DailyRow> = {}): DailyRow => ({ date, created: 0, finished: 0, cancelled: 0, ...more });

test("the sums of the days: the average is over the days with a cost, the cache over all input", () => {
  const all = totals([
    row("2026-12-14", { created: 2, cost: { worker: 3, planner: 1 }, tokens: { worker: 100 }, cache: { input: 0, cache_read: 100, cache_write: 0 }, lines: { added: 10, deleted: 1, prs: 1 } }),
    row("2026-12-15"),
    row("2026-12-16", { finished: 1, cancelled: 1, cost: { reviewer: 2 }, cache: { input: 200, cache_read: 0, cache_write: 100 }, lines: { added: 5, deleted: 0, prs: 1 } }),
  ]);
  expect(all).toMatchObject({ cost: 6, workingDays: 2, tokens: 100, created: 2, finished: 1, cancelled: 1, added: 15, deleted: 1, prs: 2, cache: "25%", cacheClaude: "—" });
});

test("an answer without days is zeros, not NaN", () => {
  expect(totals([])).toMatchObject({ cost: 0, workingDays: 0, tokens: 0, prs: 0, cache: "—" });
});

test("numbers of the charts", () => {
  expect([0, 950, 1234, 34_400, 5_600_000, 2e9].map(compact)).toEqual(["0", "950", "1.2K", "34K", "5.6M", "2B"]);
  expect([1.5, 150.4, 2500].map(usd)).toEqual(["$1.50", "$150", "$2.5K"]);
  expect([null, 0.5, 30].map(hours)).toEqual(["—", "30 min", "30.0 h"]);
});

describe("the shape of a chart", () => {
  const days = (count: number, value: (number | null)[] = [1]) => Array.from({ length: count }, () => value);

  test("the highest bar has the full height, a small value is still visible, nothing is nothing", () => {
    expect(chartShape([[100, 1], [0, null]], false, 150).heights).toEqual([[150, 2], [0, 0]]);
    expect(chartShape([[60, 40], [50, 0]], true, 100).heights).toEqual([[60, 40], [50, 0]]);
    expect(chartShape([[50]], false, 100, 100).heights).toEqual([[50]]);
    expect(chartShape(days(7, [0]), true, 100).heights.flat()).toEqual(Array(7).fill(0));
  });

  test("a longer period has fewer labels; today always has one", () => {
    const labelled = (count: number) => chartShape(days(count), false, 100).labelled.flatMap((on, index) => (on ? [index] : []));
    expect(labelled(7)).toHaveLength(7);
    expect(labelled(30)).toEqual([4, 9, 14, 19, 24, 29]);
    expect(labelled(90)).toEqual([5, 19, 33, 47, 61, 75, 89]);
    expect([7, 30, 90].map((count) => chartShape(days(count), false, 100).numbers)).toEqual([true, false, false]);
  });

  test("the label is the weekday in a week, else the month", () => {
    expect(dayShort("2026-12-16", true)).toBe("16 Wed");
    expect(dayShort("2026-12-16", false)).toBe("16 Dec");
  });
});

test("the time of a stage: medians weighted by tasks, states of one stage added, empty stages left out but the merge", () => {
  const project = (...stages: [string, number, number][]) => ({ stats: { stages: stages.map(([state, tasks, median]) => ({ state, tasks, median })) } }) as unknown as Project;
  expect(stageTimes([project(["planning", 3, 1], ["plan_review", 1, 2], ["ready", 0, 9]), project(["planning", 1, 5]), {} as Project])).toEqual([
    { id: "plan", hours: 4 },
    { id: "merge", hours: null },
  ]);
});

test("the interface design is a stage of its own", () => {
  const project = { stats: { stages: [{ state: "designing", tasks: 2, median: 3 }, { state: "planning", tasks: 2, median: 1 }] } } as unknown as Project;
  expect(stageTimes([project]).slice(0, 2)).toEqual([{ id: "design", hours: 3 }, { id: "plan", hours: 1 }]);
});

describe("on the page", () => {
  const week = Array.from({ length: 7 }, (_, index) => row(`2026-12-1${index}`, { created: index, finished: 1, cost: { worker: 2 }, tokens: { worker: 5000 } }));
  const open = async (answer: (url: string) => object | Promise<object>) => {
    const asked: string[] = [];
    const panel = await openSection(StatsPage, { "GET /api/daily": ({ url }) => { asked.push(url); return answer(url); } }, { tab: "stats" });
    return { panel, asked };
  };
  const tile = (label: string) => screen.getByText(label).parentElement!.textContent;

  test("zero tiles before the first answer, then the sums", async () => {
    let come = (_: object) => {};
    await open(() => new Promise((resolve) => (come = resolve)));
    expect(tile("Cost over 7 days")).toContain("$0.00");
    come({ days: 7, rows: week });
    await settle();
    expect(tile("Cost over 7 days")).toMatch(/\$14\.00\$2\.00 per working day on average/);
    expect(tile("Tasks given")).toContain("21");
  });

  test("a new period keeps the old days and their name until its answer comes", async () => {
    let come = (_: object) => {};
    const { asked } = await open((url) => (url.includes("days=7") ? { days: 7, rows: week } : new Promise((resolve) => (come = resolve))));
    await fireEvent.click(screen.getByRole("radio", { name: "90 days" }));
    await settle();
    expect(asked.at(-1)).toBe("/api/daily?days=90&project=");
    expect(localStorage.getItem("aiflow.statsDays")).toBe("90");
    expect(tile("Cost over 7 days")).toContain("$14.00");
    come({ days: 90, rows: week.slice(0, 1) });
    await settle();
    expect(tile("Cost over 90 days")).toContain("$2.00");
  });

  test("one project: its name, its request, and the way back", async () => {
    const { panel, asked } = await open(() => ({ days: 7, rows: week }));
    panel.ui.select({ project: "shop-api" });
    await settle();
    expect(screen.getByRole("heading", { level: 1 }).textContent).toBe("Statistics — shop-api");
    expect(asked.at(-1)).toBe("/api/daily?days=7&project=shop-api");
    await press("All projects");
    expect(panel.ui.project).toBe("");
  });

  test("the numbers of a day show while the pointer is over it and stay through a new answer", async () => {
    await open(() => ({ days: 7, rows: week }));
    const chart = screen.getByRole("region", { name: "Tokens per task" });
    const day = chart.querySelector("[data-day='2026-12-12']")!;
    await fireEvent.pointerEnter(day);
    expect(within(chart).getByRole("tooltip").textContent).toMatch(/1tasks finished/);
    await settle(60_000);
    expect(within(chart).getByRole("tooltip")).toBeTruthy();
    await fireEvent.pointerLeave(chart.querySelector("[data-day='2026-12-12']")!);
    expect(within(chart).queryByRole("tooltip")).toBeNull();
  });

  test("an error leaves the page as it is and says why", async () => {
    await open(() => json({ error: "locked" }, 500));
    expect(screen.getByRole("alert").textContent).toContain("Could not get the statistics: locked");
  });
});
