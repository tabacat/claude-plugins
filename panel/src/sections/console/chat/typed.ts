// The quotes, the code and the bold words in a text of the user. Unlike markdown.ts it leaves out no character: the text stays as typed.

/** From the first character to the one after the last. */
export type Range = readonly [start: number, end: number];
export interface TypedPart {
  /** `code`: `…` with its backticks. `mark`: the `>` of a quote or the `**` of bold text. */
  kind: "text" | "code" | "mark";
  text: string;
  /** The bold text that the part belongs to, with its asterisks: its place in the whole source. */
  bold?: Range;
}
/** Lines of one kind that follow each other. The fences belong to their code. */
export interface TypedBlock { kind: "text" | "quote" | "code"; parts: TypedPart[] }

const FENCE = /^\s*```/;
const QUOTE = /^(\s*)(> ?)/;
/** Code, or bold text. The asterisks of `2 ** 3 ** 4` are characters. */
const INLINE = /(`[^`\n]+`)|\*\*(?!\s)([^*\n]+)(?<!\s)\*\*/g;

/** Whether the marks of `bold` show: the selection, or the caret, is between them. */
export const isInside = (bold: Range, selection: Range | null | undefined): boolean => !!selection && selection[0] < bold[1] && selection[1] > bold[0];

export function typedBlocks(source: string): TypedBlock[] {
  const blocks: { kind: TypedBlock["kind"]; start: number; lines: string[] }[] = [];
  let fenced = false;
  let start = 0;
  for (const line of source.split("\n")) {
    const fence = FENCE.test(line);
    const kind = fenced || fence ? "code" : QUOTE.test(line) ? "quote" : "text";
    // ```x``` in one line opens nothing
    if (fence) fenced = !fenced && !line.trim().slice(3).includes("```");
    const last = blocks.at(-1);
    if (last?.kind === kind) last.lines.push(line);
    else blocks.push({ kind, start, lines: [line] });
    start += line.length + 1;
  }
  return blocks.map(({ kind, start, lines }) => {
    if (kind === "code") return { kind, parts: [{ kind: "text", text: lines.join("\n") }] };
    if (kind === "text") return { kind, parts: inline(lines.join("\n"), start) };
    const parts: TypedPart[] = [];
    lines.forEach((line, i) => {
      const [all, indent, mark] = QUOTE.exec(line)!;
      const before = (i ? "\n" : "") + indent!;
      if (before) parts.push({ kind: "text", text: before });
      parts.push({ kind: "mark", text: mark! }, ...inline(line.slice(all.length), start + all.length));
      start += line.length + 1;
    });
    return { kind, parts };
  });
}

/** `start`: the place of the text in the source. `bold`: the text is inside of this bold text. */
function inline(text: string, start: number, bold?: Range): TypedPart[] {
  const parts: TypedPart[] = [];
  const add = (kind: TypedPart["kind"], text: string, range = bold) => {
    if (text) parts.push({ kind, text, ...(range && { bold: range }) });
  };
  let at = 0;
  for (const match of text.matchAll(INLINE)) {
    const [all, code, words] = match;
    add("text", text.slice(at, match.index));
    if (code) add("code", code);
    else {
      const from = start + match.index;
      const range: Range = [from, from + all.length];
      add("mark", "**", range);
      parts.push(...inline(words!, from + 2, range));
      add("mark", "**", range);
    }
    at = match.index + all.length;
  }
  add("text", text.slice(at));
  return parts;
}
