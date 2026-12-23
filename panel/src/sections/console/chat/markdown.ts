// The Markdown of a model as data: the components make elements of it, so its text never becomes markup.

export type Inline = { kind: "text" | "code"; text: string } | { kind: "bold"; parts: Inline[] } | { kind: "link"; href: string; parts: Inline[] };

export type Align = "left" | "center" | "right" | undefined;

export type Block =
  | { kind: "code"; text: string }
  /** `start`: the number of the first item of an ordered list. */
  | { kind: "list"; ordered: boolean; start?: number; items: Inline[][] }
  /** Each row has as many cells as the head. */
  | { kind: "table"; aligns: Align[]; head: Inline[][]; rows: Inline[][][] }
  | { kind: "heading"; line: Inline[] }
  | { kind: "paragraph"; lines: Inline[][] };

const FENCE = /```[^\n]*\n([\s\S]*?)(?:```|$)/g;
/** A line that is only a code block (see INLINE). */
const CODE_LINE = /^\s*\0(\d+)\0\s*$/;
const ITEM = /^\s*([-*]|\d+[.)])\s+/;
const HEADING = /^#{1,6}\s+/;
/** A code block inside a paragraph (its number between two NUL), code, bold, a link and a bare address. */
const INLINE = /\0(\d+)\0|`([^`]+)`|\*\*([^*]+)\*\*|\[((?:[^[\]]|\[[^[\]]*\])+)\]\(((?:[^\s()]|\([^\s()]*\))+)\)|(https?:\/\/[^\s<>"`\0]+)/g;
/** Only these open: a path of a file or `javascript:` leaves the label as text. */
const WEB = /^https?:\/\//i;

/** The punctuation after an address belongs to the sentence. */
function addressOf(match: string): string {
  const address = match.replace(/[.,;:!?*'»”…]+$/, "");
  return address.includes("(") ? address : address.replace(/\).*$/, "").replace(/[.,;:!?*'»”…]+$/, "");
}

/** The cells of a table row. `\|` is a character of a cell. */
const cellsOf = (row: string): string[] =>
  row.trim().replace(/^\|/, "").replace(/(?<!\\)\|$/, "").split(/(?<!\\)\|/).map((cell) => cell.trim().replaceAll("\\|", "|"));

/** The columns of a table when `head` and `rule`, the `|---|:-:|` under it, open one. */
function columnsOf(head: string, rule: string | undefined): Align[] | null {
  if (!head.includes("|") || !rule?.includes("|")) return null;
  const marks = cellsOf(rule);
  if (marks.length !== cellsOf(head).length || !marks.every((mark) => /^:?-+:?$/.test(mark))) return null;
  return marks.map((mark) => (mark.endsWith(":") ? (mark.startsWith(":") ? "center" : "right") : mark.startsWith(":") ? "left" : undefined));
}

export function parseMarkdown(source: string): Block[] {
  const codes: string[] = [];
  const text = source.replaceAll("\0", "").replace(/\r\n?/g, "\n").replace(FENCE, (_, code: string) => `\0${codes.push(code.replace(/\n$/, "")) - 1}\0`);

  /** `linked`: the label of a link has no links of its own. */
  const inline = (line: string, linked = false): Inline[] => {
    const parts: Inline[] = [];
    let at = 0;
    for (const match of line.matchAll(INLINE)) {
      if (match.index > at) parts.push({ kind: "text", text: line.slice(at, match.index) });
      const [all, block, code, bold, label, target, bare] = match;
      let taken = all;
      if (bold !== undefined) parts.push({ kind: "bold", parts: inline(bold, linked) });
      else if (label !== undefined) {
        if (!linked && WEB.test(target!)) parts.push({ kind: "link", href: target!, parts: inline(label, true) });
        else parts.push(...inline(label, linked));
      } else if (bare !== undefined) {
        taken = addressOf(bare);
        const text: Inline = { kind: "text", text: taken };
        parts.push(linked ? text : { kind: "link", href: taken, parts: [text] });
      } else parts.push({ kind: "code", text: code ?? codes[Number(block)] ?? "" });
      at = match.index + taken.length;
    }
    if (at < line.length) parts.push({ kind: "text", text: line.slice(at) });
    return parts;
  };

  const blocks: Block[] = [];
  /** The block that the next line can continue. An empty line ends it. */
  let open: Block | null = null;
  const lines = text.split("\n");
  for (let at = 0; at < lines.length; at++) {
    const line = lines[at]!;
    const code = CODE_LINE.exec(line);
    const mark = ITEM.exec(line)?.[1];
    const aligns = columnsOf(line, lines[at + 1]);
    if (!line.trim()) open = null;
    else if (code) blocks.push((open = { kind: "code", text: codes[Number(code[1])] ?? "" }));
    else if (HEADING.test(line)) blocks.push((open = { kind: "heading", line: inline(line.replace(HEADING, "")) }));
    else if (aligns) {
      const row = (source: string): Inline[][] => {
        const cells = cellsOf(source);
        return aligns.map((_, column) => inline(cells[column] ?? ""));
      };
      const rows: Inline[][][] = [];
      at++; // the rule under the head
      while (lines[at + 1]?.includes("|")) rows.push(row(lines[++at]!));
      blocks.push((open = { kind: "table", aligns, head: row(line), rows }));
    } else if (mark) {
      const ordered = /\d/.test(mark);
      const item = inline(line.replace(ITEM, ""));
      if (open?.kind === "list" && open.ordered === ordered) open.items.push(item);
      else blocks.push((open = { kind: "list", ordered, ...(ordered && { start: parseInt(mark) }), items: [item] }));
    } else if (open?.kind === "list" && /^\s/.test(line)) open.items.at(-1)!.push({ kind: "text", text: " " }, ...inline(line.trim()));
    else if (open?.kind === "paragraph") open.lines.push(inline(line.trim()));
    else blocks.push((open = { kind: "paragraph", lines: [inline(line.trim())] }));
  }
  return blocks;
}
