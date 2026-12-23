// The quotes and the code in a text of the user. Unlike markdown.ts it leaves out no character: the text stays as typed.

/** `code`: `…` with its backticks. */
export interface TypedPart { code: boolean; text: string }
/** Lines of one kind that follow each other. The fences belong to their code. */
export interface TypedBlock { kind: "text" | "quote" | "code"; parts: TypedPart[] }

const FENCE = /^\s*```/;
const QUOTE = /^\s*>/;
const CODE = /(`[^`\n]+`)/;

export function typedBlocks(source: string): TypedBlock[] {
  const blocks: { kind: TypedBlock["kind"]; lines: string[] }[] = [];
  let fenced = false;
  for (const line of source.split("\n")) {
    const fence = FENCE.test(line);
    const kind = fenced || fence ? "code" : QUOTE.test(line) ? "quote" : "text";
    // ```x``` in one line opens nothing
    if (fence) fenced = !fenced && !line.trim().slice(3).includes("```");
    const last = blocks.at(-1);
    if (last?.kind === kind) last.lines.push(line);
    else blocks.push({ kind, lines: [line] });
  }
  return blocks.map(({ kind, lines }) => {
    const text = lines.join("\n");
    const parts = kind === "code" ? [{ code: false, text }] : text.split(CODE).map((part, i) => ({ code: i % 2 === 1, text: part }));
    return { kind, parts: parts.filter((part) => part.text) };
  });
}
