// The layout of dockable panels: a tree of rows and columns around one centre. All functions are pure: they give a new tree.

export type Side = "left" | "right" | "top" | "bottom";
export type Direction = "row" | "column";

/** Panels in one place, one of them on screen: tabs on top of each other. `size` is in pixels along the split it stands in. */
export interface Stack {
  kind: "stack";
  panels: string[];
  active: string;
  collapsed?: boolean | undefined;
  size?: number | undefined;
}
export interface Split {
  kind: "split";
  dir: Direction;
  items: DockNode[];
  size?: number | undefined;
}
/** What the panels stand around: it takes the space that they leave. A panel can take its place. */
export interface Centre {
  kind: "centre";
  panel?: string;
  size?: undefined;
}
export type DockNode = Stack | Split | Centre;

/** Where a panel goes: into a stack (before one of its panels, or last), to a side of a stack or of the centre, or to an edge of the whole place. */
export type Target =
  | { to: "stack"; panel: string; before?: string | undefined }
  | { to: "beside"; panel: string | null; side: Side }
  | { to: "edge"; side: Side };

export interface Box {
  x: number;
  y: number;
  w: number;
  h: number;
}
export interface Divider {
  /** The split, as indexes from the root, and the item before the divider. */
  path: number[];
  index: number;
  dir: Direction;
  box: Box;
  /** The sizes of all items of the split now. */
  sizes: number[];
}
export interface Placed {
  stack: Stack;
  box: Box;
  /** The split it stands in: a row collapses it to a strip, a column to its header. */
  dir: Direction;
  /** The centre is after it in that split: it collapses to the left or up. */
  first: boolean;
  /** A collapsed stack at the side: its titles stand upright. */
  strip: boolean;
  /** It is in the place of the centre. */
  expanded: boolean;
}
export interface Arranged {
  stacks: Placed[];
  centre: Box | null;
  dividers: Divider[];
}

/** The height of a stack header, and of a stack that is collapsed in a column. */
export const HEAD = 28;
/** The height of a stack header on a phone, matching `--tap`. */
export const HEAD_PHONE = 36;
/** The width of a stack that is collapsed in a row. */
export const STRIP = 32;
const CENTRE_MIN = 360;
const PANEL_MIN: Record<Direction, number> = { row: 240, column: 120 };
const PANEL_HEIGHT = 300;

export const stackOf = (node: DockNode, panel: string): Stack | undefined =>
  node.kind === "stack" ? (node.panels.includes(panel) ? node : undefined) : node.kind === "split" ? node.items.map((item) => stackOf(item, panel)).find(Boolean) : undefined;

/** All panels that have a place. */
export const panelsOf = (node: DockNode): string[] => (node.kind === "stack" ? node.panels : node.kind === "split" ? node.items.flatMap(panelsOf) : []);

const hasCentre = (node: DockNode): boolean => node.kind === "centre" || (node.kind === "split" && node.items.some(hasCentre));
const isCollapsed = (node: DockNode): boolean => (node.kind === "stack" ? !!node.collapsed : node.kind === "split" && node.items.every(isCollapsed));
const directionOf = (side: Side): Direction => (side === "left" || side === "right" ? "row" : "column");
const isBefore = (side: Side): boolean => side === "left" || side === "top";

/** The same tree with every stack and the centre changed by `change`; a stack without panels goes, and so does a split of one. */
function rebuild(node: DockNode, change: (leaf: Stack | Centre) => DockNode | null): DockNode | null {
  if (node.kind !== "split") return change(node);
  const items = node.items.flatMap((item) => {
    const next = rebuild(item, change);
    // A row in a row is one row.
    return !next ? [] : next.kind === "split" && next.dir === node.dir ? next.items : [next];
  });
  if (items.length > 1) return { ...node, items };
  return items[0] ? resized(items[0], node.size) : null;
}

const resized = (node: DockNode, size: number | undefined): DockNode => (node.kind === "centre" ? node : { ...node, size });
/** The tree without these panels. */
export const without = (node: DockNode, panels: string[]): DockNode =>
  rebuild(node, (leaf) => {
    if (leaf.kind === "centre" || !leaf.panels.some((panel) => panels.includes(panel))) return leaf;
    const left = leaf.panels.filter((panel) => !panels.includes(panel));
    return left.length ? { ...leaf, panels: left, active: left.includes(leaf.active) ? leaf.active : left[0]! } : null;
  })!;

/** Two nodes side by side; `side` is the place of the new one. */
const join = (node: DockNode, added: Stack, side: Side, size?: number): Split => ({
  kind: "split", dir: directionOf(side), items: isBefore(side) ? [added, node] : [node, added], size,
});
const toEdge = (root: DockNode, added: Stack, side: Side): DockNode => rebuild(join(root, added, side), (leaf) => leaf)!;

/** What stands where, without the sizes. */
const shape = (node: DockNode): unknown => (node.kind === "split" ? [node.dir, ...node.items.map(shape)] : node.kind === "stack" ? node.panels : null);

/** Moves panels of one stack together. A move that changes nothing gives the same tree. */
export function move(root: DockNode, panels: string[], target: Target): DockNode {
  const next = moved(root, panels, target);
  return JSON.stringify(shape(next)) === JSON.stringify(shape(root)) ? root : next;
}

function moved(root: DockNode, panels: string[], target: Target): DockNode {
  // A panel that lies in another one has no stack yet.
  const from = stackOf(root, panels[0]!);
  const active = from && panels.includes(from.active) ? from.active : panels[0]!;
  const added: Stack = { kind: "stack", panels, active };
  if (target.to === "edge") return toEdge(without(root, panels), added, target.side);
  // The place is known by a panel that stays there: the moved ones leave it first.
  const anchor = target.panel === null ? null : stackOf(root, target.panel)?.panels.find((panel) => !panels.includes(panel));
  if (anchor === undefined) return root;
  const rest = without(root, panels);
  return rebuild(rest, (leaf) => {
    if (leaf.kind === "centre") return anchor === null && target.to === "beside" ? join(leaf, added, target.side) : leaf;
    if (anchor === null || !leaf.panels.includes(anchor)) return leaf;
    if (target.to === "stack") {
      const at = target.before === undefined ? -1 : leaf.panels.indexOf(target.before);
      return { ...leaf, panels: at < 0 ? [...leaf.panels, ...panels] : leaf.panels.toSpliced(at, 0, ...panels), active, collapsed: undefined };
    }
    const half = leaf.size === undefined ? undefined : leaf.size / 2;
    // In a split of the other direction the two share the place; in the same direction each takes half of it.
    return join({ ...leaf, size: half, collapsed: undefined }, { ...added, size: half }, target.side, leaf.size);
  })!;
}

/** The panel comes on top of its stack, which stays collapsed if it is. */
export const activate = (root: DockNode, panel: string): DockNode => patch(root, panel, { active: panel });
/** Shows a panel: its stack opens with it on top. */
export const show = (root: DockNode, panel: string): DockNode => patch(root, panel, { active: panel, collapsed: undefined });
export const collapse = (root: DockNode, panel: string): DockNode => patch(root, panel, { collapsed: true });
const patch = (root: DockNode, panel: string, change: Partial<Stack>): DockNode =>
  rebuild(root, (leaf) => (leaf.kind === "stack" && leaf.panels.includes(panel) ? { ...leaf, ...change } : leaf))!;

/** The panel in the place of the centre; its own place goes to the others. The tree that the user made is not this one: keep both. */
export const expand = (root: DockNode, panel: string): DockNode =>
  hasCentre(root)
    ? rebuild(without(root, [panel]), (leaf) => (leaf.kind === "centre" ? { ...leaf, panel } : leaf))!
    : { kind: "centre", panel };

/** The split of a divider changed by `change`, with everything around it. */
function changeSplit(root: DockNode, [step, ...deeper]: number[], change: (split: Split) => Split): DockNode {
  if (root.kind !== "split") return root;
  return step === undefined ? change(root) : { ...root, items: root.items.map((item, at) => (at === step ? changeSplit(item, deeper, change) : item)) };
}

/** A node that expands to take the spare space of a split without a centre: every panel in it is flexible. */
const hasFlex = (node: DockNode, isFlex: (panel: string) => boolean): boolean => {
  if (node.kind === "centre" || isCollapsed(node)) return false;
  if (node.kind === "stack") return node.panels.length > 0 && node.panels.every(isFlex);
  return node.items.some((item) => hasFlex(item, isFlex));
};

/** The two items at a divider take `by` pixels from each other. */
export const resize = (root: DockNode, { path, index, dir, sizes }: Divider, by: number, isFlex: (panel: string) => boolean = () => false): DockNode =>
  changeSplit(root, path, (split) => {
    const spare = (at: number) => sizes[at]! - least(split.items[at]!, dir);
    const change = Math.max(-spare(index), Math.min(by, spare(index + 1)));
    const hasMain = split.items.some(hasCentre);
    const leftFlex = !hasMain && hasFlex(split.items[index]!, isFlex);
    const rightFlex = !hasMain && hasFlex(split.items[index + 1]!, isFlex);
    const keepFlex = (at: number) => (at === index ? leftFlex && !rightFlex : at === index + 1 ? rightFlex && !leftFlex : false);
    return {
      ...split,
      items: split.items.map((item, at) =>
        (hasCentre(item) || isCollapsed(item) || keepFlex(at) ? item : resized(item, Math.round(sizes[at]! + (at === index ? change : at === index + 1 ? -change : 0))))),
    };
  });

/** The two items at a divider take the sizes that they had before the user changed them. */
export const resetSize = (root: DockNode, { path, index }: Divider): DockNode =>
  changeSplit(root, path, (split) => ({ ...split, items: split.items.map((item, at) => (at === index || at === index + 1 ? resized(item, undefined) : item)) }));

/**
 * The layout from a saved value, for the panels that the page has: `sides` gives them and the edge where one that is missing goes. `mayStand`: a
 * panel that stands only where the value has it. An unknown or a repeated panel is dropped. Null: the value is broken.
 */
export function readLayout(value: unknown, sides: Record<string, Side>, mayStand: (panel: string) => boolean = () => false, requireCentre = true): DockNode | null {
  const missing = new Set(Object.keys(sides));
  const others = new Set<string>();
  const takes = (panel: unknown): panel is string =>
    typeof panel === "string" && (missing.delete(panel) || (!(panel in sides) && !others.has(panel) && mayStand(panel) && !!others.add(panel)));
  let centres = 0;
  const size = (saved: unknown) => (typeof saved === "number" && Number.isFinite(saved) && saved > 0 ? { size: saved } : {});
  const read = (saved: unknown): DockNode => {
    const node = (saved ?? {}) as Partial<Record<string, unknown>>;
    if (node.kind === "centre") {
      centres++;
      return { kind: "centre" };
    }
    if (node.kind === "split" && (node.dir === "row" || node.dir === "column") && Array.isArray(node.items)) return { kind: "split", dir: node.dir, items: node.items.map(read), ...size(node.size) };
    if (node.kind !== "stack" || !Array.isArray(node.panels)) throw new TypeError("not a layout");
    const panels = node.panels.filter(takes);
    return { kind: "stack", panels, active: panels.includes(node.active as string) ? (node.active as string) : panels[0]!, ...(node.collapsed === true && { collapsed: true }), ...size(node.size) };
  };
  let tree: DockNode;
  try {
    tree = read(value);
  } catch {
    return null;
  }
  if (requireCentre ? centres !== 1 : centres > 1) return null;
  const known = rebuild(tree, (leaf) => (leaf.kind === "stack" && !leaf.panels.length ? null : leaf));
  if (!known) return null;
  return [...missing].reduce((root, panel) => toEdge(root, { kind: "stack", panels: [panel], active: panel }, sides[panel]!), known);
}

const closedSize = (dir: Direction): number => (dir === "row" ? STRIP : HEAD);

/** What a node needs along `dir`: also the centre inside of it must keep its place. */
function least(node: DockNode, dir: Direction): number {
  if (node.kind === "centre") return CENTRE_MIN;
  if (isCollapsed(node)) return closedSize(dir);
  if (node.kind === "stack") return PANEL_MIN[dir];
  const sizes = node.items.map((item) => least(item, dir));
  return node.dir === dir ? sum(sizes) : Math.max(...sizes);
}
const sum = (sizes: number[]): number => sizes.reduce((all, size) => all + size, 0);

/** The size that nobody has chosen. */
function natural(node: DockNode, dir: Direction, widthOf: (panel: string) => number): number {
  if (node.size !== undefined) return node.size;
  if (node.kind === "stack") return dir === "row" ? Math.max(...node.panels.map(widthOf)) : PANEL_HEIGHT;
  return node.kind === "split" ? Math.max(...node.items.map((item) => natural(item, dir, widthOf))) : CENTRE_MIN;
}

/** The place of every stack, of the centre and of the borders between them. */
export function arrange(root: DockNode, box: Box, widthOf: (panel: string) => number, isFlex: (panel: string) => boolean = () => false): Arranged {
  const result: Arranged = { stacks: [], centre: null, dividers: [] };
  const visit = (node: DockNode, at: Box, path: number[], within: Direction, first: boolean): void => {
    if (node.kind === "stack") return void result.stacks.push({ stack: node, box: at, dir: within, first, strip: !!node.collapsed && at.w <= STRIP, expanded: false });
    if (node.kind === "centre") {
      if (node.panel) result.stacks.push({ stack: { kind: "stack", panels: [node.panel], active: node.panel }, box: at, dir: within, first, strip: false, expanded: true });
      else result.centre = at;
      return;
    }
    const { dir, items } = node;
    const sizes = share(items, dir, dir === "row" ? at.w : at.h, widthOf, isFlex);
    const centre = items.findIndex(hasCentre);
    const flexAt = centre >= 0 ? centre : items.findIndex((item) => hasFlex(item, isFlex));
    let start = dir === "row" ? at.x : at.y;
    items.forEach((item, index) => {
      const size = sizes[index]!;
      visit(item, dir === "row" ? { ...at, x: start, w: size } : { ...at, y: start, h: size }, [...path, index], dir, flexAt < 0 ? dir === "row" || index === 0 : index < flexAt);
      start += size;
      const next = items[index + 1];
      if (next && !isCollapsed(item) && !isCollapsed(next))
        result.dividers.push({ path, index, dir, sizes, box: dir === "row" ? { x: start, y: at.y, w: 0, h: at.h } : { x: at.x, y: start, w: at.w, h: 0 } });
    });
  };
  visit(root, box, [], "row", true);
  return result;
}

/** Collapsed items have their fixed size. The centre (or flexible stacks) takes what the others leave; without either they share everything. */
function share(items: DockNode[], dir: Direction, total: number, widthOf: (panel: string) => number, isFlex: (panel: string) => boolean): number[] {
  // A side column with everything collapsed is a strip: its stacks stand in it one under another.
  if (items.every(isCollapsed)) return items.map(() => total / items.length);
  const centre = items.findIndex(hasCentre);
  const flex = centre < 0 ? items.map((item) => hasFlex(item, isFlex)) : items.map(() => false);
  const hasAnyFlex = flex.some(Boolean);
  // In a place too small for everything the panels and the centre go under their least size together.
  const fixed = items.map((item) => (isCollapsed(item) ? closedSize(dir) : null));
  if (centre >= 0) {
    const others = sum(items.filter((_, at) => at !== centre).map((item) => least(item, dir)));
    const kept = Math.min(least(items[centre]!, dir), Math.max(total / 2, total - others));
    const wanted = items.map((item, at) => (fixed[at] !== null || at === centre ? 0 : natural(item, dir, widthOf)));
    const free = Math.max(0, total - sum(fixed.map((size) => size ?? 0)) - kept);
    const asked = sum(wanted);
    const scale = asked && asked > free ? free / asked : 1;
    const sizes = wanted.map((size, at) => fixed[at] ?? size * scale);
    sizes[centre] = Math.max(0, total - sum(sizes));
    return sizes;
  }
  if (hasAnyFlex) {
    const flexLeast = sum(items.filter((_, at) => flex[at]).map((item) => least(item, dir)));
    const sideLeast = sum(items.filter((_, at) => !flex[at]).map((item) => least(item, dir)));
    const kept = Math.min(flexLeast, Math.max(total / 2, total - sideLeast));
    const wantedSide = items.map((item, at) => (fixed[at] !== null || flex[at] ? 0 : natural(item, dir, widthOf)));
    const freeSide = Math.max(0, total - sum(fixed.map((size) => size ?? 0)) - kept);
    const askedSide = sum(wantedSide);
    const sideScale = askedSide && askedSide > freeSide ? freeSide / askedSide : 1;
    const sizes = wantedSide.map((size, at) => (fixed[at] !== null ? fixed[at]! : flex[at] ? 0 : size * sideScale));
    const remaining = Math.max(0, total - sum(sizes));
    const wantedFlex = items.map((item, at) => (flex[at] ? natural(item, dir, widthOf) : 0));
    const askedFlex = sum(wantedFlex) || 1;
    for (let at = 0; at < items.length; at++) if (flex[at]) sizes[at] = remaining * (wantedFlex[at]! / askedFlex);
    return sizes;
  }
  const wanted = items.map((item, at) => (fixed[at] !== null ? 0 : natural(item, dir, widthOf)));
  const free = Math.max(0, total - sum(fixed.map((size) => size ?? 0)));
  const asked = sum(wanted);
  const scale = asked ? free / asked : 1;
  return wanted.map((size, at) => fixed[at] ?? size * scale);
}
