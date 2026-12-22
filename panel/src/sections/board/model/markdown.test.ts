import { expect, test } from "vitest";
import { type Inline, parseInline, parseMarkdown } from "./markdown.ts";

/** The structure in one line: "strong(text)". */
const line = (parts: Inline[]): string =>
  parts
    .map((part) => {
      if (part.kind === "break") return "|";
      if (part.kind === "text") return part.text;
      if (part.kind === "code") return `code(${part.text})`;
      return `${part.kind}${part.kind === "link" ? `[${part.url}]` : ""}(${line(part.parts)})`;
    })
    .join("");

test("blocks", () => {
  const blocks = parseMarkdown("# Head\nfirst\nsecond\n\n- a\n- b\n1. one\n```js\nconst *x*\n```\nend");
  expect(blocks.map((block) => block.kind)).toEqual(["heading", "paragraph", "list", "list", "code", "paragraph"]);
  expect(blocks[1]).toMatchObject({ parts: [{ text: "first" }, { kind: "break" }, { text: "second" }] });
  expect(blocks[2]).toMatchObject({ ordered: false, items: [[{ text: "a" }], [{ text: "b" }]] });
  expect(blocks[3]).toMatchObject({ ordered: true });
  expect(blocks[4]).toMatchObject({ text: "const *x*" });
});

test("a code block without an end keeps its text", () => {
  expect(parseMarkdown("~~~\nabc")).toEqual([{ kind: "code", text: "abc" }]);
  expect(parseMarkdown(null)).toEqual([]);
});

test.each([
  ["plain", "plain"],
  ["**bold** and *em* and _em_", "strong(bold) and em(em) and em(em)"],
  ["`a **b** c`", "code(a **b** c)"],
  ["snake_case_name and 2*3*4", "snake_case_name and 2*3*4"],
  ["see [the **PR**](https://git.test/1)", "see link[https://git.test/1](the strong(PR))"],
  ["[bad](javascript:alert(1))", "[bad](javascript:alert(1))"],
  ["<img src=x onerror=alert(1)>", "<img src=x onerror=alert(1)>"],
])("%s", (text, expected) => expect(line(parseInline(text))).toBe(expected));
