import { cleanup, fireEvent, render, screen } from "@testing-library/svelte";
import { createRawSnippet, tick } from "svelte";
import { afterEach, beforeEach, describe, expect, test, vi } from "vitest";
import { setLang } from "../lib/lang.svelte.ts";
import Dock from "./Dock.svelte";
import { activate, arrange, collapse, type Direction, type DockNode, expand, HEAD, move, panelsOf, readLayout, resetSize, resize, show, type Stack, stackOf, STRIP, type Target } from "./dock.ts";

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

  test("a panel without a stack comes into the layout", () => {
    expect(look(move(start, ["chat"], { to: "beside", panel: "tabs", side: "bottom" }))).toBe("row(projects, *, column(steps+tabs, chat))");
    expect(look(move(start, ["chat"], { to: "stack", panel: "tabs", before: "tabs" }))).toBe("row(projects, *, steps+chat+tabs)");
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

  test("a panel that may stand in it stays, one time; without it nothing comes in its place", () => {
    const saved = split("row", stack("projects", "chat:1"), centre, split("column", stack("steps", "tabs"), stack("chat:1", "chat:2"), stack("gone")));
    const back = readLayout(saved, { projects: "left", steps: "right", tabs: "right" }, (id) => id.startsWith("chat:"))!;
    expect(look(back)).toBe("row(projects+chat:1, *, column(steps+tabs, chat:2))");
    expect(panelsOf(back)).toEqual(["projects", "chat:1", "steps", "tabs", "chat:2"]);
    expect(look(read(saved)!)).toBe("row(projects, *, steps+tabs)");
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

describe("flexible stacks without a centre", () => {
  const isFlex = (id: string) => id === "tabs" || id === "board" || id.startsWith("console:");
  const widthOf = (id: string) => ({ projects: 312, steps: 384, board: 384, tabs: 560, "console:a": 560 }[id] ?? 300);
  const box = { x: 0, y: 0, w: 1800, h: 900 };

  test("a single flexible stack absorbs spare space, including space freed by collapsing a side stack", () => {
    const tree = split("row", stack("projects"), stack("tabs"), stack("steps", "board"));
    const placed = arrange(tree, box, widthOf, isFlex);
    expect(placed.centre).toBeNull();
    expect(placed.stacks.map((s) => [s.stack.active, s.box.w])).toEqual([
      ["projects", 312],
      ["tabs", 1800 - 312 - 384],
      ["steps", 384],
    ]);
    const collapsed = arrange(collapse(tree, "projects"), box, widthOf, isFlex);
    expect(collapsed.stacks.map((s) => [s.stack.active, s.box.w])).toEqual([
      ["projects", STRIP],
      ["tabs", 1800 - STRIP - 384],
      ["steps", 384],
    ]);
  });

  test("multiple flexible stacks share spare space proportionally while side stacks keep their widths", () => {
    const tree = split("row", stack("projects"), stack("tabs"), stack("console:a"), stack("steps"));
    const placed = arrange(tree, box, widthOf, isFlex);
    const spare = 1800 - 312 - 384;
    expect(placed.stacks.map((s) => [s.stack.active, s.box.w])).toEqual([
      ["projects", 312],
      ["tabs", spare / 2],
      ["console:a", spare / 2],
      ["steps", 384],
    ]);
  });

  test("resizing next to a flexible stack saves only the side stack size; resizing two flexible stacks saves both", () => {
    const tree = split("row", stack("projects"), stack("tabs"), stack("console:a"), stack("steps"));
    const placed = arrange(tree, box, widthOf, isFlex);
    const afterSide = resize(tree, placed.dividers[0]!, 40, isFlex);
    expect(stackOf(afterSide, "projects")!.size).toBe(352);
    expect(stackOf(afterSide, "tabs")!.size).toBeUndefined();

    const afterFlex = resize(tree, placed.dividers[1]!, 60, isFlex);
    expect(stackOf(afterFlex, "tabs")!.size).toBe(Math.round((1800 - 312 - 384) / 2 + 60));
    expect(stackOf(afterFlex, "console:a")!.size).toBe(Math.round((1800 - 312 - 384) / 2 - 60));
  });

  test("expand without a centre fills the whole dock with the expanded panel", () => {
    const tree = split("row", stack("projects"), stack("tabs"), stack("steps", "board"));
    const expanded = expand(tree, "tabs");
    expect(expanded).toEqual({ kind: "centre", panel: "tabs" });
    const placed = arrange(expanded, box, widthOf, isFlex);
    expect(placed.centre).toBeNull();
    expect(placed.stacks).toHaveLength(1);
    expect(placed.stacks[0]).toMatchObject({ box, expanded: true, stack: { panels: ["tabs"], active: "tabs" } });
  });

  test("readLayout with requireCentre = false accepts centre-less layouts and rejects >1 centres or empty layouts", () => {
    const sides = { projects: "left" as const, tabs: "left" as const, steps: "right" as const, board: "right" as const };
    const tree = split("row", stack("projects"), stack("tabs"), stack("steps", "board"));
    expect(readLayout(tree, sides, () => false, false)).toEqual(tree);
    expect(readLayout(split("row", centre, centre), sides, () => false, false)).toBeNull();
    expect(readLayout(split("row", { kind: "stack", panels: ["unknown"], active: "unknown" }), sides, () => false, false)).toBeNull();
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

  test("each border between two places has one line, and an outer edge has none", () => {
    // The tabs at the bottom centre between two side panels.
    open(split("row", stack("projects"), split("column", centre, stack("tabs")), stack("steps")));
    const px = (line: HTMLElement, side: string) => parseFloat(line.style.getPropertyValue(side));
    const drawn = [...document.querySelectorAll<HTMLElement>(".line")].flatMap((line) => {
      const [x, y, w, h] = ["left", "top", "width", "height"].map((side) => px(line, side)) as [number, number, number, number];
      return [...(line.classList.contains("left") ? [`x${x} ${y}-${y + h}`] : []), ...(line.classList.contains("top") ? [`y${y} ${x}-${x + w}`] : [])];
    });
    const [left, right, middle] = [312, 1800 - 384, parseFloat(body("tabs").style.top) - HEAD];
    expect(drawn.sort()).toEqual([`x${left} 0-${middle}`, `x${left} ${middle}-900`, `x${right} 0-900`, `y${middle} ${left}-${right}`].sort());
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
    const head = title("Steps").closest(".stack")!.querySelector(".head")!;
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

  /** Where a menu item or a drag puts the panel, or null while nothing shows it. */
  const area = () => {
    const box = document.querySelector<HTMLElement>(".preview");
    return box && ["left", "top", "width"].map((side) => parseFloat(box.style.getPropertyValue(side)));
  };
  const item = (name: string) => screen.getByRole("menuitem", { name });

  test("a menu that opens by the mouse shows no area; pointing at an item does, and nothing moves for it", async () => {
    open();
    await fireEvent.contextMenu(title("Steps"), { clientX: 1300, clientY: 10 });
    await fireEvent.pointerEnter(item("Dock left")); // the menu came under a pointer at rest
    expect(area()).toBeNull();
    await fireEvent.pointerMove(item("Dock left"));
    expect(area()).toEqual([312, 0, 384]);
    await fireEvent.pointerLeave(item("Dock left"));
    expect(area()).toBeNull();
    await fireEvent.pointerEnter(item("Bottom, full width"));
    expect(area()).toEqual([0, 600, 1800]);
    expect(at("steps")).toEqual([1240, HEAD, 560]);
    await fireEvent.keyDown(document.activeElement!, { key: "Escape" });
    expect([area(), screen.queryByRole("menu")]).toEqual([null, null]);
    expect(at("steps")).toEqual([1240, HEAD, 560]);
  });

  test("the arrow keys show the area too", async () => {
    open();
    await fireEvent.contextMenu(title("Steps"));
    expect(area()).toBeNull();
    await fireEvent.keyDown(document.activeElement!, { key: "ArrowDown" });
    expect(document.activeElement).toBe(item("Dock right"));
    expect(area()).toEqual([1240 - 384, 0, 384]);
    await fireEvent.keyDown(document.activeElement!, { key: "Escape" });
    expect(area()).toBeNull();
  });

  describe("panels that lie in another one", () => {
    const BAR = 30;
    const front: DockNode = split("row", stack("projects"), centre, { ...stack("steps", "tabs"), active: "tabs" });
    const inner = (id: string) => document.querySelector<HTMLElement>(`[data-dock-inner="${id}"]`)!;
    const under = (element: HTMLElement) => (document.elementsFromPoint = () => [element]);
    const onhome = vi.fn();
    let ids = ["a", "b"];

    function openInner(layout: DockNode = front, more = {}) {
      onhome.mockClear();
      ids = ["a", "b"];
      const pin = [{ label: "Pin", run: () => undefined }];
      const bar = createRawSnippet(() => ({
        render: () => `<div>${ids.map((id) => `<button data-dock-inner="${id}">${id}</button>`).join("")}</div>`,
        setup: (node) => {
          for (const button of node.querySelectorAll<HTMLElement>("button")) {
            button.addEventListener("pointerdown", (event) => dock.component.grab(event, button.dataset.dockInner!));
            button.addEventListener("contextmenu", (event) => dock.component.openInnerMenu(event as unknown as MouseEvent & { currentTarget: HTMLElement },button.dataset.dockInner!));
          }
        },
      }));
      const panels = () => ({
        projects: { title: "Projects", width: 312, body: text("list") }, steps: { title: "Steps", width: 384, body: text("cards") },
        tabs: { title: "Tabs", width: 560, body: bar, inner: { top: ids[0], bar: BAR } },
        ...Object.fromEntries(ids.map((id) => [id, { title: `Chat ${id}`, width: 560, within: "tabs", body: text(id), items: pin }])),
      });
      const dock = render(Dock, { layout, initial: start, centre: text("the board"), panels: panels(), onhome, ...more });
      return { without: async (id: string) => { ids = ids.filter((one) => one !== id); await dock.rerender({ panels: panels() }); } };
    }
    async function dragInner(id: string, place: { clientX: number; clientY: number; buttons: number }): Promise<void> {
      await fireEvent.pointerDown(inner(id), { button: 0, clientX: 1300, clientY: HEAD + 10, buttons: 1 });
      await fireEvent.pointerMove(inner(id), { clientX: 1200, clientY: 300, buttons: 1 });
      await fireEvent.pointerMove(inner(id), place);
    }
    const drop = (element: HTMLElement) => fireEvent.pointerUp(element, { button: 0 });

    test("the one on top lies under the bar; it goes out by its title and back before another one, and its node stays", async () => {
      openInner();
      const node = body("a");
      expect([at("a"), at("b")]).toEqual([[1240, HEAD + BAR, 560], null]);
      await dragInner("a", LEFT_EDGE);
      expect(area()).toEqual([0, 0, 560]);
      await drop(inner("a"));
      expect(at("a")).toEqual([0, HEAD, 560]);
      expect(onhome).not.toHaveBeenCalled();

      vi.spyOn(inner("b"), "getBoundingClientRect").mockReturnValue({ left: 1290, width: 100 } as DOMRect);
      under(inner("b"));
      await dragTo("Chat a", { clientX: 1300, clientY: HEAD + 10, buttons: 1 });
      expect(area()).toEqual([1240, 0, 560]);
      await drop(title("Chat a"));
      expect(onhome).toHaveBeenCalledExactlyOnceWith(["a"], "b");
      expect(at("a")).toEqual([1240, HEAD + BAR, 560]);
      expect(screen.queryByRole("tab", { name: "Chat a" })).toBeNull();
      expect([body("a"), node.isConnected]).toEqual([node, true]);
    });

    test("a press without a move moves nothing; within the bar the order changes and the layout does not", async () => {
      openInner();
      await fireEvent.pointerDown(inner("a"), { button: 0, clientX: 1300, clientY: 46, buttons: 1 });
      await drop(inner("a"));
      expect(onhome).not.toHaveBeenCalled();
      const there = { clientX: 1500, clientY: HEAD + 10, buttons: 1 };
      under(inner("a")); // over itself
      await dragInner("a", there);
      await drop(inner("a"));
      expect(onhome).not.toHaveBeenCalled();
      under(inner("b"));
      await dragInner("a", there);
      await drop(inner("a"));
      expect(onhome).toHaveBeenCalledExactlyOnceWith(["a"], undefined);
      expect(at("a")).toEqual([1240, HEAD + BAR, 560]);
    });

    const BACK = { clientX: 1520, clientY: 450, buttons: 1 };
    test("a stack of them goes back as a whole by the middle guide; with another panel in it, it joins the stack instead", async () => {
      openInner(split("row", stack("a", "b"), stack("projects"), centre, { ...stack("steps", "tabs"), active: "tabs" }));
      const head = (name: string) => title(name).closest(".stack")!.querySelector<HTMLElement>(".head")!;
      await fireEvent.pointerDown(head("Chat a"), { button: 0, clientX: 500, clientY: 10, buttons: 1 });
      await fireEvent.pointerMove(head("Chat a"), BACK); // the guides come with the first move
      await fireEvent.pointerMove(head("Chat a"), BACK);
      await drop(head("Chat a"));
      expect(onhome).toHaveBeenCalledExactlyOnceWith(["a", "b"], undefined);
      expect(screen.queryByRole("tab", { name: /^Chat/ })).toBeNull();
      cleanup();

      openInner(split("row", stack("a", "projects"), centre, { ...stack("steps", "tabs"), active: "tabs" }));
      await fireEvent.pointerDown(head("Chat a"), { button: 0, clientX: 500, clientY: 10, buttons: 1 });
      await fireEvent.pointerMove(head("Chat a"), BACK);
      await fireEvent.pointerMove(head("Chat a"), BACK);
      await drop(head("Chat a"));
      expect(onhome).not.toHaveBeenCalled();
      expect(head("Chat a")).toBe(head("Tabs"));
    });

    test("a drop beside the title of their panel makes a tab next to it", async () => {
      openInner();
      under(title("Tabs"));
      await dragInner("a", { clientX: 1500, clientY: 10, buttons: 1 });
      await drop(inner("a"));
      expect(title("Chat a").closest(".head")).toBe(title("Tabs").closest(".head"));
      expect(onhome).not.toHaveBeenCalled();
      expect(at("a")).toEqual([1240, HEAD, 560]);
    });

    test("the menu has their own items first, moves inside Move, and the way back only for one with a place of its own", async () => {
      openInner();
      await fireEvent.contextMenu(inner("a"));
      expect(screen.getAllByRole("menuitem").map(({ textContent }) => textContent!.trim())).toEqual(["Pin", "Move"]);
      expect(screen.queryByRole("menuitem", { name: "Dock left" })).toBeNull();
      await fireEvent.click(item("Move"));
      await tick();
      expect(screen.queryByRole("menuitem", { name: "Back into “Tabs”" })).toBeNull();
      expect(item("Default layout")).toBeTruthy();
      await fireEvent.click(item("Dock left"));
      expect(at("a")).toEqual([312, HEAD, 560]);

      await fireEvent.contextMenu(title("Chat a"));
      expect(screen.getAllByRole("menuitem").map(({ textContent }) => textContent!.trim())).toEqual(["Pin", "Move"]);
      await fireEvent.click(item("Move"));
      await tick();
      await fireEvent.click(item("Back into “Tabs”"));
      expect(onhome).toHaveBeenCalledExactlyOnceWith(["a"], undefined);
      expect(at("a")).toEqual([1240, HEAD + BAR, 560]);
    });

    test("the Move submenu shows the preview on hover and keyboard, and clears it when closed", async () => {
      openInner();
      await fireEvent.contextMenu(inner("a"));
      await fireEvent.pointerMove(item("Move"));
      await tick();
      expect(area()).toBeNull();
      await fireEvent.pointerMove(item("Dock left"));
      expect(area()).toEqual([312, 0, 560]);
      await fireEvent.keyDown(screen.getByRole("menu", { name: "Move" }), { key: "Escape" });
      await tick();
      expect(screen.queryByRole("menu", { name: "Move" })).toBeNull();
      expect(screen.getByRole("menu", { name: "Chat a" })).toBeTruthy();
      expect(area()).toBeNull();

      await fireEvent.keyDown(document.activeElement!, { key: "ArrowRight" });
      await tick();
      await fireEvent.keyDown(document.activeElement!, { key: "ArrowDown" });
      expect(document.activeElement).toBe(item("Dock right"));
      expect(area()).toEqual([1240 - 560, 0, 560]);
      await fireEvent.keyDown(document.activeElement!, { key: "ArrowLeft" });
      await tick();
      expect(document.activeElement).toBe(item("Move"));
      expect(area()).toBeNull();
    });

    test("one that goes away ends its drag and its menu, and nothing moves", async () => {
      const { without } = openInner();
      await dragInner("b", LEFT_EDGE);
      expect(document.querySelector(".ghost")!.textContent).toBe("Chat b");
      const place = document.querySelector<HTMLElement>(".dock")!;
      await without("b");
      expect(document.querySelector(".ghost, .preview, .guide")).toBeNull();
      await fireEvent.pointerUp(place, LEFT_EDGE);
      expect([at("projects"), at("a")]).toEqual([[0, HEAD, 312], [1240, HEAD + BAR, 560]]);

      await fireEvent.contextMenu(inner("a"));
      await fireEvent.click(item("Move"));
      await tick();
      await fireEvent.pointerMove(item("Dock left"));
      expect(area()).not.toBeNull();
      await without("a");
      expect([screen.queryByRole("menu"), area()]).toEqual([null, null]);
      expect([at("projects"), at("tabs")]).toEqual([[0, HEAD, 312], [1240, HEAD, 560]]);
      expect(onhome).not.toHaveBeenCalled();
    });

    test("another one that goes away leaves the drag alone", async () => {
      const { without } = openInner();
      await dragInner("a", LEFT_EDGE);
      await without("b");
      expect(document.querySelector(".ghost")).not.toBeNull();
      await drop(document.querySelector<HTMLElement>(".dock")!);
      expect(at("a")).toEqual([0, HEAD, 560]);
    });

    test("in a narrow window they do not move, and their menu has only their own items", async () => {
      openInner(split("row", stack("projects"), centre), { side: { ...stack("steps", "tabs"), active: "tabs", size: 400 }, over: true, open: true });
      expect([body("a").hidden, body("b").hidden]).toEqual([false, true]);
      await dragInner("a", LEFT_EDGE);
      expect(document.querySelector(".guide, .ghost")).toBeNull();
      await drop(inner("a"));
      await fireEvent.contextMenu(inner("a"));
      expect(screen.getAllByRole("menuitem").map(({ textContent }) => textContent)).toEqual(["Pin"]);
    });

    test("while one is expanded nothing moves either", async () => {
      openInner(split("row", stack("projects"), centre, stack("steps", "tabs"), stack("b")), { expanded: "b" });
      expect([at("b"), at("steps")]).toEqual([[312, HEAD, 1800 - 312 - 560], [1240, HEAD, 560]]);
      await dragTo("Chat b", LEFT_EDGE);
      expect(document.querySelector(".guide, .ghost")).toBeNull();
      await fireEvent.contextMenu(title("Chat b"));
      expect(screen.getAllByRole("menuitem").map(({ textContent }) => textContent)).toEqual(["Pin"]);
    });
  });

  test("a press on a title and the default layout say which panel is on top now", async () => {
    const onselect = vi.fn();
    open(start, { onselect });
    await fireEvent.click(title("Tabs"));
    await fireEvent.contextMenu(title("Projects"));
    await fireEvent.click(item("Default layout"));
    expect(onselect.mock.calls).toEqual([["tabs"], ["projects"]]);
  });

  test("the wheel scrolls a row of titles that is too long", async () => {
    open();
    const row = title("Steps").closest<HTMLElement>(".titles")!;
    expect(await fireEvent.wheel(row, { deltaY: 40 })).toBe(true); // it has its whole width
    Object.defineProperty(row, "scrollWidth", { value: 5000 });
    expect(await fireEvent.wheel(row, { deltaY: 40 })).toBe(false);
    expect(row.scrollLeft).toBe(40);
  });
});
