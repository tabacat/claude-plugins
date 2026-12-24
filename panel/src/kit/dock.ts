// The layout of dockable panels: a tree of rows and columns around one centre. All functions are pure: they give a new tree.

export type Side = "left" | "right" | "top" | "bottom";
export type Direction = "row" | "column";

/** Panels in one place, one of them on screen: tabs on top of each other. `size` is in pixels along the split it stands in. */
export interface Stack {
  kind: "stack";
  panels: string[];
  active: string;
  collapsed?: boolean;
  size?: number;
}
export interface Split {
  kind: "split";
  dir: Direction;
  items: DockNode[];
  size?: number;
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
export const HEAD = 36;
/** The width of a stack that is collapsed in a row. */
export const STRIP = 44;
const CENTRE_MIN = 360;
const PANEL_MIN: Record<Direction, number> = { row: 240, column: 120 };
const PANEL_HEIGHT = 300;

export const stackOf = (node: DockNode, panel: string): Stack | undefined =>
  node.kind === "stack" ? (node.panels.includes(panel) ? node : undefined) : node.kind === "split" ? node.items.map((item) => stackOf(item, panel)).find(Boolean) : undefined;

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
const without = (node: DockNode, panels: string[]): DockNode =>
  rebuild(node, (leaf) => {
    if (leaf.kind === "centre" || !leaf.panels.some((panel) => panels.includes(panel))) return leaf;
    const left = leaf.panels.filter((panel) => !panels.includes(panel));
    return left.length ? { ...leaf, panels: left, active: left.includes(leaf.active) ? leaf.active : left[0]! } : null;
  })!;

/** The layout without the panels that this page does not have. */
export const only = (root: DockNode, has: (panel: string) => boolean): DockNode => {
  const gone: string[] = [];
  rebuild(root, (leaf) => {
    if (leaf.kind === "stack") gone.push(...leaf.panels.filter((panel) => !has(panel)));
    return leaf;
  });
  return gone.length ? without(root, gone) : root;
};

/** Two nodes side by side; `side` is the place of the new one. */
const join = (node: DockNode, added: Stack, side: Side, size?: number): Split => ({
  kind: "split", dir: directionOf(side), items: isBefore(side) ? [added, node] : [node, added], size,
});

/** Moves panels of one stack together. A move that changes nothing gives the same tree. */
export function move(root: DockNode, panels: string[], target: Target): DockNode {
  const from = stackOf(root, panels[0]!);
  if (!from) return root;
  const active = panels.includes(from.active) ? from.active : panels[0]!;
  const added: Stack = { kind: "stack", panels, active };
  if (target.to === "edge") {
    const rest = without(root, panels);
    return rebuild({ kind: "split", dir: directionOf(target.side), items: isBefore(target.side) ? [added, rest] : [rest, added] }, (leaf) => leaf)!;
  }
  // The place is known by a panel that stays there: the moved ones leave it first.
  const anchor = target.panel === null ? null : stackOf(root, target.panel)?.panels.find((panel) => !panels.includes(panel));
  if (anchor === undefined) return root;
  const rest = without(root, panels);
  return rebuild(rest, (leaf) => {
    if (leaf.kind === "centre") return anchor === null && target.to === "beside" ? join(leaf, added, target.side) : leaf;
    if (anchor === null || !leaf.panels.includes(anchor)) return leaf;
    if (target.to === "stack") {
      const at = target.before === undefined ? -1 : leaf.panels.indexOf(target.before);
      return { ...leaf, panels: at < 0 ? [...leaf.panels, ...panels] : leaf.panels.toSpliced(at, 0, ...panels), active, collapsed: false };
    }
    const half = leaf.size === undefined ? undefined : leaf.size / 2;
    // In a split of the other direction the two share the place; in the same direction each takes half of it.
    return join({ ...leaf, size: half, collapsed: false }, { ...added, size: half }, target.side, leaf.size);
  })!;
}

/** Shows a panel: its stack opens with it on top. */
export const show = (root: DockNode, panel: string): DockNode => patch(root, panel, { active: panel, collapsed: false });
export const collapse = (root: DockNode, panel: string): DockNode => patch(root, panel, { collapsed: true });
const patch = (root: DockNode, panel: string, change: Partial<Stack>): DockNode =>
  rebuild(root, (leaf) => (leaf.kind === "stack" && leaf.panels.includes(panel) ? { ...leaf, ...change } : leaf))!;

/** The panel in the place of the centre; its own place goes to the others. The tree that the user made is not this one: keep both. */
export const expand = (root: DockNode, panel: string): DockNode =>
  rebuild(without(root, [panel]), (leaf) => (leaf.kind === "centre" ? { ...leaf, panel } : leaf))!;

/** The two items at a divider take `by` pixels from each other. */
export function resize(root: DockNode, { path, index, dir, sizes }: Divider, by: number): DockNode {
  const [step, ...deeper] = path;
  if (root.kind !== "split") return root;
  if (step !== undefined)
    return { ...root, items: root.items.map((item, at) => (at === step ? resize(item, { path: deeper, index, dir, sizes } as Divider, by) : item)) };
  const least = (at: number) => (hasCentre(root.items[at]!) ? CENTRE_MIN : PANEL_MIN[dir]);
  const change = Math.max(least(index) - sizes[index]!, Math.min(by, sizes[index + 1]! - least(index + 1)));
  return {
    ...root,
    items: root.items.map((item, at) => (hasCentre(item) || isCollapsed(item) ? item : resized(item, sizes[at]! + (at === index ? change : at === index + 1 ? -change : 0)))),
  };
}

/** The size that nobody has chosen. */
function natural(node: DockNode, dir: Direction, widthOf: (panel: string) => number): number {
  if (node.size !== undefined) return node.size;
  if (node.kind === "stack") return dir === "row" ? Math.max(...node.panels.map(widthOf)) : PANEL_HEIGHT;
  return node.kind === "split" ? Math.max(...node.items.map((item) => natural(item, dir, widthOf))) : CENTRE_MIN;
}

/** The place of every stack, of the centre and of the borders between them. */
export function arrange(root: DockNode, box: Box, widthOf: (panel: string) => number): Arranged {
  const result: Arranged = { stacks: [], centre: null, dividers: [] };
  const visit = (node: DockNode, at: Box, path: number[], within: Direction, first: boolean): void => {
    if (node.kind === "stack") return void result.stacks.push({ stack: node, box: at, dir: within, first, strip: !!node.collapsed && at.w <= STRIP, expanded: false });
    if (node.kind === "centre") {
      if (node.panel) result.stacks.push({ stack: { kind: "stack", panels: [node.panel], active: node.panel }, box: at, dir: within, first, strip: false, expanded: true });
      else result.centre = at;
      return;
    }
    const { dir, items } = node;
    const sizes = share(items, dir, dir === "row" ? at.w : at.h, widthOf);
    const centre = items.findIndex(hasCentre);
    let start = dir === "row" ? at.x : at.y;
    items.forEach((item, index) => {
      const size = sizes[index]!;
      visit(item, dir === "row" ? { ...at, x: start, w: size } : { ...at, y: start, h: size }, [...path, index], dir, centre < 0 ? dir === "row" || index === 0 : index < centre);
      start += size;
      const next = items[index + 1];
      if (next && !isCollapsed(item) && !isCollapsed(next))
        result.dividers.push({ path, index, dir, sizes, box: dir === "row" ? { x: start, y: at.y, w: 0, h: at.h } : { x: at.x, y: start, w: at.w, h: 0 } });
    });
  };
  visit(root, box, [], "row", true);
  return result;
}

/** Collapsed items have their fixed size. The centre takes what the others leave; without it they share everything. */
function share(items: DockNode[], dir: Direction, total: number, widthOf: (panel: string) => number): number[] {
  // A side column with everything collapsed is a strip: its stacks stand in it one under another.
  if (items.every(isCollapsed)) return items.map(() => total / items.length);
  const closed = dir === "row" ? STRIP : HEAD;
  const fixed = items.map((item) => (isCollapsed(item) ? closed : null));
  const centre = items.findIndex(hasCentre);
  const wanted = items.map((item, at) => fixed[at] ?? (at === centre ? 0 : natural(item, dir, widthOf)));
  const free = total - fixed.reduce<number>((sum, size) => sum + (size ?? 0), 0) - (centre < 0 ? 0 : Math.min(CENTRE_MIN, total / 2));
  const asked = wanted.reduce((sum, size, at) => sum + (fixed[at] === null ? size : 0), 0);
  const scale = asked && (centre < 0 || asked > free) ? free / asked : 1;
  const sizes = wanted.map((size, at) => fixed[at] ?? size * scale);
  if (centre >= 0) sizes[centre] = total - sizes.reduce((sum, size) => sum + size, 0);
  return sizes;
}
