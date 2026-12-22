// The part of Markdown that agents use in short texts, as data for a component: no HTML ever comes from the text, and a
// link leads only to http and https.

export type Inline =
  | { kind: "text"; text: string }
  | { kind: "code"; text: string }
  | { kind: "break" }
  | { kind: "strong" | "em"; parts: Inline[] }
  | { kind: "link"; url: string; parts: Inline[] };

export type Block =
  | { kind: "paragraph" | "heading"; parts: Inline[] }
  | { kind: "code"; text: string }
  | { kind: "list"; ordered: boolean; items: Inline[][] };

interface Rule {
  /** The first group, when there are two, is the character before the mark. */
  pattern: RegExp;
  make(match: RegExpExecArray): Inline;
  before?: boolean;
}

const RULES: Rule[] = [
  { pattern: /`([^`\n]+)`/, make: ([, text]) => ({ kind: "code", text: text! }) },
  { pattern: /\[([^\]\n]+)\]\((https?:\/\/[^\s)]+)\)/, make: ([, text, url]) => ({ kind: "link", url: url!, parts: parseWith(2, text!) }) },
  { pattern: /\*\*([^*\n]+?)\*\*/, make: ([, text]) => ({ kind: "strong", parts: parseWith(3, text!) }) },
  { pattern: /(^|[^\w*])\*([^*\s][^*\n]*?)\*(?![\w*])/, make: ([, , text]) => ({ kind: "em", parts: parseWith(4, text!) }), before: true },
  { pattern: /(^|[^\w])_([^_\s][^_\n]*?)_(?!\w)/, make: ([, , text]) => ({ kind: "em", parts: [{ kind: "text", text: text! }] }), before: true },
];

/** Applies the rules in their order: what is inside a code mark is not a link, what is inside a link is not a rule before it. */
function parseWith(first: number, text: string): Inline[] {
  const rule = RULES[first];
  if (!text) return [];
  if (!rule) return [{ kind: "text", text }];
  const match = rule.pattern.exec(text);
  if (!match) return parseWith(first + 1, text);
  const start = match.index + (rule.before ? match[1]!.length : 0);
  return [...parseWith(first + 1, text.slice(0, start)), rule.make(match), ...parseWith(first, text.slice(match.index + match[0].length))];
}

export const parseInline = (text: string): Inline[] => parseWith(0, text);

const FENCE = /^\s*(```|~~~)/;

export function parseMarkdown(source: string | null | undefined): Block[] {
  const blocks: Block[] = [];
  let paragraph: string[] = [];
  let list = null as { ordered: boolean; items: Inline[][] } | null;
  let code = null as string[] | null;
  const flush = () => {
    if (paragraph.length)
      blocks.push({ kind: "paragraph", parts: paragraph.flatMap((line, index): Inline[] => [...(index ? [{ kind: "break" } as const] : []), ...parseInline(line)]) });
    if (list) blocks.push({ kind: "list", ...list });
    paragraph = [];
    list = null;
  };
  for (const line of (source ?? "").replace(/\r\n?/g, "\n").split("\n")) {
    if (code) {
      if (FENCE.test(line)) {
        blocks.push({ kind: "code", text: code.join("\n") });
        code = null;
      } else code.push(line);
      continue;
    }
    const heading = /^\s*#{1,6}\s+(.*)$/.exec(line);
    const item = /^\s*([-*+]|\d+[.)])\s+(.*)$/.exec(line);
    if (FENCE.test(line)) {
      flush();
      code = [];
    } else if (!line.trim()) flush();
    else if (heading) {
      flush();
      blocks.push({ kind: "heading", parts: parseInline(heading[1]!) });
    } else if (item) {
      const ordered = /\d/.test(item[1]!);
      if (paragraph.length || (list && list.ordered !== ordered)) flush();
      list = list ?? { ordered, items: [] };
      list.items.push(parseInline(item[2]!));
    } else {
      if (list) flush();
      paragraph.push(line);
    }
  }
  flush();
  if (code) blocks.push({ kind: "code", text: code.join("\n") });
  return blocks;
}
