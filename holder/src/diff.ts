import type { Diff } from "./events";

/** The most cells of the line table; a bigger change is shown as "all of it replaced". */
const MaxCells = 4_000_000;
const Context = 3;

const split = (text: string): string[] => {
  if (!text) {
    return [];
  }
  const rows = text.split("\n");
  if (rows[rows.length - 1] === "") {
    rows.pop();
  }
  return rows;
};

/** The rows of a line diff: ` ` kept, `-` removed, `+` added. */
function rowsOf(a: string[], b: string[]): string[] {
  if (a.length * b.length > MaxCells) {
    return [...a.map((l) => `-${l}`), ...b.map((l) => `+${l}`)];
  }
  // the longest common subsequence of the tails, then a walk from the start
  const width = b.length + 1;
  const table = new Uint32Array((a.length + 1) * width);
  for (let i = a.length - 1; i >= 0; i--) {
    for (let j = b.length - 1; j >= 0; j--) {
      table[i * width + j] =
        a[i] === b[j] ? table[(i + 1) * width + j + 1] + 1 : Math.max(table[(i + 1) * width + j], table[i * width + j + 1]);
    }
  }
  const rows: string[] = [];
  let i = 0;
  let j = 0;
  while (i < a.length || j < b.length) {
    if (i < a.length && j < b.length && a[i] === b[j]) {
      rows.push(` ${a[i]}`);
      i++;
      j++;
    } else if (i < a.length && (j >= b.length || table[(i + 1) * width + j] >= table[i * width + j + 1])) {
      rows.push(`-${a[i++]}`);
    } else {
      rows.push(`+${b[j++]}`);
    }
  }
  return rows;
}

/** The changed lines between two texts of a file, as one hunk; `oldText` null is a new file. */
export function lineDiff(path: string, oldText: string | null, newText: string): Diff {
  const a = split(oldText ?? "");
  const b = split(newText);
  let start = 0;
  while (start < a.length && start < b.length && a[start] === b[start]) {
    start++;
  }
  let end = 0;
  while (end < a.length - start && end < b.length - start && a[a.length - 1 - end] === b[b.length - 1 - end]) {
    end++;
  }
  const rows = rowsOf(a.slice(start, a.length - end), b.slice(start, b.length - end));
  const added = rows.filter((r) => r[0] === "+").length;
  const removed = rows.filter((r) => r[0] === "-").length;
  if (!added && !removed) {
    return { path, added, removed };
  }
  const from = Math.max(0, start - Context);
  const before = a.slice(from, start).map((l) => ` ${l}`);
  const after = a.slice(a.length - end, a.length - end + Context).map((l) => ` ${l}`);
  const kept = rows.length - added - removed + before.length + after.length;
  const span = (count: number) => `${count ? from + 1 : from},${count}`;
  const head = `@@ -${span(kept + removed)} +${span(kept + added)} @@`;
  return { path, added, removed, patch: [head, ...before, ...rows, ...after].join("\n") };
}
