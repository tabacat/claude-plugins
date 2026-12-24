import { cleanup, fireEvent, render, screen } from "@testing-library/svelte";
import { createRawSnippet, tick } from "svelte";
import { afterEach, beforeEach, describe, expect, test, vi } from "vitest";
import { setLang } from "../lib/lang.svelte.ts";
import Dock from "./Dock.svelte";
import { activate, arrange, collapse, type Direction, type DockNode, expand, HEAD, move, readLayout, resetSize, resize, show, type Stack, stackOf, STRIP, type Target } from "./dock.ts";

const WIDTHS: Record<string, number> = { projects: 312, steps: 384, tabs: 560 };
const centre: DockNode = { kind: "centre" };
const stack = (...panels: string[]): Stack => ({ kind: "stack", panels, active: panels[0]! });
const split = (dir: Direction, ...items: DockNode[]): DockNode => ({ kind: "split", dir, items });
const start = split("row", stack("projects"), centre, stack("steps", "tabs"));

/** The tree in one line: `*` is the centre. */
const look = (node: DockNode): string =>
  node.kind === "centre" ? (node.panel ?? "*") : node.kind === "stack" ? node.panels.join("+") : `${node.dir}(${node.items.map(look).join(", ")})`;
const drawn = (node: DockNode, w = 1600, h = 900) => arrange(node, { x: 0, y: 0, w, h }, (panel) => WIDTHS[panel]!);
const boxOf = (node: DockNode, panel: string, w?: number) => drawn(node, w).stacks.find((one) => one.stack.panels.includes(panel))!;

describe("a move", () => {
  test.each<[string, string[], Target, string]>([
    ["to a side of the centre", ["steps"], { to: "beside", panel: null, side: "left" }, "row(projects, steps, *, tabs)"],
    ["below the centre, a whole stack", ["steps", "tabs"], { to: "beside", panel: null, side: "bottom" }, "row(projects, column(*, steps+tabs))"],
    ["below another panel", ["steps"], { to: "beside", panel: "projects", side: "bottom" }, "row(column(projects, steps), *, tabs)"],
    ["beside another panel, and its own place goes", ["projects"], { to: "beside", panel: "tabs", side: "left" }, "row(*, projects, steps+tabs)"],
    ["out of a stack to its side", ["steps"], { to: "beside", panel: "steps", side: "top" }, "row(projects, *, column(steps, tabs))"],
    ["to an edge of everything", ["steps"], { to: "edge", side: "top" }, "column(steps, row(projects, *, tabs))"],
    ["to an edge along the split", ["tabs"], { to: "edge", side: "left" }, "row(tabs, projects, *, steps)"],
    ["into a stack, at the end", ["projects"], { to: "stack", panel: "steps" }, "row(*, steps+tabs+projects)"],
    ["into a stack, before a title", ["projects"], { to: "stack", panel: "tabs", before: "tabs" }, "row(*, steps+projects+tabs)"],
    ["within its stack", ["tabs"], { to: "stack", panel: "steps", before: "steps" }, "row(projects, *, tabs+steps)"],
  ])("%s", (_, panels, target, after) => {
    const next = move(start, panels, target);
    expect(look(next)).toBe(after);
    expect(look(start)).toBe("row(projects, *, steps+tabs)");
    expect(stackOf(next, panels[0]!)!.active).toBe(panels[0]);
  });

  test("onto its own place gives the same tree", () => {
    const apart = split("row", stack("projects"), centre, stack("steps"), stack("tabs"));
    expect(move(start, ["projects"], { to: "stack", panel: "projects" })).toBe(start);
    expect(move(start, ["steps", "tabs"], { to: "beside", panel: "tabs", side: "bottom" })).toBe(start);
    expect(move(start, ["tabs"], { to: "stack", panel: "steps" })).toBe(start);
    expect(move(apart, ["tabs"], { to: "edge", side: "right" })).toBe(apart);
    expect(move(apart, ["projects"], { to: "beside", panel: null, side: "left" })).toBe(apart);
  });

  test("a stack shares its place with the panel that comes to its side", () => {
    const wide = split("row", stack("projects"), centre, { ...stack("steps", "tabs"), size: 500 });
    const beside = move(wide, ["steps"], { to: "beside", panel: "tabs", side: "left" });
    expect([boxOf(beside, "steps").box.w, boxOf(beside, "tabs").box.w]).toEqual([250, 250]);
    const above = move(wide, ["steps"], { to: "beside", panel: "tabs", side: "top" });
    expect([boxOf(above, "steps").box, boxOf(above, "tabs").box]).toEqual([{ x: 1100, y: 0, w: 500, h: 450 }, { x: 1100, y: 450, w: 500, h: 450 }]);
  });

  test("a collapsed stack opens when a panel joins it", () => {
    expect(stackOf(move(collapse(start, "steps"), ["projects"], { to: "stack", panel: "steps" }), "projects")!.collapsed).toBeFalsy();
  });
});

describe("the places", () => {
  test("a panel has its own width, a stack the largest one, and the centre takes the rest", () => {
    const { stacks, centre: middle, dividers } = drawn(start);
    expect(stacks.map(({ box }) => box)).toEqual([{ x: 0, y: 0, w: 312, h: 900 }, { x: 1040, y: 0, w: 560, h: 900 }]);
    expect(middle).toEqual({ x: 312, y: 0, w: 728, h: 900 });
    expect(dividers.map(({ box }) => box.x)).toEqual([312, 1040]);
  });

  test("in a small window the panels shrink together, the centre keeps 360 px, and the chosen sizes stay", () => {
    const chosen = split("row", { ...stack("projects"), size: 400 }, centre, { ...stack("steps", "tabs"), size: 800 });
    const small = drawn(chosen, 960);
    expect(small.stacks.map(({ box }) => box.w)).toEqual([200, 400]);
    expect(small.centre!.w).toBe(360);
    expect(drawn(chosen, 1920).stacks.map(({ box }) => box.w)).toEqual([400, 800]);
    const nested = split("row", { ...stack("projects"), size: 400 }, split("column", centre, stack("steps")), { ...stack("tabs"), size: 800 });
    expect(drawn(nested, 960).centre!.w).toBe(360);
  });

  test("a border stops where the centre has 360 px and a panel its least width", () => {
    const pulled = (by: number) => boxOf(resize(start, drawn(start).dividers[1]!, by), "tabs").box.w;
    expect([pulled(-100), pulled(-5000), pulled(5000)]).toEqual([660, 1600 - 312 - 360, 240]);
    const nested = split("row", stack("projects"), split("column", centre, stack("steps")), stack("tabs"));
    expect(boxOf(resize(nested, drawn(nested).dividers.find((one) => one.dir === "row")!, 5000), "projects").box.w).toBe(1600 - 560 - 360);
    const changed = resize(start, drawn(start).dividers[1]!, -100);
    expect(boxOf(resetSize(changed, drawn(changed).dividers[1]!), "tabs").box.w).toBe(560);
  });

  test("a stack collapses to a strip at the side and to its header in a column", () => {
    const side = boxOf(collapse(start, "tabs"), "steps");
    expect(side).toMatchObject({ strip: true, box: { x: 1600 - STRIP, w: STRIP } });
    const under = split("row", stack("projects"), centre, split("column", stack("steps"), stack("tabs")));
    expect(boxOf(collapse(under, "tabs"), "tabs")).toMatchObject({ strip: false, box: { y: 900 - HEAD, h: HEAD, w: 560 } });
    const both = drawn(collapse(collapse(under, "tabs"), "steps"));
    expect(both.stacks.slice(1).map(({ strip, box }) => [strip, box.w])).toEqual([[true, STRIP], [true, STRIP]]);
    expect(both.dividers).toHaveLength(1); // only that of the projects
  });

  test("showing opens a stack, putting on top does not", () => {
    const closed = collapse(start, "steps");
    expect(stackOf(activate(closed, "tabs"), "tabs")).toMatchObject({ active: "tabs", collapsed: true });
    expect(stackOf(show(closed, "tabs"), "tabs")).toEqual({ kind: "stack", panels: ["steps", "tabs"], active: "tabs" });
  });

  test("an expanded panel has the place of the centre, the others stay", () => {
    const wide = expand(start, "tabs");
    expect(look(wide)).toBe("row(projects, tabs, steps)");
    expect(drawn(wide).centre).toBeNull();
    expect(boxOf(wide, "tabs")).toMatchObject({ expanded: true, box: { x: 312, w: 1600 - 312 - 384 } });
  });
});

describe("a saved layout", () => {
  const read = (value: unknown) => readLayout(value, { projects: "left", steps: "right", tabs: "right" });

  test("comes back as it was", () => {
    const layout = split("column", split("row", { ...stack("tabs", "steps"), active: "steps", size: 420 }, centre), { ...stack("projects"), collapsed: true });
    expect(read(JSON.parse(JSON.stringify(layout)))).toEqual(layout);
  });

  test("a missing panel goes to its side, an unknown and a repeated one are dropped", () => {
    expect(look(read(split("row", centre, stack("steps")))!)).toBe("row(projects, *, steps, tabs)");
    const strange = read(split("row", stack("gone"), stack("projects", "gone", "projects"), centre, stack("projects", "steps"), split("column", stack("tabs"), stack("tabs"))))!;
    expect(look(strange)).toBe("row(projects, *, steps, tabs)");
    expect(stackOf(strange, "steps")!.active).toBe("steps");
    expect(look(readLayout(start, { projects: "left", steps: "right" })!)).toBe("row(projects, *, steps)"); // a page without the tabs
  });

  test("sizes that are no sizes are dropped", () => {
    const layout = read({ kind: "split", dir: "row", items: [{ ...stack("projects"), size: "wide", collapsed: "yes" }, centre, { ...stack("steps", "tabs"), size: -5 }] });
    expect(layout).toEqual(start);
  });

  test.each([
    null, "x", 7, [], {}, { kind: "stack", panels: ["projects"] }, { kind: "stack", panels: 5 }, { kind: "split", dir: "row", items: [] }, { kind: "split", dir: "up", items: [centre] },
    split("row", centre, centre), split("row", stack("projects"), { kind: "other" } as unknown as DockNode, centre),
  ])("%j is broken", (value) => {
    expect(read(value)).toBeNull();
  });
});

describe("the component", () => {
  beforeEach(() => {
    setLang("en");
    vi.stubGlobal("ResizeObserver", class { observe() {} unobserve() {} disconnect() {} }); // jsdom has no layout
    vi.spyOn(HTMLElement.prototype, "clientWidth", "get").mockReturnValue(1800);
    vi.spyOn(HTMLElement.prototype, "clientHeight", "get").mockReturnValue(900);
    HTMLElement.prototype.setPointerCapture = () => undefined;
    document.elementsFromPoint = () => [];
  });
  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
    vi.restoreAllMocks();
  });

  const text = (words: string) => createRawSnippet(() => ({ render: () => `<p>${words}</p>` }));
  const open = (layout: DockNode = start, more = {}) => render(Dock, {
    layout, initial: start, centre: text("the board"),
    panels: {
      projects: { title: "Projects", width: 312, body: text("list") }, steps: { title: "Steps", width: 384, body: text("cards") }, tabs: { title: "Tabs", width: 560, body: text("consoles") },
    },
    ...more,
  });
  const title = (name: string) => screen.getByRole("tab", { name });
  const body = (id: string) => document.getElementById(`dock-${id}`)!;
  /** Where the body stands, or null while it is hidden. */
  const at = (id: string) => (body(id).hidden ? null : ["left", "top", "width"].map((side) => parseFloat(body(id).style.getPropertyValue(side))));
  const LEFT_EDGE = { clientX: 28, clientY: 450, buttons: 1 };
  async function dragTo(name: string, place: { clientX: number; clientY: number; buttons: number }): Promise<void> {
    await fireEvent.pointerDown(title(name), { button: 0, clientX: 1100, clientY: 10, buttons: 1 });
    await fireEvent.pointerMove(title(name), { clientX: 900, clientY: 300, buttons: 1 });
    await fireEvent.pointerMove(title(name), place);
  }

  test("a panel goes where it is dropped, and no body leaves the document for it", async () => {
    open();
    const nodes = ["projects", "steps", "tabs"].map(body);
    const changes = new MutationObserver(() => undefined);
    changes.observe(document.body, { childList: true, subtree: true });
    await dragTo("Steps", LEFT_EDGE);
    expect(document.querySelector<HTMLElement>(".preview")!.style.width).toBe("384px");
    expect(at("steps")).toEqual([1240, HEAD, 560]); // it is still in its place
    await fireEvent.pointerUp(title("Steps"), LEFT_EDGE);
    expect([at("steps"), at("projects"), at("tabs")]).toEqual([[0, HEAD, 384], [384, HEAD, 312], [1240, HEAD, 560]]);
    const moved = changes.takeRecords().flatMap(({ addedNodes, removedNodes }) => [...addedNodes, ...removedNodes]);
    expect(nodes.filter((node) => moved.some((one) => one === node || one.contains(node)))).toEqual([]);
    expect(document.querySelector(".preview, .guide, .ghost")).toBeNull();
  });

  test("Escape and a drop elsewhere change nothing", async () => {
    open();
    await dragTo("Steps", LEFT_EDGE);
    await fireEvent.keyDown(document.body, { key: "Escape" });
    await fireEvent.pointerUp(title("Steps"), LEFT_EDGE);
    expect(at("steps")).toEqual([1240, HEAD, 560]);
    const nowhere = { clientX: 500, clientY: 200, buttons: 1 };
    await dragTo("Steps", nowhere);
    expect(document.querySelector(".preview")).toBeNull();
    await fireEvent.pointerUp(title("Steps"), nowhere);
    expect(at("steps")).toEqual([1240, HEAD, 560]);
  });

  test("the header of a stack takes all its panels", async () => {
    open();
    const head = title("Steps").closest(".head")!;
    await fireEvent.pointerDown(head, { button: 0, clientX: 1500, clientY: 10, buttons: 1 });
    await fireEvent.pointerMove(head, LEFT_EDGE);
    await fireEvent.pointerUp(head, LEFT_EDGE);
    expect(at("steps")).toEqual([0, HEAD, 560]);
    expect(at("tabs")).toBeNull();
    await fireEvent.click(title("Tabs"));
    expect(at("tabs")).toEqual([0, HEAD, 560]);
  });

  test("a border moves with the pointer and with the arrow keys, a double click gives the size back", async () => {
    open();
    const border = screen.getAllByRole("separator")[0]!;
    await fireEvent.keyDown(border, { key: "ArrowRight" });
    expect(at("projects")).toEqual([0, HEAD, 328]);
    await fireEvent.pointerDown(border, { button: 0, clientX: 328 });
    await fireEvent.pointerMove(border, { clientX: 350 });
    await fireEvent.pointerMove(border, { clientX: 400 });
    await fireEvent(border, new Event("lostpointercapture"));
    await fireEvent.pointerMove(border, { clientX: 700 });
    expect(at("projects")).toEqual([0, HEAD, 400]);
    await fireEvent.dblClick(border);
    expect(at("projects")).toEqual([0, HEAD, 312]);
  });

  test("a collapsed stack hides its bodies; a title opens it", async () => {
    open();
    await fireEvent.click(screen.getAllByRole("button", { name: "Collapse the panel" })[1]!);
    expect([at("steps"), at("tabs")]).toEqual([null, null]);
    await fireEvent.click(title("Tabs"));
    expect([at("steps"), at("tabs")]).toEqual([null, [1240, HEAD, 560]]);
  });

  test("the menu moves a panel and brings the default layout back from the keyboard; the focus stays on the title", async () => {
    open();
    title("Steps").focus();
    await fireEvent.contextMenu(title("Steps"));
    const menu = screen.getByRole("menu", { name: "Steps" });
    await fireEvent.keyDown(document.activeElement!, { key: "ArrowDown" });
    expect(document.activeElement!.textContent).toBe("Dock right");
    screen.getByRole("menuitem", { name: "Below “Projects”" }).focus();
    await fireEvent.click(document.activeElement!); // Enter on a button
    await tick();
    expect(menu.isConnected).toBe(false);
    expect(at("steps")).toEqual([0, 450 + HEAD, 384]);
    expect(document.activeElement).toBe(title("Steps"));

    await fireEvent.contextMenu(title("Steps"));
    await fireEvent.keyDown(document.activeElement!, { key: "End" });
    expect(document.activeElement!.textContent).toBe("Default layout");
    await fireEvent.click(document.activeElement!);
    await tick();
    expect(at("steps")).toEqual([1240, HEAD, 560]);
    expect(document.activeElement).toBe(title("Steps"));
  });

  test("a press on a title gives the focus to the panel, the arrow keys keep it on the titles", async () => {
    const focus = vi.fn();
    open(start, { panels: { projects: { title: "Projects", width: 312, body: text("") }, steps: { title: "Steps", width: 384, body: text("") }, tabs: { title: "Tabs", width: 560, body: text(""), focus } } });
    title("Steps").focus();
    await fireEvent.keyDown(title("Steps"), { key: "ArrowRight" });
    expect(document.activeElement).toBe(title("Tabs"));
    expect(at("tabs")).not.toBeNull();
    expect(focus).not.toHaveBeenCalled();
    await fireEvent.click(title("Tabs"), { detail: 1 });
    expect(focus).toHaveBeenCalledOnce();
  });

  test("in a narrow window nothing moves, and the side stack is a drawer", async () => {
    const onclose = vi.fn();
    open(split("row", stack("projects"), centre), { side: { ...stack("steps", "tabs"), size: 400 }, over: true, open: false, onclose });
    expect([at("projects"), at("steps")]).toEqual([[0, HEAD, 312], null]);
    cleanup();
    open(split("row", stack("projects"), centre), { side: { ...stack("steps", "tabs"), size: 400 }, over: true, open: true, onclose });
    expect(body("steps").hidden).toBe(false);
    expect(screen.getAllByRole("separator")).toHaveLength(1);
    await fireEvent.contextMenu(title("Steps"));
    expect(screen.queryByRole("menu")).toBeNull();
    await dragTo("Projects", LEFT_EDGE);
    expect(document.querySelector(".guide")).toBeNull();
    await fireEvent.click(title("Tabs"));
    expect([body("steps").hidden, body("tabs").hidden]).toEqual([true, false]);
    await fireEvent.click(screen.getByRole("button", { name: "Close the panel" }));
    expect(onclose).toHaveBeenCalledOnce();
  });
});
