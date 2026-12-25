import { fireEvent, screen, within } from "@testing-library/svelte";
import { describe, expect, test } from "vitest";
import { json } from "../../fixtures/index.ts";
import { openSection, press, settle, testPage } from "../../fixtures/testing.ts";
import type { Project } from "../../lib/types.ts";
import { StatsPage } from "./index.ts";
import { axisTicks, change, chartShape, compact, dayShort, hours, modelUses, REST, spendOf, stageTimes, topModels, totals, usd, type DailyRow, type ModelUse, type TaskUse } from "./stats.ts";

testPage();
const row = (date: string, more: Partial<DailyRow> = {}): DailyRow => ({ date, created: 0, finished: 0, cancelled: 0, ...more });

test("the sums of the days: the average is over the days with a cost, the cache over all input", () => {
  const all = totals([
    row("2026-12-14", { created: 2, cost: { worker: 3, planner: 1 }, tokens: { worker: 100 }, cache: { input: 0, cache_read: 100, cache_write: 0 }, lines: { added: 10, deleted: 1, prs: 1, kinds: { code: 6, tests: 3, docs: 0, other: 1 } } }),
    row("2026-12-15"),
    row("2026-12-16", { finished: 1, cancelled: 1, cost: { reviewer: 2 }, cache: { input: 200, cache_read: 0, cache_write: 100 }, lines: { added: 5, deleted: 0, prs: 1 } }),
  ]);
  expect(all).toMatchObject({ cost: 6, workingDays: 2, tokens: 100, created: 2, finished: 1, cancelled: 1, added: 15, deleted: 1, prs: 2, kinds: { code: 6, tests: 3, docs: 0, other: 1 }, cache: "25%", cacheClaude: "—" });
});

test("an answer without days is zeros, not NaN", () => {
  expect(totals([])).toMatchObject({ cost: 0, workingDays: 0, tokens: 0, prs: 0, cache: "—" });
});

test("numbers of the charts", () => {
  expect([0, 950, 1234, 34_400, 5_600_000, 2e9].map(compact)).toEqual(["0", "950", "1.2K", "34K", "5.6M", "2B"]);
  expect([1.5, 150.4, 2500].map(usd)).toEqual(["$1.50", "$150", "$2.5K"]);
  expect([null, 0.5, 30].map(hours)).toEqual(["—", "30 min", "30.0 h"]);
});

test("the tokens with cache are the ones without it and the cache reads", () => {
  expect(totals([row("2026-12-14", { tokens: { worker: 100, planner: 20 }, cache: { input: 30, cache_read: 1000, cache_write: 5 } })])).toMatchObject({ tokens: 120, allTokens: 1120 });
});

test("the marks of the axis start at 0, reach the peak and have round steps", () => {
  expect(axisTicks(0)).toEqual([0]);
  expect(axisTicks(Number.NaN)).toEqual([0]);
  expect(axisTicks(0.9)).toEqual([0, 0.2, 0.4, 0.6, 0.8, 1]);
  expect(axisTicks(23)).toEqual([0, 5, 10, 15, 20, 25]);
  expect(axisTicks(2, true)).toEqual([0, 1, 2]);
  expect(axisTicks(100)).toEqual([0, 20, 40, 60, 80, 100]);
});

describe("by model", () => {
  const spent = (tokens: number) => ({ tokens, cost: tokens / 100 });

  test("six models have their own place, the rest are one, whatever roles are chosen", () => {
    const days = [{ worker: Object.fromEntries(["a", "b", "c", "d", "e", "f", "g", "h"].map((model, at) => [model, spent(800 - at * 100)])) }, { coordinator: { h: spent(5000) } }];
    const models = topModels(days);
    expect(models).toEqual(["h", "a", "b", "c", "d", "e", REST]);
    expect(spendOf(days[0]!, ["worker"], models, "tokens")).toEqual([100, 800, 700, 600, 500, 400, 500]);
    expect(spendOf(days[0]!, ["planner"], models, "tokens")).toEqual(Array(7).fill(0));
  });

  const use = (output: number, tokens: number, cost: number | null = 1) => ({ output, tokens, all_tokens: tokens * 10, cost });
  const task = (at: string, models: TaskUse["models"]): TaskUse => ({ at, models });

  test("a task counts for the model that wrote the most in the chosen roles, with all its tokens there", () => {
    const tasks = [
      task("2026-12-10", { planner: { old: use(50, 500) }, worker: { old: use(10, 100), sub: use(0, 900) } }),
      task("2026-12-12", { worker: { fresh: use(30, 300, null) } }),
      task("2026-12-11", { worker: { old: use(20, 200, 2) } }),
    ];
    expect(modelUses(tasks, ["planner", "worker"])).toEqual([
      { model: "fresh", tasks: 1, tokens: 300, all_tokens: 3000, cost: null },
      { model: "old", tasks: 2, tokens: 850, all_tokens: 8500, cost: 2.5 },
    ]);
    expect(modelUses(tasks, ["planner"])).toEqual([{ model: "old", tasks: 1, tokens: 500, all_tokens: 5000, cost: 1 }]);
    expect(modelUses(tasks, ["reviewer"])).toEqual([]);
  });

  const one = (model: string, tasks: number, tokens: number): ModelUse => ({ model, tasks, tokens, all_tokens: tokens, cost: null });

  test("a change is against the nearest earlier version with enough tasks", () => {
    const uses = [one("claude-opus-5-6", 5, 80), one("claude-opus-5-5", 4, 500), one("claude-opus-5", 9, 100)];
    expect([0, 1, 2].map((index) => change(uses, index))).toEqual([-20, null, null]);
    expect(change([one("some/coder-v4.2-flash", 5, 150), one("some/coder-v4.1-flash", 5, 100)], 0)).toBe(50);
  });

  test("a model that worked beside another one is not its previous version", () => {
    const uses = [one("claude-opus-5-6", 9, 300), one("claude-sonnet-5-6", 9, 50), one("claude-opus-5-5", 9, 200), one("claude-sonnet-5-5", 9, 100)];
    expect([0, 1, 2, 3].map((index) => change(uses, index))).toEqual([50, -50, null, null]);
  });
});

describe("the shape of a chart", () => {
  const days = (count: number, value: (number | null)[] = [1]) => Array.from({ length: count }, () => value);

  test("the highest bar has the full height, a small value is still visible, nothing is nothing", () => {
    expect(chartShape([[100, 1], [0, null]], false, 150).heights).toEqual([[150, 2], [0, 0]]);
    expect(chartShape([[60, 40], [50, 0]], true, 100).heights).toEqual([[60, 40], [50, 0]]);
    expect(chartShape([[50]], false, 100, 100).heights).toEqual([[50]]);
    expect(chartShape(days(7, [0]), true, 100).heights.flat()).toEqual(Array(7).fill(0));
  });

  test("a stacked bar is as high as its sum, also with parts smaller than a pixel", () => {
    const heights = (day: number[]) => chartShape([day], true, 150, 150_000).heights[0]!;
    const high = (day: number[]) => heights(day).reduce((all, one) => all + one, 0);
    expect(high([1100, 900, 700, 300])).toBe(3);
    expect(high([64_776, 16_914, 924, 3606])).toBe(86);
    expect(heights([0, 40, 0, 0])).toEqual([0, 2, 0, 0]);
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
  const tile = (label: string) => screen.getByText(label, { selector: ".label" }).parentElement!.textContent;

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

  const model = "opencode-go/some-model";
  const answer = {
    days: 7,
    rows: week.map((one) => ({ ...one, cache: { input: 0, cache_read: 1000, cache_write: 0 }, models: { worker: { [model]: { tokens: 4000, cost: 2 } }, planner: { "?": { tokens: 1000, cost: 0 } } } })),
    finished_tasks: [{ at: "2026-12-11", models: { worker: { [model]: { output: 10, tokens: 4000, all_tokens: 9000, cost: 2 } }, planner: { "?": { output: 1, tokens: 1000, all_tokens: 1000, cost: null } } } }],
  };
  const region = (name: string) => screen.getByRole("region", { name });

  test("tokens with and without cache: two tiles and two columns of the table", async () => {
    await open(() => answer);
    expect(tile("All tokens")).toContain("42K");
    expect(tile("Without cache reads")).toContain("35K");
    const table = screen.getByText("Table by day").closest("details")!;
    const headers = [...table.querySelectorAll("th")].map((header) => header.textContent);
    const at = headers.indexOf("All tokens");
    expect(headers[at + 1]).toBe("Without cache reads");
    const cells = table.querySelectorAll("tbody tr")[0]!.querySelectorAll("td");
    expect([cells[at]!.textContent, cells[at + 1]!.textContent]).toEqual(["6,000", "5,000"]);
  });

  test("every chart by day has an axis with its unit", async () => {
    await open(() => answer);
    const units = {
      "Tasks by day": "tasks", "Cost by role": "$", "Tokens by role": "tokens", "Cost by model": "$", "Tokens by model": "tokens",
      "Cache hit rate by day": "%", "Lines of code by day": "lines", "Lines added by kind": "lines",
    };
    for (const [name, unit] of Object.entries(units)) expect(region(name).querySelector(".unit")?.textContent, name).toBe(unit);
    expect(screen.getAllByRole("region", { name: "Tokens per task" })[0]!.querySelector(".unit")?.textContent).toBe("tokens");
  });

  test("the added lines by kind: in the tile, in the table, in the chart; a PR without the split has its own part", async () => {
    const lines = (kinds?: Record<string, number>) => ({ added: 20, deleted: 5, prs: 1, ...(kinds ? { kinds } : {}) });
    const rows = [row("2026-12-15", { lines: lines() }), row("2026-12-16", { lines: lines({ code: 12, tests: 7, docs: 1, other: 0 }) })];
    await open(() => ({ days: 7, rows }));
    expect(tile("Lines")).toBe("Lines+40 / −10merged PRs: 2 · code 12 · tests 7 · docs 1 · not split 20");
    const table = screen.getByText("Table by day").closest("details")!;
    const headers = [...table.querySelectorAll("th")].map((header) => header.textContent);
    const at = headers.indexOf("Code, +");
    const cells = [...table.querySelectorAll("tbody tr")].map((line) => [...line.querySelectorAll("td")].slice(at).map((cell) => cell.textContent));
    expect(cells).toEqual([["12", "7", "1", "0", "0"], ["0", "0", "0", "0", "20"]]);
    const chart = region("Lines added by kind");
    expect(chart.textContent).toContain("Not split");
    await fireEvent.pointerEnter(chart.querySelector("[data-day='2026-12-15']")!);
    expect(within(chart).getByRole("tooltip").textContent).toMatch(/20Not split.*20Total/);
  });

  test("when every PR has the split there is no part for the rest", async () => {
    await open(() => ({ days: 7, rows: [row("2026-12-16", { lines: { added: 20, deleted: 5, prs: 1, kinds: { code: 12, tests: 7, docs: 1, other: 0 } } })] }));
    expect(region("Lines added by kind").textContent).not.toContain("Not split");
    expect(screen.getByText("Table by day").closest("details")!.textContent).not.toContain("Not split");
  });

  test("without any split the tile has only the PRs", async () => {
    await open(() => ({ days: 7, rows: [row("2026-12-15", { lines: { added: 20, deleted: 5, prs: 1 } })] }));
    expect(tile("Lines")).toBe("Lines+20 / −5merged PRs: 1");
  });

  test("a choice of roles changes the charts and the medians at once and is remembered", async () => {
    const { asked } = await open(() => answer);
    const card = () => screen.getAllByRole("region", { name: "Tokens per task" }).at(-1)!;
    const legend = () => region("Tokens by model").textContent;
    expect(card().textContent).toContain("5K");
    expect(card().textContent).toContain("some model");
    expect(card().textContent).not.toContain("opencode-go");
    expect(legend()).toContain("unknown model");
    const before = asked.length;
    await fireEvent.click(screen.getByRole("checkbox", { name: "Planner" }));
    expect(card().textContent).toContain("4K");
    expect(legend()).not.toContain("unknown model");
    expect(asked).toHaveLength(before);
    expect(localStorage.getItem("aiflow.statsRoles")).toBe("designer,worker,reviewer,coordinator");
  });

  test("the stored roles are read; with none there is nothing to count", async () => {
    localStorage.setItem("aiflow.statsRoles", "");
    await open(() => answer);
    expect(screen.getByText("Choose at least one role")).toBeTruthy();
    expect(screen.queryByRole("region", { name: "Cost by model" })).toBeNull();
    await fireEvent.click(screen.getByRole("checkbox", { name: "Coordinator" }));
    expect(screen.getByText("No finished tasks with these roles in this period")).toBeTruthy();
  });

  test("the numbers of a day show while the pointer is over it and stay through a new answer", async () => {
    await open(() => ({ days: 7, rows: week }));
    const chart = screen.getAllByRole("region", { name: "Tokens per task" })[0]!;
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
