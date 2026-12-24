import { fireEvent, screen, within } from "@testing-library/svelte";
import { describe, expect, test } from "vitest";
import { fixture, json } from "../../fixtures/index.ts";
import { button, nextState, openSection, press, settle, testPage } from "../../fixtures/testing.ts";
import type { PanelState, Usage } from "../../lib/types.ts";
import { UsagePage } from "./index.ts";
import { modelName } from "../../lib/format.ts";
import { longTokens, projectModels, serverUsage, sum, unpricedText, type UsageReport, type UsageTask } from "./usage.ts";

testPage();
const used = (output: number, cost: number | null = 1, more: Partial<Usage> = {}): Usage => ({ cycles: 1, input: 10, output, cache_read: 80, cache_write: 10, cost, ...more });
const task = (id: string, model: string, more: Partial<UsageTask> = {}): UsageTask => ({ id, label: id, kind: "task", model, ...used(1000), ...more });

test("a row without a price adds its tokens but no cost", () => {
  expect(sum([used(100, 2), used(50, null)])).toEqual({ cycles: 2, input: 20, output: 150, cache_read: 160, cache_write: 20, cost: 2 });
});

test("names of models: short, with a dot in the version, without a repeat", () => {
  expect(modelName("claude-opus-5-5")).toBe("opus 5.5");
  expect(modelName("deepseek-v4 · opencode")).toBe("deepseek v4 · opencode");
  expect(projectModels([task("a", "claude-opus-5-5"), task("b", "claude-opus-5-5"), task("c", "deepseek-v4 · opencode")])).toBe("opus 5.5, deepseek v4");
  expect(unpricedText([])).toBe("");
  expect(unpricedText(["claude-new-1"])).toMatch(/No price \(not in the total\): .*new-1/);
});

test("tokens are rounded to one unit", () => {
  expect([undefined, 999, 1500, 1_250_000].map(longTokens)).toEqual(["0", "999", "2 k", "1.3 M"]);
});

describe("the page of the local panel", () => {
  const report = (more: Partial<UsageReport> = {}): UsageReport => ({
    period: "week", since: null, projects: [], unpriced: [], rows: [
      { project: "shop-api", name: "shop-api", tasks: [task("cart", "claude-opus-5-5"), task("cart", "deepseek-v4 · opencode", { kind: "reviewer", label: "cart · review", cost: null })] },
      { project: "infra", name: "infra", tasks: [task("dns", "claude-sonnet-5-5")] },
      { project: "docs-site", name: "docs-site", tasks: [task("index", "claude-sonnet-5-5")] },
    ],
    totals: { claude_tokens: 3000, opencode_tokens: 1000, opencode_tasks: 1, input: 40, output: 4000, cache_read: 320, cache_write: 40, cache_percent: 80, cost: 3 }, ...more,
  });
  const open = async (answer: (url: string) => object | Promise<object> = () => report()) => {
    const asked: string[] = [];
    const panel = await openSection(UsagePage, { "GET /api/usage": ({ url }) => { asked.push(url); return answer(url); } }, { tab: "usage" });
    return { panel, asked };
  };
  const row = (name: string) => screen.getByRole("row", { name: new RegExp(name) });

  test("the first two projects are open; a press opens and closes one, and a new answer does not change that", async () => {
    await open();
    expect(button(/shop-api/).getAttribute("aria-expanded")).toBe("true");
    expect(button(/docs-site/).getAttribute("aria-expanded")).toBe("false");
    expect(screen.queryByText("index")).toBeNull();
    await press(/docs-site/);
    await press(/shop-api/);
    await settle(60_000);
    expect(screen.getByText("index")).toBeTruthy();
    expect(screen.queryByText("cart")).toBeNull();
    expect(row("shop-api").textContent).toContain("opus 5.5, deepseek v4");
  });

  test("the selected project goes into the request and is the one that is open", async () => {
    const { panel, asked } = await open();
    panel.ui.select({ project: "docs-site" });
    await settle();
    expect(asked.at(-1)).toBe("/api/usage?period=week&project=docs-site");
    expect(button(/docs-site/).getAttribute("aria-expanded")).toBe("true");
    expect(button(/shop-api/).getAttribute("aria-expanded")).toBe("false");
    await press("All projects");
    expect(asked.at(-1)).toBe("/api/usage?period=week&project=");
  });

  test("the period is asked at once and kept for the next visit", async () => {
    const { asked } = await open();
    await fireEvent.click(screen.getByRole("radio", { name: "30 days" }));
    await settle();
    expect(asked.at(-1)).toContain("period=month");
    expect(localStorage.getItem("aiflow.usagePeriod")).toBe("month");
  });

  test("loading, an error without data, then an empty period", async () => {
    let answer: () => object | Promise<object> = () => new Promise(() => {});
    await open(() => answer());
    expect(screen.getByText("Loading…")).toBeTruthy();
    answer = () => json({ error: "locked" }, 500);
    await settle(60_000);
    expect(screen.getByRole("alert").textContent).toBe("Could not get the usage: locked");
    expect(screen.queryByText("Loading…")).toBeNull();
    answer = () => report({ rows: [], unpriced: ["new-1"] });
    await settle(60_000);
    expect(screen.queryByRole("alert")).toBeNull();
    expect(screen.getByText("No usage in this period")).toBeTruthy();
    expect(screen.queryByText("Total")).toBeNull();
    expect(screen.getByText(/No price \(not in the total\): new-1/)).toBeTruthy();
  });

  test("the total has the tokens of the rows and the cost of the service", async () => {
    await open();
    const cells = within(row("^Total")).getAllByRole("cell").map((cell) => cell.textContent);
    expect(cells[2]).toBe("4");
    expect(cells[4]).toBe("4 k");
    expect(cells.at(-1)).toBe("$3.00");
  });
});

describe("the table of the server", () => {
  function state(): PanelState {
    const state = fixture("board", "server");
    const [first, second, third] = state.projects;
    for (const project of state.projects) Object.assign(project, { usage: {}, cost: null, unpriced: [], tasks: [], coordinator: null });
    const old = { ...fixture("board").projects.at(-1)!.tasks![0]!, id: "old", updated_at: "2026-01-01T00:00:00Z", usage: { "claude-opus-5-5": used(100) } };
    Object.assign(first!, { usage: { "claude-opus-5-5": used(300, 3), "claude-haiku-5-5": used(900, 1) }, cost: 4, tasks: [old, { ...old, id: "new", updated_at: "2026-02-01T00:00:00Z" }] });
    Object.assign(second!, { usage: { "claude-opus-5-5": used(100, null) }, cost: null, unpriced: ["claude-opus-5-5"], coordinator: { usage: { "claude-opus-5-5": used(100, null) } } });
    third!.tasks = [{ ...old, usage: {} }];
    return state;
  }

  test("only projects with usage, the newest task first, models by their output", () => {
    const usage = serverUsage(state(), "name");
    expect(usage.projects.map(({ name }) => name)).toEqual(["office / analytics", "laptop / billing-worker"]);
    expect(usage.projects[0]!.tasks.map(({ id }) => id)).toEqual(["new", "old"]);
    expect(usage.projects[0]!.byModel.map(({ model }) => model)).toEqual(["claude-haiku-5-5", "claude-opus-5-5"]);
    expect(usage.projects[1]!.byModel).toEqual([]);
    expect(usage.unpriced).toEqual(["claude-opus-5-5"]);
  });

  test("a model without a price in one project has none in the total", () => {
    const { total, byModel } = serverUsage(state(), "name");
    expect(total).toMatchObject({ output: 1300, cost: 4 });
    expect(byModel.map(({ model, usage }) => [model, usage.output, usage.cost])).toEqual([["claude-haiku-5-5", 900, 1], ["claude-opus-5-5", 400, null]]);
  });

  test("one project needs no total", () => {
    const one = state();
    one.projects.length = 1;
    expect(serverUsage(one, "name")).toMatchObject({ total: null, byModel: [] });
  });

  test("the server is not asked for a report; a closed project stays closed after a snapshot and a new visit", async () => {
    const panel = await openSection(UsagePage, {}, { mode: "server", tab: "usage", state });
    expect(screen.queryByRole("alert")).toBeNull();
    expect(screen.queryByText("Limits")).toBeNull();
    await press(/analytics/);
    await nextState(panel);
    expect(button(/analytics/).getAttribute("aria-expanded")).toBe("false");
    expect(JSON.parse(localStorage.getItem("aiflow.usageClosed")!)).toEqual([panel.store.state!.projects[0]!.key]);
  });

  test("no usage at all", async () => {
    await openSection(UsagePage, {}, { mode: "server", tab: "usage", state: () => fixture("noprojects", "server") });
    expect(screen.getByText("No token usage yet.")).toBeTruthy();
  });
});
