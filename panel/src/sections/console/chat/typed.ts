// The quotes, the code and the bold words in a text of the user. Unlike markdown.ts it leaves out no character: the text stays as typed.

/** From the first character to the one after the last. */
export type Range = readonly [start: number, end: number];
export interface TypedPart {
  /** `code`: `…` with its backticks. `mark`: the `> ` of a quote or the `**` of bold text. */
  kind: "text" | "code" | "mark";
  text: string;
  /** The bold text that the part belongs to, with its asterisks: its place in the whole source. */
  bold?: Range;
}
/** Lines of one kind that follow each other. The fences belong to their code. */
export interface TypedBlock { kind: "text" | "quote" | "code"; parts: TypedPart[] }

const FENCE = /^\s*```/;
const QUOTE = /^(\s*)(> )/;
/** Code, or bold text. The asterisks of `2 ** 3 ** 4` are characters. */
const INLINE = /(`[^`\n]+`)|\*\*(?!\s)([^*\n]+)(?<!\s)\*\*/g;

/** The bold texts, with their asterisks. */
export const boldRanges = (source: string): Range[] =>
  [...new Set(typedBlocks(source).flatMap(({ parts }) => parts.flatMap(({ kind, bold }) => (kind === "mark" && bold ? [bold] : []))))];

/** The bold texts whose asterisks the text field leaves out: those without the caret, or an end of the selection, in them. No focus: all. */
export const hiddenBold = (source: string, selection: Range | null): Range[] =>
  boldRanges(source).filter(([start, end]) => !selection?.some((place) => place > start && place < end));

/** The places of the two `**` of each bold text. */
export const marksOf = (bold: readonly Range[]): number[] => bold.flatMap(([start, end]) => [start, end - 2]);

/** A piece of the source that begins at `start`, without the `**` at these places. */
export function withoutMarks(text: string, marks: readonly number[], start = 0): string {
  const inText = (place: number) => Math.min(Math.max(place - start, 0), text.length);
  let left = "";
  let at = 0;
  for (const mark of marks) {
    left += text.slice(at, inText(mark));
    at = inText(mark + 2);
  }
  return left + text.slice(at);
}

/** The blocks of the source without the asterisks of these bold texts. */
export function visibleBlocks(source: string, hidden: readonly Range[]): TypedBlock[] {
  const marks = marksOf(hidden);
  let at = 0;
  return typedBlocks(source).map(({ kind, parts }) => {
    const visible = parts.map((part) => {
      const text = withoutMarks(part.text, marks, at);
      at += part.text.length;
      return { ...part, text };
    });
    at++; // the line break between two blocks
    return { kind, parts: visible.filter(({ text }) => text) };
  });
}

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
