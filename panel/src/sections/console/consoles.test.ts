import { tick } from "svelte";
import { afterEach, beforeEach, describe, expect, test, vi } from "vitest";
import { collapse, move, stackOf } from "../../kit/dock.ts";
import { toasts } from "../../kit/toast.svelte.ts";
import { json } from "../../fixtures/index.ts";
import { setLang } from "../../lib/lang.svelte.ts";
import type { SessionPanelId } from "../../lib/ui.svelte.ts";
import { ROLES, senderOf } from "./chat/roles.ts";
import type { AskEvent } from "./chat/types.ts";
import { headRole } from "./info.ts";
import { getConsoles, type Consoles } from "./consoles.svelte.ts";
import { openCoordinator, openedSession, openProjectChat, openSession } from "./index.ts";
import type { Tab } from "./tab.svelte.ts";
import { event, history, resetPage, Service, settle, terminal } from "./testing/service.ts";
import { page, terminals } from "./testing/xterm.ts";

vi.mock("./terminal/xterm.ts", () => import("./testing/xterm.ts"));

let service: Service;
let consoles: Consoles;
let stop: (() => void) | undefined;
beforeEach(() => {
  resetPage();
  setLang("en");
  service = new Service();
});
afterEach(() => {
  stop?.();
  stop = undefined;
  vi.unstubAllGlobals();
  vi.useRealTimers();
});

const saved = () => JSON.parse(localStorage.getItem("takt.consoles")!);
const save = (tabs: object[], more = {}) => localStorage.setItem("takt.consoles", JSON.stringify({ tabs, active: null, wide: false, mode: "tabs", ...more }));
const savedTab = (task: string | null, more = {}) =>
  ({ project: "shop-api", task, sid: task && `c-${task}-work`, terminal: task && `t-${task}`, kind: "attach", role: null, live: true, pinned: false, ...more });
const keys = () => consoles.tabs.map((tab) => tab.task ?? tab.project);
const tabOf = (task: string) => consoles.get(`t|shop-api|${task}`) as Tab;
const events = () => service.calls.filter((call) => call.route === "POST /api/panel-log").flatMap((call) => call.body.lines as { ev: string; tab: string }[]);

/** The page opens; the state has come before the consoles start, as the frame does it. */
async function start(state = true) {
  if (state) await service.panel.store.load();
  consoles = getConsoles(service.panel);
  stop = consoles.start();
  await settle(500); // other windows have half a second to answer
}
/** Actions open a terminal `t-<task>` that the service then lists. */
function openTerminals() {
  service.action = (body) => {
    const task = (body.id as string | undefined) ?? null;
    const id = `t-${task ?? (body.home ? "home" : body.project)}`;
    const info = terminal(id, task, { kind: task ? "attach" : "coordinator", project: body.home ? "~home" : String(body.project), ...(body.sid ? { sid: String(body.sid) } : {}) });
    service.terminals = [...service.terminals!.filter((one) => one.id !== id), info];
    return { terminal: id, kind: info.kind, sid: info.sid };
  };
}
async function open(task: string) {
  openSession(service.panel, "shop-api", task);
  await settle();
  service.connections.openSockets.at(-1)!.accept();
  await tick();
}

describe("opening from other sections", () => {
  beforeEach(openTerminals);

  test("a session shows in its panel, also when this one is collapsed or covered", async () => {
    await start();
    const { ui } = service.panel;
    ui.layout = collapse(move(ui.layout, ["tabs"], { to: "stack", panel: "steps" }), "steps");
    await open("cache-cart-totals");
    expect(stackOf(ui.layout, "tabs")).toEqual({ kind: "stack", panels: ["steps", "board", "tabs"], active: "tabs" });
    expect([ui.console, ui.drawer, ui.consoles]).toEqual([true, false, 1]);
    expect(openedSession(service.panel, "shop-api", "cache-cart-totals")).toBe("work");
    expect(service.actions).toEqual([{ action: "open_session", project: "shop-api", id: "cache-cart-totals", sid: "c-cache-cart-totals-work", target: "panel" }]);
    ui.showPanel("steps");
    expect(openedSession(service.panel, "shop-api", "cache-cart-totals")).toBe("");
    openSession(service.panel, "shop-api", "cache-cart-totals", "work");
    expect(ui.console).toBe(true);
    expect(openedSession(service.panel, "shop-api", "cache-cart-totals")).toBe("work");
    expect(service.actions).toHaveLength(1); // it is open already
  });

  test("openedSession clears when another task opens in Tabs and stays for tabs shown side by side", async () => {
    await start();
    await open("cache-cart-totals");
    expect(openedSession(service.panel, "shop-api", "cache-cart-totals")).toBe("work");
    await open("csv-export");
    expect(openedSession(service.panel, "shop-api", "cache-cart-totals")).toBe("");
    expect(openedSession(service.panel, "shop-api", "csv-export")).toBe("work");
    consoles.select(tabOf("cache-cart-totals"));
    expect(openedSession(service.panel, "shop-api", "cache-cart-totals")).toBe("work");
    expect(openedSession(service.panel, "shop-api", "csv-export")).toBe("");
    place("csv-export");
    expect(openedSession(service.panel, "shop-api", "cache-cart-totals")).toBe("work");
    expect(openedSession(service.panel, "shop-api", "csv-export")).toBe("work");
  });

  test("the answer to a planner that asks during the discussion opens the planner, not the later reviewer of the plan", async () => {
    const task = service.task("cache-cart-totals");
    const plan = service.items(task.id).find((item) => item.key === "plan")!;
    Object.assign(task, { state: "plan_review", stage: 2, session: { role: "planner", id: plan.sid, state: "blocked", waiting: true } });
    task.session_steps.items = [{ ...plan, step: 1, state: "waiting" }, { ...plan, key: "review", kind: "reviewer", role: "reviewer", sid: "ses-review", step: 1, state: "ended" }];
    await start();
    await open(task.id);
    expect(service.actions).toEqual([{ action: "open_session", project: "shop-api", id: task.id, sid: plan.sid, target: "panel" }]);
  });

  test("in a narrow window the drawer opens", async () => {
    vi.stubGlobal("innerWidth", 800);
    await start();
    await open("cache-cart-totals");
    expect(service.panel.ui.drawer).toBe(true);
  });

  test("the coordinators: the shared one and the one of a project", async () => {
    await start();
    openCoordinator(service.panel);
    expect(keys()).toEqual(["~home"]); // before the service answers
    await settle();
    expect(service.panel.ui.coordinator).toBe(true);
    openProjectChat(service.panel, "shop-api");
    await settle();
    expect(keys()).toEqual(["~home", "shop-api"]);
    expect(service.panel.ui.coordinator).toBe(false);
    expect(service.actions).toEqual([
      { action: "open_orchestrator", home: true, target: "panel" }, { action: "open_orchestrator", project: "shop-api", target: "panel" },
    ]);
  });

  test("an ended session waits for “Continue”: opening it would start it", async () => {
    await start();
    openSession(service.panel, "shop-api", "cache-cart-totals", "plan");
    await settle();
    expect(service.actions).toEqual([]);
    expect(tabOf("cache-cart-totals").state).toBe("exited");
    consoles.openAgain(tabOf("cache-cart-totals"));
    await settle();
    expect(service.actions.at(-1)).toMatchObject({ action: "open_session", sid: "c-cache-cart-totals-plan" });
  });

  test("a failure says why", async () => {
    await start();
    service.action = () => json({ error: "no such task" }, 400);
    openSession(service.panel, "shop-api", "cache-cart-totals");
    await settle();
    expect(toasts.text).toBe("The console did not open: no such task");
    expect(keys()).toEqual([]);
  });

  test("a terminal that does not load while the service is down can be tried again", async () => {
    await start();
    service.action = () => ({ terminal: "t-one", kind: "attach" });
    service.terminals = null;
    page.fails = true;
    openSession(service.panel, "shop-api", "cache-cart-totals");
    await settle();
    const tab = tabOf("cache-cart-totals");
    expect(tab.conn).toBe("error"); // not "stale": a reload would not help
    page.fails = false;
    await tab.connect();
    service.connections.openSockets[0]!.accept();
    expect(tab.conn).toBe("open");
  });

  test("a tab that closed before the answer takes its terminal with it", async () => {
    await start();
    let answer = (_: object) => undefined as void;
    service.action = () => new Promise((resolve) => (answer = resolve));
    openCoordinator(service.panel);
    await settle();
    void consoles.close(consoles.tabs[0]!);
    answer({ terminal: "t-late", kind: "coordinator" });
    await settle();
    expect(service.closed).toEqual(["t-late"]);
    expect(keys()).toEqual([]);
    expect(service.connections.sockets).toHaveLength(0);
  });

  test.each([
    ["its own terminal", "t-late", ["t-late"]],
    ["the same terminal", "t-new", []],
  ])("a tab that closed and opened again before the answers; the first one brings %s", async (_, first, closed) => {
    await start();
    const answers: ((body: object) => void)[] = [];
    service.action = () => new Promise((resolve) => answers.push(resolve));
    openCoordinator(service.panel);
    await settle();
    void consoles.close(consoles.tabs[0]!);
    openCoordinator(service.panel);
    await settle();
    answers[0]!({ terminal: first, kind: "coordinator" });
    await settle();
    answers[1]!({ terminal: "t-new", kind: "coordinator" });
    await settle();
    expect(service.closed).toEqual(closed);
    expect(consoles.tabs.map((tab) => [tab.terminal, tab.state])).toEqual([["t-new", "running"]]);
  });

  test("the coordinator opens by itself when the user has trusted the folder, one time", async () => {
    await start();
    let trusted = false;
    service.action = ({ action }) => (action === "home_trusted" ? { trusted } : { terminal: "t-trust", kind: "trust", trust: true });
    openCoordinator(service.panel);
    await settle(4000);
    trusted = true;
    await settle(2000);
    await settle(10_000);
    const asked = service.actions.map((body) => body.action);
    expect(asked.filter((action) => action === "open_orchestrator")).toHaveLength(2);
    expect(asked.filter((action) => action === "home_trusted")).toHaveLength(3);
  });
});

describe("the list of tabs", () => {
  beforeEach(openTerminals);
  const openThree = async () => {
    await start();
    for (const task of ["cache-cart-totals", "csv-export", "dark-mode"]) await open(task);
  };

  test("closing ends the terminal, shows the neighbour and leaves nothing open", async () => {
    await openThree();
    await consoles.close(tabOf("dark-mode"));
    expect(service.closed).toEqual(["t-dark-mode"]);
    expect(service.actions.map((body) => body.action)).toEqual(["open_session", "open_session", "open_session"]); // the session itself goes on
    expect(consoles.active?.task).toBe("csv-export");
    await consoles.close(tabOf("csv-export"));
    await consoles.close(tabOf("cache-cart-totals"));
    await tick();
    expect(service.connections.openSockets).toHaveLength(0);
    expect(terminals.every((term) => term.disposed)).toBe(true);
    expect(service.panel.ui.console).toBe(true); // the panel says that nothing is open
    expect(saved()).toEqual({ tabs: [], active: null, wide: false, mode: "tabs" });
  });

  test("pinned tabs stand first and stay when the others close", async () => {
    await openThree();
    consoles.togglePin(tabOf("dark-mode"));
    consoles.togglePin(tabOf("csv-export"));
    expect(keys()).toEqual(["dark-mode", "csv-export", "cache-cart-totals"]);
    consoles.togglePin(tabOf("dark-mode"));
    expect(keys()).toEqual(["csv-export", "dark-mode", "cache-cart-totals"]);
    consoles.closeOthers(tabOf("cache-cart-totals"));
    await settle();
    expect(keys()).toEqual(["csv-export", "cache-cart-totals"]);
    expect(consoles.active?.task).toBe("cache-cart-totals");
  });

  test("the storage follows, also when another panel covers the tabs", async () => {
    await start();
    await open("cache-cart-totals");
    const { ui } = service.panel;
    ui.expanded = "tabs";
    await tick();
    expect(saved()).toEqual({
      tabs: [{ project: "shop-api", task: "cache-cart-totals", sid: "c-cache-cart-totals-work", terminal: "t-cache-cart-totals", kind: "attach", role: null, live: true, pinned: false, unfinished: false }], // until the next state
      active: "t|shop-api|cache-cart-totals", wide: true, mode: "tabs",
    });
    ui.expanded = null;
    ui.layout = move(ui.layout, ["tabs"], { to: "stack", panel: "steps" });
    ui.showPanel("steps");
    await tick();
    expect(saved()).toMatchObject({ active: null, wide: false, mode: "steps" });
    ui.showPanel("tabs");
    await tick();
    expect(saved()).toMatchObject({ active: "t|shop-api|cache-cart-totals", mode: "tabs" });
  });
});

/** Docks the sessions of these tasks, each in a place of its own at the bottom. */
function place(...tasks: string[]): void {
  const { ui } = service.panel;
  for (const task of tasks) ui.layout = move(ui.layout, [consoles.panelId(tabOf(task))], { to: "edge", side: "bottom" });
}
const inside = () => consoles.inside.map((tab) => tab.task ?? tab.project);

describe("sessions with places of their own", () => {
  const [CART, CSV, DARK] = ["cache-cart-totals", "csv-export", "dark-mode"] as const;
  beforeEach(async () => {
    openTerminals();
    await start();
    for (const task of [CART, CSV, DARK]) await open(task);
  });

  test("one that leaves the tabs gives the top to its neighbour, and both stay on screen; back in, it is on top again", async () => {
    const { ui } = service.panel;
    place(DARK);
    await tick();
    expect([inside(), consoles.top?.task, consoles.active?.task]).toEqual([[CART, CSV], CSV, DARK]);
    expect([CART, CSV, DARK].map((task) => consoles.isShown(tabOf(task)))).toEqual([false, true, true]);
    ui.freePlaces([consoles.panelId(tabOf(DARK))]);
    consoles.putInside([consoles.panelId(tabOf(DARK))], consoles.panelId(tabOf(CSV)));
    await tick();
    expect([keys(), consoles.top?.task]).toEqual([[CART, DARK, CSV], DARK]);
    expect(saved()).toMatchObject({ active: `t|shop-api|${DARK}`, mode: "tabs" });
  });

  test("a drop into the strip leaves the pinned ones first", () => {
    const id = (task: string) => consoles.panelId(tabOf(task));
    consoles.togglePin(tabOf(CART));
    consoles.putInside([id(DARK)], id(CART));
    expect(keys()).toEqual([CART, DARK, CSV]);
    consoles.putInside([id(CART)]);
    expect(keys()).toEqual([CART, DARK, CSV]);
    consoles.togglePin(tabOf(CSV));
    consoles.putInside([id(CSV)], id(CART));
    expect(keys()).toEqual([CSV, CART, DARK]);
  });

  test("the active one is the last that the user picked, and after its end the one on top of the tabs, or another one on screen", async () => {
    const { ui } = service.panel;
    place(CSV, DARK);
    consoles.select(tabOf(DARK));
    expect(consoles.active?.task).toBe(DARK);
    await consoles.close(tabOf(DARK));
    expect(consoles.active?.task).toBe(CART);
    expect(ui.places).toEqual([consoles.panelId(tabOf(CSV))]);
    ui.layout = move(ui.layout, ["tabs"], { to: "stack", panel: "steps" });
    ui.showPanel("steps"); // over the tabs
    expect(consoles.active?.task).toBe(CSV);
    await open(DARK);
    expect([inside(), consoles.active?.task]).toEqual([[CART, DARK], DARK]);
  });

  test("“Close other tabs” leaves them open", async () => {
    place(DARK);
    consoles.closeOthers(tabOf(CART));
    await settle();
    expect(keys()).toEqual([CART, DARK]);
  });

  test("opening one shows it where it stands, also from a collapsed stack that another one covers", async () => {
    const { ui } = service.panel;
    const [csv, dark] = [CSV, DARK].map((task) => consoles.panelId(tabOf(task))) as [SessionPanelId, SessionPanelId];
    place(CSV);
    ui.layout = collapse(move(ui.layout, [dark], { to: "stack", panel: csv }), csv);
    ui.layout = move(ui.layout, ["tabs"], { to: "stack", panel: "steps" });
    ui.showPanel("steps");
    openSession(service.panel, "shop-api", CSV);
    await settle();
    expect(stackOf(ui.layout, csv)).toMatchObject({ panels: [csv, dark], active: csv });
    expect([ui.isCollapsed(csv), consoles.isShown(tabOf(CSV)), consoles.active?.task]).toEqual([false, true, CSV]);
    expect(ui.console).toBe(false); // the steps stay
    expect(service.actions).toHaveLength(3); // it was open already
  });

  test("it takes the place of the board and comes back to its own; the storage has only the expanded tabs", async () => {
    const { ui } = service.panel;
    place(DARK);
    const { layout } = ui;
    consoles.toggleWide(tabOf(DARK));
    await tick();
    expect([ui.expanded, consoles.isShown(tabOf(DARK)), consoles.isShown(tabOf(CSV))]).toEqual([consoles.panelId(tabOf(DARK)), true, false]);
    expect(saved().wide).toBe(false);
    consoles.toggleWide(tabOf(DARK));
    expect([ui.expanded, ui.layout]).toEqual([null, layout]);
    consoles.toggleWide(tabOf(CSV));
    await tick();
    expect([ui.expanded, saved().wide]).toEqual(["tabs", true]);
  });

  test("the button of the shared coordinator is pressed while its chat is anywhere on screen", async () => {
    const { ui } = service.panel;
    openCoordinator(service.panel);
    await settle();
    ui.layout = move(ui.layout, [consoles.panelId(consoles.get("h")!)], { to: "edge", side: "bottom" });
    consoles.show(tabOf(CART));
    await tick();
    expect([consoles.active?.task, ui.coordinator]).toEqual([CART, true]);
    ui.layout = ui.defaultLayout;
    ui.showPanel("tabs");
    await tick();
    expect([inside(), consoles.top?.task, ui.coordinator]).toEqual([[CART, CSV, DARK, "~home"], CART, false]);
  });

  test("a window under 1440 px has them all in the tabs, and the places are back with the width", async () => {
    const width = async (value: number) => {
      vi.stubGlobal("innerWidth", value);
      window.dispatchEvent(new Event("resize"));
      await settle();
    };
    place(CSV, DARK);
    consoles.select(tabOf(DARK));
    await width(1439);
    expect([inside(), consoles.top?.task]).toEqual([[CART, CSV, DARK], DARK]);
    consoles.show(tabOf(CSV));
    expect([consoles.top?.task, consoles.active?.task, consoles.isShown(tabOf(DARK))]).toEqual([CSV, CSV, false]);
    await width(1440);
    expect([inside(), consoles.top?.task, consoles.active?.task]).toEqual([[CART], CART, CSV]);
  });

  test("one that goes into a window leaves its place", async () => {
    place(DARK);
    vi.spyOn(window, "open").mockReturnValue({} as Window);
    consoles.tearOff(tabOf(DARK), 700, 500);
    expect([keys(), service.panel.ui.places]).toEqual([[CART, CSV], []]);
  });

  test("after a load the places wait for the tabs, then the ones without a tab go", async () => {
    place(CSV, DARK);
    await tick();
    stop!();
    const before = service.terminals!;
    service = new Service();
    const { ui } = service.panel;
    expect(ui.places).toHaveLength(2);
    service.terminals = before.filter((one) => one.id !== `t-${DARK}`);
    localStorage.setItem("takt.consoles", JSON.stringify({ ...saved(), tabs: saved().tabs.filter((tab: { task: string }) => tab.task !== DARK) }));
    await service.panel.store.load();
    consoles = getConsoles(service.panel);
    stop = consoles.start();
    expect(ui.places).toHaveLength(2);
    await settle(500);
    expect([ui.places, inside()]).toEqual([[consoles.panelId(tabOf(CSV))], [CART]]);
    expect(consoles.isShown(tabOf(CSV))).toBe(true);
  });
});

describe("after a reload", () => {
  test("the tabs come back as they were, pinned first; no panel moves", async () => {
    save([savedTab("cache-cart-totals"), savedTab("csv-export", { pinned: true })], { active: "t|shop-api|cache-cart-totals", wide: true });
    service.terminals = [terminal("t-cache-cart-totals", "cache-cart-totals"), terminal("t-csv-export", "csv-export"), terminal("t-dark-mode", "dark-mode")];
    const { ui } = service.panel;
    ui.layout = collapse(ui.layout, "steps");
    const { layout } = ui;
    vi.stubGlobal("innerWidth", 800);
    await start();
    expect(keys()).toEqual(["csv-export", "cache-cart-totals", "dark-mode"]); // the last one was opened elsewhere
    expect(consoles.active?.task).toBe("cache-cart-totals");
    expect(service.connections.openSockets).toHaveLength(3);
    expect([ui.console, ui.expanded, ui.drawer]).toEqual([true, "tabs", false]);
    expect(ui.layout).toBe(layout);
    expect(service.actions).toEqual([]);
  });

  test("the desktop app counts what the user opens, not the tabs that come back", async () => {
    const projectOpened = vi.fn();
    service = new Service({ desktop: { projectOpened } });
    openTerminals();
    save([savedTab("csv-export")]);
    service.terminals = [terminal("t-csv-export", "csv-export")];
    await start();
    expect(keys()).toEqual(["csv-export"]);
    expect(projectOpened).not.toHaveBeenCalled();
    openProjectChat(service.panel, "shop-api");
    openSession(service.panel, "shop-api", "cache-cart-totals");
    await settle();
    openCoordinator(service.panel); // it belongs to no project
    await settle();
    expect(projectOpened.mock.calls).toEqual([["shop-api"], ["shop-api"]]);
  });

  test("the current steps stay shown, and consoles that appear do not take the column", async () => {
    save([savedTab("cache-cart-totals")], { mode: "steps" });
    service.terminals = [terminal("t-cache-cart-totals", "cache-cart-totals")];
    await start();
    expect(stackOf(service.panel.ui.layout, "steps")?.active).toBe("steps");
    expect(service.panel.ui.consoles).toBe(1);
  });

  test.each(["{broken", "null", "[]", '{"tabs":7}', '{"tabs":[null,{},{"project":""},{"project":5}]}'])("storage with %s gives no tabs", async (text) => {
    localStorage.setItem("takt.consoles", text);
    await start();
    expect(keys()).toEqual([]);
    expect(service.panel.ui.consoles).toBe(0);
  });

  test("two consoles of one task: the running one is shown", async () => {
    service.terminals = [terminal("new", "cache-cart-totals"), terminal("old", "cache-cart-totals", { state: "exited" })];
    await start();
    expect(tabOf("cache-cart-totals").terminal).toBe("new");
  });

  test("a console in a window of its own is no tab; a window that is gone gives it back", async () => {
    save([savedTab("cache-cart-totals"), savedTab("csv-export")]);
    localStorage.setItem("takt.consoles.out", '["t-cache-cart-totals","t-csv-export","t-old"]');
    service.terminals = [terminal("t-cache-cart-totals", "cache-cart-totals"), terminal("t-csv-export", "csv-export")];
    service.connections.onpost = ({ type, terminal }) => {
      if (type === "ping" && terminal === "t-csv-export") service.connections.receive({ type: "here", terminal });
    };
    await start();
    expect(keys()).toEqual(["cache-cart-totals"]);
    expect(localStorage.getItem("takt.consoles.out")).toBe('["t-csv-export"]');
  });
});

describe("after a restart of the service", () => {
  beforeEach(openTerminals);

  test("live sessions open again when the state has come, the shown tab stays", async () => {
    save([savedTab("cache-cart-totals"), savedTab("csv-export"), savedTab("refund-webhook", { sid: "gone" }), savedTab("push-settings", { sid: "c-push-settings-plan", live: false })],
      { active: "t|shop-api|csv-export" });
    service.state.projects.find((project) => project.key === "shop-api")!.sessions_loading = true;
    await start();
    expect(service.actions).toEqual([]); // the service still reads its sessions
    service.state.projects.find((project) => project.key === "shop-api")!.sessions_loading = false;
    await service.tick();
    await service.tick();
    expect(service.actions.map((body) => body.id).sort()).toEqual(["cache-cart-totals", "csv-export"]);
    expect(consoles.active?.task).toBe("csv-export");
    expect(tabOf("cache-cart-totals").state).toBe("running");
    expect(tabOf("refund-webhook").state).toBe("exited");
  });

  test("on the open page: the socket breaks, and the terminal is gone", async () => {
    await start();
    await open("cache-cart-totals");
    await open("csv-export");
    service.panel.ui.layout = move(service.panel.ui.layout, ["tabs"], { to: "stack", panel: "steps" });
    service.panel.ui.showPanel("steps");
    service.terminals = [];
    for (const socket of service.connections.openSockets) socket.drop();
    await settle();
    expect(tabOf("cache-cart-totals").state).toBe("exited");
    await service.tick();
    expect(service.actions).toHaveLength(4);
    expect([tabOf("cache-cart-totals").state, tabOf("csv-export").state]).toEqual(["running", "running"]);
    expect(service.panel.ui.console).toBe(false); // nobody asked for the column
  });

  test("a lost connection to a terminal that still runs waits for “Reconnect”", async () => {
    await start();
    await open("cache-cart-totals");
    service.connections.openSockets[0]!.drop();
    await settle();
    const tab = tabOf("cache-cart-totals");
    expect([tab.state, tab.conn]).toEqual(["running", "error"]);
    void tab.connect();
    await settle();
    service.connections.openSockets[0]!.accept();
    expect(tab.conn).toBe("open");
  });

  test("a service that does not answer is asked again with the next state", async () => {
    await start();
    await open("cache-cart-totals");
    service.terminals = null;
    service.connections.openSockets[0]!.drop();
    await settle();
    expect(tabOf("cache-cart-totals").conn).toBe("error");
    service.terminals = [];
    await service.tick();
    await service.tick();
    expect(tabOf("cache-cart-totals").state).toBe("running");
  });

  test("a program that ended leaves the tab with its code", async () => {
    await start();
    await open("cache-cart-totals");
    const socket = service.connections.openSockets[0]!;
    socket.message({ type: "exit", code: 3 });
    socket.drop();
    await settle();
    expect(tabOf("cache-cart-totals")).toMatchObject({ state: "exited", exitCode: 3, conn: "" });
    expect(service.actions).toHaveLength(1);
  });
});

describe("a tab follows its task", () => {
  beforeEach(openTerminals);

  test("to the session that goes on with the work", async () => {
    await start();
    await open("cache-cart-totals");
    const items = service.items("cache-cart-totals");
    items.at(-1)!.state = "ended";
    items.push({ ...items.at(-1)!, key: "work2", sid: "c-next", state: "working", continues: "c-cache-cart-totals-work" });
    service.action = () => ({ terminal: "t-next", kind: "attach", sid: "c-next", moved: true });
    await service.tick();
    await service.tick();
    expect(service.actions).toHaveLength(2);
    expect(service.closed).toEqual(["t-cache-cart-totals"]);
    expect(tabOf("cache-cart-totals")).toMatchObject({ sid: "c-next", terminal: "t-next", state: "running" });
  });

  test("but not when the user opened its chat while the old terminal closed", async () => {
    await start();
    await open("cache-cart-totals");
    const items = service.items("cache-cart-totals");
    items.at(-1)!.state = "ended";
    items.push({ ...items.at(-1)!, key: "work2", sid: "c-next", state: "working", continues: "c-cache-cart-totals-work" });
    let end = () => undefined as void;
    service.closing = new Promise((resolve) => (end = resolve));
    await service.tick();
    expect(service.closed).toEqual(["t-cache-cart-totals"]);
    service.action = () => ({ kind: "chat", sid: "c-cache-cart-totals-work" });
    void consoles.open("open_session", "shop-api", "cache-cart-totals", "c-cache-cart-totals-work");
    await settle();
    end();
    await settle();
    expect(service.actions).toHaveLength(2);
    expect(tabOf("cache-cart-totals").kind).toBe("chat");
  });

  test("a failed attempt is not made again for the same session", async () => {
    await start();
    await open("dark-mode");
    service.action = () => json({ error: "no" }, 500);
    const socket = service.connections.openSockets[0]!;
    socket.message({ type: "exit", code: 0 });
    socket.drop();
    await settle();
    for (let i = 0; i < 3; i++) await service.tick();
    expect(service.actions).toHaveLength(2);
  });

  test("a task without a session: its tab comes alive when the session starts", async () => {
    await start();
    const session = service.task("cache-cart-totals").session;
    service.task("cache-cart-totals").session = null;
    service.action = () => ({ terminal: null, kind: "none" });
    await service.tick();
    openSession(service.panel, "shop-api", "cache-cart-totals", "work");
    await settle();
    expect(tabOf("cache-cart-totals").state).toBe("none");
    service.panel.ui.layout = move(service.panel.ui.layout, ["tabs"], { to: "stack", panel: "steps" });
    service.panel.ui.showPanel("steps");
    await service.tick();
    expect(service.actions).toHaveLength(1);
    service.task("cache-cart-totals").session = session;
    openTerminals();
    await service.tick();
    expect(tabOf("cache-cart-totals").state).toBe("running");
    expect(service.panel.ui.console).toBe(false);
  });
});

describe("chats", () => {
  const open = () => service.connections.live.openChats.map(({ sid }) => sid);
  const chatTab = { sid: "opencode-5e1a2b3c", terminal: null, kind: "chat", role: "worker", live: false };

  test("every open chat gets its events at once, on screen or not, until its tab closes", async () => {
    const TASKS = ["cache-cart-totals", "search-suggest", "csv-export", "dark-mode"];
    for (const task of TASKS) service.histories[task] = history([]);
    save(TASKS.map((task) => savedTab(task, { ...chatTab, sid: task })), { active: "t|shop-api|csv-export" });
    await start();
    expect(open().sort()).toEqual(TASKS.toSorted());
    expect(consoles.isShown(tabOf("search-suggest"))).toBe(false);
    service.connections.live.openChats.find(({ sid }) => sid === "search-suggest")!.events(event({ kind: "text", text: "late" }));
    expect(tabOf("search-suggest").chat!.events).toHaveLength(1);
    service.panel.ui.showPanel("steps");
    await settle();
    expect(open()).toHaveLength(4);
    expect(service.connections.live.openSockets).toHaveLength(1);
    for (const task of TASKS) await consoles.close(tabOf(task));
    expect(open()).toEqual([]);
    expect(service.closed).toEqual([]); // the sessions go on
  });

  test("a session with a chat opens as a chat", async () => {
    await start();
    service.histories["opencode-5e1a2b3c"] = history([]);
    service.action = () => ({ kind: "chat", sid: "opencode-5e1a2b3c", task: "search-suggest", role: "worker" });
    openSession(service.panel, "shop-api", "search-suggest");
    await settle();
    expect(tabOf("search-suggest")).toMatchObject({ kind: "chat", state: "chat", terminal: null });
    expect(open()).toHaveLength(1);
    expect(service.connections.sockets).toHaveLength(0);
  });

  test("a chat that moves to another CLI stays in its tab, also after a reload", async () => {
    service.histories["opencode-5e1a2b3c"] = history([]);
    service.histories["claude-2"] = history([]);
    save([savedTab("search-suggest", chatTab)], { active: "t|shop-api|search-suggest" });
    await start();
    const { chat } = tabOf("search-suggest");
    service.action = () => ({ sid: "claude-2", moved: "opencode-5e1a2b3c" });
    chat!.text = "look";
    chat!.pickHarness("claude");
    await chat!.setModel("", "");
    await settle();
    expect(consoles.tabs).toHaveLength(1);
    expect(tabOf("search-suggest")).toMatchObject({ kind: "chat", state: "chat", sid: "claude-2", role: "worker" });
    expect(chat).toMatchObject({ sid: "claude-2", text: "look" });
    expect(open()).toEqual(["claude-2"]);

    stop!();
    await start();
    expect(tabOf("search-suggest").sid).toBe("claude-2");
  });

  test("a reviewer with a chat opens as a read-only chat, also by “Continue” and after a reload", async () => {
    const sid = "opencode-000000a2";
    const round = {...service.items("search-suggest")[0]!, kind: "reviewer" as const, role: "reviewer", sid, chat: true, state: "ended" as const };
    service.items("search-suggest").push({ ...round, key: "r1", round: 1 }, { ...round, key: "r2", round: 2 });
    service.histories[sid] = history([]);
    service.action = () => ({ kind: "chat", sid, task: "search-suggest", role: "reviewer" });
    await start();
    openSession(service.panel, "shop-api", "search-suggest", "r1");
    await settle();
    const tab = tabOf("search-suggest");
    expect(tab).toMatchObject({ kind: "chat", sid, role: "reviewer" });
    expect(tab.chat?.readOnly).toBe(true);
    expect(tab.item?.key).toBe("r2"); // the last round of the session
    openSession(service.panel, "shop-api", "search-suggest", "r1");
    await settle();
    expect(service.actions).toHaveLength(1); // it is open already
    consoles.openAgain(tab);
    await settle();
    expect(service.actions.map((action) => action.action)).toEqual(["open_reviewer", "open_reviewer"]);
    expect(await tab.chat!.resume()).toBe(false); // nothing is written to a reviewer
    expect(service.actions).toHaveLength(2);

    stop!();
    await start();
    expect(tabOf("search-suggest").chat?.readOnly).toBe(true);
  });

  test("the chat of a plugin agent is written to, but its model is not changed", async () => {
    const sid = "opencode-000000a3";
    service.histories[sid] = history([]);
    service.action = () => ({ kind: "chat", sid, task: "search-suggest", role: "agent" });
    await start();
    openSession(service.panel, "shop-api", "search-suggest");
    await settle();
    const chat = tabOf("search-suggest").chat!;
    expect([chat.readOnly, chat.ownsModel, chat.switchesModel]).toEqual([false, true, false]);
  });
});

test("a tab of a plugin agent without a session has its role, and its messages come from the queue", () => {
  const tab = { project: "shop-api", task: "brick", state: "none", taskData: { kind: "agent", state: "new" } } as unknown as Tab;
  expect(headRole(tab, { role: "", word: "", tone: "" })).toBe("plugin agent · not started yet");
  expect([ROLES.agent!(), senderOf("agent")]).toEqual(["Plugin agent", "The Takt queue"]);
});

describe("a finished task", () => {
  const TASK = "search-suggest";
  const sid = "opencode-5e1a2b3c";
  const chat = (more = {}) => savedTab(TASK, { sid, terminal: null, kind: "chat", role: "worker", live: false, ...more });
  let on: boolean;
  beforeEach(() => {
    on = true;
    service.histories[sid] = history([]);
    service.action = ({ action }) => (action === "get_machine_settings" ? { console_close_finished: on } : {});
  });
  const finish = (state = "merged") => {
    service.task(TASK).state = state;
    for (const item of service.items(TASK)) item.state = "ended";
  };

  test.each(["merged", "done", "cancelled"])("%s: its tab closes, the neighbour is shown", async (state) => {
    save([savedTab("csv-export"), chat()], { active: `t|shop-api|${TASK}` });
    await start();
    await service.tick();
    expect(keys()).toEqual(["csv-export", TASK]);
    finish(state);
    await service.tick();
    expect(keys()).toEqual(["csv-export"]);
    expect(consoles.active?.task).toBe("csv-export");
  });

  test("the option is off: the tab stays, also when the option comes on later", async () => {
    on = false;
    save([chat()]);
    await start();
    finish();
    await service.tick();
    on = true;
    await service.tick();
    expect(keys()).toEqual([TASK]);
  });

  test("an answered question stays: the answer is in the chat", async () => {
    save([chat()]);
    await start();
    finish("answered");
    await service.tick();
    expect(keys()).toEqual([TASK]);
  });

  test.each(["working", "waiting"] as const)("the tab waits for the scripts after the merge and for a session that is %s", async (state) => {
    save([chat()]);
    await start();
    finish();
    Object.assign(service.task(TASK), { scripts_pending: true });
    await service.tick();
    expect(keys()).toEqual([TASK]);
    Object.assign(service.task(TASK), { scripts_pending: false });
    for (const item of service.items(TASK)) item.state = state;
    await service.tick();
    expect(keys()).toEqual([TASK]);
    finish();
    await service.tick();
    expect(keys()).toEqual([]);
  });

  test("a pinned tab and a tab with an unsent message stay", async () => {
    save([chat({ pinned: true })]);
    await start();
    finish();
    await service.tick();
    expect(keys()).toEqual([TASK]);

    stop!();
    service.task(TASK).state = "in_progress";
    save([chat()]);
    await start();
    tabOf(TASK).chat!.text = "one more thing";
    finish();
    await service.tick();
    expect(keys()).toEqual([TASK]);
  });

  test("a tab with an answer that was not sent stays", async () => {
    const ask = event({ kind: "ask", id: "q1", ask_kind: "question", text: "Which?", options: ["A", "B"] });
    service.histories[sid] = history([ask], { status: "waiting" });
    save([chat()]);
    await start();
    tabOf(TASK).chat!.writeOwn(ask as typeof ask & AskEvent, "mine");
    finish();
    await service.tick();
    expect(keys()).toEqual([TASK]);
  });

  test("a chat that the user opens after the end stays", async () => {
    finish();
    await start();
    service.action = ({ action }) => (action === "get_machine_settings" ? { console_close_finished: true } : { kind: "chat", sid, role: "worker" });
    openSession(service.panel, "shop-api", TASK);
    await settle();
    await service.tick();
    await service.tick();
    expect(keys()).toEqual([TASK]);
  });

  test("it has finished while the panel was closed", async () => {
    save([chat({ unfinished: true })]);
    finish();
    await start();
    await settle();
    expect(keys()).toEqual([]);
  });

  test("a service that does not answer is asked again with the next state", async () => {
    save([chat()]);
    await start();
    const answer = service.action;
    service.action = () => json({ error: "no" }, 500);
    finish();
    await service.tick();
    expect(keys()).toEqual([TASK]);
    service.action = answer;
    await service.tick();
    expect(keys()).toEqual([]);
  });
});

describe("windows", () => {
  beforeEach(openTerminals);

  test("a tab goes into a window and comes back", async () => {
    await start();
    await open("cache-cart-totals");
    const opened = vi.spyOn(window, "open").mockReturnValue({} as Window);
    consoles.tearOff(tabOf("cache-cart-totals"), 700, 200);
    expect(opened).toHaveBeenCalledWith("/terminal/t-cache-cart-totals", "takt-terminal-t-cache-cart-totals", "popup,width=700,height=360");
    expect(keys()).toEqual([]);
    expect(service.closed).toEqual([]);
    expect(localStorage.getItem("takt.consoles.out")).toBe('["t-cache-cart-totals"]');
    service.connections.receive({ type: "dock", ref: "r1", terminal: "t-cache-cart-totals", project: "shop-api", task: "cache-cart-totals", kind: "attach", sid: "s" });
    await settle();
    expect(consoles.active).toMatchObject({ task: "cache-cart-totals", terminal: "t-cache-cart-totals", state: "running" });
    expect(localStorage.getItem("takt.consoles.out")).toBe("[]");
    expect(service.connections.posted.at(-1)).toEqual({ type: "docked", ref: "r1", terminal: "t-cache-cart-totals" });
  });

  test("a blocked window leaves the tab", async () => {
    await start();
    await open("cache-cart-totals");
    vi.spyOn(window, "open").mockReturnValue(null);
    consoles.tearOff(tabOf("cache-cart-totals"), 700, 500);
    expect(keys()).toEqual(["cache-cart-totals"]);
    expect(toasts.text).toContain("blocked the popup");
  });

  test("a console that is in a window comes to the front there", async () => {
    await start();
    localStorage.setItem("takt.consoles.out", '["t-cache-cart-totals"]');
    service.connections.onpost = ({ type, terminal }) => { if (type === "ping") service.connections.receive({ type: "here", terminal }); };
    openSession(service.panel, "shop-api", "cache-cart-totals");
    await settle(600);
    expect(service.connections.posted.at(-1)).toEqual({ type: "focus", terminal: "t-cache-cart-totals" });
    expect(keys()).toEqual([]);
  });
});

describe("the log", () => {
  beforeEach(openTerminals);

  test("its lines go together, and nobody waits for the answer", async () => {
    await start();
    await open("cache-cart-totals");
    expect(events()).toEqual([]);
    await settle(2000);
    const sent = service.calls.filter((call) => call.route === "POST /api/panel-log");
    expect(sent).toHaveLength(1);
    expect(sent[0]!.keepalive).toBe(false);
    expect(events().map((line) => line.ev)).toEqual(["bind", "ws_open"]);
    expect(events()[0]).toEqual({
      ev: "bind", win: "panel", tab: "t|shop-api|cache-cart-totals", project: "shop-api", task: "cache-cart-totals", sid: "c-cache-cart-totals-work",
      kind: "attach", state: "running", conn: "", terminal: "t-cache-cart-totals",
    });
  });

  test("a page that closes sends the rest with keepalive", async () => {
    await start();
    await open("cache-cart-totals");
    window.dispatchEvent(new Event("pagehide"));
    expect(service.calls.at(-1)).toMatchObject({ route: "POST /api/panel-log", keepalive: true });
    expect(service.closed).toEqual([]); // the panel leaves its consoles in the service
  });

  test("a refused log does not reload the page", async () => {
    const reload = vi.fn();
    const transport: typeof fetch = async () => json({ error: "forbidden" }, 403);
    const { api } = new Service({ transport, reload }).panel;
    api.send("POST", "/api/panel-log", { lines: [] });
    await settle();
    expect(reload).not.toHaveBeenCalled();
  });
});

test("after the end nothing is open and no timer waits", async () => {
  openTerminals();
  await start();
  await open("cache-cart-totals");
  openCoordinator(service.panel);
  await settle();
  stop!();
  stop = undefined;
  service.panel.live!.stop(); // the store has it, not the consoles
  toasts.hide();
  await settle(20); // a focus waits for the next frame
  expect(service.connections.openSockets).toHaveLength(0);
  expect(service.connections.live.openChats).toHaveLength(0);
  expect(service.connections.channels).toBe(0);
  expect(vi.getTimerCount()).toBe(0);
});
