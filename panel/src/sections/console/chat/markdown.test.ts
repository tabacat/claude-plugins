import { expect, test } from "vitest";
import { parseMarkdown } from "./markdown.ts";

const text = (value: string) => ({ kind: "text", text: value });

test("the parts of a text", () => {
  expect(parseMarkdown("# Title\n\nOne `a*b` and **bold `x`**\nnext line\n\n- first\n- second\n\n1. one\n2) two")).toEqual([
    { kind: "heading", line: [text("Title")] },
    { kind: "paragraph", lines: [
      [text("One "), { kind: "code", text: "a*b" }, text(" and "), { kind: "bold", parts: [text("bold "), { kind: "code", text: "x" }] }],
      [text("next line")],
    ] },
    { kind: "list", ordered: false, items: [[text("first")], [text("second")]] },
    { kind: "list", ordered: true, items: [[text("one")], [text("two")]] },
  ]);
});

test("nothing inside of a code block is Markdown, also when the block is not closed yet", () => {
  expect(parseMarkdown("```js\n# no\n\n- **no**\n```")).toEqual([{ kind: "code", text: "# no\n\n- **no**" }]);
  expect(parseMarkdown("text\n\n```\nhalf")).toEqual([{ kind: "paragraph", lines: [[text("text")]] }, { kind: "code", text: "half" }]);
});

test("a link shows only its text, and markup stays text", () => {
  expect(parseMarkdown("see [the docs](https://example.com/a)")).toEqual([{ kind: "paragraph", lines: [[text("see the docs")]] }]);
  expect(parseMarkdown("<img src=x onerror=alert(1)>")).toEqual([{ kind: "paragraph", lines: [[text("<img src=x onerror=alert(1)>")]] }]);
});
