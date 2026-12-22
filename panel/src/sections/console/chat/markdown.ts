// The Markdown of a model as data: the components make elements of it, so its text never becomes markup.

export type Inline = { kind: "text" | "code"; text: string } | { kind: "bold"; parts: Inline[] } | { kind: "link"; href: string; parts: Inline[] };

export type Block =
  | { kind: "code"; text: string }
  | { kind: "list"; ordered: boolean; items: Inline[][] }
  | { kind: "heading"; line: Inline[] }
  | { kind: "paragraph"; lines: Inline[][] };

const FENCE = /```[^\n]*\n([\s\S]*?)(?:```|$)/g;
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

export function parseMarkdown(source: string): Block[] {
  const codes: string[] = [];
  const text = source.replaceAll("\0", "").replace(FENCE, (_, code: string) => `\0${codes.push(code.replace(/\n$/, "")) - 1}\0`);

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
  const lineOf = (line: string): Inline[] => inline(line);

  return text.split(/\n{2,}/).map((part) => part.trim()).filter(Boolean).map((part): Block => {
    const code = /^\0(\d+)\0$/.exec(part);
    if (code) return { kind: "code", text: codes[Number(code[1])] ?? "" };
    const lines = part.split("\n");
    if (lines.every((line) => ITEM.test(line)))
      return { kind: "list", ordered: /^\s*\d/.test(lines[0]!), items: lines.map((line) => lineOf(line.replace(ITEM, ""))) };
    if (HEADING.test(part)) return { kind: "heading", line: lineOf(part.replace(HEADING, "")) };
    return { kind: "paragraph", lines: lines.map(lineOf) };
  });
}
