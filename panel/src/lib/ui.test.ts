import { afterEach, beforeEach, describe, expect, test, vi } from "vitest";
import { fixture } from "../fixtures/index.ts";
import { collapse, move, stackOf } from "../kit/dock.ts";
import { toHex } from "./desktop.ts";
import { cacheHit, duration, money, number, rowMoney, shortModel, time, tokens } from "./format.ts";
import { pl, plRu, setLang, T } from "./lang.svelte.ts";
import { isEnded, lastMerged } from "./tasks.ts";
import { clampColumn, sessionPanelId, sortProjects, Ui } from "./ui.svelte.ts";

beforeEach(() => {
  localStorage.clear();
  setLang("en");
});

describe("tabs", () => {
  test("the address wins over the saved tab, an unknown one is ignored", () => {
    localStorage.setItem("takt.tab", "usage");
    expect(new Ui("local", "#events").tab).toBe("events");
    expect(new Ui("local", "#nothing").tab).toBe("usage");
    localStorage.setItem("takt.tab", "nothing");
    expect(new Ui("local").tab).toBe("tasks");
  });

  test("a tab of the other mode does not open", () => {
    localStorage.setItem("takt.tab", "stats");
    expect(new Ui("server").tab).toBe("tasks");
    expect(new Ui("local", "#nodes").tab).toBe("stats");
    const ui = new Ui("local");
    ui.showTab("audit");
    expect(ui.tab).toBe("stats");
  });

  test("the shown tab is in the address and saved", () => {
    new Ui("local").showTab("settings");
    expect(location.hash).toBe("#settings");
    expect(localStorage.getItem("takt.tab")).toBe("settings");
  });
});

describe("the tabs of the plugins", () => {
  const plugin = (id: string, tab = true) => ({ id, name: id, version: "1.0.0", state: "running", ...(tab && { tab: {} }) });
  const state = (...app_plugins: ReturnType<typeof plugin>[]) => ({ ...fixture("board"), app_plugins });
  const listed = (ui: Ui) => ui.tabs.filter((tab) => tab.startsWith("plugin:"));

  test("they stand before the settings while the plugins with a page are there", () => {
    const ui = new Ui("local");
    ui.follow(state(plugin("acme"), plugin("quiet", false), plugin("board")));
    expect(ui.tabs).toEqual(["tasks", "usage", "stats", "events", "plugin:acme", "plugin:board", "settings"]);
    ui.follow(state(plugin("board")));
    expect(listed(ui)).toEqual(["plugin:board"]);
    ui.follow(fixture("board"));
    expect(listed(ui)).toEqual([]);
    expect(listed(new Ui("local"))).toEqual([]);
  });

  test.each(["address", "saved"])("one from the %s opens before the first state and stays", (from) => {
    if (from === "saved") localStorage.setItem("takt.tab", "plugin:acme");
    const ui = new Ui("local", from === "address" ? "#plugin:acme" : "");
    expect(ui.tab).toBe("plugin:acme");
    ui.follow(state(plugin("acme")));
    expect(ui.tab).toBe("plugin:acme");
  });

  test("without its plugin the tasks open, and the choice stays saved", () => {
    const ui = new Ui("local");
    ui.follow(state(plugin("acme")));
    ui.showTab("plugin:acme");
    ui.follow(state());
    expect(ui.tab).toBe("tasks");
    expect(localStorage.getItem("takt.tab")).toBe("plugin:acme");
    ui.showTab("plugin:acme");
    expect(ui.tab).toBe("tasks");
  });

  test("the server has none", () => {
    const ui = new Ui("server", "#plugin:acme");
    expect(ui.tab).toBe("tasks");
    ui.follow({ ...fixture("board", "server"), app_plugins: [plugin("acme")] });
    expect(listed(ui)).toEqual([]);
  });
});

describe("the layout of the panels", () => {
  afterEach(() => vi.unstubAllGlobals());
  const wide = () => vi.stubGlobal("innerWidth", 1920);
  const narrow = () => vi.stubGlobal("innerWidth", 1200);
  const right = (ui: Ui) => stackOf(ui.layout, "steps")!;
  const saved = () => localStorage.getItem("takt.dock");

  test("the first start takes the width and the strip of the earlier column", () => {
    expect(right(new Ui("local"))).toMatchObject({ kind: "stack", panels: ["steps", "board"], active: "steps" });
    localStorage.setItem("takt.sideW", '{"steps":420}');
    expect(right(new Ui("local"))).toMatchObject({ size: 420 });
    localStorage.setItem("takt.sideW", '{"steps":420,"con":700}');
    localStorage.setItem("takt.stepsRail", "1");
    const ui = new Ui("local");
    expect(right(ui)).toMatchObject({ size: 700, collapsed: true });
    expect(ui.defaultLayout).toEqual({ kind: "split", dir: "row", items: [
      { kind: "stack", panels: ["projects"], active: "projects" },
      { kind: "stack", panels: ["tabs"], active: "tabs" },
      { kind: "stack", panels: ["steps", "board"], active: "steps" },
    ] });
    expect(saved()).toBeNull();
  });

  test("it is saved with its version; another version and a broken value give the default", () => {
    wide();
    const ui = new Ui("local");
    ui.layout = move(ui.layout, ["steps"], { to: "edge", side: "bottom" });
    expect(JSON.parse(saved()!)).toMatchObject({ v: 2 });
    expect(new Ui("local").layout).toEqual(ui.layout);
    localStorage.setItem("takt.dock", saved()!.replace('"v":2', '"v":3'));
    expect(new Ui("local").layout).toEqual(ui.defaultLayout);
    localStorage.setItem("takt.dock", "{");
    expect(new Ui("local").layout).toEqual(ui.defaultLayout);
  });

  test("a panel that something asks for shows from a collapsed and from a covered place", () => {
    wide();
    const ui = new Ui("local");
    ui.layout = collapse(ui.layout, "steps");
    ui.showPanel("board");
    expect(right(ui)).toEqual({ kind: "stack", panels: ["steps", "board"], active: "board" });
    expect(ui).toMatchObject({ console: true, drawer: false });
    ui.showPanel("steps");
    expect(right(ui).active).toBe("steps");
  });

  test("in a narrow window it opens the drawer, and the places of the wide one stay", () => {
    wide();
    const ui = new Ui("local");
    ui.layout = collapse(ui.layout, "steps");
    narrow();
    ui.showPanel("tabs");
    expect(ui).toMatchObject({ console: true, drawer: true });
    expect(ui.column).toMatchObject({ active: "tabs", size: 760 });
    expect(right(ui)).toMatchObject({ active: "steps", collapsed: true });
    ui.expanded = "tabs";
    expect(ui.column.size).toBeUndefined();
    ui.column = { ...ui.column, active: "steps" };
    expect(ui).toMatchObject({ console: false, expanded: null });
    ui.column = { ...ui.column, size: 5000 };
    expect(ui.column.size).toBe(1200);
    ui.column = { ...ui.column, size: undefined };
    expect(ui.column.size).toBe(400);
  });

  test("the expanded tabs are not a part of it, and they come back on top", () => {
    wide();
    const ui = new Ui("local");
    ui.showPanel("tabs");
    ui.expanded = "tabs";
    const before = saved();
    ui.showPanel("tabs");
    expect(ui).toMatchObject({ console: true, expanded: "tabs" });
    expect(saved()).toBe(before);
    ui.showPanel("steps");
    ui.expanded = null;
    expect(stackOf(ui.layout, "tabs")!.active).toBe("tabs");
  });

  describe("a session with a place of its own", () => {
    const one = sessionPanelId("t|shop-api|csv-export");
    const two = sessionPanelId("h");
    function place(ids = [one]): Ui {
      wide();
      const ui = new Ui("local");
      ui.layout = move(ui.layout, ids, { to: "edge", side: "bottom" });
      return ui;
    }

    test("its place comes back after a load", () => {
      const { layout } = place([one, two]);
      const ui = new Ui("local");
      expect(ui.layout).toEqual(layout);
      expect([ui.places, ui.isPlaced(one)]).toEqual([[one, two], true]);
    });

    test("a tab that closed leaves the layout, and the default one has none", () => {
      const ui = place([one, two]);
      ui.freePlaces([one]);
      expect(ui.places).toEqual([two]);
      expect(new Ui("local").places).toEqual([two]);
      ui.layout = ui.defaultLayout;
      expect([ui.places, ui.isPlaced(two)]).toEqual([[], false]);
    });

    test("expanded over the board and back; the saved layout does not know it", () => {
      const ui = place([one, two]);
      ui.showPanel(two);
      const before = saved();
      ui.expanded = one;
      expect([ui.isOnTop(one), ui.isOnTop(two), ui.console]).toEqual([true, false, false]);
      expect(saved()).toBe(before);
      expect(new Ui("local").expanded).toBeNull();
      ui.expanded = null;
      expect(stackOf(ui.layout, one)!.active).toBe(one);
      ui.expanded = one;
      ui.freePlaces([one]);
      expect(ui.expanded).toBeNull();
    });

    test("in a narrow window it is in the tabs, and its place is back with the width", () => {
      const ui = place();
      const { layout } = ui;
      narrow();
      expect([ui.isPlaced(one), ui.isOnTop(one)]).toEqual([false, false]);
      ui.showPanel(one);
      expect(ui).toMatchObject({ console: true, drawer: true });
      wide();
      expect(ui.layout).toEqual(layout);
      expect([ui.isPlaced(one), ui.isOnTop(one)]).toEqual([true, true]);
    });
  });

  test("after a load the last time decides what is on top only without a saved layout", () => {
    wide();
    const ui = new Ui("local");
    ui.layout = move(ui.layout, ["tabs"], { to: "stack", panel: "steps" });
    ui.showPanel("steps");
    const next = new Ui("local");
    next.restoreConsole(false);
    expect(next.console).toBe(false);
  });

  test("the drawer is never under 300 px and not wider than the window", () => {
    expect(clampColumn(900, 1200, "con")).toBe(900);
    expect(clampColumn(1500, 1200, "con")).toBe(1200);
    expect(clampColumn(100, 1200, "con")).toBe(300);
    expect(clampColumn(500, 280, "steps")).toBe(300);
  });

  test("next to the preview the width leaves 360 px for it, and the place of the list only where the list is", () => {
    expect(clampColumn(460, 1440, "preview")).toBe(460);
    expect(clampColumn(1500, 1440, "preview")).toBe(1440 - 312 - 360);
    expect(clampColumn(900, 1200, "preview")).toBe(1200 - 312 - 360);
    expect(clampColumn(900, 1199, "preview")).toBe(1199 - 360);
    expect(clampColumn(900, 861, "preview")).toBe(861 - 360);
  });

  test("the preview puts the column beside the page in a narrower window, and a header tab takes its place back", () => {
    const ui = new Ui("local");
    let open = true;
    ui.previewShown = () => open;
    ui.leavePreview = () => { open = false; };
    const at = (width: number) => {
      vi.stubGlobal("innerWidth", width);
      return [ui.beside, ui.projectsShown, ui.columnKind];
    };
    ui.showPanel("tabs");
    expect(at(1440)).toEqual([true, true, "preview"]);
    expect(at(1200)).toEqual([true, true, "preview"]);
    expect(at(1199)).toEqual([true, false, "preview"]);
    expect(at(861)).toEqual([true, false, "preview"]);
    expect(at(860)).toEqual([false, false, "con"]);
    at(1000);
    ui.drawer = true;
    ui.showTab("tasks");
    expect(open).toBe(false);
    expect(ui).toMatchObject({ beside: false, projectsShown: true, columnKind: "con", drawer: false });
    expect(at(1439)[0]).toBe(false);
    expect(at(1440)[0]).toBe(true);
  });

  test("the widths of steps and consoles are separate and saved; a broken value gives the default", () => {
    localStorage.setItem("takt.sideW", '{"steps":420,"con":"wide"}');
    const ui = new Ui("local");
    expect(ui.widths).toEqual({ steps: 420 });
    ui.setWidth("con", 700);
    ui.setWidth("preview", 500);
    ui.setWidth("steps", null);
    ui.saveWidths();
    expect(new Ui("local").widths).toEqual({ con: 700, preview: 500 });
    localStorage.setItem("takt.sideW", "{");
    expect(new Ui("local").widths).toEqual({});
  });
});

test("without localStorage the page has its defaults", () => {
  vi.spyOn(Storage.prototype, "getItem").mockImplementation(() => { throw new Error("denied"); });
  vi.spyOn(Storage.prototype, "setItem").mockImplementation(() => { throw new Error("denied"); });
  const ui = new Ui("local");
  ui.showTab("events");
  expect(ui).toMatchObject({ tab: "events", project: "", console: false, projectSort: "name", layout: ui.defaultLayout });
});

test("a project and a group exclude each other; a lost one gives all projects", () => {
  const state = fixture("board");
  const ui = new Ui("local");
  ui.select({ group: state.project_groups![0]!.id });
  ui.select({ project: state.projects[0]!.key });
  expect(ui).toMatchObject({ project: state.projects[0]!.key, group: "" });
  ui.follow(state);
  expect(ui.project).not.toBe("");
  state.projects.shift();
  ui.follow(state);
  expect(ui.project).toBe("");
});

test("selecting a project or group does not switch current steps scope, and the choice persists", () => {
  const ui = new Ui("local");
  expect(ui.scoped).toBe(false);
  ui.select({ project: "alpha" });
  expect(ui.scoped).toBe(false);
  ui.select({ group: "g1" });
  expect(ui.scoped).toBe(false);

  ui.scoped = true;
  expect(new Ui("local").scoped).toBe(true);
  ui.select({ project: "beta" });
  expect(ui.scoped).toBe(true);

  ui.select(null);
  expect(ui.scoped).toBe(false);
  expect(new Ui("local").scoped).toBe(false);
});

test("projects by name, and by the newest change with empty ones at the end", () => {
  const [a, b, c] = fixture("board").projects.filter((project) => project.tasks?.length);
  Object.assign(a!, { name: "Beta", key: "1" });
  Object.assign(b!, { name: "alpha", key: "2", tasks: [] });
  Object.assign(c!, { name: "gamma", key: "3" });
  for (const task of a!.tasks!) task.state_at = "2026-01-01T00:00:00Z";
  for (const task of c!.tasks!) task.state_at = "2026-02-01T00:00:00Z";
  const names = (sort: "name" | "status") => sortProjects([a!, b!, c!], sort).map((project) => project.name);
  expect(names("name")).toEqual(["alpha", "Beta", "gamma"]);
  expect(names("status")).toEqual(["gamma", "Beta", "alpha"]);
});

test("the last live task that merged is named, only when nothing else is live", () => {
  const before = fixture("board");
  const live = before.projects.flatMap((project) => project.tasks ?? []).filter((task) => !isEnded(task));
  const now = structuredClone(before);
  const finish = (count: number) => {
    let left = count;
    for (const project of now.projects) for (const task of project.tasks ?? []) if (!isEnded(task) && left-- > 0) Object.assign(task, { state: "merged", scripts_pending: false });
  };
  finish(live.length - 1);
  expect(lastMerged(before, now)).toBeNull();
  finish(1);
  expect(lastMerged(before, now)).toBe(live.at(-1)!.id);
  expect(lastMerged(now, now)).toBeNull();
  expect(lastMerged(null, now)).toBeNull();
});

describe("language and format", () => {
  test("Russian plurals", () => {
    const word = (n: number) => plRu(n, "задача", "задачи", "задач");
    expect([0, 1, 2, 4, 5, 11, 12, 14, 21, 22, 25, 101, 111].map(word)).toEqual(
      ["задач", "задача", "задачи", "задачи", "задач", "задач", "задач", "задач", "задача", "задачи", "задач", "задача", "задач"]);
    expect([pl(1, "task", "tasks"), pl(0, "task", "tasks")]).toEqual(["task", "tasks"]);
  });

  test("T and the numbers follow the language", () => {
    expect([T("да", "yes"), number(1234567), duration(45)]).toEqual(["yes", "1,234,567", "45 min"]);
    setLang("ru");
    expect([T("да", "yes"), number(1234567).replace(/\s/g, " "), duration(45)]).toEqual(["да", "1 234 567", "45 мин"]);
  });

  test("tokens, money and durations", () => {
    expect([tokens(950), tokens(12_400), tokens(3_440_000), tokens(null)]).toEqual(["950", "12k", "3.4M", "0"]);
    expect([money(0), money(0.004), money(1.5), money(250), money(null)]).toEqual(["$0", "$0.004", "$1.50", "$250", "—"]);
    for (const wrong of ["12", "<u>7</u>", true, [7], { a: 7 }, NaN, undefined])
      expect([number(wrong), tokens(wrong), money(wrong), rowMoney(wrong)]).toEqual(["0", "0", "—", "—"]);
    expect([rowMoney(0.31), rowMoney(0.004)]).toEqual(["$0.31", "$0.004"]);
    expect([duration(0.4), duration(150), duration(4320)]).toEqual(["under a minute", "2.5 h", "3.0 d"]);
    expect([cacheHit({ input: 10, cache_read: 80, cache_write: 10 }), cacheHit(null)]).toEqual(["80%", "—"]);
    expect(shortModel("claude-large-4")).toBe("large-4");
  });

  test("a time of today is a clock, another day is a date, a broken one is empty", () => {
    const today = new Date();
    today.setHours(9, 5);
    expect(time(today.toISOString())).toBe("09:05");
    expect(time("2020-03-04T10:00:00Z")).toMatch(/4 Mar/);
    expect([time("nonsense"), time(null)]).toEqual(["", ""]);
  });

  test("a painted colour becomes #RRGGBB", () => {
    expect(toHex("rgb(26, 33, 28)")).toBe("#1A211C");
    expect(toHex("rgba(255, 255, 255, 1)")).toBe("#FFFFFF");
  });
});
